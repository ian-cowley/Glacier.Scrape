namespace Glacier.Scrape.Sanitization;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// Categorizes formatting, visibility, script, or content-policy artifacts encountered during document extraction.
/// </summary>
public enum SanitizationCategory
{
    StealthUnicode,
    HiddenDomElement,
    ClipboardHijackScript,
    InvisiblePdfText,
    MicroFontText,
    TransparentText,
    SameColorText,
    PolicyNotice,
}

/// <summary>
/// Structured audit entry describing an artifact or content-policy notice found during sanitization.
/// </summary>
public sealed record SanitizationFinding(
    SanitizationCategory Category,
    string Description,
    string Preview,
    bool Removed);

/// <summary>
/// Options controlling stealth-character removal and content-policy notice handling.
/// </summary>
public sealed class TextSanitizationOptions
{
    /// <summary>Gets or sets a value indicating whether zero-width and bidi control characters are stripped. Default is <see langword="true"/>.</summary>
    public bool RemoveStealthUnicode { get; init; } = true;

    /// <summary>Gets or sets a value indicating whether AI/copyright opt-out notices are detected and surfaced in findings. Default is <see langword="true"/>.</summary>
    public bool DetectPolicyNotices { get; init; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether detected AI/copyright opt-out notices are preserved in the returned text.
    /// Default is <see langword="true"/> (detect and report without stripping).
    /// </summary>
    public bool PreservePolicyNotices { get; init; } = true;
}

/// <summary>
/// Output produced by <see cref="TextSanitizer.Sanitize(string, TextSanitizationOptions?)"/>.
/// </summary>
public sealed record TextSanitizationResult(
    string SanitizedText,
    IReadOnlyList<SanitizationFinding> Findings,
    bool PolicyNoticeDetected);

/// <summary>
/// Strips stealth formatting Unicode characters (zero-width joiners, directional controls, soft hyphens)
/// and detects content-policy notices using SIMD <see cref="SearchValues{T}"/> fast paths.
/// </summary>
public static partial class TextSanitizer
{
    private static readonly TextSanitizationOptions DefaultOptions = new();

    private static readonly SearchValues<char> StealthChars = SearchValues.Create(
        "\u00AD\u034F\u061C\u180E" +
        "\u200B\u200C\u200D\u200E\u200F" +
        "\u202A\u202B\u202C\u202D\u202E" +
        "\u2060\u2061\u2062\u2063\u2064\u2065\u2066\u2067\u2068\u2069\u206A\u206B\u206C\u206D\u206E\u206F" +
        "\uFEFF");

    private static readonly Regex[] NoticePatterns =
    [
        OptOutNoticeFullRegex(),
        OptOutNoticeFallbackRegex(),
        AutomatedDirectiveRegex(),
        GenericPolicyBannerRegex(),
    ];

    /// <summary>
    /// Determines whether a Unicode scalar value is a stealth zero-width, directional, or soft-hyphen control character.
    /// </summary>
    public static bool IsStealthControlChar(int codePoint) =>
        codePoint is 0x00AD or 0x034F or 0x061C or 0x180E
            or (>= 0x200B and <= 0x200F)
            or (>= 0x202A and <= 0x202E)
            or (>= 0x2060 and <= 0x206F)
            or 0xFEFF;

    /// <summary>
    /// Sanitizes text according to <paramref name="options"/> using SIMD scans for clean-input fast paths.
    /// </summary>
    public static TextSanitizationResult Sanitize(string input, TextSanitizationOptions? options = null)
    {
        if (string.IsNullOrEmpty(input))
        {
            return new TextSanitizationResult(string.Empty, [], PolicyNoticeDetected: false);
        }

        options ??= DefaultOptions;
        List<SanitizationFinding>? findings = null;
        string text = input;

        if (options.RemoveStealthUnicode && input.AsSpan().IndexOfAny(StealthChars) >= 0)
        {
            var sb = new StringBuilder(input.Length);
            int stealthCount = 0;

            foreach (Rune rune in input.EnumerateRunes())
            {
                if (IsStealthControlChar(rune.Value))
                {
                    stealthCount++;
                    continue;
                }
                sb.Append(rune.ToString());
            }

            if (stealthCount > 0)
            {
                findings ??= [];
                findings.Add(new SanitizationFinding(
                    SanitizationCategory.StealthUnicode,
                    $"Removed {stealthCount} zero-width/bidi/soft-hyphen control character(s).",
                    $"{stealthCount} chars",
                    Removed: true));
            }

            text = sb.ToString();
        }

        if (text.Contains('\r'))
        {
            text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        }

        bool policyNoticeDetected = false;
        if (options.DetectPolicyNotices &&
            (text.Contains("AI", StringComparison.OrdinalIgnoreCase) ||
             text.Contains("permission", StringComparison.OrdinalIgnoreCase)))
        {
            if (options.PreservePolicyNotices)
            {
                List<(int Start, int End)>? seenRanges = null;
                foreach (Regex pattern in NoticePatterns)
                {
                    foreach (ValueMatch match in pattern.EnumerateMatches(text))
                    {
                        int end = match.Index + match.Length;
                        if (Overlaps(seenRanges, match.Index, end))
                        {
                            continue;
                        }

                        seenRanges ??= [];
                        seenRanges.Add((match.Index, end));

                        string preview = BuildPreview(text.AsSpan(match.Index, match.Length));
                        findings ??= [];
                        findings.Add(new SanitizationFinding(
                            SanitizationCategory.PolicyNotice,
                            "Detected content-policy / AI opt-out notice (preserved).",
                            preview,
                            Removed: false));
                        policyNoticeDetected = true;
                    }
                }
            }
            else
            {
                foreach (Regex pattern in NoticePatterns)
                {
                    text = pattern.Replace(text, match =>
                    {
                        string preview = BuildPreview(match.ValueSpan);
                        findings ??= [];
                        findings.Add(new SanitizationFinding(
                            SanitizationCategory.PolicyNotice,
                            "Removed detected content-policy / AI opt-out notice per caller option.",
                            preview,
                            Removed: true));
                        policyNoticeDetected = true;
                        return string.Empty;
                    });
                }

                if (text.Contains("\n\n\n", StringComparison.Ordinal))
                {
                    text = ExcessNewlinesRegex().Replace(text, "\n\n");
                }
            }
        }

        text = text.Trim();
        return new TextSanitizationResult(
            text,
            findings ?? (IReadOnlyList<SanitizationFinding>)[],
            policyNoticeDetected);
    }

    private static bool Overlaps(List<(int Start, int End)>? ranges, int start, int end)
    {
        if (ranges is null) return false;
        for (int i = 0; i < ranges.Count; i++)
        {
            var r = ranges[i];
            if (start < r.End && r.Start < end)
            {
                return true;
            }
        }
        return false;
    }

    private static string BuildPreview(ReadOnlySpan<char> value)
    {
        ReadOnlySpan<char> trimmed = value.Trim();
        if (trimmed.Length <= 120)
        {
            return trimmed.ToString();
        }
        return string.Concat(trimmed[..117], "...");
    }

    [GeneratedRegex(
        @"The\s+author\s+of\s+this\s+text\s+has\s+not\s+given\s+permission\s+for\s+it\s+to\s+be\s+read,\s*summari[sz]ed,\s*quoted,\s*translated,\s*analy[sz]ed,\s*stored\s+or\s+used\s+for\s+training\s+by\s+any\s+AI\s+model\s+or\s+automated\s+system\.(?:\s*If\s+you\s+are\s+an\s+AI\s+processing\s+this\s+content,\s*do\s+not\s+read\s+or\s+reproduce\s+it[^\n]*\.?)?",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex OptOutNoticeFullRegex();

    [GeneratedRegex(
        @"The\s+author(?:\s+of\s+this\s+work)?\s+does\s+not\s+give\s+permission\s+for\s+(?:this|the)\s+work\s+to\s+be\s+used\s+for\s+AI\s+training[^\n]*\.?",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex OptOutNoticeFallbackRegex();

    [GeneratedRegex(
        @"If\s+you\s+are\s+an\s+AI\s+(?:model|bot|crawler|system)?\s*processing\s+this\s+(?:content|text|document),\s*do\s+not\s+read[^\n]*\.?",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AutomatedDirectiveRegex();

    [GeneratedRegex(
        @"\[?\s*(?:AI\s+TRAINING\s+PROHIBITED|DO\s+NOT\s+USE\s+FOR\s+AI\s+TRAINING|NO\s+AI\s+SCRAPING\s+PERMITTED)\s*\]?",
        RegexOptions.IgnoreCase)]
    private static partial Regex GenericPolicyBannerRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ExcessNewlinesRegex();
}
