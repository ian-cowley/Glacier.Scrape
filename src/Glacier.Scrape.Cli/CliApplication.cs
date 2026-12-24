using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Glacier.Scrape.Browser;
using Glacier.Scrape.Crawl;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;
using Glacier.Scrape.Html;
using Glacier.Scrape.Mcp;
using Glacier.Scrape.Samples;
using Glacier.Scrape.Selectors;

namespace Glacier.Scrape.Cli;

internal sealed class PipelineConfig
{
    public string Input { get; set; } = string.Empty;
    public string? ItemSelector { get; set; }
    public string Format { get; set; } = "json";
    public string? OutputPath { get; set; }
    public string? TableSelector { get; set; }
    public List<ScrapeSchemaField> Fields { get; set; } = new();

    public static PipelineConfig ParseJson(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        var cfg = new PipelineConfig();

        foreach (JsonProperty prop in root.EnumerateObject())
        {
            if (prop.NameEquals("input") || prop.Name.Equals("Input", StringComparison.OrdinalIgnoreCase))
                cfg.Input = prop.Value.GetString() ?? string.Empty;
            else if (prop.Name.Equals("itemSelector", StringComparison.OrdinalIgnoreCase))
                cfg.ItemSelector = prop.Value.GetString();
            else if (prop.Name.Equals("format", StringComparison.OrdinalIgnoreCase))
                cfg.Format = prop.Value.GetString() ?? "json";
            else if (prop.Name.Equals("outputPath", StringComparison.OrdinalIgnoreCase))
                cfg.OutputPath = prop.Value.GetString();
            else if (prop.Name.Equals("tableSelector", StringComparison.OrdinalIgnoreCase))
                cfg.TableSelector = prop.Value.GetString();
            else if (prop.Name.Equals("fields", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement el in prop.Value.EnumerateArray())
                {
                    var f = new ScrapeSchemaField();
                    foreach (JsonProperty fp in el.EnumerateObject())
                    {
                        if (fp.Name.Equals("name", StringComparison.OrdinalIgnoreCase))
                            f.Name = fp.Value.GetString() ?? string.Empty;
                        else if (fp.Name.Equals("selector", StringComparison.OrdinalIgnoreCase))
                            f.Selector = fp.Value.GetString() ?? string.Empty;
                        else if (fp.Name.Equals("attribute", StringComparison.OrdinalIgnoreCase))
                            f.Attribute = fp.Value.GetString();
                        else if (fp.Name.Equals("multiple", StringComparison.OrdinalIgnoreCase) && fp.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            f.Multiple = fp.Value.GetBoolean();
                        else if (fp.Name.Equals("normalizeWhitespace", StringComparison.OrdinalIgnoreCase) && fp.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            f.NormalizeWhitespace = fp.Value.GetBoolean();
                    }
                    cfg.Fields.Add(f);
                }
            }
        }
        return cfg;
    }
}

/// <summary>
/// Command-line application host for <c>glacier-scrape</c>.
/// </summary>
public static class CliApplication
{
    public const string VersionString = "2.0.0";

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        HttpMessageHandler? httpHandler = null,
        CancellationToken cancellationToken = default,
        TextReader? stdin = null)
    {
        stdout ??= Console.Out;
        stderr ??= Console.Error;

        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp(stdout);
            return 0;
        }

        if (args[0] is "-v" or "--version" or "version")
        {
            stdout.WriteLine($"glacier-scrape {VersionString} (.NET 10 Native AOT)");
            return 0;
        }

        string cmd = args[0].ToLowerInvariant();
        string[] rest = args.Length > 1 ? args[1..] : Array.Empty<string>();

        try
        {
            return cmd switch
            {
                "select" => await RunSelectAsync(rest, stdout, stderr, httpHandler, cancellationToken),
                "table" => await RunTableAsync(rest, stdout, stderr, httpHandler, cancellationToken),
                "links" => await RunLinksAsync(rest, stdout, stderr, httpHandler, cancellationToken),
                "markdown" or "md" => await RunMarkdownAsync(rest, stdout, stderr, httpHandler, cancellationToken),
                "sitemap" => await RunSitemapAsync(rest, stdout, stderr, httpHandler, cancellationToken),
                "feed" => await RunFeedAsync(rest, stdout, stderr, httpHandler, cancellationToken),
                "render" => await RunRenderAsync(rest, stdout, stderr, httpHandler, cancellationToken),
                "crawl" => await RunCrawlAsync(rest, stdout, stderr, httpHandler, cancellationToken),
                "robots" => await RunRobotsAsync(rest, stdout, stderr, httpHandler, cancellationToken),
                "bench" => RunBench(rest, stdout, stderr),
                "run" => await RunPipelineAsync(rest, stdout, stderr, httpHandler, cancellationToken),
                "mcp" => await RunMcpAsync(rest, stdout, stderr, httpHandler, stdin, cancellationToken),
                _ => UnknownCommand(cmd, stderr)
            };
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunMcpAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        HttpMessageHandler? httpHandler,
        TextReader? stdin,
        CancellationToken ct)
    {
        bool allowLoopback = false;
        foreach (string a in args)
        {
            if (a == "--allow-loopback") allowLoopback = true;
            else if (a is "-h" or "--help")
            {
                stdout.WriteLine("Usage: glacier-scrape mcp [--allow-loopback]");
                return 0;
            }
            else
            {
                throw new ArgumentException($"Unknown option '{a}' for mcp command.");
            }
        }

        using var server = stdin is not null
            ? new ScrapeMcpServer(stdin, stdout, allowLoopback, httpHandler)
            : new ScrapeMcpServer(allowLoopback, httpHandler);
        stderr.WriteLine($"Glacier.Scrape MCP Server started (cloudEgress=false, allowLoopback={allowLoopback}).");
        await server.RunAsync(ct).ConfigureAwait(false);
        return 0;
    }

    private static int UnknownCommand(string cmd, TextWriter stderr)
    {
        stderr.WriteLine($"Unknown command '{cmd}'. Run 'glacier-scrape --help' for usage.");
        return 2;
    }

    private static async Task<int> RunSelectAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        HttpMessageHandler? handler,
        CancellationToken ct)
    {
        if (args.Length < 2)
        {
            stderr.WriteLine("Usage: glacier-scrape select <file|url|sample:id> <selector> [--attr name] [--html] [--json] [--jsonl] [--limit n]");
            return 2;
        }

        string input = args[0];
        string selector = args[1];
        string? attr = null;
        bool htmlMode = false;
        bool jsonMode = false;
        bool jsonlMode = false;
        int limit = int.MaxValue;

        for (int i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--attr" when i + 1 < args.Length:
                    attr = args[++i];
                    break;
                case "--html":
                    htmlMode = true;
                    break;
                case "--json":
                    jsonMode = true;
                    break;
                case "--jsonl":
                    jsonlMode = true;
                    break;
                case "--limit" when i + 1 < args.Length && int.TryParse(args[++i], out int n):
                    limit = Math.Max(0, n);
                    break;
            }
        }

        (string html, _) = await LoadInputAsync(input, handler, ct);
        CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
        IReadOnlyList<CompactHtmlNode> matches = doc.QuerySelectorAll(selector);
        int take = Math.Min(matches.Count, limit);

        if (jsonMode || jsonlMode)
        {
            if (jsonMode)
            {
                var buffer = new ArrayBufferWriter<byte>();
                using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
                {
                    writer.WriteStartArray();
                    for (int i = 0; i < take; i++)
                    {
                        WriteNodeJson(writer, doc, matches[i], attr, htmlMode);
                    }
                    writer.WriteEndArray();
                }
                stdout.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
            }
            else
            {
                var buffer = new ArrayBufferWriter<byte>();
                for (int i = 0; i < take; i++)
                {
                    buffer.Clear();
                    using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
                    {
                        WriteNodeJson(writer, doc, matches[i], attr, htmlMode);
                    }
                    stdout.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
                }
            }
        }
        else
        {
            for (int i = 0; i < take; i++)
            {
                CompactHtmlNode node = matches[i];
                string val = attr is not null
                    ? (node.GetAttribute(attr) ?? string.Empty)
                    : htmlMode ? node.OuterHtml : doc.GetNormalizedText(node.NodeId);
                stdout.WriteLine(val);
            }
        }

        return 0;
    }

    private static void WriteNodeJson(Utf8JsonWriter writer, CompactHtmlDocument doc, CompactHtmlNode node, string? attr, bool htmlMode)
    {
        writer.WriteStartObject();
        writer.WriteString("tag", node.TagName);
        if (attr is not null)
            writer.WriteString(attr, node.GetAttribute(attr) ?? string.Empty);
        else if (htmlMode)
            writer.WriteString("html", node.OuterHtml);
        else
            writer.WriteString("text", doc.GetNormalizedText(node.NodeId));
        writer.WriteEndObject();
    }

    private static async Task<int> RunTableAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        HttpMessageHandler? handler,
        CancellationToken ct)
    {
        if (args.Length < 1)
        {
            stderr.WriteLine("Usage: glacier-scrape table <file|url|sample:id> [--selector table] [--index n] [--format csv|json|jsonl|table]");
            return 2;
        }

        string input = args[0];
        string selector = "table";
        int index = 0;
        string format = "csv";

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--selector" when i + 1 < args.Length:
                    selector = args[++i];
                    break;
                case "--index" when i + 1 < args.Length && int.TryParse(args[++i], out int idx):
                    index = Math.Max(0, idx);
                    break;
                case "--format" when i + 1 < args.Length:
                    format = args[++i].ToLowerInvariant();
                    break;
            }
        }

        (string html, _) = await LoadInputAsync(input, handler, ct);
        CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
        IReadOnlyList<ExtractedTable> tables = StructuredExtractor.ExtractTables(doc, selector);
        if (tables.Count == 0 || index >= tables.Count)
        {
            stderr.WriteLine($"No table found at index {index} for selector '{selector}'.");
            return 1;
        }

        ExtractedTable table = tables[index];
        switch (format)
        {
            case "json":
                stdout.WriteLine(table.ToJson());
                break;
            case "jsonl":
                stdout.Write(table.ToJsonLines());
                break;
            case "table":
                stdout.WriteLine(string.Join(" | ", table.Headers));
                stdout.WriteLine(new string('-', Math.Max(12, table.Headers.Count * 14)));
                foreach (var row in table.Rows)
                    stdout.WriteLine(string.Join(" | ", row));
                break;
            default:
                stdout.Write(table.ToCsv());
                break;
        }
        return 0;
    }

    private static async Task<int> RunLinksAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        HttpMessageHandler? handler,
        CancellationToken ct)
    {
        if (args.Length < 1)
        {
            stderr.WriteLine("Usage: glacier-scrape links <file|url|sample:id> [--base url] [--external-only] [--format text|json|csv]");
            return 2;
        }

        string input = args[0];
        Uri? baseUri = null;
        bool externalOnly = false;
        string format = "text";

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--base" when i + 1 < args.Length && Uri.TryCreate(args[++i], UriKind.Absolute, out Uri? u):
                    baseUri = u;
                    break;
                case "--external-only":
                    externalOnly = true;
                    break;
                case "--format" when i + 1 < args.Length:
                    format = args[++i].ToLowerInvariant();
                    break;
            }
        }

        (string html, Uri? loadedUri) = await LoadInputAsync(input, handler, ct);
        baseUri ??= loadedUri;

        CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
        IReadOnlyList<ExtractedLink> links = StructuredExtractor.ExtractLinks(doc, baseUri);
        if (externalOnly && baseUri is not null)
        {
            links = links
                .Where(l => Uri.TryCreate(l.Url, UriKind.Absolute, out Uri? u) &&
                            !u.Host.Equals(baseUri.Host, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (format == "json")
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartArray();
                foreach (var link in links)
                {
                    writer.WriteStartObject();
                    writer.WriteString("url", link.Url);
                    writer.WriteString("text", link.Text);
                    writer.WriteString("tag", link.TagName);
                    writer.WriteString("attr", link.AttributeName);
                    if (link.Rel is not null)
                        writer.WriteString("rel", link.Rel);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }
            stdout.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
        }
        else if (format == "csv")
        {
            var sb = new StringBuilder();
            ExtractedTable.WriteCsvRow(sb, ["url", "text", "tag", "attr"]);
            foreach (var l in links)
                ExtractedTable.WriteCsvRow(sb, [l.Url, l.Text, l.TagName, l.AttributeName]);
            stdout.Write(sb.ToString());
        }
        else
        {
            foreach (var l in links)
                stdout.WriteLine($"{l.Url}\t{l.Text}");
        }

        return 0;
    }

    private static async Task<int> RunCrawlAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        HttpMessageHandler? handler,
        CancellationToken ct)
    {
        if (args.Length < 1)
        {
            stderr.WriteLine("Usage: glacier-scrape crawl <seed-url> [--max-pages n] [--max-depth n] [--concurrency n] [--delay-ms n] [--user-agent ua] [--same-host] [--no-robots] [--checkpoint file] [--discover-sitemaps] [--no-conditional] [--bloom] [--json]");
            return 2;
        }

        string seedUrl = args[0];
        var options = new CrawlerOptions();
        bool jsonMode = false;

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--max-pages" when i + 1 < args.Length && int.TryParse(args[++i], out int mp):
                    options.MaxPages = Math.Max(1, mp);
                    break;
                case "--max-depth" when i + 1 < args.Length && int.TryParse(args[++i], out int md):
                    options.MaxDepth = Math.Max(0, md);
                    break;
                case "--concurrency" when i + 1 < args.Length && int.TryParse(args[++i], out int c):
                    options.MaxConcurrency = Math.Max(1, c);
                    break;
                case "--delay-ms" when i + 1 < args.Length && int.TryParse(args[++i], out int ms):
                    options.MinDelayPerHost = TimeSpan.FromMilliseconds(Math.Max(0, ms));
                    break;
                case "--user-agent" when i + 1 < args.Length:
                    options.UserAgent = args[++i];
                    break;
                case "--same-host":
                    options.SameHostOnly = true;
                    break;
                case "--all-hosts":
                    options.SameHostOnly = false;
                    break;
                case "--no-robots":
                    options.RespectRobotsTxt = false;
                    break;
                case "--checkpoint" when i + 1 < args.Length:
                    options.CheckpointPath = args[++i];
                    break;
                case "--discover-sitemaps":
                    options.DiscoverSitemaps = true;
                    break;
                case "--no-conditional":
                    options.EnableConditionalRequests = false;
                    break;
                case "--bloom":
                    options.UseBloomFilter = true;
                    break;
                case "--allow-local":
                    options.AllowLoopbackForTesting = true;
                    break;
                case "--json":
                    jsonMode = true;
                    break;
            }
        }

        using var crawler = new PoliteCrawler(options, handler);
        CrawlReport report = await crawler.CrawlAsync(seedUrl, ct);

        if (jsonMode)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteString("seedUrl", report.SeedUrl);
                writer.WriteNumber("successCount", report.SuccessCount);
                writer.WriteNumber("failedCount", report.FailedCount);
                writer.WriteNumber("notModifiedCount", report.NotModifiedCount);
                writer.WriteNumber("skippedByRobots", report.SkippedByRobots.Count);
                writer.WriteNumber("frontierPending", report.FrontierPendingCount);
                writer.WriteNumber("frontierVisited", report.FrontierVisitedCount);
                writer.WriteNumber("elapsedMs", Math.Round(report.TotalElapsed.TotalMilliseconds, 2));
                writer.WriteStartArray("pages");
                foreach (var p in report.Pages)
                {
                    writer.WriteStartObject();
                    writer.WriteString("url", p.Url);
                    writer.WriteNumber("statusCode", p.StatusCode);
                    writer.WriteNumber("depth", p.Depth);
                    writer.WriteString("title", p.Title ?? string.Empty);
                    writer.WriteNumber("elements", p.ElementCount);
                    writer.WriteBoolean("notModified", p.IsNotModified);
                    writer.WriteNumber("elapsedMs", Math.Round(p.ElapsedMs, 2));
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            stdout.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
        }
        else
        {
            stdout.WriteLine($"Crawled {report.Pages.Count} page(s) in {report.TotalElapsed.TotalMilliseconds:F1} ms (304 cached: {report.NotModifiedCount}, skipped by robots: {report.SkippedByRobots.Count})");
            foreach (var p in report.Pages)
            {
                stdout.WriteLine($"[{p.StatusCode}] depth={p.Depth} {p.Url} ({p.Title ?? "no title"})");
            }
        }

        return 0;
    }

    private static async Task<int> RunMarkdownAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        HttpMessageHandler? handler,
        CancellationToken ct)
    {
        if (args.Length < 1)
        {
            stderr.WriteLine("Usage: glacier-scrape markdown <input> [--base url] [--readability] [--frontmatter] [--no-links] [--no-images] [--no-tables] [--out file]");
            return 2;
        }

        string input = args[0];
        var options = new MarkdownOptions();
        string? outPath = null;

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--base" when i + 1 < args.Length && Uri.TryCreate(args[++i], UriKind.Absolute, out Uri? u):
                    options.BaseUri = u;
                    break;
                case "--readability":
                    options.UseReadability = true;
                    break;
                case "--frontmatter":
                    options.IncludeYamlFrontmatter = true;
                    break;
                case "--no-links":
                    options.IncludeLinks = false;
                    break;
                case "--no-images":
                    options.IncludeImages = false;
                    break;
                case "--no-tables":
                    options.PreserveTablesAsGfm = false;
                    break;
                case "--out" when i + 1 < args.Length:
                    outPath = args[++i];
                    break;
            }
        }

        (string html, Uri? loadedUri) = await LoadInputAsync(input, handler, ct);
        options.BaseUri ??= loadedUri;

        CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
        MarkdownDocumentResult result = HtmlToMarkdownConverter.ConvertWithMetadata(doc, options);

        if (!string.IsNullOrWhiteSpace(outPath))
        {
            await File.WriteAllTextAsync(outPath, result.Markdown, ct);
            stdout.WriteLine($"Wrote {result.Markdown.Length} chars to {outPath}");
        }
        else
        {
            stdout.WriteLine(result.Markdown);
        }

        return 0;
    }

    private static async Task<int> RunSitemapAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        HttpMessageHandler? handler,
        CancellationToken ct)
    {
        if (args.Length < 1)
        {
            stderr.WriteLine("Usage: glacier-scrape sitemap <url-or-file> [--recursive] [--max-entries n] [--format text|json|csv]");
            return 2;
        }

        string input = args[0];
        bool recursive = false;
        int maxEntries = 10_000;
        string format = "text";

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--recursive":
                    recursive = true;
                    break;
                case "--max-entries" when i + 1 < args.Length && int.TryParse(args[++i], out int m):
                    maxEntries = Math.Max(1, m);
                    break;
                case "--format" when i + 1 < args.Length:
                    format = args[++i].ToLowerInvariant();
                    break;
            }
        }

        IReadOnlyList<SitemapEntry> urls;
        IReadOnlyList<SitemapIndexEntry> childSitemaps = Array.Empty<SitemapIndexEntry>();
        SitemapKind kind = SitemapKind.UrlSet;

        if (File.Exists(input))
        {
            await using FileStream fs = File.OpenRead(input);
            bool isGz = input.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);
            SitemapDocument doc = SitemapParser.Parse(fs, isGz);
            kind = doc.Kind;
            urls = doc.Urls.Take(maxEntries).ToList();
            childSitemaps = doc.ChildSitemaps;
        }
        else if (Uri.TryCreate(input, UriKind.Absolute, out Uri? uri) &&
                 (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            using var http = handler is not null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"GlacierScrape/{VersionString}");
            if (recursive)
            {
                urls = await SitemapParser.FetchAndExpandAsync(uri, http, maxDepth: 2, maxEntries: maxEntries, ct);
            }
            else
            {
                await using Stream stream = await http.GetStreamAsync(uri, ct);
                bool isGz = uri.AbsolutePath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);
                SitemapDocument doc = SitemapParser.Parse(stream, isGz);
                kind = doc.Kind;
                urls = doc.Urls.Take(maxEntries).ToList();
                childSitemaps = doc.ChildSitemaps;
            }
        }
        else
        {
            stderr.WriteLine($"Cannot read sitemap source '{input}'.");
            return 1;
        }

        if (format == "json")
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteString("kind", kind.ToString());
                writer.WriteStartArray("urls");
                foreach (SitemapEntry u in urls)
                {
                    writer.WriteStartObject();
                    writer.WriteString("loc", u.Loc);
                    if (u.LastModified.HasValue)
                        writer.WriteString("lastmod", u.LastModified.Value.ToString("O"));
                    if (u.ChangeFrequency is not null)
                        writer.WriteString("changefreq", u.ChangeFrequency);
                    if (u.Priority.HasValue)
                        writer.WriteNumber("priority", u.Priority.Value);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteStartArray("childSitemaps");
                foreach (SitemapIndexEntry c in childSitemaps)
                {
                    writer.WriteStartObject();
                    writer.WriteString("loc", c.Loc);
                    if (c.LastModified.HasValue)
                        writer.WriteString("lastmod", c.LastModified.Value.ToString("O"));
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            stdout.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
        }
        else if (format == "csv")
        {
            var sb = new StringBuilder();
            ExtractedTable.WriteCsvRow(sb, ["loc", "lastmod", "changefreq", "priority"]);
            foreach (SitemapEntry u in urls)
            {
                ExtractedTable.WriteCsvRow(sb, [
                    u.Loc,
                    u.LastModified?.ToString("O") ?? string.Empty,
                    u.ChangeFrequency ?? string.Empty,
                    u.Priority?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty
                ]);
            }
            stdout.Write(sb.ToString());
        }
        else
        {
            foreach (SitemapEntry u in urls)
                stdout.WriteLine(u.Loc);
            foreach (SitemapIndexEntry c in childSitemaps)
                stdout.WriteLine($"[sitemap] {c.Loc}");
        }

        return 0;
    }

    private static async Task<int> RunFeedAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        HttpMessageHandler? handler,
        CancellationToken ct)
    {
        if (args.Length < 1)
        {
            stderr.WriteLine("Usage: glacier-scrape feed <url-or-file|sample:id> [--discover] [--base url] [--format text|json|csv]");
            return 2;
        }

        string input = args[0];
        bool discover = false;
        Uri? baseUri = null;
        string format = "text";

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--discover":
                    discover = true;
                    break;
                case "--base" when i + 1 < args.Length && Uri.TryCreate(args[++i], UriKind.Absolute, out Uri? u):
                    baseUri = u;
                    break;
                case "--format" when i + 1 < args.Length:
                    format = args[++i].ToLowerInvariant();
                    break;
            }
        }

        if (discover)
        {
            (string html, Uri? loadedUri) = await LoadInputAsync(input, handler, ct);
            baseUri ??= loadedUri;
            CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
            IReadOnlyList<FeedLink> links = FeedParser.DiscoverFeedLinks(doc, baseUri);

            if (format == "json")
            {
                var buffer = new ArrayBufferWriter<byte>();
                using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
                {
                    writer.WriteStartArray();
                    foreach (FeedLink l in links)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("url", l.Url);
                        if (l.Title is not null) writer.WriteString("title", l.Title);
                        if (l.MimeType is not null) writer.WriteString("type", l.MimeType);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                }
                stdout.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
            }
            else if (format == "csv")
            {
                var sb = new StringBuilder();
                ExtractedTable.WriteCsvRow(sb, ["url", "title", "type"]);
                foreach (FeedLink l in links)
                    ExtractedTable.WriteCsvRow(sb, [l.Url, l.Title ?? string.Empty, l.MimeType ?? string.Empty]);
                stdout.Write(sb.ToString());
            }
            else
            {
                foreach (FeedLink l in links)
                    stdout.WriteLine($"{l.Url}\t{l.MimeType}\t{l.Title}");
            }
            return 0;
        }

        string xml;
        if (File.Exists(input))
        {
            xml = await File.ReadAllTextAsync(input, ct);
        }
        else if (Uri.TryCreate(input, UriKind.Absolute, out Uri? uri) &&
                 (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            using var http = handler is not null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"GlacierScrape/{VersionString}");
            xml = await http.GetStringAsync(uri, ct);
        }
        else
        {
            stderr.WriteLine($"Cannot read feed source '{input}'.");
            return 1;
        }

        FeedDocument feed = FeedParser.Parse(xml);
        if (format == "json")
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteString("kind", feed.Kind.ToString());
                writer.WriteString("title", feed.Title);
                if (feed.Link is not null) writer.WriteString("link", feed.Link);
                writer.WriteStartArray("items");
                foreach (FeedItem item in feed.Items)
                {
                    writer.WriteStartObject();
                    writer.WriteString("title", item.Title);
                    if (item.Link is not null) writer.WriteString("link", item.Link);
                    if (item.Published.HasValue) writer.WriteString("published", item.Published.Value.ToString("O"));
                    if (item.Author is not null) writer.WriteString("author", item.Author);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            stdout.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
        }
        else if (format == "csv")
        {
            var sb = new StringBuilder();
            ExtractedTable.WriteCsvRow(sb, ["title", "link", "published", "author"]);
            foreach (FeedItem item in feed.Items)
            {
                ExtractedTable.WriteCsvRow(sb, [
                    item.Title,
                    item.Link ?? string.Empty,
                    item.Published?.ToString("O") ?? string.Empty,
                    item.Author ?? string.Empty
                ]);
            }
            stdout.Write(sb.ToString());
        }
        else
        {
            stdout.WriteLine($"{feed.Kind}: {feed.Title} ({feed.Items.Count} items)");
            foreach (FeedItem item in feed.Items)
                stdout.WriteLine($"- {item.Title} ({item.Link ?? ""})");
        }

        return 0;
    }

    private static async Task<int> RunRenderAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        HttpMessageHandler? handler,
        CancellationToken ct)
    {
        if (args.Length < 1)
        {
            stderr.WriteLine("Usage: glacier-scrape render <url> [--cdp <ws-or-http-endpoint>] [--browser path] [--wait-selector css] [--settle-ms n] [--markdown] [--out file]");
            return 2;
        }

        string url = args[0];
        var connOpts = new CdpConnectionOptions();
        var renderOpts = new PageRenderOptions();
        bool markdownMode = false;
        string? outPath = null;

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--cdp" when i + 1 < args.Length && Uri.TryCreate(args[++i], UriKind.Absolute, out Uri? cdpUri):
                    if (cdpUri.Scheme.Equals("ws", StringComparison.OrdinalIgnoreCase) ||
                        cdpUri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase))
                    {
                        connOpts.WebSocketEndpoint = cdpUri;
                    }
                    else
                    {
                        connOpts.HttpEndpoint = cdpUri;
                    }
                    break;
                case "--browser" when i + 1 < args.Length:
                    connOpts.BrowserExecutablePath = args[++i];
                    break;
                case "--wait-selector" when i + 1 < args.Length:
                    renderOpts.WaitForSelector = args[++i];
                    break;
                case "--settle-ms" when i + 1 < args.Length && int.TryParse(args[++i], out int ms):
                    renderOpts.SettleDelay = TimeSpan.FromMilliseconds(Math.Max(0, ms));
                    break;
                case "--markdown":
                    markdownMode = true;
                    break;
                case "--out" when i + 1 < args.Length:
                    outPath = args[++i];
                    break;
            }
        }

        await using var renderer = new CdpPageRenderer(connOpts, handler);
        RenderedPageResult result = await renderer.RenderAsync(url, renderOpts, ct);

        string output = markdownMode
            ? HtmlToMarkdownConverter.Convert(
                result.ParseDocument(),
                new MarkdownOptions { BaseUri = new Uri(result.FinalUrl), UseReadability = true })
            : result.Html;

        if (!string.IsNullOrWhiteSpace(outPath))
        {
            await File.WriteAllTextAsync(outPath, output, ct);
            stdout.WriteLine($"Wrote {output.Length} chars to {outPath}");
        }
        else
        {
            stdout.WriteLine(output);
        }

        return 0;
    }

    private static async Task<int> RunRobotsAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        HttpMessageHandler? handler,
        CancellationToken ct)
    {
        if (args.Length < 1)
        {
            stderr.WriteLine("Usage: glacier-scrape robots <url-or-file> [--user-agent ua] [--test-path /path]");
            return 2;
        }

        string input = args[0];
        string userAgent = "GlacierScrape";
        string testPath = "/";

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--user-agent" when i + 1 < args.Length:
                    userAgent = args[++i];
                    break;
                case "--test-path" when i + 1 < args.Length:
                    testPath = args[++i];
                    break;
            }
        }

        string content;
        if (input.StartsWith("sample:", StringComparison.OrdinalIgnoreCase))
        {
            content = SampleHtmlCatalog.GetById(input["sample:".Length..]).SampleRobotsTxt;
        }
        else if (File.Exists(input))
        {
            content = await File.ReadAllTextAsync(input, ct);
        }
        else if (Uri.TryCreate(input, UriKind.Absolute, out Uri? uri) &&
                 (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            var robotsUri = uri.AbsolutePath.EndsWith("robots.txt", StringComparison.OrdinalIgnoreCase)
                ? uri
                : new Uri($"{uri.Scheme}://{uri.Authority}/robots.txt");
            using var http = handler is not null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
            content = await http.GetStringAsync(robotsUri, ct);
        }
        else
        {
            stderr.WriteLine($"Cannot read robots.txt source '{input}'.");
            return 1;
        }

        RobotsTxtDocument doc = RobotsTxtParser.Parse(content);
        RobotsEvaluation eval = doc.Evaluate(userAgent, testPath);
        stdout.WriteLine($"Agent: {userAgent} (matched group: {eval.MatchedUserAgent})");
        stdout.WriteLine($"Path: {testPath}");
        stdout.WriteLine($"Verdict: {(eval.Allowed ? "ALLOW" : "DISALLOW")}");
        stdout.WriteLine($"Matched Rule: {eval.MatchedRule ?? "(none)"}");
        stdout.WriteLine($"Crawl-delay: {(eval.CrawlDelay.HasValue ? $"{eval.CrawlDelay.Value.TotalSeconds:0.##}s" : "none")}");
        return 0;
    }

    private static int RunBench(string[] args, TextWriter stdout, TextWriter stderr)
    {
        int iterations = 1000;
        int sizeKb = 32;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--iterations" when i + 1 < args.Length && int.TryParse(args[++i], out int it):
                    iterations = Math.Max(10, it);
                    break;
                case "--size-kb" when i + 1 < args.Length && int.TryParse(args[++i], out int kb):
                    sizeKb = Math.Clamp(kb, 1, 1024);
                    break;
            }
        }

        string sample = SampleHtmlCatalog.Pages[0].Html;
        var sb = new StringBuilder(sizeKb * 1024);
        while (sb.Length < sizeKb * 1024)
            sb.Append(sample);
        byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());

        // Warmup
        int tokenCount = 0;
        for (int i = 0; i < 20; i++)
        {
            var tok = new HtmlSpanTokenizer(utf8);
            while (tok.Read())
            {
                tokenCount++;
                foreach (var _ in tok.EnumerateAttributes()) { }
            }
        }

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var swTok = Stopwatch.StartNew();
        tokenCount = 0;
        for (int i = 0; i < iterations; i++)
        {
            var tok = new HtmlSpanTokenizer(utf8);
            while (tok.Read())
            {
                tokenCount++;
                foreach (var _ in tok.EnumerateAttributes()) { }
            }
        }
        swTok.Stop();
        long tokAlloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

        double totalMb = (double)utf8.Length * iterations / (1024.0 * 1024.0);
        double tokThroughput = totalMb / swTok.Elapsed.TotalSeconds;

        var swDom = Stopwatch.StartNew();
        int domIters = Math.Max(10, iterations / 10);
        CompactHtmlDocument? lastDoc = null;
        for (int i = 0; i < domIters; i++)
        {
            lastDoc = CompactHtmlDocument.Parse(utf8);
        }
        swDom.Stop();

        var compiled = CssSelectorEngine.Compile("article.product-card[data-in-stock=\"true\"] .price");
        var swSel = Stopwatch.StartNew();
        int matches = 0;
        for (int i = 0; i < iterations; i++)
        {
            matches += compiled.MatchAllIds(lastDoc!).Length;
        }
        swSel.Stop();

        stdout.WriteLine($"Glacier.Scrape Microbenchmark ({utf8.Length / 1024.0:F1} KB HTML, {iterations} iterations)");
        stdout.WriteLine($"  HtmlSpanTokenizer (UTF-8): {swTok.Elapsed.TotalMilliseconds / iterations * 1000.0:F2} us/doc | {tokThroughput:F1} MB/s | {tokAlloc} B total allocated");
        stdout.WriteLine($"  CompactHtmlDocument.Parse: {swDom.Elapsed.TotalMilliseconds / domIters:F3} ms/doc | {lastDoc!.ElementCount} elements");
        stdout.WriteLine($"  CssSelectorEngine.Match:   {swSel.Elapsed.TotalMilliseconds / iterations * 1000.0:F2} us/query | {matches / iterations} matches");
        return 0;
    }

    private static async Task<int> RunPipelineAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        HttpMessageHandler? handler,
        CancellationToken ct)
    {
        if (args.Length == 0)
        {
            stderr.WriteLine("Usage: glacier-scrape run --config <pipeline.json> | --input <file|url|sample:id> --item <selector> --field name=selector[@attr] [--format json|jsonl|csv] [--out file]");
            return 2;
        }

        PipelineConfig? config = null;
        string? inlineInput = null;
        string? itemSelector = null;
        string format = "json";
        string? outPath = null;
        string? tableSelector = null;
        var fields = new List<ScrapeSchemaField>();

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--config" when i + 1 < args.Length:
                    string cfgJson = await File.ReadAllTextAsync(args[++i], ct);
                    config = PipelineConfig.ParseJson(cfgJson);
                    break;
                case "--input" when i + 1 < args.Length:
                    inlineInput = args[++i];
                    break;
                case "--item" when i + 1 < args.Length:
                    itemSelector = args[++i];
                    break;
                case "--table" when i + 1 < args.Length:
                    tableSelector = args[++i];
                    break;
                case "--format" when i + 1 < args.Length:
                    format = args[++i].ToLowerInvariant();
                    break;
                case "--out" when i + 1 < args.Length:
                    outPath = args[++i];
                    break;
                case "--field" when i + 1 < args.Length:
                    fields.Add(ParseFieldSpec(args[++i]));
                    break;
                default:
                    if (!args[i].StartsWith("--", StringComparison.Ordinal) && config is null)
                    {
                        if (File.Exists(args[i]))
                        {
                            string json = await File.ReadAllTextAsync(args[i], ct);
                            config = PipelineConfig.ParseJson(json);
                        }
                        else if (args[i].TrimStart().StartsWith('{'))
                        {
                            config = PipelineConfig.ParseJson(args[i]);
                        }
                    }
                    break;
            }
        }

        config ??= new PipelineConfig
        {
            Input = inlineInput ?? string.Empty,
            ItemSelector = itemSelector,
            Format = format,
            OutputPath = outPath,
            TableSelector = tableSelector,
            Fields = fields
        };

        if (string.IsNullOrWhiteSpace(config.Input))
        {
            stderr.WriteLine("Pipeline requires --input or a pipeline config with 'input'.");
            return 2;
        }

        (string html, _) = await LoadInputAsync(config.Input, handler, ct);
        CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);

        string outputText;
        string fmt = (config.Format ?? "json").ToLowerInvariant();

        if (!string.IsNullOrWhiteSpace(config.TableSelector))
        {
            IReadOnlyList<ExtractedTable> tables = StructuredExtractor.ExtractTables(doc, config.TableSelector);
            if (tables.Count == 0)
            {
                stderr.WriteLine($"No table matched '{config.TableSelector}'.");
                return 1;
            }
            outputText = fmt switch
            {
                "csv" => tables[0].ToCsv(),
                "jsonl" => tables[0].ToJsonLines(),
                _ => tables[0].ToJson()
            };
        }
        else
        {
            var schema = new ScrapeSchema(config.ItemSelector, config.Fields.ToArray());
            SchemaExtractionResult result = StructuredExtractor.ExtractSchema(doc, schema);
            outputText = fmt switch
            {
                "csv" => result.ToCsv(),
                "jsonl" => result.ToJsonLines(),
                _ => result.ToJson()
            };
        }

        if (!string.IsNullOrWhiteSpace(config.OutputPath))
        {
            await File.WriteAllTextAsync(config.OutputPath, outputText, ct);
            stdout.WriteLine($"Wrote {outputText.Length} chars to {config.OutputPath}");
        }
        else
        {
            stdout.Write(outputText.EndsWith('\n') ? outputText : outputText + Environment.NewLine);
        }

        return 0;
    }

    private static ScrapeSchemaField ParseFieldSpec(string spec)
    {
        int eq = spec.IndexOf('=');
        if (eq <= 0)
            throw new ArgumentException($"Invalid --field spec '{spec}'. Expected name=selector[@attr].");

        string name = spec[..eq].Trim();
        string rhs = spec[(eq + 1)..].Trim();
        string? attr = null;

        int atIdx = rhs.LastIndexOf('@');
        if (atIdx > 0 && !rhs[atIdx..].Contains(']'))
        {
            attr = rhs[(atIdx + 1)..].Trim();
            rhs = rhs[..atIdx].Trim();
        }

        return new ScrapeSchemaField(name, rhs, attr);
    }

    private static async Task<(string Html, Uri? BaseUri)> LoadInputAsync(
        string input,
        HttpMessageHandler? handler,
        CancellationToken ct)
    {
        if (input.StartsWith("sample:", StringComparison.OrdinalIgnoreCase))
        {
            string id = input["sample:".Length..];
            SamplePageDefinition sample = SampleHtmlCatalog.GetById(id);
            return (sample.Html, new Uri($"https://sample.glaciersoftware.dev/{sample.Id}"));
        }

        if (File.Exists(input))
        {
            string text = await File.ReadAllTextAsync(input, ct);
            return (text, null);
        }

        if (Uri.TryCreate(input, UriKind.Absolute, out Uri? uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            using var client = handler is not null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"GlacierScrape/{VersionString}");
            string html = await client.GetStringAsync(uri, ct);
            return (html, uri);
        }

        throw new FileNotFoundException($"Input '{input}' is neither an existing file, HTTP/HTTPS URL, nor 'sample:<id>'.");
    }

    private static void PrintHelp(TextWriter stdout)
    {
        stdout.WriteLine($"""
            glacier-scrape {VersionString} — Zero-Allocation .NET 10 HTML5/CSS Scraper

            COMMANDS:
              select   <input> <selector> [--attr name] [--html] [--json] [--jsonl] [--limit n]
              table    <input> [--selector table] [--index n] [--format csv|json|jsonl|table]
              links    <input> [--base url] [--external-only] [--format text|json|csv]
              markdown <input> [--base url] [--readability] [--frontmatter] [--no-links] [--no-images] [--no-tables] [--out file]
              sitemap  <url-or-file> [--recursive] [--max-entries n] [--format text|json|csv]
              feed     <url-or-file|sample:id> [--discover] [--base url] [--format text|json|csv]
              render   <url> [--cdp ws-or-http-endpoint] [--browser path] [--wait-selector css] [--settle-ms n] [--markdown] [--out file]
              crawl    <seed-url> [--max-pages n] [--max-depth n] [--concurrency n] [--delay-ms n] [--user-agent ua] [--same-host] [--no-robots] [--checkpoint file] [--discover-sitemaps] [--no-conditional] [--bloom] [--json]
              robots   <url-or-file> [--user-agent ua] [--test-path /path]
              bench    [--iterations n] [--size-kb n]
              run      [--config pipeline.json | --input <input> --item <sel> --field name=sel[@attr] --format json|jsonl|csv --out file]
              mcp      [--allow-loopback]

            INPUTS:
              <input> can be a local HTML file path, http(s):// URL, or sample:ecommerce|financial|news|docs
            """);
    }
}
