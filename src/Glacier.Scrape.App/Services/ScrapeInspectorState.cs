using System.Diagnostics;
using System.Net;
using System.Text;
using Glacier.Scrape.Crawl;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;
using Glacier.Scrape.Html;
using Glacier.Scrape.Samples;
using Glacier.Scrape.Selectors;

namespace Glacier.Scrape.App.Services;

public sealed class ScrapeInspectorState
{
    private readonly HttpClient _http;
    private readonly HttpMessageHandler? _customCrawlHandler;

    public event Action? Changed;

    public string Theme { get; private set; } = "dark";
    public int ZoomPercent { get; private set; } = 100;
    public string ActiveMainTab { get; private set; } = "inspector"; // "inspector" | "crawl"
    public string ActiveRightTab { get; private set; } = "matches";  // "matches" | "tables" | "metadata" | "markdown"

    public string SelectedSampleId { get; private set; } = "ecommerce";
    public string FetchUrl { get; set; } = "https://example.com";
    public string? FetchStatus { get; private set; }
    public bool IsFetching { get; private set; }

    public string HtmlSource { get; private set; } = string.Empty;
    public string CssSelector { get; private set; } = string.Empty;
    public string? SelectorError { get; private set; }

    public CompactHtmlDocument? Document { get; private set; }
    public IReadOnlyList<CompactHtmlNode> MatchedNodes { get; private set; } = Array.Empty<CompactHtmlNode>();
    public HashSet<int> MatchedNodeIds { get; } = new();
    public HashSet<int> ExpandedNodeIds { get; } = new() { 0 };
    public int SelectedNodeId { get; private set; } = -1;

    public IReadOnlyList<ExtractedTable> ExtractedTables { get; private set; } = Array.Empty<ExtractedTable>();
    public IReadOnlyList<ExtractedLink> ExtractedLinks { get; private set; } = Array.Empty<ExtractedLink>();
    public PageMetadata? Metadata { get; private set; }
    public bool MarkdownUseReadability { get; set; } = true;
    public bool MarkdownIncludeFrontmatter { get; set; }
    public MarkdownDocumentResult? MarkdownResult { get; private set; }
    public string MarkdownPreview => MarkdownResult?.Markdown ?? string.Empty;

    public string SchemaItemSelector { get; set; } = "article.product-card";
    public string SchemaFieldsSpec { get; set; } = "title=.title\nprice=.price\nsku=.@data-sku";
    public SchemaExtractionResult? SchemaResult { get; private set; }

    // Telemetry
    public double ParseDurationUs { get; private set; }
    public double QueryDurationUs { get; private set; }
    public int NodeCount => Document?.NodeCount ?? 0;
    public int ElementCount => Document?.ElementCount ?? 0;
    public long TokenizerAllocBytes { get; private set; }

    // Robots & Crawl Simulator
    public string RobotsTxtInput { get; set; } = string.Empty;
    public string RobotsUserAgent { get; set; } = "GlacierScrape";
    public string RobotsTestPath { get; set; } = "/cart";
    public RobotsEvaluation? RobotsVerdict { get; private set; }

    public string CrawlSeedUrl { get; set; } = "https://sim.glaciersoftware.dev/";
    public int CrawlMaxPages { get; set; } = 10;
    public int CrawlMaxDepth { get; set; } = 2;
    public int CrawlConcurrency { get; set; } = 2;
    public int CrawlDelayMs { get; set; } = 25;
    public bool CrawlDiscoverSitemaps { get; set; }
    public bool CrawlUseBloomFilter { get; set; } = true;
    public bool IsCrawling { get; private set; }
    public CrawlReport? LastCrawlReport { get; private set; }

    // Sitemap & RSS/Atom Feed Parser Tester
    public string DiscoveryMode { get; set; } = "sitemap";
    public string DiscoveryXmlInput { get; set; } = """
        <?xml version="1.0" encoding="UTF-8"?>
        <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
          <url>
            <loc>https://sim.glaciersoftware.dev/</loc>
            <lastmod>2026-12-01</lastmod>
            <priority>1.0</priority>
          </url>
          <url>
            <loc>https://sim.glaciersoftware.dev/catalog</loc>
            <changefreq>daily</changefreq>
            <priority>0.8</priority>
          </url>
        </urlset>
        """;
    public SitemapDocument? ParsedSitemap { get; private set; }
    public FeedDocument? ParsedFeed { get; private set; }
    public string? DiscoveryError { get; private set; }

    // Help Drawer
    public bool IsHelpOpen { get; private set; }
    public string HelpSearchQuery { get; set; } = string.Empty;
    public string? CopyNotification { get; private set; }

    public ScrapeInspectorState(HttpClient? httpClient = null, HttpMessageHandler? customCrawlHandler = null, bool loadInitialSample = true)
    {
        _http = httpClient ?? new HttpClient();
        _customCrawlHandler = customCrawlHandler;
        if (loadInitialSample)
        {
            LoadSample("ecommerce");
        }
        ParseDiscoveryXml();
    }

    public void ToggleTheme()
    {
        Theme = Theme == "dark" ? "light" : "dark";
        NotifyChanged();
    }

    public void SetTheme(string theme)
    {
        Theme = theme == "light" ? "light" : "dark";
        NotifyChanged();
    }

    public void CycleZoom()
    {
        ZoomPercent = ZoomPercent switch
        {
            100 => 110,
            110 => 125,
            _ => 100
        };
        NotifyChanged();
    }

    public void SetZoom(int percent)
    {
        ZoomPercent = Math.Clamp(percent, 75, 175);
        NotifyChanged();
    }

    public void SetMainTab(string tab)
    {
        ActiveMainTab = tab;
        NotifyChanged();
    }

    public void SetRightTab(string tab)
    {
        ActiveRightTab = tab;
        NotifyChanged();
    }

    public void OpenHelp()
    {
        IsHelpOpen = true;
        NotifyChanged();
    }

    public void CloseHelp()
    {
        IsHelpOpen = false;
        NotifyChanged();
    }

    public void ToggleHelp()
    {
        IsHelpOpen = !IsHelpOpen;
        NotifyChanged();
    }

    public void LoadSample(string sampleId)
    {
        SamplePageDefinition sample = SampleHtmlCatalog.GetById(sampleId);
        SelectedSampleId = sample.Id;
        HtmlSource = sample.Html;
        CssSelector = sample.DefaultSelector;
        RobotsTxtInput = sample.SampleRobotsTxt;
        RobotsTestPath = sample.Id switch
        {
            "ecommerce" => "/cart",
            "financial" => "/reports/q4",
            "news" => "/news/dotnet-10-simd",
            _ => "/docs/"
        };
        if (sample.Id == "ecommerce")
        {
            SchemaItemSelector = "article.product-card";
            SchemaFieldsSpec = "title=.title\nprice=.price\nsku=@data-sku";
        }
        else if (sample.Id == "news")
        {
            SchemaItemSelector = "li.story";
            SchemaFieldsSpec = "headline=h3 a\nauthor=.author\nhref=h3 a@href";
        }
        else
        {
            SchemaItemSelector = string.Empty;
            SchemaFieldsSpec = "heading=h1\ndescription=meta[name=\"description\"]@content";
        }

        FetchStatus = $"Loaded sample: {sample.Title}";
        ReparseDocument();
        EvaluateRobots();
        NotifyChanged();
    }

    public void ClearHtml()
    {
        HtmlSource = string.Empty;
        CssSelector = string.Empty;
        Document = null;
        MatchedNodes = Array.Empty<CompactHtmlNode>();
        MatchedNodeIds.Clear();
        ExpandedNodeIds.Clear();
        ExpandedNodeIds.Add(0);
        SelectedNodeId = -1;
        ExtractedTables = Array.Empty<ExtractedTable>();
        ExtractedLinks = Array.Empty<ExtractedLink>();
        Metadata = null;
        MarkdownResult = null;
        SchemaResult = null;
        SelectorError = null;
        ParseDurationUs = 0;
        QueryDurationUs = 0;
        TokenizerAllocBytes = 0;
        FetchStatus = null;
        NotifyChanged();
    }

    public void SetHtmlSource(string html)
    {
        HtmlSource = html ?? string.Empty;
        if (string.IsNullOrWhiteSpace(HtmlSource))
        {
            ClearHtml();
            return;
        }
        ReparseDocument();
        NotifyChanged();
    }

    public void SetCssSelector(string selector)
    {
        CssSelector = selector ?? string.Empty;
        EvaluateSelector();
        NotifyChanged();
    }

    public void TestSelectorFromHelp(string selector)
    {
        if (string.IsNullOrWhiteSpace(HtmlSource))
        {
            LoadSample("ecommerce");
        }
        ActiveMainTab = "inspector";
        ActiveRightTab = "matches";
        CssSelector = selector;
        IsHelpOpen = false;
        EvaluateSelector();
        NotifyChanged();
    }

    public void ToggleExpandNode(int nodeId)
    {
        if (!ExpandedNodeIds.Add(nodeId))
            ExpandedNodeIds.Remove(nodeId);
        NotifyChanged();
    }

    public void SelectNode(int nodeId)
    {
        SelectedNodeId = nodeId;
        NotifyChanged();
    }

    public async Task FetchUrlAsync()
    {
        if (string.IsNullOrWhiteSpace(FetchUrl))
            return;

        if (!Uri.TryCreate(FetchUrl.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            FetchStatus = "Enter a valid http:// or https:// URL.";
            NotifyChanged();
            return;
        }

        IsFetching = true;
        FetchStatus = $"Fetching {uri.Host}...";
        NotifyChanged();

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.TryAddWithoutValidation("User-Agent", "GlacierScrapeInspector/1.0");
            using HttpResponseMessage resp = await _http.SendAsync(req);
            string body = await resp.Content.ReadAsStringAsync();
            HtmlSource = body;
            FetchStatus = $"HTTP {(int)resp.StatusCode} ({body.Length:N0} chars)";
            ReparseDocument();
        }
        catch (Exception ex)
        {
            FetchStatus = $"Fetch error: {ex.Message}";
        }
        finally
        {
            IsFetching = false;
            NotifyChanged();
        }
    }

    public void EvaluateSchemaPreview()
    {
        if (Document is null)
        {
            SchemaResult = null;
            return;
        }

        var fields = new List<ScrapeSchemaField>();
        foreach (string rawLine in SchemaFieldsSpec.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = rawLine.IndexOf('=');
            if (eq <= 0) continue;
            string name = rawLine[..eq].Trim();
            string rhs = rawLine[(eq + 1)..].Trim();
            string? attr = null;
            int atIdx = rhs.LastIndexOf('@');
            if (atIdx > 0 && !rhs[atIdx..].Contains(']'))
            {
                attr = rhs[(atIdx + 1)..].Trim();
                rhs = rhs[..atIdx].Trim();
            }
            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(rhs))
                fields.Add(new ScrapeSchemaField(name, rhs, attr));
        }

        try
        {
            var schema = new ScrapeSchema(string.IsNullOrWhiteSpace(SchemaItemSelector) ? null : SchemaItemSelector.Trim(), fields.ToArray());
            SchemaResult = StructuredExtractor.ExtractSchema(Document, schema);
        }
        catch
        {
            SchemaResult = null;
        }
        NotifyChanged();
    }

    public string ExportCsv()
    {
        if (ExtractedTables.Count > 0)
            return ExtractedTables[0].ToCsv();
        if (SchemaResult is not null)
            return SchemaResult.ToCsv();
        return string.Empty;
    }

    public string ExportJson()
    {
        if (SchemaResult is not null && SchemaResult.Records.Count > 0)
            return SchemaResult.ToJson();
        if (ExtractedTables.Count > 0)
            return ExtractedTables[0].ToJson();
        return "[]";
    }

    public string ExportMarkdown() => MarkdownPreview;

    public void RefreshMarkdownPreview()
    {
        if (Document is null)
        {
            MarkdownResult = null;
            NotifyChanged();
            return;
        }

        Uri.TryCreate(FetchUrl, UriKind.Absolute, out Uri? baseUri);
        MarkdownResult = HtmlToMarkdownConverter.ConvertWithMetadata(
            Document,
            new MarkdownOptions
            {
                BaseUri = baseUri,
                UseReadability = MarkdownUseReadability,
                IncludeYamlFrontmatter = MarkdownIncludeFrontmatter
            });
        NotifyChanged();
    }

    public void SetDiscoveryMode(string mode)
    {
        DiscoveryMode = mode == "feed" ? "feed" : "sitemap";
        if (DiscoveryMode == "feed" && !DiscoveryXmlInput.Contains("<rss", StringComparison.OrdinalIgnoreCase) && !DiscoveryXmlInput.Contains("<feed", StringComparison.OrdinalIgnoreCase))
        {
            DiscoveryXmlInput = """
                <?xml version="1.0" encoding="UTF-8"?>
                <rss version="2.0">
                  <channel>
                    <title>Glacier Engineering</title>
                    <link>https://glaciersoftware.dev</link>
                    <item>
                      <title>Glacier.Scrape 2.0 Release</title>
                      <link>https://glaciersoftware.dev/blog/scrape-v2</link>
                      <pubDate>Tue, 15 Dec 2026 10:00:00 GMT</pubDate>
                    </item>
                  </channel>
                </rss>
                """;
        }
        else if (DiscoveryMode == "sitemap" && !DiscoveryXmlInput.Contains("<urlset", StringComparison.OrdinalIgnoreCase) && !DiscoveryXmlInput.Contains("<sitemapindex", StringComparison.OrdinalIgnoreCase))
        {
            DiscoveryXmlInput = """
                <?xml version="1.0" encoding="UTF-8"?>
                <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
                  <url>
                    <loc>https://sim.glaciersoftware.dev/</loc>
                    <lastmod>2026-12-01</lastmod>
                    <priority>1.0</priority>
                  </url>
                </urlset>
                """;
        }
        ParseDiscoveryXml();
    }

    public void ParseDiscoveryXml()
    {
        DiscoveryError = null;
        try
        {
            if (DiscoveryMode == "feed")
            {
                ParsedFeed = FeedParser.Parse(DiscoveryXmlInput);
                ParsedSitemap = null;
            }
            else
            {
                ParsedSitemap = SitemapParser.Parse(DiscoveryXmlInput);
                ParsedFeed = null;
            }
        }
        catch (Exception ex)
        {
            DiscoveryError = ex.Message;
            ParsedSitemap = null;
            ParsedFeed = null;
        }
        NotifyChanged();
    }

    public string GenerateCSharpSnippet()
    {
        string sel = string.IsNullOrWhiteSpace(CssSelector) ? "div" : CssSelector.Replace("\"", "\\\"");
        return $$"""
            using Glacier.Scrape.Dom;
            using Glacier.Scrape.Extract;

            var doc = CompactHtmlDocument.Parse(html);
            var nodes = doc.QuerySelectorAll("{{sel}}");
            foreach (var node in nodes)
            {
                Console.WriteLine(node.Text);
            }
            """;
    }

    public void SetCopyNotification(string message)
    {
        CopyNotification = message;
        NotifyChanged();
    }

    public void EvaluateRobots()
    {
        RobotsTxtDocument doc = RobotsTxtParser.Parse(RobotsTxtInput);
        RobotsVerdict = doc.Evaluate(RobotsUserAgent, RobotsTestPath);
        NotifyChanged();
    }

    public async Task RunSimulatedCrawlAsync()
    {
        IsCrawling = true;
        NotifyChanged();

        try
        {
            var opts = new CrawlerOptions
            {
                UserAgent = RobotsUserAgent,
                MaxPages = Math.Clamp(CrawlMaxPages, 1, 50),
                MaxDepth = Math.Clamp(CrawlMaxDepth, 0, 5),
                MaxConcurrency = Math.Clamp(CrawlConcurrency, 1, 8),
                MinDelayPerHost = TimeSpan.FromMilliseconds(Math.Clamp(CrawlDelayMs, 0, 2000)),
                RespectRobotsTxt = true,
                SameHostOnly = true,
                DiscoverSitemaps = CrawlDiscoverSitemaps,
                UseBloomFilter = CrawlUseBloomFilter
            };

            HttpMessageHandler handler = _customCrawlHandler ?? new OfflineVirtualSiteHandler(RobotsTxtInput);
            using var crawler = new PoliteCrawler(opts, handler);
            LastCrawlReport = await crawler.CrawlAsync(CrawlSeedUrl);
        }
        finally
        {
            IsCrawling = false;
            NotifyChanged();
        }
    }

    private void ReparseDocument()
    {
        if (string.IsNullOrWhiteSpace(HtmlSource))
        {
            Document = null;
            return;
        }

        byte[] utf8 = Encoding.UTF8.GetBytes(HtmlSource);

        // Warmup once for JIT / tiering then measure steady-state 0 B tokenizer allocation
        var warmTok = new HtmlSpanTokenizer(utf8);
        while (warmTok.Read())
        {
            foreach (var _ in warmTok.EnumerateAttributes()) { }
        }

        long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
        var tok = new HtmlSpanTokenizer(utf8);
        while (tok.Read())
        {
            foreach (var _ in tok.EnumerateAttributes()) { }
        }
        TokenizerAllocBytes = GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;

        long t0 = Stopwatch.GetTimestamp();
        Document = CompactHtmlDocument.Parse(HtmlSource);
        long t1 = Stopwatch.GetTimestamp();
        ParseDurationUs = (t1 - t0) * 1_000_000.0 / Stopwatch.Frequency;

        ExpandedNodeIds.Clear();
        ExpandedNodeIds.Add(0);
        for (int id = 1; id < Document.NodeCount && ExpandedNodeIds.Count < 45; id++)
        {
            if (Document.GetKind(id) == CompactNodeKind.Element && Document.GetDepth(id) <= 3)
                ExpandedNodeIds.Add(id);
        }

        ExtractedTables = StructuredExtractor.ExtractTables(Document);
        ExtractedLinks = StructuredExtractor.ExtractLinks(Document);
        Metadata = StructuredExtractor.ExtractMetadata(Document);

        Uri.TryCreate(FetchUrl, UriKind.Absolute, out Uri? mdBaseUri);
        MarkdownResult = HtmlToMarkdownConverter.ConvertWithMetadata(
            Document,
            new MarkdownOptions
            {
                BaseUri = mdBaseUri,
                UseReadability = MarkdownUseReadability,
                IncludeYamlFrontmatter = MarkdownIncludeFrontmatter
            });

        EvaluateSelector();
        EvaluateSchemaPreview();
    }

    private void EvaluateSelector()
    {
        MatchedNodeIds.Clear();
        if (Document is null || string.IsNullOrWhiteSpace(CssSelector))
        {
            MatchedNodes = Array.Empty<CompactHtmlNode>();
            SelectorError = null;
            QueryDurationUs = 0;
            return;
        }

        if (!CssSelectorEngine.TryCompile(CssSelector.Trim(), out CompiledCssSelector? compiled, out string? error) || compiled is null)
        {
            MatchedNodes = Array.Empty<CompactHtmlNode>();
            SelectorError = error;
            QueryDurationUs = 0;
            return;
        }

        SelectorError = null;
        long q0 = Stopwatch.GetTimestamp();
        IReadOnlyList<CompactHtmlNode> hits = Document.QuerySelectorAll(compiled);
        long q1 = Stopwatch.GetTimestamp();
        QueryDurationUs = (q1 - q0) * 1_000_000.0 / Stopwatch.Frequency;

        MatchedNodes = hits;
        foreach (CompactHtmlNode node in hits)
        {
            MatchedNodeIds.Add(node.NodeId);
        }

        if (hits.Count > 0 && !MatchedNodeIds.Contains(SelectedNodeId))
        {
            SelectedNodeId = hits[0].NodeId;
        }
    }

    private void NotifyChanged() => Changed?.Invoke();

    private sealed class OfflineVirtualSiteHandler : HttpMessageHandler
    {
        private readonly string _robots;

        public OfflineVirtualSiteHandler(string robots)
        {
            _robots = string.IsNullOrWhiteSpace(robots) ? SampleHtmlCatalog.Pages[0].SampleRobotsTxt : robots;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri?.AbsolutePath ?? "/";
            if (path.Equals("/robots.txt", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_robots, Encoding.UTF8, "text/plain")
                });
            }

            string html = path switch
            {
                "/" => """
                    <html><head><title>Sim Root</title></head><body>
                    <a href="/catalog">Catalog</a>
                    <a href="/news">News</a>
                    <a href="/cart">Cart (Disallowed)</a>
                    </body></html>
                    """,
                "/catalog" => SampleHtmlCatalog.Pages[0].Html,
                "/news" => SampleHtmlCatalog.Pages[2].Html,
                "/docs" => SampleHtmlCatalog.Pages[3].Html,
                "/sitemap.xml" => """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
                      <url><loc>https://sim.glaciersoftware.dev/catalog</loc></url>
                      <url><loc>https://sim.glaciersoftware.dev/docs</loc></url>
                    </urlset>
                    """,
                _ => $"<html><head><title>Page {WebUtility.HtmlEncode(path)}</title></head><body><h1>{WebUtility.HtmlEncode(path)}</h1></body></html>"
            };

            string mediaType = path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ? "application/xml" : "text/html";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, mediaType)
            });
        }
    }
}
