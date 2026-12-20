using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EgoBone.Core.Intake;
using EgoBone.Core.Models;
using EgoBone.Core.Pipeline;
using EgoBone.Core.Workspace;
using EgoBone.Live2D.CubismInterop;
using SkiaSharp;

namespace EgoBone.Viewer;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SpineExportManifestDto))]
[JsonSerializable(typeof(PsdExportInfoDto))]
[JsonSerializable(typeof(PsdLayerEntryDto))]
[JsonSerializable(typeof(CubismManifestDto))]
internal partial class ViewerJsonContext : JsonSerializerContext;

internal sealed record CubismManifestDto(
    bool ModelAvailable,
    string? ModelUrl,
    string? ModelFileName,
    bool CoreJsAvailable,
    string? CoreJsUrl,
    bool NativeCoreDetected,
    string NativeCoreStatus);

internal sealed record SpineExportManifestDto(
    bool Available,
    string? ActiveDialect,
    string? JsonFileName,
    string? AtlasFileName,
    string? AtlasImageFileName,
    string? DirectoryPath,
    string[] AvailableDialects);

internal sealed record PsdLayerEntryDto(
    int Index,
    string Name,
    string FolderPath,
    int Left,
    int Top,
    int Width,
    int Height,
    byte Opacity);

internal sealed record PsdExportInfoDto(
    bool Available,
    string? PsdFileName,
    string? PsdFullPath,
    int CanvasWidth,
    int CanvasHeight,
    int LayerCount,
    bool CubismCoreDetected,
    string CubismStatus,
    List<PsdLayerEntryDto> Layers);

/// <summary>
/// Lightweight in-process loopback HTTP server hosting:
/// - WebGL2 &lt;ego-bone&gt; Studio frontend + active .ebone and hot-mounted .eskin packages
/// - Real exported Spine (.json + .atlas + .png) verification endpoints
/// - Real round-trip decoded Live2D Layered PSD (.psd) verification endpoints + CubismCore probe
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
    private string? _currentSkinPath;
    private string? _currentSpineJsonPath;
    private string? _currentPsdPath;
    private string? _currentCubismModelPath;
    private string? _currentCubismCoreJsPath;

    // Cached round-trip decoded PSD layers keyed by (path, lastWriteUtc)
    private string? _cachedPsdKey;
    private PsdExportInfoDto? _cachedPsdInfo;
    private Dictionary<int, byte[]> _cachedPsdLayerPngs = [];

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}/";

    public string? CurrentEbonePath
    {
        get { lock (_sync) return _currentEbonePath; }
        set
        {
            lock (_sync)
            {
                _currentEbonePath = value;
                AutoDiscoverCompanionExportsLocked();
            }
        }
    }

    public string? CurrentSkinPath
    {
        get { lock (_sync) return _currentSkinPath; }
        set { lock (_sync) _currentSkinPath = value; }
    }

    public string? CurrentSpineJsonPath
    {
        get { lock (_sync) return _currentSpineJsonPath; }
        set { lock (_sync) _currentSpineJsonPath = value; }
    }

    public string? CurrentPsdPath
    {
        get { lock (_sync) return _currentPsdPath; }
        set
        {
            lock (_sync)
            {
                _currentPsdPath = value;
                _cachedPsdKey = null;
            }
        }
    }

    public string? CurrentCubismModelPath
    {
        get { lock (_sync) return _currentCubismModelPath; }
        set
        {
            lock (_sync)
            {
                _currentCubismModelPath = value;
                AutoDiscoverCubismCoreJsLocked();
            }
        }
    }

    public string? CurrentCubismCoreJsPath
    {
        get { lock (_sync) return _currentCubismCoreJsPath; }
        set { lock (_sync) _currentCubismCoreJsPath = value; }
    }

    public LocalAssetServer(string wwwroot, string? initialEbonePath)
    {
        _wwwroot = Path.GetFullPath(wwwroot);
        _currentEbonePath = initialEbonePath;
        lock (_sync)
        {
            AutoDiscoverCompanionExportsLocked();
        }

        Port = AllocateFreeLoopbackPort();
        _listener.Prefixes.Add(BaseUrl);
        _listener.Start();
        _serveTask = Task.Run(() => ServeLoopAsync(_cts.Token));
    }

    private void AutoDiscoverCompanionExportsLocked()
    {
        if (string.IsNullOrWhiteSpace(_currentEbonePath)) return;
        string? exportDir = Path.GetDirectoryName(_currentEbonePath);
        if (string.IsNullOrWhiteSpace(exportDir) || !Directory.Exists(exportDir)) return;

        // Auto-discover companion Spine export (prefer spine43 -> spine42 -> spine41 -> spine38)
        if (string.IsNullOrWhiteSpace(_currentSpineJsonPath) || !File.Exists(_currentSpineJsonPath))
        {
            foreach (string sub in new[] { "spine43", "spine42", "spine41", "spine38" })
            {
                string dir = Path.Combine(exportDir, sub);
                if (Directory.Exists(dir))
                {
                    string? json = Directory.GetFiles(dir, "*.json").FirstOrDefault();
                    if (json is not null)
                    {
                        _currentSpineJsonPath = json;
                        break;
                    }
                }
            }
        }

        // Auto-discover companion Live2D layered PSD export
        if (string.IsNullOrWhiteSpace(_currentPsdPath) || !File.Exists(_currentPsdPath))
        {
            string? psd = Directory.GetFiles(exportDir, "*.psd").FirstOrDefault();
            if (psd is not null)
            {
                _currentPsdPath = psd;
                _cachedPsdKey = null;
            }
        }

        // Auto-discover user-supplied Live2D Cubism .model3.json & live2dcubismcore.min.js if present
        if (string.IsNullOrWhiteSpace(_currentCubismModelPath) || !File.Exists(_currentCubismModelPath))
        {
            string? model3 = Directory.GetFiles(exportDir, "*.model3.json", SearchOption.AllDirectories).FirstOrDefault();
            if (model3 is not null) _currentCubismModelPath = model3;
        }

        AutoDiscoverCubismCoreJsLocked();
    }

    private void AutoDiscoverCubismCoreJsLocked()
    {
        if (!string.IsNullOrWhiteSpace(_currentCubismCoreJsPath) && File.Exists(_currentCubismCoreJsPath)) return;
        string?[] searchDirs =
        [
            Path.GetDirectoryName(_currentCubismModelPath ?? string.Empty),
            Path.GetDirectoryName(_currentEbonePath ?? string.Empty),
            Environment.CurrentDirectory,
            AppContext.BaseDirectory
        ];
        foreach (string? d in searchDirs)
        {
            if (string.IsNullOrWhiteSpace(d) || !Directory.Exists(d)) continue;
            string candidate = Path.Combine(d, "live2dcubismcore.min.js");
            if (File.Exists(candidate))
            {
                _currentCubismCoreJsPath = candidate;
                return;
            }
        }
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

            if (string.Equals(rawPath, "/skin.eskin", StringComparison.OrdinalIgnoreCase))
            {
                string? skin = CurrentSkinPath;
                if (string.IsNullOrWhiteSpace(skin) || !File.Exists(skin))
                {
                    res.StatusCode = 404;
                    await WriteTextAsync(res, "No .eskin package loaded.").ConfigureAwait(false);
                    return;
                }

                await WriteFileAsync(res, skin, "application/octet-stream").ConfigureAwait(false);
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
                await WriteBytesAsync(res, jsonBytes, "application/json; charset=utf-8").ConfigureAwait(false);
                return;
            }

            // --- REAL EXPORTED SPINE VERIFICATION ENDPOINTS ---
            if (rawPath.StartsWith("/export/spine/", StringComparison.OrdinalIgnoreCase))
            {
                await HandleSpineExportRequestAsync(context.Request, res, rawPath).ConfigureAwait(false);
                return;
            }

            // --- REAL ROUND-TRIP DECODED LIVE2D PSD VERIFICATION ENDPOINTS ---
            if (rawPath.StartsWith("/export/psd/", StringComparison.OrdinalIgnoreCase))
            {
                await HandlePsdExportRequestAsync(res, rawPath).ConfigureAwait(false);
                return;
            }

            // --- REAL LIVE2D CUBISM (.model3.json + user-supplied live2dcubismcore.min.js) ENDPOINTS ---
            if (rawPath.StartsWith("/export/cubism/", StringComparison.OrdinalIgnoreCase))
            {
                await HandleCubismRequestAsync(res, rawPath).ConfigureAwait(false);
                return;
            }

            string rel = rawPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            string candidate = Path.GetFullPath(Path.Combine(_wwwroot, rel));
            if (!IsPathInsideRoot(_wwwroot, candidate) || !File.Exists(candidate))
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

    private async Task HandleSpineExportRequestAsync(HttpListenerRequest req, HttpListenerResponse res, string rawPath)
    {
        // Allow switching sibling dialect folder via ?dialect=spine43|spine42|spine41|spine38
        string? requestedDialect = req.QueryString["dialect"];
        if (!string.IsNullOrWhiteSpace(requestedDialect))
        {
            string? eboneDir = Path.GetDirectoryName(CurrentEbonePath ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(eboneDir))
            {
                string dialectDir = Path.Combine(eboneDir, requestedDialect);
                if (Directory.Exists(dialectDir))
                {
                    string? jsonFile = Directory.GetFiles(dialectDir, "*.json").FirstOrDefault();
                    if (jsonFile is not null)
                    {
                        CurrentSpineJsonPath = jsonFile;
                    }
                }
            }
        }

        string? spineJson = CurrentSpineJsonPath;
        string? spineDir = string.IsNullOrWhiteSpace(spineJson) ? null : Path.GetDirectoryName(spineJson);
        string? atlasFile = null;
        string? imageFile = null;

        if (!string.IsNullOrWhiteSpace(spineJson) && File.Exists(spineJson) && !string.IsNullOrWhiteSpace(spineDir))
        {
            string stem = Path.GetFileNameWithoutExtension(spineJson);
            string candidateAtlas = Path.Combine(spineDir, $"{stem}.atlas");
            atlasFile = File.Exists(candidateAtlas) ? candidateAtlas : Directory.GetFiles(spineDir, "*.atlas").FirstOrDefault();
            string candidatePng = Path.Combine(spineDir, $"{stem}.png");
            imageFile = File.Exists(candidatePng) ? candidatePng : Directory.GetFiles(spineDir, "*.png").FirstOrDefault();
        }

        if (string.Equals(rawPath, "/export/spine/manifest", StringComparison.OrdinalIgnoreCase))
        {
            List<string> dialects = [];
            string? eboneDir = Path.GetDirectoryName(CurrentEbonePath ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(eboneDir) && Directory.Exists(eboneDir))
            {
                foreach (string sub in new[] { "spine43", "spine42", "spine41", "spine38" })
                {
                    string d = Path.Combine(eboneDir, sub);
                    if (Directory.Exists(d) && Directory.GetFiles(d, "*.json").Length > 0)
                    {
                        dialects.Add(sub);
                    }
                }
            }

            string? activeDialect = !string.IsNullOrWhiteSpace(spineDir) ? Path.GetFileName(spineDir) : null;
            SpineExportManifestDto dto = new(
                Available: !string.IsNullOrWhiteSpace(spineJson) && File.Exists(spineJson) && atlasFile is not null && imageFile is not null,
                ActiveDialect: activeDialect,
                JsonFileName: spineJson is not null ? Path.GetFileName(spineJson) : null,
                AtlasFileName: atlasFile is not null ? Path.GetFileName(atlasFile) : null,
                AtlasImageFileName: imageFile is not null ? Path.GetFileName(imageFile) : null,
                DirectoryPath: spineDir,
                AvailableDialects: [.. dialects]);

            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(dto, ViewerJsonContext.Default.SpineExportManifestDto);
            await WriteBytesAsync(res, bytes, "application/json; charset=utf-8").ConfigureAwait(false);
            return;
        }

        if (string.Equals(rawPath, "/export/spine/skeleton.json", StringComparison.OrdinalIgnoreCase) && spineJson is not null)
        {
            await WriteFileAsync(res, spineJson, "application/json; charset=utf-8").ConfigureAwait(false);
            return;
        }

        if (string.Equals(rawPath, "/export/spine/skeleton.atlas", StringComparison.OrdinalIgnoreCase) && atlasFile is not null)
        {
            await WriteFileAsync(res, atlasFile, "text/plain; charset=utf-8").ConfigureAwait(false);
            return;
        }

        if (string.Equals(rawPath, "/export/spine/atlas.png", StringComparison.OrdinalIgnoreCase) && imageFile is not null)
        {
            await WriteFileAsync(res, imageFile, "image/png").ConfigureAwait(false);
            return;
        }

        // Serve any sibling file inside spineDir (e.g. /export/spine/<name>.png requested by official @esotericsoftware/spine-player!)
        if (!string.IsNullOrWhiteSpace(spineDir) && Directory.Exists(spineDir))
        {
            string fileName = Uri.UnescapeDataString(rawPath["/export/spine/".Length..]);
            string fullRoot = Path.GetFullPath(spineDir);
            string target = Path.GetFullPath(Path.Combine(fullRoot, fileName.Replace('/', Path.DirectorySeparatorChar)));
            if (IsPathInsideRoot(fullRoot, target) && File.Exists(target))
            {
                await WriteFileAsync(res, target, ResolveMimeType(target)).ConfigureAwait(false);
                return;
            }
        }

        res.StatusCode = 404;
        await WriteTextAsync(res, "Spine export resource not found.").ConfigureAwait(false);
    }

    private async Task HandlePsdExportRequestAsync(HttpListenerResponse res, string rawPath)
    {
        if (string.Equals(rawPath, "/export/psd/file.psd", StringComparison.OrdinalIgnoreCase))
        {
            string? psdPath = CurrentPsdPath;
            if (!string.IsNullOrWhiteSpace(psdPath) && File.Exists(psdPath))
            {
                await WriteFileAsync(res, psdPath, "application/octet-stream").ConfigureAwait(false);
                return;
            }

            res.StatusCode = 404;
            await WriteTextAsync(res, "No .psd file loaded.").ConfigureAwait(false);
            return;
        }

        (PsdExportInfoDto info, Dictionary<int, byte[]> layerPngs) = EnsurePsdDecoded();

        if (string.Equals(rawPath, "/export/psd/info", StringComparison.OrdinalIgnoreCase))
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(info, ViewerJsonContext.Default.PsdExportInfoDto);
            await WriteBytesAsync(res, bytes, "application/json; charset=utf-8").ConfigureAwait(false);
            return;
        }

        if (rawPath.StartsWith("/export/psd/layer/", StringComparison.OrdinalIgnoreCase) &&
            rawPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            string idxText = rawPath["/export/psd/layer/".Length..^4];
            if (int.TryParse(idxText, out int layerIdx) && layerPngs.TryGetValue(layerIdx, out byte[]? pngBytes))
            {
                await WriteBytesAsync(res, pngBytes, "image/png").ConfigureAwait(false);
                return;
            }
        }

        res.StatusCode = 404;
        await WriteTextAsync(res, "PSD export resource not found.").ConfigureAwait(false);
    }

    private async Task HandleCubismRequestAsync(HttpListenerResponse res, string rawPath)
    {
        string? modelPath = CurrentCubismModelPath;
        string? corePath = CurrentCubismCoreJsPath;
        CubismProbeResult nativeProbe = CubismRuntimeHost.Probe();

        if (string.Equals(rawPath, "/export/cubism/manifest", StringComparison.OrdinalIgnoreCase))
        {
            bool modelOk = !string.IsNullOrWhiteSpace(modelPath) && File.Exists(modelPath);
            bool coreOk = !string.IsNullOrWhiteSpace(corePath) && File.Exists(corePath);
            CubismManifestDto dto = new(
                ModelAvailable: modelOk,
                ModelUrl: modelOk ? $"/export/cubism/files/{Uri.EscapeDataString(Path.GetFileName(modelPath!))}" : null,
                ModelFileName: modelOk ? Path.GetFileName(modelPath!) : null,
                CoreJsAvailable: coreOk,
                CoreJsUrl: coreOk ? "/export/cubism/core.js" : null,
                NativeCoreDetected: nativeProbe.IsAvailable,
                NativeCoreStatus: nativeProbe.StatusMessage);

            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(dto, ViewerJsonContext.Default.CubismManifestDto);
            await WriteBytesAsync(res, bytes, "application/json; charset=utf-8").ConfigureAwait(false);
            return;
        }

        if (string.Equals(rawPath, "/export/cubism/core.js", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(corePath) && File.Exists(corePath))
        {
            await WriteFileAsync(res, corePath, "text/javascript; charset=utf-8").ConfigureAwait(false);
            return;
        }

        if (rawPath.StartsWith("/export/cubism/files/", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(modelPath) && File.Exists(modelPath))
        {
            string? modelDir = Path.GetDirectoryName(modelPath);
            if (!string.IsNullOrWhiteSpace(modelDir))
            {
                string rel = Uri.UnescapeDataString(rawPath["/export/cubism/files/".Length..]);
                string fullRoot = Path.GetFullPath(modelDir);
                string target = Path.GetFullPath(Path.Combine(fullRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (IsPathInsideRoot(fullRoot, target) && File.Exists(target))
                {
                    await WriteFileAsync(res, target, ResolveMimeType(target)).ConfigureAwait(false);
                    return;
                }
            }
        }

        res.StatusCode = 404;
        await WriteTextAsync(res, "Live2D Cubism resource not found.").ConfigureAwait(false);
    }

    private static bool IsPathInsideRoot(string rootDir, string candidatePath)
    {
        string rel = Path.GetRelativePath(Path.GetFullPath(rootDir), Path.GetFullPath(candidatePath));
        return rel != ".." &&
               !rel.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
               !rel.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal) &&
               !Path.IsPathRooted(rel);
    }

    private (PsdExportInfoDto Info, Dictionary<int, byte[]> LayerPngs) EnsurePsdDecoded()
    {
        lock (_sync)
        {
            string? psdPath = _currentPsdPath;
            CubismProbeResult cubism = CubismRuntimeHost.Probe();

            if (string.IsNullOrWhiteSpace(psdPath) || !File.Exists(psdPath))
            {
                return (new PsdExportInfoDto(false, null, null, 0, 0, 0, cubism.IsAvailable, cubism.StatusMessage, []), []);
            }

            string key = $"{psdPath}|{File.GetLastWriteTimeUtc(psdPath).Ticks}";
            if (string.Equals(_cachedPsdKey, key, StringComparison.Ordinal) && _cachedPsdInfo is not null)
            {
                return (_cachedPsdInfo, _cachedPsdLayerPngs);
            }

            ImportedPsdDocument doc = PsdImporter.ReadFile(psdPath);
            List<PsdLayerEntryDto> entries = [];
            Dictionary<int, byte[]> pngMap = [];

            int idx = 0;
            foreach (ImportedPsdLayer layer in doc.Layers)
            {
                if (layer.IsFolderMarker || layer.RgbaPixels is null || layer.Width <= 0 || layer.Height <= 0)
                {
                    continue;
                }

                using SKBitmap bmp = new(new SKImageInfo(layer.Width, layer.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
                layer.RgbaPixels.CopyTo(SourceIntakeAnalyzer.GetPixelSpan(bmp));
                using SKImage img = SKImage.FromBitmap(bmp);
                using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
                pngMap[idx] = data.ToArray();

                entries.Add(new PsdLayerEntryDto(
                    Index: idx,
                    Name: layer.Name,
                    FolderPath: layer.FolderPath,
                    Left: layer.Left,
                    Top: layer.Top,
                    Width: layer.Width,
                    Height: layer.Height,
                    Opacity: layer.Opacity));
                idx++;
            }

            _cachedPsdInfo = new PsdExportInfoDto(
                Available: true,
                PsdFileName: Path.GetFileName(psdPath),
                PsdFullPath: Path.GetFullPath(psdPath),
                CanvasWidth: doc.Canvas.Width,
                CanvasHeight: doc.Canvas.Height,
                LayerCount: entries.Count,
                CubismCoreDetected: cubism.IsAvailable,
                CubismStatus: cubism.StatusMessage,
                Layers: entries);
            _cachedPsdLayerPngs = pngMap;
            _cachedPsdKey = key;
            return (_cachedPsdInfo, _cachedPsdLayerPngs);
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
        await WriteBytesAsync(res, bytes, contentType).ConfigureAwait(false);
    }

    private static async Task WriteBytesAsync(HttpListenerResponse res, byte[] bytes, string contentType)
    {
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
        ".atlas" => "text/plain; charset=utf-8",
        ".ebone" or ".eskin" or ".eanim" => "application/octet-stream",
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
