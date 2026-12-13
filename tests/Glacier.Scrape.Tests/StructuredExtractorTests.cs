using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;
using Glacier.Scrape.Samples;
using Xunit;

namespace Glacier.Scrape.Tests;

public sealed class StructuredExtractorTests
{
    [Fact]
    public void ExtractTables_HandlesTheadColspanRowspan_AndExportsCsvJsonJsonl()
    {
        const string html = """
            <table>
              <thead>
                <tr><th>Quarter</th><th colspan="2">Metrics</th></tr>
              </thead>
              <tbody>
                <tr><td rowspan="2">Q1</td><td>Revenue</td><td>$1,200</td></tr>
                <tr><td>Margin</td><td>42%</td></tr>
              </tbody>
            </table>
            """;

        var doc = CompactHtmlDocument.Parse(html);
        IReadOnlyList<ExtractedTable> tables = StructuredExtractor.ExtractTables(doc);

        Assert.Single(tables);
        ExtractedTable t = tables[0];
        Assert.Equal(3, t.Headers.Count);
        Assert.Equal("Quarter", t.Headers[0]);
        Assert.Equal(2, t.Rows.Count);
        Assert.Equal("Q1", t.Rows[1][0]);
        Assert.Equal("Margin", t.Rows[1][1]);
        Assert.Equal(["Revenue", "Margin"], t.Columns["Metrics"]);

        string csv = t.ToCsv();
        Assert.Contains("\"$1,200\"", csv);

        string json = t.ToJson();
        Assert.Contains("\"Quarter\": \"Q1\"", json);

        string compactJson = t.ToJson(indented: false);
        Assert.DoesNotContain("\n", compactJson);

        string jsonl = t.ToJsonLines();
        Assert.Equal(2, jsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public void ExtractTables_HandlesEmptyHeaderlessDuplicateHeadersAndTfoot()
    {
        const string html = """
            <table id="empty"></table>
            <table id="nohead">
              <tr><td>A</td><td>"quoted", val</td></tr>
              <tfoot><tr><td>Total</td><td>100</td></tr></tfoot>
            </table>
            <table id="dup">
              <tr><th>Name</th><th>Name</th><th></th></tr>
              <tr><td>X</td><td>Y</td><td>Z</td></tr>
            </table>
            """;

        var doc = CompactHtmlDocument.Parse(html);
        IReadOnlyList<ExtractedTable> tables = StructuredExtractor.ExtractTables(doc);
        Assert.Equal(3, tables.Count);

        Assert.Empty(tables[0].Rows);
        Assert.Equal(string.Empty, tables[0].ToJsonLines());

        Assert.Equal(["col_0", "col_1"], tables[1].Headers);
        Assert.Contains("\"\"\"quoted\"\", val\"", tables[1].ToCsv());

        Assert.Equal(["Name", "Name_2", "col_2"], tables[2].Headers);
    }

    [Fact]
    public void ExtractLinksAndMetadata_ResolvesUrlsOpenGraphAndJsonLd()
    {
        var doc = CompactHtmlDocument.Parse(SampleHtmlCatalog.Pages[0].Html);
        var baseUri = new Uri("https://shop.glaciersoftware.dev/catalog");

        IReadOnlyList<ExtractedLink> links = StructuredExtractor.ExtractLinks(doc, baseUri);
        Assert.Contains(links, l => l.Url == "https://shop.glaciersoftware.dev/p/ice-axe-pro" && l.Text == "Glacier Ice Axe Pro");

        PageMetadata meta = StructuredExtractor.ExtractMetadata(doc, baseUri);
        Assert.Equal("Nordic Gear Store \u2014 Winter Catalog", meta.Title);
        Assert.Equal("https://shop.glaciersoftware.dev/catalog", meta.CanonicalUrl);
        Assert.Equal("Nordic Gear Store", meta.OpenGraph["og:title"]);
        Assert.Single(meta.JsonLd);
        Assert.Contains("ItemList", meta.JsonLd[0]);

        // Edge links & invalid JSON-LD
        const string edgeHtml = """
            <html><head>
              <meta name="twitter:site" content="@glacier">
              <meta name="og:locale" content="en_US">
              <script type="application/ld+json">{invalid-json</script>
            </head><body>
              <a href="">Empty</a>
              <a href="mailto:test@example.com">Mail</a>
              <a href="javascript:void(0)">JS</a>
              <a href="#sec">Hash</a>
              <img src="/a.png" alt="Pic">
            </body></html>
            """;
        var edgeDoc = CompactHtmlDocument.Parse(edgeHtml);
        IReadOnlyList<ExtractedLink> edgeLinks = StructuredExtractor.ExtractLinks(edgeDoc, baseUri);
        Assert.Contains(edgeLinks, l => l.Url == "mailto:test@example.com");
        Assert.Contains(edgeLinks, l => l.Url == "https://shop.glaciersoftware.dev/a.png" && l.Text == "Pic");
        PageMetadata edgeMeta = StructuredExtractor.ExtractMetadata(edgeDoc, baseUri);
        Assert.Equal("@glacier", edgeMeta.Twitter["twitter:site"]);
        Assert.Equal("en_US", edgeMeta.OpenGraph["og:locale"]);
        Assert.Empty(edgeMeta.JsonLd);
    }

    [Fact]
    public void ExtractSchema_ExtractsRepeatingCardsSingleRecordHtmlAndMultiple()
    {
        var doc = CompactHtmlDocument.Parse(SampleHtmlCatalog.Pages[0].Html);
        var schema = new ScrapeSchema(
            itemSelector: "article.product-card",
            new ScrapeSchemaField("sku", "h2 a", attribute: "href"),
            new ScrapeSchemaField("title", ".title"),
            new ScrapeSchemaField("price", ".price"),
            new ScrapeSchemaField("html", ".title", attribute: "@html"),
            new ScrapeSchemaField("outer", ".price", attribute: "@outerhtml"));

        SchemaExtractionResult res = StructuredExtractor.ExtractSchema(doc, schema);
        Assert.Equal(4, res.Records.Count);
        Assert.Equal("Glacier Ice Axe Pro", res.Records[0]["title"]);
        Assert.Equal("$249.00", res.Records[0]["price"]);
        Assert.Equal("/p/ice-axe-pro", res.Records[0]["sku"]);
        Assert.Contains("<a href", res.Records[0]["html"]);
        Assert.Contains("<p class=\"price\"", res.Records[0]["outer"]);
        Assert.Contains("sku,title,price", res.ToCsv());
        Assert.Contains("\"Glacier Ice Axe Pro\"", res.ToJson());
        Assert.Equal(4, res.ToJsonLines().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);

        // Single-record schema with Multiple=true and empty-match guard
        var docSchema = new ScrapeSchema(
            itemSelector: null,
            new ScrapeSchemaField("allPrices", ".price", multiple: true, normalizeWhitespace: false),
            new ScrapeSchemaField("missingMulti", ".does-not-exist", multiple: true),
            new ScrapeSchemaField("missingSingle", ".does-not-exist"));
        SchemaExtractionResult single = StructuredExtractor.ExtractSchema(doc, docSchema);
        Assert.Single(single.Records);
        Assert.Contains(" | ", single.Records[0]["allPrices"]);
        Assert.Equal(string.Empty, single.Records[0]["missingMulti"]);
        Assert.Equal(string.Empty, single.Records[0]["missingSingle"]);

        var emptyResult = new SchemaExtractionResult(Array.Empty<IReadOnlyDictionary<string, string>>());
        Assert.Equal(string.Empty, emptyResult.ToCsv());
        Assert.Equal(string.Empty, emptyResult.ToJsonLines());

        var noTableDoc = CompactHtmlDocument.Parse("<html><head><title>A</title><title>B</title></head><body><a href=\"data:text/plain,hi\">D</a></body></html>");
        Assert.Empty(StructuredExtractor.ExtractTables(noTableDoc));
        Assert.Equal("A", StructuredExtractor.ExtractMetadata(noTableDoc).Title);
        Assert.Single(StructuredExtractor.ExtractLinks(noTableDoc, new Uri("https://example.com")));
    }
}
