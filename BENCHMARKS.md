# Glacier.Scrape Benchmarks

All measurements below come from live executions on this workstation.

---

## Hardware and Runtime Environment

- **CPU:** AMD Ryzen AI 9 HX 370 w/ Radeon 890M 2.00GHz (12 physical cores, 24 logical threads)
- **Hardware Intrinsics:** AVX-512 (`F+BW+CD+DQ+VL`), AVX2, FMA, SSE4.2 (`VectorSize=256`)
- **OS:** Windows 11 (10.0.26300.10253)
- **Runtime:** `.NET 10.0.16` (`.NET SDK 11.0.101`, X64 RyuJIT x86-64-v4)
- **Benchmark Harness:** `BenchmarkDotNet v0.15.8` (`ShortRun`, `InProcessEmitToolchain`, `MemoryDiagnoser`) and `glacier-scrape bench`

---

## BenchmarkDotNet Summary (16x E-Commerce Catalog & Financial Table)

| Method | Mean | Error | StdDev | Gen0 | Gen1 | Allocated |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| `TokenizeUtf8_ZeroAlloc` | 43.862 us | 10.986 us | 0.6022 us | - | - | 0 B |
| `ParseCompactDom` | 80.766 us | 17.577 us | 0.9634 us | 40.8936 | 13.5498 | 343,888 B |
| `QueryCompiledCssSelector` | 9.327 us | 4.599 us | 0.2521 us | 0.0916 | - | 864 B |
| `ExtractTableToCsv` | 3.174 us | 11.609 us | 0.6363 us | 1.6365 | 0.0191 | 13,704 B |

---

## CLI Microbenchmark (`glacier-scrape bench --iterations 5000 --size-kb 32`)

| Operation | Latency | Throughput / Scope | Steady-State Allocation |
| :--- | ---: | :--- | ---: |
| `HtmlSpanTokenizer` (UTF-8, 32.1 KB) | 77.57 us/doc | 403.7 MB/s | 0 B total (5,000 docs) |
| `CompactHtmlDocument.Parse` | 0.505 ms/doc | 600 elements | Single SoA arena per doc |
| `CssSelectorEngine.Match` | 53.10 us/query | 45 matched nodes | Compiled right-to-left scan |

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
dotnet run --project Glacier.Scrape/src/Glacier.Scrape.Cli -c Release --no-build -- bench --iterations 5000 --size-kb 32

# Run the BenchmarkDotNet suite
dotnet run --project Glacier.Scrape/benchmarks/Glacier.Scrape.Benchmarks -c Release --no-build -- --filter * --job short --inProcess
```
