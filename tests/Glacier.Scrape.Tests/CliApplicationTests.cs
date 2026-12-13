using System.Net;
using System.Text;
using Glacier.Scrape.Cli;
using Xunit;

namespace Glacier.Scrape.Tests;

public sealed class CliApplicationTests : IDisposable
{
    private readonly string _tempDir;

    public CliApplicationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "glacier_cli_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class StubCliHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.PathAndQuery;
            if (path == "/robots.txt")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("User-agent: *\nDisallow: /secret\nCrawl-delay: 0.01\n", Encoding.UTF8, "text/plain")
                });
            }
            if (path == "/page")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        <html><head><title>HTTP Page</title></head><body>
                        <a href="/sub">Sub</a>
                        <a href="https://other.example.org/ext">Ext</a>
                        <a href="/secret">Secret</a>
                        </body></html>
                        """, Encoding.UTF8, "text/html")
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><head><title>Sub</title></head><body>OK</body></html>", Encoding.UTF8, "text/html")
            });
        }
    }

    [Fact]
    public async Task Cli_Help_Version_Select_Table_Links_Robots_Bench_Crawl_Run_Work()
    {
        var swOut = new StringWriter();
        var swErr = new StringWriter();

        Assert.Equal(0, await CliApplication.RunAsync([], swOut, swErr));
        Assert.Contains("COMMANDS:", swOut.ToString());

        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["--version"], swOut, swErr));
        Assert.Contains("glacier-scrape", swOut.ToString());

        // select modes: text, --attr, --html, --jsonl, --limit
        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["select", "sample:ecommerce", ".product-card .price", "--limit", "2"], swOut, swErr));
        Assert.Contains("$249.00", swOut.ToString());

        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["select", "sample:ecommerce", ".product-card h2 a", "--attr", "href", "--jsonl"], swOut, swErr));
        Assert.Contains("/p/ice-axe-pro", swOut.ToString());

        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["select", "sample:ecommerce", ".product-card h2", "--html", "--json", "--limit", "1"], swOut, swErr));
        Assert.Contains("\"html\"", swOut.ToString());

        // table formats: json, jsonl, table, csv, missing index
        foreach (string fmt in new[] { "json", "jsonl", "table", "csv" })
        {
            swOut = new StringWriter();
            Assert.Equal(0, await CliApplication.RunAsync(["table", "sample:financial", "--selector", "table", "--index", "0", "--format", fmt], swOut, swErr));
            Assert.Contains("GLCR", swOut.ToString());
        }
        Assert.Equal(1, await CliApplication.RunAsync(["table", "sample:financial", "--index", "9"], swOut, swErr));

        // links formats: text, csv, json, --base, --external-only
        var handler = new StubCliHttpHandler();
        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["links", "http://stub.local/page", "--base", "http://stub.local/", "--external-only", "--format", "csv"], swOut, swErr, handler));
        Assert.Contains("https://other.example.org/ext", swOut.ToString());
        Assert.DoesNotContain("/sub", swOut.ToString());

        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["links", "sample:news", "--format", "text"], swOut, swErr));
        Assert.Contains("/news/dotnet-10-simd", swOut.ToString());

        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["links", "sample:ecommerce", "--format", "json"], swOut, swErr));
        Assert.Contains("\"url\"", swOut.ToString());

        // robots from file & URL
        string robotsFile = Path.Combine(_tempDir, "robots.txt");
        await File.WriteAllTextAsync(robotsFile, "User-agent: TestBot\nDisallow: /deny\nCrawl-delay: 1\n");
        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["robots", robotsFile, "--user-agent", "TestBot", "--test-path", "/deny"], swOut, swErr));
        Assert.Contains("DISALLOW", swOut.ToString());

        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["robots", "http://stub.local/", "--test-path", "/secret"], swOut, swErr, handler));
        Assert.Contains("DISALLOW", swOut.ToString());

        // crawl json & plain text
        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["crawl", "http://stub.local/page", "--max-pages", "5", "--max-depth", "1", "--concurrency", "2", "--delay-ms", "5", "--user-agent", "Bot", "--same-host", "--json"], swOut, swErr, handler));
        Assert.Contains("\"pages\"", swOut.ToString());

        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["crawl", "http://stub.local/page", "--all-hosts", "--no-robots", "--max-pages", "2", "--delay-ms", "0"], swOut, swErr, handler));
        Assert.Contains("Crawled", swOut.ToString());

        // bench
        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["bench", "--iterations", "15", "--size-kb", "4"], swOut, swErr));
        Assert.Contains("0 B total allocated", swOut.ToString());

        // run: --config file, inline json, --table, --out, local html file
        string htmlFile = Path.Combine(_tempDir, "page.html");
        await File.WriteAllTextAsync(htmlFile, Glacier.Scrape.Samples.SampleHtmlCatalog.Pages[1].Html);
        string outFile = Path.Combine(_tempDir, "out.csv");
        string cfgFile = Path.Combine(_tempDir, "pipe.json");
        await File.WriteAllTextAsync(cfgFile, $$"""
            {
              "input": "{{htmlFile.Replace("\\", "\\\\")}}",
              "tableSelector": "table#equities-table",
              "format": "csv",
              "outputPath": "{{outFile.Replace("\\", "\\\\")}}"
            }
            """);

        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["run", "--config", cfgFile], swOut, swErr));
        Assert.True(File.Exists(outFile));
        Assert.Contains("GLCR", await File.ReadAllTextAsync(outFile));

        // run positional config & inline JSON & inline flags
        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["run", cfgFile], swOut, swErr));

        swOut = new StringWriter();
        string inlineOut = Path.Combine(_tempDir, "inline.csv");
        Assert.Equal(0, await CliApplication.RunAsync(["run", "--input", "sample:ecommerce", "--item", "article.product-card", "--field", "title=.title", "--field", "href=h2 a@href", "--format", "csv", "--out", inlineOut], swOut, swErr));
        Assert.Contains("Glacier Ice Axe Pro", await File.ReadAllTextAsync(inlineOut));

        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["run", "{\"input\":\"sample:ecommerce\",\"itemSelector\":\".product-card\",\"format\":\"json\",\"fields\":[{\"name\":\"title\",\"selector\":\".title\",\"normalizeWhitespace\":true},{\"name\":\"href\",\"selector\":\"h2 a\",\"attribute\":\"href\"}]}"], swOut, swErr));
        Assert.Contains("Glacier Ice Axe Pro", swOut.ToString());

        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["run", "{\"input\":\"sample:ecommerce\",\"format\":\"jsonl\",\"fields\":[{\"name\":\"prices\",\"selector\":\".price\",\"multiple\":true}]}"], swOut, swErr));
        Assert.Contains("$249.00", swOut.ToString());

        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["run", "--input", "sample:financial", "--table", "table", "--format", "jsonl"], swOut, swErr));
        Assert.Contains("GLCR", swOut.ToString());

        swOut = new StringWriter();
        Assert.Equal(0, await CliApplication.RunAsync(["run", "--input", "sample:financial", "--table", "table", "--format", "json"], swOut, swErr));
        Assert.Contains("GLCR", swOut.ToString());
    }

    [Fact]
    public async Task Cli_ErrorAndUsagePaths_ReturnNonZero()
    {
        var swOut = new StringWriter();
        var swErr = new StringWriter();

        Assert.Equal(2, await CliApplication.RunAsync(["unknown-cmd"], swOut, swErr));
        Assert.Equal(2, await CliApplication.RunAsync(["select", "only-one"], swOut, swErr));
        Assert.Equal(2, await CliApplication.RunAsync(["table"], swOut, swErr));
        Assert.Equal(2, await CliApplication.RunAsync(["links"], swOut, swErr));
        Assert.Equal(2, await CliApplication.RunAsync(["crawl"], swOut, swErr));
        Assert.Equal(2, await CliApplication.RunAsync(["robots"], swOut, swErr));
        Assert.Equal(2, await CliApplication.RunAsync(["run"], swOut, swErr));
        Assert.Equal(2, await CliApplication.RunAsync(["run", "--format", "json"], swOut, swErr));
        Assert.Equal(1, await CliApplication.RunAsync(["robots", "not-a-file-or-url"], swOut, swErr));
        Assert.Equal(1, await CliApplication.RunAsync(["select", "missing_file_xyz.html", "div"], swOut, swErr));
        Assert.Equal(1, await CliApplication.RunAsync(["run", "--input", "sample:ecommerce", "--field", "badfield"], swOut, swErr));
        Assert.Equal(1, await CliApplication.RunAsync(["run", "--input", "sample:ecommerce", "--table", ".nonexistent-table"], swOut, swErr));
    }
}
