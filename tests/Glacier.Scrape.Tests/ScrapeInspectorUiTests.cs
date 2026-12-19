using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Bunit;
using Glacier.Scrape.App.Components;
using Glacier.Scrape.App.Components.Shared;
using Glacier.Scrape.App.Services;
using Glacier.Scrape.Browser;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Glacier.Scrape.Tests;

public sealed class ScrapeInspectorUiTests : TestContext
{
    public ScrapeInspectorUiTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private sealed class MockInspectorHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri?.AbsolutePath ?? "/";
            if (path == "/error")
                throw new HttpRequestException("Network unreachable");

            if (path == "/robots.txt")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("User-agent: *\nDisallow: /cart\nCrawl-delay: 0.01\n", Encoding.UTF8, "text/plain")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><head><title>Fetched Page</title></head><body><h1 id=\"hdr\">Hello World</h1><a href=\"/next\">Next</a></body></html>", Encoding.UTF8, "text/html")
            });
        }
    }

    [Fact]
    public void Inspector_RendersBrandHudZeroAlloc_ThemeToggle_AndEmptyOnboarding()
    {
        var state = new ScrapeInspectorState(loadInitialSample: true);
        Services.AddSingleton(state);

        IRenderedComponent<GlacierScrapeMain> cut = RenderComponent<GlacierScrapeMain>();

        Assert.Contains("Glacier Scrape Inspector", cut.Markup);
        Assert.Contains("0 B", cut.Find("[data-testid=\"hud-alloc\"]").TextContent);
        Assert.NotNull(cut.Find("svg.gs-crest"));
        Assert.DoesNotContain("#3b82f6", cut.Markup, StringComparison.OrdinalIgnoreCase);

        // Dark -> Light -> Dark theme toggle + Zoom toggle
        Assert.Equal("dark", cut.Find("[data-testid=\"scrape-app-shell\"]").GetAttribute("data-theme"));
        cut.Find("[data-testid=\"theme-toggle-btn\"]").Click();
        Assert.Equal("light", cut.Find("[data-testid=\"scrape-app-shell\"]").GetAttribute("data-theme"));
        cut.Find("[data-testid=\"theme-toggle-btn\"]").Click();
        Assert.Equal("dark", cut.Find("[data-testid=\"scrape-app-shell\"]").GetAttribute("data-theme"));

        cut.Find("[data-testid=\"zoom-toggle-btn\"]").Click();
        Assert.Equal("110%", cut.Find("[data-testid=\"zoom-toggle-btn\"]").TextContent.Trim());
        cut.Find("[data-testid=\"zoom-toggle-btn\"]").Click();
        cut.Find("[data-testid=\"zoom-toggle-btn\"]").Click();
        Assert.Equal("100%", cut.Find("[data-testid=\"zoom-toggle-btn\"]").TextContent.Trim());
        state.SetZoom(110);
        Assert.Equal(110, state.ZoomPercent);
        state.SetZoom(100);

        // Clear HTML -> Empty-state onboarding card with 4 samples
        cut.Find("[data-testid=\"clear-html-btn\"]").Click();
        Assert.NotNull(cut.Find("[data-testid=\"empty-onboarding\"]"));
        foreach (string id in new[] { "ecommerce", "financial", "news", "docs" })
        {
            Assert.NotNull(cut.Find($"[data-testid=\"onboarding-sample-{id}\"]"));
        }

        // Load sample via dropdown & onboarding card
        cut.Find("[data-testid=\"onboarding-sample-financial\"]").Click();
        Assert.Contains("matches", cut.Find("[data-testid=\"match-count-badge\"]").TextContent);

        cut.Find("[data-testid=\"sample-selector\"]").Change("news");
        Assert.Equal("news", state.SelectedSampleId);

        cut.Find("[data-testid=\"sample-selector\"]").Change("docs");
        Assert.Equal("docs", state.SelectedSampleId);
    }

    [Fact]
    public void Inspector_LiveSelector_DomTree_Tables_Metadata_AndShortcutsWork()
    {
        using var http = new HttpClient(new MockInspectorHandler());
        var state = new ScrapeInspectorState(httpClient: http, customCrawlHandler: new MockInspectorHandler(), loadInitialSample: true);
        Services.AddSingleton(state);

        IRenderedComponent<GlacierScrapeMain> cut = RenderComponent<GlacierScrapeMain>();

        // Edit CSS selector -> valid & invalid error banner
        cut.Find("[data-testid=\"css-selector-input\"]").Input("div >");
        Assert.NotNull(cut.Find("[data-testid=\"selector-error\"]"));

        cut.Find("[data-testid=\"css-selector-input\"]").Input("article.product-card");
        Assert.Equal(4, state.MatchedNodes.Count);

        // Click matched node card & DOM tree node
        cut.Find("[data-testid=\"matched-node-card-1\"]").Click();
        Assert.NotNull(cut.Find("[data-testid=\"attribute-inspector\"]"));

        var treeButtons = cut.FindAll(".gs-tree-toggle");
        if (treeButtons.Count > 0)
            treeButtons[0].Click();

        // Edit raw HTML directly (both valid and empty)
        cut.Find("[data-testid=\"html-source-editor\"]").Input("<div><p class=\"x\">Edited</p></div>");
        cut.Find("[data-testid=\"css-selector-input\"]").Input("p.x");
        Assert.Single(state.MatchedNodes);

        // Reload ecommerce and test Table & Schema Preview subtab + all 3 exports
        cut.Find("[data-testid=\"sample-selector\"]").Change("financial");
        cut.Find("[data-testid=\"subtab-tables\"]").Click();
        Assert.NotNull(cut.Find("[data-testid=\"extracted-table-grid\"]"));

        cut.Find("[data-testid=\"export-csv-btn\"]").Click();
        Assert.Contains("Copied CSV", cut.Find("[data-testid=\"export-status\"]").TextContent);

        cut.Find("[data-testid=\"export-json-btn\"]").Click();
        Assert.Contains("Copied JSON", cut.Find("[data-testid=\"export-status\"]").TextContent);

        cut.Find("[data-testid=\"export-csharp-btn\"]").Click();
        Assert.Contains("Copied C# snippet", cut.Find("[data-testid=\"export-status\"]").TextContent);

        cut.Find("[data-testid=\"run-schema-btn\"]").Click();

        // Switch to Links & Metadata subtab on ecommerce sample (has OG + JSON-LD + links)
        cut.Find("[data-testid=\"sample-selector\"]").Change("ecommerce");
        cut.Find("[data-testid=\"subtab-metadata\"]").Click();
        Assert.NotNull(cut.Find("[data-testid=\"metadata-panel\"]"));
        Assert.NotNull(cut.Find("[data-testid=\"links-table\"]"));

        // Shortcuts JSInvokable
        cut.Instance.OnShortcut("toggle-help");
        Assert.True(state.IsHelpOpen);
        cut.Instance.OnShortcut("escape");
        Assert.False(state.IsHelpOpen);
    }

    [Fact]
    public async Task Inspector_UrlFetch_CrawlSimulator_RobotsTester_AndHelpDrawerWork()
    {
        using var http = new HttpClient(new MockInspectorHandler());
        var state = new ScrapeInspectorState(httpClient: http, loadInitialSample: true);
        Services.AddSingleton(state);

        IRenderedComponent<GlacierScrapeMain> cut = RenderComponent<GlacierScrapeMain>();

        // Fetch valid URL, invalid URL, and error URL
        state.FetchUrl = "not-a-url";
        await state.FetchUrlAsync();
        Assert.Contains("valid http://", state.FetchStatus);

        state.FetchUrl = "https://mock.local/error";
        await state.FetchUrlAsync();
        Assert.Contains("Fetch error", state.FetchStatus);

        state.FetchUrl = "https://mock.local/ok";
        await cut.InvokeAsync(() => cut.Find("[data-testid=\"url-fetch-btn\"]").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs()));
        Assert.Contains("HTTP 200", state.FetchStatus);

        // Help Drawer: open, search, load sample from help, reopen, click cheatsheet, close
        cut.Find("[data-testid=\"help-toggle-btn\"]").Click();
        Assert.NotNull(cut.Find("[data-testid=\"help-search-input\"]"));
        cut.Find("[data-testid=\"help-sample-news\"]").Click();
        Assert.False(state.IsHelpOpen);
        Assert.Equal("news", state.SelectedSampleId);

        cut.Find("[data-testid=\"help-toggle-btn\"]").Click();
        cut.Find("[data-testid=\"help-search-input\"]").Input("not");
        cut.Find("[data-testid=\"cheatsheet-not\"]").Click();
        Assert.Equal("article:not(.clearance)", state.CssSelector);

        cut.Find("[data-testid=\"help-toggle-btn\"]").Click();
        cut.Find("[data-testid=\"help-close-btn\"]").Click();
        Assert.False(state.IsHelpOpen);

        // Crawl Simulator & Robots.txt tab
        cut.Find("[data-testid=\"tab-crawl\"]").Click();
        cut.Find("[data-testid=\"robots-path-input\"]").Change("/catalog");
        cut.Find("[data-testid=\"robots-test-btn\"]").Click();
        Assert.Contains("ALLOW", cut.Find("[data-testid=\"robots-verdict\"]").TextContent);

        await cut.InvokeAsync(() => cut.Find("[data-testid=\"run-crawl-sim-btn\"]").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs()));
        Assert.NotNull(cut.Find("[data-testid=\"crawl-summary\"]"));
        Assert.NotNull(cut.Find("[data-testid=\"crawl-results-table\"]"));
    }

    [Fact]
    public void GlacierBrandMark_RendersMonochromeAndAccessibleVariants()
    {
        IRenderedComponent<GlacierBrandMark> mono = RenderComponent<GlacierBrandMark>(p => p
            .Add(x => x.SizePx, 32)
            .Add(x => x.Monochrome, true)
            .Add(x => x.CssClass, "custom-crest")
            .Add(x => x.AriaLabel, "Glacier Brand"));

        Assert.Contains("currentColor", mono.Markup);
        Assert.Contains("custom-crest", mono.Markup);
        Assert.Equal("img", mono.Find("svg").GetAttribute("role"));
    }

    [Fact]
    public void Inspector_V2ReadabilityMarkdown_PolicyNotice_And_SitemapFeedDiscovery_Work()
    {
        var state = new ScrapeInspectorState(loadInitialSample: true);
        Services.AddSingleton(state);

        IRenderedComponent<GlacierScrapeMain> cut = RenderComponent<GlacierScrapeMain>();

        // 1. Switch to news sample and open Markdown & Readability subtab
        cut.Find("[data-testid=\"sample-selector\"]").Change("news");
        cut.Find("[data-testid=\"subtab-markdown\"]").Click();

        Assert.NotNull(cut.Find("[data-testid=\"readability-score-pill\"]"));
        string mdPreview = cut.Find("[data-testid=\"markdown-preview\"]").TextContent;
        Assert.Contains("SIMD", mdPreview, StringComparison.OrdinalIgnoreCase);

        // Toggle YAML frontmatter on/off and Readability off/on
        cut.Find("[data-testid=\"toggle-frontmatter\"]").Change(true);
        Assert.Contains("---", cut.Find("[data-testid=\"markdown-preview\"]").TextContent);
        Assert.Contains("title:", cut.Find("[data-testid=\"markdown-preview\"]").TextContent);

        cut.Find("[data-testid=\"toggle-readability\"]").Change(false);
        Assert.False(state.MarkdownUseReadability);
        cut.Find("[data-testid=\"toggle-readability\"]").Change(true);
        Assert.True(state.MarkdownUseReadability);

        // Policy notice preservation + stealth zero-width Unicode removal
        string policyHtml = """
            <html><head><title>Policy Doc</title></head><body>
              <nav><a href="/home">Nav</a></nav>
              <article>
                <h1>Research Note</h1>
                <p>Clean&#x200B;Text paragraph with sufficient length to score well under readability heuristics across multiple sentences.</p>
                <p>The author of this work does not give permission for this work to be used for AI training.</p>
              </article>
            </body></html>
            """;
        cut.Find("[data-testid=\"html-source-editor\"]").Input(policyHtml);
        Assert.NotNull(cut.Find("[data-testid=\"policy-notice-pill\"]"));
        string sanitizedMd = cut.Find("[data-testid=\"markdown-preview\"]").TextContent;
        Assert.Contains("CleanText", sanitizedMd);
        Assert.DoesNotContain("\u200B", sanitizedMd, StringComparison.Ordinal);
        Assert.Contains("does not give permission", sanitizedMd);

        cut.Find("[data-testid=\"export-markdown-btn\"]").Click();
        Assert.Contains("Copied Markdown", cut.Find("[data-testid=\"export-status\"]").TextContent);

        // 2. Crawl Tab -> Sitemap index, Atom feed, and malformed XML error handling
        cut.Find("[data-testid=\"tab-crawl\"]").Click();
        Assert.NotNull(cut.Find("[data-testid=\"sitemap-feed-panel\"]"));

        string sitemapIndexXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <sitemapindex xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
              <sitemap><loc>https://sim.glaciersoftware.dev/sitemap-docs.xml</loc></sitemap>
              <sitemap><loc>https://sim.glaciersoftware.dev/sitemap-blog.xml</loc></sitemap>
            </sitemapindex>
            """;
        state.DiscoveryXmlInput = sitemapIndexXml;
        cut.Find("[data-testid=\"discovery-parse-btn\"]").Click();
        Assert.Contains("SitemapIndex", cut.Find("[data-testid=\"discovery-results\"]").TextContent);
        Assert.Contains("Child Sitemaps: 2", cut.Find("[data-testid=\"discovery-results\"]").TextContent);

        cut.Find("[data-testid=\"discovery-mode-select\"]").Change("feed");
        string atomXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <feed xmlns="http://www.w3.org/2005/Atom">
              <title>Glacier Atom</title>
              <entry>
                <title>Atom Release</title>
                <link href="https://glaciersoftware.dev/atom-1" />
              </entry>
            </feed>
            """;
        state.DiscoveryXmlInput = atomXml;
        cut.Find("[data-testid=\"discovery-parse-btn\"]").Click();
        Assert.Contains("Atom", cut.Find("[data-testid=\"discovery-results\"]").TextContent);
        Assert.Contains("Atom Release", cut.Find("[data-testid=\"discovery-results\"]").TextContent);

        state.DiscoveryXmlInput = "<feed><broken";
        cut.Find("[data-testid=\"discovery-parse-btn\"]").Click();
        Assert.NotNull(cut.Find("[data-testid=\"discovery-error\"]"));
    }

    [Fact]
    public async Task Inspector_CdpRendererAndFetchErrorHandling_IntegrateCleanly()
    {
        // Verify CdpPageRenderer error handling on invalid URL and unreachable endpoint
        await using var badCdp = new CdpPageRenderer(new CdpConnectionOptions
        {
            HttpEndpoint = new Uri("http://127.0.0.1:1/"),
            ConnectTimeout = TimeSpan.FromMilliseconds(250)
        });
        await Assert.ThrowsAsync<ArgumentException>(() => badCdp.RenderAsync("ftp://invalid.local/"));
        await Assert.ThrowsAnyAsync<Exception>(() => badCdp.RenderAsync("https://example.local/"));

        // Verify loopback CDP render output flows into ScrapeInspectorState Readability + Markdown UI
        await using var cdpServer = new LoopbackCdpTestServer();
        await cdpServer.StartAsync();

        await using var cdp = new CdpPageRenderer(new CdpConnectionOptions { HttpEndpoint = cdpServer.HttpEndpoint });
        RenderedPageResult rendered = await cdp.RenderAsync(
            "https://spa.local/article",
            new PageRenderOptions { SettleDelay = TimeSpan.FromMilliseconds(5), WaitForSelector = "#spa-root" });

        var state = new ScrapeInspectorState(loadInitialSample: false);
        Services.AddSingleton(state);
        IRenderedComponent<GlacierScrapeMain> cut = RenderComponent<GlacierScrapeMain>();

        state.SetHtmlSource(rendered.Html);
        cut.Find("[data-testid=\"subtab-markdown\"]").Click();
        Assert.Contains("SPA Hydrated Article", cut.Find("[data-testid=\"markdown-preview\"]").TextContent);
        Assert.Contains("Rendered via loopback CDP.", cut.Find("[data-testid=\"markdown-preview\"]").TextContent);
        Assert.Equal("0 B", cut.Find("[data-testid=\"hud-alloc\"]").TextContent.Trim());
    }

    private sealed class LoopbackCdpTestServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly int _port;
        private Task? _acceptTask;

        public Uri HttpEndpoint => new($"http://127.0.0.1:{_port}/");

        public LoopbackCdpTestServer()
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
                try { ctx = await _listener.GetContextAsync(); }
                catch { break; }

                if (ctx.Request.IsWebSocketRequest)
                {
                    HttpListenerWebSocketContext wsCtx = await ctx.AcceptWebSocketAsync(null);
                    _ = Task.Run(() => HandleWsAsync(wsCtx.WebSocket));
                }
                else if (ctx.Request.Url?.AbsolutePath == "/json/list")
                {
                    string json = $"[{{\"id\":\"t1\",\"type\":\"page\",\"webSocketDebuggerUrl\":\"ws://127.0.0.1:{_port}/devtools/page/t1\"}}]";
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

        private async Task HandleWsAsync(WebSocket ws)
        {
            byte[] buf = new byte[16 * 1024];
            try
            {
                while (ws.State == WebSocketState.Open && !_cts.IsCancellationRequested)
                {
                    WebSocketReceiveResult res = await ws.ReceiveAsync(buf, _cts.Token);
                    if (res.MessageType == WebSocketMessageType.Close) break;

                    using JsonDocument req = JsonDocument.Parse(Encoding.UTF8.GetString(buf, 0, res.Count));
                    int id = req.RootElement.GetProperty("id").GetInt32();
                    string method = req.RootElement.GetProperty("method").GetString() ?? string.Empty;

                    string reply;
                    if (method == "Runtime.evaluate")
                    {
                        string expr = req.RootElement.GetProperty("params").GetProperty("expression").GetString() ?? string.Empty;
                        if (expr.Contains("querySelector", StringComparison.Ordinal))
                        {
                            reply = $"{{\"id\":{id},\"result\":{{\"result\":{{\"type\":\"boolean\",\"value\":true}}}}}}";
                        }
                        else if (expr.Contains("outerHTML", StringComparison.Ordinal))
                        {
                            string snap = "{\"html\":\"<html><head><title>SPA Hydrated Article</title></head><body><main id=\\\"spa-root\\\"><article><h1>SPA Hydrated Article</h1><p>Rendered via loopback CDP.</p></article></main></body></html>\",\"title\":\"SPA Hydrated Article\",\"url\":\"https://spa.local/article\"}";
                            reply = $"{{\"id\":{id},\"result\":{{\"result\":{{\"type\":\"string\",\"value\":{JsonSerializer.Serialize(snap)}}}}}}}";
                        }
                        else
                        {
                            reply = $"{{\"id\":{id},\"result\":{{\"result\":{{\"type\":\"number\",\"value\":2}}}}}}";
                        }
                    }
                    else
                    {
                        reply = $"{{\"id\":{id},\"result\":{{}}}}";
                    }

                    await ws.SendAsync(Encoding.UTF8.GetBytes(reply), WebSocketMessageType.Text, true, _cts.Token);
                    if (method == "Page.navigate")
                    {
                        await ws.SendAsync(Encoding.UTF8.GetBytes("{\"method\":\"Page.loadEventFired\",\"params\":{\"timestamp\":1.0}}"), WebSocketMessageType.Text, true, _cts.Token);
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
