using System.Globalization;
using System.IO.Compression;
using System.Xml;
using Glacier.Scrape.Net;

namespace Glacier.Scrape.Crawl;

/// <summary>
/// Kind of parsed XML sitemap document.
/// </summary>
public enum SitemapKind
{
    UrlSet = 0,
    SitemapIndex = 1
}

/// <summary>
/// Single URL entry inside a <c>&lt;urlset&gt;</c> sitemap.
/// </summary>
public sealed record SitemapEntry(
    string Loc,
    DateTimeOffset? LastModified = null,
    string? ChangeFrequency = null,
    double? Priority = null);

/// <summary>
/// Child sitemap reference inside a <c>&lt;sitemapindex&gt;</c> document.
/// </summary>
public sealed record SitemapIndexEntry(
    string Loc,
    DateTimeOffset? LastModified = null);

/// <summary>
/// Parsed <c>sitemap.xml</c> or sitemap index document.
/// </summary>
public sealed class SitemapDocument
{
    public SitemapKind Kind { get; }
    public IReadOnlyList<SitemapEntry> Urls { get; }
    public IReadOnlyList<SitemapIndexEntry> ChildSitemaps { get; }

    public SitemapDocument(
        SitemapKind kind,
        IReadOnlyList<SitemapEntry> urls,
        IReadOnlyList<SitemapIndexEntry> childSitemaps)
    {
        Kind = kind;
        Urls = urls;
        ChildSitemaps = childSitemaps;
    }

    public static SitemapDocument Empty { get; } =
        new(SitemapKind.UrlSet, Array.Empty<SitemapEntry>(), Array.Empty<SitemapIndexEntry>());
}

/// <summary>
/// Streaming XXE-safe parser for <c>sitemap.xml</c> URL sets, sitemap indexes, and <c>.xml.gz</c> feeds.
/// </summary>
public static class SitemapParser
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

    public static SitemapDocument Parse(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return SitemapDocument.Empty;

        using var sr = new StringReader(xml);
        using var reader = XmlReader.Create(sr, ReaderSettings);
        return ParseInternal(reader);
    }

    public static SitemapDocument Parse(Stream stream, bool isGzipped = false)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (isGzipped)
        {
            using var gz = new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true);
            using var bounded = new BoundedReadStream(gz, SsrfGuard.DefaultMaxSitemapBytes, leaveOpen: true);
            using var reader = XmlReader.Create(bounded, ReaderSettings);
            return ParseInternal(reader);
        }

        if (stream.CanSeek)
        {
            long pos = stream.Position;
            int b0 = stream.ReadByte();
            int b1 = stream.ReadByte();
            stream.Position = pos;
            if (b0 == 0x1F && b1 == 0x8B)
            {
                using var gz = new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true);
                using var bounded = new BoundedReadStream(gz, SsrfGuard.DefaultMaxSitemapBytes, leaveOpen: true);
                using var reader = XmlReader.Create(bounded, ReaderSettings);
                return ParseInternal(reader);
            }
        }

        using var plainBounded = new BoundedReadStream(stream, SsrfGuard.DefaultMaxSitemapBytes, leaveOpen: true);
        using var plainReader = XmlReader.Create(plainBounded, ReaderSettings);
        return ParseInternal(plainReader);
    }

    /// <summary>
    /// Fetches a sitemap URL and recursively expands <c>&lt;sitemapindex&gt;</c> child sitemaps up to <paramref name="maxDepth"/>.
    /// </summary>
    public static async Task<IReadOnlyList<SitemapEntry>> FetchAndExpandAsync(
        Uri sitemapUri,
        HttpClient httpClient,
        int maxDepth = 2,
        int maxEntries = 10_000,
        CancellationToken cancellationToken = default,
        bool allowLoopbackForTesting = false,
        bool sameHostOnly = true,
        int maxSitemapsFetched = 100)
    {
        ArgumentNullException.ThrowIfNull(sitemapUri);
        ArgumentNullException.ThrowIfNull(httpClient);

        SsrfGuard.ValidateHttpUri(sitemapUri, allowLoopbackForTesting);

        var entries = new List<SitemapEntry>();
        var visitedSitemaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(Uri Uri, int Depth)>();
        int fetchedCount = 0;

        if (visitedSitemaps.Add(sitemapUri.AbsoluteUri))
            queue.Enqueue((sitemapUri, 0));

        while (queue.Count > 0 && entries.Count < maxEntries && fetchedCount < maxSitemapsFetched)
        {
            (Uri currentUri, int depth) = queue.Dequeue();
            if (sameHostOnly && !currentUri.Authority.Equals(sitemapUri.Authority, StringComparison.OrdinalIgnoreCase))
                continue;

            fetchedCount++;
            var (resp, finalUri) = await SsrfGuard.SendSafeGetAsync(
                httpClient,
                currentUri,
                allowLoopbackForTesting: allowLoopbackForTesting,
                sameHostOnly: sameHostOnly,
                cancellationToken: cancellationToken);
            using (resp)
            {
                if (!resp.IsSuccessStatusCode)
                    continue;

                bool isGzip = finalUri.AbsolutePath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ||
                              resp.Content.Headers.ContentEncoding.Any(e => e.Equals("gzip", StringComparison.OrdinalIgnoreCase)) ||
                              string.Equals(resp.Content.Headers.ContentType?.MediaType, "application/x-gzip", StringComparison.OrdinalIgnoreCase);

                await using Stream stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
                byte[] payload = await SsrfGuard.ReadBoundedBytesAsync(stream, SsrfGuard.DefaultMaxSitemapBytes, cancellationToken);
                using var ms = new MemoryStream(payload, writable: false);

                SitemapDocument doc = Parse(ms, isGzipped: isGzip);
                foreach (SitemapEntry u in doc.Urls)
                {
                    entries.Add(u);
                    if (entries.Count >= maxEntries)
                        break;
                }

                if (doc.Kind == SitemapKind.SitemapIndex && depth < maxDepth)
                {
                    foreach (SitemapIndexEntry child in doc.ChildSitemaps)
                    {
                        if (Uri.TryCreate(finalUri, child.Loc, out Uri? childUri) &&
                            (childUri.Scheme == Uri.UriSchemeHttp || childUri.Scheme == Uri.UriSchemeHttps) &&
                            (!sameHostOnly || childUri.Authority.Equals(sitemapUri.Authority, StringComparison.OrdinalIgnoreCase)) &&
                            visitedSitemaps.Add(childUri.AbsoluteUri))
                        {
                            SsrfGuard.ValidateHttpUri(childUri, allowLoopbackForTesting);
                            queue.Enqueue((childUri, depth + 1));
                        }
                    }
                }
            }
        }

        return entries;
    }

    private static SitemapDocument ParseInternal(XmlReader reader)
    {
        SitemapKind kind = SitemapKind.UrlSet;
        var urls = new List<SitemapEntry>();
        var children = new List<SitemapIndexEntry>();

        bool skipRead = false;
        while (skipRead || reader.Read())
        {
            skipRead = false;
            if (reader.NodeType != XmlNodeType.Element)
                continue;

            string local = reader.LocalName;
            if (local.Equals("sitemapindex", StringComparison.OrdinalIgnoreCase))
            {
                kind = SitemapKind.SitemapIndex;
            }
            else if (local.Equals("urlset", StringComparison.OrdinalIgnoreCase))
            {
                kind = SitemapKind.UrlSet;
            }
            else if (local.Equals("url", StringComparison.OrdinalIgnoreCase))
            {
                SitemapEntry? entry = ReadUrlEntry(reader);
                if (entry is not null)
                    urls.Add(entry);
            }
            else if (local.Equals("sitemap", StringComparison.OrdinalIgnoreCase))
            {
                kind = SitemapKind.SitemapIndex;
                SitemapIndexEntry? child = ReadSitemapIndexEntry(reader);
                if (child is not null)
                    children.Add(child);
            }
        }

        return new SitemapDocument(kind, urls, children);
    }

    private static SitemapEntry? ReadUrlEntry(XmlReader reader)
    {
        if (reader.IsEmptyElement)
            return null;

        string? loc = null;
        DateTimeOffset? lastMod = null;
        string? changeFreq = null;
        double? priority = null;

        int depth = reader.Depth;
        bool skipRead = false;
        while (skipRead || reader.Read())
        {
            skipRead = false;
            if (reader.NodeType == XmlNodeType.EndElement &&
                reader.Depth == depth &&
                reader.LocalName.Equals("url", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
                continue;

            string name = reader.LocalName;
            if (name.Equals("loc", StringComparison.OrdinalIgnoreCase))
            {
                loc = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if (name.Equals("lastmod", StringComparison.OrdinalIgnoreCase))
            {
                string raw = reader.ReadElementContentAsString().Trim();
                skipRead = true;
                if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset dt))
                    lastMod = dt;
            }
            else if (name.Equals("changefreq", StringComparison.OrdinalIgnoreCase))
            {
                changeFreq = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if (name.Equals("priority", StringComparison.OrdinalIgnoreCase))
            {
                string raw = reader.ReadElementContentAsString().Trim();
                skipRead = true;
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double p))
                    priority = p;
            }
        }

        return string.IsNullOrWhiteSpace(loc)
            ? null
            : new SitemapEntry(loc, lastMod, changeFreq, priority);
    }

    private static SitemapIndexEntry? ReadSitemapIndexEntry(XmlReader reader)
    {
        if (reader.IsEmptyElement)
            return null;

        string? loc = null;
        DateTimeOffset? lastMod = null;

        int depth = reader.Depth;
        bool skipRead = false;
        while (skipRead || reader.Read())
        {
            skipRead = false;
            if (reader.NodeType == XmlNodeType.EndElement &&
                reader.Depth == depth &&
                reader.LocalName.Equals("sitemap", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
                continue;

            string name = reader.LocalName;
            if (name.Equals("loc", StringComparison.OrdinalIgnoreCase))
            {
                loc = reader.ReadElementContentAsString().Trim();
                skipRead = true;
            }
            else if (name.Equals("lastmod", StringComparison.OrdinalIgnoreCase))
            {
                string raw = reader.ReadElementContentAsString().Trim();
                skipRead = true;
                if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset dt))
                    lastMod = dt;
            }
        }

        return string.IsNullOrWhiteSpace(loc)
            ? null
            : new SitemapIndexEntry(loc, lastMod);
    }
}
