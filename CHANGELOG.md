# Changelog

All notable changes to `Glacier.Scrape` are documented in this file.

## Unreleased

### Added
- **Zero-Cloud Native AOT MCP Server (`Glacier.Scrape.Mcp.ScrapeMcpServer`):** Stdio JSON-RPC `2024-11-05` server exposing `scrape_markdown`, `map_site`, `select_css`, `extract_tables`, `sanitize_html`, and `ping`, SSRF-guarded by default via `SsrfGuard` (`--allow-loopback` opt-in for local testing).
- **CLI `mcp` Command:** Added `glacier-scrape mcp [--allow-loopback]` in `CliApplication`.

## [2.0.0] - 2026-12-15

### Added
- **Readability & Main-Content Extraction (`Glacier.Scrape.Extract.ContentExtractor`):**
  - `ExtractMainContent` scores DOM candidates over `CompactHtmlDocument` using tag weights, `id`/`class`/`role` hints, comma/punctuation density, and anchor link-density penalties while stripping boilerplate (`nav`, `aside`, `footer`, `form`, cookie/ad containers, hidden elements, `script`, `style`, `svg`).
  - Integrates with `TextSanitizer` (preserving AI/copyright policy notices by default via `PreservePolicyNotices = true`).
  - Convenience methods `StructuredExtractor.ExtractMainContent(...)` and `CompactHtmlNode.ToMarkdown(...)`.
- **RAG-Ready HTML-to-Markdown Converter (`Glacier.Scrape.Extract.HtmlToMarkdownConverter`):**
  - `Convert`, `ConvertNode`, and `ConvertWithMetadata` render headings (`h1`–`h6`), paragraphs, inline emphasis, inline code, fenced code blocks with language detection, nested `ul`/`ol` lists, blockquotes, GFM tables (reusing `colspan`/`rowspan` grid expansion), resolved links/images, and optional YAML frontmatter (`IncludeYamlFrontmatter`).
- **Sitemap & Feed Discovery (`Glacier.Scrape.Crawl.SitemapParser`, `FeedParser`):**
  - Streaming XXE-safe (`DtdProcessing.Prohibit`) XML parsers for `sitemap.xml` (`<urlset>`), `<sitemapindex>` recursive expansion (`FetchAndExpandAsync`), gzipped `.xml.gz` sitemaps, RSS 2.0 / 1.0, Atom 1.0, and HTML `<link rel="alternate">` feed discovery (`DiscoverFeedLinks`).
- **Resumable Crawl Frontier, Conditional HTTP Caching & Bloom Dedup (`Glacier.Scrape.Crawl`):**
  - `ICrawlFrontier`, `InMemoryCrawlFrontier`, `PersistentCrawlFrontier` (atomic `GLSF` v1 binary checkpoint format), and `UrlBloomFilter`.
  - Conditional `ETag` (`If-None-Match`) and `Last-Modified` (`If-Modified-Since`) support in `PoliteCrawler` with clean `304 Not Modified` handling (`CrawledPage.IsNotModified`).
  - `UrlCanonicalizationOptions` overload for `PoliteCrawler.CanonicalizeUrl` (tracking parameter stripping, query sorting, optional `www.` removal) and `DiscoverSitemaps` integration.
- **Managed Chrome DevTools Protocol Renderer (`Glacier.Scrape.Browser.CdpPageRenderer`):**
  - Zero-dependency `ClientWebSocket` + `[JsonSerializable]` source-generated JSON CDP client (`IPageRenderer`) supporting `Page.navigate`, `Page.loadEventFired`, `WaitForSelector`, custom headers/user-agent, script evaluation, and optional `PoliteCrawler` integration via `CrawlerOptions.PageRenderer`.
- **CLI & Desktop Inspector `2.0.0`:**
  - New CLI commands: `markdown` (`md`), `sitemap`, `feed`, `render`, plus `crawl` flags (`--checkpoint`, `--discover-sitemaps`, `--no-conditional`, `--bloom`).
  - `Glacier.Scrape.App` Inspector adds the **Markdown & Readability** subtab and an interactive **Sitemap.xml & RSS/Atom Feed Parser** in the Crawl Simulator workspace.
- **AOT & Trimming Hardening:**
  - Added `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>` and `<EnableAotAnalyzer>true</EnableAotAnalyzer>` to `Glacier.Scrape` and `Glacier.Scrape.Cli`.

### Compatibility
- 100% backward compatible with `v1.1.0` public APIs (`HtmlSpanTokenizer`, `HtmlCharSpanTokenizer`, `CompactHtmlDocument`, `CssSelectorEngine`, `StructuredExtractor`, `PoliteCrawler`, `RobotsTxtParser`, `TextSanitizer`).

## [1.1.0] - 2026-10-15

### Added
- `TextSanitizer` (`Glacier.Scrape.Sanitization`) with `SearchValues<char>` SIMD stealth Unicode removal, `SanitizationFinding` audit records, and `PreservePolicyNotices = true` default.

## [1.0.0] - 2026-09-01

### Added
- Initial release with zero-allocation UTF-8/UTF-16 HTML5 tokenizers, Structure-of-Arrays `CompactHtmlDocument`, right-to-left `CssSelectorEngine`, `StructuredExtractor`, `PoliteCrawler`, `RobotsTxtParser`, Native AOT `glacier-scrape` CLI, and `Glacier.Scrape.App` Photino.Blazor Inspector.
