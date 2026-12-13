using System.Net;
using System.Text;
using Bunit;
using Glacier.Scrape.App.Components;
using Glacier.Scrape.App.Components.Shared;
using Glacier.Scrape.App.Services;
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
}
