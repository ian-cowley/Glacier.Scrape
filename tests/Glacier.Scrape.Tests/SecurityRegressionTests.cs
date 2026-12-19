using System.IO.Compression;
using System.Net;
using System.Text;
using Glacier.Scrape.Browser;
using Glacier.Scrape.Crawl;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;
using Glacier.Scrape.Html;
using Glacier.Scrape.Net;
using Glacier.Scrape.Selectors;
using Xunit;

namespace Glacier.Scrape.Tests;

public sealed class SecurityRegressionTests
{
    [Theory]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://localhost/")]
    [InlineData("http://[::1]/")]
    [InlineData("http://[::ffff:127.0.0.1]/")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://[::ffff:169.254.169.254]/")]
    [InlineData("http://10.0.0.1/")]
    [InlineData("http://172.16.5.4/")]
    [InlineData("http://192.168.1.1/")]
    [InlineData("http://[fc00::1]/")]
    [InlineData("http://[fe80::1]/")]
    [InlineData("http://0.0.0.0/")]
    [InlineData("http://metadata.google.internal/computeMetadata/v1/")]
    public void SsrfGuard_BlocksPrivateLoopbackMetadataAndIpv4MappedIpv6(string url)
    {
        Assert.Throws<InvalidOperationException>(() => SsrfGuard.ValidateHttpUri(new Uri(url), allowLoopbackForTesting: false));
    }

    [Fact]
    public void SsrfGuard_AllowLoopbackForTesting_PermitsLoopbackButStillBlocksMetadataAndRfc1918()
    {
        SsrfGuard.ValidateHttpUri(new Uri("http://127.0.0.1:8080/"), allowLoopbackForTesting: true);
        SsrfGuard.ValidateHttpUri(new Uri("http://localhost:8080/"), allowLoopbackForTesting: true);
        SsrfGuard.ValidateHttpUri(new Uri("http://[::1]:8080/"), allowLoopbackForTesting: true);
        Assert.Throws<InvalidOperationException>(() => SsrfGuard.ValidateHttpUri(new Uri("http://169.254.169.254/"), allowLoopbackForTesting: true));
        Assert.Throws<InvalidOperationException>(() => SsrfGuard.ValidateHttpUri(new Uri("http://10.0.0.1/"), allowLoopbackForTesting: true));
        Assert.Throws<InvalidOperationException>(() => SsrfGuard.ValidateHttpUri(new Uri("http://192.168.1.1/"), allowLoopbackForTesting: true));
        Assert.Throws<InvalidOperationException>(() => SsrfGuard.ValidateHttpUri(new Uri("http://[::ffff:169.254.169.254]/"), allowLoopbackForTesting: true));
    }

    [Fact]
    public async Task SsrfGuard_SendSafeGetAsync_BlocksRedirectToMetadataOrLoopback()
    {
        using var handler = new RedirectMockHandler(req =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            resp.Headers.Location = new Uri("http://169.254.169.254/latest/meta-data/");
            return resp;
        });
        using var http = new HttpClient(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SsrfGuard.SendSafeGetAsync(http, new Uri("https://example.com/start"), allowLoopbackForTesting: false, sameHostOnly: false));
    }

    [Fact]
    public async Task SitemapParser_FetchAndExpandAsync_BlocksCrossOriginSitemapIndex()
    {
        int externalHits = 0;
        using var handler = new RedirectMockHandler(req =>
        {
            if (req.RequestUri!.Authority == "example.org")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """<sitemapindex><sitemap><loc>http://169.254.169.254/secret.xml</loc></sitemap><sitemap><loc>https://evil.example/sm.xml</loc></sitemap></sitemapindex>""",
                        Encoding.UTF8,
                        "application/xml")
                };
            }
            externalHits++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var http = new HttpClient(handler);
        IReadOnlyList<SitemapEntry> entries = await SitemapParser.FetchAndExpandAsync(new Uri("https://example.org/sitemap.xml"), http);
        Assert.Empty(entries);
        Assert.Equal(0, externalHits);
    }

    [Fact]
    public void SitemapParser_GzipBomb_ThrowsInvalidDataException()
    {
        // Compress 40 MiB of XML whitespace (exceeds 32 MiB bounded reader limit).
        using var gzStream = new MemoryStream();
        using (var gz = new GZipStream(gzStream, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            byte[] header = Encoding.UTF8.GetBytes("<urlset>");
            gz.Write(header);
            byte[] spaces = new byte[64 * 1024];
            Array.Fill(spaces, (byte)' ');
            for (int i = 0; i < 640; i++) gz.Write(spaces);
            gz.Write(Encoding.UTF8.GetBytes("</urlset>"));
        }
        gzStream.Position = 0;

        Assert.Throws<InvalidDataException>(() => SitemapParser.Parse(gzStream, isGzipped: true));
    }

    [Fact]
    public void CdpGuard_BlocksCrossOriginAndMetadataWebSocketUrls()
    {
        Assert.Throws<InvalidOperationException>(() =>
            SsrfGuard.ValidateWebSocketUri(new Uri("ws://169.254.169.254/devtools/browser/1"), new Uri("http://127.0.0.1:9222")));
        Assert.Throws<InvalidOperationException>(() =>
            SsrfGuard.ValidateWebSocketUri(new Uri("ws://evil.example/devtools/browser/1"), new Uri("http://127.0.0.1:9222")));
        SsrfGuard.ValidateWebSocketUri(new Uri("ws://127.0.0.1:9222/devtools/page/1"), new Uri("http://127.0.0.1:9222"));
    }

    [Fact]
    public void HtmlAndCss_DeepNestingAndManySlashes_DoNotStackOverflow()
    {
        // Tail-recursion test for attribute enumerator.
        string slashes = "<div " + new string('/', 20_000) + ">ok</div>";
        CompactHtmlDocument slashDoc = CompactHtmlDocument.Parse(slashes);
        Assert.Contains("ok", slashDoc.Text);

        // Deeply nested HTML across DOM, InnerText, OuterHtml, ContentExtractor, Markdown, StructuredExtractor, CSS.
        var sb = new StringBuilder();
        sb.Append("<html><body>");
        for (int i = 0; i < 500; i++) sb.Append("<div>");
        sb.Append("<p>DeepBody</p>");
        for (int i = 0; i < 500; i++) sb.Append("</div>");
        sb.Append("</body></html>");

        CompactHtmlDocument doc = CompactHtmlDocument.Parse(sb.ToString());
        _ = doc.Root.InnerHtml;
        _ = doc.Root.OuterHtml;
        _ = doc.Root.Text;
        _ = ContentExtractor.ExtractMainContent(doc);
        _ = HtmlToMarkdownConverter.Convert(doc);
        _ = StructuredExtractor.ExtractTables(doc);
        _ = doc.QuerySelectorAll("div div div span");

        // Deeply nested :not(...) selector is rejected cleanly.
        string deepNot = string.Concat(Enumerable.Repeat(":not(", 25)) + "div" + new string(')', 25);
        Assert.Throws<CssSelectorException>(() => CssSelectorEngine.Compile(deepNot));
    }

    [Fact]
    public void ContentExtractor_CleanHtml_EscapesEntitiesAndStripsHandlersAndUnsafeSchemes()
    {
        string html = """
            <html><body><article>
              <p onclick="alert(1)">&lt;script&gt;alert(1)&lt;/script&gt;</p>
              <a href="javascript:alert(1)">BadLink</a>
              <a href="vbscript:msgbox(1)">BadVb</a>
              <a href="https://example.com/ok">GoodLink</a>
            </article></body></html>
            """;

        CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
        ExtractedContent extracted = ContentExtractor.ExtractMainContent(doc, new ReadabilityOptions { MinTextLength = 1 });

        Assert.DoesNotContain("<script>", extracted.CleanHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", extracted.CleanHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("onclick", extracted.CleanHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", extracted.CleanHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("vbscript:", extracted.CleanHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("https://example.com/ok", extracted.CleanHtml, StringComparison.Ordinal);

        // OuterHtml also escapes decoded entities and comment breakout.
        CompactHtmlDocument xssDoc = CompactHtmlDocument.Parse("<p>&lt;img src=x onerror=alert(1)&gt;</p><!-- a-->b -->");
        string outer = xssDoc.Root.OuterHtml;
        Assert.DoesNotContain("<img", outer, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;img", outer, StringComparison.Ordinal);
        Assert.Contains("--&gt;", outer, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtractedTable_ToCsv_NeutralizesFormulaInjection()
    {
        var table = new ExtractedTable(
            ["Col1", "Col2"],
            [
                ["=CMD|' /C calc'!A0", "+1+2"],
                ["-SUM(A1:A2)", "@IMPORTXML(\"x\")"],
                ["\t=1", "normal"],
            ],
            new Dictionary<string, IReadOnlyList<string>>());

        string csv = table.ToCsv();
        Assert.Contains("'=CMD", csv);
        Assert.Contains("'+1+2", csv);
        Assert.Contains("'-SUM(A1:A2)", csv);
        Assert.Contains("'@IMPORTXML", csv);
        Assert.Contains("'\t=1", csv);
        Assert.Contains(",normal", csv);
    }

    private sealed class RedirectMockHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
