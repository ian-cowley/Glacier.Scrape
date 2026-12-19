using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Glacier.Scrape.Net;

/// <summary>
/// Centralized SSRF validation, safe redirect handling, DNS-rebinding defense, and bounded stream readers.
/// </summary>
public static class SsrfGuard
{
    public const long DefaultMaxHtmlBytes = 16L * 1024 * 1024;
    public const long DefaultMaxRobotsBytes = 1L * 1024 * 1024;
    public const long DefaultMaxSitemapBytes = 32L * 1024 * 1024;
    public const long DefaultMaxCdpJsonBytes = 2L * 1024 * 1024;
    public const long DefaultMaxWebSocketFrameBytes = 8L * 1024 * 1024;
    public const int DefaultMaxRedirects = 5;

    private static readonly string[] BlockedMetadataHosts =
    [
        "metadata.google.internal",
        "metadata.goog",
        "metadata.azure.internal",
        "instance-data"
    ];

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="address"/> is private, loopback (unless allowed),
    /// link-local, cloud metadata, unspecified, multicast, unique-local IPv6, or an IPv4-mapped form of any of those.
    /// </summary>
    public static bool IsBlockedIpAddress(IPAddress address, bool allowLoopbackForTesting = false)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address))
            return !allowLoopbackForTesting;

        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            return true;

        Span<byte> bytes = stackalloc byte[16];
        if (!address.TryWriteBytes(bytes, out int written))
            return true;

        if (address.AddressFamily == AddressFamily.InterNetwork && written == 4)
        {
            return IsBlockedIpv4Bytes(bytes[..4], allowLoopbackForTesting);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6 && written == 16)
        {
            // Link-local fe80::/10
            if (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80)
                return true;

            // Unique local fc00::/7
            if ((bytes[0] & 0xFE) == 0xFC)
                return true;

            // Multicast ff00::/8
            if (bytes[0] == 0xFF)
                return true;

            // NAT64 well-known prefix 64:ff9b::/96 — inspect embedded IPv4
            if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xFF && bytes[3] == 0x9B &&
                bytes[4] == 0 && bytes[5] == 0 && bytes[6] == 0 && bytes[7] == 0 &&
                bytes[8] == 0 && bytes[9] == 0 && bytes[10] == 0 && bytes[11] == 0)
            {
                return IsBlockedIpv4Bytes(bytes[12..16], allowLoopbackForTesting);
            }

            // 6to4 prefix 2002::/16 — inspect embedded IPv4 in bytes 2..5
            if (bytes[0] == 0x20 && bytes[1] == 0x02)
            {
                return IsBlockedIpv4Bytes(bytes[2..6], allowLoopbackForTesting);
            }

            // Deprecated site-local fec0::/10
            if (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0xC0)
                return true;

            return false;
        }

        return true;
    }

    private static bool IsBlockedIpv4Bytes(ReadOnlySpan<byte> b, bool allowLoopbackForTesting)
    {
        byte a = b[0];
        byte c = b[1];

        if (a == 0) return true;                                  // 0.0.0.0/8
        if (a == 10) return true;                                 // 10.0.0.0/8 (RFC1918)
        if (a == 100 && (c >= 64 && c <= 127)) return true;       // 100.64.0.0/10 (CGNAT)
        if (a == 127) return !allowLoopbackForTesting;            // 127.0.0.0/8 (loopback)
        if (a == 169 && c == 254) return true;                    // 169.254.0.0/16 (link-local / cloud metadata)
        if (a == 172 && (c >= 16 && c <= 31)) return true;        // 172.16.0.0/12 (RFC1918)
        if (a == 192 && c == 168) return true;                    // 192.168.0.0/16 (RFC1918)
        if (a >= 224) return true;                                // 224.0.0.0/4 multicast + 240.0.0.0/4 reserved
        return false;
    }

    public static bool IsBlockedMetadataHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return true;

        string normalized = host.Trim().TrimEnd('.');
        foreach (string blocked in BlockedMetadataHosts)
        {
            if (normalized.Equals(blocked, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Validates HTTP/HTTPS scheme, metadata hostname blocklist, and IP literal safety.
    /// </summary>
    public static void ValidateHttpUri(Uri uri, bool allowLoopbackForTesting = false)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException($"Blocked non-HTTP(S) URI: '{uri}'.");

        string host = uri.DnsSafeHost;
        if (IsBlockedMetadataHost(host))
            throw new InvalidOperationException($"Blocked cloud metadata host: '{host}'.");

        if (!allowLoopbackForTesting && host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Blocked loopback host 'localhost'.");

        if (IPAddress.TryParse(host, out IPAddress? literal) && IsBlockedIpAddress(literal, allowLoopbackForTesting))
            throw new InvalidOperationException($"Blocked restricted IP address: '{literal}'.");
    }

    /// <summary>
    /// Validates HTTP/HTTPS URI including DNS resolution of hostnames against SSRF blocklists.
    /// </summary>
    public static async Task ValidateHttpUriWithDnsAsync(
        Uri uri,
        bool allowLoopbackForTesting = false,
        CancellationToken cancellationToken = default)
    {
        ValidateHttpUri(uri, allowLoopbackForTesting);

        string host = uri.DnsSafeHost;
        if (IPAddress.TryParse(host, out _))
            return;

        IPAddress[] addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
        if (addresses.Length == 0)
            throw new InvalidOperationException($"Host '{host}' did not resolve to any IP address.");

        foreach (IPAddress addr in addresses)
        {
            if (IsBlockedIpAddress(addr, allowLoopbackForTesting))
                throw new InvalidOperationException($"Blocked host '{host}' resolving to restricted IP '{addr}'.");
        }
    }

    /// <summary>
    /// Validates a CDP WebSocket endpoint URI. When <paramref name="expectedHttpOrigin"/> is provided,
    /// the WebSocket host must match the configured HTTP endpoint host (or both be loopback).
    /// </summary>
    public static void ValidateWebSocketUri(Uri wsUri, Uri? expectedHttpOrigin = null, bool allowLoopbackForTesting = true)
    {
        ArgumentNullException.ThrowIfNull(wsUri);

        if (!wsUri.IsAbsoluteUri || (wsUri.Scheme != "ws" && wsUri.Scheme != "wss"))
            throw new InvalidOperationException($"Blocked non-WebSocket CDP URI: '{wsUri}'.");

        string host = wsUri.DnsSafeHost;
        if (IsBlockedMetadataHost(host))
            throw new InvalidOperationException($"Blocked cloud metadata WebSocket host: '{host}'.");

        if (IPAddress.TryParse(host, out IPAddress? literal) && IsBlockedIpAddress(literal, allowLoopbackForTesting))
            throw new InvalidOperationException($"Blocked restricted CDP WebSocket IP: '{literal}'.");

        if (!allowLoopbackForTesting && host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Blocked loopback WebSocket host 'localhost'.");

        if (expectedHttpOrigin is not null)
        {
            bool sameHost = wsUri.Host.Equals(expectedHttpOrigin.Host, StringComparison.OrdinalIgnoreCase);
            bool bothLoopback = IsLoopbackHost(wsUri.Host) && IsLoopbackHost(expectedHttpOrigin.Host);
            if (!sameHost && !bothLoopback)
            {
                throw new InvalidOperationException(
                    $"Blocked CDP WebSocket redirect from '{expectedHttpOrigin.Host}' to unexpected host '{wsUri.Host}'.");
            }
        }
    }

    private static bool IsLoopbackHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(host, out IPAddress? ip) &&
         IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip));

    /// <summary>
    /// Creates a <see cref="SocketsHttpHandler"/> with auto-redirect disabled and a connect-time DNS SSRF guard.
    /// </summary>
    public static SocketsHttpHandler CreateSafeHandler(bool allowLoopbackForTesting = false) => new()
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectCallback = async (context, ct) =>
        {
            string host = context.DnsEndPoint.Host;
            if (IsBlockedMetadataHost(host))
                throw new InvalidOperationException($"Blocked cloud metadata host: '{host}'.");

            if (!allowLoopbackForTesting && host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Blocked loopback host 'localhost'.");

            IPAddress[] targets;
            if (IPAddress.TryParse(host, out IPAddress? literal))
            {
                targets = [literal];
            }
            else
            {
                targets = await Dns.GetHostAddressesAsync(host, ct);
            }

            if (targets.Length == 0)
                throw new SocketException((int)SocketError.HostNotFound);

            foreach (IPAddress ip in targets)
            {
                if (IsBlockedIpAddress(ip, allowLoopbackForTesting))
                    throw new InvalidOperationException($"Blocked connection to restricted IP '{ip}' for host '{host}'.");
            }

            Exception? lastError = null;
            foreach (IPAddress ip in targets)
            {
                var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };
                try
                {
                    await socket.ConnectAsync(ip, context.DnsEndPoint.Port, ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (Exception ex)
                {
                    socket.Dispose();
                    lastError = ex;
                }
            }

            throw lastError ?? new SocketException((int)SocketError.HostUnreachable);
        }
    };

    /// <summary>
    /// Sends an HTTP GET with <see cref="HttpCompletionOption.ResponseHeadersRead"/>, validating the initial URI
    /// and every HTTP redirect hop against SSRF rules (and optional same-host constraint).
    /// </summary>
    public static async Task<(HttpResponseMessage Response, Uri FinalUri)> SendSafeGetAsync(
        HttpClient httpClient,
        Uri initialUri,
        Action<HttpRequestMessage>? configureRequest = null,
        bool allowLoopbackForTesting = false,
        bool sameHostOnly = false,
        int maxRedirects = DefaultMaxRedirects,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(initialUri);

        Uri currentUri = initialUri;
        Uri originUri = initialUri;

        for (int hop = 0; hop <= maxRedirects; hop++)
        {
            ValidateHttpUri(currentUri, allowLoopbackForTesting);
            if (sameHostOnly && !currentUri.Authority.Equals(originUri.Authority, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Blocked cross-origin redirect from '{originUri.Authority}' to '{currentUri.Authority}'.");
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
            configureRequest?.Invoke(req);

            HttpResponseMessage resp = await httpClient.SendAsync(
                req,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (IsRedirectStatus(resp.StatusCode) && resp.Headers.Location is Uri location)
            {
                Uri nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                resp.Dispose();

                if (hop >= maxRedirects)
                    throw new InvalidOperationException($"Exceeded maximum redirect limit ({maxRedirects}).");

                currentUri = nextUri;
                continue;
            }

            return (resp, currentUri);
        }

        throw new InvalidOperationException($"Exceeded maximum redirect limit ({maxRedirects}).");
    }

    private static bool IsRedirectStatus(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    public static async Task<byte[]> ReadBoundedBytesAsync(
        Stream stream,
        long maxBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        long total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"Response body exceeded maximum allowed size of {maxBytes} bytes.");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    public static async Task<string> ReadBoundedStringAsync(
        HttpContent content,
        long maxBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Headers.ContentLength is long contentLength && contentLength > maxBytes)
            throw new InvalidDataException($"Response Content-Length {contentLength} exceeds maximum allowed size of {maxBytes} bytes.");

        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken);
        byte[] bytes = await ReadBoundedBytesAsync(stream, maxBytes, cancellationToken);
        Encoding encoding = ResolveEncoding(content.Headers.ContentType?.CharSet);
        return encoding.GetString(bytes);
    }

    private static Encoding ResolveEncoding(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
            return Encoding.UTF8;
        try
        {
            return Encoding.GetEncoding(charset.Trim().Trim('"'));
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }
}

/// <summary>
/// Read-only stream wrapper that throws <see cref="InvalidDataException"/> when cumulative bytes exceed a cap.
/// </summary>
public sealed class BoundedReadStream : Stream
{
    private readonly Stream _inner;
    private readonly long _maxBytes;
    private readonly bool _leaveOpen;
    private long _bytesRead;

    public BoundedReadStream(Stream inner, long maxBytes, bool leaveOpen = true)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _maxBytes = maxBytes >= 0 ? maxBytes : throw new ArgumentOutOfRangeException(nameof(maxBytes));
        _leaveOpen = leaveOpen;
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => _bytesRead;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = _inner.Read(buffer, offset, count);
        AccountBytes(read);
        return read;
    }

    public override int Read(Span<byte> buffer)
    {
        int read = _inner.Read(buffer);
        AccountBytes(read);
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int read = await _inner.ReadAsync(buffer, cancellationToken);
        AccountBytes(read);
        return read;
    }

    private void AccountBytes(int read)
    {
        if (read <= 0) return;
        _bytesRead += read;
        if (_bytesRead > _maxBytes)
            throw new InvalidDataException($"Stream exceeded maximum allowed size of {_maxBytes} bytes.");
    }

    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_leaveOpen)
            _inner.Dispose();
        base.Dispose(disposing);
    }
}
