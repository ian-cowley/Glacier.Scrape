# How-To: Configure Polite Crawling and Robots.txt Policies

**Prerequisite:** Reference `Glacier.Scrape` in your application or test project.

---

## Test a `robots.txt` Policy

1. Parse policy text with `RobotsTxtParser.Parse`.
2. Call `Evaluate(userAgent, pathAndQuery)` to inspect the verdict, matched rule, and crawl delay.

```csharp
RobotsTxtDocument robots = RobotsTxtParser.Parse(robotsText);
RobotsEvaluation verdict = robots.Evaluate("GlacierScrape/1.0", "/catalog/items");

if (!verdict.Allowed)
{
    Console.WriteLine($"Blocked by rule: {verdict.MatchedRule}");
}
```

---

## Crawl with Bounded Concurrency and Mock HTTP

1. Configure `CrawlerOptions` with `MaxPages`, `MaxDepth`, `MaxConcurrency`, and `MinDelayPerHost`.
2. Pass an optional `HttpMessageHandler` to `PoliteCrawler` for deterministic offline execution.
3. Await `CrawlAsync(seedUrl)`.

```csharp
var options = new CrawlerOptions
{
    UserAgent = "GlacierScrape/2.0",
    MaxPages = 20,
    MaxDepth = 2,
    MaxConcurrency = 2,
    MinDelayPerHost = TimeSpan.FromMilliseconds(200),
    RespectRobotsTxt = true,
    SameHostOnly = true,
    CheckpointPath = "crawl_state.glsf",
    EnableConditionalRequests = true,
    DiscoverSitemaps = true,
    UseBloomFilter = true
};

using var crawler = new PoliteCrawler(options, mockHandler);
CrawlReport report = await crawler.CrawlAsync("https://example.com/");
Console.WriteLine($"Visited: {report.FrontierVisitedCount}, 304 cached: {report.NotModifiedCount}");
```

---

## Parse Sitemaps and RSS/Atom Feeds (`v2.0.0`)

1. Use `SitemapParser.Parse` (or `FetchAndExpandAsync` for `<sitemapindex>` trees and `.xml.gz` files).
2. Use `FeedParser.Parse` for RSS/Atom feeds and `FeedParser.DiscoverFeedLinks(doc, baseUri)` for HTML feed discovery.

```csharp
SitemapDocument sitemap = SitemapParser.Parse(sitemapXml);
FeedDocument feed = FeedParser.Parse(rssOrAtomXml);
IReadOnlyList<FeedLink> discovered = FeedParser.DiscoverFeedLinks(doc, new Uri("https://example.com/"));
```

> [!CAUTION]
> Always keep `RespectRobotsTxt = true` when crawling external hosts.
> Disabling host rate limits or ignoring `Crawl-delay` triggers HTTP 429 blocks.
