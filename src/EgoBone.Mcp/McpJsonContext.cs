using System.Text.Json;
using System.Text.Json.Serialization;
using EgoBone.Core.Models;
using EgoBone.Core.Pipeline;
using EgoBone.Exporters.Spine;

namespace EgoBone.Mcp;

public sealed record McpPsdExportResult(
    bool Success,
    string OutputPsdPath,
    int LayerCount,
    string Guidance);

public sealed record McpSplitLrResult(
    bool Success,
    int SplitColumnX,
    string OutputViewerLeftR,
    string OutputViewerRightL);

public sealed record McpSpineExportEnvelope(
    bool Success,
    string Dialect,
    string JsonPath,
    string AtlasPath,
    string AtlasImagePath,
    int BoneCount,
    int SlotCount,
    int PhysicsConstraintCount,
    string Guidance);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(float))]
[JsonSerializable(typeof(float?))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(TaskPlanManifest))]
[JsonSerializable(typeof(QaVerificationReport))]
[JsonSerializable(typeof(RigOperationResult))]
[JsonSerializable(typeof(List<CheckpointInfo>))]
[JsonSerializable(typeof(EboneInspectResult))]
[JsonSerializable(typeof(SpineExportResult))]
[JsonSerializable(typeof(McpPsdExportResult))]
[JsonSerializable(typeof(McpSpineExportEnvelope))]
[JsonSerializable(typeof(CropWindowSpec))]
[JsonSerializable(typeof(RearHairAuditResult))]
[JsonSerializable(typeof(ExpressionKitAssemblyResult))]
[JsonSerializable(typeof(OutfitSwapAssemblyResult))]
[JsonSerializable(typeof(McpSplitLrResult))]
[JsonSerializable(typeof(MeshQualityAuditReport))]
public partial class McpJsonContext : JsonSerializerContext;
