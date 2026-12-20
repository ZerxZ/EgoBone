---
name: egobone-rig
description: Rig 2D/2.5D character illustrations, NAI5/ComfyUI PNGs, or layered PSD files into EgoBone (.ebone), Spine (3.8/4.1/4.2/4.3), and Live2D Cubism layered PSD assets using deterministic MCP/CLI workflows.
---

# EgoBone Character Rigging Skill

`EgoBone` is a 100% deterministic C# geometry, pixel-grafting, and rigging engine with **zero built-in AI models**. External AI agents orchestrate rigging through workspace task blackboards (`workspace/tasks/<taskId>/`) using either MCP tools (`egobone_*`) or CLI JSON commands (`egobone ... --json`).

## Decision Tree by Input Type & Agent Capability

1. **Pre-layered `.psd` input** (any agent — including text-only models like DeepSeek):
   - Call `egobone_import_psd` (or `egobone import-psd <file.psd> --workspace ./workspace --json`).
   - Skip image generation entirely and proceed directly to **Verify -> Build Rig -> Pack/Export**.
2. **Flat `.png` / `.webp` input + Image-Capable Agent** (Codex with `image_gen`, Antigravity, or local ComfyUI/NAI5 watcher):
   - Call `egobone_plan_task` (or `egobone plan <file.png> --workspace ./workspace --json`).
   - Inspect `layer_jobs.json` (and `00_source_clean.png` if matte removal succeeded; if `Background == ComplexScenic`, complete the Stage-0 `00_source_cutout.png` job first).
   - Generate layers in **4 progressive rounds** (`body -> head_hair -> eyes_mouth -> expressions`) with **max 3 concurrent jobs** per batch into `raw_layers/`.
   - Proceed to **Verify -> Fix Failures (if any) -> Build Rig -> Pack/Export**.
3. **Flat `.png` / `.webp` input + Text-Only Reasoning Agent** (e.g., DeepSeek):
   - Call `egobone_plan_task` to emit `layer_jobs.json` and `HANDOFF_PROMPT.md`.
   - When `requiredCapability == "image_generation"`, pause and hand `HANDOFF_PROMPT.md` + `layer_jobs.json` to an image-capable session or local ComfyUI/NAI5 folder drop sharing the workspace.
   - Resume immediately at `egobone_verify_layers` once `raw_layers/*.png` exist.

## Mandatory Decomposition & Cost-Efficiency Rules

Read [references/layer-specs.md](references/layer-specs.md) for full details. Key invariants:
- **Zero-Seam Single-Mesh Option (`--single-mesh`)**: For fast turnaround or zero image-generation budget, call `egobone rig <taskDir> --single-mesh` directly on `00_source_clean.png` to build an alpha-fitted continuous multi-bone smooth-skinned mesh with tangent-continuous 3D dome head/body projection and Live2D-style pendulum physics.
- **4-Call Core Live2D Split + Optional Pass 5 (One-Click Expression/Sticker Kit) + Optional Pass 6 (One-Click Outfit Swap)**:
  - **Core 4-Pass (4 image calls -> 20 layers)**: `P1 full-body 2x2 -> P2 square head crop for face ∥ P3 square head crop for hair -> P4 tight eye crop for sclera/iris/lashes/blink`.
  - **Pass 5 — One-Click Expression & Sticker Kit (+1 image call -> 4 Live2D expression layers + 12-pose 512px sticker sheet)**:
    Generate a single 2×2 `#00FF00` grid aligned to `crops/p2_head_1536.png` containing `[21_blush_overlay, 22_mouth_alt, 23_eye_fx_overlay, 24_emote_fx]`, then run `egobone assemble-expressions <taskDir> --sheet <p5_grid.png>` (or MCP `egobone_assemble_expressions`). `BuildRig` automatically hides them in Neutral (`FFFFFF00`), binds them into all 12 expressions (`SlotOpacityOverrides`), and exports them cleanly to `.ebone`, Live2D `.psd` (`Expressions/` folder), and `512×512` Sticker Packs (`EgoBone.Viewer --export-stickers`).
  - **Pass 6 — One-Click Outfit Swap (+1 image call -> `.eskin` + embedded multi-skin `.ebone`/Spine/PSD)**:
    Generate a single 2×2 `#00FF00` grid matching `00_source_clean.png` pose containing `[02_body_torso_clothes, arms_outfit_pair, 20_headwear_cat_ears, 01_outfit_back_acc]`, then run `egobone assemble-outfit <taskDir> --sheet <p6_grid.png> --skin-id <id> --skin-name <name>` (or MCP `egobone_assemble_outfit`). EgoBone auto-splits arms into `03_arm_r` + `04_arm_l`, compiles a hot-mountable `.eskin` (`ESKN`), and embeds the real geometry-swapping outfit into `.ebone`, Spine `skins[]`, and Live2D `.psd` (`Outfit_<id>/` folder).
- **Native RGBA Prompt Rule**: Request `"100% true transparent alpha background (RGBA PNG, no solid fill, no white background, no checkerboard)"` with **NO solid-color fallback** so image-capable models emit native 4-channel RGBA PNGs directly.
- **Exact In-Place Canvas Alignment**: Every generated layer MUST match exact canvas registration; `egobone_verify_layers` performs uniform affine tone-locking, occlusion-aware feathered original pixel grafting, and RGB alpha-bleed expansion for zero-fringe GPU rendering.
- **Bottom-Edge Cropped Framing**: For `CowboyShot` and `UpperBodyBust`, lower legs/feet are omitted automatically and bottom-border mesh vertices receive `BottomEdgePinned = true` (`0.0` vertical parallax).
- **Never** write Python/Node scripts calling paid external image APIs. Use the host environment's built-in transparent PNG generation tool or user-supplied local pipeline.

## Quantitative QA & Checkpoint Loop

Read [references/mcp-workflow.md](references/mcp-workflow.md) for the exact tool sequence:
1. Run `egobone_verify_layers` after generating `raw_layers/*.png`.
2. Inspect `overallSsim` (target `>= 0.96`) and `failedLayers[]` (`layerFile`, `issueCode`, `pixelBbox`, `fixPromptHint`).
3. Regenerate only the flagged layer(s) using `fixPromptHint`, then re-run `egobone_verify_layers`.
4. Run `egobone_build_rig` (builds Delaunator meshes, `Body -> Neck -> Head` skeleton, 25-pose head ellipsoid fit, XPBD springs, ARKit 52 + 5-vowel parameters).
5. Every mutating rig edit creates an automatic transactional checkpoint (`cp_XXX`). If a rig edit causes folding or pivot drift, call `egobone_restore(checkpointId)` immediately.
6. Compile targets with `egobone_pack_ebone`, `egobone_export_spine` (`3.8` / `4.1` / `4.2` / `4.3`), and/or `egobone_export_live2d_psd`.
