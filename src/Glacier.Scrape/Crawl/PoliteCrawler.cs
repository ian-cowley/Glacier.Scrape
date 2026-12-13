using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Threading.Channels;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;

namespace Glacier.Scrape.Crawl;

/// <summary>
/// Configuration options for <see cref="PoliteCrawler"/>.
/// </summary>
public sealed class CrawlerOptions
{
    public string UserAgent { get; set; } = "GlacierScrape/1.0 (+https://github.com/ian-cowley/Glacier.Scrape)";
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
    public int SuccessCount => Pages.Count(p => p.Succeeded);
    public int FailedCount => Pages.Count(p => !p.Succeeded);
}

/// <summary>
/// Async bounded-concurrency polite web crawler with robots.txt enforcement, per-host rate limiting,
/// exponential backoff retries, and canonical URL deduplication.
/// </summary>
public sealed class PoliteCrawler : IDisposable
{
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
            _http = new HttpClient();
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
    public static string CanonicalizeUrl(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var builder = new UriBuilder(uri)
        {
            Scheme = uri.Scheme.ToLowerInvariant(),
            Host = uri.Host.ToLowerInvariant(),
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

        return builder.Uri.AbsoluteUri;
    }

    public async Task<CrawlReport> CrawlAsync(string seedUrl, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(seedUrl, UriKind.Absolute, out Uri? seedUri) ||
            (seedUri.Scheme != Uri.UriSchemeHttp && seedUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"Invalid HTTP/HTTPS seed URL: '{seedUrl}'", nameof(seedUrl));
        }

        var swTotal = Stopwatch.StartNew();
        string canonicalSeed = CanonicalizeUrl(seedUri);
        var canonicalSeedUri = new Uri(canonicalSeed);

        var visited = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        visited.TryAdd(canonicalSeed, 0);

        var pages = new ConcurrentBag<CrawledPage>();
        var skippedRobots = new ConcurrentBag<string>();
        var resolvedRobots = new ConcurrentDictionary<string, RobotsTxtDocument>(StringComparer.OrdinalIgnoreCase);

        var frontier = Channel.CreateUnbounded<(Uri Url, int Depth)>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = false
        });

        int activeOrQueued = 1;
        await frontier.Writer.WriteAsync((new Uri(canonicalSeed), 0), cancellationToken);

        int workerCount = Math.Clamp(_options.MaxConcurrency, 1, 32);
        var workers = new Task[workerCount];

        for (int w = 0; w < workerCount; w++)
        {
            workers[w] = Task.Run(async () =>
            {
                await foreach ((Uri Url, int Depth) item in frontier.Reader.ReadAllAsync(cancellationToken))
                {
                    try
                    {
                        if (pages.Count >= _options.MaxPages)
                            continue;

                        string hostKey = $"{item.Url.Scheme}://{item.Url.Authority}";
                        TimeSpan hostDelay = _options.MinDelayPerHost;

                        if (_options.RespectRobotsTxt)
                        {
                            RobotsTxtDocument robots = await GetRobotsAsync(item.Url, cancellationToken);
                            resolvedRobots[hostKey] = robots;

                            RobotsEvaluation eval = robots.Evaluate(_options.UserAgent, item.Url.PathAndQuery);
                            if (eval.CrawlDelay.HasValue && eval.CrawlDelay.Value > hostDelay)
                            {
                                hostDelay = eval.CrawlDelay.Value <= _options.MaxCrawlDelay
                                    ? eval.CrawlDelay.Value
                                    : _options.MaxCrawlDelay;
                            }

                            if (!eval.Allowed)
                            {
                                skippedRobots.Add(item.Url.AbsoluteUri);
                                continue;
                            }
                        }

                        if (pages.Count >= _options.MaxPages)
                            continue;

                        await WaitForHostSlotAsync(item.Url.Authority, hostDelay, cancellationToken);

                        if (pages.Count >= _options.MaxPages)
                            continue;

                        CrawledPage page = await FetchAndParseAsync(item.Url, item.Depth, cancellationToken);
                        pages.Add(page);

                        if (!string.IsNullOrEmpty(page.CanonicalUrl))
                        {
                            if (Uri.TryCreate(page.CanonicalUrl, UriKind.Absolute, out Uri? canonUri))
                            {
                                visited.TryAdd(CanonicalizeUrl(canonUri), 0);
                            }
                        }

                        if (_options.FollowLinks &&
                            page.Succeeded &&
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

                                string canonNext = CanonicalizeUrl(nextUri);
                                if (visited.TryAdd(canonNext, 0))
                                {
                                    Interlocked.Increment(ref activeOrQueued);
                                    frontier.Writer.TryWrite((new Uri(canonNext), item.Depth + 1));
                                }
                            }
                        }
                    }
                    finally
                    {
                        if (Interlocked.Decrement(ref activeOrQueued) == 0)
                        {
                            frontier.Writer.TryComplete();
                        }
                    }
                }
            }, cancellationToken);
        }

        await Task.WhenAll(workers);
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
            TotalElapsed = swTotal.Elapsed
        };
    }

    private Task<RobotsTxtDocument> GetRobotsAsync(Uri targetUri, CancellationToken cancellationToken)
    {
        string key = $"{targetUri.Scheme}://{targetUri.Authority}";
        return _robotsCache.GetOrAdd(key, async _ =>
        {
            var robotsUri = new Uri($"{targetUri.Scheme}://{targetUri.Authority}/robots.txt");
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, robotsUri);
                using HttpResponseMessage resp = await _http.SendAsync(req, cancellationToken);
                if (!resp.IsSuccessStatusCode)
                    return RobotsTxtDocument.Empty;

                string body = await resp.Content.ReadAsStringAsync(cancellationToken);
                return RobotsTxtParser.Parse(body);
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

    private async Task<CrawledPage> FetchAndParseAsync(Uri url, int depth, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        int retries = 0;
        Exception? lastEx = null;
        HttpStatusCode lastStatus = 0;

        for (int attempt = 0; attempt <= _options.MaxRetries; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                using HttpResponseMessage resp = await _http.SendAsync(req, cancellationToken);
                lastStatus = resp.StatusCode;

                if (IsTransientStatus(resp.StatusCode) && attempt < _options.MaxRetries)
                {
                    retries++;
                    TimeSpan backoff = ComputeBackoff(attempt, resp);
                    await Task.Delay(backoff, cancellationToken);
                    continue;
                }

                string html = await resp.Content.ReadAsStringAsync(cancellationToken);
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
                        Error = $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}"
                    };
                }

                CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
                PageMetadata meta = StructuredExtractor.ExtractMetadata(doc, url);
                IReadOnlyList<ExtractedLink> extracted = StructuredExtractor.ExtractLinks(doc, url);
                var links = extracted
                    .Where(l => l.TagName == "a")
                    .Select(l => l.Url)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                return new CrawledPage
                {
                    Url = url.AbsoluteUri,
                    CanonicalUrl = meta.CanonicalUrl,
                    StatusCode = (int)resp.StatusCode,
                    Depth = depth,
                    ElapsedMs = sw.Elapsed.TotalMilliseconds,
                    RetriesUsed = retries,
                    Title = meta.Title,
                    Html = html,
                    ElementCount = doc.ElementCount,
                    DiscoveredLinks = links
                };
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
