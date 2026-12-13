using System.Net;
using System.Text;
using Glacier.Scrape.Crawl;
using Xunit;

namespace Glacier.Scrape.Tests;

public sealed class CrawlerAndRobotsTests
{
    [Fact]
    public void RobotsTxtParser_EnforcesPrecedenceSpecificityWildcardsAndEmpty()
    {
        Assert.True(RobotsTxtParser.Parse("").IsAllowed("AnyBot", "/anything"));
        Assert.Null(RobotsTxtDocument.Empty.GetCrawlDelay("AnyBot"));

        const string robots = """
            # Comment line
            Disallow: /implicit-group/

            User-agent: *
            Disallow: /private/
            Allow: /private/public-page
            Disallow: /*.pdf$
            Disallow: /a*b*c
            Crawl-delay: 2.5

            User-agent: GlacierScrape
            Disallow: /secret/
            Allow: /
            Crawl-delay: 0.75
            Sitemap: https://example.com/sitemap.xml
            """;

        RobotsTxtDocument doc = RobotsTxtParser.Parse(robots);
        Assert.Single(doc.Sitemaps);

        RobotsEvaluation genericPrivate = doc.Evaluate("OtherBot/1.0", "/private/report");
        Assert.False(genericPrivate.Allowed);
        Assert.Equal(TimeSpan.FromSeconds(2.5), genericPrivate.CrawlDelay);

        RobotsEvaluation genericAllowed = doc.Evaluate("OtherBot/1.0", "/private/public-page");
        Assert.True(genericAllowed.Allowed);

        Assert.False(doc.IsAllowed("OtherBot/1.0", "/docs/spec.pdf"));
        Assert.True(doc.IsAllowed("OtherBot/1.0", "/docs/spec.pdf?raw=1"));
        Assert.False(doc.IsAllowed("OtherBot/1.0", "/axxbyyyc"));
        Assert.True(doc.IsAllowed("OtherBot/1.0", "https://example.com/ok"));

        RobotsEvaluation glacierSecret = doc.Evaluate("GlacierScrape/1.0", "/secret/key");
        Assert.False(glacierSecret.Allowed);
        Assert.Equal(TimeSpan.FromSeconds(0.75), doc.GetCrawlDelay("GlacierScrape/1.0"));
        Assert.True(doc.IsAllowed("GlacierScrape/1.0", "/private/anything"));
    }

    private sealed class MockSiteHandler : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _attempts = new(StringComparer.Ordinal);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.PathAndQuery;
            int attempt = _attempts.AddOrUpdate(path, 1, (_, prev) => prev + 1);

            if (path == "/robots.txt")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("User-agent: *\nDisallow: /blocked\nCrawl-delay: 0.01\n", Encoding.UTF8, "text/plain")
                });
            }

            if (path == "/")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        <html><head><title>Home</title></head><body>
                        <a href="/page1#section">Page 1</a>
                        <a href="/page1/">Page 1 Dup</a>
                        <a href="/blocked">Blocked</a>
                        <a href="/err500">Server Error</a>
                        <a href="/throw">Throw</a>
                        <a href="https://external.example.org/out">External</a>
                        </body></html>
                        """, Encoding.UTF8, "text/html")
                });
            }

            if (path == "/page1")
            {
                if (attempt == 1)
                {
                    var resp = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    resp.Headers.Add("Retry-After", "0");
                    return Task.FromResult(resp);
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        <html><head><title>Page One</title><link rel="canonical" href="/page1-canon"></head><body>
                        <a href="/page2">Page 2</a>
                        </body></html>
                        """, Encoding.UTF8, "text/html")
                });
            }

            if (path == "/page2")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html><head><title>Page Two</title></head><body>Done</body></html>", Encoding.UTF8, "text/html")
                });
            }

            if (path == "/err500")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            if (path == "/throw")
            {
                throw new HttpRequestException("Simulated socket reset");
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [Fact]
    public async Task PoliteCrawler_MockHttp_RespectsRobotsRetriesDedupAndFailures()
    {
        var handler = new MockSiteHandler();
        var options = new CrawlerOptions
        {
            MaxPages = 10,
            MaxDepth = 2,
            MaxConcurrency = 2,
            MinDelayPerHost = TimeSpan.FromMilliseconds(5),
            RetryBaseDelay = TimeSpan.FromMilliseconds(5),
            MaxRetries = 1,
            SameHostOnly = true,
            RespectRobotsTxt = true
        };

        using var crawler = new PoliteCrawler(options, handler);
        CrawlReport report = await crawler.CrawlAsync("http://test.local:80/");

        Assert.Equal("http://test.local/", report.SeedUrl);
        Assert.True(report.SuccessCount >= 3);
        Assert.True(report.FailedCount >= 2); // /err500 and /throw
        Assert.Contains(report.SkippedByRobots, u => u.EndsWith("/blocked"));
        CrawledPage page1 = Assert.Single(report.Pages, p => p.Url.EndsWith("/page1"));
        Assert.Equal(1, page1.RetriesUsed);
        Assert.DoesNotContain(report.Pages, p => p.Url.Contains("external.example.org"));
    }

    [Fact]
    public async Task PoliteCrawler_ValidatesSeedUrl_Canonicalizes_AndSupportsHttpClientCtor()
    {
        Assert.Equal("https://example.com/", PoliteCrawler.CanonicalizeUrl(new Uri("HTTPS://EXAMPLE.COM:443/#frag")));
        Assert.Equal("http://example.com/path", PoliteCrawler.CanonicalizeUrl(new Uri("http://example.com:80/path/")));

        using var http = new HttpClient(new MockSiteHandler());
        using var crawler = new PoliteCrawler(new CrawlerOptions { RespectRobotsTxt = false, MaxPages = 1, MaxDepth = 0, MinDelayPerHost = TimeSpan.Zero }, http);
        await Assert.ThrowsAsync<ArgumentException>(() => crawler.CrawlAsync("ftp://bad.example.com/"));

        CrawlReport report = await crawler.CrawlAsync("http://test.local/");
        Assert.Single(report.Pages);
        Assert.Empty(report.SkippedByRobots);

        // Robots edge rules: empty UA, space UA, trailing *, out-of-range Crawl-delay
        RobotsTxtDocument edgeRobots = RobotsTxtParser.Parse("""
            Allow: /open/
            Crawl-delay: 999
            User-agent: BotA
            User-agent: BotA
            Disallow: /dir/*
            """);
        Assert.True(edgeRobots.IsAllowed("", "/open/item"));
        Assert.False(edgeRobots.IsAllowed("BotA 1.0", "/dir/sub"));
        Assert.Null(edgeRobots.GetCrawlDelay("BotA"));
    }

    [Fact]
    public async Task PoliteCrawler_ExternalLinksAndCancellation_BehaveDeterministically()
    {
        var handler = new MockSiteHandler();
        var options = new CrawlerOptions
        {
            SameHostOnly = false,
            RespectRobotsTxt = false,
            MaxPages = 6,
            MaxDepth = 2,
            MinDelayPerHost = TimeSpan.FromMilliseconds(1),
            RetryBaseDelay = TimeSpan.FromMilliseconds(1),
            MaxRetries = 0
        };
        using var crawler = new PoliteCrawler(options, handler);
        CrawlReport report = await crawler.CrawlAsync("http://test.local/");
        Assert.Contains(report.Pages, p => p.Url.Contains("external.example.org"));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => crawler.CrawlAsync("http://test.local/", cts.Token));
    }
}
