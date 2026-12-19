using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Glacier.Scrape.Dom;
using Glacier.Scrape.Net;

namespace Glacier.Scrape.Browser;

/// <summary>
/// Options controlling a single page navigation and JavaScript render pass.
/// </summary>
public sealed class PageRenderOptions
{
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(20);
    public TimeSpan SettleDelay { get; set; } = TimeSpan.FromMilliseconds(200);
    public string? WaitForSelector { get; set; }
    public string? UserAgent { get; set; }
    public IReadOnlyDictionary<string, string>? ExtraHeaders { get; set; }
}

/// <summary>
/// Result returned by <see cref="IPageRenderer.RenderAsync"/>.
/// </summary>
public sealed record RenderedPageResult(
    string RequestedUrl,
    string FinalUrl,
    string Html,
    string? Title,
    double ElapsedMs)
{
    public CompactHtmlDocument ParseDocument() => CompactHtmlDocument.Parse(Html);
}

/// <summary>
/// Abstraction for headless or protocol-backed JavaScript page renderers.
/// </summary>
public interface IPageRenderer
{
    Task<RenderedPageResult> RenderAsync(
        string url,
        PageRenderOptions? options = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Connection settings for <see cref="CdpPageRenderer"/>.
/// </summary>
public sealed class CdpConnectionOptions
{
    public Uri? WebSocketEndpoint { get; set; }
    public Uri? HttpEndpoint { get; set; }
    public string? BrowserExecutablePath { get; set; }
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public bool AllowLoopbackForTesting { get; set; } = true;
}

internal sealed class CdpTargetInfo
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("webSocketDebuggerUrl")]
    public string? WebSocketDebuggerUrl { get; set; }
}

internal sealed class CdpCommandRequest
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("method")]
    public string Method { get; set; } = string.Empty;

    [JsonPropertyName("params")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CdpCommandParams? Params { get; set; }
}

internal sealed class CdpCommandParams
{
    [JsonPropertyName("url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Url { get; set; }

    [JsonPropertyName("expression")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Expression { get; set; }

    [JsonPropertyName("returnByValue")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ReturnByValue { get; set; }

    [JsonPropertyName("awaitPromise")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AwaitPromise { get; set; }

    [JsonPropertyName("userAgent")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UserAgent { get; set; }

    [JsonPropertyName("headers")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Headers { get; set; }
}

internal sealed class CdpDomSnapshotPayload
{
    [JsonPropertyName("html")]
    public string? Html { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }
}

[JsonSerializable(typeof(CdpTargetInfo))]
[JsonSerializable(typeof(List<CdpTargetInfo>))]
[JsonSerializable(typeof(CdpCommandRequest))]
[JsonSerializable(typeof(CdpCommandParams))]
[JsonSerializable(typeof(CdpDomSnapshotPayload))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class CdpJsonContext : JsonSerializerContext
{
}

/// <summary>
/// Pure managed Chrome DevTools Protocol (CDP) client built on <see cref="ClientWebSocket"/> and
/// source-generated <see cref="System.Text.Json"/> with zero external dependencies and full Native AOT compatibility.
/// </summary>
public sealed class CdpPageRenderer : IPageRenderer, IAsyncDisposable
{
    private readonly CdpConnectionOptions _connection;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonDocument>> _pending = new();

    private ClientWebSocket? _ws;
    private CancellationTokenSource? _receiveCts;
    private Task? _receiveTask;
    private TaskCompletionSource<bool>? _loadEventTcs;
    private Process? _browserProcess;
    private string? _tempProfileDir;
    private int _nextCommandId;

    public bool IsConnected => _ws?.State == WebSocketState.Open;

    public CdpPageRenderer(CdpConnectionOptions? connection = null, HttpMessageHandler? httpHandler = null)
    {
        _connection = connection ?? new CdpConnectionOptions();
        if (httpHandler is not null)
        {
            _http = new HttpClient(httpHandler, disposeHandler: false);
            _ownsHttp = true;
        }
        else
        {
            _http = new HttpClient(SsrfGuard.CreateSafeHandler(_connection.AllowLoopbackForTesting), disposeHandler: true);
            _ownsHttp = true;
        }
        _http.Timeout = _connection.ConnectTimeout;
    }

    public static string? TryFindBrowserExecutable()
    {
        string[] candidates;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            candidates =
            [
                Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(pf86, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(localApp, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(pf86, "Microsoft", "Edge", "Application", "msedge.exe")
            ];
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            candidates =
            [
                "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
                "/Applications/Chromium.app/Contents/MacOS/Chromium"
            ];
        }
        else
        {
            candidates =
            [
                "/usr/bin/google-chrome",
                "/usr/bin/chromium",
                "/usr/bin/chromium-browser",
                "/usr/bin/microsoft-edge",
                "/snap/bin/chromium"
            ];
        }

        foreach (string path in candidates)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                return path;
        }
        return null;
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (IsConnected)
            return;

        await _connectGate.WaitAsync(cancellationToken);
        try
        {
            if (IsConnected)
                return;

            Uri wsUri = await ResolveWebSocketEndpointAsync(cancellationToken);

            var ws = new ClientWebSocket();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_connection.ConnectTimeout);
            await ws.ConnectAsync(wsUri, timeoutCts.Token);

            _ws = ws;
            _receiveCts = new CancellationTokenSource();
            _receiveTask = Task.Run(() => ReceiveLoopAsync(ws, _receiveCts.Token), CancellationToken.None);

            await SendCommandAsync("Page.enable", null, cancellationToken);
            await SendCommandAsync("Runtime.enable", null, cancellationToken);
        }
        finally
        {
            _connectGate.Release();
        }
    }

    public async Task<RenderedPageResult> RenderAsync(
        string url,
        PageRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"Invalid HTTP/HTTPS URL for CDP rendering: '{url}'", nameof(url));
        }

        options ??= new PageRenderOptions();
        var sw = Stopwatch.StartNew();

        await ConnectAsync(cancellationToken);

        await _commandGate.WaitAsync(cancellationToken);
        try
        {
            using var renderCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            renderCts.CancelAfter(options.Timeout);

            if (!string.IsNullOrWhiteSpace(options.UserAgent))
            {
                await SendCommandAsync(
                    "Emulation.setUserAgentOverride",
                    new CdpCommandParams { UserAgent = options.UserAgent },
                    renderCts.Token);
            }

            if (options.ExtraHeaders is { Count: > 0 })
            {
                await SendCommandAsync("Network.enable", null, renderCts.Token);
                await SendCommandAsync(
                    "Network.setExtraHTTPHeaders",
                    new CdpCommandParams
                    {
                        Headers = new Dictionary<string, string>(options.ExtraHeaders, StringComparer.Ordinal)
                    },
                    renderCts.Token);
            }

            var loadTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _loadEventTcs, loadTcs);

            using JsonDocument navResp = await SendCommandAsync(
                "Page.navigate",
                new CdpCommandParams { Url = uri.AbsoluteUri },
                renderCts.Token);

            await loadTcs.Task.WaitAsync(renderCts.Token);

            if (!string.IsNullOrWhiteSpace(options.WaitForSelector))
            {
                await WaitForSelectorInternalAsync(options.WaitForSelector, renderCts.Token);
            }

            if (options.SettleDelay > TimeSpan.Zero)
            {
                await Task.Delay(options.SettleDelay, renderCts.Token);
            }

            string? snapshotJson = await EvaluateStringAsync(
                "JSON.stringify({ html: document.documentElement ? document.documentElement.outerHTML : '', title: document.title || '', url: window.location.href || '' })",
                renderCts.Token);

            CdpDomSnapshotPayload? payload = !string.IsNullOrEmpty(snapshotJson)
                ? JsonSerializer.Deserialize(snapshotJson, CdpJsonContext.Default.CdpDomSnapshotPayload)
                : null;

            sw.Stop();
            return new RenderedPageResult(
                uri.AbsoluteUri,
                string.IsNullOrWhiteSpace(payload?.Url) ? uri.AbsoluteUri : payload.Url,
                payload?.Html ?? string.Empty,
                string.IsNullOrWhiteSpace(payload?.Title) ? null : payload.Title,
                sw.Elapsed.TotalMilliseconds);
        }
        finally
        {
            Volatile.Write(ref _loadEventTcs, null);
            _commandGate.Release();
        }
    }

    public async Task<string?> EvaluateScriptAsync(string expression, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        await ConnectAsync(cancellationToken);

        await _commandGate.WaitAsync(cancellationToken);
        try
        {
            return await EvaluateStringAsync(expression, cancellationToken);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    private async Task WaitForSelectorInternalAsync(string selector, CancellationToken ct)
    {
        string escaped = JsonEncodedText.Encode(selector).ToString();
        string expr = $"Boolean(document.querySelector(\"{escaped}\"))";

        while (!ct.IsCancellationRequested)
        {
            using JsonDocument evalDoc = await SendCommandAsync(
                "Runtime.evaluate",
                new CdpCommandParams { Expression = expr, ReturnByValue = true, AwaitPromise = true },
                ct);

            if (TryGetEvaluationResult(evalDoc, out JsonElement valEl) &&
                valEl.ValueKind == JsonValueKind.True)
            {
                return;
            }

            await Task.Delay(30, ct);
        }
    }

    private async Task<string?> EvaluateStringAsync(string expression, CancellationToken ct)
    {
        using JsonDocument doc = await SendCommandAsync(
            "Runtime.evaluate",
            new CdpCommandParams { Expression = expression, ReturnByValue = true, AwaitPromise = true },
            ct);

        if (!TryGetEvaluationResult(doc, out JsonElement valEl))
            return null;

        return valEl.ValueKind switch
        {
            JsonValueKind.String => valEl.GetString(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => valEl.GetRawText()
        };
    }

    private static bool TryGetEvaluationResult(JsonDocument doc, out JsonElement value)
    {
        if (doc.RootElement.TryGetProperty("result", out JsonElement outer) &&
            outer.TryGetProperty("result", out JsonElement inner) &&
            inner.TryGetProperty("value", out value))
        {
            return true;
        }
        value = default;
        return false;
    }

    private async Task<Uri> ResolveWebSocketEndpointAsync(CancellationToken ct)
    {
        if (_connection.WebSocketEndpoint is not null)
        {
            SsrfGuard.ValidateWebSocketUri(_connection.WebSocketEndpoint, expectedHttpOrigin: null, _connection.AllowLoopbackForTesting);
            return _connection.WebSocketEndpoint;
        }

        if (_connection.HttpEndpoint is not null)
        {
            SsrfGuard.ValidateHttpUri(_connection.HttpEndpoint, _connection.AllowLoopbackForTesting);
            return await DiscoverWebSocketFromHttpAsync(_connection.HttpEndpoint, ct);
        }

        string? exe = _connection.BrowserExecutablePath;
        if (string.IsNullOrWhiteSpace(exe))
            exe = TryFindBrowserExecutable();

        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            throw new FileNotFoundException(
                "No Chrome/Edge/Chromium executable found and neither WebSocketEndpoint nor HttpEndpoint was provided for CdpPageRenderer.");
        }

        return await LaunchHeadlessBrowserAsync(exe, ct);
    }

    private async Task<Uri> DiscoverWebSocketFromHttpAsync(Uri httpEndpoint, CancellationToken ct)
    {
        var listUri = new Uri(httpEndpoint, "/json/list");
        var (listResp, _) = await SsrfGuard.SendSafeGetAsync(
            _http, listUri,
            allowLoopbackForTesting: _connection.AllowLoopbackForTesting,
            sameHostOnly: true,
            cancellationToken: ct);
        using (listResp)
        {
            listResp.EnsureSuccessStatusCode();
            string listJson = await SsrfGuard.ReadBoundedStringAsync(listResp.Content, SsrfGuard.DefaultMaxCdpJsonBytes, ct);
            List<CdpTargetInfo>? targets = JsonSerializer.Deserialize(listJson, CdpJsonContext.Default.ListCdpTargetInfo);
            CdpTargetInfo? pageTarget = targets?.FirstOrDefault(t =>
                string.Equals(t.Type, "page", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(t.WebSocketDebuggerUrl))
                ?? targets?.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.WebSocketDebuggerUrl));

            if (pageTarget?.WebSocketDebuggerUrl is not null &&
                Uri.TryCreate(pageTarget.WebSocketDebuggerUrl, UriKind.Absolute, out Uri? wsUri))
            {
                SsrfGuard.ValidateWebSocketUri(wsUri, httpEndpoint, _connection.AllowLoopbackForTesting);
                return wsUri;
            }
        }

        var versionUri = new Uri(httpEndpoint, "/json/version");
        var (verResp, _) = await SsrfGuard.SendSafeGetAsync(
            _http, versionUri,
            allowLoopbackForTesting: _connection.AllowLoopbackForTesting,
            sameHostOnly: true,
            cancellationToken: ct);
        using (verResp)
        {
            verResp.EnsureSuccessStatusCode();
            string verJson = await SsrfGuard.ReadBoundedStringAsync(verResp.Content, SsrfGuard.DefaultMaxCdpJsonBytes, ct);
            CdpTargetInfo? verInfo = JsonSerializer.Deserialize(verJson, CdpJsonContext.Default.CdpTargetInfo);
            if (verInfo?.WebSocketDebuggerUrl is not null &&
                Uri.TryCreate(verInfo.WebSocketDebuggerUrl, UriKind.Absolute, out Uri? verWsUri))
            {
                SsrfGuard.ValidateWebSocketUri(verWsUri, httpEndpoint, _connection.AllowLoopbackForTesting);
                return verWsUri;
            }
        }

        throw new InvalidOperationException($"CDP endpoint '{httpEndpoint}' returned no webSocketDebuggerUrl.");
    }

    private async Task<Uri> LaunchHeadlessBrowserAsync(string executablePath, CancellationToken ct)
    {
        _tempProfileDir = Path.Combine(Path.GetTempPath(), "glacier_cdp_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempProfileDir);

        var psi = new ProcessStartInfo
        {
            FileName = executablePath,
            Arguments = $"--headless=new --disable-gpu --no-first-run --no-default-browser-check --remote-debugging-port=0 \"--user-data-dir={_tempProfileDir}\" about:blank",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };

        var proc = new Process { StartInfo = psi };
        if (!proc.Start())
            throw new InvalidOperationException($"Failed to launch browser executable '{executablePath}'.");

        _browserProcess = proc;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_connection.ConnectTimeout);

        while (!timeoutCts.IsCancellationRequested)
        {
            string? line = await proc.StandardError.ReadLineAsync(timeoutCts.Token);
            if (line is null)
                break;

            int marker = line.IndexOf("DevTools listening on ", StringComparison.OrdinalIgnoreCase);
            if (marker >= 0)
            {
                string rawWs = line[(marker + "DevTools listening on ".Length)..].Trim();
                if (Uri.TryCreate(rawWs, UriKind.Absolute, out Uri? browserWs))
                {
                    var httpBase = new UriBuilder(browserWs)
                    {
                        Scheme = Uri.UriSchemeHttp,
                        Path = "/"
                    }.Uri;
                    return await DiscoverWebSocketFromHttpAsync(httpBase, timeoutCts.Token);
                }
            }
        }

        throw new TimeoutException($"Timed out waiting for DevTools WebSocket endpoint from '{executablePath}'.");
    }

    private async Task<JsonDocument> SendCommandAsync(string method, CdpCommandParams? @params, CancellationToken ct)
    {
        ClientWebSocket? ws = _ws;
        if (ws is null || ws.State != WebSocketState.Open)
            throw new InvalidOperationException("CDP WebSocket is not connected.");

        int id = Interlocked.Increment(ref _nextCommandId);
        var tcs = new TaskCompletionSource<JsonDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        try
        {
            var req = new CdpCommandRequest { Id = id, Method = method, Params = @params };
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(req, CdpJsonContext.Default.CdpCommandRequest);
            await ws.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, ct);

            JsonDocument respDoc = await tcs.Task.WaitAsync(ct);
            if (respDoc.RootElement.TryGetProperty("error", out JsonElement errEl))
            {
                string msg = errEl.TryGetProperty("message", out JsonElement msgEl) ? (msgEl.GetString() ?? "CDP error") : errEl.GetRawText();
                respDoc.Dispose();
                throw new InvalidOperationException($"CDP '{method}' failed: {msg}");
            }
            return respDoc;
        }
        catch
        {
            _pending.TryRemove(id, out _);
            throw;
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        using var ms = new MemoryStream();
        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                ms.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                        return;
                    if (result.Count > 0)
                    {
                        if (ms.Length + result.Count > SsrfGuard.DefaultMaxWebSocketFrameBytes)
                            throw new InvalidDataException($"CDP WebSocket frame exceeded maximum allowed size of {SsrfGuard.DefaultMaxWebSocketFrameBytes} bytes.");
                        ms.Write(buffer, 0, result.Count);
                    }
                }
                while (!result.EndOfMessage);

                if (ms.Length == 0)
                    continue;

                byte[] frameBytes = ms.ToArray();
                JsonDocument? doc = null;
                try
                {
                    doc = JsonDocument.Parse(frameBytes);
                    JsonElement root = doc.RootElement;

                    if (root.TryGetProperty("id", out JsonElement idEl) && idEl.TryGetInt32(out int respId))
                    {
                        if (_pending.TryRemove(respId, out TaskCompletionSource<JsonDocument>? tcs))
                        {
                            tcs.TrySetResult(doc);
                            doc = null;
                        }
                    }
                    else if (root.TryGetProperty("method", out JsonElement methodEl))
                    {
                        string? eventName = methodEl.GetString();
                        if (string.Equals(eventName, "Page.loadEventFired", StringComparison.Ordinal))
                        {
                            Volatile.Read(ref _loadEventTcs)?.TrySetResult(true);
                        }
                    }
                }
                catch (JsonException)
                {
                    // Ignore malformed frame
                }
                finally
                {
                    doc?.Dispose();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            foreach (KeyValuePair<int, TaskCompletionSource<JsonDocument>> kvp in _pending)
            {
                if (_pending.TryRemove(kvp.Key, out TaskCompletionSource<JsonDocument>? waiter))
                    waiter.TrySetCanceled();
            }
            Volatile.Read(ref _loadEventTcs)?.TrySetCanceled();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_receiveCts is not null)
        {
            await _receiveCts.CancelAsync();
            _receiveCts.Dispose();
            _receiveCts = null;
        }

        if (_ws is not null)
        {
            try
            {
                if (_ws.State == WebSocketState.Open)
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", closeCts.Token);
                }
            }
            catch { }
            _ws.Dispose();
            _ws = null;
        }

        if (_receiveTask is not null)
        {
            try { await _receiveTask; } catch { }
            _receiveTask = null;
        }

        if (_browserProcess is not null)
        {
            try
            {
                if (!_browserProcess.HasExited)
                    _browserProcess.Kill(entireProcessTree: true);
            }
            catch { }
            _browserProcess.Dispose();
            _browserProcess = null;
        }

        if (!string.IsNullOrEmpty(_tempProfileDir))
        {
            try
            {
                if (Directory.Exists(_tempProfileDir))
                    Directory.Delete(_tempProfileDir, recursive: true);
            }
            catch { }
            _tempProfileDir = null;
        }

        if (_ownsHttp)
            _http.Dispose();

        _connectGate.Dispose();
        _commandGate.Dispose();
    }
}
