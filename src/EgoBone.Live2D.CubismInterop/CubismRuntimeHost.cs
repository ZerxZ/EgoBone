using System.Reflection;
using System.Runtime.InteropServices;
using EgoBone.Core.Models;

namespace EgoBone.Live2D.CubismInterop;

public sealed record CubismProbeResult(
    bool IsAvailable,
    string? LoadedLibraryPath,
    uint CoreVersion,
    string StatusMessage);

/// <summary>
/// Dynamic runtime prober for user-supplied Live2DCubismCore libraries with graceful degradation when absent.
/// </summary>
public static class CubismRuntimeHost
{
    private static string? s_customLibraryPath;
    private static bool s_resolverRegistered;

#if NET9_0_OR_GREATER
    private static readonly System.Threading.Lock s_sync = new();
#else
    private static readonly object s_sync = new();
#endif

    public static CubismProbeResult Probe(string? explicitLibraryPath = null)
    {
        lock (s_sync)
        {
            if (!s_resolverRegistered)
            {
                NativeLibrary.SetDllImportResolver(typeof(CubismCoreNative).Assembly, ResolveLibrary);
                s_resolverRegistered = true;
            }

            List<string> candidates = [];
            if (!string.IsNullOrWhiteSpace(explicitLibraryPath))
            {
                candidates.Add(explicitLibraryPath);
            }

            string? envPath = Environment.GetEnvironmentVariable("EGOBONE_CUBISM_CORE_PATH");
            if (!string.IsNullOrWhiteSpace(envPath))
            {
                candidates.Add(envPath);
            }

            string platformName = GetPlatformLibraryFileName();
            candidates.Add(Path.Combine(AppContext.BaseDirectory, platformName));
            candidates.Add(platformName);

            foreach (string candidate in candidates)
            {
                if (NativeLibrary.TryLoad(candidate, out nint handle))
                {
                    NativeLibrary.Free(handle);
                    s_customLibraryPath = candidate;
                    try
                    {
                        uint version = CubismCoreNative.GetVersion();
                        return new CubismProbeResult(
                            true,
                            candidate,
                            version,
                            $"Loaded user-supplied Live2DCubismCore (version 0x{version:X8}) from '{candidate}'.");
                    }
                    catch (Exception ex)
                    {
                        return new CubismProbeResult(
                            false,
                            candidate,
                            0,
                            $"Library '{candidate}' loaded but failed csmGetVersion: {ex.Message}");
                    }
                }
            }

            return new CubismProbeResult(
                false,
                null,
                0,
                $"User-supplied {platformName} not found. Place it beside the executable or set EGOBONE_CUBISM_CORE_PATH; EgoBone degrades gracefully to native .ebone runtime.");
        }
    }

    private static nint ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, CubismCoreNative.LibraryName, StringComparison.Ordinal))
        {
            return nint.Zero;
        }

        if (!string.IsNullOrEmpty(s_customLibraryPath) && NativeLibrary.TryLoad(s_customLibraryPath, out nint customHandle))
        {
            return customHandle;
        }

        return NativeLibrary.TryLoad(GetPlatformLibraryFileName(), assembly, searchPath, out nint defaultHandle)
            ? defaultHandle
            : nint.Zero;
    }

    private static string GetPlatformLibraryFileName()
    {
        if (OperatingSystem.IsWindows()) return "Live2DCubismCore.dll";
        if (OperatingSystem.IsMacOS()) return "libLive2DCubismCore.dylib";
        return "libLive2DCubismCore.so";
    }
}

/// <summary>
/// Clean-room C# 14 upper-layer parameter evaluation pipeline inspired by CubismNativeFramework
/// evaluation order: eye blink -> breathing -> 5-vowel lip-sync -> pose fade.
/// </summary>
public sealed class CubismParameterPipeline
{
    private float _elapsedSeconds;
    private float _nextBlinkTimeSeconds = 3.2f;
    private float _blinkTimer;
    private bool _isBlinking;

    public float BlinkIntervalSeconds { get; set; } = 3.5f;
    public float BlinkDurationSeconds { get; set; } = 0.16f;
    public float BreathCycleSeconds { get; set; } = 3.2345f;

    /// <summary>
    /// Advances deterministic procedural parameter evaluation (blink, breath, lip-sync) on a parameter map.
    /// </summary>
    public void Evaluate(IDictionary<string, float> parameters, float deltaSeconds)
    {
        if (deltaSeconds <= 0f)
        {
            return;
        }

        _elapsedSeconds += deltaSeconds;

        // 1. Eye blink cycle (smooth cosine close/open)
        if (!_isBlinking && _elapsedSeconds >= _nextBlinkTimeSeconds)
        {
            _isBlinking = true;
            _blinkTimer = 0f;
        }

        float eyeOpen = 1f;
        if (_isBlinking)
        {
            _blinkTimer += deltaSeconds;
            float t = _blinkTimer / System.Math.Max(0.05f, BlinkDurationSeconds);
            if (t >= 1f)
            {
                _isBlinking = false;
                _nextBlinkTimeSeconds = _elapsedSeconds + BlinkIntervalSeconds;
                eyeOpen = 1f;
            }
            else
            {
                eyeOpen = 0.5f + (0.5f * MathF.Cos(t * MathF.Tau));
            }
        }

        parameters["ParamEyeLOpen"] = eyeOpen;
        parameters["ParamEyeROpen"] = eyeOpen;

        // 2. Natural idle breathing oscillator
        float breathPhase = (_elapsedSeconds * MathF.Tau) / System.Math.Max(0.5f, BreathCycleSeconds);
        parameters["ParamBreath"] = 0.5f + (0.5f * MathF.Sin(breathPhase));

        // 3. 5-vowel lip-sync fusion into ParamMouthOpenY and ParamMouthForm
        float vA = parameters.TryGetValue("VowelA", out float a) ? a : 0f;
        float vI = parameters.TryGetValue("VowelI", out float i) ? i : 0f;
        float vU = parameters.TryGetValue("VowelU", out float u) ? u : 0f;
        float vE = parameters.TryGetValue("VowelE", out float e) ? e : 0f;
        float vO = parameters.TryGetValue("VowelO", out float o) ? o : 0f;

        float vowelEnergy = vA + vI + vU + vE + vO;
        if (vowelEnergy > 1e-4f)
        {
            parameters["ParamMouthOpenY"] = System.Math.Clamp((vA * 1.0f) + (vO * 0.85f) + (vE * 0.65f) + (vU * 0.35f) + (vI * 0.25f), 0f, 1f);
            parameters["ParamMouthForm"] = System.Math.Clamp((vI * 0.9f) + (vE * 0.5f) - (vU * 0.8f) - (vO * 0.6f), -1f, 1f);
        }
    }

    public static Dictionary<string, float> CreateParameterMap(EgoDocument document)
    {
        Dictionary<string, float> map = new(document.Parameters.Count, StringComparer.Ordinal);
        foreach (EgoParameter p in document.Parameters)
        {
            map[p.Id] = p.CurrentValue;
        }

        return map;
    }
}
