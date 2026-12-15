# Glacier.Scrape v2.0.0 Upgrade Plan

**Target Version:** `2.0.0` (from `1.1.0`)  
**Branch:** `feat/v2-major-upgrade`  
**Target Framework & AOT:** `.NET 10.0`, `IsAotCompatible=true`, `EnableTrimAnalyzer=true`, `EnableAotAnalyzer=true`, zero `System.Reflection` in `src/`, zero external NuGet dependencies in core `Glacier.Scrape`.

---

## 1. Compatibility & Architectural Invariants

1. **100% v1.1.0 Backward Compatibility:**
   - All existing public types and signatures in `Glacier.Scrape.Html`, `Glacier.Scrape.Dom`, `Glacier.Scrape.Selectors`, `Glacier.Scrape.Extract`, `Glacier.Scrape.Crawl`, `Glacier.Scrape.Sanitization`, and `Glacier.Scrape.Samples` remain intact with identical behavior and defaults.
   - `HtmlSpanTokenizer` and `HtmlCharSpanTokenizer` retain `0 B` steady-state heap allocation.
   - `TextSanitizer` retains `PreservePolicyNotices = true` as the default.
2. **Zero External Dependencies in Core & CLI:**
   - `Glacier.Scrape` and `Glacier.Scrape.Cli` depend strictly on the .NET 10 BCL (`System.Xml.XmlReader`, `System.Net.WebSockets.ClientWebSocket`, `System.Text.Json` source generation, `System.IO.Compression.GZipStream`, `System.IO.Hashing` / managed bit ops).
3. **Native AOT & Analyzer Compliance:**
   - `Glacier.Scrape.csproj` and `Glacier.Scrape.Cli.csproj` set `<IsAotCompatible>true</IsAotCompatible>`, `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>`, and `<EnableAotAnalyzer>true</EnableAotAnalyzer>` with `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`.
   - Zero `System.Reflection` or unannotated `JsonSerializer` calls anywhere in `src/`.
4. **Headless CI Safety:**
   - All CDP browser rendering tests use an in-process loopback WebSocket server speaking RFC 6455 frames and CDP JSON-RPC; optional local Chromium probe tests are gated behind explicit environment opt-in and never hang or fail on browser-less CI runners.

---

## 2. Workstreams & Public API Design

### 2.1 Readability Scoring, Boilerplate Stripping & RAG-Ready Markdown (`Glacier.Scrape.Extract`)

- **`ReadabilityOptions`**
  - `bool StripBoilerplate { get; set; } = true;`
  - `bool PreservePolicyNotices { get; set; } = true;`
  - `bool RemoveStealthUnicode { get; set; } = true;`
  - `int MinTextLength { get; set; } = 25;`
  - `double MaxLinkDensity { get; set; } = 0.55;`
- **`ExtractedContent`**
  - `string? Title`, `string? Byline`, `string? PublishedDate`, `string? SiteName`, `string? Language`, `string? Excerpt`
  - `int MainNodeId` (`0` if whole document fallback)
  - `double ReadabilityScore`
  - `string PlainText`, `string CleanHtml`
  - `TextSanitizationResult Sanitization`
- **`ContentExtractor` (static)**
  - `ExtractedContent ExtractMainContent(CompactHtmlDocument doc, ReadabilityOptions? options = null, Uri? baseUri = null)`
  - Scores block candidates (`article`, `main`, `section`, `div`, `p`, `pre`, `blockquote`, `td`) over `CompactHtmlDocument` node IDs using:
    - Tag base score (`article`/`main` boost, `nav`/`aside`/`footer`/`header`/`form` penalties).
    - Positive/negative `id` & `class` keyword weighting (`article`, `content`, `main`, `post`, `entry`, `markdown` vs `nav`, `footer`, `sidebar`, `menu`, `banner`, `ad`, `comment`, `cookie`, `popup`, `breadcrumb`).
    - Text length, comma/punctuation density, and anchor link-density penalty (`anchorChars / totalChars`).
    - Ancestor propagation (1.0x to parent, 0.5x to grandparent) and subtree boilerplate pruning (removing `script`, `style`, `noscript`, `svg`, `template`, `iframe`, `nav`, `aside`, `footer`, hidden attributes `hidden` / `aria-hidden="true"` / inline `display:none` or `visibility:hidden`).
    - Metadata extraction for title, byline (`meta[name=author]`, `.author`, `[rel=author]`), published date (`article:published_time`, `time[datetime]`), site name (`og:site_name`), and `lang` attribute.
    - Passes extracted text through `TextSanitizer.Sanitize(...)` honoring `PreservePolicyNotices`.
- **`MarkdownOptions`**
  - `Uri? BaseUri { get; set; }`
  - `bool UseReadability { get; set; } = false;`
  - `ReadabilityOptions? ReadabilityOptions { get; set; }`
  - `bool IncludeYamlFrontmatter { get; set; } = false;`
  - `bool IncludeImages { get; set; } = true;`
  - `bool IncludeLinks { get; set; } = true;`
  - `bool PreserveTablesAsGfm { get; set; } = true;`
  - `bool StripBoilerplateTags { get; set; } = true;`
- **`MarkdownDocumentResult`**
  - `string Markdown`, `PageMetadata Metadata`, `ExtractedContent? Content`, `TextSanitizationResult Sanitization`
- **`HtmlToMarkdownConverter` (static)**
  - `string Convert(CompactHtmlDocument doc, MarkdownOptions? options = null)`
  - `string ConvertNode(CompactHtmlDocument doc, int nodeId, MarkdownOptions? options = null)`
  - `MarkdownDocumentResult ConvertWithMetadata(CompactHtmlDocument doc, MarkdownOptions? options = null)`
  - Supports headings (`h1`–`h6`), paragraphs, `<br>`, `<hr>`, emphasis (`strong`/`b`, `em`/`i`, `del`/`s`), inline `<code>`, fenced `<pre><code>` with language-class extraction (`language-*` / `lang-*`), nested `<ul>`/`<ol>` lists, `<blockquote>`, GFM tables (reusing `StructuredExtractor` cell/colspan normalization), `[text](resolved-url)` links, `![alt](resolved-src)` images, and YAML frontmatter (`title`, `description`, `canonical_url`, `author`, `published`, `site_name`, `policy_notice_detected`).
- **Convenience Additions on Existing Types (non-breaking):**
  - `StructuredExtractor.ExtractMainContent(...)` and `StructuredExtractor.ToMarkdown(...)`.
  - `CompactHtmlNode.ToMarkdown(MarkdownOptions? options = null)`.

### 2.2 Sitemap & RSS/Atom Feed Discovery (`Glacier.Scrape.Crawl`)

- **`SitemapEntry` / `SitemapIndexEntry` / `SitemapKind` / `SitemapDocument`**
  - `SitemapKind`: `UrlSet`, `SitemapIndex`
  - `SitemapEntry(string Loc, DateTimeOffset? LastModified, string? ChangeFrequency, double? Priority)`
  - `SitemapIndexEntry(string Loc, DateTimeOffset? LastModified)`
  - `SitemapDocument(SitemapKind Kind, IReadOnlyList<SitemapEntry> Urls, IReadOnlyList<SitemapIndexEntry> ChildSitemaps)`
- **`SitemapParser` (static)**
  - `SitemapDocument Parse(string xml)`
  - `SitemapDocument Parse(Stream stream, bool isGzipped = false)`
  - Streaming `XmlReader` with `DtdProcessing.Prohibit` (XXE-safe, zero reflection). Handles XML namespaces and `.xml.gz` decompression via `GZipStream`.
  - `Task<IReadOnlyList<SitemapEntry>> FetchAndExpandAsync(Uri sitemapUri, HttpClient http, int maxDepth = 2, int maxEntries = 10_000, CancellationToken ct = default)`
- **`FeedKind` / `FeedItem` / `FeedDocument` / `FeedLink`**
  - `FeedKind`: `Rss`, `Atom`
  - `FeedItem(string Title, string? Link, string? Id, DateTimeOffset? Published, DateTimeOffset? Updated, string? Author, string? Summary, string? Content, IReadOnlyList<string> Categories)`
  - `FeedDocument(FeedKind Kind, string Title, string? Link, string? Description, DateTimeOffset? Updated, IReadOnlyList<FeedItem> Items)`
  - `FeedLink(string Url, string? Title, string? MimeType)`
- **`FeedParser` (static)**
  - `FeedDocument Parse(string xml)`
  - `FeedDocument Parse(Stream stream)`
  - `IReadOnlyList<FeedLink> DiscoverFeedLinks(CompactHtmlDocument doc, Uri? baseUri = null)` — scans `<link rel="alternate">` for RSS, Atom, and JSON feed types.

### 2.3 Persistent Resumable Crawl Frontier, Conditional HTTP Caching & Bloom Dedup (`Glacier.Scrape.Crawl`)

- **`CrawlFrontierItem(string Url, int Depth)`**
- **`HttpCacheEntry(string? ETag, string? LastModified, DateTimeOffset LastCrawledUtc, int LastStatusCode)`**
- **`ICrawlFrontier`**
  - `int PendingCount { get; }`, `int VisitedCount { get; }`
  - `bool TryEnqueue(CrawlFrontierItem item)` (deduplicates via visited/bloom)
  - `bool TryDequeue(out CrawlFrontierItem item)`
  - `bool IsVisited(string canonicalUrl)`
  - `void MarkVisited(string canonicalUrl, HttpCacheEntry? cacheEntry = null)`
  - `bool TryGetCacheEntry(string canonicalUrl, out HttpCacheEntry entry)`
  - `Task SaveCheckpointAsync(CancellationToken ct = default)`
  - `Task LoadCheckpointAsync(CancellationToken ct = default)`
- **`UrlBloomFilter`**
  - Fixed-bit-array Bloom filter (`ulong[]` bitset) with double hashing (`k` hash probes over UTF-8 canonical URL bytes), configurable capacity & false-positive rate (`0.001` default), binary serialization support (`WriteTo`/`ReadFrom`), and zero-reflection execution.
- **`InMemoryCrawlFrontier` & `PersistentCrawlFrontier`**
  - `InMemoryCrawlFrontier(bool useBloomFilter = false, int bloomCapacity = 100_000, double bloomFalsePositiveRate = 0.001)`
  - `PersistentCrawlFrontier(string checkpointPath, bool useBloomFilter = false, int bloomCapacity = 100_000)`
  - Atomic binary checkpoint format (`GLSF` v1 magic header + `BinaryWriter`/`BinaryReader` storing bloom filter words if enabled, visited URLs + `HttpCacheEntry` records, and pending queue items; writes to `.tmp` and replaces target atomically).
- **`UrlCanonicalizationOptions`**
  - `bool StripTrackingParameters { get; set; } = false;` (`utm_*`, `fbclid`, `gclid`, `mc_cid`, `mc_eid`)
  - `bool SortQueryParameters { get; set; } = false;`
  - `bool StripWwwPrefix { get; set; } = false;`
  - Preserves `PoliteCrawler.CanonicalizeUrl(Uri)` exact v1.1.0 behavior; adds `PoliteCrawler.CanonicalizeUrl(Uri uri, UrlCanonicalizationOptions? options)`.
- **PoliteCrawler & CrawlerOptions Enhancements (additive, v1.1.0 defaults unchanged):**
  - `CrawlerOptions`: `ICrawlFrontier? Frontier`, `string? CheckpointPath`, `int CheckpointIntervalPages = 10`, `bool EnableConditionalRequests = true`, `bool DiscoverSitemaps = false`, `bool UseBloomFilter = false`, `UrlCanonicalizationOptions? CanonicalizationOptions`, `IPageRenderer? PageRenderer`.
  - `CrawledPage`: adds `bool IsNotModified { get; init; }`, `string? ETag { get; init; }`, `string? LastModified { get; init; }`, `bool RenderedWithBrowser { get; init; }`.
  - `CrawledPage.Succeeded` becomes `Error is null && StatusCode is >= 200 and < 400` (`304` already satisfies `>= 200 and < 400`!).
  - `PoliteCrawler` sends `If-None-Match` / `If-Modified-Since` when `EnableConditionalRequests` is true and the frontier holds a prior `HttpCacheEntry`, handles `304 Not Modified` without failing or re-parsing, expands `robots.txt` `Sitemap:` directives when `DiscoverSitemaps` is true, and checkpoints periodically + on completion/cancellation.

### 2.4 Managed Chrome DevTools Protocol Renderer (`Glacier.Scrape.Browser`)

- **`IPageRenderer`**
  - `Task<RenderedPageResult> RenderAsync(string url, PageRenderOptions? options = null, CancellationToken ct = default)`
- **`PageRenderOptions` / `RenderedPageResult`**
  - `TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(20);`
  - `TimeSpan SettleDelay { get; set; } = TimeSpan.FromMilliseconds(250);`
  - `string? WaitForSelector { get; set; }`
  - `string? UserAgent { get; set; }`
  - `IReadOnlyDictionary<string, string>? ExtraHeaders { get; set; }`
  - `RenderedPageResult(string RequestedUrl, string FinalUrl, string Html, string? Title, double ElapsedMs)`
- **`CdpConnectionOptions`**
  - `Uri? WebSocketEndpoint { get; set; }` (`ws://127.0.0.1:9222/devtools/page/...`)
  - `Uri? HttpEndpoint { get; set; }` (`http://127.0.0.1:9222` — discovers or opens target tab via `/json/list` or `/json/version`)
  - `string? BrowserExecutablePath { get; set; }` (optional headless launch with `--headless=new --remote-debugging-port=0` and clean process teardown on `DisposeAsync`)
  - `TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);`
- **`CdpPageRenderer : IPageRenderer, IAsyncDisposable`**
  - Pure BCL `ClientWebSocket` + `HttpClient` + `[JsonSerializable]` `CdpJsonContext` (`System.Text.Json` source generation, zero reflection).
  - Implements CDP command/response correlation by integer `id`, `Page.enable`, `Runtime.enable`, `Network.setExtraHTTPHeaders`, `Emulation.setUserAgentOverride`, `Page.navigate`, `Page.loadEventFired` event waiting, `WaitForSelector` polling via `Runtime.evaluate`, and `document.documentElement.outerHTML` + `document.title` + `window.location.href` extraction.
  - `static string? TryFindBrowserExecutable()` probes standard Windows/Linux/macOS Chrome/Edge/Chromium install paths safely without throwing.

### 2.5 CLI (`Glacier.Scrape.Cli`) & Desktop Inspector (`Glacier.Scrape.App`)

- **CLI (`glacier-scrape` v2.0.0):**
  - New commands: `markdown` (`md`), `sitemap`, `feed`, `render`.
  - Extended `crawl` options: `--checkpoint <file>`, `--discover-sitemaps`, `--no-conditional`, `--bloom`.
- **Desktop Inspector (`Glacier.Scrape.App` v2.0.0):**
  - New `Markdown & Readability` right subtab with toggles for Readability boilerplate stripping and YAML frontmatter, readability score pill, Markdown preview, and clipboard copy button.
  - Updated `Crawl Simulator & Robots.txt` view with conditional caching/frontier checkpoint summary and interactive Sitemap / RSS-Atom Feed XML parser tester.

---

## 3. Verification & Documentation Plan

- **Tests (`tests/Glacier.Scrape.Tests/V2UpgradeTests.cs` + UI/CLI tests):**
  - Readability scoring & boilerplate stripping across multi-section articles, nav/footer/ad noise, hidden elements, and `TextSanitizer` policy-notice preservation.
  - HTML-to-Markdown conversion for headings, lists, nested lists, fenced code blocks with languages, GFM tables (including `colspan`), links, images, and YAML frontmatter.
  - `SitemapParser` (URL sets, sitemap indexes, gzip streams, XXE/DTD rejection) and `FeedParser` (RSS 2.0, Atom 1.0, HTML `<link rel="alternate">` feed discovery).
  - `PersistentCrawlFrontier` binary checkpoint save/resume roundtrip, `UrlBloomFilter`, URL canonicalization options, and `PoliteCrawler` conditional `ETag` / `If-Modified-Since` -> `304 Not Modified` handling via loopback/mock `HttpMessageHandler`.
  - `CdpPageRenderer` tested end-to-end against an in-process loopback RFC 6455 WebSocket mock CDP server (target discovery via HTTP `/json/list`, `Page.navigate`, `Page.loadEventFired`, `WaitForSelector`, `Runtime.evaluate`), plus optional guarded local browser test.
  - CLI tests for `markdown`, `sitemap`, `feed`, `render`, and `crawl --checkpoint` / `--bloom` / `--discover-sitemaps`.
  - `ScrapeInspectorUiTests` & `UiChromeAndA11yAuditTests` updated for the new Markdown subtab and Crawl Sitemap/Feed tester.
- **Benchmarks (`benchmarks/Glacier.Scrape.Benchmarks/Program.cs`):**
  - Add Release BenchmarkDotNet benchmarks for `ExtractMainContent`, `ConvertToMarkdown`, `ParseSitemapXml`, and `UrlBloomFilterContains`.
- **Docs Updated:**
  - `README.md`, `CHANGELOG.md`, `BENCHMARKS.md`, `ARCHITECTURE.md`, `USAGE.md`, `docs/reference/api_surface.md`, `docs/reference/cli_arguments.md`, `docs/how-to/extract_tables_and_schemas.md`, `docs/how-to/polite_crawling_and_robots.md`, `docs/explanation/architecture_rationale.md`, `docs/tutorials/01_getting_started.md`, and `docs/V2_UPGRADE_PLAN.md`.
