using Glacier.Scrape.Dom;
using Glacier.Scrape.Selectors;
using Xunit;

namespace Glacier.Scrape.Tests;

public sealed class CssSelectorEngineTests
{
    private const string SampleDom = """
        <div id="root" class="container main">
          <header class="top-bar">
            <h1 id="title">Title</h1>
            <p class="subtitle">Sub</p>
            <span class="note">Note 1</span>
            <span class="note highlight">Note 2</span>
          </header>
          <ul class="items">
            <li data-id="1" data-tags="alpha beta" lang="en-US">First</li>
            <li data-id="2" data-tags="beta gamma" class="active">Second</li>
            <li data-id="3" data-tags="gamma delta">Third</li>
            <li data-id="4" class="empty-li"></li>
          </ul>
          <div class="solo-wrap"><em class="only">Solo</em></div>
          <div class="empty-comment"><!-- only comment --></div>
          <a href="https://glaciersoftware.dev/docs/api.html" data-env="prod-eu">Docs</a>
          <a href="/local/guide.pdf">Guide</a>
        </div>
        """;

    [Theory]
    [InlineData("h1", 1)]
    [InlineData("*", 16)]
    [InlineData("#title", 1)]
    [InlineData(".note", 2)]
    [InlineData(".note.highlight", 1)]
    [InlineData("[data-id]", 4)]
    [InlineData("[data-id=\"2\"]", 1)]
    [InlineData("[data-env=\"PROD-EU\" i]", 1)]
    [InlineData("[data-env=\"PROD-EU\" s]", 0)]
    [InlineData("a[href^=\"https://\"]", 1)]
    [InlineData("a[href$=\".pdf\"]", 1)]
    [InlineData("a[href*=\"glaciersoftware\"]", 1)]
    [InlineData("li[data-tags~=\"beta\"]", 2)]
    [InlineData("li[lang|=\"en\"]", 1)]
    [InlineData("#root li", 4)]
    [InlineData("ul.items > li", 4)]
    [InlineData("h1 + p", 1)]
    [InlineData("h1 ~ span", 2)]
    [InlineData("h1, p.subtitle, a[href$=\".pdf\"]", 3)]
    [InlineData("ul.items > li:first-child", 1)]
    [InlineData("ul.items > li:last-child", 1)]
    [InlineData("em:only-child", 1)]
    [InlineData("ul.items > li:nth-child(odd)", 2)]
    [InlineData("ul.items > li:nth-child(even)", 2)]
    [InlineData("ul.items > li:nth-child(2n+1)", 2)]
    [InlineData("ul.items > li:nth-child(+2n)", 2)]
    [InlineData("ul.items > li:nth-child(-n+2)", 2)]
    [InlineData("ul.items > li:nth-child(3)", 1)]
    [InlineData("li:empty", 1)]
    [InlineData("div.empty-comment:empty", 1)]
    [InlineData("ul.items > li:not(.active)", 3)]
    [InlineData("ul.items > li:not(.active, :empty)", 2)]
    public void Selector_Matches_ExpectedCount(string selector, int expectedCount)
    {
        var doc = CompactHtmlDocument.Parse(SampleDom);
        CompiledCssSelector compiled = CssSelectorEngine.Compile(selector);
        Assert.Equal(selector, compiled.RawSelector);
        IReadOnlyList<CompactHtmlNode> matches = doc.QuerySelectorAll(compiled);
        Assert.Equal(expectedCount, matches.Count);
    }

    [Fact]
    public void ScopedSubtreeQueries_WorkForMatchFirstAndMatchAll()
    {
        var doc = CompactHtmlDocument.Parse(SampleDom);
        CompactHtmlNode ul = doc.QuerySelector("ul.items")!.Value;

        CompiledCssSelector compiled = CssSelectorEngine.Compile("li.active, li[data-id=\"3\"]");
        int firstId = compiled.MatchFirst(doc, ul.NodeId);
        Assert.True(firstId > 0);
        Assert.Equal(2, compiled.MatchAllIds(doc, ul.NodeId).Length);
        Assert.Equal(2, doc.QuerySelectorAll(compiled, ul.NodeId).Count);

        Assert.Null(doc.QuerySelector(ul.NodeId, "h1"));
        Assert.False(compiled.Matches(doc, 0)); // Document root is not Element
    }

    [Fact]
    public void CommaUnion_DeduplicatesAndPreservesDocumentOrder()
    {
        var doc = CompactHtmlDocument.Parse(SampleDom);
        IReadOnlyList<CompactHtmlNode> matches = doc.QuerySelectorAll("li.active, li[data-id=\"2\"], h1");
        Assert.Equal(2, matches.Count);
        Assert.Equal("h1", matches[0].TagName);
        Assert.Equal("li", matches[1].TagName);
        Assert.Equal("Second", matches[1].Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("div,")]
    [InlineData("div >")]
    [InlineData("div +")]
    [InlineData("div ~")]
    [InlineData("div > > p")]
    [InlineData("[attr")]
    [InlineData("[attr!=v]")]
    [InlineData("[attr=")]
    [InlineData("[attr=\"unclosed]")]
    [InlineData("[attr=v")]
    [InlineData("div::before")]
    [InlineData(":nth-child")]
    [InlineData(":nth-child(2n")]
    [InlineData(":nth-child(bad)")]
    [InlineData(":nth-child(xn+1)")]
    [InlineData(":nth-child(2n+bad)")]
    [InlineData(":not")]
    [InlineData(":not(div")]
    [InlineData("div:unknown-pseudo")]
    [InlineData("div)")]
    public void InvalidSelector_ThrowsCssSelectorException(string badSelector)
    {
        Assert.Throws<CssSelectorException>(() => CssSelectorEngine.Compile(badSelector));
        Assert.False(CssSelectorEngine.TryCompile(badSelector, out _, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("p + h1", 0)]
    [InlineData("p ~ h1", 0)]
    [InlineData("header > li", 0)]
    [InlineData("li[data-tags~=\"\"]", 0)]
    [InlineData("li[data-tags~=\"a b\"]", 0)]
    [InlineData("a[href^=\"\"]", 0)]
    [InlineData("a[href$=\"\"]", 0)]
    [InlineData("a[href*=\"\"]", 0)]
    [InlineData("li:nth-child(0)", 0)]
    [InlineData("li:nth-child(-2n+3)", 2)]
    [InlineData("li[lang|=\"en-US\"]", 1)]
    [InlineData("li[lang|=\"fr\"]", 0)]
    [InlineData("#nonexistent-id", 0)]
    [InlineData("span[class~=\"note\"]", 2)]
    [InlineData("div.empty-comment:not(:empty)", 0)]
    public void Selector_EdgeBranches_ReturnExpectedCount(string selector, int expectedCount)
    {
        var doc = CompactHtmlDocument.Parse(SampleDom);
        Assert.Equal(expectedCount, doc.QuerySelectorAll(selector).Count);
        Assert.Equal(expectedCount > 0, doc.QuerySelector(selector) is not null);
    }
}
