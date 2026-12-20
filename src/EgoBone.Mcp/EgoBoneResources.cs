using System.ComponentModel;
using ModelContextProtocol.Server;

namespace EgoBone.Mcp;

/// <summary>
/// Self-documenting MCP contract resources allowing external AI models to discover EgoBone
/// engineering rules, 4-round decomposition specs, and Matrix3x2 coordinate conventions on demand.
/// </summary>
[McpServerResourceType]
public sealed class EgoBoneResources
{
    [McpServerResource(
        UriTemplate = "egobone://docs/contract",
        Name = "EgoBone Agent Contract",
        Title = "Zero-AI Boundary & Multi-Agent Rigging Contract",
        MimeType = "text/markdown")]
    [Description("Core agent contract: zero built-in AI models, workspace blackboard handoff, SSIM >= 0.96 QA gate, and transactional checkpoint rollback.")]
    public static string GetContract() =>
        """
        # EgoBone Multi-Agent Contract

        1. **Zero Built-in AI Models**: EgoBone is a 100% deterministic C# geometry, pixel-grafting, and export engine.
        2. **Workspace Blackboard**: All collaboration occurs through `workspace/tasks/<taskId>/` (`00_source_clean.png`, `layer_jobs.json`, `HANDOFF_PROMPT.md`, `raw_layers/`, `verified_layers/`, `qa_report.json`, `document.json`, `checkpoints/`).
        3. **Role Routing**:
           - Image-capable agents generate transparent RGBA layers (max 3 concurrent) directly using their native image generation tool. Never call external paid image APIs via ad-hoc scripts.
           - Text-only agents (e.g., DeepSeek) run `egobone_plan_task` and hand off `HANDOFF_PROMPT.md` when `requiredCapability == "image_generation"`, or run `egobone_import_psd` autonomously for pre-layered PSD files.
        4. **Quantitative QA Gate**: `egobone_verify_layers` targets `overallSsim >= 0.96` and emits structured `failedLayers[]` (`layerFile`, `issueCode`, `pixelBbox`, `fixPromptHint`) readable without vision input.
        5. **Transactional Checkpoints**: Every mutating rig operation writes `cp_XXX` before modifying `document.json`. Roll back immediately with `egobone_restore(taskDirectory, checkpointId)`.
        """;

    [McpServerResource(
        UriTemplate = "egobone://docs/layer-spec",
        Name = "EgoBone 4-Round Layer Spec",
        Title = "4-Round Progressive Decomposition & Stencil Masking Rules",
        MimeType = "text/markdown")]
    [Description("4-round layer decomposition order (body -> head_hair -> eyes_mouth -> expressions), joint caps, and stencil masking conventions.")]
    public static string GetLayerSpec() =>
        """
        # EgoBone 4-Round Decomposition Specification

        - **Round 0 (`cutout`, scenic backgrounds only)**: `00_source_cutout.png` — clean foreground RGBA cutout.
        - **Round 1 (`body`)**: `body_torso`, `arm_l`, `arm_r`, `leg_l`/`leg_r` (FullBody only), plus tag-corroborated optionals (`tail`, `wings`, `cape`, `apron`, `held_prop`). Always add rounded circular joint overlap caps.
        - **Round 2 (`head_hair`)**: `hair_back`, `head_base`, `hair_side_l`, `hair_side_r`, `hair_front` (`WriteMask: mask_bangs`), optional `ahoge` / `headwear`.
        - **Round 3 (`eyes_mouth`)**: split left/right `eye_*_sclera` (`WriteMask`), `eye_*_iris` (`ClipInside`), `eye_*_lash`, `brow_*` (`ClipInside: mask_bangs`), `mouth`. Must float cleanly without face outlines or text.
        - **Round 4 (`expressions`)**: `cheek_blush` (automatically white-halo unmultiplied during `egobone_verify_layers`).
        """;

    [McpServerResource(
        UriTemplate = "egobone://docs/coordinate-spec",
        Name = "EgoBone Coordinate & Matrix3x2 Spec",
        Title = "Matrix3x2 Row-Vector Math, Adaptive Framing Origin & Spine Dialects",
        MimeType = "text/markdown")]
    [Description("Normative rules for .NET Matrix3x2 row-vector multiplication, framing-aware origins, BottomEdgePinned vertices, and Spine 3.8/4.1/4.2/4.3 dialects.")]
    public static string GetCoordinateSpec() =>
        """
        # Coordinate Space, Matrix3x2 & Dialect Specification

        1. **.NET `Matrix3x2` Row-Vector Right Multiplication**:
           - `worldMatrix = localMatrix * parentWorldMatrix`
           - `localMatrix = boneWorldMatrix * Invert(parentWorldMatrix)`
        2. **Framing-Aware Root Origin**:
           - Source image space: top-left `(0, 0)`, `+X` right, `+Y` down.
           - EgoBone / Spine world space: `+X` right, `+Y` up (`worldX = imgX - originX`, `worldY = originY - imgY`).
           - `FullBody`: ankle midpoint X, lowest opaque foot Y.
           - `CowboyShot` / `UpperBodyBust`: torso center X, `originY = canvasHeight`, with bottom-border vertices tagged `BottomEdgePinned = true` (`0.0` vertical parallax).
           - Godot 2D: `+X` right, `+Y` down (negate Y and rotation degrees).
        3. **Spine Multi-Version Dialects**:
           - `3.8.99`: rotate `"angle"`, scalar `"curve"` + `"c2"/"c3"/"c4"`, no native physics block.
           - `4.1.24`: rotate `"value"`, 4-float array `"curve": [cx1, cy1, cx2, cy2]`.
           - `4.2.43`: top-level `"physics": [...]` with `"order"`.
           - `4.3.00`: unified ordered `"constraints": [{ "type": "physics", ... }]`.
        """;
}
