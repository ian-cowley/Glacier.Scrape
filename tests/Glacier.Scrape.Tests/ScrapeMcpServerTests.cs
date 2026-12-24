using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Glacier.Scrape.Cli;
using Glacier.Scrape.Mcp;
using Xunit;

namespace Glacier.Scrape.Tests;

public sealed class ScrapeMcpServerTests
{
    [Fact]
    public async Task Server_HandlesProtocolAndOfflineTools_AndBlocksSsrf()
    {
        const string sampleHtml = """
            <!DOCTYPE html>
            <html>
            <head><title>Glacier Article</title></head>
            <body>
              <nav>Menu noise</nav>
              <article>
                <h1>Zero Cloud Scraping</h1>
                <p>Pure managed HTML5 parsing with <strong>SIMD</strong> speed and stealth\u200B cleanup.</p>
                <a href="https://glaciersoftware.dev/docs">Docs</a>
                <table><tr><th>Engine</th><th>Lang</th></tr><tr><td>Scrape</td><td>C#</td></tr></table>
              </article>
            </body>
            </html>
            """;

        string htmlJson = JsonEncodedText.Encode(sampleHtml.Replace("\\u200B", "\u200B", StringComparison.Ordinal)).ToString();
        string sitemapJson = JsonEncodedText.Encode("""
            <?xml version="1.0" encoding="UTF-8"?>
            <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
              <url><loc>https://glaciersoftware.dev/a</loc></url>
              <url><loc>https://glaciersoftware.dev/b</loc></url>
            </urlset>
            """).ToString();

        string requests = string.Join('\n',
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            $"{{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{{\"name\":\"scrape_markdown\",\"arguments\":{{\"html\":\"{htmlJson}\"}}}}}}",
            $"{{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{{\"name\":\"map_site\",\"arguments\":{{\"sitemap_xml\":\"{sitemapJson}\"}}}}}}",
            $"{{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{{\"name\":\"select_css\",\"arguments\":{{\"html\":\"{htmlJson}\",\"selector\":\"article h1\"}}}}}}",
            $"{{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"tools/call\",\"params\":{{\"name\":\"extract_tables\",\"arguments\":{{\"html\":\"{htmlJson}\",\"format\":\"json\"}}}}}}",
            $"{{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{{\"name\":\"sanitize_html\",\"arguments\":{{\"html\":\"{htmlJson}\"}}}}}}",
            """{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"scrape_markdown","arguments":{"url":"http://169.254.169.254/latest/meta-data"}}}""",
            """{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"scrape_markdown","arguments":{"url":"http://127.0.0.1:1234/secret"}}}""",
            "{bad-json");

        using var reader = new StringReader(requests);
        using var writer = new StringWriter();
        using var server = new ScrapeMcpServer(reader, writer, allowLoopbackForTesting: false);

        await server.RunAsync();

        var lines = writer.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static l => JsonDocument.Parse(l))
            .ToList();
        Assert.Equal(10, lines.Count);

        var tools = lines[1].RootElement.GetProperty("result").GetProperty("tools")
            .EnumerateArray().Select(static t => t.GetProperty("name").GetString()).ToHashSet();
        Assert.Equal(6, tools.Count);
        Assert.Contains("scrape_markdown", tools);
        Assert.Contains("map_site", tools);
        Assert.Contains("select_css", tools);
        Assert.Contains("extract_tables", tools);
        Assert.Contains("sanitize_html", tools);

        Assert.Contains("Zero Cloud Scraping", GetText(lines[2]));
        Assert.Contains("https://glaciersoftware.dev/a", GetText(lines[3]));
        Assert.Contains("Zero Cloud Scraping", GetText(lines[4]));
        Assert.Contains("\"Engine\":\"Scrape\"", GetText(lines[5]));
        Assert.DoesNotContain("\u200B", GetText(lines[6]), StringComparison.Ordinal);

        // SSRF blocks
        Assert.True(lines[7].RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.True(lines[8].RootElement.GetProperty("result").GetProperty("isError").GetBoolean());

        // Parse error
        Assert.Equal(-32700, lines[9].RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task CliMcp_WithLoopbackHandler_FetchesAndConvertsUrl()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><body><h1>Loopback Doc</h1><p>Works offline.</p></body></html>", Encoding.UTF8, "text/html")
        }));

        string rpc = """
            {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"ping","arguments":{}}}
            {"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"scrape_markdown","arguments":{"url":"http://127.0.0.1:9999/doc","include_frontmatter":false}}}
            """;

        using var input = new StringReader(rpc);
        using var output = new StringWriter();
        using var err = new StringWriter();

        int code = await CliApplication.RunAsync(["mcp", "--allow-loopback"], output, err, handler, CancellationToken.None, input);
        Assert.Equal(0, code);

        var lines = output.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static l => JsonDocument.Parse(l))
            .ToList();
        Assert.Equal(2, lines.Count);
        Assert.Contains("\"cloudEgress\":false", GetText(lines[0]));
        Assert.Contains("Loopback Doc", GetText(lines[1]));
    }

    private static string GetText(JsonDocument doc) =>
        doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => fn(request, cancellationToken);
    }
}
