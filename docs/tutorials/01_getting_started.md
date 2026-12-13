# Tutorial 01: Getting Started with Glacier.Scrape

This tutorial builds your first HTML5 parser, CSS selector query, and CSV table extractor in under ten minutes.

---

## Step 1: Build the Solution

1. Open a terminal in the repository root.
2. Run the Release build command:

```bash
dotnet build Glacier.Scrape/Glacier.Scrape.slnx -c Release
```

3. Run the automated test suite to confirm a clean environment:

```bash
dotnet test Glacier.Scrape/Glacier.Scrape.slnx -c Release
```

---

## Step 2: Parse HTML and Query Elements

1. Add a project reference to `Glacier.Scrape.csproj` in your console application.
2. Call `CompactHtmlDocument.Parse` on an HTML string or UTF-8 byte span.
3. Pass a CSS selector to `QuerySelectorAll`.

```csharp
using Glacier.Scrape.Dom;

string html = """
<ul class="catalog">
  <li data-sku="A1">Ice Axe - $249.00</li>
  <li data-sku="A2" class="sold-out">Thermal Shell - $310.00</li>
</ul>
""";

CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
var available = doc.QuerySelectorAll("ul.catalog > li:not(.sold-out)");

foreach (CompactHtmlNode item in available)
{
    Console.WriteLine($"{item.GetAttribute("data-sku")}: {item.Text}");
}
```

---

## Step 3: Extract a Table to CSV

1. Call `StructuredExtractor.ExtractTables(doc)` on a document containing `<table>` markup.
2. Call `ToCsv()` or `ToJsonLines()` on the first `ExtractedTable`.

```csharp
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;
using Glacier.Scrape.Samples;

CompactHtmlDocument doc = CompactHtmlDocument.Parse(SampleHtmlCatalog.Pages[1].Html);
IReadOnlyList<ExtractedTable> tables = StructuredExtractor.ExtractTables(doc);

Console.WriteLine(tables[0].ToCsv());
```

---

## Next Steps

- Run `glacier-scrape select sample:ecommerce ".product-card .price" --json` to query from the terminal.
- Launch `Glacier.Scrape.App` to inspect DOM nodes and test selectors interactively.
