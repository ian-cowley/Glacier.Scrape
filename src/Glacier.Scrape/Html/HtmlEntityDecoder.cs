using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace Glacier.Scrape.Html;

/// <summary>
/// Zero-allocation HTML5 named and numeric character reference decoder.
/// </summary>
public static class HtmlEntityDecoder
{
    private static readonly SearchValues<byte> AmpersandByte = SearchValues.Create((byte)'&');
    private static readonly SearchValues<char> AmpersandChar = SearchValues.Create('&');

    /// <summary>
    /// Decodes HTML entities from UTF-8 <paramref name="input"/> into <paramref name="destination"/> with zero heap allocations.
    /// </summary>
    public static int Decode(ReadOnlySpan<byte> input, Span<byte> destination)
    {
        if (input.IsEmpty)
            return 0;

        int firstAmp = input.IndexOfAny(AmpersandByte);
        if (firstAmp < 0)
        {
            input.CopyTo(destination);
            return input.Length;
        }

        int srcPos = 0;
        int dstPos = 0;
        Span<byte> utf8Buf = stackalloc byte[4];

        while (srcPos < input.Length)
        {
            int relAmp = input[srcPos..].IndexOfAny(AmpersandByte);
            if (relAmp < 0)
            {
                int rem = input.Length - srcPos;
                input.Slice(srcPos, rem).CopyTo(destination.Slice(dstPos));
                dstPos += rem;
                break;
            }

            if (relAmp > 0)
            {
                input.Slice(srcPos, relAmp).CopyTo(destination.Slice(dstPos));
                dstPos += relAmp;
                srcPos += relAmp;
            }

            // srcPos points to '&'
            int searchLen = Math.Min(32, input.Length - srcPos - 1);
            if (searchLen > 0)
            {
                ReadOnlySpan<byte> window = input.Slice(srcPos + 1, searchLen);
                int semi = window.IndexOf((byte)';');
                if (semi > 0 && TryDecodeEntityUtf8(window[..semi], out Rune rune))
                {
                    int written = rune.EncodeToUtf8(utf8Buf);
                    utf8Buf[..written].CopyTo(destination.Slice(dstPos));
                    dstPos += written;
                    srcPos += 1 + semi + 1;
                    continue;
                }
            }

            destination[dstPos++] = (byte)'&';
            srcPos++;
        }

        return dstPos;
    }

    /// <summary>
    /// Decodes HTML entities from UTF-16 <paramref name="input"/> into <paramref name="destination"/> with zero heap allocations.
    /// </summary>
    public static int Decode(ReadOnlySpan<char> input, Span<char> destination)
    {
        if (input.IsEmpty)
            return 0;

        int firstAmp = input.IndexOfAny(AmpersandChar);
        if (firstAmp < 0)
        {
            input.CopyTo(destination);
            return input.Length;
        }

        int srcPos = 0;
        int dstPos = 0;
        Span<char> utf16Buf = stackalloc char[2];

        while (srcPos < input.Length)
        {
            int relAmp = input[srcPos..].IndexOfAny(AmpersandChar);
            if (relAmp < 0)
            {
                int rem = input.Length - srcPos;
                input.Slice(srcPos, rem).CopyTo(destination.Slice(dstPos));
                dstPos += rem;
                break;
            }

            if (relAmp > 0)
            {
                input.Slice(srcPos, relAmp).CopyTo(destination.Slice(dstPos));
                dstPos += relAmp;
                srcPos += relAmp;
            }

            int searchLen = Math.Min(32, input.Length - srcPos - 1);
            if (searchLen > 0)
            {
                ReadOnlySpan<char> window = input.Slice(srcPos + 1, searchLen);
                int semi = window.IndexOf(';');
                if (semi > 0 && TryDecodeEntity(window[..semi], out Rune rune))
                {
                    int written = rune.EncodeToUtf16(utf16Buf);
                    utf16Buf[..written].CopyTo(destination.Slice(dstPos));
                    dstPos += written;
                    srcPos += 1 + semi + 1;
                    continue;
                }
            }

            destination[dstPos++] = '&';
            srcPos++;
        }

        return dstPos;
    }

    /// <summary>
    /// Decodes HTML entities into a managed string (fast-path zero-copy check when no '&amp;' is present).
    /// </summary>
    public static string DecodeToString(ReadOnlySpan<char> input)
    {
        if (input.IsEmpty)
            return string.Empty;
        if (input.IndexOf('&') < 0)
            return input.ToString();

        char[]? rented = null;
        Span<char> buf = input.Length <= 512
            ? stackalloc char[512]
            : (rented = ArrayPool<char>.Shared.Rent(input.Length));
        try
        {
            int len = Decode(input, buf);
            return new string(buf[..len]);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Attempts to decode an entity body (between '&amp;' and ';') into a Unicode <see cref="Rune"/>.
    /// </summary>
    public static bool TryDecodeEntity(ReadOnlySpan<char> body, out Rune rune)
    {
        if (body.IsEmpty)
        {
            rune = default;
            return false;
        }

        if (body[0] == '#')
        {
            return TryDecodeNumeric(body[1..], out rune);
        }

        return TryDecodeNamed(body, out rune);
    }

    private static bool TryDecodeEntityUtf8(ReadOnlySpan<byte> body, out Rune rune)
    {
        if (body.IsEmpty || body.Length > 30)
        {
            rune = default;
            return false;
        }

        Span<char> chars = stackalloc char[32];
        for (int i = 0; i < body.Length; i++)
        {
            byte b = body[i];
            if (b >= 0x80)
            {
                rune = default;
                return false;
            }
            chars[i] = (char)b;
        }

        return TryDecodeEntity(chars[..body.Length], out rune);
    }

    private static bool TryDecodeNumeric(ReadOnlySpan<char> digits, out Rune rune)
    {
        if (digits.IsEmpty)
        {
            rune = default;
            return false;
        }

        uint codePoint = 0;
        if (digits[0] is 'x' or 'X')
        {
            ReadOnlySpan<char> hex = digits[1..];
            if (hex.IsEmpty)
            {
                rune = default;
                return false;
            }
            for (int i = 0; i < hex.Length; i++)
            {
                char c = hex[i];
                uint val;
                if (c is >= '0' and <= '9') val = (uint)(c - '0');
                else if (c is >= 'a' and <= 'f') val = (uint)(c - 'a' + 10);
                else if (c is >= 'A' and <= 'F') val = (uint)(c - 'A' + 10);
                else
                {
                    rune = default;
                    return false;
                }
                if (codePoint <= 0x10FFFF)
                    codePoint = (codePoint << 4) | val;
            }
        }
        else
        {
            for (int i = 0; i < digits.Length; i++)
            {
                char c = digits[i];
                if (c is < '0' or > '9')
                {
                    rune = default;
                    return false;
                }
                if (codePoint <= 0x10FFFF)
                    codePoint = codePoint * 10 + (uint)(c - '0');
            }
        }

        if (codePoint == 0 || codePoint > 0x10FFFF || (codePoint >= 0xD800 && codePoint <= 0xDFFF))
        {
            rune = Rune.ReplacementChar;
            return true;
        }

        rune = new Rune(codePoint);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryDecodeNamed(ReadOnlySpan<char> name, out Rune rune)
    {
        switch (name.Length)
        {
            case 2:
                if (name.SequenceEqual("lt")) { rune = new Rune('<'); return true; }
                if (name.SequenceEqual("gt")) { rune = new Rune('>'); return true; }
                if (name.SequenceEqual("LT")) { rune = new Rune('<'); return true; }
                if (name.SequenceEqual("GT")) { rune = new Rune('>'); return true; }
                break;
            case 3:
                if (name.SequenceEqual("amp")) { rune = new Rune('&'); return true; }
                if (name.SequenceEqual("AMP")) { rune = new Rune('&'); return true; }
                if (name.SequenceEqual("reg")) { rune = new Rune('\u00AE'); return true; }
                if (name.SequenceEqual("deg")) { rune = new Rune('\u00B0'); return true; }
                if (name.SequenceEqual("yen")) { rune = new Rune('\u00A5'); return true; }
                break;
            case 4:
                if (name.SequenceEqual("quot")) { rune = new Rune('"'); return true; }
                if (name.SequenceEqual("QUOT")) { rune = new Rune('"'); return true; }
                if (name.SequenceEqual("apos")) { rune = new Rune('\''); return true; }
                if (name.SequenceEqual("nbsp")) { rune = new Rune('\u00A0'); return true; }
                if (name.SequenceEqual("copy")) { rune = new Rune('\u00A9'); return true; }
                if (name.SequenceEqual("euro")) { rune = new Rune('\u20AC'); return true; }
                if (name.SequenceEqual("cent")) { rune = new Rune('\u00A2'); return true; }
                if (name.SequenceEqual("sect")) { rune = new Rune('\u00A7'); return true; }
                if (name.SequenceEqual("para")) { rune = new Rune('\u00B6'); return true; }
                if (name.SequenceEqual("bull")) { rune = new Rune('\u2022'); return true; }
                if (name.SequenceEqual("rarr")) { rune = new Rune('\u2192'); return true; }
                if (name.SequenceEqual("larr")) { rune = new Rune('\u2190'); return true; }
                if (name.SequenceEqual("uarr")) { rune = new Rune('\u2191'); return true; }
                if (name.SequenceEqual("darr")) { rune = new Rune('\u2193'); return true; }
                if (name.SequenceEqual("harr")) { rune = new Rune('\u2194'); return true; }
                if (name.SequenceEqual("plus")) { rune = new Rune('+'); return true; }
                break;
            case 5:
                if (name.SequenceEqual("mdash")) { rune = new Rune('\u2014'); return true; }
                if (name.SequenceEqual("ndash")) { rune = new Rune('\u2013'); return true; }
                if (name.SequenceEqual("lsquo")) { rune = new Rune('\u2018'); return true; }
                if (name.SequenceEqual("rsquo")) { rune = new Rune('\u2019'); return true; }
                if (name.SequenceEqual("ldquo")) { rune = new Rune('\u201C'); return true; }
                if (name.SequenceEqual("rdquo")) { rune = new Rune('\u201D'); return true; }
                if (name.SequenceEqual("laquo")) { rune = new Rune('\u00AB'); return true; }
                if (name.SequenceEqual("raquo")) { rune = new Rune('\u00BB'); return true; }
                if (name.SequenceEqual("times")) { rune = new Rune('\u00D7'); return true; }
                if (name.SequenceEqual("pound")) { rune = new Rune('\u00A3'); return true; }
                if (name.SequenceEqual("trade")) { rune = new Rune('\u2122'); return true; }
                if (name.SequenceEqual("minus")) { rune = new Rune('\u2212'); return true; }
                if (name.SequenceEqual("micro")) { rune = new Rune('\u00B5'); return true; }
                if (name.SequenceEqual("rsquo")) { rune = new Rune('\u2019'); return true; }
                break;
            case 6:
                if (name.SequenceEqual("hellip")) { rune = new Rune('\u2026'); return true; }
                if (name.SequenceEqual("divide")) { rune = new Rune('\u00F7'); return true; }
                if (name.SequenceEqual("plusmn")) { rune = new Rune('\u00B1'); return true; }
                if (name.SequenceEqual("middot")) { rune = new Rune('\u00B7'); return true; }
                if (name.SequenceEqual("frac12")) { rune = new Rune('\u00BD'); return true; }
                if (name.SequenceEqual("frac14")) { rune = new Rune('\u00BC'); return true; }
                if (name.SequenceEqual("frac34")) { rune = new Rune('\u00BE'); return true; }
                if (name.SequenceEqual("lsaquo")) { rune = new Rune('\u2039'); return true; }
                if (name.SequenceEqual("rsaquo")) { rune = new Rune('\u203A'); return true; }
                if (name.SequenceEqual("equals")) { rune = new Rune('='); return true; }
                if (name.SequenceEqual("commat")) { rune = new Rune('@'); return true; }
                if (name.SequenceEqual("numsp;")) { rune = new Rune('\u2007'); return true; }
                break;
            case 7:
                if (name.SequenceEqual("lbrack;")) { rune = new Rune('['); return true; }
                break;
        }

        // Additional common HTML5 entities
        if (name.SequenceEqual("thinsp")) { rune = new Rune('\u2009'); return true; }
        if (name.SequenceEqual("ensp")) { rune = new Rune('\u2002'); return true; }
        if (name.SequenceEqual("emsp")) { rune = new Rune('\u2003'); return true; }
        if (name.SequenceEqual("zwj")) { rune = new Rune('\u200D'); return true; }
        if (name.SequenceEqual("zwnj")) { rune = new Rune('\u200C'); return true; }
        if (name.SequenceEqual("shy")) { rune = new Rune('\u00AD'); return true; }
        if (name.SequenceEqual("check")) { rune = new Rune('\u2713'); return true; }
        if (name.SequenceEqual("cross")) { rune = new Rune('\u2717'); return true; }
        if (name.SequenceEqual("starf")) { rune = new Rune('\u2605'); return true; }
        if (name.SequenceEqual("star")) { rune = new Rune('\u2606'); return true; }
        if (name.SequenceEqual("lpar")) { rune = new Rune('('); return true; }
        if (name.SequenceEqual("rpar")) { rune = new Rune(')'); return true; }
        if (name.SequenceEqual("lsqb")) { rune = new Rune('['); return true; }
        if (name.SequenceEqual("rsqb")) { rune = new Rune(']'); return true; }
        if (name.SequenceEqual("lcub")) { rune = new Rune('{'); return true; }
        if (name.SequenceEqual("rcub")) { rune = new Rune('}'); return true; }
        if (name.SequenceEqual("sol")) { rune = new Rune('/'); return true; }
        if (name.SequenceEqual("bsol")) { rune = new Rune('\\'); return true; }
        if (name.SequenceEqual("colon")) { rune = new Rune(':'); return true; }
        if (name.SequenceEqual("semi")) { rune = new Rune(';'); return true; }
        if (name.SequenceEqual("comma")) { rune = new Rune(','); return true; }
        if (name.SequenceEqual("period")) { rune = new Rune('.'); return true; }
        if (name.SequenceEqual("excl")) { rune = new Rune('!'); return true; }
        if (name.SequenceEqual("quest")) { rune = new Rune('?'); return true; }
        if (name.SequenceEqual("num")) { rune = new Rune('#'); return true; }
        if (name.SequenceEqual("percnt")) { rune = new Rune('%'); return true; }
        if (name.SequenceEqual("ast")) { rune = new Rune('*'); return true; }
        if (name.SequenceEqual("lowbar")) { rune = new Rune('_'); return true; }
        if (name.SequenceEqual("verbar")) { rune = new Rune('|'); return true; }

        rune = default;
        return false;
    }
}
