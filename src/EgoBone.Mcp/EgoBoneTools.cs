using System.ComponentModel;
using System.Text.Json;
using EgoBone.Core.Intake;
using EgoBone.Core.Math;
using EgoBone.Core.Models;
using EgoBone.Core.Pipeline;
using EgoBone.Core.Workspace;
using EgoBone.Exporters.Live2D;
using EgoBone.Exporters.Spine;
using ModelContextProtocol.Server;
using SkiaSharp;

namespace EgoBone.Mcp;

/// <summary>
/// Self-documenting deterministic MCP tools exposed by EgoBone.Mcp.
/// Zero built-in AI models: external agents coordinate via workspace/tasks/&lt;taskId&gt;/.
/// </summary>
[McpServerToolType]
public sealed class EgoBoneTools
{
    private static string ResolveWorkspace(string? workspaceRoot) =>
        !string.IsNullOrWhiteSpace(workspaceRoot)
            ? workspaceRoot
            : Environment.GetEnvironmentVariable("EGOBONE_WORKSPACE") ?? "./workspace";

    [McpServerTool(Name = "egobone_plan_task", Title = "Plan Character Rigging Task", Destructive = false)]
    [Description("Step-0 deterministic intake analyzer: triages background matte (native RGBA, uniform studio flood-fill + color unmultiply, or scenic Stage-0 cutout job), sniffs PNG NAI5/ComfyUI/A1111 tags to prune optional layers, classifies FullBody/CowboyShot/UpperBodyBust framing, and emits layer_jobs.json + HANDOFF_PROMPT.md.")]
    public static string PlanTask(
        [Description("Path to input character PNG or WebP image.")] string sourceImagePath,
        [Description("Optional workspace root directory (defaults to EGOBONE_WORKSPACE or ./workspace).")] string? workspaceRoot = null,
        [Description("Optional explicit task ID.")] string? taskId = null,
        [Description("Optional comma-separated optional layers to force-include (e.g. tail,wings,ahoge).")] string? includeLayers = null,
        [Description("Optional comma-separated optional layers to force-exclude.")] string? excludeLayers = null,
        [Description("Whether to include Pass-5 one-click expression/sticker kit in batch_4pass_plan.json (default true).")] bool withExpressions = true,
        [Description("Optional Pass-6 one-click outfit swap theme label (e.g. 'cozy_cyber_maid').")] string? outfitTheme = null)
    {
        SourceIntakeOptions options = new();
        if (!string.IsNullOrWhiteSpace(includeLayers))
        {
            foreach (string item in includeLayers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                options.IncludeOptionalLayers.Add(item);
            }
        }

        if (!string.IsNullOrWhiteSpace(excludeLayers))
        {
            foreach (string item in excludeLayers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                options.ExcludeOptionalLayers.Add(item);
            }
        }

        TaskPlanManifest manifest = RigPipelineService.PlanTask(
            sourceImagePath,
            ResolveWorkspace(workspaceRoot),
            taskId,
            options);
        Live2DBatchSplitToolkit.Write4PassBatchPlan(manifest.TaskDirectory, manifest.Canvas, withExpressions, outfitTheme);
        return JsonSerializer.Serialize(manifest, McpJsonContext.Default.TaskPlanManifest);
    }

    [McpServerTool(Name = "egobone_import_psd", Title = "Import Layered PSD", Destructive = false)]
    [Description("Imports an existing layered Adobe .psd file directly into raw_layers/ and 00_source_clean.png so text-only or code agents can complete verification, rigging, and export autonomously without image generation.")]
    public static string ImportPsd(
        [Description("Path to layered .psd file.")] string psdPath,
        [Description("Optional workspace root directory.")] string? workspaceRoot = null,
        [Description("Optional explicit task ID.")] string? taskId = null)
    {
        TaskPlanManifest manifest = RigPipelineService.ImportPsdTask(
            psdPath,
            ResolveWorkspace(workspaceRoot),
            taskId);
        return JsonSerializer.Serialize(manifest, McpJsonContext.Default.TaskPlanManifest);
    }

    [McpServerTool(Name = "egobone_verify_layers", Title = "Verify Layers & Graft Original Pixels", Destructive = false)]
    [Description("Normalizes resolution drift (Mitchell resampling), snaps alpha (252..254 -> 255), unmultiplies white halos on translucent blush, runs OpenCV ECC alignment, grafts original pixels from 00_source_clean.png, writes qa_diff_heatmap.png, and returns overallSsim (target >= 0.96) plus text-readable failedLayers[] bbox fault hints.")]
    public static string VerifyLayers(
        [Description("Task directory containing 00_source_clean.png and raw_layers/.")] string taskDirectory,
        [Description("Target minimum overall SSIM (default 0.96).")] float ssimThreshold = 0.96f,
        [Description("Whether to enable OpenCV ECC affine alignment (default true).")] bool enableEccAlignment = true)
    {
        QaVerificationReport report = RigPipelineService.VerifyLayers(taskDirectory, ssimThreshold, enableEccAlignment);
        return JsonSerializer.Serialize(report, McpJsonContext.Default.QaVerificationReport);
    }

    [McpServerTool(Name = "egobone_build_rig", Title = "Build Skeletal Mesh Rig", Destructive = false)]
    [Description("Creates an automatic pre-edit checkpoint (cp_XXX) and compiles verified layers into document.json with framing-aware Body->Neck->Head skeleton, Delaunator meshes with BottomEdgePinned flags, 25-pose 3D head ellipsoid grid, XPBD springs, and ARKit 52 + 5-vowel parameters.")]
    public static string BuildRig(
        [Description("Task directory containing verified_layers/ or raw_layers/.")] string taskDirectory,
        [Description("Optional character name for the exported document.")] string? characterName = null)
    {
        RigOperationResult result = RigPipelineService.BuildRig(taskDirectory, characterName);
        return JsonSerializer.Serialize(result, McpJsonContext.Default.RigOperationResult);
    }

    [McpServerTool(Name = "egobone_edit_bone", Title = "Edit Bone Local Transform (With Auto-Checkpoint)", Destructive = false)]
    [Description("Records a transactional checkpoint (cp_XXX) prior to editing a bone's parent-relative local transform in document.json. Use egobone_restore if an edit introduces folding or pivot drift.")]
    public static string EditBone(
        [Description("Task directory containing document.json.")] string taskDirectory,
        [Description("Bone ID to edit (e.g. head, neck, arm_l).")] string boneId,
        [Description("Optional local X translation in EgoBone world space.")] float? x = null,
        [Description("Optional local Y translation in EgoBone world space.")] float? y = null,
        [Description("Optional local rotation in counter-clockwise degrees.")] float? rotationDegrees = null,
        [Description("Optional local X scale.")] float? scaleX = null,
        [Description("Optional local Y scale.")] float? scaleY = null)
    {
        RigOperationResult result = RigPipelineService.EditBoneTransform(
            taskDirectory,
            boneId,
            x,
            y,
            rotationDegrees,
            scaleX,
            scaleY);
        return JsonSerializer.Serialize(result, McpJsonContext.Default.RigOperationResult);
    }

    [McpServerTool(Name = "egobone_list_checkpoints", Title = "List Transactional Checkpoints", ReadOnly = true)]
    [Description("Lists all recorded transactional checkpoints (cp_001, cp_002, ...) inside a task directory.")]
    public static string ListCheckpoints(
        [Description("Task directory containing checkpoints/.")] string taskDirectory)
    {
        CheckpointManager manager = new(taskDirectory);
        List<CheckpointInfo> checkpoints = manager.ListCheckpoints();
        return JsonSerializer.Serialize(checkpoints, McpJsonContext.Default.ListCheckpointInfo);
    }

    [McpServerTool(Name = "egobone_restore", Title = "Restore Transactional Checkpoint", Destructive = true)]
    [Description("Atomically restores document.json to a prior transactional checkpoint (cp_XXX).")]
    public static string Restore(
        [Description("Task directory containing checkpoints/.")] string taskDirectory,
        [Description("Checkpoint ID to restore (e.g. cp_001).")] string checkpointId)
    {
        RigOperationResult result = RigPipelineService.RestoreCheckpoint(taskDirectory, checkpointId);
        return JsonSerializer.Serialize(result, McpJsonContext.Default.RigOperationResult);
    }

    [McpServerTool(Name = "egobone_pack_ebone", Title = "Pack Single-File .ebone Package", Destructive = false)]
    [Description("Packs verified layers into a MaxRects WebP/PNG atlas and compiles a Little-Endian .ebone (EGOB) binary container with CRC32 verification.")]
    public static string PackEbone(
        [Description("Task directory containing document.json and verified_layers/.")] string taskDirectory,
        [Description("Destination .ebone file path.")] string outputEbonePath,
        [Description("Embedded atlas format: 'webp' (default) or 'png'.")] string atlasFormat = "webp")
    {
        RigOperationResult result = RigPipelineService.PackEbone(taskDirectory, outputEbonePath, atlasFormat);
        return JsonSerializer.Serialize(result, McpJsonContext.Default.RigOperationResult);
    }

    [McpServerTool(Name = "egobone_inspect_ebone", Title = "Inspect .ebone Package", ReadOnly = true)]
    [Description("Reads a compiled .ebone (EGOB) container header, verifies CRC32 integrity, and summarizes skeleton/mesh/parameter counts.")]
    public static string InspectEbone(
        [Description("Path to .ebone package file.")] string ebonePath)
    {
        EboneInspectResult info = RigPipelineService.InspectEbone(ebonePath);
        return JsonSerializer.Serialize(info, McpJsonContext.Default.EboneInspectResult);
    }

    [McpServerTool(Name = "egobone_export_spine", Title = "Export Multi-Version Spine Skeleton", Destructive = false)]
    [Description("Exports a rigged EgoBone task to Spine 3.8 (3.8.99), 4.1 (4.1.24), 4.2 (4.2.43 physics), or 4.3 (4.3.00 unified constraints) JSON + .atlas + PNG atlas.")]
    public static string ExportSpine(
        [Description("Task directory containing document.json.")] string taskDirectory,
        [Description("Output directory for Spine JSON, .atlas, and atlas PNG.")] string outputDirectory,
        [Description("Target Spine version: '3.8', '4.1', '4.2', or '4.3' (default '4.3').")] string version = "4.3")
    {
        SpineDialect dialect = SpineDialectExtensions.ParseDialect(version);
        SpineExportResult exported = SpineJsonExporter.ExportTaskDirectory(taskDirectory, dialect, outputDirectory);
        McpSpineExportEnvelope envelope = new(
            true,
            dialect.ToVersionString(),
            exported.JsonPath,
            exported.AtlasPath,
            exported.AtlasImagePath,
            exported.BoneCount,
            exported.SlotCount,
            exported.PhysicsConstraintCount,
            $"Exported Spine {dialect.ToVersionString()} package cleanly with clean-room Utf8JsonWriter.");
        return JsonSerializer.Serialize(envelope, McpJsonContext.Default.McpSpineExportEnvelope);
    }

    [McpServerTool(Name = "egobone_export_live2d_psd", Title = "Export Live2D Cubism Layered PSD", Destructive = false)]
    [Description("Exports verified layers into a Big-Endian PackBits-compressed Adobe .psd with lsct folder groups ready for Live2D Cubism Editor.")]
    public static string ExportLive2DPsd(
        [Description("Task directory containing document.json and verified_layers/.")] string taskDirectory,
        [Description("Destination .psd output path.")] string outputPsdPath)
    {
        int layerCount = Live2DPsdWriter.ExportTaskToPsd(taskDirectory, outputPsdPath);
        McpPsdExportResult result = new(
            true,
            Path.GetFullPath(outputPsdPath),
            layerCount,
            $"Exported {layerCount} grouped layers into Live2D Cubism PSD with lsct folder dividers.");
        return JsonSerializer.Serialize(result, McpJsonContext.Default.McpPsdExportResult);
    }

    [McpServerTool(Name = "egobone_crop_pass", Title = "Extract Progressive Head/Eye Crop for 4-Pass Split", Destructive = false)]
    [Description("Extracts a 1536x1536 upscaled square crop for P2/P3 head passes (height capped at 1.25x head width) or P4 tight eye pass (1.4x eye-pair width) so facial details stay crisp without 20+ single-part calls.")]
    public static string CropPass(
        [Description("Source full-canvas PNG path (e.g. 00_source_clean.png).")] string sourceImagePath,
        [Description("Guide mask PNG path (P1 whole-head layer for 'head', or P2 paired eyes layer for 'eyes').")] string guideLayerPath,
        [Description("Destination path for the upscaled square crop PNG.")] string outputCropPath,
        [Description("Crop kind: 'head' (default) or 'eyes'.")] string kind = "head",
        [Description("Target square resolution in pixels (default 1536).")] int targetSize = 1536)
    {
        using SKBitmap guide = SourceIntakeAnalyzer.DecodeAsRgba8888(guideLayerPath);
        CanvasSize canvas = new(guide.Width, guide.Height);
        PixelBbox bounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(guide, out _, out _);
        PixelBbox cropBox = string.Equals(kind, "eyes", StringComparison.OrdinalIgnoreCase)
            ? Live2DBatchSplitToolkit.ComputeEyeCropBox(bounds, canvas)
            : Live2DBatchSplitToolkit.ComputeCappedHeadCropBox(bounds, canvas);

        CropWindowSpec spec = Live2DBatchSplitToolkit.ExportUpscaledCrop(sourceImagePath, cropBox, outputCropPath, kind, targetSize);
        return JsonSerializer.Serialize(spec, McpJsonContext.Default.CropWindowSpec);
    }

    [McpServerTool(Name = "egobone_split_lr", Title = "Split Paired Eyes/Brows into Left and Right Layers", Destructive = false)]
    [Description("Deterministically splits a paired symmetric eye/brow layer at the emptiest vertical column near center into character-right (_R, viewer-left) and character-left (_L, viewer-right) PNGs.")]
    public static string SplitLeftRight(
        [Description("Full-canvas paired eye or brow PNG path.")] string pairedImagePath,
        [Description("Output PNG path for character-right / viewer-left (_R).")] string outViewerLeftR,
        [Description("Output PNG path for character-left / viewer-right (_L).")] string outViewerRightL)
    {
        using SKBitmap paired = SourceIntakeAnalyzer.DecodeAsRgba8888(pairedImagePath);
        (SKBitmap rBmp, SKBitmap lBmp, int splitX) = Live2DBatchSplitToolkit.SplitLeftRightAtEmptiestColumn(paired);
        using (rBmp)
        using (lBmp)
        {
            SourceIntakeAnalyzer.SavePng(rBmp, outViewerLeftR);
            SourceIntakeAnalyzer.SavePng(lBmp, outViewerRightL);
        }

        McpSplitLrResult res = new(true, splitX, Path.GetFullPath(outViewerLeftR), Path.GetFullPath(outViewerRightL));
        return JsonSerializer.Serialize(res, McpJsonContext.Default.McpSplitLrResult);
    }

    [McpServerTool(Name = "egobone_check_rear_hair", Title = "Audit & Repair Behind-Face Rear Hair Coverage", Destructive = false)]
    [Description("Offline audit checking continuous opaque rear hair (alpha >= 128) inside 5%-eroded face_base to prevent transparent gaps during head turns; optionally fills holes behind back_hair using a P3 shadowed rear insert.")]
    public static string CheckRearHair(
        [Description("Full-canvas back_hair PNG path.")] string backHairPath,
        [Description("Full-canvas face_base PNG path.")] string faceBasePath,
        [Description("Optional P3 shadowed rear hair underlay insert PNG path.")] string? underlayInsertPath = null,
        [Description("Optional output path to save repaired back_hair PNG when underlay filled gaps.")] string? outRepairedPath = null)
    {
        using SKBitmap back = SourceIntakeAnalyzer.DecodeAsRgba8888(backHairPath);
        using SKBitmap face = SourceIntakeAnalyzer.DecodeAsRgba8888(faceBasePath);
        using SKBitmap? insert = !string.IsNullOrWhiteSpace(underlayInsertPath) && File.Exists(underlayInsertPath)
            ? SourceIntakeAnalyzer.DecodeAsRgba8888(underlayInsertPath)
            : null;

        RearHairAuditResult audit = Live2DBatchSplitToolkit.AuditAndRepairRearHairCoverage(back, face, insert);
        if (!string.IsNullOrWhiteSpace(outRepairedPath) && audit.UsedUnderlayInsert)
        {
            SourceIntakeAnalyzer.SavePng(back, outRepairedPath);
        }

        return JsonSerializer.Serialize(audit, McpJsonContext.Default.RearHairAuditResult);
    }

    [McpServerTool(Name = "egobone_audit_mesh", Title = "Run 9x9 Pose Mesh Orientation & Distortion Audit", Destructive = false)]
    [Description("Evaluates all meshes across a 9x9 ParamAngleX/Y pose grid to detect inverted triangles (negative signed area), degenerate collapses, and extreme stretch distortion before export.")]
    public static string AuditMesh(
        [Description("Task directory containing document.json.")] string taskDirectory)
    {
        MeshQualityAuditReport report = RigPipelineService.AuditMeshQuality(taskDirectory);
        return JsonSerializer.Serialize(report, McpJsonContext.Default.MeshQualityAuditReport);
    }

    [McpServerTool(Name = "egobone_pack_skin", Title = "Pack Incremental Hot-Mountable .eskin Outfit", Destructive = false)]
    [Description("Packs replacement slot PNGs into a CRC32-verified incremental .eskin (ESKN) outfit container reusing the task's existing skeleton and multi-bone LBS weights.")]
    public static string PackSkin(
        [Description("Task directory containing document.json.")] string taskDirectory,
        [Description("Unique skin ID (e.g. 'summer_dress').")] string skinId,
        [Description("Display name for the outfit skin.")] string skinName,
        [Description("Directory containing replacement slot PNGs named by slot ID.")] string overrideLayersDir,
        [Description("Destination .eskin output file path.")] string outputEskinPath,
        [Description("Atlas encoding format: 'webp' (default) or 'png'.")] string atlasFormat = "webp")
    {
        RigOperationResult result = RigPipelineService.PackSkinPackage(taskDirectory, skinId, skinName, overrideLayersDir, outputEskinPath, atlasFormat);
        return JsonSerializer.Serialize(result, McpJsonContext.Default.RigOperationResult);
    }

    [McpServerTool(Name = "egobone_pack_anim", Title = "Pack Portable Cross-Character .eanim Animation Pack", Destructive = false)]
    [Description("Exports a task's animation timelines into a CRC32-verified portable .eanim (EANI) container for cross-character retargeting.")]
    public static string PackAnim(
        [Description("Task directory containing document.json.")] string taskDirectory,
        [Description("Destination .eanim output file path.")] string outputEanimPath)
    {
        RigOperationResult result = RigPipelineService.PackAnimationPackage(taskDirectory, outputEanimPath);
        return JsonSerializer.Serialize(result, McpJsonContext.Default.RigOperationResult);
    }

    [McpServerTool(Name = "egobone_assemble_expressions", Title = "Assemble Pass-5 One-Click Expression & Sticker Kit", Destructive = false)]
    [Description("Pass 5 Live2D split extension: slices a 2x2 #00FF00 expression-kit grid (blush_overlay, mouth_alt, eye_fx_overlay, emote_fx) aligned to the P2/P3 head crop, masks blush inside face_base, snaps mouth/eye FX to feature anchors, and optionally rebuilds document.json with 12 bound expressions.")]
    public static string AssembleExpressions(
        [Description("Task directory containing 00_source_clean.png and Live2D layers.")] string taskDirectory,
        [Description("Path to the generated 2x2 Pass-5 expression-kit PNG sheet.")] string sheetImagePath,
        [Description("Optional explicit head crop box 'x,y,w,h' (auto-resolved from P1 whole_head or face_base when omitted).")] string? cropBox = null,
        [Description("Border trim pixels around grid dividers (default 8).")] int borderTrimPx = 8,
        [Description("Whether to rebuild document.json automatically when already rigged (default true).")] bool rebuildRig = true)
    {
        PixelBbox? explicitBox = null;
        if (!string.IsNullOrWhiteSpace(cropBox))
        {
            int[] cb = [.. cropBox.Split(',').Select(int.Parse)];
            explicitBox = new PixelBbox(cb[0], cb[1], cb[2], cb[3]);
        }

        ExpressionKitAssemblyResult result = Live2DBatchSplitToolkit.AssembleExpressionKitFromSheet(
            taskDirectory,
            sheetImagePath,
            explicitBox,
            borderTrimPx);

        if (rebuildRig && result.Success && File.Exists(Path.Combine(taskDirectory, "document.json")))
        {
            EgoDocument existing = RigPipelineService.LoadDocument(taskDirectory);
            RigPipelineService.BuildRig(taskDirectory, existing.Name);
        }

        return JsonSerializer.Serialize(result, McpJsonContext.Default.ExpressionKitAssemblyResult);
    }

    [McpServerTool(Name = "egobone_assemble_outfit", Title = "Assemble Pass-6 One-Click Outfit Swap (.eskin + Embedded Skin)", Destructive = false)]
    [Description("Pass 6 Live2D split extension: slices a 2x2 #00FF00 outfit-swap grid (torso_clothes, arms_pair, headwear, optional back_acc), aligns parts to skeleton anchors, splits arms into 03_arm_r + 04_arm_l, packs a hot-mountable .eskin package, and optionally embeds the new skin into document.json.")]
    public static string AssembleOutfit(
        [Description("Task directory containing 00_source_clean.png and Live2D layers.")] string taskDirectory,
        [Description("Path to the generated 2x2 Pass-6 outfit-swap PNG sheet.")] string sheetImagePath,
        [Description("Unique skin identifier (e.g. 'cozy_cyber_maid').")] string skinId,
        [Description("Human-readable outfit skin display name.")] string skinName,
        [Description("Optional output .eskin path (defaults to exports/<skinId>.eskin).")] string? outputEskinPath = null,
        [Description("Atlas format for .eskin ('webp' or 'png').")] string atlasFormat = "webp",
        [Description("Border trim pixels around grid dividers (default 8).")] int borderTrimPx = 8,
        [Description("Whether to rebuild document.json so the outfit is also embedded directly into .ebone / Spine / PSD exports (default true).")] bool rebuildRig = true)
    {
        OutfitSwapAssemblyResult result = Live2DBatchSplitToolkit.AssembleOutfitSwapFromSheet(
            taskDirectory,
            sheetImagePath,
            skinId,
            skinName,
            outputEskinPath,
            atlasFormat,
            borderTrimPx);

        if (rebuildRig && result.Success && File.Exists(Path.Combine(taskDirectory, "document.json")))
        {
            EgoDocument existing = RigPipelineService.LoadDocument(taskDirectory);
            RigPipelineService.BuildRig(taskDirectory, existing.Name);
        }

        return JsonSerializer.Serialize(result, McpJsonContext.Default.OutfitSwapAssemblyResult);
    }

    [McpServerTool(Name = "egobone_import_anim", Title = "Import & Retarget .eanim Pack onto Task", Destructive = false)]
    [Description("Verifies CRC32, retargets a portable .eanim animation pack to the target task's framing and skeleton, saves a pre-edit checkpoint, and merges timelines into document.json.")]
    public static string ImportAnim(
        [Description("Task directory containing document.json.")] string taskDirectory,
        [Description("Path to portable .eanim container.")] string eanimPath)
    {
        RigOperationResult result = RigPipelineService.ImportAnimationPackage(taskDirectory, eanimPath);
        return JsonSerializer.Serialize(result, McpJsonContext.Default.RigOperationResult);
    }
}
