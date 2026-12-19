using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Playwright;
using Xunit;

namespace Glacier.Scrape.Tests;

[Trait("Category", "E2E")]
public sealed class ScrapeInspectorWebViewE2ETests
{
    private static readonly string ScreenshotDir = ResolveScreenshotDir();

    private static string ResolveScreenshotDir()
    {
        string? overrideDir = Environment.GetEnvironmentVariable("GLACIER_E2E_SCREENSHOT_DIR");
        return !string.IsNullOrWhiteSpace(overrideDir)
            ? overrideDir
            : Path.Combine(Path.GetTempPath(), "glacier-scrape-e2e");
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string? FindBuiltAppExe()
    {
        string baseDir = AppContext.BaseDirectory;
        string repoRoot = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", ".."));
        string releaseExe = Path.Combine(repoRoot, "src", "Glacier.Scrape.App", "bin", "Release", "net10.0", "Glacier.Scrape.App.exe");
        if (File.Exists(releaseExe)) return releaseExe;
        string debugExe = Path.Combine(repoRoot, "src", "Glacier.Scrape.App", "bin", "Debug", "net10.0", "Glacier.Scrape.App.exe");
        return File.Exists(debugExe) ? debugExe : null;
    }

    private static async Task WaitForCdpReadyAsync(int cdpPort, int maxAttempts = 60, int delayMs = 250)
    {
        using var handler = new HttpClientHandler { UseProxy = false };
        using var probe = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) };

        for (int i = 0; i < maxAttempts; i++)
        {
            try
            {
                using var resp = await probe.GetAsync($"http://localhost:{cdpPort}/json/version");
                if (resp.IsSuccessStatusCode)
                    return;
            }
            catch
            {
                // WebView2 DevTools still starting
            }
            await Task.Delay(delayMs);
        }

        throw new TimeoutException($"WebView2 CDP endpoint http://localhost:{cdpPort}/json/version did not become ready.");
    }

    private static async Task<string?> CheckHorizontalOverflowOrClippedHudAsync(
        IPage page,
        ICDPSession? cdp = null,
        int? targetWidth = null,
        int? targetHeight = null)
    {
        if (targetWidth.HasValue && targetHeight.HasValue)
        {
            await page.SetViewportSizeAsync(targetWidth.Value, targetHeight.Value);
            await page.WaitForTimeoutAsync(200);
        }

        string? result = await page.EvaluateAsync<string?>(@"() => {
            const docEl = document.documentElement;
            if (docEl.scrollWidth > window.innerWidth) {
                return `Horizontal overflow at ${window.innerWidth}x${window.innerHeight}: scrollWidth=${docEl.scrollWidth} > innerWidth=${window.innerWidth}`;
            }

            const hud = document.querySelector('.gs-hud');
            if (hud) {
                const hRect = hud.getBoundingClientRect();
                if (hRect.right > window.innerWidth + 1) {
                    return `HUD overflows viewport at ${window.innerWidth}x${window.innerHeight}: right=${hRect.right} > innerWidth=${window.innerWidth}`;
                }
                const controls = hud.querySelectorAll('button, .gs-app-title, .gs-telemetry-pill');
                for (const el of controls) {
                    const style = window.getComputedStyle(el);
                    if (style.display === 'none' || style.visibility === 'hidden') continue;
                    const r = el.getBoundingClientRect();
                    if (r.width === 0 && r.height === 0) continue;
                    if (r.right > hRect.right + 1 || r.left < hRect.left - 1) {
                        return `HUD control clipped at ${window.innerWidth}x${window.innerHeight}: '${el.className || el.tagName}' rect=[${r.left.toFixed(1)}, ${r.right.toFixed(1)}] outside hud=[${hRect.left.toFixed(1)}, ${hRect.right.toFixed(1)}]`;
                    }
                }
            }
            return null;
        }");

        if (targetWidth.HasValue && targetHeight.HasValue && cdp is not null)
        {
            await cdp.SendAsync("Emulation.clearDeviceMetricsOverride");
            await page.WaitForTimeoutAsync(150);
        }

        return result;
    }

    [Fact]
    public async Task DesktopApp_Playwright_WebView2_WalksInspectorTabsThemesAndHelpDrawer()
    {
        if (Environment.GetEnvironmentVariable("GLACIER_RUN_E2E") != "1")
            return;

        string? exePath = FindBuiltAppExe();
        Assert.False(string.IsNullOrEmpty(exePath), "Glacier.Scrape.App.exe not found. Build Release or Debug first.");

        Directory.CreateDirectory(ScreenshotDir);
        int cdpPort = GetFreeTcpPort();
        string userDataDir = Path.Combine(Path.GetTempPath(), "glacier_scrape_wv2_e2e_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(userDataDir);

        string? prevNoProxy = Environment.GetEnvironmentVariable("NO_PROXY");
        string? prevLowerNoProxy = Environment.GetEnvironmentVariable("no_proxy");
        Environment.SetEnvironmentVariable("NO_PROXY", "localhost,127.0.0.1");
        Environment.SetEnvironmentVariable("no_proxy", "localhost,127.0.0.1");

        var psi = new ProcessStartInfo
        {
            FileName = exePath!,
            WorkingDirectory = Path.GetDirectoryName(exePath)!,
            UseShellExecute = false
        };
        psi.Environment["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = $"--remote-debugging-port={cdpPort}";
        psi.Environment["WEBVIEW2_USER_DATA_FOLDER"] = userDataDir;
        psi.Environment["NO_PROXY"] = "localhost,127.0.0.1";
        psi.Environment["no_proxy"] = "localhost,127.0.0.1";

        using var proc = Process.Start(psi);
        Assert.NotNull(proc);

        try
        {
            await WaitForCdpReadyAsync(cdpPort);

            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://localhost:{cdpPort}");
            var page = browser.Contexts[0].Pages[0];
            await using var cdp = await page.Context.NewCDPSessionAsync(page);

            var consoleErrors = new List<string>();
            var pageErrors = new List<string>();
            page.Console += (_, msg) =>
            {
                if (msg.Type == "error")
                    consoleErrors.Add(msg.Text);
            };
            page.PageError += (_, err) => pageErrors.Add(err);

            await page.WaitForSelectorAsync("[data-testid='scrape-app-shell']");
            await Assertions.Expect(page.Locator("[data-testid='hud-alloc']")).ToHaveTextAsync("0 B");

            // Layout checks at native, 1280x800, and 1480x940
            var layoutIssues = new List<string>();
            if (await CheckHorizontalOverflowOrClippedHudAsync(page) is { } issueNative)
                layoutIssues.Add(issueNative);
            if (await CheckHorizontalOverflowOrClippedHudAsync(page, cdp, 1280, 800) is { } issue1280)
                layoutIssues.Add(issue1280);
            if (await CheckHorizontalOverflowOrClippedHudAsync(page, cdp, 1480, 940) is { } issue1480)
                layoutIssues.Add(issue1480);

            // Switch sample pages & test live CSS selector
            await page.SelectOptionAsync("[data-testid='sample-selector']", "financial");
            await page.WaitForSelectorAsync("[data-testid='match-count-badge']");
            await page.ClickAsync("[data-testid='subtab-tables']");
            await page.WaitForSelectorAsync("[data-testid='extracted-table-grid']");

            await page.SelectOptionAsync("[data-testid='sample-selector']", "ecommerce");
            await page.ClickAsync("[data-testid='subtab-matches']");
            await page.FillAsync("[data-testid='css-selector-input']", "article.product-card");
            await Assertions.Expect(page.Locator("[data-testid='match-count-badge']")).ToHaveTextAsync("4 matches");

            await page.ScreenshotAsync(new PageScreenshotOptions
            {
                Path = Path.Combine(ScreenshotDir, "e2e_inspector_dark.png")
            });

            // Toggle Dark -> Light theme & verify CSS data-theme
            await page.ClickAsync("[data-testid='theme-toggle-btn']");
            string? themeAttr = await page.GetAttributeAsync("[data-testid='scrape-app-shell']", "data-theme");
            Assert.Equal("light", themeAttr);
            await page.ScreenshotAsync(new PageScreenshotOptions
            {
                Path = Path.Combine(ScreenshotDir, "e2e_inspector_light.png")
            });
            await page.ClickAsync("[data-testid='theme-toggle-btn']");

            // Open HelpDrawer, verify Escape key dismissal, then reopen & test selector chip
            await page.ClickAsync("[data-testid='help-toggle-btn']");
            await page.WaitForSelectorAsync("[data-testid='help-search-input']");
            await page.Keyboard.PressAsync("Escape");
            await Assertions.Expect(page.Locator(".gs-help-drawer")).ToHaveCountAsync(0);

            await page.ClickAsync("[data-testid='help-toggle-btn']");
            await page.WaitForSelectorAsync("[data-testid='help-search-input']");
            await page.ScreenshotAsync(new PageScreenshotOptions
            {
                Path = Path.Combine(ScreenshotDir, "e2e_help_drawer.png")
            });
            await page.FillAsync("[data-testid='help-search-input']", "not");
            await page.ClickAsync("[data-testid='cheatsheet-not']");
            await Assertions.Expect(page.Locator("[data-testid='match-count-badge']")).ToHaveTextAsync("3 matches");

            // Verify 110% CSS zoom containment without overflow/clipping
            await page.ClickAsync("[data-testid='zoom-toggle-btn']");
            await Assertions.Expect(page.Locator("[data-testid='zoom-toggle-btn']")).ToHaveTextAsync("110%");
            bool zoomedContained = await page.EvaluateAsync<bool>(@"() => {
                const shell = document.querySelector('.gs-app-shell');
                const hud = document.querySelector('.gs-hud');
                if (!shell || !hud) return false;
                const sr = shell.getBoundingClientRect();
                const hr = hud.getBoundingClientRect();
                return document.documentElement.scrollWidth <= window.innerWidth + 1
                    && sr.right <= window.innerWidth + 1
                    && sr.bottom <= window.innerHeight + 1
                    && hr.right <= window.innerWidth + 1;
            }");
            Assert.True(zoomedContained, "110% CSS zoom overflowed .gs-app-shell or .gs-hud.");
            if (await CheckHorizontalOverflowOrClippedHudAsync(page) is { } issueZoom110)
                layoutIssues.Add(issueZoom110);
            await page.ClickAsync("[data-testid='zoom-toggle-btn']");
            await page.ClickAsync("[data-testid='zoom-toggle-btn']");
            await Assertions.Expect(page.Locator("[data-testid='zoom-toggle-btn']")).ToHaveTextAsync("100%");

            // Readability & Markdown subtab (v2.0.0)
            await page.SelectOptionAsync("[data-testid='sample-selector']", "news");
            await page.ClickAsync("[data-testid='subtab-markdown']");
            await page.WaitForSelectorAsync("[data-testid='readability-score-pill']");
            await Assertions.Expect(page.Locator("[data-testid='markdown-preview']")).ToContainTextAsync("SIMD");
            await page.ClickAsync("[data-testid='toggle-frontmatter']");
            await Assertions.Expect(page.Locator("[data-testid='markdown-preview']")).ToContainTextAsync("title:");
            await page.ClickAsync("[data-testid='export-markdown-btn']");
            await Assertions.Expect(page.Locator("[data-testid='export-status']")).ToContainTextAsync("Copied Markdown");

            // Invalid URL fetch status handling (zero uncaught console/page errors)
            await page.FillAsync("[data-testid='url-fetch-input']", "not-a-valid-url");
            await page.ClickAsync("[data-testid='url-fetch-btn']");
            await Assertions.Expect(page.Locator("[data-testid='scrape-app-shell']")).ToContainTextAsync("Enter a valid http:// or https:// URL.");

            // Crawl Simulator, Robots.txt & Sitemap/Feed Discovery tab
            await page.SelectOptionAsync("[data-testid='sample-selector']", "ecommerce");
            await page.ClickAsync("[data-testid='tab-crawl']");
            await page.WaitForSelectorAsync("[data-testid='robots-test-btn']");
            await page.ClickAsync("[data-testid='robots-test-btn']");
            await Assertions.Expect(page.Locator("[data-testid='robots-verdict']")).ToContainTextAsync("DISALLOW");
            await page.ClickAsync("[data-testid='run-crawl-sim-btn']");
            await page.WaitForSelectorAsync("[data-testid='crawl-results-table']");

            await page.WaitForSelectorAsync("[data-testid='sitemap-feed-panel']");
            await Assertions.Expect(page.Locator("[data-testid='discovery-results']")).ToContainTextAsync("UrlSet");
            await page.SelectOptionAsync("[data-testid='discovery-mode-select']", "feed");
            await Assertions.Expect(page.Locator("[data-testid='discovery-results']")).ToContainTextAsync("Rss");
            await page.FillAsync("[data-testid='discovery-xml-input']", "<rss><broken");
            await page.ClickAsync("[data-testid='discovery-parse-btn']");
            await page.WaitForSelectorAsync("[data-testid='discovery-error']");

            await page.ScreenshotAsync(new PageScreenshotOptions
            {
                Path = Path.Combine(ScreenshotDir, "e2e_crawl_tab.png")
            });

            Assert.Empty(layoutIssues);
            Assert.Empty(consoleErrors);
            Assert.Empty(pageErrors);
        }
        finally
        {
            Environment.SetEnvironmentVariable("NO_PROXY", prevNoProxy);
            Environment.SetEnvironmentVariable("no_proxy", prevLowerNoProxy);
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                }
            }
            catch { }
            try
            {
                if (Directory.Exists(userDataDir))
                    Directory.Delete(userDataDir, recursive: true);
            }
            catch { }
        }
    }
}
