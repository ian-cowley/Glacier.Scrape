using System.Text;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;
using Glacier.Scrape.Html;
using Glacier.Scrape.Samples;
using Glacier.Scrape.Selectors;

namespace Glacier.Scrape.Benchmarks;

[MemoryDiagnoser]
public class ScrapeBenchmarks
{
    private byte[] _utf8Html = null!;
    private string _html = null!;
    private CompactHtmlDocument _doc = null!;
    private CompiledCssSelector _selector = null!;
    private CompactHtmlDocument _tableDoc = null!;

    [GlobalSetup]
    public void Setup()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 16; i++)
            sb.Append(SampleHtmlCatalog.Pages[0].Html);

        _html = sb.ToString();
        _utf8Html = Encoding.UTF8.GetBytes(_html);
        _doc = CompactHtmlDocument.Parse(_utf8Html);
        _selector = CssSelectorEngine.Compile("article.product-card[data-in-stock=\"true\"] .price");
        _tableDoc = CompactHtmlDocument.Parse(SampleHtmlCatalog.Pages[1].Html);
    }

    [Benchmark]
    public int TokenizeUtf8_ZeroAlloc()
    {
        int count = 0;
        var tok = new HtmlSpanTokenizer(_utf8Html);
        while (tok.Read())
        {
            count++;
            foreach (var _ in tok.EnumerateAttributes()) { }
        }
        return count;
    }

    [Benchmark]
    public int ParseCompactDom()
    {
        return CompactHtmlDocument.Parse(_utf8Html).ElementCount;
    }

    [Benchmark]
    public int QueryCompiledCssSelector()
    {
        return _selector.MatchAllIds(_doc).Length;
    }

    [Benchmark]
    public string ExtractTableToCsv()
    {
        var tables = StructuredExtractor.ExtractTables(_tableDoc);
        return tables[0].ToCsv();
    }
}

public static class Program
{
    public static void Main(string[] args)
    {
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
    }
}
