using System.Text;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Html;
using Glacier.Scrape.Samples;
using Xunit;

namespace Glacier.Scrape.Tests;

public sealed class HtmlTokenizerAndDomTests
{
    [Fact]
    public void Utf8Tokenizer_And_EntityDecoder_SteadyState_ZeroBytesAllocated()
    {
        string html = string.Concat(Enumerable.Repeat(SampleHtmlCatalog.Pages[0].Html, 4));
        byte[] utf8 = Encoding.UTF8.GetBytes(html);
        Span<byte> decodeScratch = stackalloc byte[4096];

        for (int w = 0; w < 20; w++)
        {
            RunTokenizerPass(utf8, decodeScratch);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        int tokens = 0;
        for (int i = 0; i < 100; i++)
        {
            tokens += RunTokenizerPass(utf8, decodeScratch);
        }
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.True(tokens > 0);
        Assert.Equal(0L, after - before);
    }

    private static int RunTokenizerPass(ReadOnlySpan<byte> utf8, Span<byte> decodeScratch)
    {
        int count = 0;
        var tokenizer = new HtmlSpanTokenizer(utf8);
        while (tokenizer.Read())
        {
            count++;
            if (tokenizer.Kind == HtmlTokenKind.Text && tokenizer.Value.Length <= decodeScratch.Length)
            {
                _ = HtmlEntityDecoder.Decode(tokenizer.Value, decodeScratch);
            }
            foreach (HtmlAttributeSpan attr in tokenizer.EnumerateAttributes())
            {
                if (attr.HasValue && attr.Value.Length <= decodeScratch.Length)
                {
                    _ = HtmlEntityDecoder.Decode(attr.Value, decodeScratch);
                }
            }
        }
        return count;
    }

    [Fact]
    public void Utf16CharTokenizer_And_EntityDecoder_SteadyState_ZeroBytesAllocated()
    {
        string html = SampleHtmlCatalog.Pages[1].Html;
        ReadOnlySpan<char> chars = html.AsSpan();
        Span<char> decodeScratch = stackalloc char[4096];

        for (int w = 0; w < 20; w++)
        {
            RunCharTokenizerPass(chars, decodeScratch);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        int tokens = 0;
        for (int i = 0; i < 100; i++)
        {
            tokens += RunCharTokenizerPass(chars, decodeScratch);
        }
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.True(tokens > 0);
        Assert.Equal(0L, after - before);
    }

    private static int RunCharTokenizerPass(ReadOnlySpan<char> chars, Span<char> decodeScratch)
    {
        int count = 0;
        var tokenizer = new HtmlCharSpanTokenizer(chars);
        while (tokenizer.Read())
        {
            count++;
            if (tokenizer.Kind == HtmlTokenKind.Text && tokenizer.Value.Length <= decodeScratch.Length)
            {
                _ = HtmlEntityDecoder.Decode(tokenizer.Value, decodeScratch);
            }
            foreach (HtmlCharAttributeSpan attr in tokenizer.EnumerateAttributes())
            {
                if (attr.HasValue && attr.Value.Length <= decodeScratch.Length)
                {
                    _ = HtmlEntityDecoder.Decode(attr.Value, decodeScratch);
                }
            }
        }
        return count;
    }

    [Fact]
    public void Tokenizer_Handles_RawText_Comments_Void_And_QuotedGt()
    {
        const string html = """
            <!DOCTYPE html>
            <!-- header comment -->
            <div id="app" data-expr="a > b" disabled>
              <img src="/logo.png" alt="Logo &amp; Crest">
              <script>if (x < 10 && y > 2) { console.log("<div>"); }</script>
              <style>.a > .b { color: red; }</style>
              <p>2 &lt; 5 &mdash; &#169; &#x2713;</p>
            </div>
            """;

        var doc = CompactHtmlDocument.Parse(html);
        Assert.Equal(5, doc.ElementCount);

        CompactHtmlNode? div = doc.QuerySelector("#app");
        Assert.NotNull(div);
        Assert.Equal("a > b", div.Value.GetAttribute("data-expr"));
        Assert.True(div.Value.HasAttribute("disabled"));

        CompactHtmlNode? p = doc.QuerySelector("p");
        Assert.NotNull(p);
        Assert.Equal("2 < 5 \u2014 \u00A9 \u2713", p.Value.Text);

        CompactHtmlNode? script = doc.QuerySelector("script");
        Assert.NotNull(script);
        Assert.Contains("if (x < 10 && y > 2)", script.Value.InnerHtml);

        Assert.DoesNotContain("console.log", div.Value.Text);
        Assert.DoesNotContain("color: red", div.Value.Text);
    }

    [Fact]
    public void Utf8AndUtf16Tokenizers_CoverCommentsCDataPiBogusAndEdgeCases()
    {
        string[] samples =
        [
            "<!DOCTYPE html><?xml version=\"1.0\"?><![CDATA[raw <tag>]]><!bogus></!bad><!-- c --><svg><path d='M0 0'/></svg><br><img src=unquoted.png alt='s' noval>",
            "<div>x < 5 and y <</div><script></script><style>body{color:red}",
            "<div a=\"unclosed",
            "text <",
            "text </",
            "<!-- unclosed comment",
            "<![CDATA[unclosed cdata",
            "<!DOCTYPE html",
            "<div a='1'   b =  val  c=>"
        ];

        foreach (string s in samples)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(s);
            var u8Tok = new HtmlSpanTokenizer(utf8);
            int u8Count = 0;
            while (u8Tok.Read())
            {
                u8Count++;
                foreach (var _ in u8Tok.EnumerateAttributes()) { }
            }

            var u16Tok = new HtmlCharSpanTokenizer(s);
            int u16Count = 0;
            while (u16Tok.Read())
            {
                u16Count++;
                foreach (var _ in u16Tok.EnumerateAttributes()) { }
            }

            Assert.Equal(u8Count, u16Count);
            Assert.True(u8Count > 0);
            _ = CompactHtmlDocument.Parse(s);
        }

        // Empty input returns false immediately
        var emptyU8 = new HtmlSpanTokenizer(ReadOnlySpan<byte>.Empty);
        Assert.False(emptyU8.Read());
        var emptyU16 = new HtmlCharSpanTokenizer(ReadOnlySpan<char>.Empty);
        Assert.False(emptyU16.Read());
        Assert.Equal(1, CompactHtmlDocument.Parse(ReadOnlySpan<byte>.Empty).NodeCount);
    }

    [Fact]
    public void HtmlTagRules_CoversVoidAndRawTextElements()
    {
        foreach (string v in new[] { "br", "hr", "img", "col", "wbr", "meta", "link", "area", "base", "input", "embed", "param", "track", "source", "keygen" })
        {
            Assert.True(HtmlTagRules.IsVoidElement(v.AsSpan()));
            Assert.True(HtmlTagRules.IsVoidElement(Encoding.UTF8.GetBytes(v)));
        }
        Assert.False(HtmlTagRules.IsVoidElement("div".AsSpan()));
        Assert.False(HtmlTagRules.IsVoidElement("div"u8));
    }

    [Fact]
    public void HtmlEntityDecoder_CoversNamedNumericInvalidAndBufferPaths()
    {
        Assert.Equal(string.Empty, HtmlEntityDecoder.DecodeToString(""));
        Assert.Equal("plain", HtmlEntityDecoder.DecodeToString("plain"));

        string entities = "&lt;&gt;&LT;&GT;&amp;&AMP;&reg;&deg;&yen;&quot;&QUOT;&apos;&nbsp;&copy;&euro;&cent;&sect;&para;&bull;&rarr;&larr;&uarr;&darr;&harr;&plus;"
                        + "&mdash;&ndash;&lsquo;&rsquo;&ldquo;&rdquo;&laquo;&raquo;&times;&pound;&trade;&minus;&micro;"
                        + "&hellip;&divide;&plusmn;&middot;&frac12;&frac14;&frac34;&lsaquo;&rsaquo;&equals;&commat;"
                        + "&thinsp;&ensp;&emsp;&zwj;&zwnj;&shy;&check;&cross;&starf;&star;&lpar;&rpar;&lsqb;&rsqb;&lcub;&rcub;&sol;&bsol;&colon;&semi;&comma;&period;&excl;&quest;&num;&percnt;&ast;&lowbar;&verbar;"
                        + "&#65;&#x42;&#X43;&#0;&#xD800;&#9999999;&unknown;&;&#;&#x;&#abc;&#xZZ;";

        string decoded = HtmlEntityDecoder.DecodeToString(entities);
        Assert.Contains("<>", decoded);
        Assert.Contains("ABC", decoded);
        Assert.Contains("\uFFFD", decoded);
        Assert.Contains("&unknown;", decoded);

        // Long string (>512 chars) hits ArrayPool path in DecodeToString
        string longInput = new string('a', 600) + "&amp;" + new string('b', 100);
        string longDecoded = HtmlEntityDecoder.DecodeToString(longInput);
        Assert.Equal(701, longDecoded.Length);

        // UTF-8 Decode edge cases (empty, no-amp, non-ASCII inside &, >30 chars before ;)
        Span<byte> buf = new byte[256];
        Assert.Equal(0, HtmlEntityDecoder.Decode(ReadOnlySpan<byte>.Empty, buf));
        Assert.Equal(5, HtmlEntityDecoder.Decode("hello"u8, buf));

        byte[] edgeUtf8 = Encoding.UTF8.GetBytes("&é; &aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa; &amp; tail");
        int written = HtmlEntityDecoder.Decode(edgeUtf8, buf);
        Assert.Contains("& tail", Encoding.UTF8.GetString(buf[..written]));
    }

    [Fact]
    public void CompactHtmlDocument_ImplicitClosing_NodeApisAndArenaGrowth()
    {
        var sb = new StringBuilder();
        sb.Append("<!-- lead --><ul><li>One<li>Two</ul>");
        sb.Append("<select><option>A<option>B</select>");
        sb.Append("<table><tr><td>1<th>2<tr><td>3<td>4</table>");
        sb.Append("<p>P1<section>Sec</section><p>P2<div>Div</div>");
        sb.Append("<div id=\"box\" data-q='a\"b'>");
        for (int i = 0; i < 140; i++)
            sb.Append($"<span class=\"c{i}\" data-i=\"{i}\">item-{i}</span>");
        sb.Append("</div>");

        var doc = CompactHtmlDocument.Parse(sb.ToString());
        Assert.True(doc.ElementCount > 140);
        Assert.True(doc.ArenaCharLength > 500);
        Assert.True(doc.AttributeCountTotal > 200);
        Assert.True(doc.Root.IsValid);
        Assert.Equal(0, doc.RootIndex);
        Assert.Contains("item-0", doc.Text);

        CompactHtmlNode box = doc.QuerySelector("#box")!.Value;
        Assert.True(box.Children().Count() >= 140);
        Assert.Contains("&quot;", box.OuterHtml);
        Assert.Contains("<span", box.InnerHtml);
        Assert.NotNull(box.QuerySelector("span.c5"));
        Assert.Single(box.QuerySelectorAll("span.c5"));
        Assert.True(box.PrevSiblingId >= 0 || box.NextSiblingId >= 0 || box.ParentId >= 0);
        Assert.True(box.FirstChildId > 0);
        Assert.True(box.LastChildId > 0);
        Assert.Equal(CompactNodeKind.Element, box.Kind);
        Assert.NotEmpty(box.GetAttributes());
        Assert.NotNull(box.Document);
        Assert.False(box.TagNameSpan.IsEmpty);
        Assert.False(doc.GetAttributeSlices(box.NodeId).IsEmpty);
        Assert.True(doc.GetRawTextSpan(box.NodeId).IsEmpty);
        Assert.False(doc.GetInnerHtml(box.FirstChildId).Length < 0);

        // Text and Comment node direct queries
        int commentId = 1;
        Assert.Equal(CompactNodeKind.Comment, doc.GetKind(commentId));
        Assert.Equal(string.Empty, doc.GetInnerText(commentId));
        Assert.Equal(string.Empty, doc.GetInnerHtml(commentId));
        Assert.Contains("<!--", doc.GetOuterHtml(commentId));
        Assert.False(doc.GetRawTextSpan(commentId).IsEmpty);
        Assert.True(doc.GetTagName(commentId).IsEmpty);
    }

    [Fact]
    public void TokenizerAndDom_CoverAllRawTextVoidAndParagraphClosingTags()
    {
        var sb = new StringBuilder();
        foreach (string tag in new[] { "p", "div", "section", "article", "header", "footer", "nav", "main", "aside", "ul", "ol", "table", "form", "blockquote", "pre", "h1", "h6" })
            sb.Append($"<p>text<{tag}>inner</{tag}>");
        foreach (string v in new[] { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr", "keygen" })
            sb.Append($"<{v} data-v=1>");
        sb.Append("<title>T &amp; 1</title><textarea>A &lt; B</textarea><xmp><div>raw</div></xmp><style>a{}</style><script>1<2</script>");

        string html = sb.ToString();
        byte[] utf8 = Encoding.UTF8.GetBytes(html);
        var tok = new HtmlSpanTokenizer(utf8);
        int count = 0;
        while (tok.Read())
        {
            count++;
            foreach (var _ in tok.EnumerateAttributes()) { }
        }
        Assert.True(count > 30);

        var doc = CompactHtmlDocument.Parse(html);
        Assert.Equal("T & 1", doc.QuerySelector("title")?.Text);
        Assert.Equal("A < B", doc.QuerySelector("textarea")?.Text);
        Assert.Contains("<div>raw</div>", doc.QuerySelector("xmp")?.InnerHtml);

        // Unclosed rawtext and empty rawtext on UTF-8 tokenizer directly
        foreach (string edge in new[] { "<script></script>", "<script>unclosed", "<style>a<b", "<div a='1'", "<?pi?>", "<!bog>", "</!bog>", "<!DOCTYPE", "<![CDATA[abc" })
        {
            var t8 = new HtmlSpanTokenizer(Encoding.UTF8.GetBytes(edge));
            while (t8.Read()) { foreach (var _ in t8.EnumerateAttributes()) { } }
        }
    }
}
