# Tutorial: Glacier.Scrape 2.0 Deep Dive

This tutorial walks through `Glacier.Scrape 2.0` Readability article extraction, RAG-ready Markdown output, resumable crawling with `PersistentCrawlFrontier`, and JavaScript SPA rendering with `CdpPageRenderer`.

---

## Extraction & Crawl Architecture

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {'background': '#0f1014', 'primaryColor': '#181a20', 'primaryTextColor': '#e6edf3', 'primaryBorderColor': '#06b6d4', 'lineColor': '#06b6d4', 'secondaryColor': '#181a20', 'tertiaryColor': '#0f1014'}}}%%
flowchart LR
    U["Sitemap / Feed / Seed URLs"] --> F["PersistentCrawlFrontier (GLSF + Bloom)"]
    F --> C["PoliteCrawler (ETag / 304 + robots.txt)"]
    C --> D["CompactHtmlDocument (SoA DOM)"]
    B["CdpPageRenderer (SPA fallback)"] --> D
    D --> R["ContentExtractor (Readability)"]
    R --> M["HtmlToMarkdownConverter + TextSanitizer"]
```

---

## 1. Readability Extraction and Policy-Aware Markdown

Most web pages wrap three paragraphs of actual engineering prose inside six navigation menus, a cookie banner, and a sidebar that really wants to sell you socks. `ContentExtractor` scores block density and removes boilerplate, while `TextSanitizer` strips invisible zero-width Unicode tricks without silently deleting copyright or AI-training notices.

```csharp
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;
using Glacier.Scrape.Samples;

CompactHtmlDocument doc = CompactHtmlDocument.Parse(SampleHtmlCatalog.Pages[2].Html);
MarkdownDocumentResult result = HtmlToMarkdownConverter.ConvertWithMetadata(
    doc,
    new MarkdownOptions
    {
        BaseUri = new Uri("https://glaciersoftware.dev/news/"),
        UseReadability = true,
        IncludeYamlFrontmatter = true,
        PreservePolicyNotices = true,
        RemoveStealthUnicode = true
    });

Console.WriteLine($"Score: {result.Content?.ReadabilityScore:F1}");
Console.WriteLine($"Policy Notice: {result.Sanitization.PolicyNoticeDetected}");
Console.WriteLine(result.Markdown);
```

Inspect `result.Sanitization.Findings` when building RAG ingestion audits. Stealth characters (`SanitizationCategory.StealthUnicode`) report `Removed = true`, while policy clauses (`SanitizationCategory.PolicyNotice`) report `Removed = false` so downstream indexers can respect them.

---

## 2. Sitemap, RSS/Atom Discovery, and `PersistentCrawlFrontier`

For multi-hour crawls, keeping visited URLs solely in an uncheckpointed `HashSet<string>` means one power blink resets your progress to zero. `PersistentCrawlFrontier` writes atomic `GLSF` v1 binary checkpoints containing pending items, visited state, optional `UrlBloomFilter` bitsets, and HTTP `ETag`/`Last-Modified` metadata.

```csharp
using Glacier.Scrape.Crawl;

SitemapDocument sitemap = SitemapParser.Parse("""
    <?xml version="1.0" encoding="UTF-8"?>
    <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
      <url><loc>https://docs.example.local/guide</loc><priority>0.9</priority></url>
      <url><loc>https://docs.example.local/api</loc><priority>0.8</priority></url>
    </urlset>
    """);

string checkpointFile = Path.Combine(Path.GetTempPath(), "crawl.glsf");
using var frontier = new PersistentCrawlFrontier(checkpointFile, useBloomFilter: true, bloomCapacity: 50_000);

foreach (SitemapEntry entry in sitemap.Urls)
    frontier.TryEnqueue(new CrawlFrontierItem(entry.Loc, Depth: 0));

frontier.MarkVisited("https://docs.example.local/guide", new HttpCacheEntry(
    ETag: "\"v2-etag\"",
    LastModified: "Tue, 15 Dec 2026 10:00:00 GMT",
    LastCrawledUtc: DateTimeOffset.UtcNow,
    LastStatusCode: 200));

await frontier.SaveCheckpointAsync();

// Later process restart:
using var resumed = new PersistentCrawlFrontier(checkpointFile, useBloomFilter: true);
await resumed.LoadCheckpointAsync();
bool hasCachedEtag = resumed.TryGetCacheEntry("https://docs.example.local/guide", out HttpCacheEntry cached);
```

Pass `resumed` into `PoliteCrawler(options, frontier: resumed)` so re-crawls issue conditional `If-None-Match` / `If-Modified-Since` requests and honor `304 Not Modified` responses.

---

## 3. Managed CDP Rendering with `CdpPageRenderer`

When static HTTP returns an unhydrated JavaScript bundle, connect `CdpPageRenderer` directly to a Chrome DevTools Protocol endpoint over `ClientWebSocket`:

```csharp
using Glacier.Scrape.Browser;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;

await using var renderer = new CdpPageRenderer(new CdpConnectionOptions
{
    HttpEndpoint = new Uri("http://127.0.0.1:9222/"),
    ConnectTimeout = TimeSpan.FromSeconds(5)
});

RenderedPageResult page = await renderer.RenderAsync(
    "https://spa.example.local/report",
    new PageRenderOptions
    {
        WaitForSelector = "#report-ready",
        SettleDelay = TimeSpan.FromMilliseconds(150),
        Timeout = TimeSpan.FromSeconds(15)
    });

CompactHtmlDocument hydratedDoc = page.ParseDocument();
string cleanMarkdown = HtmlToMarkdownConverter.Convert(hydratedDoc, new MarkdownOptions { UseReadability = true });
```

Always dispose `CdpPageRenderer` with `await using` so WebSocket loops and any launched browser profile directories clean up even when a render times out.
