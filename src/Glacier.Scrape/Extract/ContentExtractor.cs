using System.Text;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Html;
using Glacier.Scrape.Sanitization;

namespace Glacier.Scrape.Extract;

/// <summary>
/// Options controlling readability scoring and boilerplate stripping in <see cref="ContentExtractor"/>.
/// </summary>
public sealed class ReadabilityOptions
{
    public bool StripBoilerplate { get; set; } = true;
    public bool PreservePolicyNotices { get; set; } = true;
    public bool RemoveStealthUnicode { get; set; } = true;
    public int MinTextLength { get; set; } = 25;
    public double MaxLinkDensity { get; set; } = 0.55;
}

/// <summary>
/// Extracted primary content, bibliographic metadata, and sanitization audit from an HTML document.
/// </summary>
public sealed class ExtractedContent
{
    public string? Title { get; init; }
    public string? Byline { get; init; }
    public string? PublishedDate { get; init; }
    public string? SiteName { get; init; }
    public string? Language { get; init; }
    public string? Excerpt { get; init; }
    public int MainNodeId { get; init; }
    public double ReadabilityScore { get; init; }
    public string PlainText { get; init; } = string.Empty;
    public string CleanHtml { get; init; } = string.Empty;
    public TextSanitizationResult Sanitization { get; init; } = new(string.Empty, Array.Empty<SanitizationFinding>(), false);
}

/// <summary>
/// Readability-style main-content scoring and boilerplate-stripping extractor over <see cref="CompactHtmlDocument"/>.
/// </summary>
public static class ContentExtractor
{
    private static readonly string[] PositiveHints =
    [
        "article", "content", "main", "post", "entry", "story", "body", "text", "prose", "markdown", "doc-content", "documentation"
    ];

    private static readonly string[] NegativeHints =
    [
        "nav", "navbar", "footer", "sidebar", "aside", "menu", "banner", "advert", "ads", "sponsor",
        "comment", "cookie", "consent", "popup", "modal", "breadcrumb", "social", "share", "promo",
        "newsletter", "related", "toolbar", "pagination", "pager", "widget"
    ];

    /// <summary>
    /// Scores DOM blocks and extracts the primary readable content with optional boilerplate stripping and sanitization.
    /// </summary>
    public static ExtractedContent ExtractMainContent(
        CompactHtmlDocument doc,
        ReadabilityOptions? options = null,
        Uri? baseUri = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        options ??= new ReadabilityOptions();

        PageMetadata meta = StructuredExtractor.ExtractMetadata(doc, baseUri);
        string? language = ExtractLanguage(doc);
        string? siteName = meta.OpenGraph.TryGetValue("og:site_name", out string? ogSite) ? ogSite : null;
        string? byline = ExtractByline(doc);
        string? published = ExtractPublishedDate(doc);

        if (doc.NodeCount <= 1)
        {
            return new ExtractedContent
            {
                Title = meta.Title,
                Byline = byline,
                PublishedDate = published,
                SiteName = siteName,
                Language = language,
                Excerpt = meta.Description,
                MainNodeId = 0,
                ReadabilityScore = 0.0
            };
        }

        int nodeCount = doc.NodeCount;
        var scores = new double[nodeCount];
        var candidateMarked = new bool[nodeCount];

        for (int id = 1; id < nodeCount; id++)
        {
            if (doc.GetKind(id) != CompactNodeKind.Element)
                continue;

            if (IsInsideHardSkipOrBoilerplate(doc, id, options.StripBoilerplate))
                continue;

            ReadOnlySpan<char> tag = doc.GetTagName(id);
            if (!IsScoringBlockTag(tag))
                continue;

            // Compute direct text stats for paragraph-like nodes, or subtree text stats for containers
            (int directChars, int directCommas) = MeasureDirectText(doc, id);
            if (directChars >= options.MinTextLength)
            {
                double pts = 1.0 + directCommas + Math.Min(3.0, directChars / 100.0);
                AddCandidateScore(doc, id, pts, scores, candidateMarked);

                int parent = doc.GetParentId(id);
                if (parent > 0 && IsContainerTag(doc.GetTagName(parent)))
                {
                    AddCandidateScore(doc, parent, pts, scores, candidateMarked);
                    int grandParent = doc.GetParentId(parent);
                    if (grandParent > 0 && IsContainerTag(doc.GetTagName(grandParent)))
                    {
                        AddCandidateScore(doc, grandParent, pts * 0.5, scores, candidateMarked);
                    }
                }
            }
        }

        int bestNodeId = 0;
        double bestScore = double.NegativeInfinity;

        for (int id = 1; id < nodeCount; id++)
        {
            if (!candidateMarked[id])
                continue;

            if (options.StripBoilerplate && IsBoilerplateElement(doc, id))
                continue;

            (int totalChars, int anchorChars) = MeasureSubtreeDensity(doc, id);
            if (totalChars == 0)
                continue;

            double linkDensity = (double)anchorChars / totalChars;
            double adjusted = scores[id];

            if (linkDensity > options.MaxLinkDensity)
                adjusted *= (1.0 - linkDensity) * 0.25;
            else
                adjusted *= 1.0 - Math.Min(0.8, linkDensity * 0.75);

            // Bonus for deep/substantial readable text
            if (totalChars >= 120)
                adjusted += Math.Min(25.0, totalChars / 120.0);

            if (adjusted > bestScore)
            {
                bestScore = adjusted;
                bestNodeId = id;
            }
        }

        if (bestNodeId <= 0)
        {
            bestNodeId = FindFallbackBodyNode(doc);
            bestScore = bestNodeId > 0 ? Math.Max(0.0, scores[bestNodeId]) : 0.0;
        }

        var textSb = new StringBuilder();
        CollectCleanPlainText(doc, bestNodeId, options.StripBoilerplate, isRoot: true, textSb);
        string rawPlainText = NormalizeBlockText(textSb.ToString());

        TextSanitizationResult sanitization = TextSanitizer.Sanitize(
            rawPlainText,
            new TextSanitizationOptions
            {
                RemoveStealthUnicode = options.RemoveStealthUnicode,
                DetectPolicyNotices = true,
                PreservePolicyNotices = options.PreservePolicyNotices
            });

        var htmlSb = new StringBuilder();
        WriteCleanHtml(doc, bestNodeId, options.StripBoilerplate, isRoot: true, htmlSb);

        string? excerpt = meta.Description;
        if (string.IsNullOrWhiteSpace(excerpt) && !string.IsNullOrWhiteSpace(sanitization.SanitizedText))
        {
            int cut = Math.Min(200, sanitization.SanitizedText.Length);
            excerpt = cut < sanitization.SanitizedText.Length
                ? string.Concat(sanitization.SanitizedText.AsSpan(0, cut).TrimEnd(), "...")
                : sanitization.SanitizedText;
        }

        return new ExtractedContent
        {
            Title = meta.Title ?? ExtractFirstHeading(doc, bestNodeId),
            Byline = byline,
            PublishedDate = published,
            SiteName = siteName,
            Language = language,
            Excerpt = excerpt,
            MainNodeId = bestNodeId,
            ReadabilityScore = Math.Round(Math.Max(0.0, bestScore), 2),
            PlainText = sanitization.SanitizedText,
            CleanHtml = htmlSb.ToString(),
            Sanitization = sanitization
        };
    }

    internal static bool IsHardSkipTag(ReadOnlySpan<char> tag) =>
        tag.Equals("script", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("style", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("noscript", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("template", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("svg", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("iframe", StringComparison.OrdinalIgnoreCase);

    internal static bool IsHiddenElement(CompactHtmlDocument doc, int nodeId)
    {
        if (doc.HasAttribute(nodeId, "hidden"))
            return true;

        if (doc.TryGetAttribute(nodeId, "aria-hidden", out ReadOnlySpan<char> ariaHidden) &&
            ariaHidden.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
            return true;

        if (doc.TryGetAttribute(nodeId, "style", out ReadOnlySpan<char> style))
        {
            if (ContainsStyleDecl(style, "display", "none") || ContainsStyleDecl(style, "visibility", "hidden"))
                return true;
        }

        return false;
    }

    internal static bool IsBoilerplateElement(CompactHtmlDocument doc, int nodeId)
    {
        ReadOnlySpan<char> tag = doc.GetTagName(nodeId);
        if (IsHardSkipTag(tag) || IsHiddenElement(doc, nodeId))
            return true;

        if (tag.Equals("nav", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("aside", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("footer", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("form", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Skip <header> only when it contains nav links or sits directly under body without heading article text
        if (tag.Equals("header", StringComparison.OrdinalIgnoreCase) && !HasSubstantialParagraphs(doc, nodeId))
            return true;

        // Check negative class/id hints if not also strongly positive
        int hintScore = ComputeAttributeHintWeight(doc, nodeId);
        return hintScore <= -20;
    }

    private static bool ContainsStyleDecl(ReadOnlySpan<char> style, string prop, string val)
    {
        int idx = style.IndexOf(prop.AsSpan(), StringComparison.OrdinalIgnoreCase);
        while (idx >= 0)
        {
            ReadOnlySpan<char> rest = style[(idx + prop.Length)..].TrimStart();
            if (rest.StartsWith(':'))
            {
                rest = rest[1..].TrimStart();
                if (rest.StartsWith(val.AsSpan(), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            int next = style[(idx + prop.Length)..].IndexOf(prop.AsSpan(), StringComparison.OrdinalIgnoreCase);
            if (next < 0)
                break;
            idx = idx + prop.Length + next;
        }
        return false;
    }

    private static bool IsInsideHardSkipOrBoilerplate(CompactHtmlDocument doc, int nodeId, bool stripBoilerplate)
    {
        int cur = nodeId;
        while (cur > 0)
        {
            ReadOnlySpan<char> tag = doc.GetTagName(cur);
            if (IsHardSkipTag(tag) || IsHiddenElement(doc, cur))
                return true;
            if (stripBoilerplate && cur != nodeId && IsBoilerplateElement(doc, cur))
                return true;
            cur = doc.GetParentId(cur);
        }
        return false;
    }

    private static bool IsScoringBlockTag(ReadOnlySpan<char> tag) =>
        tag.Equals("p", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("article", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("main", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("section", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("div", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("pre", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("blockquote", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("td", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("li", StringComparison.OrdinalIgnoreCase);

    private static bool IsContainerTag(ReadOnlySpan<char> tag) =>
        tag.Equals("article", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("main", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("section", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("div", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("td", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("body", StringComparison.OrdinalIgnoreCase);

    private static void AddCandidateScore(
        CompactHtmlDocument doc,
        int nodeId,
        double delta,
        double[] scores,
        bool[] marked)
    {
        if (!marked[nodeId])
        {
            marked[nodeId] = true;
            scores[nodeId] = GetBaseTagWeight(doc.GetTagName(nodeId)) + ComputeAttributeHintWeight(doc, nodeId);
        }
        scores[nodeId] += delta;
    }

    private static double GetBaseTagWeight(ReadOnlySpan<char> tag)
    {
        if (tag.Equals("article", StringComparison.OrdinalIgnoreCase)) return 16.0;
        if (tag.Equals("main", StringComparison.OrdinalIgnoreCase)) return 14.0;
        if (tag.Equals("section", StringComparison.OrdinalIgnoreCase)) return 5.0;
        if (tag.Equals("div", StringComparison.OrdinalIgnoreCase)) return 3.0;
        if (tag.Equals("blockquote", StringComparison.OrdinalIgnoreCase)) return 3.0;
        if (tag.Equals("pre", StringComparison.OrdinalIgnoreCase)) return 2.0;
        if (tag.Equals("td", StringComparison.OrdinalIgnoreCase)) return 2.0;
        if (tag.Equals("form", StringComparison.OrdinalIgnoreCase)) return -8.0;
        if (tag.Equals("nav", StringComparison.OrdinalIgnoreCase)) return -25.0;
        if (tag.Equals("aside", StringComparison.OrdinalIgnoreCase)) return -20.0;
        if (tag.Equals("footer", StringComparison.OrdinalIgnoreCase)) return -25.0;
        return 0.0;
    }

    private static int ComputeAttributeHintWeight(CompactHtmlDocument doc, int nodeId)
    {
        int weight = 0;
        if (doc.TryGetAttribute(nodeId, "class", out ReadOnlySpan<char> cls) && !cls.IsEmpty)
            weight += ScoreHintString(cls);
        if (doc.TryGetAttribute(nodeId, "id", out ReadOnlySpan<char> idAttr) && !idAttr.IsEmpty)
            weight += ScoreHintString(idAttr);
        if (doc.TryGetAttribute(nodeId, "role", out ReadOnlySpan<char> role))
        {
            if (role.Equals("main", StringComparison.OrdinalIgnoreCase) || role.Equals("article", StringComparison.OrdinalIgnoreCase))
                weight += 15;
            else if (role.Equals("navigation", StringComparison.OrdinalIgnoreCase) ||
                     role.Equals("banner", StringComparison.OrdinalIgnoreCase) ||
                     role.Equals("contentinfo", StringComparison.OrdinalIgnoreCase) ||
                     role.Equals("complementary", StringComparison.OrdinalIgnoreCase))
                weight -= 25;
        }
        return weight;
    }

    private static int ScoreHintString(ReadOnlySpan<char> value)
    {
        int score = 0;
        foreach (string pos in PositiveHints)
        {
            if (ContainsToken(value, pos))
            {
                score += 20;
                break;
            }
        }
        foreach (string neg in NegativeHints)
        {
            if (ContainsToken(value, neg))
            {
                score -= 25;
                break;
            }
        }
        return score;
    }

    private static bool ContainsToken(ReadOnlySpan<char> haystack, string needle)
    {
        int idx = haystack.IndexOf(needle.AsSpan(), StringComparison.OrdinalIgnoreCase);
        while (idx >= 0)
        {
            bool leftOk = idx == 0 || !char.IsLetter(haystack[idx - 1]);
            int end = idx + needle.Length;
            bool rightOk = end >= haystack.Length || !char.IsLetter(haystack[end]);
            if (leftOk && rightOk)
                return true;

            int next = haystack[(idx + 1)..].IndexOf(needle.AsSpan(), StringComparison.OrdinalIgnoreCase);
            if (next < 0) break;
            idx = idx + 1 + next;
        }
        return false;
    }

    private static (int Chars, int Commas) MeasureDirectText(CompactHtmlDocument doc, int nodeId)
    {
        int chars = 0;
        int commas = 0;
        int child = doc.GetFirstChildId(nodeId);
        while (child >= 0)
        {
            CompactNodeKind kind = doc.GetKind(child);
            if (kind == CompactNodeKind.Text)
            {
                ReadOnlySpan<char> text = doc.GetRawTextSpan(child);
                CountNonWsAndCommas(text, ref chars, ref commas);
            }
            else if (kind == CompactNodeKind.Element)
            {
                ReadOnlySpan<char> childTag = doc.GetTagName(child);
                if (IsInlineElement(childTag))
                {
                    MeasureInlineSubtree(doc, child, ref chars, ref commas);
                }
            }
            child = doc.GetNextSiblingId(child);
        }
        return (chars, commas);
    }

    private static void MeasureInlineSubtree(CompactHtmlDocument doc, int nodeId, ref int chars, ref int commas, int depth = 0)
    {
        if (depth > CompactHtmlDocument.MaxTraversalDepth)
            return;
        int child = doc.GetFirstChildId(nodeId);
        while (child >= 0)
        {
            CompactNodeKind kind = doc.GetKind(child);
            if (kind == CompactNodeKind.Text)
            {
                CountNonWsAndCommas(doc.GetRawTextSpan(child), ref chars, ref commas);
            }
            else if (kind == CompactNodeKind.Element && !IsHardSkipTag(doc.GetTagName(child)))
            {
                MeasureInlineSubtree(doc, child, ref chars, ref commas, depth + 1);
            }
            child = doc.GetNextSiblingId(child);
        }
    }

    private static void CountNonWsAndCommas(ReadOnlySpan<char> span, ref int chars, ref int commas)
    {
        bool prevWs = true;
        foreach (char c in span)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!prevWs)
                {
                    chars++;
                    prevWs = true;
                }
            }
            else
            {
                chars++;
                if (c == ',') commas++;
                prevWs = false;
            }
        }
    }

    private static (int TotalChars, int AnchorChars) MeasureSubtreeDensity(CompactHtmlDocument doc, int rootId)
    {
        int total = 0;
        int anchor = 0;
        MeasureDensityRecursive(doc, rootId, inAnchor: false, ref total, ref anchor);
        return (total, anchor);
    }

    private static void MeasureDensityRecursive(CompactHtmlDocument doc, int nodeId, bool inAnchor, ref int total, ref int anchor, int depth = 0)
    {
        if (depth > CompactHtmlDocument.MaxTraversalDepth)
            return;
        int child = doc.GetFirstChildId(nodeId);
        while (child >= 0)
        {
            CompactNodeKind kind = doc.GetKind(child);
            if (kind == CompactNodeKind.Text)
            {
                int len = CountTrimmedLength(doc.GetRawTextSpan(child));
                total += len;
                if (inAnchor) anchor += len;
            }
            else if (kind == CompactNodeKind.Element)
            {
                ReadOnlySpan<char> tag = doc.GetTagName(child);
                if (!IsHardSkipTag(tag) && !IsHiddenElement(doc, child))
                {
                    bool childInAnchor = inAnchor || tag.Equals("a", StringComparison.OrdinalIgnoreCase);
                    MeasureDensityRecursive(doc, child, childInAnchor, ref total, ref anchor, depth + 1);
                }
            }
            child = doc.GetNextSiblingId(child);
        }
    }

    private static int CountTrimmedLength(ReadOnlySpan<char> span)
    {
        int count = 0;
        foreach (char c in span)
        {
            if (!char.IsWhiteSpace(c))
                count++;
        }
        return count;
    }

    private static bool HasSubstantialParagraphs(CompactHtmlDocument doc, int nodeId, int depth = 0)
    {
        if (depth > CompactHtmlDocument.MaxTraversalDepth)
            return false;
        int child = doc.GetFirstChildId(nodeId);
        while (child >= 0)
        {
            if (doc.GetKind(child) == CompactNodeKind.Element)
            {
                ReadOnlySpan<char> tag = doc.GetTagName(child);
                if (tag.Equals("p", StringComparison.OrdinalIgnoreCase) && doc.GetNormalizedText(child).Length >= 40)
                    return true;
                if (HasSubstantialParagraphs(doc, child, depth + 1))
                    return true;
            }
            child = doc.GetNextSiblingId(child);
        }
        return false;
    }

    private static int FindFallbackBodyNode(CompactHtmlDocument doc)
    {
        for (int id = 1; id < doc.NodeCount; id++)
        {
            if (doc.GetKind(id) == CompactNodeKind.Element &&
                doc.GetTagName(id).Equals("main", StringComparison.OrdinalIgnoreCase))
                return id;
        }
        for (int id = 1; id < doc.NodeCount; id++)
        {
            if (doc.GetKind(id) == CompactNodeKind.Element &&
                doc.GetTagName(id).Equals("body", StringComparison.OrdinalIgnoreCase))
                return id;
        }
        return 0;
    }

    private static void CollectCleanPlainText(
        CompactHtmlDocument doc,
        int nodeId,
        bool stripBoilerplate,
        bool isRoot,
        StringBuilder sb,
        int depth = 0)
    {
        if (depth > CompactHtmlDocument.MaxTraversalDepth)
            return;
        CompactNodeKind kind = doc.GetKind(nodeId);
        if (kind == CompactNodeKind.Text)
        {
            sb.Append(doc.GetRawTextSpan(nodeId));
            return;
        }
        if (kind == CompactNodeKind.Comment)
            return;

        if (kind == CompactNodeKind.Element)
        {
            ReadOnlySpan<char> tag = doc.GetTagName(nodeId);
            if (IsHardSkipTag(tag) || IsHiddenElement(doc, nodeId))
                return;
            if (!isRoot && stripBoilerplate && IsBoilerplateElement(doc, nodeId))
                return;

            bool isBlock = IsBlockElement(tag);
            if (isBlock && sb.Length > 0 && sb[^1] != '\n')
                sb.Append('\n');

            if (tag.Equals("br", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append('\n');
                return;
            }

            int child = doc.GetFirstChildId(nodeId);
            while (child >= 0)
            {
                CollectCleanPlainText(doc, child, stripBoilerplate, isRoot: false, sb, depth + 1);
                child = doc.GetNextSiblingId(child);
            }

            if (isBlock && sb.Length > 0 && sb[^1] != '\n')
                sb.Append('\n');
            return;
        }

        // Document root
        int docChild = doc.GetFirstChildId(nodeId);
        while (docChild >= 0)
        {
            CollectCleanPlainText(doc, docChild, stripBoilerplate, isRoot: false, sb, depth + 1);
            docChild = doc.GetNextSiblingId(docChild);
        }
    }

    private static void WriteCleanHtml(
        CompactHtmlDocument doc,
        int nodeId,
        bool stripBoilerplate,
        bool isRoot,
        StringBuilder sb,
        int depth = 0)
    {
        if (depth > CompactHtmlDocument.MaxTraversalDepth)
            return;
        CompactNodeKind kind = doc.GetKind(nodeId);
        if (kind == CompactNodeKind.Text)
        {
            CompactHtmlDocument.AppendEscapedText(doc.GetRawTextSpan(nodeId), sb);
            return;
        }
        if (kind == CompactNodeKind.Comment)
            return;

        if (kind == CompactNodeKind.Document)
        {
            int c = doc.GetFirstChildId(nodeId);
            while (c >= 0)
            {
                WriteCleanHtml(doc, c, stripBoilerplate, isRoot: false, sb, depth + 1);
                c = doc.GetNextSiblingId(c);
            }
            return;
        }

        if (kind != CompactNodeKind.Element)
            return;

        ReadOnlySpan<char> tag = doc.GetTagName(nodeId);
        if (IsHardSkipTag(tag) || IsHiddenElement(doc, nodeId) ||
            tag.Equals("math", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("xmp", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("object", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("embed", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("form", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("style", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("script", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        if (!isRoot && stripBoilerplate && IsBoilerplateElement(doc, nodeId))
            return;

        sb.Append('<').Append(tag);
        foreach (CompactAttributeSlice a in doc.GetAttributeSlices(nodeId))
        {
            ReadOnlySpan<char> attrName = doc.GetSlice(a.NameStart, a.NameLength);
            // Strip inline event handlers (on*) and srcdoc/formaction attributes to prevent XSS/mXSS.
            if (attrName.StartsWith("on", StringComparison.OrdinalIgnoreCase) ||
                attrName.Equals("srcdoc", StringComparison.OrdinalIgnoreCase) ||
                attrName.Equals("formaction", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (a.HasValue &&
                (attrName.Equals("href", StringComparison.OrdinalIgnoreCase) ||
                 attrName.Equals("src", StringComparison.OrdinalIgnoreCase) ||
                 attrName.Equals("action", StringComparison.OrdinalIgnoreCase) ||
                 attrName.Equals("xlink:href", StringComparison.OrdinalIgnoreCase)) &&
                !IsSafeHtmlUri(doc.GetSlice(a.ValueStart, a.ValueLength)))
            {
                continue;
            }

            sb.Append(' ').Append(attrName);
            if (a.HasValue)
            {
                sb.Append("=\"");
                CompactHtmlDocument.AppendEscapedAttribute(doc.GetSlice(a.ValueStart, a.ValueLength), sb);
                sb.Append('"');
            }
        }
        sb.Append('>');

        if (HtmlTagRules.IsVoidElement(tag))
            return;

        int child = doc.GetFirstChildId(nodeId);
        while (child >= 0)
        {
            WriteCleanHtml(doc, child, stripBoilerplate, isRoot: false, sb, depth + 1);
            child = doc.GetNextSiblingId(child);
        }
        sb.Append("</").Append(tag).Append('>');
    }

    internal static bool IsSafeHtmlUri(ReadOnlySpan<char> raw)
    {
        ReadOnlySpan<char> trimmed = raw.Trim();
        if (trimmed.IsEmpty) return false;
        if (trimmed[0] == '#' || trimmed[0] == '/') return true;
        int colon = trimmed.IndexOf(':');
        if (colon < 0) return true; // relative path

        ReadOnlySpan<char> scheme = trimmed[..colon];
        return scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
               scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
               scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeBlockText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder(raw.Length);
        bool prevBlank = true;
        foreach (string line in lines)
        {
            string collapsed = CollapseSpaces(line);
            if (collapsed.Length == 0)
            {
                if (!prevBlank)
                {
                    sb.Append('\n');
                    prevBlank = true;
                }
            }
            else
            {
                if (sb.Length > 0 && sb[^1] != '\n')
                    sb.Append('\n');
                sb.Append(collapsed).Append('\n');
                prevBlank = false;
            }
        }
        return sb.ToString().Trim();
    }

    private static string CollapseSpaces(string line)
    {
        var sb = new StringBuilder(line.Length);
        bool prevWs = true;
        foreach (char c in line)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!prevWs)
                {
                    sb.Append(' ');
                    prevWs = true;
                }
            }
            else
            {
                sb.Append(c);
                prevWs = false;
            }
        }
        if (sb.Length > 0 && sb[^1] == ' ')
            sb.Length--;
        return sb.ToString();
    }

    private static string? ExtractLanguage(CompactHtmlDocument doc)
    {
        for (int id = 1; id < doc.NodeCount; id++)
        {
            if (doc.GetKind(id) == CompactNodeKind.Element &&
                doc.GetTagName(id).Equals("html", StringComparison.OrdinalIgnoreCase) &&
                doc.TryGetAttribute(id, "lang", out ReadOnlySpan<char> lang) &&
                !lang.IsWhiteSpace())
            {
                return lang.Trim().ToString();
            }
        }
        return null;
    }

    private static string? ExtractByline(CompactHtmlDocument doc)
    {
        for (int id = 1; id < doc.NodeCount; id++)
        {
            if (doc.GetKind(id) != CompactNodeKind.Element)
                continue;

            ReadOnlySpan<char> tag = doc.GetTagName(id);
            if (tag.Equals("meta", StringComparison.OrdinalIgnoreCase) &&
                doc.TryGetAttribute(id, "name", out ReadOnlySpan<char> name) &&
                (name.Equals("author", StringComparison.OrdinalIgnoreCase) ||
                 name.Equals("article:author", StringComparison.OrdinalIgnoreCase)) &&
                doc.TryGetAttribute(id, "content", out ReadOnlySpan<char> content) &&
                !content.IsWhiteSpace())
            {
                return content.Trim().ToString();
            }

            if ((doc.HasClass(id, "author") || doc.HasClass(id, "byline") ||
                 (doc.TryGetAttribute(id, "rel", out ReadOnlySpan<char> rel) && rel.Equals("author", StringComparison.OrdinalIgnoreCase))) &&
                !tag.Equals("meta", StringComparison.OrdinalIgnoreCase))
            {
                string text = doc.GetNormalizedText(id);
                if (!string.IsNullOrWhiteSpace(text) && text.Length <= 120)
                    return text;
            }
        }
        return null;
    }

    private static string? ExtractPublishedDate(CompactHtmlDocument doc)
    {
        for (int id = 1; id < doc.NodeCount; id++)
        {
            if (doc.GetKind(id) != CompactNodeKind.Element)
                continue;

            ReadOnlySpan<char> tag = doc.GetTagName(id);
            if (tag.Equals("meta", StringComparison.OrdinalIgnoreCase))
            {
                if ((doc.TryGetAttribute(id, "property", out ReadOnlySpan<char> prop) &&
                     (prop.Equals("article:published_time", StringComparison.OrdinalIgnoreCase) ||
                      prop.Equals("og:updated_time", StringComparison.OrdinalIgnoreCase))) ||
                    (doc.TryGetAttribute(id, "name", out ReadOnlySpan<char> name) &&
                     (name.Equals("pubdate", StringComparison.OrdinalIgnoreCase) ||
                      name.Equals("publish-date", StringComparison.OrdinalIgnoreCase) ||
                      name.Equals("date", StringComparison.OrdinalIgnoreCase))))
                {
                    if (doc.TryGetAttribute(id, "content", out ReadOnlySpan<char> content) && !content.IsWhiteSpace())
                        return content.Trim().ToString();
                }
            }
            else if (tag.Equals("time", StringComparison.OrdinalIgnoreCase) &&
                     doc.TryGetAttribute(id, "datetime", out ReadOnlySpan<char> dt) &&
                     !dt.IsWhiteSpace())
            {
                return dt.Trim().ToString();
            }
        }
        return null;
    }

    private static string? ExtractFirstHeading(CompactHtmlDocument doc, int rootId)
    {
        int id = rootId > 0 ? rootId : 1;
        for (; id < doc.NodeCount; id++)
        {
            if (doc.GetKind(id) == CompactNodeKind.Element &&
                doc.GetTagName(id).Equals("h1", StringComparison.OrdinalIgnoreCase))
            {
                string h = doc.GetNormalizedText(id);
                if (!string.IsNullOrWhiteSpace(h))
                    return h;
            }
        }
        return null;
    }

    private static bool IsInlineElement(ReadOnlySpan<char> tag) =>
        tag.Equals("a", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("span", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("strong", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("b", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("em", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("i", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("code", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("small", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("mark", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("time", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("abbr", StringComparison.OrdinalIgnoreCase);

    private static bool IsBlockElement(ReadOnlySpan<char> tag) =>
        tag.Equals("p", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("div", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("section", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("article", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("main", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("header", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("h1", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("h2", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("h3", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("h4", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("h5", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("h6", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("li", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("blockquote", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("pre", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("tr", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("hr", StringComparison.OrdinalIgnoreCase);
}
