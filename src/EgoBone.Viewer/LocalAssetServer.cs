using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using EgoBone.Core.Models;
using EgoBone.Core.Workspace;

namespace EgoBone.Viewer;

/// <summary>
/// Lightweight in-process loopback HTTP server hosting the WebGL2 &lt;ego-bone&gt; ES modules
/// and active .ebone package for Photino.NET across Windows WebView2, macOS WKWebView, and Linux WebKitGTK.
/// </summary>
internal sealed class LocalAssetServer : IDisposable
{
    private readonly string _wwwroot;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _serveTask;

#if NET9_0_OR_GREATER
    private readonly System.Threading.Lock _sync = new();
#else
    private readonly object _sync = new();
#endif

    private string? _currentEbonePath;

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}/";

    public string? CurrentEbonePath
    {
        get
        {
            lock (_sync)
            {
                return _currentEbonePath;
            }
        }
        set
        {
            lock (_sync)
            {
                _currentEbonePath = value;
            }
        }
    }

    public LocalAssetServer(string wwwroot, string? initialEbonePath)
    {
        _wwwroot = Path.GetFullPath(wwwroot);
        _currentEbonePath = initialEbonePath;
        Port = AllocateFreeLoopbackPort();

        _listener.Prefixes.Add(BaseUrl);
        _listener.Start();
        _serveTask = Task.Run(() => ServeLoopAsync(_cts.Token));
    }

    private async Task ServeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = Task.Run(() => HandleRequestAsync(context), ct);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext context)
    {
        HttpListenerResponse res = context.Response;
        res.Headers["Cache-Control"] = "no-store";

        try
        {
            string rawPath = context.Request.Url?.AbsolutePath ?? "/";

            if (rawPath is "/" or "/index.html")
            {
                await WriteFileAsync(res, Path.Combine(_wwwroot, "demo", "index.html"), "text/html; charset=utf-8").ConfigureAwait(false);
                return;
            }

            if (string.Equals(rawPath, "/character.ebone", StringComparison.OrdinalIgnoreCase))
            {
                string? ebone = CurrentEbonePath;
                if (string.IsNullOrWhiteSpace(ebone) || !File.Exists(ebone))
                {
                    res.StatusCode = 404;
                    await WriteTextAsync(res, "No .ebone package loaded yet.").ConfigureAwait(false);
                    return;
                }

                await WriteFileAsync(res, ebone, "application/octet-stream").ConfigureAwait(false);
                return;
            }

            if (string.Equals(rawPath, "/api/inspect", StringComparison.OrdinalIgnoreCase))
            {
                string? ebone = CurrentEbonePath;
                if (string.IsNullOrWhiteSpace(ebone) || !File.Exists(ebone))
                {
                    res.StatusCode = 404;
                    await WriteTextAsync(res, "{\"error\":\"No .ebone file loaded\"}").ConfigureAwait(false);
                    return;
                }

                EboneInspectResult info = RigPipelineService.InspectEbone(ebone);
                byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(info, EgoJsonContext.Default.EboneInspectResult);
                res.StatusCode = 200;
                res.ContentType = "application/json; charset=utf-8";
                res.ContentLength64 = jsonBytes.Length;
                await res.OutputStream.WriteAsync(jsonBytes).ConfigureAwait(false);
                return;
            }

            string rel = rawPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            string candidate = Path.GetFullPath(Path.Combine(_wwwroot, rel));
            if (!candidate.StartsWith(_wwwroot, StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate))
            {
                res.StatusCode = 404;
                await WriteTextAsync(res, $"Not found: {rawPath}").ConfigureAwait(false);
                return;
            }

            await WriteFileAsync(res, candidate, ResolveMimeType(candidate)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            res.StatusCode = 500;
            await WriteTextAsync(res, ex.Message).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                res.OutputStream.Close();
            }
            catch
            {
                // Ignore client disconnect during close
            }
        }
    }

    private static async Task WriteFileAsync(HttpListenerResponse res, string path, string contentType)
    {
        if (!File.Exists(path))
        {
            res.StatusCode = 404;
            await WriteTextAsync(res, $"File not found: {Path.GetFileName(path)}").ConfigureAwait(false);
            return;
        }

        byte[] bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        res.StatusCode = 200;
        res.ContentType = contentType;
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
    }

    private static async Task WriteTextAsync(HttpListenerResponse res, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        res.ContentType = "text/plain; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
    }

    private static string ResolveMimeType(string filePath) => Path.GetExtension(filePath).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".ebone" => "application/octet-stream",
        _ => "application/octet-stream"
    };

    private static int AllocateFreeLoopbackPort()
    {
        using TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            _listener.Stop();
            _listener.Close();
        }
        catch
        {
            // Ignore shutdown races
        }

        try
        {
            _serveTask.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // Ignore task cancellation
        }

        _cts.Dispose();
    }
}
