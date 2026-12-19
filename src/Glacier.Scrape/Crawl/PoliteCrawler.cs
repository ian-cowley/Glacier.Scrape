using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Threading.Channels;
using Glacier.Scrape.Browser;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;
using Glacier.Scrape.Net;

namespace Glacier.Scrape.Crawl;

/// <summary>
/// Configuration options for <see cref="PoliteCrawler"/>.
/// </summary>
public sealed class CrawlerOptions
{
    public string UserAgent { get; set; } = "GlacierScrape/2.0 (+https://github.com/ian-cowley/Glacier.Scrape)";
    public int MaxPages { get; set; } = 50;
    public int MaxDepth { get; set; } = 2;
    public int MaxConcurrency { get; set; } = 4;
    public TimeSpan MinDelayPerHost { get; set; } = TimeSpan.FromMilliseconds(200);
    public TimeSpan MaxCrawlDelay { get; set; } = TimeSpan.FromSeconds(30);
    public int MaxRetries { get; set; } = 2;
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(150);
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(15);
    public bool SameHostOnly { get; set; } = true;
    public bool RespectRobotsTxt { get; set; } = true;
    public bool FollowLinks { get; set; } = true;

    // v2.0.0 extensions (additive, backward-compatible defaults)
    public ICrawlFrontier? Frontier { get; set; }
    public string? CheckpointPath { get; set; }
    public int CheckpointIntervalPages { get; set; } = 10;
    public bool EnableConditionalRequests { get; set; } = true;
    public bool DiscoverSitemaps { get; set; }
    public bool UseBloomFilter { get; set; }
    public UrlCanonicalizationOptions? CanonicalizationOptions { get; set; }
    public IPageRenderer? PageRenderer { get; set; }
    public PageRenderOptions? PageRenderOptions { get; set; }
    public bool AllowLoopbackForTesting { get; set; }
}

/// <summary>
/// Result of fetching and parsing a single page during a crawl.
/// </summary>
public sealed class CrawledPage
{
    public required string Url { get; init; }
    public string? CanonicalUrl { get; init; }
    public int StatusCode { get; init; }
    public int Depth { get; init; }
    public double ElapsedMs { get; init; }
    public int RetriesUsed { get; init; }
    public string? Title { get; init; }
    public string Html { get; init; } = string.Empty;
    public int ElementCount { get; init; }
    public IReadOnlyList<string> DiscoveredLinks { get; init; } = Array.Empty<string>();
    public string? Error { get; init; }
    public bool IsNotModified { get; init; }
    public string? ETag { get; init; }
    public string? LastModified { get; init; }
    public bool RenderedWithBrowser { get; init; }
    public bool Succeeded => Error is null && StatusCode is >= 200 and < 400;
}

/// <summary>
/// Aggregate report emitted by <see cref="PoliteCrawler"/>.
/// </summary>
public sealed class CrawlReport
{
    public required string SeedUrl { get; init; }
    public required IReadOnlyList<CrawledPage> Pages { get; init; }
    public required IReadOnlyList<string> SkippedByRobots { get; init; }
    public required IReadOnlyDictionary<string, RobotsTxtDocument> RobotsPolicies { get; init; }
    public TimeSpan TotalElapsed { get; init; }
    public int FrontierPendingCount { get; init; }
    public int FrontierVisitedCount { get; init; }
    public IReadOnlyList<string> DiscoveredSitemaps { get; init; } = Array.Empty<string>();
    public int SuccessCount => Pages.Count(p => p.Succeeded);
    public int FailedCount => Pages.Count(p => !p.Succeeded);
    public int NotModifiedCount => Pages.Count(p => p.IsNotModified);
}

/// <summary>
/// Async bounded-concurrency polite web crawler with RFC 9309 robots.txt enforcement, per-host rate limiting,
/// exponential backoff retries, conditional HTTP caching, sitemap discovery, and resumable frontier checkpoints.
/// </summary>
public sealed class PoliteCrawler : IDisposable
{
    private static readonly HashSet<string> TrackingQueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "dclid", "msclkid", "mc_cid", "mc_eid", "yclid", "_hsenc", "_hsmi"
    };

    private readonly CrawlerOptions _options;
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    private readonly ConcurrentDictionary<string, HostThrottleState> _hostThrottles = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<RobotsTxtDocument>> _robotsCache = new(StringComparer.OrdinalIgnoreCase);

    private sealed class HostThrottleState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public long NextAllowedTicks;
    }

    public PoliteCrawler(CrawlerOptions? options = null, HttpMessageHandler? messageHandler = null)
    {
        _options = options ?? new CrawlerOptions();
        if (messageHandler is not null)
        {
            _http = new HttpClient(messageHandler, disposeHandler: false);
            _ownsClient = true;
        }
        else
        {
            _http = new HttpClient(SsrfGuard.CreateSafeHandler(_options.AllowLoopbackForTesting), disposeHandler: true);
            _ownsClient = true;
        }
        _http.Timeout = _options.RequestTimeout;
        if (!_http.DefaultRequestHeaders.UserAgent.TryParseAdd(_options.UserAgent))
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", _options.UserAgent);
        }
    }

    public PoliteCrawler(CrawlerOptions options, HttpClient httpClient)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _ownsClient = false;
    }

    public void Dispose()
    {
        if (_ownsClient)
            _http.Dispose();
        foreach (var state in _hostThrottles.Values)
            state.Gate.Dispose();
    }

    /// <summary>
    /// Normalizes a URI into a canonical deduplication key (lowercase scheme/host, default port stripped, no fragment).
    /// </summary>
    public static string CanonicalizeUrl(Uri uri) => CanonicalizeUrl(uri, options: null);

    /// <summary>
    /// Normalizes a URI into a canonical deduplication key with optional tracking-parameter stripping, query sorting, and www-prefix removal.
    /// </summary>
    public static string CanonicalizeUrl(Uri uri, UrlCanonicalizationOptions? options)
    {
        ArgumentNullException.ThrowIfNull(uri);

        string host = uri.Host.ToLowerInvariant();
        if (options?.StripWwwPrefix == true && host.StartsWith("www.", StringComparison.Ordinal) && host.Length > 4)
            host = host[4..];

        var builder = new UriBuilder(uri)
        {
            Scheme = uri.Scheme.ToLowerInvariant(),
            Host = host,
            Fragment = string.Empty
        };

        if ((builder.Scheme == "http" && builder.Port == 80) ||
            (builder.Scheme == "https" && builder.Port == 443))
        {
            builder.Port = -1;
        }

        if (string.IsNullOrEmpty(builder.Path))
        {
            builder.Path = "/";
        }
        else if (builder.Path.Length > 1 && builder.Path.EndsWith('/'))
        {
            builder.Path = builder.Path.TrimEnd('/');
        }

        if (options is not null && (options.StripTrackingParameters || options.SortQueryParameters) && !string.IsNullOrEmpty(builder.Query))
        {
            string rawQuery = builder.Query.TrimStart('?');
            if (!string.IsNullOrEmpty(rawQuery))
            {
                string[] pairs = rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries);
                var filtered = new List<string>(pairs.Length);
                foreach (string pair in pairs)
                {
                    int eq = pair.IndexOf('=');
                    string key = eq >= 0 ? Uri.UnescapeDataString(pair[..eq]) : Uri.UnescapeDataString(pair);
                    if (options.StripTrackingParameters &&
                        (key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) || TrackingQueryKeys.Contains(key)))
                    {
                        continue;
                    }
                    filtered.Add(pair);
                }

                if (options.SortQueryParameters && filtered.Count > 1)
                {
                    filtered.Sort(StringComparer.Ordinal);
                }

                builder.Query = filtered.Count > 0 ? string.Join("&", filtered) : string.Empty;
            }
        }

        return builder.Uri.AbsoluteUri;
    }

    public async Task<CrawlReport> CrawlAsync(string seedUrl, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(seedUrl, UriKind.Absolute, out Uri? seedUri) ||
            (seedUri.Scheme != Uri.UriSchemeHttp && seedUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"Invalid HTTP/HTTPS seed URL: '{seedUrl}'", nameof(seedUrl));
        }
        SsrfGuard.ValidateHttpUri(seedUri, _options.AllowLoopbackForTesting);

        var swTotal = Stopwatch.StartNew();
        string canonicalSeed = CanonicalizeUrl(seedUri, _options.CanonicalizationOptions);
        var canonicalSeedUri = new Uri(canonicalSeed);

        bool ownsFrontier = false;
        ICrawlFrontier frontier;
        if (_options.Frontier is not null)
        {
            frontier = _options.Frontier;
        }
        else if (!string.IsNullOrWhiteSpace(_options.CheckpointPath))
        {
            frontier = new PersistentCrawlFrontier(_options.CheckpointPath, _options.UseBloomFilter);
            ownsFrontier = true;
        }
        else
        {
            frontier = new InMemoryCrawlFrontier(_options.UseBloomFilter);
        }

        try
        {
            await frontier.LoadCheckpointAsync(cancellationToken);

            var pages = new ConcurrentBag<CrawledPage>();
            var skippedRobots = new ConcurrentBag<string>();
            var resolvedRobots = new ConcurrentDictionary<string, RobotsTxtDocument>(StringComparer.OrdinalIgnoreCase);
            var discoveredSitemaps = new ConcurrentBag<string>();
            var expandedSitemapHosts = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

            var signalChannel = Channel.CreateUnbounded<byte>(new UnboundedChannelOptions
            {
                SingleReader = false,
                SingleWriter = false
            });

            int activeOrQueued = 0;

            void EnqueueToFrontier(string canonicalUrl, int depth)
            {
                if (frontier.TryEnqueue(new CrawlFrontierItem(canonicalUrl, depth)))
                {
                    Interlocked.Increment(ref activeOrQueued);
                    signalChannel.Writer.TryWrite(0);
                }
            }

            if (frontier.PendingCount > 0)
            {
                int pending = frontier.PendingCount;
                for (int i = 0; i < pending; i++)
                {
                    Interlocked.Increment(ref activeOrQueued);
                    signalChannel.Writer.TryWrite(0);
                }
            }
            else if (!frontier.IsVisited(canonicalSeed))
            {
                EnqueueToFrontier(canonicalSeed, 0);
            }

            if (activeOrQueued == 0)
            {
                signalChannel.Writer.TryComplete();
            }

            int checkpointCounter = 0;
            int workerCount = Math.Clamp(_options.MaxConcurrency, 1, 32);
            var workers = new Task[workerCount];

            for (int w = 0; w < workerCount; w++)
            {
                workers[w] = Task.Run(async () =>
                {
                    await foreach (byte _ in signalChannel.Reader.ReadAllAsync(cancellationToken))
                    {
                        try
                        {
                            if (pages.Count >= _options.MaxPages)
                                continue;

                            if (!frontier.TryDequeue(out CrawlFrontierItem item))
                                continue;

                            if (!Uri.TryCreate(item.Url, UriKind.Absolute, out Uri? itemUri))
                                continue;

                            string hostKey = $"{itemUri.Scheme}://{itemUri.Authority}";
                            TimeSpan hostDelay = _options.MinDelayPerHost;

                            if (_options.RespectRobotsTxt)
                            {
                                RobotsTxtDocument robots = await GetRobotsAsync(itemUri, cancellationToken);
                                resolvedRobots[hostKey] = robots;

                                if (_options.DiscoverSitemaps &&
                                    robots.Sitemaps.Count > 0 &&
                                    expandedSitemapHosts.TryAdd(hostKey, 0))
                                {
                                    foreach (string sm in robots.Sitemaps)
                                    {
                                        discoveredSitemaps.Add(sm);
                                        if (Uri.TryCreate(itemUri, sm, out Uri? smUri) &&
                                            (smUri.Scheme == Uri.UriSchemeHttp || smUri.Scheme == Uri.UriSchemeHttps))
                                        {
                                            if (_options.SameHostOnly && !smUri.Authority.Equals(itemUri.Authority, StringComparison.OrdinalIgnoreCase))
                                                continue;
                                            try
                                            {
                                                SsrfGuard.ValidateHttpUri(smUri, _options.AllowLoopbackForTesting);
                                                IReadOnlyList<SitemapEntry> smEntries = await SitemapParser.FetchAndExpandAsync(
                                                    smUri, _http, maxDepth: 2, maxEntries: Math.Max(100, _options.MaxPages * 4), cancellationToken,
                                                    allowLoopbackForTesting: _options.AllowLoopbackForTesting,
                                                    sameHostOnly: _options.SameHostOnly);
                                                foreach (SitemapEntry entry in smEntries)
                                                {
                                                    if (!Uri.TryCreate(entry.Loc, UriKind.Absolute, out Uri? entryUri))
                                                        continue;
                                                    if (entryUri.Scheme != Uri.UriSchemeHttp && entryUri.Scheme != Uri.UriSchemeHttps)
                                                        continue;
                                                    if (_options.SameHostOnly && !entryUri.Authority.Equals(canonicalSeedUri.Authority, StringComparison.OrdinalIgnoreCase))
                                                        continue;

                                                    string canonSm = CanonicalizeUrl(entryUri, _options.CanonicalizationOptions);
                                                    EnqueueToFrontier(canonSm, Math.Min(1, _options.MaxDepth));
                                                }
                                            }
                                            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                                            {
                                                throw;
                                            }
                                            catch
                                            {
                                                // Non-fatal sitemap fetch failure
                                            }
                                        }
                                    }
                                }

                                RobotsEvaluation eval = robots.Evaluate(_options.UserAgent, itemUri.PathAndQuery);
                                if (eval.CrawlDelay.HasValue && eval.CrawlDelay.Value > hostDelay)
                                {
                                    hostDelay = eval.CrawlDelay.Value <= _options.MaxCrawlDelay
                                        ? eval.CrawlDelay.Value
                                        : _options.MaxCrawlDelay;
                                }

                                if (!eval.Allowed)
                                {
                                    skippedRobots.Add(itemUri.AbsoluteUri);
                                    frontier.MarkVisited(item.Url);
                                    continue;
                                }
                            }

                            if (pages.Count >= _options.MaxPages)
                            {
                                // Re-queue or stop; leave unconsumed items for checkpoint
                                continue;
                            }

                            await WaitForHostSlotAsync(itemUri.Authority, hostDelay, cancellationToken);

                            if (pages.Count >= _options.MaxPages)
                                continue;

                            HttpCacheEntry? cachedEntry = null;
                            if (_options.EnableConditionalRequests)
                                frontier.TryGetCacheEntry(item.Url, out cachedEntry);

                            CrawledPage page = await FetchAndParseAsync(itemUri, item.Depth, cachedEntry, cancellationToken);
                            pages.Add(page);

                            var nextCache = new HttpCacheEntry(
                                page.ETag ?? cachedEntry?.ETag,
                                page.LastModified ?? cachedEntry?.LastModified,
                                DateTimeOffset.UtcNow,
                                page.StatusCode);

                            frontier.MarkVisited(item.Url, page.Succeeded ? nextCache : null);

                            if (!string.IsNullOrEmpty(page.CanonicalUrl) &&
                                Uri.TryCreate(page.CanonicalUrl, UriKind.Absolute, out Uri? canonUri))
                            {
                                frontier.MarkVisited(CanonicalizeUrl(canonUri, _options.CanonicalizationOptions));
                            }

                            int interval = Math.Max(1, _options.CheckpointIntervalPages);
                            if (Interlocked.Increment(ref checkpointCounter) % interval == 0)
                            {
                                await frontier.SaveCheckpointAsync(cancellationToken);
                            }

                            if (_options.FollowLinks &&
                                page.Succeeded &&
                                !page.IsNotModified &&
                                item.Depth < _options.MaxDepth &&
                                pages.Count < _options.MaxPages)
                            {
                                foreach (string rawLink in page.DiscoveredLinks)
                                {
                                    if (pages.Count >= _options.MaxPages)
                                        break;

                                    if (!Uri.TryCreate(rawLink, UriKind.Absolute, out Uri? nextUri))
                                        continue;
                                    if (nextUri.Scheme != Uri.UriSchemeHttp && nextUri.Scheme != Uri.UriSchemeHttps)
                                        continue;
                                    if (_options.SameHostOnly && !nextUri.Authority.Equals(canonicalSeedUri.Authority, StringComparison.OrdinalIgnoreCase))
                                        continue;

                                    string canonNext = CanonicalizeUrl(nextUri, _options.CanonicalizationOptions);
                                    EnqueueToFrontier(canonNext, item.Depth + 1);
                                }
                            }
                        }
                        finally
                        {
                            if (Interlocked.Decrement(ref activeOrQueued) == 0)
                            {
                                signalChannel.Writer.TryComplete();
                            }
                        }
                    }
                }, cancellationToken);
            }

            try
            {
                await Task.WhenAll(workers);
            }
            finally
            {
                await frontier.SaveCheckpointAsync(CancellationToken.None);
            }

            swTotal.Stop();

            var orderedPages = pages.OrderBy(p => p.Depth).ThenBy(p => p.Url, StringComparer.Ordinal).ToList();
            if (orderedPages.Count > _options.MaxPages)
                orderedPages = orderedPages.Take(_options.MaxPages).ToList();

            return new CrawlReport
            {
                SeedUrl = canonicalSeed,
                Pages = orderedPages,
                SkippedByRobots = skippedRobots.OrderBy(s => s, StringComparer.Ordinal).ToList(),
                RobotsPolicies = resolvedRobots,
                TotalElapsed = swTotal.Elapsed,
                FrontierPendingCount = frontier.PendingCount,
                FrontierVisitedCount = frontier.VisitedCount,
                DiscoveredSitemaps = discoveredSitemaps.Distinct(StringComparer.Ordinal).ToList()
            };
        }
        finally
        {
            if (ownsFrontier && frontier is IDisposable disposableFrontier)
                disposableFrontier.Dispose();
        }
    }

    private Task<RobotsTxtDocument> GetRobotsAsync(Uri targetUri, CancellationToken cancellationToken)
    {
        string key = $"{targetUri.Scheme}://{targetUri.Authority}";
        return _robotsCache.GetOrAdd(key, async k =>
        {
            var robotsUri = new Uri($"{targetUri.Scheme}://{targetUri.Authority}/robots.txt");
            try
            {
                var (resp, _) = await SsrfGuard.SendSafeGetAsync(
                    _http,
                    robotsUri,
                    allowLoopbackForTesting: _options.AllowLoopbackForTesting,
                    sameHostOnly: true,
                    cancellationToken: cancellationToken);
                using (resp)
                {
                    if (!resp.IsSuccessStatusCode)
                        return RobotsTxtDocument.Empty;

                    string body = await SsrfGuard.ReadBoundedStringAsync(resp.Content, SsrfGuard.DefaultMaxRobotsBytes, cancellationToken);
                    return RobotsTxtParser.Parse(body);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _robotsCache.TryRemove(k, out _);
                throw;
            }
            catch
            {
                return RobotsTxtDocument.Empty;
            }
        });
    }

    private async Task WaitForHostSlotAsync(string hostAuthority, TimeSpan delay, CancellationToken cancellationToken)
    {
        if (delay <= TimeSpan.Zero)
            return;

        HostThrottleState state = _hostThrottles.GetOrAdd(hostAuthority, _ => new HostThrottleState());
        await state.Gate.WaitAsync(cancellationToken);
        try
        {
            long nowTicks = Stopwatch.GetTimestamp();
            long waitTicks = state.NextAllowedTicks - nowTicks;
            if (waitTicks > 0)
            {
                TimeSpan wait = TimeSpan.FromSeconds((double)waitTicks / Stopwatch.Frequency);
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, cancellationToken);
            }

            long intervalTicks = (long)(delay.TotalSeconds * Stopwatch.Frequency);
            state.NextAllowedTicks = Stopwatch.GetTimestamp() + intervalTicks;
        }
        finally
        {
            state.Gate.Release();
        }
    }

    private async Task<CrawledPage> FetchAndParseAsync(
        Uri url,
        int depth,
        HttpCacheEntry? cachedEntry,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();

        if (_options.PageRenderer is not null)
        {
            RenderedPageResult rendered = await _options.PageRenderer.RenderAsync(
                url.AbsoluteUri,
                _options.PageRenderOptions,
                cancellationToken);

            CompactHtmlDocument doc = CompactHtmlDocument.Parse(rendered.Html);
            PageMetadata meta = StructuredExtractor.ExtractMetadata(doc, url);
            IReadOnlyList<ExtractedLink> extracted = StructuredExtractor.ExtractLinks(doc, url);
            var links = extracted
                .Where(l => l.TagName == "a")
                .Select(l => l.Url)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            sw.Stop();
            return new CrawledPage
            {
                Url = url.AbsoluteUri,
                CanonicalUrl = meta.CanonicalUrl,
                StatusCode = 200,
                Depth = depth,
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
                Title = rendered.Title ?? meta.Title,
                Html = rendered.Html,
                ElementCount = doc.ElementCount,
                DiscoveredLinks = links,
                RenderedWithBrowser = true
            };
        }

        int retries = 0;
        Exception? lastEx = null;
        HttpStatusCode lastStatus = 0;

        for (int attempt = 0; attempt <= _options.MaxRetries; attempt++)
        {
            try
            {
                var (resp, finalUri) = await SsrfGuard.SendSafeGetAsync(
                    _http,
                    url,
                    req =>
                    {
                        if (cachedEntry is not null && _options.EnableConditionalRequests)
                        {
                            if (!string.IsNullOrWhiteSpace(cachedEntry.ETag))
                                req.Headers.TryAddWithoutValidation("If-None-Match", cachedEntry.ETag);
                            if (!string.IsNullOrWhiteSpace(cachedEntry.LastModified))
                                req.Headers.TryAddWithoutValidation("If-Modified-Since", cachedEntry.LastModified);
                        }
                    },
                    allowLoopbackForTesting: _options.AllowLoopbackForTesting,
                    sameHostOnly: _options.SameHostOnly,
                    cancellationToken: cancellationToken);
                using (resp)
                {
                lastStatus = resp.StatusCode;

                if (IsTransientStatus(resp.StatusCode) && attempt < _options.MaxRetries)
                {
                    retries++;
                    TimeSpan backoff = ComputeBackoff(attempt, resp);
                    await Task.Delay(backoff, cancellationToken);
                    continue;
                }

                string? etag = resp.Headers.ETag?.ToString();
                if (etag is null && resp.Headers.TryGetValues("ETag", out IEnumerable<string>? etagVals))
                    etag = etagVals.FirstOrDefault();

                string? lastModified = resp.Content.Headers.LastModified?.ToString("R");
                if (lastModified is null && resp.Content.Headers.TryGetValues("Last-Modified", out IEnumerable<string>? lmVals))
                    lastModified = lmVals.FirstOrDefault();

                if (resp.StatusCode == HttpStatusCode.NotModified)
                {
                    sw.Stop();
                    return new CrawledPage
                    {
                        Url = url.AbsoluteUri,
                        StatusCode = (int)HttpStatusCode.NotModified,
                        Depth = depth,
                        ElapsedMs = sw.Elapsed.TotalMilliseconds,
                        RetriesUsed = retries,
                        IsNotModified = true,
                        ETag = etag ?? cachedEntry?.ETag,
                        LastModified = lastModified ?? cachedEntry?.LastModified
                    };
                }

                string html = await SsrfGuard.ReadBoundedStringAsync(resp.Content, SsrfGuard.DefaultMaxHtmlBytes, cancellationToken);
                sw.Stop();

                if (!resp.IsSuccessStatusCode)
                {
                    return new CrawledPage
                    {
                        Url = url.AbsoluteUri,
                        StatusCode = (int)resp.StatusCode,
                        Depth = depth,
                        ElapsedMs = sw.Elapsed.TotalMilliseconds,
                        RetriesUsed = retries,
                        Html = html,
                        Error = $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}",
                        ETag = etag,
                        LastModified = lastModified
                    };
                }

                CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
                PageMetadata meta = StructuredExtractor.ExtractMetadata(doc, finalUri);
                IReadOnlyList<ExtractedLink> extracted = StructuredExtractor.ExtractLinks(doc, finalUri);
                var links = extracted
                    .Where(l => l.TagName == "a")
                    .Select(l => l.Url)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                return new CrawledPage
                {
                    Url = finalUri.AbsoluteUri,
                    CanonicalUrl = meta.CanonicalUrl,
                    StatusCode = (int)resp.StatusCode,
                    Depth = depth,
                    ElapsedMs = sw.Elapsed.TotalMilliseconds,
                    RetriesUsed = retries,
                    Title = meta.Title,
                    Html = html,
                    ElementCount = doc.ElementCount,
                    DiscoveredLinks = links,
                    ETag = etag,
                    LastModified = lastModified
                };
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                lastEx = ex;
                if (attempt < _options.MaxRetries)
                {
                    retries++;
                    TimeSpan backoff = ComputeBackoff(attempt, null);
                    await Task.Delay(backoff, cancellationToken);
                    continue;
                }
            }
        }

        sw.Stop();
        return new CrawledPage
        {
            Url = url.AbsoluteUri,
            StatusCode = (int)lastStatus,
            Depth = depth,
            ElapsedMs = sw.Elapsed.TotalMilliseconds,
            RetriesUsed = retries,
            Error = lastEx?.Message ?? $"HTTP {(int)lastStatus} failed after {retries} retries"
        };
    }

    private static bool IsTransientStatus(HttpStatusCode code) =>
        code is HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    private TimeSpan ComputeBackoff(int attempt, HttpResponseMessage? response)
    {
        if (response?.Headers.RetryAfter?.Delta is TimeSpan delta && delta > TimeSpan.Zero && delta <= _options.MaxCrawlDelay)
            return delta;

        double factor = Math.Pow(2, attempt);
        double ms = _options.RetryBaseDelay.TotalMilliseconds * factor;
        return TimeSpan.FromMilliseconds(Math.Min(ms, _options.MaxCrawlDelay.TotalMilliseconds));
    }
}
