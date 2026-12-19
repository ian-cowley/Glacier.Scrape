using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Glacier.Scrape.Crawl;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;
using Xunit;

namespace Glacier.Scrape.Tests;

[Trait("Category", "Functional")]
public sealed class LiveLoopbackAndSubprocessTests : IDisposable
{
    private readonly HttpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _serverTask;
    private readonly int _port;
    private readonly string _baseUrl;
    private readonly string _tempDir;
    private readonly string? _prevNoProxy;
    private readonly string? _prevLowerNoProxy;
    private int _retryAttempts;
    private int _secretHits;

    public LiveLoopbackAndSubprocessTests()
    {
        _prevNoProxy = Environment.GetEnvironmentVariable("NO_PROXY");
        _prevLowerNoProxy = Environment.GetEnvironmentVariable("no_proxy");
        Environment.SetEnvironmentVariable("NO_PROXY", "127.0.0.1,localhost");
        Environment.SetEnvironmentVariable("no_proxy", "127.0.0.1,localhost");

        _port = GetFreeTcpPort();
        _baseUrl = $"http://127.0.0.1:{_port}/";
        _listener = new HttpListener();
        _listener.Prefixes.Add(_baseUrl);
        _listener.Start();

        _tempDir = Path.Combine(Path.GetTempPath(), "glacier_scrape_func_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);

        _serverTask = Task.Run(ServeLoopAsync);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("NO_PROXY", _prevNoProxy);
        Environment.SetEnvironmentVariable("no_proxy", _prevLowerNoProxy);
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        try { _serverTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private static int GetFreeTcpPort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    private async Task ServeLoopAsync()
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

            string path = ctx.Request.Url?.AbsolutePath ?? "/";
            int status = 200;
            string contentType = "text/html; charset=utf-8";
            string body;

            if (path == "/robots.txt")
            {
                contentType = "text/plain; charset=utf-8";
                body = "User-agent: *\nDisallow: /private/\nCrawl-delay: 0.01\n";
            }
            else if (path == "/")
            {
                body = """
                    <!DOCTYPE html>
                    <html><head><title>Loopback Root</title></head><body>
                      <a href="/catalog">Catalog</a>
                      <a href="/retry-once">Retry Endpoint</a>
                      <a href="/private/secret">Private</a>
                    </body></html>
                    """;
            }
            else if (path == "/catalog")
            {
                body = """
                    <!DOCTYPE html>
                    <html><head><title>Loopback Catalog</title></head><body>
                      <table id="items">
                        <thead><tr><th>SKU</th><th>Price</th></tr></thead>
                        <tbody>
                          <tr><td>GL-1</td><td>$19.99</td></tr>
                          <tr><td>GL-2</td><td>$49.50</td></tr>
                        </tbody>
                      </table>
                      <a href="/">Home</a>
                    </body></html>
                    """;
            }
            else if (path == "/retry-once")
            {
                int attempt = Interlocked.Increment(ref _retryAttempts);
                if (attempt == 1)
                {
                    status = 503;
                    body = "Temporarily Unavailable";
                }
                else
                {
                    body = "<html><head><title>Recovered</title></head><body><p>Recovered OK</p></body></html>";
                }
            }
            else if (path.StartsWith("/private/", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _secretHits);
                body = "<html><head><title>Secret</title></head><body>Should never be fetched</body></html>";
            }
            else
            {
                status = 404;
                body = "Not Found";
            }

            byte[] bytes = Encoding.UTF8.GetBytes(body);
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = contentType;
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
    }

    [Fact]
    public async Task PoliteCrawler_LiveLoopbackHttpListener_Retries503_EnforcesRobots_AndExtractsTables()
    {
        var options = new CrawlerOptions
        {
            UserAgent = "GlacierScrapeLoopback/1.0",
            MaxPages = 10,
            MaxDepth = 2,
            MaxConcurrency = 2,
            MinDelayPerHost = TimeSpan.FromMilliseconds(5),
            RetryBaseDelay = TimeSpan.FromMilliseconds(15),
            MaxRetries = 2,
            RespectRobotsTxt = true,
            SameHostOnly = true,
            AllowLoopbackForTesting = true
        };

        using var crawler = new PoliteCrawler(options);
        CrawlReport report = await crawler.CrawlAsync(_baseUrl);

        Assert.Equal(3, report.Pages.Count);
        Assert.All(report.Pages, p => Assert.True(p.Succeeded));
        Assert.Equal(0, _secretHits);
        Assert.Contains(report.SkippedByRobots, u => u.EndsWith("/private/secret"));

        CrawledPage retryPage = Assert.Single(report.Pages, p => p.Url.EndsWith("/retry-once"));
        Assert.Equal(1, retryPage.RetriesUsed);
        Assert.Equal("Recovered", retryPage.Title);

        CrawledPage catalogPage = Assert.Single(report.Pages, p => p.Url.EndsWith("/catalog"));
        CompactHtmlDocument doc = CompactHtmlDocument.Parse(catalogPage.Html);
        IReadOnlyList<ExtractedTable> tables = StructuredExtractor.ExtractTables(doc);
        Assert.Single(tables);
        Assert.Contains("GL-1,$19.99", tables[0].ToCsv());
    }

    private static string FindCliExePath()
    {
        string baseDir = AppContext.BaseDirectory;
        string repoRoot = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", ".."));
        string rel = Path.Combine(repoRoot, "src", "Glacier.Scrape.Cli", "bin", "Release", "net10.0", "glacier-scrape.exe");
        if (File.Exists(rel)) return rel;
        string dbg = Path.Combine(repoRoot, "src", "Glacier.Scrape.Cli", "bin", "Debug", "net10.0", "glacier-scrape.exe");
        if (File.Exists(dbg)) return dbg;
        throw new FileNotFoundException($"glacier-scrape.exe not found at {rel} or {dbg}");
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCliProcessAsync(string exePath, string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.Environment["NO_PROXY"] = "127.0.0.1,localhost";

        using var proc = Process.Start(psi)!;
        Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> errTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, await outTask, await errTask);
    }

    [Fact]
    public async Task CliSubprocess_ExecutesEndToEndAgainstLoopbackAndTempFiles()
    {
        string exe = FindCliExePath();

        // --help and --version
        var help = await RunCliProcessAsync(exe, "--help");
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("COMMANDS:", help.Stdout);

        var ver = await RunCliProcessAsync(exe, "--version");
        Assert.Equal(0, ver.ExitCode);
        Assert.Contains("2.0.0", ver.Stdout);

        // select against loopback /catalog
        var sel = await RunCliProcessAsync(exe, $"select \"{_baseUrl}catalog\" \"#items tbody td\" --json");
        Assert.Equal(0, sel.ExitCode);
        Assert.Contains("GL-2", sel.Stdout);

        // table against loopback /catalog
        var tbl = await RunCliProcessAsync(exe, $"table \"{_baseUrl}catalog\" --format csv");
        Assert.Equal(0, tbl.ExitCode);
        Assert.Contains("SKU,Price", tbl.Stdout);

        // links against loopback /
        var lnk = await RunCliProcessAsync(exe, $"links \"{_baseUrl}\" --format json");
        Assert.Equal(0, lnk.ExitCode);
        Assert.Contains("/catalog", lnk.Stdout);

        // robots against loopback
        var rob = await RunCliProcessAsync(exe, $"robots \"{_baseUrl}\" --test-path /private/data");
        Assert.Equal(0, rob.ExitCode);
        Assert.Contains("DISALLOW", rob.Stdout);

        // crawl against loopback
        var crl = await RunCliProcessAsync(exe, $"crawl \"{_baseUrl}\" --max-pages 5 --delay-ms 5 --allow-local --json");
        Assert.Equal(0, crl.ExitCode);
        Assert.Contains("\"successCount\": 3", crl.Stdout);

        // bench
        var bnc = await RunCliProcessAsync(exe, "bench --iterations 10 --size-kb 4");
        Assert.Equal(0, bnc.ExitCode);
        Assert.Contains("0 B total allocated", bnc.Stdout);

        // run with --config and --out
        string outPath = Path.Combine(_tempDir, "cli_run_out.json");
        string cfgPath = Path.Combine(_tempDir, "pipeline.json");
        await File.WriteAllTextAsync(cfgPath, $$"""
            {
              "input": "sample:ecommerce",
              "itemSelector": "article.product-card",
              "format": "json",
              "outputPath": "{{outPath.Replace("\\", "\\\\")}}",
              "fields": [
                { "name": "title", "selector": ".title" },
                { "name": "price", "selector": ".price" }
              ]
            }
            """);
        var runRes = await RunCliProcessAsync(exe, $"run --config \"{cfgPath}\"");
        Assert.Equal(0, runRes.ExitCode);
        Assert.True(File.Exists(outPath));
        Assert.Contains("Glacier Ice Axe Pro", await File.ReadAllTextAsync(outPath));

        // invalid args non-zero exit code
        var bad = await RunCliProcessAsync(exe, "bogus-command");
        Assert.NotEqual(0, bad.ExitCode);
    }
}
