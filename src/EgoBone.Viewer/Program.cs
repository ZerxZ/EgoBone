using System.Drawing;
using EgoBone.Core.Intake;
using Photino.NET;
using SkiaSharp;

namespace EgoBone.Viewer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        string wwwroot = ResolveWwwRoot();
        (string? initialEbone, string? snapshotDir, string? exportStickersDir, string? snapshotExportsDir) = ParseArgs(args);
        string? effectiveSnapDir = snapshotDir ?? snapshotExportsDir;

        if (!string.IsNullOrWhiteSpace(effectiveSnapDir))
        {
            Directory.CreateDirectory(effectiveSnapDir);
        }

        if (!string.IsNullOrWhiteSpace(exportStickersDir))
        {
            Directory.CreateDirectory(exportStickersDir);
        }

        using LocalAssetServer server = new(wwwroot, initialEbone);

        string title = initialEbone is not null
            ? $"EgoBone Studio — {Path.GetFileName(initialEbone)}"
            : "EgoBone Studio — WebGL2 (.ebone)";

        string loadUrl = !string.IsNullOrWhiteSpace(snapshotExportsDir)
            ? $"{server.BaseUrl}?debugExports=1"
            : !string.IsNullOrWhiteSpace(snapshotDir)
                ? $"{server.BaseUrl}?debugSnapshot=1"
                : !string.IsNullOrWhiteSpace(exportStickersDir)
                    ? $"{server.BaseUrl}?exportStickers=1"
                    : server.BaseUrl;

        List<string> savedStickers = [];
        int stickerCounter = 0;
        FileSystemWatcher? eboneWatcher = null;
        DateTime lastReloadUtc = DateTime.MinValue;

        string ResolveInteractiveStickerDir()
        {
            if (!string.IsNullOrWhiteSpace(exportStickersDir))
            {
                return exportStickersDir;
            }

            string baseDir = Path.GetDirectoryName(server.CurrentEbonePath) ?? Environment.CurrentDirectory;
            string dir = Path.Combine(baseDir, "stickers");
            Directory.CreateDirectory(dir);
            return dir;
        }

        PhotinoWindow window = new PhotinoWindow()
            .SetTitle(title)
            .SetUseOsDefaultSize(false)
            .SetSize(new Size(1260, 880))
            .SetMinSize(860, 640)
            .Center()
            .SetResizable(true)
            .SetDevToolsEnabled(true)
            .SetLogVerbosity(0);

        void AttachHotReloadWatcher(string? ebonePath)
        {
            eboneWatcher?.Dispose();
            eboneWatcher = null;
            if (string.IsNullOrWhiteSpace(ebonePath)) return;

            string? dir = Path.GetDirectoryName(ebonePath);
            string fileName = Path.GetFileName(ebonePath);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;

            eboneWatcher = new FileSystemWatcher(dir, fileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime | NotifyFilters.FileName,
                EnableRaisingEvents = true
            };

            void OnChanged(object? _, FileSystemEventArgs __)
            {
                DateTime now = DateTime.UtcNow;
                if ((now - lastReloadUtc).TotalMilliseconds < 250) return;
                lastReloadUtc = now;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(180);
                    try { window.SendWebMessage("hot-reload-ebone"); } catch { }
                });
            }

            eboneWatcher.Changed += OnChanged;
            eboneWatcher.Created += OnChanged;
            eboneWatcher.Renamed += (_, _) => OnChanged(null, new FileSystemEventArgs(WatcherChangeTypes.Changed, dir, fileName));
        }

        window.RegisterWebMessageReceivedHandler((sender, message) =>
        {
            if (sender is not PhotinoWindow win)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(effectiveSnapDir) && message.StartsWith("snapshot:", StringComparison.Ordinal))
            {
                int first = message.IndexOf(':', 9);
                if (first > 9)
                {
                    string name = message[9..first];
                    string b64 = message[(first + 1)..];
                    File.WriteAllBytes(Path.Combine(effectiveSnapDir, $"{name}.png"), Convert.FromBase64String(b64));
                }

                return;
            }

            if (!string.IsNullOrWhiteSpace(effectiveSnapDir) && message.StartsWith("snapshot-log:", StringComparison.Ordinal))
            {
                File.AppendAllText(Path.Combine(effectiveSnapDir, "diag.log"), message["snapshot-log:".Length..] + Environment.NewLine);
                return;
            }

            if (!string.IsNullOrWhiteSpace(effectiveSnapDir) && string.Equals(message, "snapshot-done", StringComparison.Ordinal))
            {
                win.Close();
                return;
            }

            if (message.StartsWith("sticker:", StringComparison.Ordinal))
            {
                int first = message.IndexOf(':', 8);
                if (first > 8)
                {
                    string id = SanitizeFileName(message[8..first]);
                    string b64 = message[(first + 1)..];
                    string outDir = ResolveInteractiveStickerDir();
                    stickerCounter++;
                    string path = Path.Combine(outDir, $"{stickerCounter:D2}_{id}.png");
                    File.WriteAllBytes(path, Convert.FromBase64String(b64));
                    savedStickers.Add(path);
                }

                return;
            }

            if (string.Equals(message, "sticker-done", StringComparison.Ordinal))
            {
                string outDir = ResolveInteractiveStickerDir();
                if (savedStickers.Count > 0)
                {
                    StitchStickerContactSheet(savedStickers, Path.Combine(outDir, "stickers_sheet_4x3.png"));
                }

                savedStickers.Clear();
                stickerCounter = 0;

                if (!string.IsNullOrWhiteSpace(exportStickersDir))
                {
                    win.Close();
                }
                else
                {
                    win.SendWebMessage($"stickers-saved:{outDir}");
                }

                return;
            }

            if (string.Equals(message, "open-file", StringComparison.OrdinalIgnoreCase))
            {
                string[]? selected = win.ShowOpenFile(
                    title: "Open EgoBone Rig Package (.ebone)",
                    defaultPath: Path.GetDirectoryName(server.CurrentEbonePath) ?? Environment.CurrentDirectory,
                    multiSelect: false,
                    filters: [("EgoBone Package", ["*.ebone"]), ("All Files", ["*.*"])]);

                if (selected is { Length: > 0 } && File.Exists(selected[0]))
                {
                    server.CurrentEbonePath = selected[0];
                    AttachHotReloadWatcher(selected[0]);
                    win.SetTitle($"EgoBone Studio — {Path.GetFileName(selected[0])}");
                    win.SendWebMessage("reload-ebone");
                }

                return;
            }

            if (string.Equals(message, "open-skin", StringComparison.OrdinalIgnoreCase))
            {
                string[]? selected = win.ShowOpenFile(
                    title: "Load Incremental Outfit Skin (.eskin)",
                    defaultPath: Path.GetDirectoryName(server.CurrentEbonePath) ?? Environment.CurrentDirectory,
                    multiSelect: false,
                    filters: [("EgoBone Skin Package", ["*.eskin"]), ("All Files", ["*.*"])]);

                if (selected is { Length: > 0 } && File.Exists(selected[0]))
                {
                    server.CurrentSkinPath = selected[0];
                    win.SendWebMessage("reload-skin");
                }

                return;
            }

            if (string.Equals(message, "open-spine", StringComparison.OrdinalIgnoreCase))
            {
                string[]? selected = win.ShowOpenFile(
                    title: "Open Exported Spine Skeleton (.json)",
                    defaultPath: Path.GetDirectoryName(server.CurrentSpineJsonPath ?? server.CurrentEbonePath) ?? Environment.CurrentDirectory,
                    multiSelect: false,
                    filters: [("Spine Skeleton JSON", ["*.json"]), ("All Files", ["*.*"])]);

                if (selected is { Length: > 0 } && File.Exists(selected[0]))
                {
                    server.CurrentSpineJsonPath = selected[0];
                    win.SendWebMessage("reload-spine");
                }

                return;
            }

            if (string.Equals(message, "open-psd", StringComparison.OrdinalIgnoreCase))
            {
                string[]? selected = win.ShowOpenFile(
                    title: "Open Exported Live2D Layered PSD (.psd)",
                    defaultPath: Path.GetDirectoryName(server.CurrentPsdPath ?? server.CurrentEbonePath) ?? Environment.CurrentDirectory,
                    multiSelect: false,
                    filters: [("Adobe Photoshop PSD", ["*.psd"]), ("All Files", ["*.*"])]);

                if (selected is { Length: > 0 } && File.Exists(selected[0]))
                {
                    server.CurrentPsdPath = selected[0];
                    win.SendWebMessage("reload-psd");
                }

                return;
            }

            if (string.Equals(message, "open-cubism", StringComparison.OrdinalIgnoreCase))
            {
                string[]? selected = win.ShowOpenFile(
                    title: "Open Live2D Cubism Model (.model3.json)",
                    defaultPath: Path.GetDirectoryName(server.CurrentCubismModelPath ?? server.CurrentEbonePath) ?? Environment.CurrentDirectory,
                    multiSelect: false,
                    filters: [("Live2D Cubism Model", ["*.model3.json"]), ("All Files", ["*.*"])]);

                if (selected is { Length: > 0 } && File.Exists(selected[0]))
                {
                    server.CurrentCubismModelPath = selected[0];
                    win.SendWebMessage("reload-cubism");
                }

                return;
            }

            if (string.Equals(message, "open-cubism-core", StringComparison.OrdinalIgnoreCase))
            {
                string[]? selected = win.ShowOpenFile(
                    title: "Select User-Supplied Live2D Cubism Web Core (live2dcubismcore.min.js)",
                    defaultPath: Path.GetDirectoryName(server.CurrentCubismCoreJsPath ?? server.CurrentCubismModelPath ?? server.CurrentEbonePath) ?? Environment.CurrentDirectory,
                    multiSelect: false,
                    filters: [("Live2D Cubism Core JS", ["*.js"]), ("All Files", ["*.*"])]);

                if (selected is { Length: > 0 } && File.Exists(selected[0]))
                {
                    server.CurrentCubismCoreJsPath = selected[0];
                    win.SendWebMessage("reload-cubism");
                }
            }
        });

        AttachHotReloadWatcher(initialEbone);
        window.Load(loadUrl);

        if (!string.IsNullOrWhiteSpace(effectiveSnapDir) || !string.IsNullOrWhiteSpace(exportStickersDir))
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(25));
                try { window.Close(); } catch { }
            });
        }

        window.WaitForClose();
        eboneWatcher?.Dispose();
    }

    private static void StitchStickerContactSheet(IReadOnlyList<string> stickerPaths, string outputSheetPath)
    {
        const int cellSize = 512;
        const int cols = 4;
        int rows = (int)Math.Ceiling(stickerPaths.Count / (double)cols);
        if (rows <= 0) return;

        using SKBitmap sheet = new(new SKImageInfo(cols * cellSize, rows * cellSize, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (SKCanvas canvas = new(sheet))
        {
            canvas.Clear(SKColors.Transparent);
            for (int i = 0; i < stickerPaths.Count; i++)
            {
                if (!File.Exists(stickerPaths[i])) continue;
                using SKBitmap sticker = SourceIntakeAnalyzer.DecodeAsRgba8888(stickerPaths[i]);
                using SKBitmap premul = SourceIntakeAnalyzer.ConvertToRgba8888Premul(sticker);
                int c = i % cols;
                int r = i / cols;
                canvas.DrawBitmap(premul, new SKRect(c * cellSize, r * cellSize, (c + 1) * cellSize, (r + 1) * cellSize));
            }
        }

        using SKBitmap outUnpremul = SourceIntakeAnalyzer.ConvertToRgba8888Unpremul(sheet);
        SourceIntakeAnalyzer.SavePng(outUnpremul, outputSheetPath);
    }

    private static string SanitizeFileName(string raw)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        char[] chars = [.. raw.Select(c => invalid.Contains(c) ? '_' : c)];
        return chars.Length > 0 ? new string(chars) : "sticker";
    }

    private static (string? EbonePath, string? SnapshotDir, string? ExportStickersDir, string? SnapshotExportsDir) ParseArgs(string[] args)
    {
        string? eboneArg = null;
        string? snapshotDir = null;
        string? exportStickersDir = null;
        string? snapshotExportsDir = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--snapshot-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                snapshotDir = Path.GetFullPath(args[++i]);
            }
            else if (string.Equals(args[i], "--snapshot-exports", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                snapshotExportsDir = Path.GetFullPath(args[++i]);
            }
            else if (string.Equals(args[i], "--export-stickers", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                exportStickersDir = Path.GetFullPath(args[++i]);
            }
            else if (!args[i].StartsWith("--", StringComparison.Ordinal) && eboneArg is null)
            {
                eboneArg = args[i];
            }
        }

        string? resolved = ResolveInitialEbonePath(eboneArg is not null ? [eboneArg] : []);
        return (resolved, snapshotDir, exportStickersDir, snapshotExportsDir);
    }

    private static string ResolveWwwRoot()
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(bundled) && File.Exists(Path.Combine(bundled, "demo", "index.html")))
        {
            return bundled;
        }

        DirectoryInfo? dir = new(Environment.CurrentDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "runtimes", "web");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "demo", "index.html")))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return bundled;
    }

    private static string? ResolveInitialEbonePath(string[] args)
    {
        if (args.Length > 0 && File.Exists(args[0]))
        {
            return Path.GetFullPath(args[0]);
        }

        string[] probeRoots = [Environment.CurrentDirectory, AppContext.BaseDirectory];
        foreach (string root in probeRoots)
        {
            DirectoryInfo? dir = new(root);
            while (dir is not null)
            {
                string preferredLive2d = Path.Combine(dir.FullName, "workspace", "tasks", "gemini_chan_4pass_demo", "exports", "gemini_chan_live2d.ebone");
                if (File.Exists(preferredLive2d))
                {
                    return preferredLive2d;
                }

                string preferred = Path.Combine(dir.FullName, "workspace", "tasks", "gemini_chan", "exports", "gemini_chan.ebone");
                if (File.Exists(preferred))
                {
                    return preferred;
                }

                string workspaceTasks = Path.Combine(dir.FullName, "workspace", "tasks");
                if (Directory.Exists(workspaceTasks))
                {
                    string? anyEbone = Directory.GetFiles(workspaceTasks, "*.ebone", SearchOption.AllDirectories).FirstOrDefault();
                    if (anyEbone is not null)
                    {
                        return anyEbone;
                    }
                }

                dir = dir.Parent;
            }
        }

        return null;
    }
}
