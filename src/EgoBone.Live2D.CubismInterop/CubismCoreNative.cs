using System.Runtime.InteropServices;

namespace EgoBone.Live2D.CubismInterop;

/// <summary>
/// Source-generated [LibraryImport] P/Invoke bindings for a user-supplied Live2DCubismCore dynamic library.
/// EgoBone NEVER bundles or redistributes proprietary Live2D binaries.
/// </summary>
public static unsafe partial class CubismCoreNative
{
    public const string LibraryName = "Live2DCubismCore";

    [LibraryImport(LibraryName, EntryPoint = "csmGetVersion")]
    public static partial uint GetVersion();

    [LibraryImport(LibraryName, EntryPoint = "csmGetLatestMocVersion")]
    public static partial uint GetLatestMocVersion();

    [LibraryImport(LibraryName, EntryPoint = "csmGetMocVersion")]
    public static partial uint GetMocVersion(void* address, uint size);

    [LibraryImport(LibraryName, EntryPoint = "csmHasMocConsistency")]
    public static partial int HasMocConsistency(void* address, uint size);

    [LibraryImport(LibraryName, EntryPoint = "csmReviveMocInPlace")]
    public static partial void* ReviveMocInPlace(void* address, uint size);

    [LibraryImport(LibraryName, EntryPoint = "csmGetSizeofModel")]
    public static partial uint GetSizeofModel(void* moc);

    [LibraryImport(LibraryName, EntryPoint = "csmInitializeModelInPlace")]
    public static partial void* InitializeModelInPlace(void* moc, void* address, uint size);

    [LibraryImport(LibraryName, EntryPoint = "csmGetParameterCount")]
    public static partial int GetParameterCount(void* model);

    [LibraryImport(LibraryName, EntryPoint = "csmGetParameterIds")]
    public static partial byte** GetParameterIds(void* model);

    [LibraryImport(LibraryName, EntryPoint = "csmGetParameterMinimumValues")]
    public static partial float* GetParameterMinimumValues(void* model);

    [LibraryImport(LibraryName, EntryPoint = "csmGetParameterMaximumValues")]
    public static partial float* GetParameterMaximumValues(void* model);

    [LibraryImport(LibraryName, EntryPoint = "csmGetParameterDefaultValues")]
    public static partial float* GetParameterDefaultValues(void* model);

    [LibraryImport(LibraryName, EntryPoint = "csmGetParameterValues")]
    public static partial float* GetParameterValues(void* model);

    [LibraryImport(LibraryName, EntryPoint = "csmGetPartCount")]
    public static partial int GetPartCount(void* model);

    [LibraryImport(LibraryName, EntryPoint = "csmGetDrawableCount")]
    public static partial int GetDrawableCount(void* model);

    [LibraryImport(LibraryName, EntryPoint = "csmUpdateModel")]
    public static partial void UpdateModel(void* model);

    [LibraryImport(LibraryName, EntryPoint = "csmResetDrawableDynamicFlags")]
    public static partial void ResetDrawableDynamicFlags(void* model);
}
