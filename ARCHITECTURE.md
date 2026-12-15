# Architecture Specification: Glacier.Scrape
**DMC:** DMC-GLACIER-SCRAPE-040-001  
**Standard:** Arc42 Version 8.2  

---

## 1. Introduction and Goals

`Glacier.Scrape` (`v2.0.0`) delivers a zero-dependency .NET 10 HTML5 parsing, CSS querying, readability/Markdown extraction, sitemap/feed discovery, resumable polite crawling, and managed Chrome DevTools Protocol rendering stack. The engine eliminates BeautifulSoup/Scrapy runtime overhead for static HTML while providing an optional `ClientWebSocket` CDP path for JavaScript-rendered SPAs.

### Quality Goals

| Priority | Quality Goal | Architectural Mechanism | Target Metric |
| :--- | :--- | :--- | :--- |
| **Q1** | Zero-Allocation Tokenization | `ref struct` tokenizers over `ReadOnlySpan<T>` + `SearchValues<T>` | `0 B` steady-state heap allocation |
| **Q2** | Native AOT & Zero External Bloat | Core library targets `IsAotCompatible=true` with zero NuGet packages | Zero trimming/AOT warnings |
| **Q3** | Deterministic Polite Crawling | RFC 9309 parser, per-host token bucket, `HttpMessageHandler` injection | Bounded host rate and reproducible tests |
| **Q4** | Interactive Developer Ergonomics | `glacier-scrape` CLI and Photino.Blazor `Glacier Scrape Inspector` | Sub-millisecond live selector feedback |

### Stakeholder Matrix

| Role | Concern | Expectation |
| :--- | :--- | :--- |
| **Data & ML Engineers** | Fast table, metadata, and card extraction | One-line CSV, JSON, and JSONL output |
| **Systems Developers** | GC pressure in high-throughput ingestion pipelines | Zero heap allocation on span scans |
| **Site Operators** | Ethical crawl compliance | Strict `robots.txt` rules and `Crawl-delay` enforcement |

---

## 2. Architecture Constraints

- **Runtime & Language:** C# on `.NET 10.0`, `Nullable=enable`, `AllowUnsafeBlocks=true`, `TreatWarningsAsErrors=true`.
- **Zero External Dependencies (Core & CLI):** `Glacier.Scrape` and `Glacier.Scrape.Cli` reference only the .NET 10 BCL (`ClientWebSocket`, `XmlReader`, `GZipStream`, source-generated `System.Text.Json`).
- **Native AOT Compatibility:** Core and CLI libraries declare `IsAotCompatible=true`, `EnableTrimAnalyzer=true`, and `EnableAotAnalyzer=true` with zero `System.Reflection` in `src/`.
- **UI Brand & Security Constraints:** `Glacier.Scrape.App` enforces Matte Obsidian (`#0f1014`) and Glacial Cyan (`#06b6d4`) tokens, light/dark themes, and zero JS `eval`.
- **Platform Targets:** Windows 11 x64, Linux Ubuntu 24.04 x64, and macOS Apple Silicon ARM64.

---

## 3. Context and Scope

### Business Context

`Glacier.Scrape` serves terminal automation scripts, .NET ingestion services, interactive `Glacier.Notebook` cells, and desktop analysts via `Glacier Scrape Inspector`.

### Technical Context

- **Inputs:** UTF-8 byte spans, UTF-16 character spans, local HTML files, HTTP/HTTPS streams, and `robots.txt` policies.
- **Outputs:** Arena DOM trees, matched element collections, RFC 4180 CSV, JSON, JSONL, and structured `CrawlReport` logs.

### Level 1 Context Diagram

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {
  'background': '#0f1014',
  'primaryColor': '#181a20',
  'primaryTextColor': '#e5e7eb',
  'primaryBorderColor': '#06b6d4',
  'lineColor': '#8b93a3',
  'secondaryColor': '#131419',
  'tertiaryColor': '#1e2028',
  'fontFamily': 'Inter, Segoe UI, sans-serif'
}}}%%
flowchart TD
    User["Developer / Analyst"] -->|Runs Queries| CLI["glacier-scrape CLI"]
    User -->|Inspects DOM| UI["Glacier Scrape Inspector\n(Photino.Blazor)"]
    Host["DotNet Service / Notebook"] -->|Calls API| Core["Glacier.Scrape Core\n(Tokenizer, DOM, CSS, Crawler)"]
    CLI --> Core
    UI --> Core
    Core -->|HTTP / robots.txt| Web["Web Servers / Mock Handlers"]
```

---

## 4. Solution Strategy

1. **Streaming Tokenizer Before Tree Construction:** `HtmlSpanTokenizer` and `HtmlCharSpanTokenizer` separate lexical scanning from DOM allocation so raw scans allocate zero heap bytes.
2. **Structure-of-Arrays (SoA) Arena DOM:** `CompactHtmlDocument` packs node relationships into parallel `int[]` arrays and a single `char[]` arena instead of heap-allocating node objects and attribute dictionaries.
3. **Right-to-Left CSS Evaluation:** `CssSelectorEngine` compiles selectors into flat branch arrays and evaluates combinators from rightmost target node toward ancestors and prior siblings.
4. **Channel-Backed Polite Frontier:** `PoliteCrawler` coordinates bounded worker tasks over an unbounded `Channel<T>` with per-host `SemaphoreSlim` timing gates.

---

## 5. Building Block View

### Level 2 Container Diagram

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {
  'background': '#0f1014',
  'primaryColor': '#181a20',
  'primaryTextColor': '#e5e7eb',
  'primaryBorderColor': '#06b6d4',
  'lineColor': '#8b93a3',
  'secondaryColor': '#131419',
  'tertiaryColor': '#1e2028',
  'fontFamily': 'Inter, Segoe UI, sans-serif'
}}}%%
flowchart TD
    subgraph Suite["Glacier.Scrape Suite (Level 2 Container)"]
        CoreLib["Glacier.Scrape\n(Core Engine Library)"]
        CliBin["Glacier.Scrape.Cli\n(Native AOT CLI)"]
        AppBin["Glacier.Scrape.App\n(Photino.Blazor Desktop UI)"]
        TestSuite["Glacier.Scrape.Tests\n(xUnit + bunit)"]
        BenchSuite["Glacier.Scrape.Benchmarks\n(BenchmarkDotNet)"]
    end

    CliBin --> CoreLib
    AppBin --> CoreLib
    TestSuite --> CoreLib
    TestSuite --> CliBin
    TestSuite --> AppBin
    BenchSuite --> CoreLib
```

### Level 3 Component Diagram

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {
  'background': '#0f1014',
  'primaryColor': '#181a20',
  'primaryTextColor': '#e5e7eb',
  'primaryBorderColor': '#06b6d4',
  'lineColor': '#8b93a3',
  'secondaryColor': '#131419',
  'tertiaryColor': '#1e2028',
  'fontFamily': 'Inter, Segoe UI, sans-serif'
}}}%%
flowchart LR
    Tok["HtmlSpanTokenizer\n(SIMD SearchValues)"] --> Dom["CompactHtmlDocument\n(SoA Arena DOM)"]
    Ent["HtmlEntityDecoder\n(Zero-Alloc Span Decode)"] --> Dom
    Dom --> Css["CssSelectorEngine\n(Compiled Right-to-Left Matcher)"]
    Dom --> Css["CssSelectorEngine\n(Compiled Right-to-Left Matcher)"]
    Css --> Ext["StructuredExtractor & ContentExtractor\n(Tables, Readability, Markdown, Schemas)"]
    Rob["RobotsTxtParser & Sitemap/Feed"] --> Crawl["PoliteCrawler\n(ICrawlFrontier + Conditional HTTP)"]
    Cdp["CdpPageRenderer\n(Managed ClientWebSocket)"] --> Crawl
    Ext --> Crawl
    Dom --> Crawl
```

### Level 4 Memory Layout Diagram

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {
  'background': '#0f1014',
  'primaryColor': '#181a20',
  'primaryTextColor': '#e5e7eb',
  'primaryBorderColor': '#06b6d4',
  'lineColor': '#8b93a3',
  'secondaryColor': '#131419',
  'tertiaryColor': '#1e2028',
  'fontFamily': 'Inter, Segoe UI, sans-serif'
}}}%%
classDiagram
    direction TB
    class CompactAttributeSlice {
        +int NameStart   : 4 Bytes (Offset 0)
        +int NameLength  : 4 Bytes (Offset 4)
        +int ValueStart  : 4 Bytes (Offset 8)
        +int ValueLength : 4 Bytes (Offset 12)
        +bool HasValue   : 1 Byte  (Offset 16)
        -- Stride: 20 Bytes in Flat Attribute Arena --
    }
```

> **Visual Metaphor:** The SoA arena operates like a library card catalog stored in contiguous spreadsheets instead of individual paper envelopes per word. Every element sits at an integer row index, and its tag and attributes point directly into one shared character buffer.
>
> **Scientific Citations:**
> 1. WhatWG. (2026). *HTML Living Standard — Tokenization State Machine.* [https://html.spec.whatwg.org/multipage/parsing.html#tokenization](https://html.spec.whatwg.org/multipage/parsing.html#tokenization)
> 2. IETF RFC 9309. (2022). *Robots Exclusion Protocol.* [https://www.rfc-editor.org/rfc/rfc9309](https://www.rfc-editor.org/rfc/rfc9309)

---

## 6. Runtime View

### Hot-Path Parse and Selector Query Sequence

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {
  'background': '#0f1014',
  'primaryColor': '#181a20',
  'primaryTextColor': '#e5e7eb',
  'primaryBorderColor': '#06b6d4',
  'lineColor': '#8b93a3',
  'secondaryColor': '#131419',
  'tertiaryColor': '#1e2028',
  'fontFamily': 'Inter, Segoe UI, sans-serif'
}}}%%
sequenceDiagram
    participant Caller as Caller / Inspector UI
    participant Tok as HtmlCharSpanTokenizer
    participant Arena as CompactHtmlDocument
    participant Css as CssSelectorEngine

    Caller->>Arena: Parse(html)
    loop Each HTML Token
        Arena->>Tok: Read() via SearchValues
        Tok-->>Arena: StartTag / EndTag / Text slice
        Arena->>Arena: Append SoA indices + char arena
    end
    Caller->>Css: Compile(selector)
    Css-->>Caller: CompiledCssSelector (cached)
    Caller->>Css: MatchAll(doc)
    Css-->>Caller: Document-ordered CompactHtmlNode list
```

### Concurrency and Fault Handling

- **Per-Host Throttling:** `PoliteCrawler` maps each host authority to a `HostThrottleState` holding a `SemaphoreSlim(1, 1)` and monotonic `Stopwatch` timestamp.
- **Transient Retry:** HTTP `429`, `500`, `502`, `503`, `504`, and socket exceptions trigger exponential backoff up to `CrawlerOptions.MaxRetries`.

---

## 7. Deployment View

| Target | Minimum Hardware | Recommended Hardware | Artifact |
| :--- | :--- | :--- | :--- |
| **Core & Native AOT CLI** | 2-core x64/ARM64 CPU, 128 MB RAM | AVX2 / AVX-512 / ARM Neon CPU | `glacier-scrape` binary |
| **Glacier Scrape Inspector** | WebView2 runtime (Windows) / WebKitGTK (Linux) | 4-core CPU, 512 MB RAM | `Glacier.Scrape.App` executable |

---

## 8. Cross-Cutting Concepts

- **Zero-Allocation Hot Paths:** `HtmlSpanTokenizer` and `HtmlCharSpanTokenizer` are stack-only `ref struct` types using `SearchValues<byte>` and `SearchValues<char>`.
- **SIMD Vectorization:** `IndexOfAny` dispatches to AVX2, AVX-512, or ARM Neon intrinsics inside .NET 10 BCL span search paths.
- **No Reflection Serialization:** Both `StructuredExtractor` and `CliApplication` serialize JSON via `Utf8JsonWriter` and `[JsonSerializable]` contexts.

---

## 9. Architecture Decisions (ADRs)

- **ADR-001: Flat SoA Arena over Object-per-Node DOM.** Storing `int[]` arrays and `CompactAttributeSlice[]` eliminates per-node object headers and per-element `Dictionary<string, string>` allocations.
- **ADR-002: Dual Byte and Char `ref struct` Tokenizers.** Providing both `HtmlSpanTokenizer` (`ReadOnlySpan<byte>`) and `HtmlCharSpanTokenizer` (`ReadOnlySpan<char>`) avoids transcoding overhead on UTF-8 network buffers.
- **ADR-003: Right-to-Left Compiled Selectors.** Evaluating complex selectors from target node toward parent and siblings avoids building intermediate hash sets during tree scans.
- **ADR-004: Zero-Dependency Binary Checkpoints & Managed CDP.** `PersistentCrawlFrontier` uses an explicit `GLSF` binary format (`BinaryWriter`/`BinaryReader`), and `CdpPageRenderer` uses `ClientWebSocket` + `[JsonSerializable]` source generation so Native AOT and single-file trimming remain warning-free.

---

## 10. Quality Requirements

| Quality Metric | Verification Method | Target |
| :--- | :--- | :--- |
| **Tokenizer Heap Allocation** | `GC.GetAllocatedBytesForCurrentThread()` xUnit test | `0 B` steady-state |
| **CSS Selector Coverage** | Automated unit suite across combinators and pseudos | `100%` pass |
| **Polite Crawl Compliance** | Offline `HttpMessageHandler` retry and robots tests | Deterministic pass |
| **UI Component & Theme Integrity** | `bunit` test suite against `GlacierScrapeMain` | `100%` pass |

---

## 11. Risks and Technical Debt

- **Pseudo-Elements (`::before`, `::after`):** The CSS engine rejects styling pseudo-elements because static HTML DOM contains no layout box tree.
- **JavaScript-Rendered SPAs:** Static HTTP parsing skips client-side JavaScript execution unless `CdpPageRenderer` (connecting to an external DevTools endpoint or local Chromium executable) is explicitly configured.

---

## 12. Glossary

| Term | Definition |
| :--- | :--- |
| **Arena** | Contiguous backing array holding decoded characters or attribute slices by integer offset. |
| **DMC** | Data Module Code identifying an engineering specification (`DMC-GLACIER-SCRAPE-040-001`). |
| **Rawtext Element** | HTML element (`script`, `style`, `textarea`, `title`, `xmp`) whose body ignores inner `<` tags until its matching close tag. |
| **SoA** | Structure-of-Arrays memory layout storing each node property in its own contiguous primitive array. |
| **Void Element** | HTML5 element (`br`, `img`, `meta`, `link`, `input`, `hr`) that never takes a closing tag. |
