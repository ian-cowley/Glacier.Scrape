namespace Glacier.Scrape.Crawl;

/// <summary>
/// Single Allow/Disallow rule inside a <c>robots.txt</c> group.
/// </summary>
public sealed record RobotsRule(string Pattern, bool IsAllow);

/// <summary>
/// Evaluation result for a candidate path against <see cref="RobotsTxtDocument"/>.
/// </summary>
public sealed record RobotsEvaluation(
    bool Allowed,
    string? MatchedRule,
    bool? MatchedAllow,
    TimeSpan? CrawlDelay,
    string MatchedUserAgent);

/// <summary>
/// Parsed RFC 9309 <c>robots.txt</c> policy document.
/// </summary>
public sealed class RobotsTxtDocument
{
    internal sealed class AgentGroup
    {
        public List<string> UserAgents { get; } = new();
        public List<RobotsRule> Rules { get; } = new();
        public TimeSpan? CrawlDelay { get; set; }
    }

    private readonly List<AgentGroup> _groups;
    public IReadOnlyList<string> Sitemaps { get; }

    internal RobotsTxtDocument(List<AgentGroup> groups, IReadOnlyList<string> sitemaps)
    {
        _groups = groups;
        Sitemaps = sitemaps;
    }

    public static RobotsTxtDocument Empty { get; } = new(new List<AgentGroup>(), Array.Empty<string>());

    /// <summary>
    /// Evaluates whether <paramref name="pathAndQuery"/> is allowed for <paramref name="userAgent"/>.
    /// </summary>
    public RobotsEvaluation Evaluate(string userAgent, string pathAndQuery)
    {
        string path = NormalizePath(pathAndQuery);
        List<AgentGroup> groups = SelectGroups(userAgent, out string matchedAgent);
        if (groups.Count == 0)
        {
            return new RobotsEvaluation(true, null, null, null, "*");
        }

        RobotsRule? bestRule = null;
        int bestLen = -1;
        TimeSpan? crawlDelay = null;

        foreach (AgentGroup group in groups)
        {
            if (group.CrawlDelay.HasValue)
                crawlDelay ??= group.CrawlDelay;

            foreach (RobotsRule rule in group.Rules)
            {
                if (string.IsNullOrEmpty(rule.Pattern))
                    continue;

                if (PatternMatches(rule.Pattern, path))
                {
                    int specLen = rule.Pattern.Length;
                    if (specLen > bestLen || (specLen == bestLen && rule.IsAllow && bestRule is { IsAllow: false }))
                    {
                        bestLen = specLen;
                        bestRule = rule;
                    }
                }
            }
        }

        bool allowed = bestRule is null || bestRule.IsAllow;
        return new RobotsEvaluation(
            allowed,
            bestRule?.Pattern,
            bestRule?.IsAllow,
            crawlDelay,
            matchedAgent);
    }

    public bool IsAllowed(string userAgent, string pathAndQuery) =>
        Evaluate(userAgent, pathAndQuery).Allowed;

    public TimeSpan? GetCrawlDelay(string userAgent)
    {
        List<AgentGroup> groups = SelectGroups(userAgent, out _);
        foreach (AgentGroup g in groups)
        {
            if (g.CrawlDelay.HasValue)
                return g.CrawlDelay;
        }
        return null;
    }

    private List<AgentGroup> SelectGroups(string userAgent, out string matchedAgent)
    {
        string uaLower = ExtractProductToken(userAgent).ToLowerInvariant();
        var specific = new List<AgentGroup>();
        int bestSpecificLen = -1;
        string bestSpecificUa = "*";
        var wildcards = new List<AgentGroup>();

        foreach (AgentGroup group in _groups)
        {
            foreach (string agent in group.UserAgents)
            {
                if (agent == "*")
                {
                    wildcards.Add(group);
                    continue;
                }

                string agentLower = agent.ToLowerInvariant();
                if (uaLower.Contains(agentLower, StringComparison.Ordinal) ||
                    agentLower.Contains(uaLower, StringComparison.Ordinal))
                {
                    if (agentLower.Length > bestSpecificLen)
                    {
                        bestSpecificLen = agentLower.Length;
                        specific.Clear();
                        specific.Add(group);
                        bestSpecificUa = agent;
                    }
                    else if (agentLower.Length == bestSpecificLen)
                    {
                        specific.Add(group);
                    }
                }
            }
        }

        if (specific.Count > 0)
        {
            matchedAgent = bestSpecificUa;
            return specific;
        }

        matchedAgent = "*";
        return wildcards;
    }

    private static string ExtractProductToken(string userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
            return "*";
        string trimmed = userAgent.Trim();
        int slash = trimmed.IndexOf('/');
        int space = trimmed.IndexOf(' ');
        int cut = -1;
        if (slash > 0 && space > 0) cut = Math.Min(slash, space);
        else if (slash > 0) cut = slash;
        else if (space > 0) cut = space;
        return cut > 0 ? trimmed[..cut] : trimmed;
    }

    private static string NormalizePath(string pathAndQuery)
    {
        if (string.IsNullOrWhiteSpace(pathAndQuery))
            return "/";
        if (Uri.TryCreate(pathAndQuery, UriKind.Absolute, out Uri? abs))
            return abs.PathAndQuery;
        return pathAndQuery.StartsWith('/') ? pathAndQuery : "/" + pathAndQuery;
    }

    internal static bool PatternMatches(string pattern, string path)
    {
        bool anchorEnd = pattern.EndsWith('$');
        string pat = anchorEnd ? pattern[..^1] : pattern;

        int pIdx = 0;
        int sIdx = 0;
        int starIdx = -1;
        int matchIdx = 0;

        while (sIdx < path.Length)
        {
            if (pIdx < pat.Length && pat[pIdx] == '*')
            {
                starIdx = pIdx++;
                matchIdx = sIdx;
            }
            else if (pIdx < pat.Length && pat[pIdx] == path[sIdx])
            {
                pIdx++;
                sIdx++;
            }
            else if (starIdx >= 0)
            {
                pIdx = starIdx + 1;
                sIdx = ++matchIdx;
            }
            else if (!anchorEnd && pIdx == pat.Length)
            {
                return true;
            }
            else
            {
                return false;
            }
        }

        while (pIdx < pat.Length && pat[pIdx] == '*')
            pIdx++;

        return pIdx == pat.Length;
    }
}

/// <summary>
/// RFC 9309 compliant parser for <c>robots.txt</c> files.
/// </summary>
public static class RobotsTxtParser
{
    public static RobotsTxtDocument Parse(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return RobotsTxtDocument.Empty;

        var groups = new List<RobotsTxtDocument.AgentGroup>();
        var sitemaps = new List<string>();

        RobotsTxtDocument.AgentGroup? current = null;
        bool seenDirectiveInGroup = false;

        using var reader = new StringReader(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            int commentIdx = rawLine.IndexOf('#');
            string line = (commentIdx >= 0 ? rawLine[..commentIdx] : rawLine).Trim();
            if (line.Length == 0)
                continue;

            int colon = line.IndexOf(':');
            if (colon <= 0)
                continue;

            string field = line[..colon].Trim();
            string value = line[(colon + 1)..].Trim();

            if (field.Equals("User-agent", StringComparison.OrdinalIgnoreCase))
            {
                if (current is null || seenDirectiveInGroup)
                {
                    current = new RobotsTxtDocument.AgentGroup();
                    groups.Add(current);
                    seenDirectiveInGroup = false;
                }
                if (!string.IsNullOrEmpty(value))
                    current.UserAgents.Add(value);
            }
            else if (field.Equals("Allow", StringComparison.OrdinalIgnoreCase))
            {
                current ??= CreateImplicitWildcardGroup(groups);
                seenDirectiveInGroup = true;
                if (!string.IsNullOrEmpty(value))
                    current.Rules.Add(new RobotsRule(value, IsAllow: true));
            }
            else if (field.Equals("Disallow", StringComparison.OrdinalIgnoreCase))
            {
                current ??= CreateImplicitWildcardGroup(groups);
                seenDirectiveInGroup = true;
                if (!string.IsNullOrEmpty(value))
                    current.Rules.Add(new RobotsRule(value, IsAllow: false));
            }
            else if (field.Equals("Crawl-delay", StringComparison.OrdinalIgnoreCase))
            {
                current ??= CreateImplicitWildcardGroup(groups);
                seenDirectiveInGroup = true;
                if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double seconds)
                    && seconds >= 0 && seconds <= 300)
                {
                    current.CrawlDelay = TimeSpan.FromSeconds(seconds);
                }
            }
            else if (field.Equals("Sitemap", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(value))
                    sitemaps.Add(value);
            }
        }

        return new RobotsTxtDocument(groups, sitemaps);
    }

    private static RobotsTxtDocument.AgentGroup CreateImplicitWildcardGroup(List<RobotsTxtDocument.AgentGroup> groups)
    {
        var g = new RobotsTxtDocument.AgentGroup();
        g.UserAgents.Add("*");
        groups.Add(g);
        return g;
    }
}
