using System.Collections.Concurrent;
using Glacier.Scrape.Dom;

namespace Glacier.Scrape.Selectors;

/// <summary>
/// Thrown when a CSS selector expression has invalid syntax.
/// </summary>
public sealed class CssSelectorException : FormatException
{
    public int Position { get; }

    public CssSelectorException(string message, int position)
        : base($"{message} (at position {position})")
    {
        Position = position;
    }
}

internal enum CombinatorKind : byte
{
    None = 0,
    Descendant = 1,
    Child = 2,
    AdjacentSibling = 3,
    GeneralSibling = 4
}

internal enum AttributeMatchOp : byte
{
    Exists = 0,
    Equals = 1,
    Prefix = 2,
    Suffix = 3,
    Substring = 4,
    WhitespaceWord = 5,
    DashPrefix = 6
}

internal readonly struct AttributeCondition
{
    public readonly string Name;
    public readonly string Value;
    public readonly AttributeMatchOp Op;
    public readonly bool IgnoreCase;

    public AttributeCondition(string name, string value, AttributeMatchOp op, bool ignoreCase)
    {
        Name = name;
        Value = value;
        Op = op;
        IgnoreCase = ignoreCase;
    }
}

internal enum PseudoKind : byte
{
    FirstChild = 0,
    LastChild = 1,
    OnlyChild = 2,
    NthChild = 3,
    Empty = 4,
    Not = 5
}

internal readonly struct PseudoCondition
{
    public readonly PseudoKind Kind;
    public readonly int NthA;
    public readonly int NthB;
    public readonly CompiledCssSelector? NotSelector;

    public PseudoCondition(PseudoKind kind, int nthA = 0, int nthB = 0, CompiledCssSelector? notSelector = null)
    {
        Kind = kind;
        NthA = nthA;
        NthB = nthB;
        NotSelector = notSelector;
    }
}

internal sealed class CompoundSelector
{
    public string? TagName; // null or "*" means universal
    public string? Id;
    public string[] Classes = Array.Empty<string>();
    public AttributeCondition[] Attributes = Array.Empty<AttributeCondition>();
    public PseudoCondition[] Pseudos = Array.Empty<PseudoCondition>();
}

internal sealed class SelectorStep
{
    public readonly CompoundSelector Compound;
    public CombinatorKind CombinatorToNext;

    public SelectorStep(CompoundSelector compound, CombinatorKind combinatorToNext = CombinatorKind.None)
    {
        Compound = compound;
        CombinatorToNext = combinatorToNext;
    }
}

internal sealed class ComplexSelector
{
    public readonly SelectorStep[] Steps;

    public ComplexSelector(SelectorStep[] steps)
    {
        Steps = steps;
    }
}

/// <summary>
/// Pre-compiled CSS selector list capable of matching <see cref="CompactHtmlDocument"/> nodes in document order.
/// </summary>
public sealed class CompiledCssSelector
{
    private readonly ComplexSelector[] _branches;

    public string RawSelector { get; }

    internal CompiledCssSelector(string rawSelector, ComplexSelector[] branches)
    {
        RawSelector = rawSelector;
        _branches = branches;
    }

    /// <summary>
    /// Returns true if the given element node matches any branch of this selector.
    /// </summary>
    public bool Matches(CompactHtmlDocument doc, int nodeId)
    {
        if (doc.GetKind(nodeId) != CompactNodeKind.Element)
            return false;

        for (int i = 0; i < _branches.Length; i++)
        {
            if (MatchesComplex(doc, nodeId, _branches[i]))
                return true;
        }
        return false;
    }

    public int MatchFirst(CompactHtmlDocument doc, int rootNodeId = 0)
    {
        if (rootNodeId == 0)
        {
            int total = doc.NodeCount;
            for (int id = 1; id < total; id++)
            {
                if (doc.GetKind(id) == CompactNodeKind.Element && Matches(doc, id))
                    return id;
            }
            return -1;
        }

        return MatchFirstInSubtree(doc, rootNodeId);
    }

    private int MatchFirstInSubtree(CompactHtmlDocument doc, int rootNodeId, int depth = 0)
    {
        if (depth > CompactHtmlDocument.MaxTraversalDepth)
            return -1;
        int child = doc.GetFirstChildId(rootNodeId);
        while (child >= 0)
        {
            if (doc.GetKind(child) == CompactNodeKind.Element)
            {
                if (Matches(doc, child))
                    return child;
                int nested = MatchFirstInSubtree(doc, child, depth + 1);
                if (nested >= 0)
                    return nested;
            }
            child = doc.GetNextSiblingId(child);
        }
        return -1;
    }

    public IReadOnlyList<CompactHtmlNode> MatchAll(CompactHtmlDocument doc, int rootNodeId = 0)
    {
        var results = new List<CompactHtmlNode>();
        if (rootNodeId == 0)
        {
            int total = doc.NodeCount;
            for (int id = 1; id < total; id++)
            {
                if (doc.GetKind(id) == CompactNodeKind.Element && Matches(doc, id))
                    results.Add(new CompactHtmlNode(doc, id));
            }
            return results;
        }

        CollectSubtreeMatches(doc, rootNodeId, results);
        return results;
    }

    public int[] MatchAllIds(CompactHtmlDocument doc, int rootNodeId = 0)
    {
        var list = new List<int>();
        if (rootNodeId == 0)
        {
            int total = doc.NodeCount;
            for (int id = 1; id < total; id++)
            {
                if (doc.GetKind(id) == CompactNodeKind.Element && Matches(doc, id))
                    list.Add(id);
            }
            return list.ToArray();
        }

        CollectSubtreeMatchIds(doc, rootNodeId, list);
        return list.ToArray();
    }

    private void CollectSubtreeMatches(CompactHtmlDocument doc, int rootNodeId, List<CompactHtmlNode> results, int depth = 0)
    {
        if (depth > CompactHtmlDocument.MaxTraversalDepth)
            return;
        int child = doc.GetFirstChildId(rootNodeId);
        while (child >= 0)
        {
            if (doc.GetKind(child) == CompactNodeKind.Element)
            {
                if (Matches(doc, child))
                    results.Add(new CompactHtmlNode(doc, child));
                CollectSubtreeMatches(doc, child, results, depth + 1);
            }
            child = doc.GetNextSiblingId(child);
        }
    }

    private void CollectSubtreeMatchIds(CompactHtmlDocument doc, int rootNodeId, List<int> results, int depth = 0)
    {
        if (depth > CompactHtmlDocument.MaxTraversalDepth)
            return;
        int child = doc.GetFirstChildId(rootNodeId);
        while (child >= 0)
        {
            if (doc.GetKind(child) == CompactNodeKind.Element)
            {
                if (Matches(doc, child))
                    results.Add(child);
                CollectSubtreeMatchIds(doc, child, results, depth + 1);
            }
            child = doc.GetNextSiblingId(child);
        }
    }

    private static bool MatchesComplex(CompactHtmlDocument doc, int nodeId, ComplexSelector complex)
    {
        SelectorStep[] steps = complex.Steps;
        HashSet<long>? failed = null;
        return MatchesStepRecursive(doc, nodeId, steps, steps.Length - 1, depth: 0, ref failed);
    }

    private static bool MatchesStepRecursive(CompactHtmlDocument doc, int nodeId, SelectorStep[] steps, int stepIndex, int depth, ref HashSet<long>? failed)
    {
        if (depth > CompactHtmlDocument.MaxTraversalDepth || nodeId <= 0 || doc.GetKind(nodeId) != CompactNodeKind.Element)
            return false;

        long memoKey = ((long)nodeId << 16) | (uint)stepIndex;
        if (failed is not null && failed.Contains(memoKey))
            return false;

        if (!MatchesCompound(doc, nodeId, steps[stepIndex].Compound))
        {
            (failed ??= []).Add(memoKey);
            return false;
        }

        if (stepIndex == 0)
            return true;

        bool matched = false;
        CombinatorKind combinator = steps[stepIndex - 1].CombinatorToNext;
        switch (combinator)
        {
            case CombinatorKind.Child:
                matched = MatchesStepRecursive(doc, doc.GetParentId(nodeId), steps, stepIndex - 1, depth + 1, ref failed);
                break;

            case CombinatorKind.Descendant:
            {
                int ancestor = doc.GetParentId(nodeId);
                while (ancestor > 0)
                {
                    if (MatchesStepRecursive(doc, ancestor, steps, stepIndex - 1, depth + 1, ref failed))
                    {
                        matched = true;
                        break;
                    }
                    ancestor = doc.GetParentId(ancestor);
                }
                break;
            }

            case CombinatorKind.AdjacentSibling:
            {
                int prev = GetPrevElementSibling(doc, nodeId);
                matched = prev > 0 && MatchesStepRecursive(doc, prev, steps, stepIndex - 1, depth + 1, ref failed);
                break;
            }

            case CombinatorKind.GeneralSibling:
            {
                int prev = GetPrevElementSibling(doc, nodeId);
                while (prev > 0)
                {
                    if (MatchesStepRecursive(doc, prev, steps, stepIndex - 1, depth + 1, ref failed))
                    {
                        matched = true;
                        break;
                    }
                    prev = GetPrevElementSibling(doc, prev);
                }
                break;
            }
        }

        if (!matched)
            (failed ??= []).Add(memoKey);
        return matched;
    }

    private static int GetPrevElementSibling(CompactHtmlDocument doc, int nodeId)
    {
        int prev = doc.GetPrevSiblingId(nodeId);
        while (prev >= 0)
        {
            if (doc.GetKind(prev) == CompactNodeKind.Element)
                return prev;
            prev = doc.GetPrevSiblingId(prev);
        }
        return -1;
    }

    private static bool MatchesCompound(CompactHtmlDocument doc, int nodeId, CompoundSelector compound)
    {
        if (compound.TagName is not null && !compound.TagName.Equals("*", StringComparison.Ordinal))
        {
            if (!doc.GetTagName(nodeId).Equals(compound.TagName.AsSpan(), StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (compound.Id is not null)
        {
            if (!doc.TryGetAttribute(nodeId, "id", out ReadOnlySpan<char> idVal) ||
                !idVal.Equals(compound.Id.AsSpan(), StringComparison.Ordinal))
                return false;
        }

        for (int i = 0; i < compound.Classes.Length; i++)
        {
            if (!doc.HasClass(nodeId, compound.Classes[i].AsSpan()))
                return false;
        }

        for (int i = 0; i < compound.Attributes.Length; i++)
        {
            if (!MatchesAttribute(doc, nodeId, in compound.Attributes[i]))
                return false;
        }

        for (int i = 0; i < compound.Pseudos.Length; i++)
        {
            if (!MatchesPseudo(doc, nodeId, in compound.Pseudos[i]))
                return false;
        }

        return true;
    }

    private static bool MatchesAttribute(CompactHtmlDocument doc, int nodeId, in AttributeCondition cond)
    {
        if (!doc.TryGetAttribute(nodeId, cond.Name.AsSpan(), out ReadOnlySpan<char> actual))
            return false;

        if (cond.Op == AttributeMatchOp.Exists)
            return true;

        ReadOnlySpan<char> expected = cond.Value.AsSpan();
        StringComparison cmp = cond.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        switch (cond.Op)
        {
            case AttributeMatchOp.Equals:
                return actual.Equals(expected, cmp);

            case AttributeMatchOp.Prefix:
                return !expected.IsEmpty && actual.StartsWith(expected, cmp);

            case AttributeMatchOp.Suffix:
                return !expected.IsEmpty && actual.EndsWith(expected, cmp);

            case AttributeMatchOp.Substring:
                return !expected.IsEmpty && actual.IndexOf(expected, cmp) >= 0;

            case AttributeMatchOp.WhitespaceWord:
            {
                if (expected.IsEmpty || expected.IndexOfAny(" \t\r\n\f") >= 0)
                    return false;
                int i = 0;
                while (i < actual.Length)
                {
                    while (i < actual.Length && char.IsWhiteSpace(actual[i])) i++;
                    if (i >= actual.Length) break;
                    int s = i;
                    while (i < actual.Length && !char.IsWhiteSpace(actual[i])) i++;
                    if (actual.Slice(s, i - s).Equals(expected, cmp))
                        return true;
                }
                return false;
            }

            case AttributeMatchOp.DashPrefix:
                return actual.Equals(expected, cmp)
                    || (actual.Length > expected.Length && actual[expected.Length] == '-' && actual.StartsWith(expected, cmp));

            default:
                return false;
        }
    }

    private static bool MatchesPseudo(CompactHtmlDocument doc, int nodeId, in PseudoCondition cond)
    {
        switch (cond.Kind)
        {
            case PseudoKind.FirstChild:
                return doc.GetElementChildIndex(nodeId) == 1;

            case PseudoKind.LastChild:
            {
                int parent = doc.GetParentId(nodeId);
                return parent >= 0 && doc.GetElementChildIndex(nodeId) == doc.GetElementChildCount(parent);
            }

            case PseudoKind.OnlyChild:
            {
                int parent = doc.GetParentId(nodeId);
                return parent >= 0 && doc.GetElementChildIndex(nodeId) == 1 && doc.GetElementChildCount(parent) == 1;
            }

            case PseudoKind.NthChild:
            {
                int idx = doc.GetElementChildIndex(nodeId);
                if (idx <= 0) return false;
                int a = cond.NthA;
                int b = cond.NthB;
                if (a == 0) return idx == b;
                int diff = idx - b;
                if (a > 0) return diff >= 0 && diff % a == 0;
                return diff <= 0 && diff % a == 0;
            }

            case PseudoKind.Empty:
            {
                int child = doc.GetFirstChildId(nodeId);
                while (child >= 0)
                {
                    CompactNodeKind kind = doc.GetKind(child);
                    if (kind == CompactNodeKind.Element)
                        return false;
                    if (kind == CompactNodeKind.Text && !doc.GetRawTextSpan(child).IsEmpty)
                        return false;
                    child = doc.GetNextSiblingId(child);
                }
                return true;
            }

            case PseudoKind.Not:
                return cond.NotSelector is not null && !cond.NotSelector.Matches(doc, nodeId);

            default:
                return false;
        }
    }
}

/// <summary>
/// Compiles and caches CSS selector strings into <see cref="CompiledCssSelector"/> instances.
/// </summary>
public static class CssSelectorEngine
{
    private static readonly ConcurrentDictionary<string, CompiledCssSelector> Cache = new(StringComparer.Ordinal);

    public static CompiledCssSelector Compile(string selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        if (Cache.TryGetValue(selector, out CompiledCssSelector? cached))
            return cached;

        var parser = new SelectorParser(selector);
        CompiledCssSelector compiled = parser.ParseSelectorList();
        if (Cache.Count < 1024)
            Cache.TryAdd(selector, compiled);
        return compiled;
    }

    public static bool TryCompile(string selector, out CompiledCssSelector? compiled, out string? error)
    {
        try
        {
            compiled = Compile(selector);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is CssSelectorException or ArgumentNullException)
        {
            compiled = null;
            error = ex.Message;
            return false;
        }
    }

    private ref struct SelectorParser
    {
        private const int MaxSelectorNestingDepth = 16;
        private readonly string _input;
        private int _pos;
        private int _nestingDepth;

        public SelectorParser(string input)
        {
            _input = input;
            _pos = 0;
            _nestingDepth = 0;
        }

        public CompiledCssSelector ParseSelectorList()
        {
            SkipWhitespace();
            if (_pos >= _input.Length)
                throw new CssSelectorException("Selector cannot be empty", _pos);

            var branches = new List<ComplexSelector>();
            while (true)
            {
                branches.Add(ParseComplexSelector());
                SkipWhitespace();
                if (_pos >= _input.Length)
                    break;
                if (_input[_pos] == ',')
                {
                    _pos++;
                    SkipWhitespace();
                    if (_pos >= _input.Length)
                        throw new CssSelectorException("Trailing comma in selector list", _pos);
                    continue;
                }
                throw new CssSelectorException($"Unexpected character '{_input[_pos]}'", _pos);
            }

            return new CompiledCssSelector(_input, branches.ToArray());
        }

        private ComplexSelector ParseComplexSelector()
        {
            var steps = new List<SelectorStep>();
            CompoundSelector first = ParseCompoundSelector();
            steps.Add(new SelectorStep(first));

            while (_pos < _input.Length)
            {
                bool hadWs = SkipWhitespace();
                if (_pos >= _input.Length || _input[_pos] is ',' or ')')
                    break;

                CombinatorKind comb;
                char ch = _input[_pos];
                if (ch == '>')
                {
                    comb = CombinatorKind.Child;
                    _pos++;
                    SkipWhitespace();
                }
                else if (ch == '+')
                {
                    comb = CombinatorKind.AdjacentSibling;
                    _pos++;
                    SkipWhitespace();
                }
                else if (ch == '~')
                {
                    comb = CombinatorKind.GeneralSibling;
                    _pos++;
                    SkipWhitespace();
                }
                else if (hadWs)
                {
                    comb = CombinatorKind.Descendant;
                }
                else
                {
                    throw new CssSelectorException($"Unexpected character '{ch}' in selector", _pos);
                }

                if (_pos >= _input.Length || _input[_pos] is ',' or ')')
                    throw new CssSelectorException("Expected selector after combinator", _pos);

                steps[^1].CombinatorToNext = comb;
                if (steps.Count >= CompactHtmlDocument.MaxTraversalDepth)
                    throw new CssSelectorException($"Selector exceeded maximum step count ({CompactHtmlDocument.MaxTraversalDepth})", _pos);
                steps.Add(new SelectorStep(ParseCompoundSelector()));
            }

            return new ComplexSelector(steps.ToArray());
        }

        private CompoundSelector ParseCompoundSelector()
        {
            var compound = new CompoundSelector();
            List<string>? classes = null;
            List<AttributeCondition>? attrs = null;
            List<PseudoCondition>? pseudos = null;
            bool parsedAny = false;

            if (_pos < _input.Length && _input[_pos] == '*')
            {
                compound.TagName = "*";
                _pos++;
                parsedAny = true;
            }
            else if (_pos < _input.Length && IsIdentStart(_input[_pos]))
            {
                compound.TagName = ReadIdent();
                parsedAny = true;
            }

            while (_pos < _input.Length)
            {
                char ch = _input[_pos];
                if (ch == '#')
                {
                    _pos++;
                    string id = ReadIdent();
                    compound.Id = id;
                    parsedAny = true;
                }
                else if (ch == '.')
                {
                    _pos++;
                    string cls = ReadIdent();
                    classes ??= new List<string>();
                    classes.Add(cls);
                    parsedAny = true;
                }
                else if (ch == '[')
                {
                    attrs ??= new List<AttributeCondition>();
                    attrs.Add(ParseAttributeCondition());
                    parsedAny = true;
                }
                else if (ch == ':')
                {
                    pseudos ??= new List<PseudoCondition>();
                    pseudos.Add(ParsePseudoCondition());
                    parsedAny = true;
                }
                else
                {
                    break;
                }
            }

            if (!parsedAny)
                throw new CssSelectorException("Expected selector token", _pos);

            if (classes is not null) compound.Classes = classes.ToArray();
            if (attrs is not null) compound.Attributes = attrs.ToArray();
            if (pseudos is not null) compound.Pseudos = pseudos.ToArray();
            return compound;
        }

        private AttributeCondition ParseAttributeCondition()
        {
            _pos++; // '['
            SkipWhitespace();
            string name = ReadIdent();
            SkipWhitespace();

            if (_pos >= _input.Length)
                throw new CssSelectorException("Unclosed attribute selector '['", _pos);

            if (_input[_pos] == ']')
            {
                _pos++;
                return new AttributeCondition(name, string.Empty, AttributeMatchOp.Exists, ignoreCase: false);
            }

            AttributeMatchOp op;
            char ch = _input[_pos];
            if (ch == '=')
            {
                op = AttributeMatchOp.Equals;
                _pos++;
            }
            else if (_pos + 1 < _input.Length && _input[_pos + 1] == '=')
            {
                op = ch switch
                {
                    '^' => AttributeMatchOp.Prefix,
                    '$' => AttributeMatchOp.Suffix,
                    '*' => AttributeMatchOp.Substring,
                    '~' => AttributeMatchOp.WhitespaceWord,
                    '|' => AttributeMatchOp.DashPrefix,
                    _ => throw new CssSelectorException($"Unsupported attribute operator '{ch}='", _pos)
                };
                _pos += 2;
            }
            else
            {
                throw new CssSelectorException($"Expected attribute operator in '[{name}'", _pos);
            }

            SkipWhitespace();
            string value = ReadAttributeValue();
            SkipWhitespace();

            bool ignoreCase = false;
            if (_pos < _input.Length && (_input[_pos] is 'i' or 'I' or 's' or 'S'))
            {
                ignoreCase = _input[_pos] is 'i' or 'I';
                _pos++;
                SkipWhitespace();
            }

            if (_pos >= _input.Length || _input[_pos] != ']')
                throw new CssSelectorException("Expected closing ']'", _pos);

            _pos++;
            return new AttributeCondition(name, value, op, ignoreCase);
        }

        private string ReadAttributeValue()
        {
            if (_pos >= _input.Length)
                throw new CssSelectorException("Expected attribute value", _pos);

            char quote = _input[_pos];
            if (quote is '"' or '\'')
            {
                _pos++;
                int start = _pos;
                while (_pos < _input.Length && _input[_pos] != quote)
                {
                    if (_input[_pos] == '\\' && _pos + 1 < _input.Length)
                        _pos++;
                    _pos++;
                }
                if (_pos >= _input.Length)
                    throw new CssSelectorException("Unterminated string in attribute selector", start);
                string val = _input.Substring(start, _pos - start);
                _pos++;
                return val;
            }
            else
            {
                int start = _pos;
                while (_pos < _input.Length && !char.IsWhiteSpace(_input[_pos]) && _input[_pos] != ']')
                    _pos++;
                if (_pos == start)
                    throw new CssSelectorException("Expected attribute value", _pos);
                return _input.Substring(start, _pos - start);
            }
        }

        private PseudoCondition ParsePseudoCondition()
        {
            _pos++; // ':'
            if (_pos < _input.Length && _input[_pos] == ':')
                throw new CssSelectorException("Pseudo-elements (::) are not supported in selector matcher", _pos);

            string name = ReadIdent().ToLowerInvariant();
            if (name == "first-child")
                return new PseudoCondition(PseudoKind.FirstChild);
            if (name == "last-child")
                return new PseudoCondition(PseudoKind.LastChild);
            if (name == "only-child")
                return new PseudoCondition(PseudoKind.OnlyChild);
            if (name == "empty")
                return new PseudoCondition(PseudoKind.Empty);

            if (name == "nth-child")
            {
                if (_pos >= _input.Length || _input[_pos] != '(')
                    throw new CssSelectorException("Expected '(' after :nth-child", _pos);
                _pos++;
                int parenStart = _pos;
                int closeIdx = _input.IndexOf(')', _pos);
                if (closeIdx < 0)
                    throw new CssSelectorException("Unclosed :nth-child(", parenStart);
                string expr = _input.Substring(_pos, closeIdx - _pos);
                _pos = closeIdx + 1;
                ParseAnPlusB(expr, parenStart, out int a, out int b);
                return new PseudoCondition(PseudoKind.NthChild, a, b);
            }

            if (name == "not")
            {
                if (_nestingDepth >= MaxSelectorNestingDepth)
                    throw new CssSelectorException($"Nested :not() exceeded maximum depth ({MaxSelectorNestingDepth})", _pos);
                if (_pos >= _input.Length || _input[_pos] != '(')
                    throw new CssSelectorException("Expected '(' after :not", _pos);
                _pos++;
                _nestingDepth++;
                SkipWhitespace();
                var branches = new List<ComplexSelector>();
                while (true)
                {
                    branches.Add(ParseComplexSelector());
                    SkipWhitespace();
                    if (_pos < _input.Length && _input[_pos] == ',')
                    {
                        _pos++;
                        SkipWhitespace();
                        continue;
                    }
                    break;
                }
                if (_pos >= _input.Length || _input[_pos] != ')')
                    throw new CssSelectorException("Unclosed :not(...)", _pos);
                _pos++;
                _nestingDepth--;
                return new PseudoCondition(PseudoKind.Not, notSelector: new CompiledCssSelector(_input, branches.ToArray()));
            }

            throw new CssSelectorException($"Unsupported pseudo-class ':{name}'", _pos);
        }

        private static void ParseAnPlusB(string expr, int errPos, out int a, out int b)
        {
            string s = expr.Trim().ToLowerInvariant().Replace(" ", "");
            if (s == "odd") { a = 2; b = 1; return; }
            if (s == "even") { a = 2; b = 0; return; }

            int nIdx = s.IndexOf('n');
            if (nIdx < 0)
            {
                if (!int.TryParse(s, out b))
                    throw new CssSelectorException($"Invalid :nth-child expression '{expr}'", errPos);
                a = 0;
                return;
            }

            string aPart = s[..nIdx];
            a = aPart switch
            {
                "" or "+" => 1,
                "-" => -1,
                _ => int.TryParse(aPart, out int parsedA)
                    ? parsedA
                    : throw new CssSelectorException($"Invalid :nth-child expression '{expr}'", errPos)
            };

            string bPart = s[(nIdx + 1)..];
            if (bPart.Length == 0)
            {
                b = 0;
                return;
            }
            if (!int.TryParse(bPart, out b))
                throw new CssSelectorException($"Invalid :nth-child expression '{expr}'", errPos);
        }

        private string ReadIdent()
        {
            int start = _pos;
            while (_pos < _input.Length && IsIdentChar(_input[_pos]))
                _pos++;
            if (_pos == start)
                throw new CssSelectorException("Expected identifier", _pos);
            return _input.Substring(start, _pos - start);
        }

        private bool SkipWhitespace()
        {
            int start = _pos;
            while (_pos < _input.Length && char.IsWhiteSpace(_input[_pos]))
                _pos++;
            return _pos > start;
        }

        private static bool IsIdentStart(char c) =>
            char.IsAsciiLetter(c) || c == '_' || c == '-' || c > 127;

        private static bool IsIdentChar(char c) =>
            char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-' || c > 127;
    }
}
