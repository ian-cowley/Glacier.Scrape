![Glacier.Scrape Banner](assets/banner.jpg)

# Glacier.Scrape

[![NuGet CI](https://github.com/ian-cowley/Glacier.Scrape/actions/workflows/publish-nuget.yml/badge.svg)](https://github.com/ian-cowley/Glacier.Scrape/actions/workflows/publish-nuget.yml)
[![NuGet Version](https://img.shields.io/nuget/v/Glacier.Scrape.svg)](https://www.nuget.org/packages/Glacier.Scrape/)
[![License: MIT](https://img.shields.io/badge/License-MIT-0891b2.svg)](LICENSE)
[![.NET 10+](https://img.shields.io/badge/.NET-10%2B-512bd4.svg)](https://dotnet.microsoft.com/)
[![Native AOT](https://img.shields.io/badge/Native%20AOT-Ready-brightgreen.svg)](https://learn.microsoft.com/dotnet/core/deploying/native-aot/)

Pure C# .NET 10 zero-allocation HTML5 tokenizer, arena DOM, CSS selector engine, structured extractor, polite crawler, CLI, and Photino.Blazor Inspector.

---

## Key Capabilities

- **Zero-Allocation Streaming Tokenizer:** `HtmlSpanTokenizer` scans `ReadOnlySpan<byte>` and `HtmlCharSpanTokenizer` scans `ReadOnlySpan<char>` using `SearchValues<T>` SIMD instructions. Steady-state tokenization allocates 0 bytes on the managed heap.
- **Flat Arena DOM:** `CompactHtmlDocument` stores nodes and attributes in Structure-of-Arrays (SoA) buffers without per-attribute dictionary overhead.
- **Compiled CSS Selector Engine:** `CssSelectorEngine` compiles tag, `*`, `#id`, `.class`, attribute operators (`=`, `^=`, `$=`, `*=`, `~=`, `|=`), combinators (` `, `>`, `+`, `~`), comma unions, `:first-child`, `:last-child`, `:nth-child(an+b)`, `:empty`, and `:not(...)`.
- **Structured Extractor:** `StructuredExtractor` converts HTML tables (with `colspan` and `rowspan`) into columnar rows, CSV, JSON, and JSONL. It extracts links, OpenGraph tags, Twitter cards, JSON-LD blocks, and declarative `ScrapeSchema` records.
- **Polite Crawler & RFC 9309 `robots.txt`:** `PoliteCrawler` runs bounded-concurrency async workers with per-host rate limits, exponential backoff retries, canonical URL deduplication, and `HttpMessageHandler` injection.
- **Native AOT CLI & Inspector Desktop App:** `glacier-scrape` provides terminal automation, while `Glacier.Scrape.App` provides an interactive Photino.Blazor selector playground and crawl simulator.

---

## Quickstart

### 1. Build and Test

```bash
dotnet build Glacier.Scrape/Glacier.Scrape.slnx -c Release
dotnet test Glacier.Scrape/Glacier.Scrape.slnx -c Release
```

### 2. Parse HTML and Run CSS Selectors in C#

```csharp
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;

var doc = CompactHtmlDocument.Parse(html);
var prices = doc.QuerySelectorAll("article.product-card[data-in-stock=\"true\"] .price");

foreach (var node in prices)
{
    Console.WriteLine($"{node.TagName}: {node.Text}");
}

var tables = StructuredExtractor.ExtractTables(doc);
string csv = tables[0].ToCsv();
```

### 3. Run the CLI (`glacier-scrape`)

```bash
dotnet run --project Glacier.Scrape/src/Glacier.Scrape.Cli -- select sample:ecommerce ".product-card .price" --json
dotnet run --project Glacier.Scrape/src/Glacier.Scrape.Cli -- table sample:financial --format csv
dotnet run --project Glacier.Scrape/src/Glacier.Scrape.Cli -- robots sample:ecommerce --test-path /cart
```

### 4. Launch Glacier Scrape Inspector

```bash
dotnet run --project Glacier.Scrape/src/Glacier.Scrape.App
```

---

## Documentation Map

- [ARCHITECTURE.md](ARCHITECTURE.md) — Arc42 12-section system blueprint (`DMC-GLACIER-SCRAPE-040-001`)
- [USAGE.md](USAGE.md) — Task-oriented recipes for selectors, schemas, CLI, and crawling
- [BENCHMARKS.md](BENCHMARKS.md) — Measured BenchmarkDotNet latency, throughput, and allocation telemetry
- [docs/tutorials/01_getting_started.md](docs/tutorials/01_getting_started.md) — Step-by-step beginner tutorial
- [docs/reference/api_surface.md](docs/reference/api_surface.md) — Public API catalog
- [docs/explanation/architecture_rationale.md](docs/explanation/architecture_rationale.md) — Design rationale and trade-offs
