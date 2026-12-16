# Glacier.Scrape User Manual

This manual covers zero-allocation HTML5 tokenization, Structure-of-Arrays DOM querying, Readability extraction, RAG-ready Markdown conversion, resumable crawling, managed CDP rendering, CLI usage, and `Glacier Scrape Inspector`.

---

## 1. HTML5 Tokenization and Compact SoA DOM

`HtmlSpanTokenizer` (UTF-8 `ReadOnlySpan<byte>`) and `HtmlCharSpanTokenizer` (UTF-16 `ReadOnlySpan<char>`) are stack-only `ref struct` scanners backed by `SearchValues<T>`. They scan gigabytes of markup with `0 B` steady-state heap allocations.

- Call `CompactHtmlDocument.Parse(html)` for a flat Structure-of-Arrays (SoA) node tree with zero per-element dictionaries.
- Query elements with `doc.QuerySelectorAll("article.card > a.title[href^='https']")` or pre-compile hot selectors with `CssSelectorEngine.TryCompile`.

---

## 2. Tables, Schemas, and Metadata Extraction

- `StructuredExtractor.ExtractTables(doc)` resolves `colspan`/`rowspan` cells and exports `.ToCsv()`, `.ToJson()`, or `.ToJsonLines()`.
- `StructuredExtractor.ExtractMetadata(doc, baseUri)` extracts `<title>`, `<meta>`, canonical links, OpenGraph tags, and JSON-LD blocks.
- `StructuredExtractor.ExtractSchema(doc, schema)` maps repeating container selectors into typed record sets.

---

## 3. Readability, Markdown, and Text Sanitization

`ContentExtractor.ExtractMainContent(doc, options, baseUri)` scores DOM containers, strips navigation, footers, hidden traps (`display: none`), and cookie banners, and returns `ExtractedContent` (`Title`, `Byline`, `PublishedDate`, `ReadabilityScore`, `PlainText`, `Sanitization`).

`HtmlToMarkdownConverter.ConvertWithMetadata(doc, options)` emits clean GitHub-Flavored Markdown with optional YAML frontmatter:

- Set `UseReadability = true` to focus on the main article subtree.
- Set `IncludeYamlFrontmatter = true` to prepend title, author, canonical URL, and policy-notice metadata.
- `TextSanitizer` strips zero-width and bidirectional stealth Unicode characters while preserving copyright and AI-training opt-out notices (`PreservePolicyNotices = true`).

---

## 4. Discovery, Resumable Frontier, and Polite Crawling

| Component | Purpose | Key Detail |
| :--- | :--- | :--- |
| `RobotsTxtParser` | RFC 9309 rule evaluation | Supports `Allow`, `Disallow`, `Crawl-delay`, and `Sitemap:` |
| `SitemapParser` | Parse `<urlset>` and `<sitemapindex>` | Streaming XXE-safe `XmlReader` (`SitemapKind.UrlSet` / `SitemapIndex`) |
| `FeedParser` | Parse RSS 2.0/1.0 and Atom 1.0 | `FeedParser.Parse(xml)` plus HTML `<link rel="alternate">` discovery |
| `UrlBloomFilter` | Fixed-memory URL deduplication | Double-hashing probe (`0 B` steady-state query) |
| `PersistentCrawlFrontier` | Binary `GLSF` v1 checkpoint frontier | `SaveCheckpointAsync` / `LoadCheckpointAsync` + `HttpCacheEntry` (`ETag` / `Last-Modified`) |
| `PoliteCrawler` | Rate-limited concurrent crawler | Respects `robots.txt`, per-host delays, and HTTP `304 Not Modified` |

---

## 5. Managed CDP SPA Rendering (`CdpPageRenderer`)

When a target site serves an empty `<div id="app"></div>` shell and delegates the actual HTML to 4 MB of JavaScript, `CdpPageRenderer` connects over `ClientWebSocket` using source-generated JSON (`CdpJsonContext`, Native AOT compatible) without Playwright or Puppeteer dependencies:

- Point `CdpConnectionOptions.HttpEndpoint` or `WebSocketEndpoint` at a running browser DevTools port, or let `TryFindBrowserExecutable()` locate Chrome or Edge locally.
- Pass `PageRenderOptions` (`WaitForSelector`, `SettleDelay`, `Timeout`, `UserAgent`, `ExtraHeaders`) to `RenderAsync(url, options)`.
- Call `rendered.ParseDocument()` to feed the hydrated DOM directly into `StructuredExtractor` or `HtmlToMarkdownConverter`.

---

## 6. CLI and Desktop Inspector

Run CLI commands:

```powershell
dotnet run --project src/Glacier.Scrape.Cli -- select sample:ecommerce ".product-card .price" --json
dotnet run --project src/Glacier.Scrape.Cli -- markdown sample:news --readability --frontmatter
dotnet run --project src/Glacier.Scrape.Cli -- bench
```

Launch `Glacier Scrape Inspector`:

```powershell
dotnet run --project src/Glacier.Scrape.App/Glacier.Scrape.App.csproj -c Release
```

| Shortcut | Action |
| :--- | :--- |
| `Ctrl+L` | Focus CSS selector bar |
| `F1` or `?` | Open Help Drawer & CSS selector cheatsheet |
| `Escape` | Close Help Drawer |
