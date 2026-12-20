using System.Drawing;
using Photino.NET;

namespace EgoBone.Viewer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        string wwwroot = ResolveWwwRoot();
        (string? initialEbone, string? snapshotDir) = ParseArgs(args);

        if (!string.IsNullOrWhiteSpace(snapshotDir))
        {
            Directory.CreateDirectory(snapshotDir);
        }

        using LocalAssetServer server = new(wwwroot, initialEbone);

        string title = initialEbone is not null
            ? $"EgoBone Studio Viewer — {Path.GetFileName(initialEbone)}"
            : "EgoBone Studio Viewer — WebGL2 (.ebone)";

        string loadUrl = string.IsNullOrWhiteSpace(snapshotDir)
            ? server.BaseUrl
            : $"{server.BaseUrl}?debugSnapshot=1";

        PhotinoWindow window = new PhotinoWindow()
            .SetTitle(title)
            .SetUseOsDefaultSize(false)
            .SetSize(new Size(1180, 860))
            .SetMinSize(820, 620)
            .Center()
            .SetResizable(true)
            .SetDevToolsEnabled(true)
            .SetLogVerbosity(0)
            .RegisterWebMessageReceivedHandler((sender, message) =>
            {
                if (sender is not PhotinoWindow win)
                {
                    return;
                }

                if (!string.IsNullOrWhiteSpace(snapshotDir) && message.StartsWith("snapshot:", StringComparison.Ordinal))
                {
                    int first = message.IndexOf(':', 9);
                    if (first > 9)
                    {
                        string name = message[9..first];
                        string b64 = message[(first + 1)..];
                        byte[] pngBytes = Convert.FromBase64String(b64);
                        File.WriteAllBytes(Path.Combine(snapshotDir, $"{name}.png"), pngBytes);
                    }

                    return;
                }

                if (!string.IsNullOrWhiteSpace(snapshotDir) && string.Equals(message, "snapshot-done", StringComparison.Ordinal))
                {
                    win.Close();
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
                        win.SetTitle($"EgoBone Studio Viewer — {Path.GetFileName(selected[0])}");
                        win.SendWebMessage("reload-ebone");
                    }
                }
            })
            .Load(loadUrl);

        if (!string.IsNullOrWhiteSpace(snapshotDir))
        {
            // Safety watchdog so automated QA snapshots can never hang
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(15));
                try { window.Close(); } catch { }
            });
        }

        window.WaitForClose();
    }

    private static (string? EbonePath, string? SnapshotDir) ParseArgs(string[] args)
    {
        string? eboneArg = null;
        string? snapshotDir = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--snapshot-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                snapshotDir = Path.GetFullPath(args[++i]);
            }
            else if (!args[i].StartsWith("--", StringComparison.Ordinal) && eboneArg is null)
            {
                eboneArg = args[i];
            }
        }

        string? resolved = ResolveInitialEbonePath(eboneArg is not null ? [eboneArg] : []);
        return (resolved, snapshotDir);
    }

    private static string ResolveWwwRoot()
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(bundled) && File.Exists(Path.Combine(bundled, "demo", "index.html")))
        {
            return bundled;
        }

        // Development fallback: locate runtimes/web from current or parent directories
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

        // Search upward for workspace/tasks/gemini_chan/exports/gemini_chan.ebone or any *.ebone export
        string[] probeRoots = [Environment.CurrentDirectory, AppContext.BaseDirectory];
        foreach (string root in probeRoots)
        {
            DirectoryInfo? dir = new(root);
            while (dir is not null)
            {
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
