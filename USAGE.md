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

## 4. Running the Polite Crawler

1. Configure `CrawlerOptions` with page limits, depth limits, and host delay.
2. Create `PoliteCrawler` with optional `HttpMessageHandler` injection for offline tests.
3. Call `CrawlAsync(seedUrl)` and inspect `CrawlReport.Pages` and `SkippedByRobots`.

```csharp
using Glacier.Scrape.Crawl;

var options = new CrawlerOptions
{
    UserAgent = "MyScraper/1.0",
    MaxPages = 25,
    MaxDepth = 2,
    MaxConcurrency = 4,
    MinDelayPerHost = TimeSpan.FromMilliseconds(250),
    RespectRobotsTxt = true,
    SameHostOnly = true
};

using var crawler = new PoliteCrawler(options);
CrawlReport report = await crawler.CrawlAsync("https://example.com/");
```

---

## 5. CLI Pipeline Automation (`glacier-scrape`)

```bash
# Query CSS selector to JSON
glacier-scrape select page.html "article.card h2" --json --limit 10

# Convert first HTML table to JSON Lines
glacier-scrape table report.html --format jsonl

# Run an inline declarative schema pipeline
glacier-scrape run --input sample:ecommerce --item "article.product-card" --field "title=.title" --field "price=.price" --format csv

# Run in-process microbenchmark
glacier-scrape bench --iterations 500 --size-kb 32
```
