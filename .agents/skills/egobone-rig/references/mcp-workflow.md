# EgoBone MCP & CLI Workflow Reference

## Self-Documenting MCP Resources

Read these resources first when connecting to `EgoBone.Mcp`:
- `egobone://docs/contract` — Agent responsibilities, zero-AI boundary, and checkpoint rules.
- `egobone://docs/layer-spec` — 4-round layer specification and stencil masking hints.
- `egobone://docs/coordinate-spec` — `.NET Matrix3x2` row-vector math and framing-aware root origin conventions.

## End-to-End Tool Sequence

| Step | MCP Tool | CLI Equivalent (`--json`) | Output |
| --- | --- | --- | --- |
| 0 | `egobone_plan_task` | `egobone plan <img.png> --workspace ./workspace --json` | `00_source_clean.png`, `layer_jobs.json`, `batch_4pass_plan.json`, `HANDOFF_PROMPT.md` |
| 0 (Alt) | `egobone_import_psd` | `egobone import-psd <char.psd> --workspace ./workspace --json` | Extracts PSD layers into `raw_layers/` |
| 1a | `egobone_crop_pass` | `egobone crop-pass <src> <mask> <out> --pass-type head|eyes --json` | Upscaled `1536x1536` crop for P2/P3 head (1.25x height cap) or P4 eye pass (1.4x width) |
| 1b | *(External image tool or user drop)* | Populate `raw_layers/*.png` via 4-pass batch split | 4 calls -> ~21 native 32-bit RGBA layers |
| 1c | `egobone_split_lr` | `egobone split-lr <paired.png> <outR.png> <outL.png> --json` | Splits paired eyes/brows at emptiest center column into `_R` (viewer-left) & `_L` (viewer-right) |
| 1d | `egobone_check_rear_hair` | `egobone check-rear-hair <back.png> <face.png> [--underlay <p3.png>] --json` | Behind-face rear-hair hole audit (5% eroded `face_base`) & shadowed underlay repair |
| 2 | `egobone_verify_layers` | `egobone verify <taskDir> --json` | `verified_layers/*.png`, `qa_report.json`, `qa_diff_heatmap.png` |
| 3 | `egobone_build_rig` | `egobone rig <taskDir> [--single-mesh] --json` | `document.json` + automatic checkpoint `cp_001` |
| 4 | `egobone_edit_bone` / `egobone_list_checkpoints` / `egobone_restore` | `egobone restore <taskDir> <cpId> --json` | Safe transactional edits & rollback |
| 5a | `egobone_pack_ebone` / `egobone_inspect_ebone` | `egobone pack <taskDir> --output <out.ebone> --json` | Single-file `EGOB` container + alpha-bled WebP/PNG atlas |
| 5b | `egobone_export_spine` | `egobone export spine <taskDir> --version 4.3 --output <dir> --json` | Spine `3.8`/`4.1`/`4.2`/`4.3` JSON + `.atlas` + atlas PNG |
| 5c | `egobone_export_live2d_psd` | `egobone export psd <taskDir> --output <out.psd> --json` | Big-Endian layered `.psd` with `lsct` folders |
