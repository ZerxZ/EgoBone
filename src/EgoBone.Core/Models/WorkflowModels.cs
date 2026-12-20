using EgoBone.Core.Math;

namespace EgoBone.Core.Models;

/// <summary>
/// Extracted metadata from PNG tEXt / iTXt / zTXt chunks (NAI5, A1111, ComfyUI).
/// </summary>
public sealed class PngPromptMetadata
{
    public string SourceGenerator { get; set; } = "Unknown";
    public string RawPrompt { get; set; } = string.Empty;
    public string NegativePrompt { get; set; } = string.Empty;
    public List<string> NormalizedTags { get; set; } = [];
    public Dictionary<string, string> RawChunks { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Output of Step-0 deterministic intake analysis (egobone_plan_task).
/// </summary>
public sealed class TaskPlanManifest
{
    public required string TaskId { get; set; }
    public required string TaskDirectory { get; set; }
    public required string SourceImagePath { get; set; }
    public string? CleanSourcePath { get; set; }
    public CanvasSize Canvas { get; set; }
    public BackgroundType Background { get; set; }
    public CharacterFramingMode Framing { get; set; }
    public PixelBbox OpaqueBounds { get; set; }
    public Vec2 RootOriginImagePx { get; set; }
    public PngPromptMetadata PromptMetadata { get; set; } = new();
    public int MaxConcurrentJobs { get; set; } = 3;
    public string RequiredCapability { get; set; } = "image_generation";
    public List<LayerDecompositionJob> Jobs { get; set; } = [];
    public List<string> PrunedOptionalLayers { get; set; } = [];
    public string HandoffPromptPath { get; set; } = string.Empty;
    public string NextAction { get; set; } = string.Empty;
}

public sealed class LayerDecompositionJob
{
    public int Round { get; set; }
    public required string RoundName { get; set; }
    public required string LayerId { get; set; }
    public required string OutputFile { get; set; }
    public required string FolderGroup { get; set; }
    public int ZOrder { get; set; }
    public required string RequiredCapability { get; set; }
    public bool IsCutoutStage { get; set; }
    public bool IsTranslucentBlush { get; set; }
    public bool PinBottomEdge { get; set; }
    public string StencilModeHint { get; set; } = "None";
    public string? StencilMaskTarget { get; set; }
    public required string PromptInstruction { get; set; }
}

/// <summary>
/// Text-readable quantitative QA verification result (egobone_verify_layers).
/// </summary>
public sealed class QaVerificationReport
{
    public required string TaskId { get; set; }
    public bool Passed { get; set; }
    public float OverallSsim { get; set; }
    public float SsimThreshold { get; set; } = 0.96f;
    public int LayersProcessed { get; set; }
    public int LayersAlignedWithEcc { get; set; }
    public string HeatmapPath { get; set; } = string.Empty;
    public List<VerifiedLayerSummary> VerifiedLayers { get; set; } = [];
    public List<FailedLayerDiagnostic> FailedLayers { get; set; } = [];
    public string Guidance { get; set; } = string.Empty;
}

public sealed class VerifiedLayerSummary
{
    public required string LayerFile { get; set; }
    public required string VerifiedFile { get; set; }
    public bool WasResampled { get; set; }
    public int AlphaSnappedPixels { get; set; }
    public int GraftedPixels { get; set; }
    public bool EccConverged { get; set; }
    public float EccShiftX { get; set; }
    public float EccShiftY { get; set; }
    public float LayerSsim { get; set; }
    public PixelBbox OpaqueBounds { get; set; }
}

public sealed class FailedLayerDiagnostic
{
    public required string LayerFile { get; set; }
    public required string IssueCode { get; set; }
    public PixelBbox PixelBbox { get; set; }
    public float MeasuredSsim { get; set; }
    public required string FixPromptHint { get; set; }
}

public sealed class CheckpointInfo
{
    public required string CheckpointId { get; set; }
    public required string Reason { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public string SnapshotFile { get; set; } = string.Empty;
}

public sealed class RigOperationResult
{
    public bool Success { get; set; }
    public required string Message { get; set; }
    public string? CheckpointId { get; set; }
    public string? OutputPath { get; set; }
    public int BoneCount { get; set; }
    public int SlotCount { get; set; }
    public int MeshCount { get; set; }
    public List<string> Warnings { get; set; } = [];
}

public sealed class EboneInspectResult
{
    public required string FilePath { get; set; }
    public ushort ContainerVersion { get; set; }
    public uint JsonChunkBytes { get; set; }
    public uint AtlasChunkBytes { get; set; }
    public bool ChecksumValid { get; set; }
    public required string Name { get; set; }
    public CanvasSize Canvas { get; set; }
    public CharacterFramingMode Framing { get; set; }
    public Vec2 RootOriginImagePx { get; set; }
    public string AtlasFormat { get; set; } = "webp";
    public int BoneCount { get; set; }
    public int SlotCount { get; set; }
    public int MeshCount { get; set; }
    public int ParameterCount { get; set; }
    public int SpringCount { get; set; }
    public int AnimationCount { get; set; }
    public bool Has25PoseHeadGrid { get; set; }
}
