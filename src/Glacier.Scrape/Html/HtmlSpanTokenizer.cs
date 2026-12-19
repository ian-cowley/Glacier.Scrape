using System.Buffers;
using System.Runtime.CompilerServices;

namespace Glacier.Scrape.Html;

/// <summary>
/// Token categories produced by <see cref="HtmlSpanTokenizer"/> and <see cref="HtmlCharSpanTokenizer"/>.
/// </summary>
public enum HtmlTokenKind : byte
{
    None = 0,
    StartTag = 1,
    EndTag = 2,
    SelfClosingTag = 3,
    Text = 4,
    Comment = 5,
    DocType = 6,
    CData = 7
}

internal enum RawTextMode : byte
{
    None = 0,
    Script = 1,
    Style = 2,
    Textarea = 3,
    Title = 4,
    Xmp = 5
}

/// <summary>
/// HTML5 element classification rules (void elements and rawtext/RCDATA elements).
/// </summary>
public static class HtmlTagRules
{
    /// <summary>
    /// Returns true when <paramref name="tagName"/> is an HTML5 void element that never accepts a closing tag.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsVoidElement(ReadOnlySpan<char> tagName)
    {
        switch (tagName.Length)
        {
            case 2:
                return EqualsAsciiIgnoreCase(tagName, "br")
                    || EqualsAsciiIgnoreCase(tagName, "hr");
            case 3:
                return EqualsAsciiIgnoreCase(tagName, "img")
                    || EqualsAsciiIgnoreCase(tagName, "col")
                    || EqualsAsciiIgnoreCase(tagName, "wbr");
            case 4:
                return EqualsAsciiIgnoreCase(tagName, "meta")
                    || EqualsAsciiIgnoreCase(tagName, "link")
                    || EqualsAsciiIgnoreCase(tagName, "area")
                    || EqualsAsciiIgnoreCase(tagName, "base");
            case 5:
                return EqualsAsciiIgnoreCase(tagName, "input")
                    || EqualsAsciiIgnoreCase(tagName, "embed")
                    || EqualsAsciiIgnoreCase(tagName, "param")
                    || EqualsAsciiIgnoreCase(tagName, "track");
            case 6:
                return EqualsAsciiIgnoreCase(tagName, "source")
                    || EqualsAsciiIgnoreCase(tagName, "keygen");
            default:
                return false;
        }
    }

    /// <summary>
    /// Returns true when <paramref name="tagName"/> is an HTML5 void element.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsVoidElement(ReadOnlySpan<byte> tagName)
    {
        switch (tagName.Length)
        {
            case 2:
                return EqualsAsciiIgnoreCase(tagName, "br"u8)
                    || EqualsAsciiIgnoreCase(tagName, "hr"u8);
            case 3:
                return EqualsAsciiIgnoreCase(tagName, "img"u8)
                    || EqualsAsciiIgnoreCase(tagName, "col"u8)
                    || EqualsAsciiIgnoreCase(tagName, "wbr"u8);
            case 4:
                return EqualsAsciiIgnoreCase(tagName, "meta"u8)
                    || EqualsAsciiIgnoreCase(tagName, "link"u8)
                    || EqualsAsciiIgnoreCase(tagName, "area"u8)
                    || EqualsAsciiIgnoreCase(tagName, "base"u8);
            case 5:
                return EqualsAsciiIgnoreCase(tagName, "input"u8)
                    || EqualsAsciiIgnoreCase(tagName, "embed"u8)
                    || EqualsAsciiIgnoreCase(tagName, "param"u8)
                    || EqualsAsciiIgnoreCase(tagName, "track"u8);
            case 6:
                return EqualsAsciiIgnoreCase(tagName, "source"u8)
                    || EqualsAsciiIgnoreCase(tagName, "keygen"u8);
            default:
                return false;
        }
    }

    internal static RawTextMode GetRawTextMode(ReadOnlySpan<byte> tagName)
    {
        if (tagName.Length == 3 && EqualsAsciiIgnoreCase(tagName, "xmp"u8)) return RawTextMode.Xmp;
        if (tagName.Length == 5)
        {
            if (EqualsAsciiIgnoreCase(tagName, "style"u8)) return RawTextMode.Style;
            if (EqualsAsciiIgnoreCase(tagName, "title"u8)) return RawTextMode.Title;
        }
        if (tagName.Length == 6 && EqualsAsciiIgnoreCase(tagName, "script"u8)) return RawTextMode.Script;
        if (tagName.Length == 8 && EqualsAsciiIgnoreCase(tagName, "textarea"u8)) return RawTextMode.Textarea;
        return RawTextMode.None;
    }

    internal static RawTextMode GetRawTextMode(ReadOnlySpan<char> tagName)
    {
        if (tagName.Length == 3 && EqualsAsciiIgnoreCase(tagName, "xmp")) return RawTextMode.Xmp;
        if (tagName.Length == 5)
        {
            if (EqualsAsciiIgnoreCase(tagName, "style")) return RawTextMode.Style;
            if (EqualsAsciiIgnoreCase(tagName, "title")) return RawTextMode.Title;
        }
        if (tagName.Length == 6 && EqualsAsciiIgnoreCase(tagName, "script")) return RawTextMode.Script;
        if (tagName.Length == 8 && EqualsAsciiIgnoreCase(tagName, "textarea")) return RawTextMode.Textarea;
        return RawTextMode.None;
    }

    internal static ReadOnlySpan<byte> GetClosingNameUtf8(RawTextMode mode) => mode switch
    {
        RawTextMode.Script => "script"u8,
        RawTextMode.Style => "style"u8,
        RawTextMode.Textarea => "textarea"u8,
        RawTextMode.Title => "title"u8,
        RawTextMode.Xmp => "xmp"u8,
        _ => ReadOnlySpan<byte>.Empty
    };

    internal static ReadOnlySpan<char> GetClosingNameUtf16(RawTextMode mode) => mode switch
    {
        RawTextMode.Script => "script",
        RawTextMode.Style => "style",
        RawTextMode.Textarea => "textarea",
        RawTextMode.Title => "title",
        RawTextMode.Xmp => "xmp",
        _ => ReadOnlySpan<char>.Empty
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool EqualsAsciiIgnoreCase(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        if (a.Length != b.Length)
            return false;
        for (int i = 0; i < a.Length; i++)
        {
            byte ba = a[i];
            byte bb = b[i];
            if (ba == bb) continue;
            if ((uint)(ba - 'A') <= ('Z' - 'A')) ba = (byte)(ba + 32);
            if ((uint)(bb - 'A') <= ('Z' - 'A')) bb = (byte)(bb + 32);
            if (ba != bb) return false;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool EqualsAsciiIgnoreCase(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        return a.Equals(b, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Zero-allocation attribute slice over UTF-8 HTML bytes.
/// </summary>
public readonly ref struct HtmlAttributeSpan
{
    public readonly ReadOnlySpan<byte> Name;
    public readonly ReadOnlySpan<byte> Value;
    public readonly bool HasValue;

    public HtmlAttributeSpan(ReadOnlySpan<byte> name, ReadOnlySpan<byte> value, bool hasValue)
    {
        Name = name;
        Value = value;
        HasValue = hasValue;
    }
}

/// <summary>
/// Zero-allocation attribute slice over UTF-16 HTML characters.
/// </summary>
public readonly ref struct HtmlCharAttributeSpan
{
    public readonly ReadOnlySpan<char> Name;
    public readonly ReadOnlySpan<char> Value;
    public readonly bool HasValue;

    public HtmlCharAttributeSpan(ReadOnlySpan<char> name, ReadOnlySpan<char> value, bool hasValue)
    {
        Name = name;
        Value = value;
        HasValue = hasValue;
    }
}

/// <summary>
/// Zero-allocation attribute enumerator over a tag's raw UTF-8 attribute slice.
/// </summary>
public ref struct HtmlAttributeEnumerator
{
    private readonly ReadOnlySpan<byte> _raw;
    private int _pos;

    public HtmlAttributeEnumerator(ReadOnlySpan<byte> raw)
    {
        _raw = raw;
        _pos = 0;
        Current = default;
    }

    public HtmlAttributeSpan Current { get; private set; }

    public HtmlAttributeEnumerator GetEnumerator() => this;

    public bool MoveNext()
    {
        int len = _raw.Length;
        int nameStart;
        while (true)
        {
            while (_pos < len && IsHtmlWhitespace(_raw[_pos]))
                _pos++;

            if (_pos >= len)
                return false;

            nameStart = _pos;
            while (_pos < len && !IsHtmlWhitespace(_raw[_pos]) && _raw[_pos] != '=' && _raw[_pos] != '/')
                _pos++;

            if (_pos != nameStart)
                break;

            _pos++;
        }

        ReadOnlySpan<byte> name = _raw.Slice(nameStart, _pos - nameStart);

        while (_pos < len && IsHtmlWhitespace(_raw[_pos]))
            _pos++;

        if (_pos >= len || _raw[_pos] != '=')
        {
            Current = new HtmlAttributeSpan(name, ReadOnlySpan<byte>.Empty, hasValue: false);
            return true;
        }

        _pos++; // skip '='
        while (_pos < len && IsHtmlWhitespace(_raw[_pos]))
            _pos++;

        if (_pos >= len)
        {
            Current = new HtmlAttributeSpan(name, ReadOnlySpan<byte>.Empty, hasValue: true);
            return true;
        }

        byte quote = _raw[_pos];
        if (quote is (byte)'"' or (byte)'\'')
        {
            _pos++;
            int valStart = _pos;
            int endQuote = _raw[_pos..].IndexOf(quote);
            if (endQuote >= 0)
            {
                ReadOnlySpan<byte> val = _raw.Slice(valStart, endQuote);
                _pos += endQuote + 1;
                Current = new HtmlAttributeSpan(name, val, hasValue: true);
                return true;
            }
            else
            {
                ReadOnlySpan<byte> val = _raw.Slice(valStart);
                _pos = len;
                Current = new HtmlAttributeSpan(name, val, hasValue: true);
                return true;
            }
        }
        else
        {
            int valStart = _pos;
            while (_pos < len && !IsHtmlWhitespace(_raw[_pos]))
                _pos++;
            ReadOnlySpan<byte> val = _raw.Slice(valStart, _pos - valStart);
            Current = new HtmlAttributeSpan(name, val, hasValue: true);
            return true;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsHtmlWhitespace(byte b) =>
        b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f';
}

/// <summary>
/// Zero-allocation attribute enumerator over a tag's raw UTF-16 attribute slice.
/// </summary>
public ref struct HtmlCharAttributeEnumerator
{
    private readonly ReadOnlySpan<char> _raw;
    private int _pos;

    public HtmlCharAttributeEnumerator(ReadOnlySpan<char> raw)
    {
        _raw = raw;
        _pos = 0;
        Current = default;
    }

    public HtmlCharAttributeSpan Current { get; private set; }

    public HtmlCharAttributeEnumerator GetEnumerator() => this;

    public bool MoveNext()
    {
        int len = _raw.Length;
        int nameStart;
        while (true)
        {
            while (_pos < len && IsHtmlWhitespace(_raw[_pos]))
                _pos++;

            if (_pos >= len)
                return false;

            nameStart = _pos;
            while (_pos < len && !IsHtmlWhitespace(_raw[_pos]) && _raw[_pos] != '=' && _raw[_pos] != '/')
                _pos++;

            if (_pos != nameStart)
                break;

            _pos++;
        }

        ReadOnlySpan<char> name = _raw.Slice(nameStart, _pos - nameStart);

        while (_pos < len && IsHtmlWhitespace(_raw[_pos]))
            _pos++;

        if (_pos >= len || _raw[_pos] != '=')
        {
            Current = new HtmlCharAttributeSpan(name, ReadOnlySpan<char>.Empty, hasValue: false);
            return true;
        }

        _pos++; // skip '='
        while (_pos < len && IsHtmlWhitespace(_raw[_pos]))
            _pos++;

        if (_pos >= len)
        {
            Current = new HtmlCharAttributeSpan(name, ReadOnlySpan<char>.Empty, hasValue: true);
            return true;
        }

        char quote = _raw[_pos];
        if (quote is '"' or '\'')
        {
            _pos++;
            int valStart = _pos;
            int endQuote = _raw[_pos..].IndexOf(quote);
            if (endQuote >= 0)
            {
                ReadOnlySpan<char> val = _raw.Slice(valStart, endQuote);
                _pos += endQuote + 1;
                Current = new HtmlCharAttributeSpan(name, val, hasValue: true);
                return true;
            }
            else
            {
                ReadOnlySpan<char> val = _raw.Slice(valStart);
                _pos = len;
                Current = new HtmlCharAttributeSpan(name, val, hasValue: true);
                return true;
            }
        }
        else
        {
            int valStart = _pos;
            while (_pos < len && !IsHtmlWhitespace(_raw[_pos]))
                _pos++;
            ReadOnlySpan<char> val = _raw.Slice(valStart, _pos - valStart);
            Current = new HtmlCharAttributeSpan(name, val, hasValue: true);
            return true;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsHtmlWhitespace(char c) =>
        c is ' ' or '\t' or '\r' or '\n' or '\f';
}

/// <summary>
/// Zero-allocation streaming HTML5 tokenizer over <see cref="ReadOnlySpan{Byte}"/> using <see cref="SearchValues{Byte}"/> SIMD scanning.
/// </summary>
public ref struct HtmlSpanTokenizer
{
    private static readonly SearchValues<byte> LtByte = SearchValues.Create((byte)'<');
    private static readonly SearchValues<byte> TagScanBytes = SearchValues.Create("\"'<>"u8);
    private static readonly SearchValues<byte> NameDelimiterBytes = SearchValues.Create(" \t\r\n\f/>"u8);

    private readonly ReadOnlySpan<byte> _html;
    private int _pos;
    private RawTextMode _rawTextMode;

    public HtmlSpanTokenizer(ReadOnlySpan<byte> html)
    {
        _html = html;
        _pos = 0;
        _rawTextMode = RawTextMode.None;
        Kind = HtmlTokenKind.None;
        Name = ReadOnlySpan<byte>.Empty;
        RawAttributes = ReadOnlySpan<byte>.Empty;
        Value = ReadOnlySpan<byte>.Empty;
        StartOffset = 0;
        Length = 0;
    }

    public HtmlTokenKind Kind { get; private set; }
    public ReadOnlySpan<byte> Name { get; private set; }
    public ReadOnlySpan<byte> RawAttributes { get; private set; }
    public ReadOnlySpan<byte> Value { get; private set; }
    public int StartOffset { get; private set; }
    public int Length { get; private set; }
    public readonly bool IsSelfClosing => Kind == HtmlTokenKind.SelfClosingTag;

    public readonly HtmlAttributeEnumerator EnumerateAttributes() => new(RawAttributes);

    public bool Read()
    {
        if (_pos >= _html.Length)
        {
            Kind = HtmlTokenKind.None;
            Name = ReadOnlySpan<byte>.Empty;
            RawAttributes = ReadOnlySpan<byte>.Empty;
            Value = ReadOnlySpan<byte>.Empty;
            StartOffset = _pos;
            Length = 0;
            return false;
        }

        if (_rawTextMode != RawTextMode.None)
        {
            return ReadRawText(_rawTextMode);
        }

        int start = _pos;
        if (_html[_pos] != '<')
        {
            return ReadText(start);
        }

        // At '<'
        if (_pos + 1 >= _html.Length)
        {
            Kind = HtmlTokenKind.Text;
            Name = ReadOnlySpan<byte>.Empty;
            RawAttributes = ReadOnlySpan<byte>.Empty;
            Value = _html.Slice(_pos, 1);
            StartOffset = _pos;
            Length = 1;
            _pos++;
            return true;
        }

        byte next = _html[_pos + 1];
        if (next == '!')
        {
            return ReadBangConstruct(start);
        }
        if (next == '?')
        {
            return ReadProcessingInstruction(start);
        }
        if (next == '/')
        {
            return ReadEndTag(start);
        }
        if (IsAsciiAlpha(next))
        {
            return ReadStartTag(start);
        }

        // Literal '<' inside text
        return ReadText(start, skipLeadingLt: true);
    }

    private bool ReadText(int start, bool skipLeadingLt = false)
    {
        int scan = skipLeadingLt ? start + 1 : start;
        while (scan < _html.Length)
        {
            int rel = _html[scan..].IndexOfAny(LtByte);
            if (rel < 0)
            {
                scan = _html.Length;
                break;
            }
            scan += rel;
            if (scan + 1 >= _html.Length)
            {
                scan = _html.Length;
                break;
            }
            byte afterLt = _html[scan + 1];
            if (IsAsciiAlpha(afterLt) || afterLt is (byte)'/' or (byte)'!' or (byte)'?')
            {
                break;
            }
            scan++;
        }

        Kind = HtmlTokenKind.Text;
        Name = ReadOnlySpan<byte>.Empty;
        RawAttributes = ReadOnlySpan<byte>.Empty;
        Value = _html.Slice(start, scan - start);
        StartOffset = start;
        Length = scan - start;
        _pos = scan;
        return true;
    }

    private bool ReadRawText(RawTextMode mode)
    {
        ReadOnlySpan<byte> closeName = HtmlTagRules.GetClosingNameUtf8(mode);
        int start = _pos;
        int scan = start;

        while (scan < _html.Length)
        {
            int rel = _html[scan..].IndexOfAny(LtByte);
            if (rel < 0)
            {
                scan = _html.Length;
                break;
            }

            int ltPos = scan + rel;
            if (ltPos + 2 + closeName.Length < _html.Length
                && _html[ltPos + 1] == '/'
                && HtmlTagRules.EqualsAsciiIgnoreCase(_html.Slice(ltPos + 2, closeName.Length), closeName))
            {
                byte afterName = _html[ltPos + 2 + closeName.Length];
                if (afterName is (byte)'>' or (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'/')
                {
                    scan = ltPos;
                    break;
                }
            }
            scan = ltPos + 1;
        }

        _rawTextMode = RawTextMode.None;
        if (scan == start)
        {
            // Empty rawtext body: emit the closing tag directly
            return Read();
        }

        Kind = HtmlTokenKind.Text;
        Name = ReadOnlySpan<byte>.Empty;
        RawAttributes = ReadOnlySpan<byte>.Empty;
        Value = _html.Slice(start, scan - start);
        StartOffset = start;
        Length = scan - start;
        _pos = scan;
        return true;
    }

    private bool ReadStartTag(int start)
    {
        int nameStart = start + 1;
        int relDelim = _html[nameStart..].IndexOfAny(NameDelimiterBytes);
        int nameEnd = relDelim >= 0 ? nameStart + relDelim : _html.Length;
        ReadOnlySpan<byte> name = _html.Slice(nameStart, nameEnd - nameStart);

        // Scan to '>' respecting single/double quoted attribute values
        int scan = nameEnd;
        byte activeQuote = 0;
        while (scan < _html.Length)
        {
            if (activeQuote == 0)
            {
                int rel = _html[scan..].IndexOfAny(TagScanBytes);
                if (rel < 0)
                {
                    scan = _html.Length;
                    break;
                }
                scan += rel;
                byte ch = _html[scan];
                if (ch == '>')
                {
                    break;
                }
                if (ch is (byte)'"' or (byte)'\'')
                {
                    activeQuote = ch;
                }
                scan++;
            }
            else
            {
                int rel = _html[scan..].IndexOf(activeQuote);
                if (rel < 0)
                {
                    scan = _html.Length;
                    break;
                }
                scan += rel + 1;
                activeQuote = 0;
            }
        }

        bool closed = scan < _html.Length && _html[scan] == '>';
        int rawEnd = scan;
        bool selfClosing = false;
        if (rawEnd > nameEnd && _html[rawEnd - 1] == '/')
        {
            selfClosing = true;
            rawEnd--;
        }

        ReadOnlySpan<byte> rawAttrs = rawEnd > nameEnd
            ? _html.Slice(nameEnd, rawEnd - nameEnd)
            : ReadOnlySpan<byte>.Empty;

        int endPos = closed ? scan + 1 : _html.Length;
        bool isVoid = HtmlTagRules.IsVoidElement(name);

        Kind = (selfClosing || isVoid) ? HtmlTokenKind.SelfClosingTag : HtmlTokenKind.StartTag;
        Name = name;
        RawAttributes = rawAttrs;
        Value = ReadOnlySpan<byte>.Empty;
        StartOffset = start;
        Length = endPos - start;
        _pos = endPos;

        if (Kind == HtmlTokenKind.StartTag)
        {
            _rawTextMode = HtmlTagRules.GetRawTextMode(name);
        }

        return true;
    }

    private bool ReadEndTag(int start)
    {
        int nameStart = start + 2;
        if (nameStart >= _html.Length)
        {
            Kind = HtmlTokenKind.Text;
            Name = ReadOnlySpan<byte>.Empty;
            RawAttributes = ReadOnlySpan<byte>.Empty;
            Value = _html.Slice(start);
            StartOffset = start;
            Length = _html.Length - start;
            _pos = _html.Length;
            return true;
        }

        if (!IsAsciiAlpha(_html[nameStart]))
        {
            // Bogus comment `</...`
            int gtRel = _html[nameStart..].IndexOf((byte)'>');
            int endPos = gtRel >= 0 ? nameStart + gtRel + 1 : _html.Length;
            Kind = HtmlTokenKind.Comment;
            Name = ReadOnlySpan<byte>.Empty;
            RawAttributes = ReadOnlySpan<byte>.Empty;
            Value = _html.Slice(nameStart, Math.Max(0, endPos - nameStart - (gtRel >= 0 ? 1 : 0)));
            StartOffset = start;
            Length = endPos - start;
            _pos = endPos;
            return true;
        }

        int relDelim = _html[nameStart..].IndexOfAny(NameDelimiterBytes);
        int nameEnd = relDelim >= 0 ? nameStart + relDelim : _html.Length;
        ReadOnlySpan<byte> name = _html.Slice(nameStart, nameEnd - nameStart);

        int gtOffset = _html[nameEnd..].IndexOf((byte)'>');
        int tagEnd = gtOffset >= 0 ? nameEnd + gtOffset + 1 : _html.Length;

        Kind = HtmlTokenKind.EndTag;
        Name = name;
        RawAttributes = ReadOnlySpan<byte>.Empty;
        Value = ReadOnlySpan<byte>.Empty;
        StartOffset = start;
        Length = tagEnd - start;
        _pos = tagEnd;
        return true;
    }

    private bool ReadBangConstruct(int start)
    {
        // Comment <!-- ... -->
        if (start + 3 < _html.Length && _html[start + 2] == '-' && _html[start + 3] == '-')
        {
            int bodyStart = start + 4;
            int relEnd = _html[bodyStart..].IndexOf("-->"u8);
            int bodyEnd = relEnd >= 0 ? bodyStart + relEnd : _html.Length;
            int endPos = relEnd >= 0 ? bodyEnd + 3 : _html.Length;

            Kind = HtmlTokenKind.Comment;
            Name = ReadOnlySpan<byte>.Empty;
            RawAttributes = ReadOnlySpan<byte>.Empty;
            Value = _html.Slice(bodyStart, bodyEnd - bodyStart);
            StartOffset = start;
            Length = endPos - start;
            _pos = endPos;
            return true;
        }

        // CDATA <![CDATA[ ... ]]>
        if (start + 9 <= _html.Length && _html.Slice(start + 2, 7).SequenceEqual("[CDATA["u8))
        {
            int bodyStart = start + 9;
            int relEnd = _html[bodyStart..].IndexOf("]]>"u8);
            int bodyEnd = relEnd >= 0 ? bodyStart + relEnd : _html.Length;
            int endPos = relEnd >= 0 ? bodyEnd + 3 : _html.Length;

            Kind = HtmlTokenKind.CData;
            Name = ReadOnlySpan<byte>.Empty;
            RawAttributes = ReadOnlySpan<byte>.Empty;
            Value = _html.Slice(bodyStart, bodyEnd - bodyStart);
            StartOffset = start;
            Length = endPos - start;
            _pos = endPos;
            return true;
        }

        // DOCTYPE <!DOCTYPE ...>
        if (start + 9 <= _html.Length && HtmlTagRules.EqualsAsciiIgnoreCase(_html.Slice(start + 2, 7), "doctype"u8))
        {
            int bodyStart = start + 9;
            int gtRel = _html[bodyStart..].IndexOf((byte)'>');
            int bodyEnd = gtRel >= 0 ? bodyStart + gtRel : _html.Length;
            int endPos = gtRel >= 0 ? bodyEnd + 1 : _html.Length;

            Kind = HtmlTokenKind.DocType;
            Name = ReadOnlySpan<byte>.Empty;
            RawAttributes = ReadOnlySpan<byte>.Empty;
            Value = TrimAsciiWhitespace(_html.Slice(bodyStart, bodyEnd - bodyStart));
            StartOffset = start;
            Length = endPos - start;
            _pos = endPos;
            return true;
        }

        // Bogus comment <!...>
        int bogusGt = _html[(start + 2)..].IndexOf((byte)'>');
        int bogusEnd = bogusGt >= 0 ? start + 2 + bogusGt + 1 : _html.Length;
        Kind = HtmlTokenKind.Comment;
        Name = ReadOnlySpan<byte>.Empty;
        RawAttributes = ReadOnlySpan<byte>.Empty;
        Value = _html.Slice(start + 2, Math.Max(0, bogusEnd - (start + 2) - (bogusGt >= 0 ? 1 : 0)));
        StartOffset = start;
        Length = bogusEnd - start;
        _pos = bogusEnd;
        return true;
    }

    private bool ReadProcessingInstruction(int start)
    {
        int bodyStart = start + 2;
        int gtRel = _html[bodyStart..].IndexOf((byte)'>');
        int endPos = gtRel >= 0 ? bodyStart + gtRel + 1 : _html.Length;

        Kind = HtmlTokenKind.Comment;
        Name = ReadOnlySpan<byte>.Empty;
        RawAttributes = ReadOnlySpan<byte>.Empty;
        Value = _html.Slice(bodyStart, Math.Max(0, endPos - bodyStart - (gtRel >= 0 ? 1 : 0)));
        StartOffset = start;
        Length = endPos - start;
        _pos = endPos;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiAlpha(byte b) =>
        (uint)((b | 0x20) - 'a') <= ('z' - 'a');

    private static ReadOnlySpan<byte> TrimAsciiWhitespace(ReadOnlySpan<byte> span)
    {
        int s = 0;
        while (s < span.Length && span[s] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f')
            s++;
        int e = span.Length - 1;
        while (e >= s && span[e] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f')
            e--;
        return s > e ? ReadOnlySpan<byte>.Empty : span.Slice(s, e - s + 1);
    }
}

/// <summary>
/// Zero-allocation streaming HTML5 tokenizer over <see cref="ReadOnlySpan{Char}"/> using <see cref="SearchValues{Char}"/> SIMD scanning.
/// </summary>
public ref struct HtmlCharSpanTokenizer
{
    private static readonly SearchValues<char> LtChar = SearchValues.Create('<');
    private static readonly SearchValues<char> TagScanChars = SearchValues.Create("\"'<>");
    private static readonly SearchValues<char> NameDelimiterChars = SearchValues.Create(" \t\r\n\f/>");

    private readonly ReadOnlySpan<char> _html;
    private int _pos;
    private RawTextMode _rawTextMode;

    public HtmlCharSpanTokenizer(ReadOnlySpan<char> html)
    {
        _html = html;
        _pos = 0;
        _rawTextMode = RawTextMode.None;
        Kind = HtmlTokenKind.None;
        Name = ReadOnlySpan<char>.Empty;
        RawAttributes = ReadOnlySpan<char>.Empty;
        Value = ReadOnlySpan<char>.Empty;
        StartOffset = 0;
        Length = 0;
    }

    public HtmlTokenKind Kind { get; private set; }
    public ReadOnlySpan<char> Name { get; private set; }
    public ReadOnlySpan<char> RawAttributes { get; private set; }
    public ReadOnlySpan<char> Value { get; private set; }
    public int StartOffset { get; private set; }
    public int Length { get; private set; }
    public readonly bool IsSelfClosing => Kind == HtmlTokenKind.SelfClosingTag;

    public readonly HtmlCharAttributeEnumerator EnumerateAttributes() => new(RawAttributes);

    public bool Read()
    {
        if (_pos >= _html.Length)
        {
            Kind = HtmlTokenKind.None;
            Name = ReadOnlySpan<char>.Empty;
            RawAttributes = ReadOnlySpan<char>.Empty;
            Value = ReadOnlySpan<char>.Empty;
            StartOffset = _pos;
            Length = 0;
            return false;
        }

        if (_rawTextMode != RawTextMode.None)
        {
            return ReadRawText(_rawTextMode);
        }

        int start = _pos;
        if (_html[_pos] != '<')
        {
            return ReadText(start);
        }

        if (_pos + 1 >= _html.Length)
        {
            Kind = HtmlTokenKind.Text;
            Name = ReadOnlySpan<char>.Empty;
            RawAttributes = ReadOnlySpan<char>.Empty;
            Value = _html.Slice(_pos, 1);
            StartOffset = _pos;
            Length = 1;
            _pos++;
            return true;
        }

        char next = _html[_pos + 1];
        if (next == '!')
            return ReadBangConstruct(start);
        if (next == '?')
            return ReadProcessingInstruction(start);
        if (next == '/')
            return ReadEndTag(start);
        if (IsAsciiAlpha(next))
            return ReadStartTag(start);

        return ReadText(start, skipLeadingLt: true);
    }

    private bool ReadText(int start, bool skipLeadingLt = false)
    {
        int scan = skipLeadingLt ? start + 1 : start;
        while (scan < _html.Length)
        {
            int rel = _html[scan..].IndexOfAny(LtChar);
            if (rel < 0)
            {
                scan = _html.Length;
                break;
            }
            scan += rel;
            if (scan + 1 >= _html.Length)
            {
                scan = _html.Length;
                break;
            }
            char afterLt = _html[scan + 1];
            if (IsAsciiAlpha(afterLt) || afterLt is '/' or '!' or '?')
            {
                break;
            }
            scan++;
        }

        Kind = HtmlTokenKind.Text;
        Name = ReadOnlySpan<char>.Empty;
        RawAttributes = ReadOnlySpan<char>.Empty;
        Value = _html.Slice(start, scan - start);
        StartOffset = start;
        Length = scan - start;
        _pos = scan;
        return true;
    }

    private bool ReadRawText(RawTextMode mode)
    {
        ReadOnlySpan<char> closeName = HtmlTagRules.GetClosingNameUtf16(mode);
        int start = _pos;
        int scan = start;

        while (scan < _html.Length)
        {
            int rel = _html[scan..].IndexOfAny(LtChar);
            if (rel < 0)
            {
                scan = _html.Length;
                break;
            }

            int ltPos = scan + rel;
            if (ltPos + 2 + closeName.Length < _html.Length
                && _html[ltPos + 1] == '/'
                && _html.Slice(ltPos + 2, closeName.Length).Equals(closeName, StringComparison.OrdinalIgnoreCase))
            {
                char afterName = _html[ltPos + 2 + closeName.Length];
                if (afterName is '>' or ' ' or '\t' or '\r' or '\n' or '\f' or '/')
                {
                    scan = ltPos;
                    break;
                }
            }
            scan = ltPos + 1;
        }

        _rawTextMode = RawTextMode.None;
        if (scan == start)
        {
            return Read();
        }

        Kind = HtmlTokenKind.Text;
        Name = ReadOnlySpan<char>.Empty;
        RawAttributes = ReadOnlySpan<char>.Empty;
        Value = _html.Slice(start, scan - start);
        StartOffset = start;
        Length = scan - start;
        _pos = scan;
        return true;
    }

    private bool ReadStartTag(int start)
    {
        int nameStart = start + 1;
        int relDelim = _html[nameStart..].IndexOfAny(NameDelimiterChars);
        int nameEnd = relDelim >= 0 ? nameStart + relDelim : _html.Length;
        ReadOnlySpan<char> name = _html.Slice(nameStart, nameEnd - nameStart);

        int scan = nameEnd;
        char activeQuote = '\0';
        while (scan < _html.Length)
        {
            if (activeQuote == '\0')
            {
                int rel = _html[scan..].IndexOfAny(TagScanChars);
                if (rel < 0)
                {
                    scan = _html.Length;
                    break;
                }
                scan += rel;
                char ch = _html[scan];
                if (ch == '>')
                    break;
                if (ch is '"' or '\'')
                    activeQuote = ch;
                scan++;
            }
            else
            {
                int rel = _html[scan..].IndexOf(activeQuote);
                if (rel < 0)
                {
                    scan = _html.Length;
                    break;
                }
                scan += rel + 1;
                activeQuote = '\0';
            }
        }

        bool closed = scan < _html.Length && _html[scan] == '>';
        int rawEnd = scan;
        bool selfClosing = false;
        if (rawEnd > nameEnd && _html[rawEnd - 1] == '/')
        {
            selfClosing = true;
            rawEnd--;
        }

        ReadOnlySpan<char> rawAttrs = rawEnd > nameEnd
            ? _html.Slice(nameEnd, rawEnd - nameEnd)
            : ReadOnlySpan<char>.Empty;

        int endPos = closed ? scan + 1 : _html.Length;
        bool isVoid = HtmlTagRules.IsVoidElement(name);

        Kind = (selfClosing || isVoid) ? HtmlTokenKind.SelfClosingTag : HtmlTokenKind.StartTag;
        Name = name;
        RawAttributes = rawAttrs;
        Value = ReadOnlySpan<char>.Empty;
        StartOffset = start;
        Length = endPos - start;
        _pos = endPos;

        if (Kind == HtmlTokenKind.StartTag)
            _rawTextMode = HtmlTagRules.GetRawTextMode(name);

        return true;
    }

    private bool ReadEndTag(int start)
    {
        int nameStart = start + 2;
        if (nameStart >= _html.Length)
        {
            Kind = HtmlTokenKind.Text;
            Name = ReadOnlySpan<char>.Empty;
            RawAttributes = ReadOnlySpan<char>.Empty;
            Value = _html.Slice(start);
            StartOffset = start;
            Length = _html.Length - start;
            _pos = _html.Length;
            return true;
        }

        if (!IsAsciiAlpha(_html[nameStart]))
        {
            int gtRel = _html[nameStart..].IndexOf('>');
            int endPos = gtRel >= 0 ? nameStart + gtRel + 1 : _html.Length;
            Kind = HtmlTokenKind.Comment;
            Name = ReadOnlySpan<char>.Empty;
            RawAttributes = ReadOnlySpan<char>.Empty;
            Value = _html.Slice(nameStart, Math.Max(0, endPos - nameStart - (gtRel >= 0 ? 1 : 0)));
            StartOffset = start;
            Length = endPos - start;
            _pos = endPos;
            return true;
        }

        int relDelim = _html[nameStart..].IndexOfAny(NameDelimiterChars);
        int nameEnd = relDelim >= 0 ? nameStart + relDelim : _html.Length;
        ReadOnlySpan<char> name = _html.Slice(nameStart, nameEnd - nameStart);

        int gtOffset = _html[nameEnd..].IndexOf('>');
        int tagEnd = gtOffset >= 0 ? nameEnd + gtOffset + 1 : _html.Length;

        Kind = HtmlTokenKind.EndTag;
        Name = name;
        RawAttributes = ReadOnlySpan<char>.Empty;
        Value = ReadOnlySpan<char>.Empty;
        StartOffset = start;
        Length = tagEnd - start;
        _pos = tagEnd;
        return true;
    }

    private bool ReadBangConstruct(int start)
    {
        if (start + 3 < _html.Length && _html[start + 2] == '-' && _html[start + 3] == '-')
        {
            int bodyStart = start + 4;
            int relEnd = _html[bodyStart..].IndexOf("-->");
            int bodyEnd = relEnd >= 0 ? bodyStart + relEnd : _html.Length;
            int endPos = relEnd >= 0 ? bodyEnd + 3 : _html.Length;

            Kind = HtmlTokenKind.Comment;
            Name = ReadOnlySpan<char>.Empty;
            RawAttributes = ReadOnlySpan<char>.Empty;
            Value = _html.Slice(bodyStart, bodyEnd - bodyStart);
            StartOffset = start;
            Length = endPos - start;
            _pos = endPos;
            return true;
        }

        if (start + 9 <= _html.Length && _html.Slice(start + 2, 7).SequenceEqual("[CDATA["))
        {
            int bodyStart = start + 9;
            int relEnd = _html[bodyStart..].IndexOf("]]>");
            int bodyEnd = relEnd >= 0 ? bodyStart + relEnd : _html.Length;
            int endPos = relEnd >= 0 ? bodyEnd + 3 : _html.Length;

            Kind = HtmlTokenKind.CData;
            Name = ReadOnlySpan<char>.Empty;
            RawAttributes = ReadOnlySpan<char>.Empty;
            Value = _html.Slice(bodyStart, bodyEnd - bodyStart);
            StartOffset = start;
            Length = endPos - start;
            _pos = endPos;
            return true;
        }

        if (start + 9 <= _html.Length && _html.Slice(start + 2, 7).Equals("doctype", StringComparison.OrdinalIgnoreCase))
        {
            int bodyStart = start + 9;
            int gtRel = _html[bodyStart..].IndexOf('>');
            int bodyEnd = gtRel >= 0 ? bodyStart + gtRel : _html.Length;
            int endPos = gtRel >= 0 ? bodyEnd + 1 : _html.Length;

            Kind = HtmlTokenKind.DocType;
            Name = ReadOnlySpan<char>.Empty;
            RawAttributes = ReadOnlySpan<char>.Empty;
            Value = _html.Slice(bodyStart, bodyEnd - bodyStart).Trim();
            StartOffset = start;
            Length = endPos - start;
            _pos = endPos;
            return true;
        }

        int bogusGt = _html[(start + 2)..].IndexOf('>');
        int bogusEnd = bogusGt >= 0 ? start + 2 + bogusGt + 1 : _html.Length;
        Kind = HtmlTokenKind.Comment;
        Name = ReadOnlySpan<char>.Empty;
        RawAttributes = ReadOnlySpan<char>.Empty;
        Value = _html.Slice(start + 2, Math.Max(0, bogusEnd - (start + 2) - (bogusGt >= 0 ? 1 : 0)));
        StartOffset = start;
        Length = bogusEnd - start;
        _pos = bogusEnd;
        return true;
    }

    private bool ReadProcessingInstruction(int start)
    {
        int bodyStart = start + 2;
        int gtRel = _html[bodyStart..].IndexOf('>');
        int endPos = gtRel >= 0 ? bodyStart + gtRel + 1 : _html.Length;

        Kind = HtmlTokenKind.Comment;
        Name = ReadOnlySpan<char>.Empty;
        RawAttributes = ReadOnlySpan<char>.Empty;
        Value = _html.Slice(bodyStart, Math.Max(0, endPos - bodyStart - (gtRel >= 0 ? 1 : 0)));
        StartOffset = start;
        Length = endPos - start;
        _pos = endPos;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiAlpha(char c) =>
        (uint)((c | 0x20) - 'a') <= ('z' - 'a');
}
