# Glacier.Scrape Usage Guide

This guide provides recipes for zero-allocation tokenization, CSS selection, table extraction, polite crawling, and CLI automation.

---

## 1. Zero-Allocation Tokenization

**Prerequisite:** Prepare UTF-8 bytes or UTF-16 characters in a `ReadOnlySpan<T>`.

1. Create an `HtmlSpanTokenizer` over `ReadOnlySpan<byte>`.
2. Call `Read()` inside a `while` loop.
3. Read `Kind`, `Name`, and `Value` slices directly from the tokenizer.
4. Call `EnumerateAttributes()` on `StartTag` or `SelfClosingTag` tokens.
5. Decode entities into a stack buffer with `HtmlEntityDecoder.Decode`.

```csharp
using Glacier.Scrape.Html;

void ScanZeroAlloc(ReadOnlySpan<byte> utf8Html)
{
    Span<byte> scratch = stackalloc byte[1024];
    var tokenizer = new HtmlSpanTokenizer(utf8Html);

    while (tokenizer.Read())
    {
        if (tokenizer.Kind == HtmlTokenKind.StartTag)
        {
            foreach (HtmlAttributeSpan attr in tokenizer.EnumerateAttributes())
            {
                if (attr.HasValue && attr.Value.Length <= scratch.Length)
                {
                    int len = HtmlEntityDecoder.Decode(attr.Value, scratch);
                    ReadOnlySpan<byte> decoded = scratch[..len];
                }
            }
        }
    }
}
```

---

## 2. Querying with CSS Selectors

1. Call `CompactHtmlDocument.Parse(html)`.
2. Pass a CSS selector string to `QuerySelector` or `QuerySelectorAll`.
3. Reuse `CssSelectorEngine.Compile(selector)` inside loops to skip repeated parsing.

```csharp
using Glacier.Scrape.Dom;
using Glacier.Scrape.Selectors;

var doc = CompactHtmlDocument.Parse(html);
CompiledCssSelector compiled = CssSelectorEngine.Compile("ul.feed > li.story:not(.sponsored) a[href^=\"/news/\"]");

foreach (CompactHtmlNode link in doc.QuerySelectorAll(compiled))
{
    Console.WriteLine($"{link.Text} -> {link.GetAttribute("href")}");
}
```

---

## 3. Extracting Tables, Metadata, and Schemas

```csharp
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;

var doc = CompactHtmlDocument.Parse(html);

// 1. HTML Tables to CSV / JSON / JSONL
IReadOnlyList<ExtractedTable> tables = StructuredExtractor.ExtractTables(doc, "table#equities-table");
string csv = tables[0].ToCsv();
string jsonl = tables[0].ToJsonLines();

// 2. OpenGraph, Canonical URL, and JSON-LD
PageMetadata meta = StructuredExtractor.ExtractMetadata(doc, new Uri("https://example.com"));

// 3. Declarative Card Schema
var schema = new ScrapeSchema(
    itemSelector: "article.product-card",
    new ScrapeSchemaField("title", ".title"),
    new ScrapeSchemaField("price", ".price"),
    new ScrapeSchemaField("sku", "h2 a", attribute: "href"));

SchemaExtractionResult items = StructuredExtractor.ExtractSchema(doc, schema);
Console.WriteLine(items.ToJson());
```

---

## 4. Running the Polite Crawler (v2 Resumable Frontier & Conditional Caching)

1. Configure `CrawlerOptions` with page limits, depth limits, `CheckpointPath`, `DiscoverSitemaps`, and `UseBloomFilter`.
2. Create `PoliteCrawler` with optional `HttpMessageHandler` or `IPageRenderer` (`CdpPageRenderer`) injection.
3. Call `CrawlAsync(seedUrl)` and inspect `CrawlReport.Pages`, `NotModifiedCount`, and `SkippedByRobots`.

```csharp
using Glacier.Scrape.Crawl;

var options = new CrawlerOptions
{
    UserAgent = "MyScraper/2.0",
    MaxPages = 25,
    MaxDepth = 2,
    MaxConcurrency = 4,
    MinDelayPerHost = TimeSpan.FromMilliseconds(250),
    RespectRobotsTxt = true,
    SameHostOnly = true,
    CheckpointPath = "crawl.glsf",
    EnableConditionalRequests = true,
    DiscoverSitemaps = true,
    UseBloomFilter = true
};

using var crawler = new PoliteCrawler(options);
CrawlReport report = await crawler.CrawlAsync("https://example.com/");
```

---

## 5. Readability Extraction & RAG-Ready Markdown

```csharp
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;

var doc = CompactHtmlDocument.Parse(html);

// Main-content scoring & boilerplate stripping (preserves AI/copyright policy notices by default)
ExtractedContent article = ContentExtractor.ExtractMainContent(doc, baseUri: new Uri("https://example.com/post"));

// RAG-ready Markdown with GFM tables, fenced code blocks, and YAML frontmatter
MarkdownDocumentResult md = HtmlToMarkdownConverter.ConvertWithMetadata(doc, new MarkdownOptions
{
    BaseUri = new Uri("https://example.com/post"),
    UseReadability = true,
    IncludeYamlFrontmatter = true
});
Console.WriteLine(md.Markdown);
```

---

## 6. Sitemaps, RSS/Atom Feeds & Managed CDP Rendering

```csharp
using Glacier.Scrape.Browser;
using Glacier.Scrape.Crawl;

SitemapDocument sitemap = SitemapParser.Parse(sitemapXml);
FeedDocument feed = FeedParser.Parse(rssOrAtomXml);

// Optional JS-rendered SPA fetch via Chrome DevTools Protocol
await using var renderer = new CdpPageRenderer(new CdpConnectionOptions
{
    HttpEndpoint = new Uri("http://127.0.0.1:9222")
});
RenderedPageResult spa = await renderer.RenderAsync("https://app.example.com/", new PageRenderOptions
{
    WaitForSelector = "#hydrated-root"
});
```

---

## 7. CLI Pipeline Automation (`glacier-scrape`)

```bash
# Query CSS selector to JSON
glacier-scrape select page.html "article.card h2" --json --limit 10

# Convert first HTML table to JSON Lines
glacier-scrape table report.html --format jsonl

# Convert article HTML to clean RAG-ready Markdown with frontmatter
glacier-scrape markdown sample:news --readability --frontmatter

# Parse sitemap.xml or RSS/Atom feed
glacier-scrape sitemap https://example.com/sitemap.xml --recursive --format json
glacier-scrape feed https://example.com/feed.xml --format csv

# Run an inline declarative schema pipeline
glacier-scrape run --input sample:ecommerce --item "article.product-card" --field "title=.title" --field "price=.price" --format csv

# Run in-process microbenchmark
glacier-scrape bench --iterations 500 --size-kb 32
```
