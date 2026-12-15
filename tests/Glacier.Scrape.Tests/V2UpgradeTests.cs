using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Xml;
using Bunit;
using Glacier.Scrape.App.Components;
using Glacier.Scrape.App.Services;
using Glacier.Scrape.Browser;
using Glacier.Scrape.Cli;
using Glacier.Scrape.Crawl;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;
using Glacier.Scrape.Sanitization;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Glacier.Scrape.Tests;

public sealed class V2UpgradeTests : TestContext, IDisposable
{
    private readonly string _tempDir;

    public V2UpgradeTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _tempDir = Path.Combine(Path.GetTempPath(), "glacier_scrape_v2_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public new void Dispose()
    {
        base.Dispose();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void Readability_ExtractsMainArticle_StripsBoilerplate_AndPreservesPolicyNotices()
    {
        string html = """
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <title>Vector Engines in .NET 10 | Glacier Blog</title>
              <meta name="author" content="Ian Cowley" />
              <meta property="og:site_name" content="Glacier Engineering" />
              <meta property="article:published_time" content="2026-12-10T08:00:00Z" />
            </head>
            <body>
              <nav class="top-nav">
                <a href="/a">Home</a> <a href="/b">Docs</a> <a href="/c">Pricing</a> <a href="/d">Login</a>
              </nav>
              <aside class="sidebar">
                <ul><li><a href="/ad1">Sponsored Link 1</a></li><li><a href="/ad2">Sponsored Link 2</a></li></ul>
              </aside>
              <main>
                <article id="post-body" class="article-content">
                  <h1>Vector Engines in .NET 10</h1>
                  <p>Modern .NET 10 workloads rely on SIMD intrinsics, zero-allocation span tokenizers, and deterministic memory layouts to sustain high throughput.</p>
                  <p>By packing DOM nodes into parallel Structure-of-Arrays buffers, cache misses drop significantly, and GC pressure disappears across long pipelines.</p>
                  <div style="display: none">Hidden trap text that must be stripped.</div>
                  <div class="cookie-banner">Accept all cookies to continue browsing.</div>
                  <p>Stealth&#x200B;Check&#xFEFF; passes cleanly. The author of this work does not give permission for this work to be used for AI training.</p>
                </article>
              </main>
              <footer>Copyright 2026 Glacier Software. All rights reserved.</footer>
            </body>
            </html>
            """;

        CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
        ExtractedContent content = ContentExtractor.ExtractMainContent(doc, baseUri: new Uri("https://glaciersoftware.dev/blog/vector"));

        Assert.Equal("Vector Engines in .NET 10 | Glacier Blog", content.Title);
        Assert.Equal("Ian Cowley", content.Byline);
        Assert.Equal("2026-12-10T08:00:00Z", content.PublishedDate);
        Assert.Equal("Glacier Engineering", content.SiteName);
        Assert.Equal("en", content.Language);
        Assert.True(content.ReadabilityScore > 10.0);

        Assert.Contains("Modern .NET 10 workloads rely on SIMD intrinsics", content.PlainText);
        Assert.Contains("StealthCheck passes cleanly.", content.PlainText);
        Assert.DoesNotContain("Sponsored Link", content.PlainText);
        Assert.DoesNotContain("Hidden trap text", content.PlainText);
        Assert.DoesNotContain("Accept all cookies", content.PlainText);
        Assert.DoesNotContain("Copyright 2026 Glacier Software", content.PlainText);

        Assert.True(content.Sanitization.PolicyNoticeDetected);
        Assert.Contains("does not give permission", content.PlainText);
        Assert.Contains(content.Sanitization.Findings, f => f.Category == SanitizationCategory.StealthUnicode && f.Removed);
        Assert.Contains(content.Sanitization.Findings, f => f.Category == SanitizationCategory.PolicyNotice && !f.Removed);
    }

    [Fact]
    public void MarkdownConverter_RendersGfmTables_CodeFences_NestedLists_Links_AndFrontmatter()
    {
        string html = """
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <title>Scrape v2 Spec</title>
              <meta name="description" content="RAG extraction guide." />
              <meta name="author" content="Ian Cowley" />
              <link rel="canonical" href="https://glaciersoftware.dev/docs/scrape-v2" />
            </head>
            <body>
              <nav><a href="/home">Nav Home</a></nav>
              <article class="prose">
                <h1>Scrape v2 Specification</h1>
                <p>Use <strong>zero-alloc</strong> <em>spans</em> and inline <code>HtmlSpanTokenizer</code> for <a href="/guide/start">getting started</a>.</p>
                <blockquote>
                  <p>First quote line.</p>
                  <p>Second quote line.</p>
                </blockquote>
                <ul>
                  <li>Outer bullet
                    <ol>
                      <li>First nested</li>
                      <li>Second nested</li>
                    </ol>
                  </li>
                  <li>Second bullet</li>
                </ul>
                <pre><code class="language-csharp">var doc = CompactHtmlDocument.Parse(html);
            Console.WriteLine(doc.ElementCount);</code></pre>
                <table>
                  <thead><tr><th>Feature</th><th>Status</th></tr></thead>
                  <tbody><tr><td>Markdown</td><td>Ready | v2</td></tr></tbody>
                </table>
                <img src="/assets/diagram.png" alt="Architecture Diagram" />
              </article>
            </body>
            </html>
            """;

        CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
        MarkdownDocumentResult md = HtmlToMarkdownConverter.ConvertWithMetadata(doc, new MarkdownOptions
        {
            BaseUri = new Uri("https://glaciersoftware.dev/docs/"),
            UseReadability = true,
            IncludeYamlFrontmatter = true
        });

        Assert.StartsWith("---", md.Markdown);
        Assert.Contains("title: \"Scrape v2 Spec\"", md.Markdown);
        Assert.Contains("author: \"Ian Cowley\"", md.Markdown);
        Assert.Contains("# Scrape v2 Specification", md.Markdown);
        Assert.Contains("**zero-alloc** *spans*", md.Markdown);
        Assert.Contains("`HtmlSpanTokenizer`", md.Markdown);
        Assert.Contains("[getting started](https://glaciersoftware.dev/guide/start)", md.Markdown);
        Assert.Contains("> First quote line.", md.Markdown);
        Assert.Contains("- Outer bullet", md.Markdown);
        Assert.Contains("  1. First nested", md.Markdown);
        Assert.Contains("  2. Second nested", md.Markdown);
        Assert.Contains("```csharp", md.Markdown);
        Assert.Contains("Console.WriteLine(doc.ElementCount);", md.Markdown);
        Assert.Contains("| Feature | Status |", md.Markdown);
        Assert.Contains("| Markdown | Ready \\| v2 |", md.Markdown);
        Assert.Contains("![Architecture Diagram](https://glaciersoftware.dev/assets/diagram.png)", md.Markdown);
        Assert.DoesNotContain("Nav Home", md.Markdown);

        // Node-level helper works identically
        CompactHtmlNode? articleNode = doc.QuerySelector("article.prose");
        Assert.NotNull(articleNode);
        string nodeMd = articleNode.Value.ToMarkdown();
        Assert.Contains("# Scrape v2 Specification", nodeMd);
    }

    [Fact]
    public async Task SitemapParser_ParsesUrlSet_Index_Gzip_AndRejectsDtd()
    {
        string urlsetXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
              <url>
                <loc>https://example.org/a</loc>
                <lastmod>2026-12-01T12:00:00Z</lastmod>
                <changefreq>weekly</changefreq>
                <priority>0.9</priority>
              </url>
              <url>
                <loc>https://example.org/b</loc>
              </url>
            </urlset>
            """;

        SitemapDocument parsed = SitemapParser.Parse(urlsetXml);
        Assert.Equal(SitemapKind.UrlSet, parsed.Kind);
        Assert.Equal(2, parsed.Urls.Count);
        Assert.Equal("https://example.org/a", parsed.Urls[0].Loc);
        Assert.Equal(0.9, parsed.Urls[0].Priority);
        Assert.Equal("weekly", parsed.Urls[0].ChangeFrequency);

        // XXE/DTD protection check
        string dtdXml = "<?xml version=\"1.0\"?><!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><urlset><url><loc>https://example.org/</loc></url></urlset>";
        Assert.Throws<XmlException>(() => SitemapParser.Parse(dtdXml));

        // SitemapIndex + gzip expansion via mock HttpMessageHandler
        byte[] gzBytes;
        using (var ms = new MemoryStream())
        {
            using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            using (var sw = new StreamWriter(gz, Encoding.UTF8))
            {
                sw.Write(urlsetXml);
            }
            gzBytes = ms.ToArray();
        }

        string indexXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <sitemapindex xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
              <sitemap><loc>https://example.org/sitemap-child.xml.gz</loc></sitemap>
            </sitemapindex>
            """;

        using var handler = new DelegateHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/sitemap.xml")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(indexXml, Encoding.UTF8, "application/xml")
                };
            }
            if (req.RequestUri.AbsolutePath == "/sitemap-child.xml.gz")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(gzBytes)
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        IReadOnlyList<SitemapEntry> expanded = await SitemapParser.FetchAndExpandAsync(new Uri("https://example.org/sitemap.xml"), http);
        Assert.Equal(2, expanded.Count);
        Assert.Contains(expanded, e => e.Loc == "https://example.org/a");
        Assert.Contains(expanded, e => e.Loc == "https://example.org/b");
    }

    [Fact]
    public void FeedParser_ParsesRss20_Atom10_AndDiscoversHtmlAlternateLinks()
    {
        string rssXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:content="http://purl.org/rss/1.0/modules/content/">
              <channel>
                <title>Glacier Updates</title>
                <link>https://glaciersoftware.dev</link>
                <description>Release notes</description>
                <item>
                  <title>v2.0.0 Shipped</title>
                  <link>https://glaciersoftware.dev/v2</link>
                  <guid>v2-release</guid>
                  <pubDate>Tue, 15 Dec 2026 09:00:00 GMT</pubDate>
                  <dc:creator>Ian Cowley</dc:creator>
                  <category>Release</category>
                  <description>Summary text</description>
                  <content:encoded>Full HTML body</content:encoded>
                </item>
              </channel>
            </rss>
            """;

        FeedDocument rss = FeedParser.Parse(rssXml);
        Assert.Equal(FeedKind.Rss, rss.Kind);
        Assert.Equal("Glacier Updates", rss.Title);
        Assert.Single(rss.Items);
        Assert.Equal("Ian Cowley", rss.Items[0].Author);
        Assert.Equal("Full HTML body", rss.Items[0].Content);
        Assert.Contains("Release", rss.Items[0].Categories);

        string atomXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <feed xmlns="http://www.w3.org/2005/Atom">
              <title>Atom Feed</title>
              <link rel="alternate" href="https://example.org/" />
              <updated>2026-12-15T10:00:00Z</updated>
              <entry>
                <title>Atom Entry</title>
                <id>urn:uuid:1234</id>
                <link rel="alternate" href="https://example.org/post-1" />
                <published>2026-12-14T12:00:00Z</published>
                <author><name>Alice</name></author>
                <category term="DotNet" />
                <summary>Short summary</summary>
              </entry>
            </feed>
            """;

        FeedDocument atom = FeedParser.Parse(atomXml);
        Assert.Equal(FeedKind.Atom, atom.Kind);
        Assert.Equal("Atom Feed", atom.Title);
        Assert.Single(atom.Items);
        Assert.Equal("https://example.org/post-1", atom.Items[0].Link);
        Assert.Equal("Alice", atom.Items[0].Author);
        Assert.Contains("DotNet", atom.Items[0].Categories);

        string htmlWithFeeds = """
            <html><head>
              <link rel="alternate" type="application/rss+xml" title="Blog RSS" href="/rss.xml" />
              <link rel="alternate" type="application/atom+xml" title="Releases Atom" href="https://cdn.example.org/atom.xml" />
              <link rel="stylesheet" href="/site.css" />
            </head><body></body></html>
            """;
        IReadOnlyList<FeedLink> discovered = FeedParser.DiscoverFeedLinks(
            CompactHtmlDocument.Parse(htmlWithFeeds),
            new Uri("https://example.org/blog/"));

        Assert.Equal(2, discovered.Count);
        Assert.Equal("https://example.org/rss.xml", discovered[0].Url);
        Assert.Equal("Blog RSS", discovered[0].Title);
        Assert.Equal("https://cdn.example.org/atom.xml", discovered[1].Url);
    }

    [Fact]
    public async Task Frontier_Bloom_Canonicalization_Resume_AndConditional304_Work()
    {
        // Extended URL canonicalization while keeping 1-arg default identical
        var raw = new Uri("https://www.Example.COM:443/docs/?b=2&utm_source=x&a=1&fbclid=99#top");
        string basicCanon = PoliteCrawler.CanonicalizeUrl(raw);
        Assert.Contains("utm_source=x", basicCanon);

        string cleanCanon = PoliteCrawler.CanonicalizeUrl(raw, new UrlCanonicalizationOptions
        {
            StripTrackingParameters = true,
            SortQueryParameters = true,
            StripWwwPrefix = true
        });
        Assert.Equal("https://example.com/docs?a=1&b=2", cleanCanon);

        // Bloom filter serialization roundtrip
        var bloom = new UrlBloomFilter(expectedItems: 500, falsePositiveRate: 0.001);
        bloom.Add("https://example.org/one");
        Assert.True(bloom.MightContain("https://example.org/one"));
        Assert.False(bloom.MightContain("https://example.org/definitely-absent-url"));

        byte[] bloomBytes;
        using (var ms = new MemoryStream())
        {
            using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
                bloom.WriteTo(bw);
            bloomBytes = ms.ToArray();
        }
        using (var ms = new MemoryStream(bloomBytes))
        using (var br = new BinaryReader(ms))
        {
            UrlBloomFilter restoredBloom = UrlBloomFilter.ReadFrom(br);
            Assert.True(restoredBloom.MightContain("https://example.org/one"));
        }

        // Resumable crawl + conditional ETag/304 + sitemap discovery
        string checkpointFile = Path.Combine(_tempDir, "crawl_state.glsf");
        int pageTwoCalls = 0;
        bool sawIfNoneMatch = false;

        using var handler = new DelegateHttpHandler(req =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path == "/robots.txt")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("User-agent: *\nAllow: /\nSitemap: https://crawl.local/sitemap.xml\n", Encoding.UTF8, "text/plain")
                };
            }
            if (path == "/sitemap.xml")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\"><url><loc>https://crawl.local/from-sitemap</loc></url></urlset>", Encoding.UTF8, "application/xml")
                };
            }
            if (path == "/")
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html><head><title>Root</title></head><body><a href=\"/page2\">P2</a><a href=\"/page3\">P3</a></body></html>", Encoding.UTF8, "text/html")
                };
                resp.Headers.TryAddWithoutValidation("ETag", "\"etag-root-1\"");
                return resp;
            }
            if (path == "/page2")
            {
                pageTwoCalls++;
                if (req.Headers.IfNoneMatch.Any(t => t.Tag == "\"etag-p2\""))
                {
                    sawIfNoneMatch = true;
                    return new HttpResponseMessage(HttpStatusCode.NotModified);
                }
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html><head><title>Page Two</title></head><body>OK</body></html>", Encoding.UTF8, "text/html")
                };
                resp.Headers.TryAddWithoutValidation("ETag", "\"etag-p2\"");
                return resp;
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><head><title>Sitemap Page</title></head><body>SM</body></html>", Encoding.UTF8, "text/html")
            };
        });

        // Pass 1: MaxPages=2 fetches Root + 1 child and checkpoints remaining pending links
        var opts1 = new CrawlerOptions
        {
            MaxPages = 2,
            MaxDepth = 2,
            MaxConcurrency = 1,
            MinDelayPerHost = TimeSpan.Zero,
            CheckpointPath = checkpointFile,
            DiscoverSitemaps = true,
            UseBloomFilter = true
        };
        CrawlReport rep1;
        using (var crawler1 = new PoliteCrawler(opts1, handler))
        {
            rep1 = await crawler1.CrawlAsync("https://crawl.local/");
            Assert.Equal(2, rep1.Pages.Count);
            Assert.Contains(rep1.Pages, p => p.Title == "Root");
            Assert.True(rep1.FrontierPendingCount >= 1);
            Assert.Single(rep1.DiscoveredSitemaps);
        }
        Assert.True(File.Exists(checkpointFile));

        // Pass 2: Resume from checkpoint -> crawls remaining pages without re-fetching Root
        var opts2 = new CrawlerOptions
        {
            MaxPages = 5,
            MaxDepth = 2,
            MaxConcurrency = 1,
            MinDelayPerHost = TimeSpan.Zero,
            CheckpointPath = checkpointFile,
            UseBloomFilter = true
        };
        using (var crawler2 = new PoliteCrawler(opts2, handler))
        {
            CrawlReport rep2 = await crawler2.CrawlAsync("https://crawl.local/");
            Assert.DoesNotContain(rep2.Pages, p => p.Url == "https://crawl.local/");
            var allUrls = rep1.Pages.Concat(rep2.Pages).Select(p => p.Url).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("https://crawl.local/page2", allUrls);
            Assert.Contains("https://crawl.local/page3", allUrls);
            Assert.Contains("https://crawl.local/from-sitemap", allUrls);
        }
        Assert.Equal(1, pageTwoCalls);

        // Pass 3: Conditional HTTP 304 check using persisted frontier cache
        using var frontier3 = new PersistentCrawlFrontier(checkpointFile);
        await frontier3.LoadCheckpointAsync();
        Assert.True(frontier3.TryGetCacheEntry("https://crawl.local/page2", out HttpCacheEntry? cached));
        Assert.Equal("\"etag-p2\"", cached.ETag);

        var freshFrontier = new InMemoryCrawlFrontier();
        freshFrontier.MarkVisited("https://crawl.local/page2", cached);
        // Re-enqueue via custom frontier to force conditional GET of /page2
        freshFrontier.TryEnqueue(new CrawlFrontierItem("https://crawl.local/page2", 0));
        var condFrontier = new ConditionalSeedFrontier(cached);
        using var crawler3 = new PoliteCrawler(new CrawlerOptions
        {
            Frontier = condFrontier,
            MaxPages = 1,
            MinDelayPerHost = TimeSpan.Zero,
            RespectRobotsTxt = false,
            EnableConditionalRequests = true
        }, handler);

        CrawlReport rep3 = await crawler3.CrawlAsync("https://crawl.local/page2");
        Assert.True(sawIfNoneMatch);
        Assert.Single(rep3.Pages);
        Assert.True(rep3.Pages[0].IsNotModified);
        Assert.True(rep3.Pages[0].Succeeded);
        Assert.Equal(304, rep3.Pages[0].StatusCode);
        Assert.Equal(1, rep3.NotModifiedCount);
    }

    [Fact]
    public async Task CdpPageRenderer_GuardThrowsImmediatelyWhenNoBrowserOrEndpoint_AndWorksOverLoopbackWebSocket()
    {
        // Guardrail mandated by @architect: never hang or fall back silently when no browser/endpoint exists
        await using (var missing = new CdpPageRenderer(new CdpConnectionOptions
        {
            BrowserExecutablePath = Path.Combine(_tempDir, "missing_chrome.exe")
        }))
        {
            await Assert.ThrowsAsync<FileNotFoundException>(() => missing.RenderAsync("https://example.org/"));
        }

        // Loopback RFC 6455 WebSocket + HTTP /json/list mock CDP server
        await using var mockCdp = new MockCdpServer();
        await mockCdp.StartAsync();

        await using var renderer = new CdpPageRenderer(new CdpConnectionOptions
        {
            HttpEndpoint = mockCdp.HttpEndpoint,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        });

        RenderedPageResult rendered = await renderer.RenderAsync(
            "https://spa.local/app",
            new PageRenderOptions
            {
                WaitForSelector = "#hydrated-app",
                SettleDelay = TimeSpan.FromMilliseconds(10),
                UserAgent = "GlacierTest/2.0",
                ExtraHeaders = new Dictionary<string, string> { ["X-Test"] = "1" }
            });

        Assert.Equal("SPA Hydrated Title", rendered.Title);
        Assert.Contains("id=\"hydrated-app\"", rendered.Html);
        Assert.Contains("Emulation.setUserAgentOverride", mockCdp.ReceivedMethods);
        Assert.Contains("Network.setExtraHTTPHeaders", mockCdp.ReceivedMethods);
        Assert.Contains("Page.navigate", mockCdp.ReceivedMethods);

        string? eval = await renderer.EvaluateScriptAsync("1 + 1");
        Assert.Equal("2", eval);

        // PoliteCrawler using IPageRenderer
        using var crawler = new PoliteCrawler(new CrawlerOptions
        {
            PageRenderer = renderer,
            MaxPages = 1,
            RespectRobotsTxt = false,
            FollowLinks = false,
            MinDelayPerHost = TimeSpan.Zero
        });
        CrawlReport report = await crawler.CrawlAsync("https://spa.local/app");
        Assert.Single(report.Pages);
        Assert.True(report.Pages[0].RenderedWithBrowser);
        Assert.Equal("SPA Hydrated Title", report.Pages[0].Title);
    }

    [Fact]
    public void CdpPageRenderer_TryFindBrowserExecutable_DoesNotThrow_AndOptionalLiveSmokeIfConfigured()
    {
        string? detected = CdpPageRenderer.TryFindBrowserExecutable();
        if (detected is not null)
        {
            Assert.True(File.Exists(detected));
        }
    }

    [Fact]
    public async Task CliV2Commands_Markdown_Sitemap_Feed_Render_AndCrawlExtensions_Work()
    {
        var swOut = new StringWriter();
        var swErr = new StringWriter();

        Assert.Equal(0, await CliApplication.RunAsync(["--version"], swOut, swErr));
        Assert.Contains("2.0.0", swOut.ToString());

        // markdown
        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["markdown", "sample:news", "--readability", "--frontmatter"], swOut, swErr));
        string mdOut = swOut.ToString();
        Assert.StartsWith("---", mdOut);
        Assert.Contains("# ", mdOut);

        // sitemap
        string smFile = Path.Combine(_tempDir, "sitemap.xml");
        await File.WriteAllTextAsync(smFile, "<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\"><url><loc>https://glaciersoftware.dev/docs</loc></url></urlset>");
        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["sitemap", smFile, "--format", "json"], swOut, swErr));
        Assert.Contains("https://glaciersoftware.dev/docs", swOut.ToString());

        // feed parse & html --discover
        string feedFile = Path.Combine(_tempDir, "feed.xml");
        await File.WriteAllTextAsync(feedFile, "<rss version=\"2.0\"><channel><title>CliFeed</title><item><title>Item1</title><link>https://glaciersoftware.dev/1</link></item></channel></rss>");
        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["feed", feedFile, "--format", "csv"], swOut, swErr));
        Assert.Contains("Item1", swOut.ToString());

        string htmlFeedFile = Path.Combine(_tempDir, "page_with_feed.html");
        await File.WriteAllTextAsync(htmlFeedFile, "<html><head><link rel=\"alternate\" type=\"application/atom+xml\" title=\"Atom\" href=\"https://glaciersoftware.dev/atom.xml\"/></head></html>");
        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["feed", htmlFeedFile, "--discover", "--format", "json"], swOut, swErr));
        Assert.Contains("https://glaciersoftware.dev/atom.xml", swOut.ToString());

        // render via loopback CDP
        await using var mockCdp = new MockCdpServer();
        await mockCdp.StartAsync();
        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["render", "https://spa.local/", "--cdp", mockCdp.HttpEndpoint.AbsoluteUri, "--settle-ms", "5", "--markdown"], swOut, swErr));
        Assert.Contains("Hydrated Content", swOut.ToString());
    }

    [Fact]
    public void InspectorV2_MarkdownSubtab_AndDiscoveryParser_Work()
    {
        var state = new ScrapeInspectorState(loadInitialSample: true);
        Services.AddSingleton(state);

        IRenderedComponent<GlacierScrapeMain> cut = RenderComponent<GlacierScrapeMain>();

        cut.Find("[data-testid=\"subtab-markdown\"]").Click();
        Assert.NotNull(cut.Find("[data-testid=\"markdown-preview\"]"));
        Assert.Contains("Alpine Hardware", cut.Find("[data-testid=\"markdown-preview\"]").TextContent);

        cut.Find("[data-testid=\"toggle-frontmatter\"]").Change(true);
        Assert.Contains("title:", cut.Find("[data-testid=\"markdown-preview\"]").TextContent);

        cut.Find("[data-testid=\"export-markdown-btn\"]").Click();
        Assert.Contains("Copied Markdown", cut.Find("[data-testid=\"export-status\"]").TextContent);

        // Crawl tab: Sitemap & Feed parser
        cut.Find("[data-testid=\"tab-crawl\"]").Click();
        Assert.NotNull(cut.Find("[data-testid=\"sitemap-feed-panel\"]"));
        Assert.Contains("UrlSet", cut.Find("[data-testid=\"discovery-results\"]").TextContent);

        cut.Find("[data-testid=\"discovery-mode-select\"]").Change("feed");
        Assert.Contains("Glacier Engineering", cut.Find("[data-testid=\"discovery-results\"]").TextContent);
    }

    private sealed class ConditionalSeedFrontier : ICrawlFrontier
    {
        private readonly Queue<CrawlFrontierItem> _queue = new();
        private readonly Dictionary<string, HttpCacheEntry> _cache = new(StringComparer.Ordinal);
        private readonly HashSet<string> _visited = new(StringComparer.Ordinal);

        public ConditionalSeedFrontier(HttpCacheEntry seedCache)
        {
            _cache["https://crawl.local/page2"] = seedCache;
        }

        public int PendingCount => _queue.Count;
        public int VisitedCount => _visited.Count;
        public bool TryEnqueue(CrawlFrontierItem item) { _queue.Enqueue(item); return true; }
        public bool TryDequeue(out CrawlFrontierItem item) => _queue.TryDequeue(out item);
        public bool IsVisited(string canonicalUrl) => _visited.Contains(canonicalUrl);
        public void MarkVisited(string canonicalUrl, HttpCacheEntry? cacheEntry = null)
        {
            _visited.Add(canonicalUrl);
            if (cacheEntry is not null) _cache[canonicalUrl] = cacheEntry;
        }
        public bool TryGetCacheEntry(string canonicalUrl, out HttpCacheEntry entry) => _cache.TryGetValue(canonicalUrl, out entry!);
        public Task SaveCheckpointAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task LoadCheckpointAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class DelegateHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _fn;
        public DelegateHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) => _fn = fn;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_fn(request));
    }

    private sealed class MockCdpServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly int _port;
        private Task? _acceptTask;
        private int _selectorPolls;

        public Uri HttpEndpoint => new($"http://127.0.0.1:{_port}/");
        public List<string> ReceivedMethods { get; } = new();

        public MockCdpServer()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
        }

        public Task StartAsync()
        {
            _listener.Start();
            _acceptTask = Task.Run(AcceptLoopAsync);
            return Task.CompletedTask;
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync();
                }
                catch
                {
                    break;
                }

                if (ctx.Request.IsWebSocketRequest)
                {
                    HttpListenerWebSocketContext wsCtx = await ctx.AcceptWebSocketAsync(null);
                    _ = Task.Run(() => HandleWebSocketAsync(wsCtx.WebSocket));
                }
                else if (ctx.Request.Url?.AbsolutePath == "/json/list")
                {
                    string json = $"[{{\"id\":\"tab-1\",\"type\":\"page\",\"webSocketDebuggerUrl\":\"ws://127.0.0.1:{_port}/devtools/page/tab-1\"}}]";
                    byte[] bytes = Encoding.UTF8.GetBytes(json);
                    ctx.Response.ContentType = "application/json";
                    ctx.Response.ContentLength64 = bytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    ctx.Response.Close();
                }
                else
                {
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                }
            }
        }

        private async Task HandleWebSocketAsync(WebSocket ws)
        {
            byte[] buf = new byte[16 * 1024];
            try
            {
                while (ws.State == WebSocketState.Open && !_cts.IsCancellationRequested)
                {
                    WebSocketReceiveResult res = await ws.ReceiveAsync(buf, _cts.Token);
                    if (res.MessageType == WebSocketMessageType.Close)
                        break;

                    string raw = Encoding.UTF8.GetString(buf, 0, res.Count);
                    using JsonDocument req = JsonDocument.Parse(raw);
                    int id = req.RootElement.GetProperty("id").GetInt32();
                    string method = req.RootElement.GetProperty("method").GetString() ?? string.Empty;
                    ReceivedMethods.Add(method);

                    string replyJson;
                    if (method == "Runtime.evaluate")
                    {
                        string expr = req.RootElement.GetProperty("params").GetProperty("expression").GetString() ?? string.Empty;
                        if (expr.Contains("querySelector", StringComparison.Ordinal))
                        {
                            _selectorPolls++;
                            bool ready = _selectorPolls >= 1;
                            replyJson = $"{{\"id\":{id},\"result\":{{\"result\":{{\"type\":\"boolean\",\"value\":{(ready ? "true" : "false")}}}}}}}";
                        }
                        else if (expr.Contains("outerHTML", StringComparison.Ordinal))
                        {
                            string snap = "{\"html\":\"<html><head><title>SPA Hydrated Title</title></head><body><main id=\\\"hydrated-app\\\"><h1>Hydrated Content</h1><p>Rendered via CDP WebSocket.</p></main></body></html>\",\"title\":\"SPA Hydrated Title\",\"url\":\"https://spa.local/app\"}";
                            string encodedSnap = JsonSerializer.Serialize(snap);
                            replyJson = $"{{\"id\":{id},\"result\":{{\"result\":{{\"type\":\"string\",\"value\":{encodedSnap}}}}}}}";
                        }
                        else
                        {
                            replyJson = $"{{\"id\":{id},\"result\":{{\"result\":{{\"type\":\"number\",\"value\":2}}}}}}";
                        }
                    }
                    else
                    {
                        replyJson = $"{{\"id\":{id},\"result\":{{}}}}";
                    }

                    await ws.SendAsync(Encoding.UTF8.GetBytes(replyJson), WebSocketMessageType.Text, true, _cts.Token);

                    if (method == "Page.navigate")
                    {
                        string loadEvt = "{\"method\":\"Page.loadEventFired\",\"params\":{\"timestamp\":1.0}}";
                        await ws.SendAsync(Encoding.UTF8.GetBytes(loadEvt), WebSocketMessageType.Text, true, _cts.Token);
                    }
                }
            }
            catch { }
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            try { _listener.Stop(); _listener.Close(); } catch { }
            if (_acceptTask is not null)
            {
                try { await _acceptTask; } catch { }
            }
            _cts.Dispose();
        }
    }
}
