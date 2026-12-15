using System.Text;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using Glacier.Scrape.Crawl;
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
    private CompactHtmlDocument _newsDoc = null!;
    private string _sitemapXml = null!;
    private UrlBloomFilter _bloom = null!;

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
        _newsDoc = CompactHtmlDocument.Parse(SampleHtmlCatalog.Pages[2].Html);

        var sm = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">");
        for (int i = 0; i < 200; i++)
            sm.Append($"<url><loc>https://glaciersoftware.dev/docs/page-{i}</loc><lastmod>2026-12-15</lastmod><priority>0.8</priority></url>");
        sm.Append("</urlset>");
        _sitemapXml = sm.ToString();

        _bloom = new UrlBloomFilter(expectedItems: 100_000, falsePositiveRate: 0.001);
        for (int i = 0; i < 10_000; i++)
            _bloom.Add($"https://glaciersoftware.dev/docs/page-{i}");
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

    [Benchmark]
    public string ExtractMainContent()
    {
        return ContentExtractor.ExtractMainContent(_newsDoc).PlainText;
    }

    [Benchmark]
    public string ConvertToMarkdown()
    {
        return HtmlToMarkdownConverter.Convert(_newsDoc, new MarkdownOptions { UseReadability = true, IncludeYamlFrontmatter = true });
    }

    [Benchmark]
    public int ParseSitemapXml_200Urls()
    {
        return SitemapParser.Parse(_sitemapXml).Urls.Count;
    }

    [Benchmark]
    public bool UrlBloomFilterContains()
    {
        return _bloom.MightContain("https://glaciersoftware.dev/docs/page-512");
    }
}

public static class Program
{
    public static void Main(string[] args)
    {
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
    }
}
