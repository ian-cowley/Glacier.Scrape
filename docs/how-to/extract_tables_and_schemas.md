# How-To: Extract HTML Tables and Declarative Schemas

**Prerequisite:** Add a reference to `Glacier.Scrape` and parse an HTML document with `CompactHtmlDocument.Parse`.

---

## Extract an HTML Table

1. Pass the document and a table CSS selector to `StructuredExtractor.ExtractTables`.
2. Read `Headers`, `Rows`, or columnar `Columns` from each `ExtractedTable`.
3. Export results with `ToCsv()`, `ToJson()`, or `ToJsonLines()`.

```csharp
IReadOnlyList<ExtractedTable> tables = StructuredExtractor.ExtractTables(doc, "table#equities-table");
ExtractedTable table = tables[0];

IReadOnlyList<string> tickers = table.Columns["Ticker"];
string csv = table.ToCsv();
string jsonl = table.ToJsonLines();
```

---

## Extract Repeating Cards with ScrapeSchema

1. Create a `ScrapeSchema` with an `ItemSelector` matching each card container.
2. Add `ScrapeSchemaField` entries mapping output keys to relative CSS selectors.
3. Set `Attribute` to extract an attribute value, or set `@html` for inner HTML.
4. Call `StructuredExtractor.ExtractSchema(doc, schema)`.

```csharp
var schema = new ScrapeSchema(
    itemSelector: "article.product-card",
    new ScrapeSchemaField("title", ".title"),
    new ScrapeSchemaField("price", ".price"),
    new ScrapeSchemaField("href", "h2 a", attribute: "href"));

SchemaExtractionResult result = StructuredExtractor.ExtractSchema(doc, schema);
string json = result.ToJson();
```

> [!NOTE]
> When `ItemSelector` is `null` or empty, `ExtractSchema` evaluates all fields against the document root and emits one record.

---

## Extract Main Content & Convert to RAG-Ready Markdown (`v2.0.0`)

1. Call `ContentExtractor.ExtractMainContent(doc)` (or `StructuredExtractor.ExtractMainContent(doc)`) to score DOM blocks and strip navigation, sidebars, footers, and hidden elements while running `TextSanitizer`.
2. Call `HtmlToMarkdownConverter.ConvertWithMetadata(doc, options)` to produce clean Markdown with headings, fenced code blocks, GFM tables, resolved links, and optional YAML frontmatter.

```csharp
MarkdownDocumentResult md = HtmlToMarkdownConverter.ConvertWithMetadata(doc, new MarkdownOptions
{
    BaseUri = new Uri("https://example.com/article"),
    UseReadability = true,
    IncludeYamlFrontmatter = true
});

Console.WriteLine($"Score: {md.Content?.ReadabilityScore}");
Console.WriteLine(md.Markdown);
```
