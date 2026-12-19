using System.Buffers;
using System.Text;
using System.Text.Json;
using Glacier.Scrape.Dom;

namespace Glacier.Scrape.Extract;

/// <summary>
/// Extracted HTML table in both row-oriented and columnar form.
/// </summary>
public sealed class ExtractedTable
{
    public IReadOnlyList<string> Headers { get; }
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; }
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Columns { get; }

    public ExtractedTable(
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows,
        IReadOnlyDictionary<string, IReadOnlyList<string>> columns)
    {
        Headers = headers;
        Rows = rows;
        Columns = columns;
    }

    public string ToCsv()
    {
        var sb = new StringBuilder();
        if (Headers.Count > 0)
        {
            WriteCsvRow(sb, Headers);
        }
        for (int r = 0; r < Rows.Count; r++)
        {
            WriteCsvRow(sb, Rows[r]);
        }
        return sb.ToString();
    }

    public string ToJson(bool indented = true)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = indented }))
        {
            writer.WriteStartArray();
            for (int r = 0; r < Rows.Count; r++)
            {
                WriteRowObject(writer, Headers, Rows[r]);
            }
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public string ToJsonLines()
    {
        if (Rows.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        var buffer = new ArrayBufferWriter<byte>();
        for (int r = 0; r < Rows.Count; r++)
        {
            buffer.Clear();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
            {
                WriteRowObject(writer, Headers, Rows[r]);
            }
            sb.AppendLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
        }
        return sb.ToString();
    }

    private static void WriteRowObject(Utf8JsonWriter writer, IReadOnlyList<string> headers, IReadOnlyList<string> row)
    {
        writer.WriteStartObject();
        int count = Math.Max(headers.Count, row.Count);
        for (int c = 0; c < count; c++)
        {
            string key = c < headers.Count && !string.IsNullOrEmpty(headers[c]) ? headers[c] : $"col_{c}";
            string val = c < row.Count ? row[c] : string.Empty;
            writer.WriteString(key, val);
        }
        writer.WriteEndObject();
    }

    public static void WriteCsvRow(StringBuilder sb, IReadOnlyList<string> cells)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            if (i > 0) sb.Append(',');
            WriteCsvCell(sb, cells[i]);
        }
        sb.AppendLine();
    }

    private static void WriteCsvCell(StringBuilder sb, string value)
    {
        string safe = value;
        if (safe.Length > 0)
        {
            int idx = 0;
            while (idx < safe.Length && safe[idx] == ' ') idx++;
            char first = idx < safe.Length ? safe[idx] : safe[0];
            if (first is '=' or '+' or '-' or '@' or '\t' or '\r')
            {
                safe = string.Concat("'", safe);
            }
        }

        if (safe.IndexOfAny([',', '"', '\r', '\n']) < 0)
        {
            sb.Append(safe);
            return;
        }
        sb.Append('"');
        foreach (char c in safe)
        {
            if (c == '"') sb.Append("\"\"");
            else sb.Append(c);
        }
        sb.Append('"');
    }
}

/// <summary>
/// Extracted link or media reference from an HTML document.
/// </summary>
public sealed record ExtractedLink(
    string Url,
    string Text,
    string TagName,
    string AttributeName,
    string? Rel = null);

/// <summary>
/// Extracted page metadata including title, OpenGraph, Twitter cards, canonical URL, and JSON-LD blocks.
/// </summary>
public sealed class PageMetadata
{
    public string? Title { get; init; }
    public string? Description { get; init; }
    public string? CanonicalUrl { get; init; }
    public IReadOnlyDictionary<string, string> OpenGraph { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, string> Twitter { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<string> JsonLd { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Field definition inside a declarative <see cref="ScrapeSchema"/>.
/// </summary>
public sealed class ScrapeSchemaField
{
    public string Name { get; set; } = string.Empty;
    public string Selector { get; set; } = string.Empty;
    public string? Attribute { get; set; }
    public bool Multiple { get; set; }
    public bool NormalizeWhitespace { get; set; } = true;

    public ScrapeSchemaField() { }

    public ScrapeSchemaField(string name, string selector, string? attribute = null, bool multiple = false, bool normalizeWhitespace = true)
    {
        Name = name;
        Selector = selector;
        Attribute = attribute;
        Multiple = multiple;
        NormalizeWhitespace = normalizeWhitespace;
    }
}

/// <summary>
/// Declarative schema describing structured extraction rules for an HTML document.
/// </summary>
public sealed class ScrapeSchema
{
    public string? ItemSelector { get; set; }
    public List<ScrapeSchemaField> Fields { get; set; } = new();

    public ScrapeSchema() { }

    public ScrapeSchema(string? itemSelector, params ScrapeSchemaField[] fields)
    {
        ItemSelector = itemSelector;
        Fields.AddRange(fields);
    }
}

/// <summary>
/// Extracted records produced by evaluating a <see cref="ScrapeSchema"/>.
/// </summary>
public sealed class SchemaExtractionResult
{
    public IReadOnlyList<IReadOnlyDictionary<string, string>> Records { get; }

    public SchemaExtractionResult(IReadOnlyList<IReadOnlyDictionary<string, string>> records)
    {
        Records = records;
    }

    public string ToJson(bool indented = true)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = indented }))
        {
            writer.WriteStartArray();
            foreach (var rec in Records)
            {
                writer.WriteStartObject();
                foreach (var kvp in rec)
                {
                    writer.WriteString(kvp.Key, kvp.Value);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public string ToJsonLines()
    {
        if (Records.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        var buffer = new ArrayBufferWriter<byte>();
        foreach (var rec in Records)
        {
            buffer.Clear();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
            {
                writer.WriteStartObject();
                foreach (var kvp in rec)
                {
                    writer.WriteString(kvp.Key, kvp.Value);
                }
                writer.WriteEndObject();
            }
            sb.AppendLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
        }
        return sb.ToString();
    }

    public string ToCsv()
    {
        if (Records.Count == 0)
            return string.Empty;

        var headers = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rec in Records)
        {
            foreach (var k in rec.Keys)
            {
                if (seen.Add(k))
                    headers.Add(k);
            }
        }

        var sb = new StringBuilder();
        ExtractedTable.WriteCsvRow(sb, headers);
        var row = new string[headers.Count];
        foreach (var rec in Records)
        {
            for (int i = 0; i < headers.Count; i++)
                row[i] = rec.TryGetValue(headers[i], out string? v) ? v : string.Empty;
            ExtractedTable.WriteCsvRow(sb, row);
        }
        return sb.ToString();
    }
}

/// <summary>
/// High-level structured data extractor for HTML tables, links, OpenGraph/JSON-LD metadata, and declarative schemas.
/// </summary>
public static class StructuredExtractor
{
    /// <summary>
    /// Extracts all HTML tables matching <paramref name="tableSelector"/> into columnar <see cref="ExtractedTable"/> instances.
    /// </summary>
    public static IReadOnlyList<ExtractedTable> ExtractTables(CompactHtmlDocument doc, string tableSelector = "table")
    {
        ArgumentNullException.ThrowIfNull(doc);
        IReadOnlyList<CompactHtmlNode> tableNodes = doc.QuerySelectorAll(tableSelector);
        if (tableNodes.Count == 0)
            return Array.Empty<ExtractedTable>();

        var tables = new List<ExtractedTable>(tableNodes.Count);
        foreach (CompactHtmlNode tableNode in tableNodes)
        {
            tables.Add(ExtractSingleTable(doc, tableNode.NodeId));
        }
        return tables;
    }

    internal static ExtractedTable ExtractSingleTable(CompactHtmlDocument doc, int tableNodeId)
    {
        var rawRows = new List<(bool IsHeaderRow, List<(string Text, int ColSpan, int RowSpan)> Cells)>();
        CollectTableRows(doc, tableNodeId, inThead: false, rawRows);

        if (rawRows.Count == 0)
        {
            return new ExtractedTable(
                Array.Empty<string>(),
                Array.Empty<IReadOnlyList<string>>(),
                new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase));
        }

        // Expand colspan & rowspan into a 2D grid
        var grid = new List<List<string?>>();
        var isHeaderFlags = new List<bool>();

        for (int r = 0; r < rawRows.Count; r++)
        {
            while (grid.Count <= r)
                grid.Add(new List<string?>());
            isHeaderFlags.Add(rawRows[r].IsHeaderRow);

            int col = 0;
            foreach (var cell in rawRows[r].Cells)
            {
                while (col < grid[r].Count && grid[r][col] is not null)
                    col++;

                int cs = Math.Max(1, cell.ColSpan);
                int rs = Math.Max(1, cell.RowSpan);

                for (int dr = 0; dr < rs; dr++)
                {
                    int targetRow = r + dr;
                    while (grid.Count <= targetRow)
                        grid.Add(new List<string?>());
                    while (grid[targetRow].Count < col + cs)
                        grid[targetRow].Add(null);

                    for (int dc = 0; dc < cs; dc++)
                    {
                        if (grid[targetRow][col + dc] is null)
                            grid[targetRow][col + dc] = cell.Text;
                    }
                }
                col += cs;
            }
        }

        int maxCols = 0;
        foreach (var gRow in grid)
        {
            if (gRow.Count > maxCols)
                maxCols = gRow.Count;
        }

        bool firstRowIsHeader = isHeaderFlags.Count > 0 && isHeaderFlags[0];
        var headers = new string[maxCols];
        int dataStartRow = 0;

        if (firstRowIsHeader)
        {
            for (int c = 0; c < maxCols; c++)
            {
                string h = c < grid[0].Count ? (grid[0][c] ?? string.Empty) : string.Empty;
                headers[c] = string.IsNullOrWhiteSpace(h) ? $"col_{c}" : h;
            }
            dataStartRow = 1;
        }
        else
        {
            for (int c = 0; c < maxCols; c++)
                headers[c] = $"col_{c}";
        }

        // Deduplicate header names for columnar dictionary
        var uniqueHeaders = new string[maxCols];
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int c = 0; c < maxCols; c++)
        {
            string baseName = headers[c];
            string candidate = baseName;
            int suffix = 2;
            while (!usedNames.Add(candidate))
            {
                candidate = $"{baseName}_{suffix++}";
            }
            uniqueHeaders[c] = candidate;
        }

        var dataRows = new List<IReadOnlyList<string>>(Math.Max(0, grid.Count - dataStartRow));
        var colLists = new List<string>[maxCols];
        for (int c = 0; c < maxCols; c++)
            colLists[c] = new List<string>(Math.Max(0, grid.Count - dataStartRow));

        for (int r = dataStartRow; r < grid.Count; r++)
        {
            var rowArr = new string[maxCols];
            for (int c = 0; c < maxCols; c++)
            {
                string val = c < grid[r].Count ? (grid[r][c] ?? string.Empty) : string.Empty;
                rowArr[c] = val;
                colLists[c].Add(val);
            }
            dataRows.Add(rowArr);
        }

        var columns = new Dictionary<string, IReadOnlyList<string>>(maxCols, StringComparer.OrdinalIgnoreCase);
        for (int c = 0; c < maxCols; c++)
        {
            columns[uniqueHeaders[c]] = colLists[c];
        }

        return new ExtractedTable(uniqueHeaders, dataRows, columns);
    }

    private static void CollectTableRows(
        CompactHtmlDocument doc,
        int nodeId,
        bool inThead,
        List<(bool IsHeaderRow, List<(string Text, int ColSpan, int RowSpan)> Cells)> rows,
        int depth = 0)
    {
        if (depth > CompactHtmlDocument.MaxTraversalDepth)
            return;
        int child = doc.GetFirstChildId(nodeId);
        while (child >= 0)
        {
            if (doc.GetKind(child) == CompactNodeKind.Element)
            {
                ReadOnlySpan<char> tag = doc.GetTagName(child);
                if (tag.Equals("tr", StringComparison.Ordinal))
                {
                    var cells = new List<(string Text, int ColSpan, int RowSpan)>();
                    bool allTh = true;
                    int cellChild = doc.GetFirstChildId(child);
                    while (cellChild >= 0)
                    {
                        if (doc.GetKind(cellChild) == CompactNodeKind.Element)
                        {
                            ReadOnlySpan<char> cellTag = doc.GetTagName(cellChild);
                            if (cellTag.Equals("td", StringComparison.Ordinal) || cellTag.Equals("th", StringComparison.Ordinal))
                            {
                                if (cellTag.Equals("td", StringComparison.Ordinal))
                                    allTh = false;

                                int colspan = 1;
                                if (doc.TryGetAttribute(cellChild, "colspan", out ReadOnlySpan<char> csVal)
                                    && int.TryParse(csVal, out int parsedCs) && parsedCs > 1)
                                    colspan = Math.Min(parsedCs, 64);

                                int rowspan = 1;
                                if (doc.TryGetAttribute(cellChild, "rowspan", out ReadOnlySpan<char> rsVal)
                                    && int.TryParse(rsVal, out int parsedRs) && parsedRs > 1)
                                    rowspan = Math.Min(parsedRs, 64);

                                cells.Add((doc.GetNormalizedText(cellChild), colspan, rowspan));
                            }
                        }
                        cellChild = doc.GetNextSiblingId(cellChild);
                    }
                    if (cells.Count > 0)
                        rows.Add((inThead || allTh, cells));
                }
                else if (tag.Equals("thead", StringComparison.Ordinal))
                {
                    CollectTableRows(doc, child, inThead: true, rows, depth + 1);
                }
                else if (tag.Equals("tbody", StringComparison.Ordinal) || tag.Equals("tfoot", StringComparison.Ordinal))
                {
                    CollectTableRows(doc, child, inThead: false, rows, depth + 1);
                }
            }
            child = doc.GetNextSiblingId(child);
        }
    }

    /// <summary>
    /// Extracts hyperlink and media references (<c>a[href]</c>, <c>img[src]</c>, <c>link[href]</c>, <c>script[src]</c>).
    /// </summary>
    public static IReadOnlyList<ExtractedLink> ExtractLinks(CompactHtmlDocument doc, Uri? baseUri = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var links = new List<ExtractedLink>();

        for (int id = 1; id < doc.NodeCount; id++)
        {
            if (doc.GetKind(id) != CompactNodeKind.Element)
                continue;

            ReadOnlySpan<char> tag = doc.GetTagName(id);
            string? attrName = null;
            if (tag.Equals("a", StringComparison.Ordinal) || tag.Equals("link", StringComparison.Ordinal))
                attrName = "href";
            else if (tag.Equals("img", StringComparison.Ordinal) || tag.Equals("script", StringComparison.Ordinal))
                attrName = "src";

            if (attrName is null)
                continue;

            if (!doc.TryGetAttribute(id, attrName.AsSpan(), out ReadOnlySpan<char> rawUrlSpan) || rawUrlSpan.IsWhiteSpace())
                continue;

            string rawUrl = rawUrlSpan.Trim().ToString();
            string resolved = ResolveUrl(rawUrl, baseUri);
            string text = tag.Equals("img", StringComparison.Ordinal)
                ? (doc.GetAttribute(id, "alt") ?? string.Empty)
                : doc.GetNormalizedText(id);
            string? rel = doc.GetAttribute(id, "rel");

            links.Add(new ExtractedLink(resolved, text, tag.ToString(), attrName, rel));
        }

        return links;
    }

    /// <summary>
    /// Extracts page title, meta description, canonical URL, OpenGraph tags, Twitter cards, and JSON-LD blocks.
    /// </summary>
    public static PageMetadata ExtractMetadata(CompactHtmlDocument doc, Uri? baseUri = null)
    {
        ArgumentNullException.ThrowIfNull(doc);

        string? title = null;
        string? description = null;
        string? canonical = null;
        var og = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var twitter = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var jsonLd = new List<string>();

        for (int id = 1; id < doc.NodeCount; id++)
        {
            if (doc.GetKind(id) != CompactNodeKind.Element)
                continue;

            ReadOnlySpan<char> tag = doc.GetTagName(id);
            if (title is null && tag.Equals("title", StringComparison.Ordinal))
            {
                title = doc.GetNormalizedText(id);
            }
            else if (tag.Equals("meta", StringComparison.Ordinal))
            {
                string? content = doc.GetAttribute(id, "content");
                if (content is null)
                    continue;

                if (doc.TryGetAttribute(id, "property", out ReadOnlySpan<char> prop))
                {
                    if (prop.StartsWith("og:", StringComparison.OrdinalIgnoreCase))
                        og[prop.ToString()] = content;
                }
                if (doc.TryGetAttribute(id, "name", out ReadOnlySpan<char> name))
                {
                    if (name.Equals("description", StringComparison.OrdinalIgnoreCase))
                        description ??= content;
                    else if (name.StartsWith("twitter:", StringComparison.OrdinalIgnoreCase))
                        twitter[name.ToString()] = content;
                    else if (name.StartsWith("og:", StringComparison.OrdinalIgnoreCase))
                        og[name.ToString()] = content;
                }
            }
            else if (tag.Equals("link", StringComparison.Ordinal))
            {
                if (doc.TryGetAttribute(id, "rel", out ReadOnlySpan<char> rel)
                    && rel.Equals("canonical", StringComparison.OrdinalIgnoreCase)
                    && doc.TryGetAttribute(id, "href", out ReadOnlySpan<char> href))
                {
                    canonical = ResolveUrl(href.Trim().ToString(), baseUri);
                }
            }
            else if (tag.Equals("script", StringComparison.Ordinal))
            {
                if (doc.TryGetAttribute(id, "type", out ReadOnlySpan<char> type)
                    && type.Trim().Equals("application/ld+json", StringComparison.OrdinalIgnoreCase))
                {
                    string payload = doc.GetInnerText(id).Trim();
                    if (!string.IsNullOrEmpty(payload) && IsValidJson(payload))
                    {
                        jsonLd.Add(payload);
                    }
                }
            }
        }

        return new PageMetadata
        {
            Title = title,
            Description = description,
            CanonicalUrl = canonical,
            OpenGraph = og,
            Twitter = twitter,
            JsonLd = jsonLd
        };
    }

    /// <summary>
    /// Evaluates a declarative <see cref="ScrapeSchema"/> over <paramref name="doc"/>.
    /// </summary>
    public static SchemaExtractionResult ExtractSchema(CompactHtmlDocument doc, ScrapeSchema schema)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(schema);

        var records = new List<IReadOnlyDictionary<string, string>>();
        if (string.IsNullOrWhiteSpace(schema.ItemSelector))
        {
            records.Add(ExtractRecord(doc, rootNodeId: 0, schema.Fields));
        }
        else
        {
            IReadOnlyList<CompactHtmlNode> items = doc.QuerySelectorAll(schema.ItemSelector);
            foreach (CompactHtmlNode item in items)
            {
                records.Add(ExtractRecord(doc, item.NodeId, schema.Fields));
            }
        }
        return new SchemaExtractionResult(records);
    }

    private static Dictionary<string, string> ExtractRecord(
        CompactHtmlDocument doc,
        int rootNodeId,
        IReadOnlyList<ScrapeSchemaField> fields)
    {
        var rec = new Dictionary<string, string>(fields.Count, StringComparer.Ordinal);
        foreach (ScrapeSchemaField field in fields)
        {
            if (string.IsNullOrWhiteSpace(field.Name) || string.IsNullOrWhiteSpace(field.Selector))
                continue;

            if (field.Multiple)
            {
                IReadOnlyList<CompactHtmlNode> nodes = doc.QuerySelectorAll(rootNodeId, field.Selector);
                if (nodes.Count == 0)
                {
                    rec[field.Name] = string.Empty;
                    continue;
                }
                var parts = new string[nodes.Count];
                for (int i = 0; i < nodes.Count; i++)
                    parts[i] = ReadNodeValue(doc, nodes[i].NodeId, field);
                rec[field.Name] = string.Join(" | ", parts);
            }
            else
            {
                CompactHtmlNode? node = doc.QuerySelector(rootNodeId, field.Selector);
                rec[field.Name] = node.HasValue
                    ? ReadNodeValue(doc, node.Value.NodeId, field)
                    : string.Empty;
            }
        }
        return rec;
    }

    private static string ReadNodeValue(CompactHtmlDocument doc, int nodeId, ScrapeSchemaField field)
    {
        if (string.IsNullOrEmpty(field.Attribute))
        {
            return field.NormalizeWhitespace ? doc.GetNormalizedText(nodeId) : doc.GetInnerText(nodeId);
        }
        if (field.Attribute.Equals("@html", StringComparison.OrdinalIgnoreCase))
            return doc.GetInnerHtml(nodeId);
        if (field.Attribute.Equals("@outerhtml", StringComparison.OrdinalIgnoreCase))
            return doc.GetOuterHtml(nodeId);

        string val = doc.GetAttribute(nodeId, field.Attribute) ?? string.Empty;
        return field.NormalizeWhitespace ? val.Trim() : val;
    }

    /// <summary>
    /// Scores DOM blocks and extracts the primary readable content with boilerplate stripping and sanitization.
    /// </summary>
    public static ExtractedContent ExtractMainContent(
        CompactHtmlDocument doc,
        ReadabilityOptions? options = null,
        Uri? baseUri = null) =>
        ContentExtractor.ExtractMainContent(doc, options, baseUri);

    /// <summary>
    /// Converts <paramref name="doc"/> into clean RAG-ready Markdown.
    /// </summary>
    public static string ToMarkdown(CompactHtmlDocument doc, MarkdownOptions? options = null) =>
        HtmlToMarkdownConverter.Convert(doc, options);

    internal static string ResolveUrl(string rawUrl, Uri? baseUri)
    {
        if (baseUri is null || string.IsNullOrWhiteSpace(rawUrl))
            return rawUrl;

        if (rawUrl.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
            rawUrl.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
            rawUrl.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            rawUrl.StartsWith('#'))
        {
            return rawUrl;
        }

        return Uri.TryCreate(baseUri, rawUrl, out Uri? abs) ? abs.AbsoluteUri : rawUrl;
    }

    private static bool IsValidJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
