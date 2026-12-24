![Glacier.Scrape Banner](assets/banner.jpg)

# Glacier.Scrape

[![NuGet CI](https://github.com/ian-cowley/Glacier.Scrape/actions/workflows/publish-nuget.yml/badge.svg)](https://github.com/ian-cowley/Glacier.Scrape/actions/workflows/publish-nuget.yml)
[![NuGet Version](https://img.shields.io/nuget/v/Glacier.Scrape.svg)](https://www.nuget.org/packages/Glacier.Scrape/)
[![License: MIT](https://img.shields.io/badge/License-MIT-0891b2.svg)](LICENSE)
[![.NET 10+](https://img.shields.io/badge/.NET-10%2B-512bd4.svg)](https://dotnet.microsoft.com/)
[![Native AOT](https://img.shields.io/badge/Native%20AOT-Ready-brightgreen.svg)](https://learn.microsoft.com/dotnet/core/deploying/native-aot/)
[![Website](https://img.shields.io/badge/Website-glaciersoftware.dev-06b6d4.svg)](https://glaciersoftware.dev/)
[![Glacier Ecosystem](https://img.shields.io/badge/Glacier-Ecosystem-0891b2.svg)](https://github.com/ian-cowley/Glacier.Ecosystem)

`Glacier.Scrape` (`v2.0.0`) gives .NET 10+ applications a pure C# HTML5 parser, CSS selector engine, readability/Markdown extractor, sitemap/feed discovery parser, resumable polite crawler, and optional managed Chrome DevTools Protocol renderer—replacing BeautifulSoup, Scrapy, and heavy browser startup overhead for static and RAG extraction workflows while keeping zero external dependencies in core.

`HtmlSpanTokenizer` and `HtmlCharSpanTokenizer` scan UTF-8 and UTF-16 spans using SIMD `SearchValues<T>` with `0 B` steady-state heap allocations, while `CompactHtmlDocument` packs nodes and attributes into flat Structure-of-Arrays (SoA) buffers without per-element dictionary allocations. You also get the `glacier-scrape` Native AOT CLI and the Photino.Blazor desktop workbench (`Glacier Scrape Inspector`).

![Glacier.Scrape Overview](assets/overview.jpg)

## Quick Start

Install from NuGet:

```bash
dotnet add package Glacier.Scrape
```

Parse HTML, run a CSS selector, and export an HTML table to CSV in C#:

```csharp
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;

CompactHtmlDocument doc = CompactHtmlDocument.Parse(html);
var prices = doc.QuerySelectorAll("article.product-card[data-in-stock=\"true\"] .price");

foreach (CompactHtmlNode node in prices)
{
    Console.WriteLine($"{node.TagName}: {node.Text}");
}

IReadOnlyList<ExtractedTable> tables = StructuredExtractor.ExtractTables(doc);
string csv = tables[0].ToCsv();
```

Or run the CLI and desktop Inspector from a local clone:

```bash
dotnet run --project src/Glacier.Scrape.Cli -- select sample:ecommerce ".product-card .price" --json
dotnet run --project src/Glacier.Scrape.Cli -- table sample:financial --format csv
dotnet run --project src/Glacier.Scrape.App
```

## Key Capabilities

| Area | What It Covers | Mechanics |
| :--- | :--- | :--- |
| **HTML5 Tokenizer** | Raw UTF-8 (`ReadOnlySpan<byte>`) and UTF-16 (`ReadOnlySpan<char>`) scanning | `ref struct` tokenizers + `SearchValues<T>` (`0 B` steady-state) |
| **Flat SoA Arena DOM** | `CompactHtmlDocument` node tree and `CompactAttributeSlice` storage | Parallel `int[]` arrays and shared `char[]` arena |
| **CSS Selector Engine** | Tag, `*`, `#id`, `.class`, attribute ops, combinators, `:nth-child`, `:not(...)` | Compiled right-to-left matcher (`CssSelectorEngine`) |
| **Structured Extraction** | Tables (`colspan`/`rowspan`) to CSV/JSON/JSONL, links, OpenGraph, JSON-LD, `ScrapeSchema` | `StructuredExtractor` with zero-reflection `Utf8JsonWriter` |
| **Readability & RAG Markdown** | Main-content scoring, boilerplate stripping, GFM tables, fenced code blocks, YAML frontmatter | `ContentExtractor` + `HtmlToMarkdownConverter` |
| **Text Sanitization & Policy Audit** | Zero-width/bidi Unicode removal and AI/copyright notice detection | `TextSanitizer` with `SearchValues<char>`, `SanitizationFinding` audit trail, and `PreservePolicyNotices = true` default |
| **Discovery & Resumable Crawler** | RFC 9309 `robots.txt`, `sitemap.xml` / RSS / Atom parsers, `ETag`/304 cache, `GLSF` checkpoints, `UrlBloomFilter` | `ICrawlFrontier` + `PersistentCrawlFrontier` + `PoliteCrawler` |
| **Managed CDP SPA Renderer** | Optional JS-rendered SPA fetch via Chrome DevTools Protocol (`ClientWebSocket`) | `CdpPageRenderer` with source-generated JSON (`IPageRenderer`) |
| **Zero-Cloud MCP Server (`ScrapeMcpServer`)** | Stdio JSON-RPC `2024-11-05` server (`glacier-scrape mcp`) with `scrape_markdown`, `map_site`, `select_css`, `extract_tables`, `sanitize_html`, and `ping` | SSRF-guarded via `SsrfGuard`, zero reflection (`Utf8JsonWriter`) |

## Benchmarks

Measured on Windows 11 (`.NET 10.0.16`, AMD Ryzen AI 9 HX 370, AVX-512) via `BenchmarkDotNet v0.15.8` and `glacier-scrape bench`:

| Operation / Benchmark | Mean Latency | Throughput / Scope | Steady-State Alloc |
| :--- | ---: | :--- | ---: |
| `TokenizeUtf8_ZeroAlloc` (BDN, 16x fixture) | `40.123 us` | — | **`0 B`** |
| `ParseCompactDom` (BDN) | `77.882 us` | Single SoA arena per doc | `343,888 B` |
| `QueryCompiledCssSelector` (BDN) | `9.101 us` | Compiled selector scan | `864 B` |
| `ExtractTableToCsv` (BDN) | `2.469 us` | Financial table export | `13,704 B` |
| `ExtractMainContent` (BDN) | `10.076 us` | Readability + sanitization | `17,736 B` |
| `ConvertToMarkdown` (BDN) | `13.324 us` | Readability + frontmatter MD | `31,712 B` |
| `ParseSitemapXml_200Urls` (BDN) | `57.118 us` | Streaming XXE-safe `XmlReader` | `67,192 B` |
| `UrlBloomFilterContains` (BDN) | `63.47 ns` | Double-hashing bit probe | **`0 B`** |
| `HtmlSpanTokenizer` (`glacier-scrape bench`, 32.1 KB) | `76.59 us/doc` | `408.9 MB/s` | **`0 B`** across 5,000 docs |

See [BENCHMARKS.md](BENCHMARKS.md) for full reproduction commands and zero-allocation probe tables.

## Go Deeper

- [Changelog](CHANGELOG.md) — `v2.0.0` release notes and compatibility summary
- [v2.0.0 Upgrade Plan](docs/V2_UPGRADE_PLAN.md) — architectural specification for the `v2.0.0` upgrade
- [Tutorial: Getting Started](docs/tutorials/01_getting_started.md) — build, query HTML, and extract CSV tables in under ten minutes
- [Tutorial: Glacier.Scrape 2.0 Deep Dive](docs/tutorials/02_v2_deep_dive.md) — Readability, Markdown RAG, `PersistentCrawlFrontier`, and `CdpPageRenderer`
- [User Manual](docs/manual.md) — operator guide for core APIs, CLI commands, and `Glacier Scrape Inspector`
- [Usage & Recipes](USAGE.md) — selectors, declarative `ScrapeSchema` records, polite crawling, CLI, and Inspector UI
- [Architecture Blueprint](ARCHITECTURE.md) — Arc42 12-section specification (`DMC-GLACIER-SCRAPE-040-001`)
- [API Reference](docs/reference/api_surface.md), [CLI Arguments](docs/reference/cli_arguments.md), and [Architecture Rationale](docs/explanation/architecture_rationale.md)
- [How-To: Extract Tables](docs/how-to/extract_tables_and_schemas.md) and [How-To: Polite Crawling](docs/how-to/polite_crawling_and_robots.md)

## Part of the Glacier Ecosystem

`Glacier.Scrape` feeds structured HTML tables, cleaned text, and JSONL directly into downstream [Glacier Ecosystem](https://github.com/ian-cowley/Glacier.Ecosystem) pipelines:

- [Glacier.Polaris](https://github.com/ian-cowley/Glacier.Polaris) — load extracted CSV/JSONL into vectorized DataFrames
- [Glacier.Pdf](https://github.com/ian-cowley/Glacier.Pdf) — HTML `@font-face` and PDF text extraction backed by `CompactHtmlDocument` and `TextSanitizer`
- [Glacier.Forge](https://github.com/ian-cowley/Glacier.Forge) — validate and bulk-load scraped JSONL into SQL Server and PostgreSQL
- [Glacier.Vision](https://github.com/ian-cowley/Glacier.Vision) — pair web extraction with classical SIMD image processing
- [Glacier.Notebook](https://github.com/ian-cowley/Glacier.Notebook) — explore scraped datasets interactively in C# and SQL notebook cells

## Credits & Support

Created by **Ian Cowley** — **[Glacier Software](https://glaciersoftware.dev/)** · MIT License ([LICENSE](LICENSE))  
Developed with Antigravity (Google DeepMind) and Claude.

- **Website & Docs:** [glaciersoftware.dev](https://glaciersoftware.dev/)
- **All Repositories:** [github.com/ian-cowley](https://github.com/ian-cowley)
- **GitHub Sponsors:** [github.com/sponsors/ian-cowley](https://github.com/sponsors/ian-cowley)
- **Buy Me a Coffee:** [buymeacoffee.com/glaciersoftware](https://buymeacoffee.com/glaciersoftware)
