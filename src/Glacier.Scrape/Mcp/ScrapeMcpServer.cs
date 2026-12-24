using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Glacier.Scrape.Crawl;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;
using Glacier.Scrape.Net;
using Glacier.Scrape.Sanitization;

namespace Glacier.Scrape.Mcp;

/// <summary>
/// Zero-cloud, Native AOT-compatible stdio Model Context Protocol (MCP) server (<c>2024-11-05</c>)
/// providing SSRF-guarded local scraping, CSS selection, table extraction, sitemap/link mapping,
/// HTML-to-Markdown conversion, and stealth-Unicode sanitization.
/// </summary>
public sealed class ScrapeMcpServer : IDisposable
{
    private const string ProtocolVersion = "2024-11-05";
    private const string ServerVersion = "2.0.0";

    private readonly TextReader _reader;
    private readonly TextWriter _writer;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsIo;
    private readonly bool _ownsHttp;
    private readonly bool _allowLoopback;
    private bool _disposed;

    public bool AllowLoopback => _allowLoopback;

    public ScrapeMcpServer(
        bool allowLoopbackForTesting = false,
        HttpMessageHandler? httpHandler = null)
        : this(
            new StreamReader(Console.OpenStandardInput(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true),
            CreateUtf8NoBomWriter(Console.OpenStandardOutput()),
            allowLoopbackForTesting,
            httpHandler,
            ownsIo: true)
    {
    }

    public ScrapeMcpServer(
        TextReader reader,
        TextWriter writer,
        bool allowLoopbackForTesting = false,
        HttpMessageHandler? httpHandler = null)
        : this(
            reader ?? throw new ArgumentNullException(nameof(reader)),
            writer ?? throw new ArgumentNullException(nameof(writer)),
            allowLoopbackForTesting,
            httpHandler,
            ownsIo: false)
    {
    }

    private ScrapeMcpServer(
        TextReader reader,
        TextWriter writer,
        bool allowLoopbackForTesting,
        HttpMessageHandler? httpHandler,
        bool ownsIo)
    {
        _reader = reader;
        _writer = writer;
        _ownsIo = ownsIo;
        _allowLoopback = allowLoopbackForTesting;

        if (httpHandler is not null)
        {
            _httpClient = new HttpClient(httpHandler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(20) };
            _ownsHttp = true;
        }
        else
        {
            _httpClient = new HttpClient(SsrfGuard.CreateSafeHandler(allowLoopbackForTesting), disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
            _ownsHttp = true;
        }
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"GlacierScrape/{ServerVersion}");
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        while (await _reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (string.IsNullOrWhiteSpace(line)) continue;

            JsonElement? requestId = null;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement root = doc.RootElement;

                if (root.TryGetProperty("id", out JsonElement idElem) && idElem.ValueKind != JsonValueKind.Undefined)
                    requestId = idElem.Clone();

                if (!root.TryGetProperty("method", out JsonElement methodElem) || methodElem.ValueKind != JsonValueKind.String)
                {
                    if (HasNonNullId(requestId))
                        await SendErrorAsync(requestId, -32600, "Invalid Request: missing 'method' property.").ConfigureAwait(false);
                    continue;
                }

                string method = methodElem.GetString() ?? string.Empty;
                switch (method)
                {
                    case "initialize":
                        await SendInitializeAsync(requestId).ConfigureAwait(false);
                        break;

                    case "notifications/initialized":
                    case "notifications/cancelled":
                        break;

                    case "ping":
                        await SendEmptyResultAsync(requestId).ConfigureAwait(false);
                        break;

                    case "tools/list":
                        await SendToolsListAsync(requestId).ConfigureAwait(false);
                        break;

                    case "tools/call":
                        if (root.TryGetProperty("params", out JsonElement parameters) && parameters.ValueKind == JsonValueKind.Object)
                        {
                            try
                            {
                                string toolText = await ExecuteToolCallAsync(parameters, cancellationToken).ConfigureAwait(false);
                                await SendToolResultAsync(requestId, toolText, isError: false).ConfigureAwait(false);
                            }
                            catch (Exception toolEx)
                            {
                                await SendToolResultAsync(requestId, toolEx.Message, isError: true).ConfigureAwait(false);
                            }
                        }
                        else if (HasNonNullId(requestId))
                        {
                            await SendErrorAsync(requestId, -32602, "Missing parameters for tools/call.").ConfigureAwait(false);
                        }
                        break;

                    default:
                        if (HasNonNullId(requestId))
                            await SendErrorAsync(requestId, -32601, $"Method '{method}' not found.").ConfigureAwait(false);
                        break;
                }
            }
            catch (JsonException)
            {
                await SendErrorAsync(requestId, -32700, "Parse error.").ConfigureAwait(false);
            }
            catch (Exception)
            {
                if (HasNonNullId(requestId))
                    await SendErrorAsync(requestId, -32603, "Internal server error.").ConfigureAwait(false);
            }
        }
    }

    private async Task<string> ExecuteToolCallAsync(JsonElement parameters, CancellationToken ct)
    {
        if (!parameters.TryGetProperty("name", out JsonElement nameElem) || nameElem.ValueKind != JsonValueKind.String)
            throw new ArgumentException("Missing tool 'name' in tools/call.");

        string toolName = nameElem.GetString() ?? string.Empty;
        JsonElement args = parameters.TryGetProperty("arguments", out JsonElement argsElem) && argsElem.ValueKind == JsonValueKind.Object
            ? argsElem
            : default;

        return toolName switch
        {
            "scrape_markdown" => await ToolScrapeMarkdownAsync(args, ct).ConfigureAwait(false),
            "map_site" => await ToolMapSiteAsync(args, ct).ConfigureAwait(false),
            "select_css" => await ToolSelectCssAsync(args, ct).ConfigureAwait(false),
            "extract_tables" => await ToolExtractTablesAsync(args, ct).ConfigureAwait(false),
            "sanitize_html" => ToolSanitizeHtml(args),
            "ping" => ToolPing(),
            _ => throw new ArgumentException($"Unknown tool '{toolName}'."),
        };
    }

    private async Task<string> ToolScrapeMarkdownAsync(JsonElement args, CancellationToken ct)
    {
        var (html, baseUri) = await LoadHtmlAsync(args, ct).ConfigureAwait(false);
        bool useReadability = GetOptionalBool(args, "use_readability", defaultValue: true);
        bool includeFrontmatter = GetOptionalBool(args, "include_frontmatter", defaultValue: true);
        bool omitNotices = GetOptionalBool(args, "omit_policy_notices", defaultValue: false);
        int? maxChars = GetOptionalInt(args, "max_chars");

        CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
        MarkdownDocumentResult mdRes = HtmlToMarkdownConverter.ConvertWithMetadata(
            doc,
            new MarkdownOptions
            {
                BaseUri = baseUri,
                UseReadability = useReadability,
                IncludeYamlFrontmatter = includeFrontmatter,
                PreserveTablesAsGfm = true,
                PreservePolicyNotices = !omitNotices,
                RemoveStealthUnicode = true,
            });

        string md = mdRes.Markdown;
        if (maxChars is int limit && limit > 0 && md.Length > limit)
        {
            md = md[..limit].TrimEnd() + $"\n\n<!-- truncated: {md.Length} chars -> {limit} chars -->";
        }
        return md;
    }

    private async Task<string> ToolMapSiteAsync(JsonElement args, CancellationToken ct)
    {
        int limit = Math.Clamp(GetOptionalInt(args, "limit") ?? 200, 1, 2000);
        string? sitemapXml = GetOptionalString(args, "sitemap_xml");
        var urls = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(sitemapXml))
        {
            SitemapDocument sm = SitemapParser.Parse(sitemapXml);
            foreach (SitemapEntry e in sm.Urls)
            {
                if (seen.Add(e.Loc) && urls.Count < limit) urls.Add(e.Loc);
            }
            foreach (SitemapIndexEntry c in sm.ChildSitemaps)
            {
                if (seen.Add(c.Loc) && urls.Count < limit) urls.Add(c.Loc);
            }
        }
        else
        {
            var (html, baseUri) = await LoadHtmlAsync(args, ct).ConfigureAwait(false);
            CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
            foreach (ExtractedLink link in StructuredExtractor.ExtractLinks(doc, baseUri))
            {
                if (!string.Equals(link.TagName, "a", StringComparison.OrdinalIgnoreCase)) continue;
                if (!ContentExtractor.IsSafeHtmlUri(link.Url)) continue;
                if (seen.Add(link.Url) && urls.Count < limit) urls.Add(link.Url);
            }
        }

        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("count", urls.Count);
            w.WriteStartArray("urls");
            foreach (string u in urls) w.WriteStringValue(u);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private async Task<string> ToolSelectCssAsync(JsonElement args, CancellationToken ct)
    {
        string selector = GetRequiredString(args, "selector");
        string? attr = GetOptionalString(args, "attribute");
        int limit = Math.Clamp(GetOptionalInt(args, "limit") ?? 50, 1, 500);

        var (html, _) = await LoadHtmlAsync(args, ct).ConfigureAwait(false);
        CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
        IReadOnlyList<CompactHtmlNode> nodes = doc.QuerySelectorAll(selector);

        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("selector", selector);
            w.WriteNumber("totalMatches", nodes.Count);
            w.WriteStartArray("matches");
            for (int i = 0; i < nodes.Count && i < limit; i++)
            {
                CompactHtmlNode node = nodes[i];
                string val = !string.IsNullOrEmpty(attr)
                    ? (node.GetAttribute(attr) ?? string.Empty)
                    : node.Text;
                w.WriteStringValue(val);
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private async Task<string> ToolExtractTablesAsync(JsonElement args, CancellationToken ct)
    {
        string format = (GetOptionalString(args, "format") ?? "csv").ToLowerInvariant();
        var (html, _) = await LoadHtmlAsync(args, ct).ConfigureAwait(false);
        CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
        IReadOnlyList<ExtractedTable> tables = StructuredExtractor.ExtractTables(doc);

        if (format == "json")
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteNumber("tableCount", tables.Count);
                w.WriteStartArray("tables");
                foreach (ExtractedTable t in tables)
                {
                    using JsonDocument tDoc = JsonDocument.Parse(t.ToJson(indented: false));
                    tDoc.RootElement.WriteTo(w);
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        if (tables.Count == 0) return string.Empty;
        var sb = new StringBuilder();
        for (int i = 0; i < tables.Count; i++)
        {
            if (i > 0) sb.AppendLine();
            sb.Append(tables[i].ToCsv());
        }
        return sb.ToString().TrimEnd();
    }

    private static string ToolSanitizeHtml(JsonElement args)
    {
        string html = GetRequiredString(args, "html");
        bool omitNotices = GetOptionalBool(args, "omit_policy_notices", defaultValue: false);
        TextSanitizationResult res = TextSanitizer.Sanitize(
            html,
            new TextSanitizationOptions
            {
                RemoveStealthUnicode = true,
                DetectPolicyNotices = true,
                PreservePolicyNotices = !omitNotices,
            });

        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteBoolean("policyNoticeDetected", res.PolicyNoticeDetected);
            w.WriteString("sanitizedText", res.SanitizedText);
            w.WriteStartArray("findings");
            foreach (SanitizationFinding f in res.Findings)
            {
                w.WriteStartObject();
                w.WriteString("category", f.Category.ToString());
                w.WriteString("description", f.Description);
                w.WriteString("preview", f.Preview);
                w.WriteBoolean("removed", f.Removed);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private string ToolPing()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("status", "ok");
            w.WriteString("server", "Glacier.Scrape");
            w.WriteString("version", ServerVersion);
            w.WriteBoolean("cloudEgress", false);
            w.WriteBoolean("allowLoopback", _allowLoopback);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private async Task<(string Html, Uri? BaseUri)> LoadHtmlAsync(JsonElement args, CancellationToken ct)
    {
        string? rawHtml = GetOptionalString(args, "html");
        string? urlStr = GetOptionalString(args, "url");

        if (rawHtml is not null)
        {
            Uri? baseUri = !string.IsNullOrWhiteSpace(urlStr) && Uri.TryCreate(urlStr, UriKind.Absolute, out Uri? u) ? u : null;
            return (rawHtml, baseUri);
        }

        if (string.IsNullOrWhiteSpace(urlStr))
            throw new ArgumentException("Provide either 'url' or 'html'.");

        if (!Uri.TryCreate(urlStr, UriKind.Absolute, out Uri? uri))
            throw new ArgumentException($"Invalid URL: '{urlStr}'.");

        SsrfGuard.ValidateHttpUri(uri, _allowLoopback);
        var (resp, finalUri) = await SsrfGuard.SendSafeGetAsync(
            _httpClient,
            uri,
            allowLoopbackForTesting: _allowLoopback,
            cancellationToken: ct).ConfigureAwait(false);
        using (resp)
        {
            resp.EnsureSuccessStatusCode();
            string html = await SsrfGuard.ReadBoundedStringAsync(resp.Content, SsrfGuard.DefaultMaxHtmlBytes, ct).ConfigureAwait(false);
            return (html, finalUri);
        }
    }

    private Task SendInitializeAsync(JsonElement? id) => WriteRpcAsync(w =>
    {
        WriteEnvelopeStart(w, id);
        w.WriteStartObject("result");
        w.WriteString("protocolVersion", ProtocolVersion);
        w.WriteStartObject("capabilities");
        w.WriteStartObject("tools");
        w.WriteBoolean("listChanged", false);
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteStartObject("serverInfo");
        w.WriteString("name", "Glacier.Scrape");
        w.WriteString("version", ServerVersion);
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
    });

    private Task SendToolsListAsync(JsonElement? id) => WriteRpcAsync(w =>
    {
        WriteEnvelopeStart(w, id);
        w.WriteStartObject("result");
        w.WriteStartArray("tools");

        WriteToolDef(w, "scrape_markdown",
            "Fetch a URL safely (SSRF-guarded, zero cloud egress) or parse raw HTML and convert main content into sanitized RAG-ready Markdown.",
            static p =>
            {
                WriteProp(p, "url", "string", "HTTP/HTTPS URL to fetch.");
                WriteProp(p, "html", "string", "Raw HTML input (alternative to url).");
                WriteProp(p, "use_readability", "boolean", "Extract main content and strip boilerplate (default true).");
                WriteProp(p, "include_frontmatter", "boolean", "Include YAML metadata header (default true).");
                WriteProp(p, "max_chars", "integer", "Optional character budget.");
                WriteProp(p, "omit_policy_notices", "boolean", "Omit detected copyright/AI policy notices.");
            }, []);

        WriteToolDef(w, "map_site",
            "Extract deduplicated links from a URL/HTML page or parse sitemap.xml URLs into a compact JSON list.",
            static p =>
            {
                WriteProp(p, "url", "string", "HTTP/HTTPS URL to inspect.");
                WriteProp(p, "html", "string", "Raw HTML input.");
                WriteProp(p, "sitemap_xml", "string", "Raw sitemap.xml content.");
                WriteProp(p, "limit", "integer", "Maximum URLs to return (default 200).");
            }, []);

        WriteToolDef(w, "select_css",
            "Run a compiled CSS selector query over a URL or HTML string.",
            static p =>
            {
                WriteProp(p, "selector", "string", "CSS selector expression.");
                WriteProp(p, "url", "string", "HTTP/HTTPS URL to fetch.");
                WriteProp(p, "html", "string", "Raw HTML input.");
                WriteProp(p, "attribute", "string", "Optional attribute name to read instead of text.");
                WriteProp(p, "limit", "integer", "Maximum matches (default 50).");
            }, ["selector"]);

        WriteToolDef(w, "extract_tables",
            "Extract HTML tables (handling colspan/rowspan) as CSV or JSON.",
            static p =>
            {
                WriteProp(p, "url", "string", "HTTP/HTTPS URL to fetch.");
                WriteProp(p, "html", "string", "Raw HTML input.");
                WriteProp(p, "format", "string", "Output format: csv (default) or json.");
            }, []);

        WriteToolDef(w, "sanitize_html",
            "Strip stealth zero-width/bidi Unicode characters and audit copyright/AI opt-out notices.",
            static p =>
            {
                WriteProp(p, "html", "string", "Raw HTML or text string.");
                WriteProp(p, "omit_policy_notices", "boolean", "Omit detected copyright/AI policy notices.");
            }, ["html"]);

        WriteToolDef(w, "ping",
            "Verify server health and zero-cloud-egress configuration.",
            static _ => { }, []);

        w.WriteEndArray();
        w.WriteEndObject();
        w.WriteEndObject();
    });

    private Task SendEmptyResultAsync(JsonElement? id) => WriteRpcAsync(w =>
    {
        WriteEnvelopeStart(w, id);
        w.WriteStartObject("result");
        w.WriteEndObject();
        w.WriteEndObject();
    });

    private Task SendToolResultAsync(JsonElement? id, string text, bool isError) => WriteRpcAsync(w =>
    {
        WriteEnvelopeStart(w, id);
        w.WriteStartObject("result");
        w.WriteStartArray("content");
        w.WriteStartObject();
        w.WriteString("type", "text");
        w.WriteString("text", text);
        w.WriteEndObject();
        w.WriteEndArray();
        w.WriteBoolean("isError", isError);
        w.WriteEndObject();
        w.WriteEndObject();
    });

    private Task SendErrorAsync(JsonElement? id, int code, string message) => WriteRpcAsync(w =>
    {
        WriteEnvelopeStart(w, id);
        w.WriteStartObject("error");
        w.WriteNumber("code", code);
        w.WriteString("message", message);
        w.WriteEndObject();
        w.WriteEndObject();
    });

    private async Task WriteRpcAsync(Action<Utf8JsonWriter> write)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) write(w);
        await _writer.WriteLineAsync(Encoding.UTF8.GetString(ms.ToArray())).ConfigureAwait(false);
        await _writer.FlushAsync().ConfigureAwait(false);
    }

    private static void WriteEnvelopeStart(Utf8JsonWriter w, JsonElement? id)
    {
        w.WriteStartObject();
        w.WriteString("jsonrpc", "2.0");
        w.WritePropertyName("id");
        if (id.HasValue) id.Value.WriteTo(w);
        else w.WriteNullValue();
    }

    private static void WriteToolDef(Utf8JsonWriter w, string name, string desc, Action<Utf8JsonWriter> writeProps, string[] required)
    {
        w.WriteStartObject();
        w.WriteString("name", name);
        w.WriteString("description", desc);
        w.WriteStartObject("inputSchema");
        w.WriteString("type", "object");
        w.WriteStartObject("properties");
        writeProps(w);
        w.WriteEndObject();
        if (required.Length > 0)
        {
            w.WriteStartArray("required");
            foreach (string r in required) w.WriteStringValue(r);
            w.WriteEndArray();
        }
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void WriteProp(Utf8JsonWriter w, string name, string type, string desc)
    {
        w.WriteStartObject(name);
        w.WriteString("type", type);
        w.WriteString("description", desc);
        w.WriteEndObject();
    }

    private static string GetRequiredString(JsonElement args, string prop)
    {
        string? val = GetOptionalString(args, prop);
        if (string.IsNullOrWhiteSpace(val))
            throw new ArgumentException($"Missing required string argument '{prop}'.");
        return val;
    }

    private static string? GetOptionalString(JsonElement args, string prop)
    {
        if (args.ValueKind != JsonValueKind.Object) return null;
        return args.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
    }

    private static int? GetOptionalInt(JsonElement args, string prop)
    {
        if (args.ValueKind != JsonValueKind.Object) return null;
        return args.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v) ? v : null;
    }

    private static bool GetOptionalBool(JsonElement args, string prop, bool defaultValue)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(prop, out JsonElement el)) return defaultValue;
        return el.ValueKind == JsonValueKind.True || (el.ValueKind != JsonValueKind.False && defaultValue);
    }

    private static bool HasNonNullId(JsonElement? id) => id.HasValue && id.Value.ValueKind != JsonValueKind.Null;

    private static StreamWriter CreateUtf8NoBomWriter(Stream output) =>
        new(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttp) _httpClient.Dispose();
        if (_ownsIo)
        {
            _reader.Dispose();
            _writer.Dispose();
        }
    }
}
