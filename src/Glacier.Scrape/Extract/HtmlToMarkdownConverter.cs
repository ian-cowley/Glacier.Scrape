using System.Text;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Sanitization;

namespace Glacier.Scrape.Extract;

/// <summary>
/// Options controlling RAG-ready HTML-to-Markdown conversion in <see cref="HtmlToMarkdownConverter"/>.
/// </summary>
public sealed class MarkdownOptions
{
    public Uri? BaseUri { get; set; }
    public bool UseReadability { get; set; }
    public ReadabilityOptions? ReadabilityOptions { get; set; }
    public bool IncludeYamlFrontmatter { get; set; }
    public bool IncludeImages { get; set; } = true;
    public bool IncludeLinks { get; set; } = true;
    public bool PreserveTablesAsGfm { get; set; } = true;
    public bool StripBoilerplateTags { get; set; } = true;
    public bool PreservePolicyNotices { get; set; } = true;
    public bool RemoveStealthUnicode { get; set; } = true;
}

/// <summary>
/// Converted Markdown output together with extracted metadata, optional readability result, and sanitization audit.
/// </summary>
public sealed class MarkdownDocumentResult
{
    public string Markdown { get; init; } = string.Empty;
    public PageMetadata Metadata { get; init; } = new();
    public ExtractedContent? Content { get; init; }
    public TextSanitizationResult Sanitization { get; init; } = new(string.Empty, Array.Empty<SanitizationFinding>(), false);
}

/// <summary>
/// Converts <see cref="CompactHtmlDocument"/> nodes or readability-extracted content into clean RAG-ready Markdown.
/// </summary>
public static class HtmlToMarkdownConverter
{
    /// <summary>
    /// Converts <paramref name="doc"/> to Markdown using <paramref name="options"/>.
    /// </summary>
    public static string Convert(CompactHtmlDocument doc, MarkdownOptions? options = null) =>
        ConvertWithMetadata(doc, options).Markdown;

    /// <summary>
    /// Converts a specific node subtree inside <paramref name="doc"/> to Markdown.
    /// </summary>
    public static string ConvertNode(CompactHtmlDocument doc, int nodeId, MarkdownOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if ((uint)nodeId >= (uint)doc.NodeCount)
            throw new ArgumentOutOfRangeException(nameof(nodeId));

        options ??= new MarkdownOptions();
        return ConvertSubtree(doc, nodeId, options, metadata: null, content: null).Markdown;
    }

    /// <summary>
    /// Converts <paramref name="doc"/> to Markdown and returns page metadata, optional readability content, and sanitization audit.
    /// </summary>
    public static MarkdownDocumentResult ConvertWithMetadata(CompactHtmlDocument doc, MarkdownOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        options ??= new MarkdownOptions();

        PageMetadata metadata = StructuredExtractor.ExtractMetadata(doc, options.BaseUri);
        ExtractedContent? content = null;
        int rootNodeId = 0;

        if (options.UseReadability)
        {
            ReadabilityOptions rOpts = options.ReadabilityOptions ?? new ReadabilityOptions
            {
                StripBoilerplate = options.StripBoilerplateTags,
                PreservePolicyNotices = options.PreservePolicyNotices,
                RemoveStealthUnicode = options.RemoveStealthUnicode
            };
            content = ContentExtractor.ExtractMainContent(doc, rOpts, options.BaseUri);
            rootNodeId = content.MainNodeId;
        }

        return ConvertSubtree(doc, rootNodeId, options, metadata, content);
    }

    private static MarkdownDocumentResult ConvertSubtree(
        CompactHtmlDocument doc,
        int rootNodeId,
        MarkdownOptions options,
        PageMetadata? metadata,
        ExtractedContent? content)
    {
        metadata ??= StructuredExtractor.ExtractMetadata(doc, options.BaseUri);

        var sb = new StringBuilder(1024);
        var ctx = new RenderContext(doc, options, sb, rootNodeId);
        ctx.RenderNode(rootNodeId, isRoot: true);

        string body = NormalizeMarkdown(sb.ToString());
        TextSanitizationResult sanitization = TextSanitizer.Sanitize(
            body,
            new TextSanitizationOptions
            {
                RemoveStealthUnicode = options.RemoveStealthUnicode,
                DetectPolicyNotices = true,
                PreservePolicyNotices = options.PreservePolicyNotices
            });

        string finalMarkdown = sanitization.SanitizedText;
        if (options.IncludeYamlFrontmatter)
        {
            string frontmatter = BuildYamlFrontmatter(metadata, content, sanitization.PolicyNoticeDetected, options.BaseUri);
            finalMarkdown = string.IsNullOrEmpty(finalMarkdown)
                ? frontmatter.TrimEnd()
                : string.Concat(frontmatter, finalMarkdown);
        }

        return new MarkdownDocumentResult
        {
            Markdown = finalMarkdown,
            Metadata = metadata,
            Content = content,
            Sanitization = sanitization
        };
    }

    private sealed class RenderContext
    {
        private readonly CompactHtmlDocument _doc;
        private readonly MarkdownOptions _options;
        private readonly StringBuilder _sb;
        private readonly int _rootNodeId;
        private int _listDepth;
        private int _blockquoteDepth;
        private int _depth;

        public RenderContext(CompactHtmlDocument doc, MarkdownOptions options, StringBuilder sb, int rootNodeId, int initialDepth = 0)
        {
            _doc = doc;
            _options = options;
            _sb = sb;
            _rootNodeId = rootNodeId;
            _depth = initialDepth;
        }

        public void RenderNode(int nodeId, bool isRoot = false)
        {
            if (_depth > CompactHtmlDocument.MaxTraversalDepth)
                return;
            _depth++;
            try
            {
                RenderNodeCore(nodeId, isRoot);
            }
            finally
            {
                _depth--;
            }
        }

        private void RenderNodeCore(int nodeId, bool isRoot)
        {
            CompactNodeKind kind = _doc.GetKind(nodeId);
            if (kind == CompactNodeKind.Comment)
                return;

            if (kind == CompactNodeKind.Document)
            {
                RenderChildren(nodeId);
                return;
            }

            if (kind == CompactNodeKind.Text)
            {
                AppendNormalizedInlineText(_doc.GetRawTextSpan(nodeId));
                return;
            }

            ReadOnlySpan<char> tag = _doc.GetTagName(nodeId);
            if (ContentExtractor.IsHardSkipTag(tag) || ContentExtractor.IsHiddenElement(_doc, nodeId))
                return;

            if (tag.Equals("head", StringComparison.OrdinalIgnoreCase))
                return;

            if (!isRoot && (_options.StripBoilerplateTags || _options.UseReadability) &&
                ContentExtractor.IsBoilerplateElement(_doc, nodeId))
            {
                return;
            }

            // Headings h1..h6
            if (tag.Length == 2 && (tag[0] == 'h' || tag[0] == 'H') && tag[1] >= '1' && tag[1] <= '6')
            {
                int level = tag[1] - '0';
                string headingText = CollectInlineText(nodeId).Trim();
                if (headingText.Length > 0)
                {
                    EnsureBlankLine();
                    AppendLinePrefix();
                    _sb.Append('#', level).Append(' ').Append(headingText).Append('\n');
                    EnsureBlankLine();
                }
                return;
            }

            if (tag.Equals("br", StringComparison.OrdinalIgnoreCase))
            {
                _sb.Append('\n');
                AppendLinePrefix();
                return;
            }

            if (tag.Equals("hr", StringComparison.OrdinalIgnoreCase))
            {
                EnsureBlankLine();
                AppendLinePrefix();
                _sb.Append("---\n");
                EnsureBlankLine();
                return;
            }

            if (tag.Equals("pre", StringComparison.OrdinalIgnoreCase))
            {
                RenderFencedCodeBlock(nodeId);
                return;
            }

            if (tag.Equals("code", StringComparison.OrdinalIgnoreCase))
            {
                string code = _doc.GetInnerText(nodeId).Trim();
                if (code.Length > 0)
                {
                    string fence = PickInlineBackticks(code);
                    _sb.Append(fence).Append(code).Append(fence);
                }
                return;
            }

            if (tag.Equals("strong", StringComparison.OrdinalIgnoreCase) || tag.Equals("b", StringComparison.OrdinalIgnoreCase))
            {
                RenderWrappedInline(nodeId, "**");
                return;
            }

            if (tag.Equals("em", StringComparison.OrdinalIgnoreCase) || tag.Equals("i", StringComparison.OrdinalIgnoreCase))
            {
                RenderWrappedInline(nodeId, "*");
                return;
            }

            if (tag.Equals("del", StringComparison.OrdinalIgnoreCase) ||
                tag.Equals("s", StringComparison.OrdinalIgnoreCase) ||
                tag.Equals("strike", StringComparison.OrdinalIgnoreCase))
            {
                RenderWrappedInline(nodeId, "~~");
                return;
            }

            if (tag.Equals("a", StringComparison.OrdinalIgnoreCase))
            {
                RenderAnchor(nodeId);
                return;
            }

            if (tag.Equals("img", StringComparison.OrdinalIgnoreCase))
            {
                RenderImage(nodeId);
                return;
            }

            if (tag.Equals("blockquote", StringComparison.OrdinalIgnoreCase))
            {
                EnsureBlankLine();
                _blockquoteDepth++;
                var inner = new StringBuilder();
                var subCtx = new RenderContext(_doc, _options, inner, nodeId, _depth);
                subCtx.RenderChildren(nodeId);
                _blockquoteDepth--;

                string quoteText = NormalizeMarkdown(inner.ToString());
                if (quoteText.Length > 0)
                {
                    foreach (string line in quoteText.Split('\n'))
                    {
                        AppendLinePrefix();
                        _sb.Append("> ");
                        _sb.Append(line).Append('\n');
                    }
                    EnsureBlankLine();
                }
                return;
            }

            if (tag.Equals("ul", StringComparison.OrdinalIgnoreCase) || tag.Equals("ol", StringComparison.OrdinalIgnoreCase))
            {
                bool ordered = tag.Equals("ol", StringComparison.OrdinalIgnoreCase);
                RenderList(nodeId, ordered);
                return;
            }

            if (tag.Equals("table", StringComparison.OrdinalIgnoreCase) && _options.PreserveTablesAsGfm)
            {
                RenderGfmTable(nodeId);
                return;
            }

            if (IsBlockContainer(tag))
            {
                EnsureBlockBoundary();
                RenderChildren(nodeId);
                EnsureBlockBoundary();
                return;
            }

            RenderChildren(nodeId);
        }

        private void RenderChildren(int nodeId)
        {
            int child = _doc.GetFirstChildId(nodeId);
            while (child >= 0)
            {
                RenderNode(child);
                child = _doc.GetNextSiblingId(child);
            }
        }

        private void RenderWrappedInline(int nodeId, string marker)
        {
            string inner = CollectInlineText(nodeId);
            string trimmed = inner.Trim();
            if (trimmed.Length == 0)
                return;

            if (inner.Length > 0 && char.IsWhiteSpace(inner[0]))
                EnsureTrailingSpaceIfNeeded();

            _sb.Append(marker).Append(trimmed).Append(marker);

            if (inner.Length > 0 && char.IsWhiteSpace(inner[^1]))
                _sb.Append(' ');
        }

        private void RenderAnchor(int nodeId)
        {
            string label = CollectInlineText(nodeId).Trim();
            string? rawHref = _doc.GetAttribute(nodeId, "href")?.Trim();

            if (!_options.IncludeLinks || string.IsNullOrEmpty(rawHref) ||
                !ContentExtractor.IsSafeHtmlUri(rawHref))
            {
                _sb.Append(label);
                return;
            }

            string resolved = StructuredExtractor.ResolveUrl(rawHref, _options.BaseUri);
            if (string.IsNullOrEmpty(label))
                label = resolved;

            string escapedLabel = label.Replace("[", "\\[").Replace("]", "\\]");
            string escapedUrl = EscapeMarkdownUrl(resolved);
            _sb.Append('[').Append(escapedLabel).Append("](").Append(escapedUrl).Append(')');
        }

        private void RenderImage(int nodeId)
        {
            if (!_options.IncludeImages)
                return;

            string? rawSrc = _doc.GetAttribute(nodeId, "src")?.Trim();
            if (string.IsNullOrEmpty(rawSrc) || !ContentExtractor.IsSafeHtmlUri(rawSrc) ||
                rawSrc.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                return;

            string resolved = StructuredExtractor.ResolveUrl(rawSrc, _options.BaseUri);
            string alt = (_doc.GetAttribute(nodeId, "alt") ?? string.Empty).Trim().Replace("[", "\\[").Replace("]", "\\]");
            _sb.Append("![").Append(alt).Append("](").Append(EscapeMarkdownUrl(resolved)).Append(')');
        }

        private static string EscapeMarkdownUrl(string url) =>
            url.Replace("(", "%28", StringComparison.Ordinal)
               .Replace(")", "%29", StringComparison.Ordinal)
               .Replace(" ", "%20", StringComparison.Ordinal)
               .Replace("\r", string.Empty, StringComparison.Ordinal)
               .Replace("\n", string.Empty, StringComparison.Ordinal);

        private void RenderFencedCodeBlock(int nodeId)
        {
            string lang = DetectCodeLanguage(nodeId);
            string rawCode = _doc.GetInnerText(nodeId).Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
            string fence = PickCodeFence(rawCode);

            EnsureBlankLine();
            AppendLinePrefix();
            _sb.Append(fence).Append(lang).Append('\n');
            if (rawCode.Length > 0)
            {
                foreach (string line in rawCode.Split('\n'))
                {
                    AppendLinePrefix();
                    _sb.Append(line).Append('\n');
                }
            }
            AppendLinePrefix();
            _sb.Append(fence).Append('\n');
            EnsureBlankLine();
        }

        private string DetectCodeLanguage(int preNodeId)
        {
            string? cls = _doc.GetAttribute(preNodeId, "class");
            string? lang = ExtractLanguageFromClass(cls);
            if (!string.IsNullOrEmpty(lang))
                return lang;

            int child = _doc.GetFirstChildId(preNodeId);
            while (child >= 0)
            {
                if (_doc.GetKind(child) == CompactNodeKind.Element &&
                    _doc.GetTagName(child).Equals("code", StringComparison.OrdinalIgnoreCase))
                {
                    lang = ExtractLanguageFromClass(_doc.GetAttribute(child, "class"));
                    if (!string.IsNullOrEmpty(lang))
                        return lang;
                }
                child = _doc.GetNextSiblingId(child);
            }
            return string.Empty;
        }

        private static string? ExtractLanguageFromClass(string? classAttr)
        {
            if (string.IsNullOrWhiteSpace(classAttr))
                return null;

            foreach (string token in classAttr.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.StartsWith("language-", StringComparison.OrdinalIgnoreCase))
                    return token["language-".Length..];
                if (token.StartsWith("lang-", StringComparison.OrdinalIgnoreCase))
                    return token["lang-".Length..];
                if (token.StartsWith("highlight-source-", StringComparison.OrdinalIgnoreCase))
                    return token["highlight-source-".Length..];
            }
            return null;
        }

        private void RenderList(int listNodeId, bool ordered)
        {
            if (_listDepth == 0)
                EnsureBlankLine();
            else if (_sb.Length > 0 && _sb[^1] != '\n')
                _sb.Append('\n');

            int index = 1;
            int child = _doc.GetFirstChildId(listNodeId);
            while (child >= 0)
            {
                if (_doc.GetKind(child) == CompactNodeKind.Element &&
                    _doc.GetTagName(child).Equals("li", StringComparison.OrdinalIgnoreCase))
                {
                    AppendLinePrefix();
                    _sb.Append(' ', _listDepth * 2);
                    _sb.Append(ordered ? $"{index++}. " : "- ");

                    _listDepth++;
                    RenderListItemChildren(child);
                    _listDepth--;

                    if (_sb.Length > 0 && _sb[^1] != '\n')
                        _sb.Append('\n');
                }
                child = _doc.GetNextSiblingId(child);
            }

            if (_listDepth == 0)
                EnsureBlankLine();
        }

        private void RenderListItemChildren(int liNodeId)
        {
            int child = _doc.GetFirstChildId(liNodeId);
            while (child >= 0)
            {
                if (_doc.GetKind(child) == CompactNodeKind.Element &&
                    (_doc.GetTagName(child).Equals("ul", StringComparison.OrdinalIgnoreCase) ||
                     _doc.GetTagName(child).Equals("ol", StringComparison.OrdinalIgnoreCase)))
                {
                    bool nestedOrdered = _doc.GetTagName(child).Equals("ol", StringComparison.OrdinalIgnoreCase);
                    RenderList(child, nestedOrdered);
                }
                else if (_doc.GetKind(child) == CompactNodeKind.Element &&
                         _doc.GetTagName(child).Equals("p", StringComparison.OrdinalIgnoreCase))
                {
                    RenderChildren(child);
                    EnsureTrailingSpaceIfNeeded();
                }
                else
                {
                    RenderNode(child);
                }
                child = _doc.GetNextSiblingId(child);
            }
        }

        private void RenderGfmTable(int tableNodeId)
        {
            ExtractedTable table = StructuredExtractor.ExtractSingleTable(_doc, tableNodeId);
            int colCount = table.Headers.Count;
            if (colCount == 0 && table.Rows.Count > 0)
                colCount = table.Rows[0].Count;

            if (colCount == 0)
                return;

            EnsureBlankLine();

            if (table.Headers.Count > 0)
            {
                WriteGfmRow(table.Headers, colCount);
            }
            else
            {
                var fallback = new string[colCount];
                for (int c = 0; c < colCount; c++)
                    fallback[c] = $"Col {c + 1}";
                WriteGfmRow(fallback, colCount);
            }

            AppendLinePrefix();
            _sb.Append('|');
            for (int c = 0; c < colCount; c++)
                _sb.Append(" :--- |");
            _sb.Append('\n');

            foreach (IReadOnlyList<string> row in table.Rows)
            {
                WriteGfmRow(row, colCount);
            }

            EnsureBlankLine();
        }

        private void WriteGfmRow(IReadOnlyList<string> cells, int colCount)
        {
            AppendLinePrefix();
            _sb.Append('|');
            for (int c = 0; c < colCount; c++)
            {
                string val = c < cells.Count ? EscapeTableCell(cells[c]) : string.Empty;
                _sb.Append(' ').Append(val).Append(" |");
            }
            _sb.Append('\n');
        }

        private static string EscapeTableCell(string cell)
        {
            if (string.IsNullOrEmpty(cell))
                return string.Empty;
            return cell
                .Replace("\r\n", " ")
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Replace("|", "\\|")
                .Trim();
        }

        private string CollectInlineText(int nodeId)
        {
            var inlineSb = new StringBuilder();
            var inlineCtx = new RenderContext(_doc, _options, inlineSb, _rootNodeId, _depth);
            inlineCtx.RenderChildren(nodeId);
            return inlineSb.ToString();
        }

        private void AppendNormalizedInlineText(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty)
                return;

            bool atLineStart = _sb.Length == 0 || _sb[^1] == '\n';
            bool prevWs = atLineStart || _sb[^1] == ' ';

            foreach (char c in span)
            {
                if (char.IsWhiteSpace(c))
                {
                    if (!prevWs)
                    {
                        _sb.Append(' ');
                        prevWs = true;
                    }
                }
                else
                {
                    _sb.Append(c);
                    prevWs = false;
                }
            }
        }

        private void EnsureTrailingSpaceIfNeeded()
        {
            if (_sb.Length > 0 && _sb[^1] != ' ' && _sb[^1] != '\n')
                _sb.Append(' ');
        }

        private void EnsureBlockBoundary()
        {
            if (_sb.Length == 0)
                return;
            if (_sb[^1] == ' ')
                _sb.Length--;
            if (_sb.Length > 0 && _sb[^1] != '\n')
                _sb.Append('\n');
            if (_sb.Length >= 2 && _sb[^2] != '\n')
                _sb.Append('\n');
        }

        private void EnsureBlankLine()
        {
            if (_sb.Length == 0)
                return;
            while (_sb.Length > 0 && _sb[^1] == ' ')
                _sb.Length--;
            if (_sb.Length == 0)
                return;
            if (_sb[^1] != '\n')
                _sb.Append('\n');
            if (_sb.Length < 2 || _sb[^2] != '\n')
                _sb.Append('\n');
        }

        private void AppendLinePrefix()
        {
            for (int i = 0; i < _blockquoteDepth; i++)
                _sb.Append("> ");
        }

        private static bool IsBlockContainer(ReadOnlySpan<char> tag) =>
            tag.Equals("p", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("div", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("section", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("article", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("main", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("header", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("figcaption", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("figure", StringComparison.OrdinalIgnoreCase);

        private static string PickInlineBackticks(string code)
        {
            int maxRun = 0;
            int run = 0;
            foreach (char c in code)
            {
                if (c == '`')
                {
                    run++;
                    if (run > maxRun) maxRun = run;
                }
                else
                {
                    run = 0;
                }
            }
            return new string('`', maxRun + 1);
        }

        private static string PickCodeFence(string code)
        {
            int maxRun = 2;
            int run = 0;
            foreach (char c in code)
            {
                if (c == '`')
                {
                    run++;
                    if (run > maxRun) maxRun = run;
                }
                else
                {
                    run = 0;
                }
            }
            return new string('`', Math.Max(3, maxRun + 1));
        }
    }

    private static string NormalizeMarkdown(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string normalized = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var sb = new StringBuilder(normalized.Length);
        int consecutiveBlanks = 0;

        foreach (string line in lines)
        {
            string trimmedEnd = line.TrimEnd();
            if (trimmedEnd.Length == 0)
            {
                if (sb.Length > 0 && consecutiveBlanks < 1)
                {
                    sb.Append('\n');
                    consecutiveBlanks++;
                }
            }
            else
            {
                sb.Append(trimmedEnd).Append('\n');
                consecutiveBlanks = 0;
            }
        }

        return sb.ToString().Trim();
    }

    private static string BuildYamlFrontmatter(
        PageMetadata metadata,
        ExtractedContent? content,
        bool policyNoticeDetected,
        Uri? baseUri)
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        string? title = content?.Title ?? metadata.Title;
        if (!string.IsNullOrWhiteSpace(title))
            sb.Append("title: ").AppendLine(QuoteYamlString(title));
        if (!string.IsNullOrWhiteSpace(metadata.Description))
            sb.Append("description: ").AppendLine(QuoteYamlString(metadata.Description));
        string? canonical = metadata.CanonicalUrl ?? baseUri?.AbsoluteUri;
        if (!string.IsNullOrWhiteSpace(canonical))
            sb.Append("canonical_url: ").AppendLine(QuoteYamlString(canonical));
        if (!string.IsNullOrWhiteSpace(content?.Byline))
            sb.Append("author: ").AppendLine(QuoteYamlString(content.Byline));
        if (!string.IsNullOrWhiteSpace(content?.PublishedDate))
            sb.Append("published: ").AppendLine(QuoteYamlString(content.PublishedDate));
        if (!string.IsNullOrWhiteSpace(content?.SiteName))
            sb.Append("site_name: ").AppendLine(QuoteYamlString(content.SiteName));
        if (!string.IsNullOrWhiteSpace(content?.Language))
            sb.Append("language: ").AppendLine(QuoteYamlString(content.Language));
        if (policyNoticeDetected)
            sb.AppendLine("policy_notice_detected: true");
        sb.AppendLine("---");
        sb.AppendLine();
        return sb.ToString();
    }

    private static string QuoteYamlString(string value)
    {
        string clean = value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
        string escaped = clean.Replace("\\", "\\\\").Replace("\"", "\\\"");
        return $"\"{escaped}\"";
    }
}
