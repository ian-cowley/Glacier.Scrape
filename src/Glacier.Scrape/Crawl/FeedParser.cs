using System.Globalization;
using System.Xml;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Extract;
using Glacier.Scrape.Net;

namespace Glacier.Scrape.Crawl;

/// <summary>
/// Syndication feed format detected by <see cref="FeedParser"/>.
/// </summary>
public enum FeedKind
{
    Rss = 0,
    Atom = 1
}

/// <summary>
/// Discovered alternate feed reference from an HTML document's <c>&lt;head&gt;</c>.
/// </summary>
public sealed record FeedLink(
    string Url,
    string? Title,
    string? MimeType);

/// <summary>
/// Normalized item or entry inside an RSS or Atom feed.
/// </summary>
public sealed record FeedItem(
    string Title,
    string? Link,
    string? Id,
    DateTimeOffset? Published,
    DateTimeOffset? Updated,
    string? Author,
    string? Summary,
    string? Content,
    IReadOnlyList<string> Categories);

/// <summary>
/// Parsed RSS 2.0, RSS 1.0/RDF, or Atom 1.0 feed document.
/// </summary>
public sealed class FeedDocument
{
    public FeedKind Kind { get; }
    public string Title { get; }
    public string? Link { get; }
    public string? Description { get; }
    public DateTimeOffset? Updated { get; }
    public IReadOnlyList<FeedItem> Items { get; }

    public FeedDocument(
        FeedKind kind,
        string title,
        string? link,
        string? description,
        DateTimeOffset? updated,
        IReadOnlyList<FeedItem> items)
    {
        Kind = kind;
        Title = title;
        Link = link;
        Description = description;
        Updated = updated;
        Items = items;
    }

    public static FeedDocument Empty { get; } =
        new(FeedKind.Rss, string.Empty, null, null, null, Array.Empty<FeedItem>());
}

/// <summary>
/// Streaming XXE-safe parser for RSS and Atom feeds plus HTML <c>&lt;link rel="alternate"&gt;</c> feed discovery.
/// </summary>
public static class FeedParser
{
    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = SsrfGuard.DefaultMaxSitemapBytes,
        MaxCharactersFromEntities = 1024,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true
    };

    public static FeedDocument Parse(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return FeedDocument.Empty;

        using var sr = new StringReader(xml);
        using var reader = XmlReader.Create(sr, ReaderSettings);
        return ParseInternal(reader);
    }

    public static FeedDocument Parse(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var bounded = new BoundedReadStream(stream, SsrfGuard.DefaultMaxSitemapBytes, leaveOpen: true);
        using var reader = XmlReader.Create(bounded, ReaderSettings);
        return ParseInternal(reader);
    }

    /// <summary>
    /// Scans an HTML document for <c>&lt;link rel="alternate"&gt;</c> RSS, Atom, or JSON Feed references.
    /// </summary>
    public static IReadOnlyList<FeedLink> DiscoverFeedLinks(CompactHtmlDocument doc, Uri? baseUri = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var results = new List<FeedLink>();

        for (int id = 1; id < doc.NodeCount; id++)
        {
            if (doc.GetKind(id) != CompactNodeKind.Element)
                continue;
            if (!doc.GetTagName(id).Equals("link", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!doc.TryGetAttribute(id, "rel", out ReadOnlySpan<char> rel) ||
                !ContainsAlternateRel(rel))
                continue;
            if (!doc.TryGetAttribute(id, "type", out ReadOnlySpan<char> type))
                continue;

            string mime = type.Trim().ToString();
            if (!IsFeedMimeType(mime))
                continue;

            if (!doc.TryGetAttribute(id, "href", out ReadOnlySpan<char> href) || href.IsWhiteSpace())
                continue;

            string resolved = StructuredExtractor.ResolveUrl(href.Trim().ToString(), baseUri);
            string? title = doc.GetAttribute(id, "title")?.Trim();
            results.Add(new FeedLink(resolved, title, mime));
        }

        return results;
    }

    private static bool ContainsAlternateRel(ReadOnlySpan<char> rel)
    {
        foreach (Range r in rel.Split(' '))
        {
            if (rel[r].Trim().Equals("alternate", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsFeedMimeType(string mime) =>
        mime.Equals("application/rss+xml", StringComparison.OrdinalIgnoreCase) ||
        mime.Equals("application/atom+xml", StringComparison.OrdinalIgnoreCase) ||
        mime.Equals("application/feed+json", StringComparison.OrdinalIgnoreCase) ||
        mime.Equals("application/xml", StringComparison.OrdinalIgnoreCase) ||
        mime.Equals("text/xml", StringComparison.OrdinalIgnoreCase);

    private static FeedDocument ParseInternal(XmlReader reader)
    {
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element)
                continue;

            if (reader.LocalName.Equals("feed", StringComparison.OrdinalIgnoreCase))
                return ParseAtomFeed(reader);

            if (reader.LocalName.Equals("rss", StringComparison.OrdinalIgnoreCase) ||
                reader.LocalName.Equals("RDF", StringComparison.OrdinalIgnoreCase))
                return ParseRssFeed(reader);
        }

        return FeedDocument.Empty;
    }

    private static FeedDocument ParseRssFeed(XmlReader reader)
    {
        string title = string.Empty;
        string? link = null;
        string? description = null;
        DateTimeOffset? updated = null;
        var items = new List<FeedItem>();

        bool skipRead = false;
        while (skipRead || reader.Read())
        {
            skipRead = false;
            if (reader.NodeType != XmlNodeType.Element)
                continue;

            string name = reader.LocalName;
            if (name.Equals("item", StringComparison.OrdinalIgnoreCase))
            {
                items.Add(ReadRssItem(reader));
            }
            else if (name.Equals("title", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(title))
            {
                title = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if (name.Equals("link", StringComparison.OrdinalIgnoreCase) && link is null)
            {
                link = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if (name.Equals("description", StringComparison.OrdinalIgnoreCase) && description is null)
            {
                description = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if ((name.Equals("lastBuildDate", StringComparison.OrdinalIgnoreCase) ||
                      name.Equals("pubDate", StringComparison.OrdinalIgnoreCase)) && !updated.HasValue)
            {
                updated = ParseDate(reader.ReadElementContentAsString());
                skipRead = true;
            }
        }

        return new FeedDocument(FeedKind.Rss, title, link, description, updated, items);
    }

    private static FeedItem ReadRssItem(XmlReader reader)
    {
        string title = string.Empty;
        string? link = null;
        string? id = null;
        DateTimeOffset? published = null;
        string? author = null;
        string? summary = null;
        string? content = null;
        var categories = new List<string>();

        if (reader.IsEmptyElement)
            return new FeedItem(title, link, id, published, null, author, summary, content, categories);

        int depth = reader.Depth;
        bool skipRead = false;
        while (skipRead || reader.Read())
        {
            skipRead = false;
            if (reader.NodeType == XmlNodeType.EndElement &&
                reader.Depth == depth &&
                reader.LocalName.Equals("item", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
                continue;

            string name = reader.LocalName;
            if (name.Equals("title", StringComparison.OrdinalIgnoreCase))
            {
                title = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if (name.Equals("link", StringComparison.OrdinalIgnoreCase))
            {
                link = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if (name.Equals("guid", StringComparison.OrdinalIgnoreCase))
            {
                id = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if (name.Equals("pubDate", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("date", StringComparison.OrdinalIgnoreCase))
            {
                published ??= ParseDate(reader.ReadElementContentAsString());
                skipRead = true;
            }
            else if (name.Equals("author", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("creator", StringComparison.OrdinalIgnoreCase))
            {
                author ??= reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if (name.Equals("description", StringComparison.OrdinalIgnoreCase))
            {
                summary = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if (name.Equals("encoded", StringComparison.OrdinalIgnoreCase))
            {
                content = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if (name.Equals("category", StringComparison.OrdinalIgnoreCase))
            {
                string cat = reader.ReadElementContentAsString().Trim();
                skipRead = true;
                if (!string.IsNullOrEmpty(cat))
                    categories.Add(cat);
            }
        }

        return new FeedItem(title, link, id ?? link, published, null, author, summary, content, categories);
    }

    private static FeedDocument ParseAtomFeed(XmlReader reader)
    {
        string title = string.Empty;
        string? link = null;
        string? description = null;
        DateTimeOffset? updated = null;
        var items = new List<FeedItem>();

        int feedDepth = reader.Depth;
        bool skipRead = false;
        while (skipRead || reader.Read())
        {
            skipRead = false;
            if (reader.NodeType == XmlNodeType.EndElement &&
                reader.Depth == feedDepth &&
                reader.LocalName.Equals("feed", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (reader.NodeType != XmlNodeType.Element || reader.Depth != feedDepth + 1)
                continue;

            string name = reader.LocalName;
            if (name.Equals("entry", StringComparison.OrdinalIgnoreCase))
            {
                items.Add(ReadAtomEntry(reader));
            }
            else if (name.Equals("title", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(title))
            {
                title = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if (name.Equals("subtitle", StringComparison.OrdinalIgnoreCase) && description is null)
            {
                description = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if (name.Equals("updated", StringComparison.OrdinalIgnoreCase) && !updated.HasValue)
            {
                updated = ParseDate(reader.ReadElementContentAsString());
                skipRead = true;
            }
            else if (name.Equals("link", StringComparison.OrdinalIgnoreCase))
            {
                string? rel = reader.GetAttribute("rel");
                string? href = reader.GetAttribute("href");
                if (!string.IsNullOrWhiteSpace(href) &&
                    (link is null || string.Equals(rel, "alternate", StringComparison.OrdinalIgnoreCase)))
                {
                    link = href.Trim();
                }
            }
        }

        return new FeedDocument(FeedKind.Atom, title, link, description, updated, items);
    }

    private static FeedItem ReadAtomEntry(XmlReader reader)
    {
        string title = string.Empty;
        string? link = null;
        string? id = null;
        DateTimeOffset? published = null;
        DateTimeOffset? updated = null;
        string? author = null;
        string? summary = null;
        string? content = null;
        var categories = new List<string>();

        if (reader.IsEmptyElement)
            return new FeedItem(title, link, id, published, updated, author, summary, content, categories);

        int depth = reader.Depth;
        bool skipRead = false;
        while (skipRead || reader.Read())
        {
            skipRead = false;
            if (reader.NodeType == XmlNodeType.EndElement &&
                reader.Depth == depth &&
                reader.LocalName.Equals("entry", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (reader.NodeType != XmlNodeType.Element)
                continue;

            if (reader.Depth == depth + 1)
            {
                string name = reader.LocalName;
                if (name.Equals("title", StringComparison.OrdinalIgnoreCase))
                {
                    title = reader.ReadElementContentAsString().Trim();
                    skipRead = true;
                }
                else if (name.Equals("id", StringComparison.OrdinalIgnoreCase))
                {
                    id = reader.ReadElementContentAsString().Trim();
                    skipRead = true;
                }
                else if (name.Equals("published", StringComparison.OrdinalIgnoreCase))
                {
                    published = ParseDate(reader.ReadElementContentAsString());
                    skipRead = true;
                }
                else if (name.Equals("updated", StringComparison.OrdinalIgnoreCase))
                {
                    updated = ParseDate(reader.ReadElementContentAsString());
                    skipRead = true;
                }
                else if (name.Equals("summary", StringComparison.OrdinalIgnoreCase))
                {
                    summary = reader.ReadElementContentAsString().Trim();
                    skipRead = true;
                }
                else if (name.Equals("content", StringComparison.OrdinalIgnoreCase))
                {
                    content = reader.ReadElementContentAsString().Trim();
                    skipRead = true;
                }
                else if (name.Equals("link", StringComparison.OrdinalIgnoreCase))
                {
                    string? rel = reader.GetAttribute("rel");
                    string? href = reader.GetAttribute("href");
                    if (!string.IsNullOrWhiteSpace(href) &&
                        (link is null || string.Equals(rel, "alternate", StringComparison.OrdinalIgnoreCase)))
                    {
                        link = href.Trim();
                    }
                }
                else if (name.Equals("category", StringComparison.OrdinalIgnoreCase))
                {
                    string? term = reader.GetAttribute("term") ?? reader.GetAttribute("label");
                    if (!string.IsNullOrWhiteSpace(term))
                        categories.Add(term.Trim());
                }
                else if (name.Equals("author", StringComparison.OrdinalIgnoreCase) && !reader.IsEmptyElement)
                {
                    author = ReadAtomAuthor(reader, depth + 1);
                }
            }
        }

        return new FeedItem(title, link, id ?? link, published ?? updated, updated, author, summary, content, categories);
    }

    private static string? ReadAtomAuthor(XmlReader reader, int authorDepth)
    {
        string? name = null;
        bool skipRead = false;
        while (skipRead || reader.Read())
        {
            skipRead = false;
            if (reader.NodeType == XmlNodeType.EndElement &&
                reader.Depth == authorDepth &&
                reader.LocalName.Equals("author", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (reader.NodeType == XmlNodeType.Element &&
                reader.Depth == authorDepth + 1 &&
                reader.LocalName.Equals("name", StringComparison.OrdinalIgnoreCase))
            {
                name = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
        }
        return name;
    }

    private static DateTimeOffset? ParseDate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        return DateTimeOffset.TryParse(
            raw.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal,
            out DateTimeOffset dt)
            ? dt
            : null;
    }
}
