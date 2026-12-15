using System.Collections.Concurrent;
using System.Text;

namespace Glacier.Scrape.Crawl;

/// <summary>
/// Options controlling extended URL canonicalization in <see cref="PoliteCrawler.CanonicalizeUrl(Uri, UrlCanonicalizationOptions?)"/>.
/// </summary>
public sealed class UrlCanonicalizationOptions
{
    public bool StripTrackingParameters { get; set; }
    public bool SortQueryParameters { get; set; }
    public bool StripWwwPrefix { get; set; }
}

/// <summary>
/// Queued frontier work item representing a canonical URL and its crawl depth.
/// </summary>
public readonly record struct CrawlFrontierItem(string Url, int Depth);

/// <summary>
/// Cached conditional HTTP metadata associated with a previously crawled URL.
/// </summary>
public sealed record HttpCacheEntry(
    string? ETag,
    string? LastModified,
    DateTimeOffset LastCrawledUtc,
    int LastStatusCode);

/// <summary>
/// Thread-safe, fixed-memory Bloom filter for approximate URL deduplication.
/// </summary>
public sealed class UrlBloomFilter
{
    private readonly ulong[] _words;
    private readonly int _bitCount;
    private readonly int _hashCount;
    private readonly Lock _gate = new();

    public int BitCount => _bitCount;
    public int HashCount => _hashCount;

    public UrlBloomFilter(int expectedItems = 100_000, double falsePositiveRate = 0.001)
    {
        expectedItems = Math.Max(64, expectedItems);
        falsePositiveRate = Math.Clamp(falsePositiveRate, 1e-6, 0.25);

        double mDouble = -(expectedItems * Math.Log(falsePositiveRate)) / (Math.Log(2.0) * Math.Log(2.0));
        int bits = Math.Max(64, (int)Math.Ceiling(mDouble));
        int wordCount = (bits + 63) / 64;
        _words = new ulong[wordCount];
        _bitCount = wordCount * 64;
        _hashCount = Math.Clamp((int)Math.Round((double)_bitCount / expectedItems * Math.Log(2.0)), 2, 16);
    }

    private UrlBloomFilter(ulong[] words, int hashCount)
    {
        _words = words;
        _bitCount = words.Length * 64;
        _hashCount = hashCount;
    }

    public bool Add(string canonicalUrl)
    {
        ArgumentNullException.ThrowIfNull(canonicalUrl);
        (ulong h1, ulong h2) = ComputeHashes(canonicalUrl);
        bool added = false;

        lock (_gate)
        {
            for (int i = 0; i < _hashCount; i++)
            {
                ulong combined = h1 + (ulong)i * h2;
                int bitIdx = (int)(combined % (ulong)_bitCount);
                int wordIdx = bitIdx >> 6;
                ulong mask = 1UL << (bitIdx & 63);
                if ((_words[wordIdx] & mask) == 0)
                {
                    _words[wordIdx] |= mask;
                    added = true;
                }
            }
        }

        return added;
    }

    public bool MightContain(string canonicalUrl)
    {
        ArgumentNullException.ThrowIfNull(canonicalUrl);
        (ulong h1, ulong h2) = ComputeHashes(canonicalUrl);

        lock (_gate)
        {
            for (int i = 0; i < _hashCount; i++)
            {
                ulong combined = h1 + (ulong)i * h2;
                int bitIdx = (int)(combined % (ulong)_bitCount);
                int wordIdx = bitIdx >> 6;
                ulong mask = 1UL << (bitIdx & 63);
                if ((_words[wordIdx] & mask) == 0)
                    return false;
            }
        }

        return true;
    }

    public void WriteTo(BinaryWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        lock (_gate)
        {
            writer.Write(_hashCount);
            writer.Write(_words.Length);
            for (int i = 0; i < _words.Length; i++)
                writer.Write(_words[i]);
        }
    }

    public static UrlBloomFilter ReadFrom(BinaryReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        int hashCount = reader.ReadInt32();
        int wordCount = reader.ReadInt32();
        if (wordCount <= 0 || wordCount > 64 * 1024 * 1024)
            throw new InvalidDataException($"Invalid bloom filter word count: {wordCount}");

        var words = new ulong[wordCount];
        for (int i = 0; i < wordCount; i++)
            words[i] = reader.ReadUInt64();

        return new UrlBloomFilter(words, Math.Clamp(hashCount, 1, 32));
    }

    private static (ulong H1, ulong H2) ComputeHashes(string text)
    {
        int maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
        byte[]? rented = maxBytes > 1024 ? System.Buffers.ArrayPool<byte>.Shared.Rent(maxBytes) : null;
        Span<byte> buf = rented is not null ? rented : stackalloc byte[1024];
        try
        {
            int len = Encoding.UTF8.GetBytes(text, buf);
            ReadOnlySpan<byte> bytes = buf[..len];

            const ulong fnvOffset = 14695981039346656037UL;
            const ulong fnvPrime = 1099511628211UL;
            ulong h1 = fnvOffset;
            for (int i = 0; i < bytes.Length; i++)
            {
                h1 ^= bytes[i];
                h1 *= fnvPrime;
            }

            // SplitMix64 avalanche for independent second hash
            ulong z = h1 + 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            ulong h2 = (z ^ (z >> 31)) | 1UL;
            return (h1, h2);
        }
        finally
        {
            if (rented is not null)
                System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }
}

/// <summary>
/// Abstraction for a resumable, deduplicating crawl frontier with conditional HTTP cache state.
/// </summary>
public interface ICrawlFrontier
{
    int PendingCount { get; }
    int VisitedCount { get; }
    bool TryEnqueue(CrawlFrontierItem item);
    bool TryDequeue(out CrawlFrontierItem item);
    bool IsVisited(string canonicalUrl);
    void MarkVisited(string canonicalUrl, HttpCacheEntry? cacheEntry = null);
    bool TryGetCacheEntry(string canonicalUrl, out HttpCacheEntry entry);
    Task SaveCheckpointAsync(CancellationToken cancellationToken = default);
    Task LoadCheckpointAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Thread-safe in-memory crawl frontier supporting optional <see cref="UrlBloomFilter"/> deduplication and HTTP cache entries.
/// </summary>
public class InMemoryCrawlFrontier : ICrawlFrontier
{
    private protected readonly ConcurrentQueue<CrawlFrontierItem> PendingQueue = new();
    private protected readonly ConcurrentDictionary<string, byte> SeenSet = new(StringComparer.Ordinal);
    private protected readonly ConcurrentDictionary<string, byte> VisitedSet = new(StringComparer.Ordinal);
    private protected readonly ConcurrentDictionary<string, HttpCacheEntry> CacheEntries = new(StringComparer.Ordinal);
    private protected UrlBloomFilter? BloomFilter;

    public int PendingCount => PendingQueue.Count;
    public int VisitedCount => VisitedSet.Count;
    public UrlBloomFilter? Bloom => BloomFilter;

    public InMemoryCrawlFrontier(
        bool useBloomFilter = false,
        int bloomCapacity = 100_000,
        double bloomFalsePositiveRate = 0.001)
    {
        if (useBloomFilter)
        {
            BloomFilter = new UrlBloomFilter(bloomCapacity, bloomFalsePositiveRate);
        }
    }

    public bool TryEnqueue(CrawlFrontierItem item)
    {
        if (BloomFilter is not null && !BloomFilter.Add(item.Url) && SeenSet.ContainsKey(item.Url))
            return false;

        if (!SeenSet.TryAdd(item.Url, 0))
            return false;

        PendingQueue.Enqueue(item);
        return true;
    }

    public bool TryDequeue(out CrawlFrontierItem item) => PendingQueue.TryDequeue(out item);

    public bool IsVisited(string canonicalUrl)
    {
        if (BloomFilter is not null && !BloomFilter.MightContain(canonicalUrl))
            return false;
        return VisitedSet.ContainsKey(canonicalUrl) || SeenSet.ContainsKey(canonicalUrl);
    }

    public void MarkVisited(string canonicalUrl, HttpCacheEntry? cacheEntry = null)
    {
        BloomFilter?.Add(canonicalUrl);
        SeenSet.TryAdd(canonicalUrl, 0);
        VisitedSet.TryAdd(canonicalUrl, 0);
        if (cacheEntry is not null)
        {
            CacheEntries[canonicalUrl] = cacheEntry;
        }
    }

    public bool TryGetCacheEntry(string canonicalUrl, out HttpCacheEntry entry) =>
        CacheEntries.TryGetValue(canonicalUrl, out entry!);

    public virtual Task SaveCheckpointAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public virtual Task LoadCheckpointAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>
/// File-backed binary checkpoint crawl frontier (<c>GLSF</c> v1) supporting atomic saves and resumable crawls.
/// </summary>
public sealed class PersistentCrawlFrontier : InMemoryCrawlFrontier, IDisposable
{
    private const uint MagicHeader = 0x46534C47; // "GLSF"
    private const int FormatVersion = 1;

    private readonly SemaphoreSlim _ioGate = new(1, 1);

    public string CheckpointPath { get; }

    public PersistentCrawlFrontier(
        string checkpointPath,
        bool useBloomFilter = false,
        int bloomCapacity = 100_000,
        double bloomFalsePositiveRate = 0.001)
        : base(useBloomFilter, bloomCapacity, bloomFalsePositiveRate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkpointPath);
        CheckpointPath = Path.GetFullPath(checkpointPath);
    }

    public void Dispose() => _ioGate.Dispose();

    public override async Task SaveCheckpointAsync(CancellationToken cancellationToken = default)
    {
        await _ioGate.WaitAsync(cancellationToken);
        try
        {
            string? dir = Path.GetDirectoryName(CheckpointPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string tempPath = CheckpointPath + ".tmp." + Environment.ProcessId;
            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: false))
            using (var writer = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: false))
            {
                writer.Write(MagicHeader);
                writer.Write(FormatVersion);

                writer.Write(BloomFilter is not null);
                BloomFilter?.WriteTo(writer);

                string[] visited = VisitedSet.Keys.ToArray();
                writer.Write(visited.Length);
                foreach (string url in visited)
                    writer.Write(url);

                KeyValuePair<string, HttpCacheEntry>[] cache = CacheEntries.ToArray();
                writer.Write(cache.Length);
                foreach ((string url, HttpCacheEntry entry) in cache)
                {
                    writer.Write(url);
                    writer.Write(entry.ETag ?? string.Empty);
                    writer.Write(entry.LastModified ?? string.Empty);
                    writer.Write(entry.LastCrawledUtc.UtcTicks);
                    writer.Write(entry.LastStatusCode);
                }

                CrawlFrontierItem[] pending = PendingQueue.ToArray();
                writer.Write(pending.Length);
                foreach (CrawlFrontierItem item in pending)
                {
                    writer.Write(item.Url);
                    writer.Write(item.Depth);
                }
            }

            File.Move(tempPath, CheckpointPath, overwrite: true);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public override async Task LoadCheckpointAsync(CancellationToken cancellationToken = default)
    {
        await _ioGate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(CheckpointPath))
                return;

            var fi = new FileInfo(CheckpointPath);
            if (fi.Length < 8)
                return;

            while (PendingQueue.TryDequeue(out _)) { }
            SeenSet.Clear();
            VisitedSet.Clear();
            CacheEntries.Clear();

            await using var fs = new FileStream(CheckpointPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: false);
            using var reader = new BinaryReader(fs, Encoding.UTF8, leaveOpen: false);

            uint magic = reader.ReadUInt32();
            int version = reader.ReadInt32();
            if (magic != MagicHeader || version != FormatVersion)
                throw new InvalidDataException($"Unsupported checkpoint header in '{CheckpointPath}'.");

            bool hasBloom = reader.ReadBoolean();
            if (hasBloom)
            {
                BloomFilter = UrlBloomFilter.ReadFrom(reader);
            }

            int visitedCount = reader.ReadInt32();
            for (int i = 0; i < visitedCount; i++)
            {
                string url = reader.ReadString();
                VisitedSet.TryAdd(url, 0);
                SeenSet.TryAdd(url, 0);
                BloomFilter?.Add(url);
            }

            int cacheCount = reader.ReadInt32();
            for (int i = 0; i < cacheCount; i++)
            {
                string url = reader.ReadString();
                string etag = reader.ReadString();
                string lastMod = reader.ReadString();
                long ticks = reader.ReadInt64();
                int status = reader.ReadInt32();
                CacheEntries[url] = new HttpCacheEntry(
                    string.IsNullOrEmpty(etag) ? null : etag,
                    string.IsNullOrEmpty(lastMod) ? null : lastMod,
                    new DateTimeOffset(ticks, TimeSpan.Zero),
                    status);
            }

            int pendingCount = reader.ReadInt32();
            for (int i = 0; i < pendingCount; i++)
            {
                string url = reader.ReadString();
                int depth = reader.ReadInt32();
                SeenSet.TryAdd(url, 0);
                BloomFilter?.Add(url);
                PendingQueue.Enqueue(new CrawlFrontierItem(url, depth));
            }
        }
        finally
        {
            _ioGate.Release();
        }
    }
}
