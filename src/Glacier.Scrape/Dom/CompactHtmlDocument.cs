using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using Glacier.Scrape.Html;
using Glacier.Scrape.Selectors;

namespace Glacier.Scrape.Dom;

/// <summary>
/// Node category inside a <see cref="CompactHtmlDocument"/> arena.
/// </summary>
public enum CompactNodeKind : byte
{
    Document = 0,
    Element = 1,
    Text = 2,
    Comment = 3
}

/// <summary>
/// Flat attribute descriptor referencing slices inside the document character arena.
/// </summary>
public readonly struct CompactAttributeSlice
{
    public readonly int NameStart;
    public readonly int NameLength;
    public readonly int ValueStart;
    public readonly int ValueLength;
    public readonly bool HasValue;

    public CompactAttributeSlice(int nameStart, int nameLength, int valueStart, int valueLength, bool hasValue)
    {
        NameStart = nameStart;
        NameLength = nameLength;
        ValueStart = valueStart;
        ValueLength = valueLength;
        HasValue = hasValue;
    }
}

/// <summary>
/// Lightweight handle representing a node inside a <see cref="CompactHtmlDocument"/>.
/// </summary>
public readonly struct CompactHtmlNode
{
    private readonly CompactHtmlDocument _doc;
    private readonly int _id;

    internal CompactHtmlNode(CompactHtmlDocument doc, int id)
    {
        _doc = doc;
        _id = id;
    }

    public bool IsValid => _doc is not null && (uint)_id < (uint)_doc.NodeCount;
    public int NodeId => _id;
    public CompactHtmlDocument Document => _doc;
    public CompactNodeKind Kind => _doc.GetKind(_id);
    public int Depth => _doc.GetDepth(_id);
    public int ParentId => _doc.GetParentId(_id);
    public int FirstChildId => _doc.GetFirstChildId(_id);
    public int LastChildId => _doc.GetLastChildId(_id);
    public int PrevSiblingId => _doc.GetPrevSiblingId(_id);
    public int NextSiblingId => _doc.GetNextSiblingId(_id);
    public int AttributeCount => _doc.GetAttributeCount(_id);

    public ReadOnlySpan<char> TagNameSpan => _doc.GetTagName(_id);
    public string TagName => _doc.GetTagName(_id).ToString();
    public string Text => _doc.GetInnerText(_id);
    public string InnerHtml => _doc.GetInnerHtml(_id);
    public string OuterHtml => _doc.GetOuterHtml(_id);

    public string? GetAttribute(string name) => _doc.GetAttribute(_id, name);
    public bool TryGetAttribute(ReadOnlySpan<char> name, out ReadOnlySpan<char> value) => _doc.TryGetAttribute(_id, name, out value);
    public bool HasAttribute(ReadOnlySpan<char> name) => _doc.HasAttribute(_id, name);
    public bool HasClass(ReadOnlySpan<char> className) => _doc.HasClass(_id, className);

    public IReadOnlyList<KeyValuePair<string, string>> GetAttributes() => _doc.GetAttributesList(_id);

    public IEnumerable<CompactHtmlNode> Children()
    {
        int child = _doc.GetFirstChildId(_id);
        while (child >= 0)
        {
            yield return new CompactHtmlNode(_doc, child);
            child = _doc.GetNextSiblingId(child);
        }
    }

    public CompactHtmlNode? QuerySelector(string selector) => _doc.QuerySelector(_id, selector);
    public IReadOnlyList<CompactHtmlNode> QuerySelectorAll(string selector) => _doc.QuerySelectorAll(_id, selector);
    public string ToMarkdown(Extract.MarkdownOptions? options = null) => Extract.HtmlToMarkdownConverter.ConvertNode(_doc, _id, options);
}

/// <summary>
/// Struct-of-Arrays (SoA) / flat arena-backed HTML5 DOM document with zero per-attribute Dictionary churn.
/// </summary>
public sealed class CompactHtmlDocument
{
    private CompactNodeKind[] _kinds;
    private int[] _parents;
    private int[] _firstChild;
    private int[] _lastChild;
    private int[] _prevSibling;
    private int[] _nextSibling;
    private int[] _depths;
    private int[] _sliceStart;
    private int[] _sliceLength;
    private int[] _attrStart;
    private int[] _attrCount;
    private int[] _elementChildIndex;   // 1-based among element siblings (0 if non-element)
    private int[] _elementChildCount;   // number of direct element children

    private CompactAttributeSlice[] _attrs;
    private char[] _charArena;

    private int _nodeCount;
    private int _elementCount;
    private int _attrTotal;
    private int _charTotal;

    private CompactHtmlDocument(int estimatedNodes, int estimatedChars)
    {
        int nodeCap = Math.Max(32, estimatedNodes);
        int attrCap = Math.Max(32, estimatedNodes * 2);
        int charCap = Math.Max(256, estimatedChars);

        _kinds = new CompactNodeKind[nodeCap];
        _parents = new int[nodeCap];
        _firstChild = new int[nodeCap];
        _lastChild = new int[nodeCap];
        _prevSibling = new int[nodeCap];
        _nextSibling = new int[nodeCap];
        _depths = new int[nodeCap];
        _sliceStart = new int[nodeCap];
        _sliceLength = new int[nodeCap];
        _attrStart = new int[nodeCap];
        _attrCount = new int[nodeCap];
        _elementChildIndex = new int[nodeCap];
        _elementChildCount = new int[nodeCap];

        _attrs = new CompactAttributeSlice[attrCap];
        _charArena = new char[charCap];

        // Node 0 = Document root
        _kinds[0] = CompactNodeKind.Document;
        _parents[0] = -1;
        _firstChild[0] = -1;
        _lastChild[0] = -1;
        _prevSibling[0] = -1;
        _nextSibling[0] = -1;
        _depths[0] = 0;
        _nodeCount = 1;
        _elementCount = 0;
    }

    public int RootIndex => 0;
    public int NodeCount => _nodeCount;
    public int ElementCount => _elementCount;
    public int AttributeCountTotal => _attrTotal;
    public int ArenaCharLength => _charTotal;
    public string Text => GetInnerText(0);
    public CompactHtmlNode Root => new(this, 0);

    public static CompactHtmlDocument Parse(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return Parse(html.AsSpan());
    }

    public static CompactHtmlDocument Parse(ReadOnlySpan<char> html)
    {
        int estNodes = Math.Max(32, html.Length / 24);
        var doc = new CompactHtmlDocument(estNodes, html.Length + 64);
        doc.ParseCharSpan(html);
        return doc;
    }

    public static CompactHtmlDocument Parse(ReadOnlySpan<byte> utf8Html)
    {
        if (utf8Html.IsEmpty)
            return new CompactHtmlDocument(16, 64);

        int maxChars = Encoding.UTF8.GetMaxCharCount(utf8Html.Length);
        char[] rented = ArrayPool<char>.Shared.Rent(maxChars);
        try
        {
            int charLen = Encoding.UTF8.GetChars(utf8Html, rented);
            return Parse(rented.AsSpan(0, charLen));
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    private void ParseCharSpan(ReadOnlySpan<char> html)
    {
        int[] stack = ArrayPool<int>.Shared.Rent(128);
        int stackTop = 0;
        stack[stackTop++] = 0; // Root document

        try
        {
            var tokenizer = new HtmlCharSpanTokenizer(html);
            while (tokenizer.Read())
            {
                switch (tokenizer.Kind)
                {
                    case HtmlTokenKind.StartTag:
                    case HtmlTokenKind.SelfClosingTag:
                    {
                        ReadOnlySpan<char> tagName = tokenizer.Name;
                        HandleImplicitClose(tagName, ref stack, ref stackTop);

                        int parentId = stack[stackTop - 1];
                        int nodeId = AppendElementNode(parentId, tagName, tokenizer.RawAttributes);

                        if (tokenizer.Kind == HtmlTokenKind.StartTag)
                        {
                            if (stackTop >= stack.Length)
                            {
                                int[] grown = ArrayPool<int>.Shared.Rent(stack.Length * 2);
                                Array.Copy(stack, grown, stackTop);
                                ArrayPool<int>.Shared.Return(stack);
                                stack = grown;
                            }
                            stack[stackTop++] = nodeId;
                        }
                        break;
                    }
                    case HtmlTokenKind.EndTag:
                    {
                        ReadOnlySpan<char> endName = tokenizer.Name;
                        for (int i = stackTop - 1; i >= 1; i--)
                        {
                            if (GetTagName(stack[i]).Equals(endName, StringComparison.OrdinalIgnoreCase))
                            {
                                stackTop = i;
                                break;
                            }
                        }
                        break;
                    }
                    case HtmlTokenKind.Text:
                    case HtmlTokenKind.CData:
                    {
                        int parentId = stack[stackTop - 1];
                        bool decodeEntities = tokenizer.Kind == HtmlTokenKind.Text && !IsRawTextTag(GetTagName(parentId));
                        AppendTextNode(parentId, tokenizer.Value, decodeEntities);
                        break;
                    }
                    case HtmlTokenKind.Comment:
                    {
                        int parentId = stack[stackTop - 1];
                        AppendCommentNode(parentId, tokenizer.Value);
                        break;
                    }
                }
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(stack);
        }
    }

    private void HandleImplicitClose(ReadOnlySpan<char> newTag, ref int[] stack, ref int stackTop)
    {
        if (stackTop <= 1)
            return;

        ReadOnlySpan<char> topTag = GetTagName(stack[stackTop - 1]);

        if (newTag.Equals("li", StringComparison.OrdinalIgnoreCase) && topTag.Equals("li", StringComparison.OrdinalIgnoreCase))
        {
            stackTop--;
            return;
        }
        if (newTag.Equals("option", StringComparison.OrdinalIgnoreCase) && topTag.Equals("option", StringComparison.OrdinalIgnoreCase))
        {
            stackTop--;
            return;
        }
        if ((newTag.Equals("td", StringComparison.OrdinalIgnoreCase) || newTag.Equals("th", StringComparison.OrdinalIgnoreCase))
            && (topTag.Equals("td", StringComparison.OrdinalIgnoreCase) || topTag.Equals("th", StringComparison.OrdinalIgnoreCase)))
        {
            stackTop--;
            return;
        }
        if (newTag.Equals("tr", StringComparison.OrdinalIgnoreCase))
        {
            if (topTag.Equals("td", StringComparison.OrdinalIgnoreCase) || topTag.Equals("th", StringComparison.OrdinalIgnoreCase))
            {
                stackTop--;
                if (stackTop > 1)
                    topTag = GetTagName(stack[stackTop - 1]);
            }
            if (topTag.Equals("tr", StringComparison.OrdinalIgnoreCase))
            {
                stackTop--;
            }
            return;
        }
        if (topTag.Equals("p", StringComparison.OrdinalIgnoreCase) && IsBlockTagClosingP(newTag))
        {
            stackTop--;
        }
    }

    private static bool IsBlockTagClosingP(ReadOnlySpan<char> tag) =>
        tag.Equals("p", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("div", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("section", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("article", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("header", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("footer", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("nav", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("main", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("aside", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("ul", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("ol", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("table", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("form", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("blockquote", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("pre", StringComparison.OrdinalIgnoreCase) ||
        (tag.Length == 2 && (tag[0] == 'h' || tag[0] == 'H') && tag[1] is >= '1' and <= '6');

    private static bool IsRawTextTag(ReadOnlySpan<char> tag) =>
        tag.Equals("script", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("style", StringComparison.OrdinalIgnoreCase) ||
        tag.Equals("xmp", StringComparison.OrdinalIgnoreCase);

    private int AppendElementNode(int parentId, ReadOnlySpan<char> tagName, ReadOnlySpan<char> rawAttrs)
    {
        int id = AllocateNode(CompactNodeKind.Element, parentId);
        _elementCount++;
        _elementChildCount[parentId]++;
        _elementChildIndex[id] = _elementChildCount[parentId];

        int tagStart = AppendLowerAsciiChars(tagName);
        _sliceStart[id] = tagStart;
        _sliceLength[id] = tagName.Length;

        if (!rawAttrs.IsEmpty)
        {
            int attrStart = _attrTotal;
            int count = 0;
            var attrEnum = new HtmlCharAttributeEnumerator(rawAttrs);
            while (attrEnum.MoveNext())
            {
                HtmlCharAttributeSpan attr = attrEnum.Current;
                int nStart = AppendLowerAsciiChars(attr.Name);
                int vStart = 0;
                int vLen = 0;
                if (attr.HasValue && !attr.Value.IsEmpty)
                {
                    vStart = AppendDecodedChars(attr.Value, out vLen);
                }

                EnsureAttrCapacity(_attrTotal + 1);
                _attrs[_attrTotal++] = new CompactAttributeSlice(nStart, attr.Name.Length, vStart, vLen, attr.HasValue);
                count++;
            }
            _attrStart[id] = attrStart;
            _attrCount[id] = count;
        }

        return id;
    }

    private void AppendTextNode(int parentId, ReadOnlySpan<char> text, bool decodeEntities)
    {
        if (text.IsEmpty)
            return;

        int id = AllocateNode(CompactNodeKind.Text, parentId);
        int tStart;
        int tLen;
        if (decodeEntities)
        {
            tStart = AppendDecodedChars(text, out tLen);
        }
        else
        {
            tStart = AppendRawChars(text);
            tLen = text.Length;
        }
        _sliceStart[id] = tStart;
        _sliceLength[id] = tLen;
    }

    private void AppendCommentNode(int parentId, ReadOnlySpan<char> comment)
    {
        int id = AllocateNode(CompactNodeKind.Comment, parentId);
        int cStart = AppendRawChars(comment);
        _sliceStart[id] = cStart;
        _sliceLength[id] = comment.Length;
    }

    private int AllocateNode(CompactNodeKind kind, int parentId)
    {
        int id = _nodeCount++;
        if (id >= _kinds.Length)
            GrowNodes();

        _kinds[id] = kind;
        _parents[id] = parentId;
        _firstChild[id] = -1;
        _lastChild[id] = -1;
        _nextSibling[id] = -1;
        _depths[id] = _depths[parentId] + 1;
        _attrStart[id] = 0;
        _attrCount[id] = 0;
        _elementChildIndex[id] = 0;
        _elementChildCount[id] = 0;

        int prevLast = _lastChild[parentId];
        _prevSibling[id] = prevLast;
        if (prevLast >= 0)
            _nextSibling[prevLast] = id;
        else
            _firstChild[parentId] = id;
        _lastChild[parentId] = id;

        return id;
    }

    private void GrowNodes()
    {
        int newCap = _kinds.Length * 2;
        Array.Resize(ref _kinds, newCap);
        Array.Resize(ref _parents, newCap);
        Array.Resize(ref _firstChild, newCap);
        Array.Resize(ref _lastChild, newCap);
        Array.Resize(ref _prevSibling, newCap);
        Array.Resize(ref _nextSibling, newCap);
        Array.Resize(ref _depths, newCap);
        Array.Resize(ref _sliceStart, newCap);
        Array.Resize(ref _sliceLength, newCap);
        Array.Resize(ref _attrStart, newCap);
        Array.Resize(ref _attrCount, newCap);
        Array.Resize(ref _elementChildIndex, newCap);
        Array.Resize(ref _elementChildCount, newCap);
    }

    private void EnsureAttrCapacity(int needed)
    {
        if (needed <= _attrs.Length)
            return;
        Array.Resize(ref _attrs, Math.Max(needed, _attrs.Length * 2));
    }

    private void EnsureCharCapacity(int needed)
    {
        if (needed <= _charArena.Length)
            return;
        Array.Resize(ref _charArena, Math.Max(needed, _charArena.Length * 2));
    }

    private int AppendRawChars(ReadOnlySpan<char> chars)
    {
        int start = _charTotal;
        EnsureCharCapacity(start + chars.Length);
        chars.CopyTo(_charArena.AsSpan(start));
        _charTotal += chars.Length;
        return start;
    }

    private int AppendLowerAsciiChars(ReadOnlySpan<char> chars)
    {
        int start = _charTotal;
        EnsureCharCapacity(start + chars.Length);
        Span<char> dst = _charArena.AsSpan(start, chars.Length);
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            dst[i] = (uint)(c - 'A') <= ('Z' - 'A') ? (char)(c + 32) : c;
        }
        _charTotal += chars.Length;
        return start;
    }

    private int AppendDecodedChars(ReadOnlySpan<char> chars, out int decodedLength)
    {
        int start = _charTotal;
        EnsureCharCapacity(start + chars.Length);
        if (chars.IndexOf('&') < 0)
        {
            chars.CopyTo(_charArena.AsSpan(start));
            decodedLength = chars.Length;
            _charTotal += decodedLength;
            return start;
        }

        decodedLength = HtmlEntityDecoder.Decode(chars, _charArena.AsSpan(start, chars.Length));
        _charTotal += decodedLength;
        return start;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CompactNodeKind GetKind(int nodeId) => _kinds[nodeId];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetDepth(int nodeId) => _depths[nodeId];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetParentId(int nodeId) => _parents[nodeId];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetFirstChildId(int nodeId) => _firstChild[nodeId];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetLastChildId(int nodeId) => _lastChild[nodeId];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetPrevSiblingId(int nodeId) => _prevSibling[nodeId];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetNextSiblingId(int nodeId) => _nextSibling[nodeId];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetAttributeCount(int nodeId) => _attrCount[nodeId];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int GetElementChildIndex(int nodeId) => _elementChildIndex[nodeId];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int GetElementChildCount(int nodeId) => _elementChildCount[nodeId];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<char> GetTagName(int nodeId)
    {
        if (_kinds[nodeId] != CompactNodeKind.Element)
            return ReadOnlySpan<char>.Empty;
        return _charArena.AsSpan(_sliceStart[nodeId], _sliceLength[nodeId]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<char> GetRawTextSpan(int nodeId)
    {
        if (_kinds[nodeId] is not (CompactNodeKind.Text or CompactNodeKind.Comment))
            return ReadOnlySpan<char>.Empty;
        return _charArena.AsSpan(_sliceStart[nodeId], _sliceLength[nodeId]);
    }

    public ReadOnlySpan<CompactAttributeSlice> GetAttributeSlices(int nodeId) =>
        _attrs.AsSpan(_attrStart[nodeId], _attrCount[nodeId]);

    public ReadOnlySpan<char> GetSlice(int start, int length) =>
        _charArena.AsSpan(start, length);

    public bool TryGetAttribute(int nodeId, ReadOnlySpan<char> name, out ReadOnlySpan<char> value)
    {
        int start = _attrStart[nodeId];
        int count = _attrCount[nodeId];
        for (int i = 0; i < count; i++)
        {
            ref readonly CompactAttributeSlice attr = ref _attrs[start + i];
            ReadOnlySpan<char> attrName = _charArena.AsSpan(attr.NameStart, attr.NameLength);
            if (attrName.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = _charArena.AsSpan(attr.ValueStart, attr.ValueLength);
                return true;
            }
        }
        value = ReadOnlySpan<char>.Empty;
        return false;
    }

    public bool HasAttribute(int nodeId, ReadOnlySpan<char> name) =>
        TryGetAttribute(nodeId, name, out _);

    public string? GetAttribute(int nodeId, ReadOnlySpan<char> name) =>
        TryGetAttribute(nodeId, name, out ReadOnlySpan<char> val) ? val.ToString() : null;

    public bool HasClass(int nodeId, ReadOnlySpan<char> className)
    {
        if (className.IsEmpty || !TryGetAttribute(nodeId, "class", out ReadOnlySpan<char> cls))
            return false;

        int i = 0;
        while (i < cls.Length)
        {
            while (i < cls.Length && char.IsWhiteSpace(cls[i]))
                i++;
            if (i >= cls.Length)
                break;
            int start = i;
            while (i < cls.Length && !char.IsWhiteSpace(cls[i]))
                i++;
            if (cls.Slice(start, i - start).Equals(className, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public IReadOnlyList<KeyValuePair<string, string>> GetAttributesList(int nodeId)
    {
        int count = _attrCount[nodeId];
        if (count == 0)
            return Array.Empty<KeyValuePair<string, string>>();
        int start = _attrStart[nodeId];
        var list = new KeyValuePair<string, string>[count];
        for (int i = 0; i < count; i++)
        {
            ref readonly CompactAttributeSlice a = ref _attrs[start + i];
            list[i] = new KeyValuePair<string, string>(
                new string(_charArena, a.NameStart, a.NameLength),
                new string(_charArena, a.ValueStart, a.ValueLength));
        }
        return list;
    }

    public const int MaxTraversalDepth = 64;

    public string GetInnerText(int nodeId)
    {
        if (_kinds[nodeId] == CompactNodeKind.Text)
            return new string(_charArena, _sliceStart[nodeId], _sliceLength[nodeId]);
        if (_kinds[nodeId] == CompactNodeKind.Comment)
            return string.Empty;

        var sb = new StringBuilder();
        AppendInnerTextIterative(nodeId, sb, skipHiddenTags: true);
        return sb.ToString();
    }

    private void AppendInnerTextIterative(int rootId, StringBuilder sb, bool skipHiddenTags)
    {
        var stack = new Stack<(int NodeId, int Depth)>();
        var children = new List<int>();
        PushChildrenReverse(rootId, 1, stack, children);

        while (stack.Count > 0)
        {
            var (nodeId, depth) = stack.Pop();
            if (depth > MaxTraversalDepth)
                continue;

            CompactNodeKind kind = _kinds[nodeId];
            if (kind == CompactNodeKind.Text)
            {
                sb.Append(_charArena, _sliceStart[nodeId], _sliceLength[nodeId]);
            }
            else if (kind == CompactNodeKind.Element)
            {
                ReadOnlySpan<char> tag = GetTagName(nodeId);
                if (!skipHiddenTags || (!tag.Equals("script", StringComparison.Ordinal) && !tag.Equals("style", StringComparison.Ordinal)))
                {
                    PushChildrenReverse(nodeId, depth + 1, stack, children);
                }
            }
        }
    }

    private void PushChildrenReverse(int nodeId, int childDepth, Stack<(int NodeId, int Depth)> stack, List<int> children)
    {
        if (childDepth > MaxTraversalDepth)
            return;
        children.Clear();
        int child = _firstChild[nodeId];
        while (child >= 0)
        {
            children.Add(child);
            child = _nextSibling[child];
        }
        for (int i = children.Count - 1; i >= 0; i--)
        {
            stack.Push((children[i], childDepth));
        }
    }

    public string GetNormalizedText(int nodeId)
    {
        string raw = GetInnerText(nodeId);
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        var sb = new StringBuilder(raw.Length);
        bool prevWs = true;
        foreach (char c in raw)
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

    public string GetInnerHtml(int nodeId)
    {
        if (_kinds[nodeId] == CompactNodeKind.Text)
        {
            var tsb = new StringBuilder(_sliceLength[nodeId]);
            AppendEscapedText(_charArena.AsSpan(_sliceStart[nodeId], _sliceLength[nodeId]), tsb);
            return tsb.ToString();
        }
        if (_kinds[nodeId] == CompactNodeKind.Comment)
            return string.Empty;

        var sb = new StringBuilder();
        int child = _firstChild[nodeId];
        while (child >= 0)
        {
            AppendOuterHtmlIterative(child, sb);
            child = _nextSibling[child];
        }
        return sb.ToString();
    }

    public string GetOuterHtml(int nodeId)
    {
        if (_kinds[nodeId] == CompactNodeKind.Document)
            return GetInnerHtml(nodeId);
        var sb = new StringBuilder();
        AppendOuterHtmlIterative(nodeId, sb);
        return sb.ToString();
    }

    private void AppendOuterHtmlIterative(int rootId, StringBuilder sb)
    {
        var stack = new Stack<(int NodeId, int Depth, bool IsClose)>();
        var children = new List<int>();
        stack.Push((rootId, 0, false));

        while (stack.Count > 0)
        {
            var (nodeId, depth, isClose) = stack.Pop();
            if (isClose)
            {
                sb.Append("</").Append(GetTagName(nodeId)).Append('>');
                continue;
            }
            if (depth > MaxTraversalDepth)
                continue;

            CompactNodeKind kind = _kinds[nodeId];
            if (kind == CompactNodeKind.Text)
            {
                int parent = _parents[nodeId];
                bool isRaw = parent > 0 && _kinds[parent] == CompactNodeKind.Element && IsRawTextTag(GetTagName(parent));
                ReadOnlySpan<char> text = _charArena.AsSpan(_sliceStart[nodeId], _sliceLength[nodeId]);
                if (isRaw)
                    sb.Append(text);
                else
                    AppendEscapedText(text, sb);
                continue;
            }
            if (kind == CompactNodeKind.Comment)
            {
                sb.Append("<!--");
                string comment = new string(_charArena, _sliceStart[nodeId], _sliceLength[nodeId])
                    .Replace("-->", "--&gt;", StringComparison.Ordinal)
                    .Replace("--!>", "--!&gt;", StringComparison.Ordinal);
                sb.Append(comment);
                sb.Append("-->");
                continue;
            }
            if (kind != CompactNodeKind.Element)
                continue;

            ReadOnlySpan<char> tag = GetTagName(nodeId);
            sb.Append('<').Append(tag);
            int aStart = _attrStart[nodeId];
            int aCount = _attrCount[nodeId];
            for (int i = 0; i < aCount; i++)
            {
                ref readonly CompactAttributeSlice a = ref _attrs[aStart + i];
                sb.Append(' ').Append(_charArena, a.NameStart, a.NameLength);
                if (a.HasValue)
                {
                    sb.Append("=\"");
                    AppendEscapedAttribute(_charArena.AsSpan(a.ValueStart, a.ValueLength), sb);
                    sb.Append('"');
                }
            }
            sb.Append('>');

            if (HtmlTagRules.IsVoidElement(tag))
                continue;

            stack.Push((nodeId, depth, true));
            if (depth + 1 <= MaxTraversalDepth)
            {
                children.Clear();
                int child = _firstChild[nodeId];
                while (child >= 0)
                {
                    children.Add(child);
                    child = _nextSibling[child];
                }
                for (int i = children.Count - 1; i >= 0; i--)
                {
                    stack.Push((children[i], depth + 1, false));
                }
            }
        }
    }

    internal static void AppendEscapedText(ReadOnlySpan<char> text, StringBuilder sb)
    {
        foreach (char ch in text)
        {
            switch (ch)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                default: sb.Append(ch); break;
            }
        }
    }

    internal static void AppendEscapedAttribute(ReadOnlySpan<char> val, StringBuilder sb)
    {
        foreach (char ch in val)
        {
            switch (ch)
            {
                case '&': sb.Append("&amp;"); break;
                case '"': sb.Append("&quot;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                default: sb.Append(ch); break;
            }
        }
    }

    public CompactHtmlNode? QuerySelector(string selector) => QuerySelector(0, selector);
    public IReadOnlyList<CompactHtmlNode> QuerySelectorAll(string selector) => QuerySelectorAll(0, selector);

    public CompactHtmlNode? QuerySelector(int rootNodeId, string selector)
    {
        var compiled = CssSelectorEngine.Compile(selector);
        int match = compiled.MatchFirst(this, rootNodeId);
        return match >= 0 ? new CompactHtmlNode(this, match) : null;
    }

    public IReadOnlyList<CompactHtmlNode> QuerySelectorAll(int rootNodeId, string selector)
    {
        var compiled = CssSelectorEngine.Compile(selector);
        return compiled.MatchAll(this, rootNodeId);
    }

    public IReadOnlyList<CompactHtmlNode> QuerySelectorAll(CompiledCssSelector compiled, int rootNodeId = 0) =>
        compiled.MatchAll(this, rootNodeId);
}
