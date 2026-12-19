using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Glacier.Scrape.App.Components;
using Glacier.Scrape.App.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Glacier.Scrape.Tests;

public sealed class UiChromeAndA11yAuditTests : TestContext
{
    private static readonly Regex PlaceholderTokenRegex = new(@"\b(TODO|TBD|Placeholder)\b|\?\?\?", RegexOptions.Compiled);

    private static readonly string[] MojibakeMarkers =
    [
        "âš¡",
        "ðŸ",
        "â†",
        "â–",
        "â€¢",
        "Ã—",
        "Ã©",
        "\uFFFD"
    ];

    public UiChromeAndA11yAuditTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private static string FindAppSourceDir()
    {
        string baseDir = AppContext.BaseDirectory;
        string repoRoot = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", ".."));
        return Path.Combine(repoRoot, "src", "Glacier.Scrape.App");
    }

    [Fact]
    public void SourceFiles_ContainZeroPlaceholdersMojibakeTailwindBlueOrJsEval()
    {
        string appDir = FindAppSourceDir();
        Assert.True(Directory.Exists(appDir), $"App source dir not found: {appDir}");

        string[] extensions = [".razor", ".css", ".js", ".html", ".cs"];
        List<string> files = Directory
            .EnumerateFiles(appDir, "*.*", SearchOption.AllDirectories)
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.NotEmpty(files);

        foreach (string file in files)
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotMatch(PlaceholderTokenRegex, text);
            Assert.DoesNotContain("#3b82f6", text, StringComparison.OrdinalIgnoreCase);

            foreach (string bad in MojibakeMarkers)
            {
                Assert.DoesNotContain(bad, text, StringComparison.Ordinal);
            }

            if (Path.GetExtension(file).Equals(".js", StringComparison.OrdinalIgnoreCase))
            {
                Assert.DoesNotContain("eval(", text, StringComparison.Ordinal);
                Assert.DoesNotContain("new Function(", text, StringComparison.Ordinal);
                Assert.DoesNotContain("innerHTML", text, StringComparison.Ordinal);
                Assert.DoesNotContain("outerHTML", text, StringComparison.Ordinal);
                Assert.DoesNotContain("document.write(", text, StringComparison.Ordinal);
            }

            if (Path.GetExtension(file).Equals(".razor", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(file).Equals(".cs", StringComparison.OrdinalIgnoreCase))
            {
                Assert.DoesNotContain("MarkupString", text, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void RenderedViews_EnforceAriaLandmarksAccessibleControlsAndZeroMojibake()
    {
        var state = new ScrapeInspectorState(loadInitialSample: true);
        Services.AddSingleton(state);

        IRenderedComponent<GlacierScrapeMain> cut = RenderComponent<GlacierScrapeMain>();

        // Required landmarks & brand crest accessibility
        Assert.NotNull(cut.Find("nav[aria-label='Primary Workspace']"));
        Assert.NotNull(cut.Find("[data-testid='sample-selector'][aria-label]"));
        Assert.NotNull(cut.Find("[data-testid='css-selector-input'][aria-label]"));
        Assert.NotNull(cut.Find("[data-testid='zoom-toggle-btn'][aria-label]"));
        Assert.NotNull(cut.Find("[data-testid='theme-toggle-btn'][aria-label]"));
        Assert.NotNull(cut.Find("[data-testid='help-toggle-btn'][aria-label]"));

        // Every rendered button must have visible text or aria-label
        foreach (IElement btn in cut.FindAll("button"))
        {
            string label = (btn.TextContent + btn.GetAttribute("aria-label")).Trim();
            Assert.False(string.IsNullOrWhiteSpace(label), $"Unlabeled button: {btn.OuterHtml}");
        }

        // Open HelpDrawer and verify dialog ARIA attributes + zero placeholders/mojibake
        cut.Find("[data-testid='help-toggle-btn']").Click();
        IElement dialog = cut.Find("[role='dialog']");
        Assert.Equal("true", dialog.GetAttribute("aria-modal"));
        Assert.False(string.IsNullOrWhiteSpace(dialog.GetAttribute("aria-label")));
        Assert.NotNull(cut.Find("[data-testid='help-search-input'][aria-label]"));
        Assert.DoesNotMatch(PlaceholderTokenRegex, cut.Markup);
        foreach (string bad in MojibakeMarkers)
            Assert.DoesNotContain(bad, cut.Markup, StringComparison.Ordinal);

        // Switch to Crawl view and check inputs
        cut.Find("[data-testid='help-close-btn']").Click();
        cut.Find("[data-testid='tab-crawl']").Click();
        Assert.NotNull(cut.Find("[data-testid='robots-ua-input'][aria-label]"));
        Assert.NotNull(cut.Find("[data-testid='robots-path-input'][aria-label]"));
        Assert.DoesNotMatch(PlaceholderTokenRegex, cut.Markup);
    }
}
