using System.ComponentModel;
using ModelContextProtocol.Server;

namespace EgoBone.Mcp;

/// <summary>
/// Reusable MCP prompt templates guiding external AI models through EgoBone rigging and QA repair loops.
/// </summary>
[McpServerPromptType]
public sealed class EgoBonePrompts
{
    [McpServerPrompt(Name = "egobone_rig_character", Title = "End-to-End Character Rigging Workflow")]
    [Description("Generates a structured step-by-step rigging prompt for an external agent given an input image or PSD path.")]
    public static string RigCharacterPrompt(
        [Description("Path to input character PNG, WebP, or layered PSD.")] string inputPath,
        [Description("Target outputs (e.g. ebone, spine-4.3, live2d-psd).")] string targets = "ebone,spine-4.3,live2d-psd") =>
        $"""
        Rig the character asset at `{inputPath}` using EgoBone MCP tools and produce target formats: `{targets}`.

        Follow these steps strictly:
        1. Read resource `egobone://docs/contract` and `egobone://docs/layer-spec`.
        2. If `{inputPath}` ends with `.psd`, call `egobone_import_psd`. Otherwise call `egobone_plan_task`.
        3. If image generation is required (`requiredCapability == "image_generation"`), either generate transparent RGBA layers in 4 progressive rounds (max 3 concurrent) aligned pixel-for-pixel to `00_source_clean.png`, or hand `HANDOFF_PROMPT.md` to an image-capable collaborator.
        4. Call `egobone_verify_layers` until `overallSsim >= 0.96` and `failedLayers` is empty.
        5. Call `egobone_build_rig`, verify checkpoints exist, and export requested targets (`egobone_pack_ebone`, `egobone_export_spine`, `egobone_export_live2d_psd`).
        """;

    [McpServerPrompt(Name = "egobone_fix_layer_qa", Title = "Diagnose & Repair Failed QA Layer")]
    [Description("Builds a targeted repair prompt using quantitative bbox fault diagnostics from qa_report.json.")]
    public static string FixLayerQaPrompt(
        [Description("Filename of the failing layer (e.g. 52_eye_l_iris.png).")] string layerFile,
        [Description("Issue code returned by egobone_verify_layers.")] string issueCode,
        [Description("Fix hint and bbox string returned by egobone_verify_layers.")] string fixPromptHint) =>
        $"""
        Regenerate ONLY the layer `{layerFile}` to resolve QA issue `{issueCode}`.

        Diagnostic hint: {fixPromptHint}

        Hard constraints:
        - Output exact full-canvas `W x H` RGBA PNG aligned pixel-for-pixel to `00_source_clean.png`.
        - Do not crop, zoom, add head contour lines, or introduce white matte backgrounds.
        - Overwrite `raw_layers/{layerFile}` and immediately re-run `egobone_verify_layers`.
        """;
}
