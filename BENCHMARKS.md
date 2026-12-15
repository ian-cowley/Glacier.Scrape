# Glacier.Scrape Benchmarks

All measurements below come from live `v2.0.0` Release executions on this workstation.

---

## Hardware and Runtime Environment

- **CPU:** AMD Ryzen AI 9 HX 370 w/ Radeon 890M 2.00GHz (12 physical cores, 24 logical threads)
- **Hardware Intrinsics:** AVX-512 (`F+BW+CD+DQ+VL`), AVX2, FMA, SSE4.2 (`VectorSize=256`)
- **OS:** Windows 11 (10.0.26300.10253)
- **Runtime:** `.NET 10.0.16` (`.NET SDK 11.0.101`, X64 RyuJIT x86-64-v4)
- **Benchmark Harness:** `BenchmarkDotNet v0.15.8` (`ShortRun`, `InProcessEmitToolchain`, `MemoryDiagnoser`) and `glacier-scrape bench`

---

## BenchmarkDotNet Summary (16x E-Commerce Catalog, Financial Table, News Readability, 200-URL Sitemap & Bloom)

| Method | Mean | Error | StdDev | Gen0 | Gen1 | Allocated |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| `TokenizeUtf8_ZeroAlloc` | 40,122.88 ns | 493.775 ns | 27.065 ns | - | - | 0 B |
| `ParseCompactDom` | 77,882.32 ns | 13,968.451 ns | 765.658 ns | 40.8936 | 13.5498 | 343,888 B |
| `QueryCompiledCssSelector` | 9,101.34 ns | 10,282.735 ns | 563.631 ns | 0.0916 | - | 864 B |
| `ExtractTableToCsv` | 2,469.40 ns | 2,905.995 ns | 159.287 ns | 1.6365 | 0.0191 | 13,704 B |
| `ExtractMainContent` | 10,076.46 ns | 6,928.135 ns | 379.754 ns | 2.1057 | 0.0153 | 17,736 B |
| `ConvertToMarkdown` | 13,323.97 ns | 3,274.348 ns | 179.478 ns | 3.7842 | 0.0458 | 31,712 B |
| `ParseSitemapXml_200Urls` | 57,117.81 ns | 7,684.979 ns | 421.240 ns | 7.9956 | 0.7935 | 67,192 B |
| `UrlBloomFilterContains` | 63.47 ns | 4.590 ns | 0.252 ns | - | - | 0 B |

---

## CLI Microbenchmark (`glacier-scrape bench --iterations 5000 --size-kb 32`)

| Operation | Latency | Throughput / Scope | Steady-State Allocation |
| :--- | ---: | :--- | ---: |
| `HtmlSpanTokenizer` (UTF-8, 32.1 KB) | 76.59 us/doc | 408.9 MB/s | 0 B total (5,000 docs) |
| `CompactHtmlDocument.Parse` | 0.479 ms/doc | 600 elements | Single SoA arena per doc |
| `CssSelectorEngine.Match` | 53.95 us/query | 45 matched nodes | Compiled right-to-left scan |

---

## Zero-Allocation Steady-State Probes (`GC.GetAllocatedBytesForCurrentThread`)

| Test Probe | Input | Iterations | Delta Bytes |
| :--- | :--- | ---: | ---: |
| `Utf8Tokenizer_And_EntityDecoder_SteadyState_ZeroBytesAllocated` | 4x E-Commerce UTF-8 | 100 | `0 B` |
| `Utf16CharTokenizer_And_EntityDecoder_SteadyState_ZeroBytesAllocated` | Financial Table UTF-16 | 100 | `0 B` |

---

## Reproduce Benchmarks

```bash
# Run the built-in CLI zero-alloc microbenchmark
dotnet run --project src/Glacier.Scrape.Cli -c Release --no-build -p:NuGetAudit=false -- bench --iterations 5000 --size-kb 32

# Run the BenchmarkDotNet suite
dotnet run --project benchmarks/Glacier.Scrape.Benchmarks -c Release -p:NuGetAudit=false -- --filter * --job short --inProcess
```
