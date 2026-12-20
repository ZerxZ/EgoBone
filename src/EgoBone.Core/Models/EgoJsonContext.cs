using System.Text.Json;
using System.Text.Json.Serialization;
using EgoBone.Core.Pipeline;

namespace EgoBone.Core.Models;

/// <summary>
/// Zero-reflection System.Text.Json source-generated serialization context for AOT compatibility.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(EgoDocument))]
[JsonSerializable(typeof(PngPromptMetadata))]
[JsonSerializable(typeof(TaskPlanManifest))]
[JsonSerializable(typeof(LayerDecompositionJob))]
[JsonSerializable(typeof(QaVerificationReport))]
[JsonSerializable(typeof(VerifiedLayerSummary))]
[JsonSerializable(typeof(FailedLayerDiagnostic))]
[JsonSerializable(typeof(CheckpointInfo))]
[JsonSerializable(typeof(List<CheckpointInfo>))]
[JsonSerializable(typeof(RigOperationResult))]
[JsonSerializable(typeof(EboneInspectResult))]
[JsonSerializable(typeof(CropWindowSpec))]
[JsonSerializable(typeof(FeatureRegistrationResult))]
[JsonSerializable(typeof(RearHairAuditResult))]
public partial class EgoJsonContext : JsonSerializerContext;

/// <summary>
/// Compact (non-indented) source-generated context for embedding UTF-8 JSON inside .ebone binaries.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(EgoDocument))]
public partial class EgoCompactJsonContext : JsonSerializerContext;
