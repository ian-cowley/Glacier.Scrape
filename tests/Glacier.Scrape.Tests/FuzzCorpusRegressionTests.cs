namespace Glacier.Scrape.Tests;

using System.Diagnostics;
using System.Text;
using Glacier.Scrape.Dom;
using Xunit;

/// <summary>
/// Deterministic regression suite committing the CompactHtmlDocument adversarial fuzz payloads
/// from the Phase 1 parser audit.
/// </summary>
public sealed class FuzzCorpusRegressionTests
{
    [Fact]
    public void Html_Depth10000NestedDivs_CompletesWithoutStackOverflow()
    {
        const int depth = 10000;
        var sb = new StringBuilder(depth * 11 + 10);
        for (int i = 0; i < depth; i++)
        {
            sb.Append("<div>");
        }
        sb.Append("payload");
        for (int i = 0; i < depth; i++)
        {
            sb.Append("</div>");
        }

        var doc = CompactHtmlDocument.Parse(sb.ToString());
        Assert.Equal(10002, doc.NodeCount);
    }

    [Fact]
    public void Html_50000UnclosedAttributeQuotes_CompletesInLinearTime()
    {
        const int count = 50000;
        var sb = new StringBuilder(count * 10);
        for (int i = 0; i < count; i++)
        {
            sb.Append("<a href=\"x");
        }

        var sw = Stopwatch.StartNew();
        var doc = CompactHtmlDocument.Parse(sb.ToString());
        sw.Stop();

        Assert.InRange(doc.NodeCount, 1, 4);
        Assert.True(sw.ElapsedMilliseconds < 4000, $"HTML parse took {sw.ElapsedMilliseconds} ms (limit 4000 ms).");
    }
}
