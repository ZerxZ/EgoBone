# EgoBone Live2D Layer Decomposition Specification

## Mode A (Recommended): 4-Pass Progressive Crop Splitting (4 Calls -> ~21 Parts)

Instead of generating 20+ tiny parts one by one on a full-body canvas (wasteful and blurry on 25-35 px eyes), run **4 progressive-crop passes** (`batch_4pass_plan.json`, emitted automatically by `egobone plan` / `egobone_plan_task`):

| Pass | Input Canvas | Parallelism | Output Parts | Critical Geometric Rule |
| :---: | --- | --- | --- | --- |
| **P1 (`P1_body`)** | Full-body `00_source_clean.png` | Sequential (first) | `00_background`, `01_back_hair_and_tail`, `02_body_inner_with_extended_neck`, `03_arms_and_props`, `04_whole_head`, `05_headwear_and_ears` | `body_inner` MUST extend the neck cleanly upward behind the chin; run `RegisterLayerToReference` (SIFT/ORB RANSAC) on `04_whole_head` because image models frequently zoom P1 head output 2x-3x. |
| **P2 (`P2_face`)** | `crops/p2_head_1536.png` (`egobone crop-pass --pass-type head`) | Parallel with P3 | `00_context`, `01_face_base_clean_skin`, `02_brows_pair`, `03_eyes_pair`, `04_nose_and_mouth` | Head crop height MUST be capped at `1.25 * headWidth` so waist-length side hair never shrinks the face. |
| **P3 (`P3_hair`)** | `crops/p2_head_1536.png` | Parallel with P2 | `00_context`, `01_hair_bangs_and_ahoge`, `02_hair_side_R`, `03_hair_side_L`, `04_inner_rear_hair_shadow_underlay` | Splice below-crop P1 side locks onto `hair_side_R/L` (`ContinueLongSideHairBelowHeadCrop`, 3% vertical overlap). Run `egobone check-rear-hair` (`egobone_check_rear_hair`) to verify `back_hair` has zero transparent holes behind 5%-eroded `face_base` and composite `04_inner_rear_hair_shadow_underlay` strictly behind gaps. |
| **P4 (`P4_eyes`)** | `crops/p4_eyes_1536.png` (`egobone crop-pass --pass-type eyes`) | After P2 | `00_bare_skin`, `01_eye_sclera_pair`, `02_eye_iris_full_disc_pair`, `03_eye_highlight_pair`, `04_eye_lashes_upper_pair`, `05_eye_lashes_lower_pair` | Eye crop side = `1.4 * eyePairWidth` so each eye stays >= 400 px wide at 1536x1536. Split paired outputs with `egobone split-lr` (`egobone_split_lr`) at the emptiest vertical center column (`_R` = viewer-left / character-right, `_L` = viewer-right / character-left). |

### Optional Mouth / Blink Expression Kits
- **Open-Mouth Kit**: Generate **1 single opaque reference** of the head crop with an open mouth first, then split `mouth_cavity`, `mouth_teeth`, `mouth_tongue`, and `mouth_lip_open` from that shared reference so teeth/tongue align cleanly inside the cavity stencil mask.
- **Closed-Eye Blink Kit**: Generate paired closed-eye lash curves on the `P4` eye crop and split into `eye_R_closed` / `eye_L_closed` via `egobone split-lr`.

## Mode B: Per-Layer 4-Round Specification (PSD Import or Custom Layer Drops)

| Round | Round Name | Layers | Notes |
| :---: | --- | --- | --- |
| 0 (Optional) | `cutout` | `00_source_cutout.png` | Scheduled ONLY when `Background == ComplexScenic`. Clean transparent foreground cutout. |
| 1 | `body` | `body_torso`, `arm_l`, `arm_r`, optional `leg_l`/`leg_r` (FullBody only), optional `tail`/`wings`/`cape`/`apron`/`held_prop` | Rounded circular caps at neck socket, shoulders, and hip joints. |
| 2 | `head_hair` | `hair_back`, `head_base`, `hair_side_l`, `hair_side_r`, `hair_front`, optional `ahoge`/`headwear` | `head_base` is clean face/skin without eyes, brows, mouth, or bangs. |
| 3 | `eyes_mouth` | `eye_l_sclera`, `eye_l_iris`, `eye_l_lash`, `eye_r_sclera`, `eye_r_iris`, `eye_r_lash`, `brow_l`, `brow_r`, `mouth_inner`, `mouth_line` | `eye_*_sclera` writes stencil mask; `eye_*_iris` clips inside sclera; `brow_*` (68% alpha) & `eye_*_lashes_upper` (28% alpha) render translucent over bangs. |
| 4 | `expressions` | `cheek_blush`, optional `eye_highlight`, `expression_extra` | Translucent blush layers are automatically white-matte unmultiplied during `egobone_verify_layers`. |

## Strict Prompt & QA Constraints

1. **Native 32-Bit RGBA Only**: Request true alpha=0 transparent PNG output. NEVER offer a white (`#FFFFFF`) or green (`#00FF00`) solid fallback in prompts (models drop transparency and fall back to lossy JPEG). Run `DetectFakeCheckerboard` to reject painted grey/white grids.
2. **Mandatory Registration & Grafting**: Always run feature registration (SIFT/ORB RANSAC) + `egobone_verify_layers` (Stage-1 tone lock + Stage-2 occlusion-aware feathered pixel grafting + RGB alpha bleed) before packing `.ebone`.
3. **Framing Awareness**:
   - `FullBody`: Root origin at ankle midpoint X, lowest opaque foot pixel Y.
   - `CowboyShot` / `UpperBodyBust`: Root origin at torso center X, `Y = canvasHeight`. Bottom-edge vertices are automatically pinned (`BottomEdgePinned = true`).
