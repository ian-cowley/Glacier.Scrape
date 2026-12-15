# Reference: Glacier.Scrape Public API Surface

---

## `Glacier.Scrape.Html`

### `HtmlSpanTokenizer` (`ref struct`)
- `HtmlSpanTokenizer(ReadOnlySpan<byte> html)` — Constructs a zero-allocation UTF-8 HTML5 scanner.
- `bool Read()` — Advances to the next token (`StartTag`, `EndTag`, `SelfClosingTag`, `Text`, `Comment`, `DocType`, `CData`).
- `HtmlTokenKind Kind` — Token category of the current slice.
- `ReadOnlySpan<byte> Name` — Element tag name slice for tag tokens.
- `ReadOnlySpan<byte> RawAttributes` — Unparsed attribute slice inside the tag.
- `ReadOnlySpan<byte> Value` — Text, comment, doctype, or CDATA slice.
- `HtmlAttributeEnumerator EnumerateAttributes()` — Yields `HtmlAttributeSpan` slices without allocation.

### `HtmlCharSpanTokenizer` (`ref struct`)
- `HtmlCharSpanTokenizer(ReadOnlySpan<char> html)` — Zero-allocation UTF-16 character span scanner with identical semantics.

### `HtmlEntityDecoder` (`static class`)
- `int Decode(ReadOnlySpan<byte> input, Span<byte> destination)` — Decodes named, decimal, and hex entities into UTF-8 bytes.
- `int Decode(ReadOnlySpan<char> input, Span<char> destination)` — Decodes entities into UTF-16 chars.
- `string DecodeToString(ReadOnlySpan<char> input)` — Returns a decoded string.

---

## `Glacier.Scrape.Dom`

### `CompactHtmlDocument` & `CompactHtmlNode`
- `static CompactHtmlDocument Parse(string html)`
- `static CompactHtmlDocument Parse(ReadOnlySpan<char> html)`
- `static CompactHtmlDocument Parse(ReadOnlySpan<byte> utf8Html)`
- `int NodeCount`, `int ElementCount`, `int RootIndex`, `string Text`
- `ReadOnlySpan<char> GetTagName(int nodeId)`
- `string? GetAttribute(int nodeId, ReadOnlySpan<char> name)`
- `bool TryGetAttribute(int nodeId, ReadOnlySpan<char> name, out ReadOnlySpan<char> value)`
- `bool HasClass(int nodeId, ReadOnlySpan<char> className)`
- `CompactHtmlNode? QuerySelector(string selector)`
- `IReadOnlyList<CompactHtmlNode> QuerySelectorAll(string selector)`
- `string CompactHtmlNode.ToMarkdown(MarkdownOptions? options = null)` *(v2.0.0)*

---

## `Glacier.Scrape.Selectors`

### `CssSelectorEngine`
- `static CompiledCssSelector Compile(string selector)` — Compiles and caches a CSS selector list.
- `static bool TryCompile(string selector, out CompiledCssSelector? compiled, out string? error)`

### Supported Selector Grammar
- Type (`div`), universal (`*`), ID (`#id`), class (`.cls`).
- Attributes: `[a]`, `[a=v]`, `[a^=v]`, `[a$=v]`, `[a*=v]`, `[a~=v]`, `[a|=v]` with optional `i`/`s` flags.
- Combinators: descendant (` `), child (`>`), adjacent (`+`), general sibling (`~`), union (`,`).
- Pseudo-classes: `:first-child`, `:last-child`, `:only-child`, `:nth-child(an+b)`, `:empty`, `:not(...)`.

---

## `Glacier.Scrape.Extract`

### `StructuredExtractor`
- `IReadOnlyList<ExtractedTable> ExtractTables(CompactHtmlDocument doc, string tableSelector = "table")`
- `IReadOnlyList<ExtractedLink> ExtractLinks(CompactHtmlDocument doc, Uri? baseUri = null)`
- `PageMetadata ExtractMetadata(CompactHtmlDocument doc, Uri? baseUri = null)`
- `SchemaExtractionResult ExtractSchema(CompactHtmlDocument doc, ScrapeSchema schema)`
- `ExtractedContent ExtractMainContent(CompactHtmlDocument doc, ReadabilityOptions? options = null, Uri? baseUri = null)` *(v2.0.0)*
- `string ToMarkdown(CompactHtmlDocument doc, MarkdownOptions? options = null)` *(v2.0.0)*

### `ContentExtractor` & `HtmlToMarkdownConverter` *(v2.0.0)*
- `ExtractedContent ContentExtractor.ExtractMainContent(CompactHtmlDocument doc, ReadabilityOptions? options = null, Uri? baseUri = null)` — Scores block candidates, strips boilerplate/hidden nodes, extracts metadata (`Title`, `Byline`, `PublishedDate`, `SiteName`, `Language`, `Excerpt`), and applies `TextSanitizer`.
- `string HtmlToMarkdownConverter.Convert(CompactHtmlDocument doc, MarkdownOptions? options = null)` — Renders headings, fenced code blocks with language hints, GFM tables, nested lists, blockquotes, resolved links/images, and optional YAML frontmatter.
- `string HtmlToMarkdownConverter.ConvertNode(CompactHtmlDocument doc, int nodeId, MarkdownOptions? options = null)`
- `MarkdownDocumentResult HtmlToMarkdownConverter.ConvertWithMetadata(CompactHtmlDocument doc, MarkdownOptions? options = null)`

---

## `Glacier.Scrape.Crawl`

### `RobotsTxtParser` & `PoliteCrawler`
- `RobotsTxtDocument RobotsTxtParser.Parse(string content)`
- `RobotsEvaluation RobotsTxtDocument.Evaluate(string userAgent, string pathAndQuery)`
- `Task<CrawlReport> PoliteCrawler.CrawlAsync(string seedUrl, CancellationToken cancellationToken = default)`
- `static string PoliteCrawler.CanonicalizeUrl(Uri uri)`
- `static string PoliteCrawler.CanonicalizeUrl(Uri uri, UrlCanonicalizationOptions? options)` *(v2.0.0)*

### `SitemapParser` & `FeedParser` *(v2.0.0)*
- `SitemapDocument SitemapParser.Parse(string xml)` / `Parse(Stream stream, bool isGzipped = false)`
- `Task<IReadOnlyList<SitemapEntry>> SitemapParser.FetchAndExpandAsync(Uri sitemapUri, HttpClient httpClient, int maxDepth = 2, int maxEntries = 10_000, CancellationToken cancellationToken = default)`
- `FeedDocument FeedParser.Parse(string xml)` / `Parse(Stream stream)`
- `IReadOnlyList<FeedLink> FeedParser.DiscoverFeedLinks(CompactHtmlDocument doc, Uri? baseUri = null)`

### `ICrawlFrontier`, `PersistentCrawlFrontier` & `UrlBloomFilter` *(v2.0.0)*
- `ICrawlFrontier` — Pluggable queue/visited/cache abstraction (`InMemoryCrawlFrontier`, `PersistentCrawlFrontier` with atomic `GLSF` v1 binary checkpointing).
- `UrlBloomFilter` — Fixed-memory double-hashing Bloom filter with `WriteTo`/`ReadFrom` binary serialization.
- `CrawlerOptions` v2 properties: `Frontier`, `CheckpointPath`, `CheckpointIntervalPages`, `EnableConditionalRequests`, `DiscoverSitemaps`, `UseBloomFilter`, `CanonicalizationOptions`, `PageRenderer`, `PageRenderOptions`.

---

## `Glacier.Scrape.Browser` *(v2.0.0)*

### `IPageRenderer` & `CdpPageRenderer`
- `Task<RenderedPageResult> RenderAsync(string url, PageRenderOptions? options = null, CancellationToken cancellationToken = default)` — Managed `ClientWebSocket` + source-generated JSON Chrome DevTools Protocol renderer supporting `WaitForSelector`, `SettleDelay`, `UserAgent`, `ExtraHeaders`, and `EvaluateScriptAsync`.
- `static string? CdpPageRenderer.TryFindBrowserExecutable()` — Probes standard OS paths for Chrome/Edge/Chromium without throwing.

---

## `Glacier.Scrape.Sanitization`

### `TextSanitizer` (`static class`)
- `static bool IsStealthControlChar(int codePoint)` — Identifies zero-width, directional formatting, BOM, and soft-hyphen scalar values.
- `static TextSanitizationResult Sanitize(string input, TextSanitizationOptions? options = null)` — Strips stealth control characters with SIMD `SearchValues<char>` and surfaces content-policy findings.

### `TextSanitizationOptions`, `TextSanitizationResult`, `SanitizationFinding`, and `SanitizationCategory`
- `TextSanitizationOptions` — Controls `RemoveStealthUnicode` (`true`), `DetectPolicyNotices` (`true`), and `PreservePolicyNotices` (`true` by default so detected opt-out notices remain in extracted text unless the caller opts out).
- `SanitizationFinding(SanitizationCategory Category, string Description, string Preview, bool Removed)` — Structured audit record for removed traps and preserved or omitted notices.
- `SanitizationCategory` — Enumerates `StealthUnicode`, `HiddenDomElement`, `ClipboardHijackScript`, `InvisiblePdfText`, `MicroFontText`, `TransparentText`, `SameColorText`, and `PolicyNotice`.
- `TextSanitizationResult(string SanitizedText, IReadOnlyList<SanitizationFinding> Findings, bool PolicyNoticeDetected)` — Returns sanitized output alongside structured audit metadata.
