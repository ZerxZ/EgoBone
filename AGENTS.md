# AGENTS.md — EgoBone Architecture & Multi-Agent Engineering Guide

`EgoBone` is an experimental, clean-room, **AGPL-3.0-licensed** 2D/2.5D skeletal mesh and parallax rigging toolchain designed as a modern open-source successor to DragonBones.

> **Core Boundary Rule (Zero Built-in AI Models)**
> `EgoBone` bundles **NO** LLM SDKs, **NO** image-generation API clients, **NO** local neural weights, and **NO** API keys. It is a **100% deterministic C# geometry, pixel-grafting, and compilation engine** that exposes self-documenting **MCP** primitives (`Tools`, `Resources`, `Prompts`) and universal **Agent Skills** (`.agents/skills/`) so external AI models (Codex, Antigravity, DeepSeek, Claude, or local ComfyUI pipelines inside environments like **T3 Code**) can collaborate via workspace task blackboards.

## 1. Repository Layout

```text
EgoBone/
├── AGENTS.md                                  # Single source of truth for all coding & rigging agents
├── CLAUDE.md                                  # Single-line pointer: @AGENTS.md
├── GEMINI.md                                  # Single-line pointer: @AGENTS.md
├── EgoBone.slnx                               # .NET 10 XML solution file
├── Directory.Build.props                      # C# 14, net10.0 default / net8.0 library multi-target, AOT rules
├── Directory.Packages.props                   # Central Package Management (MIT / Apache-2.0 packages only)
├── .mcp.json                                  # Standard JSON MCP config (Claude / Cursor / VS Code / T3 Code)
├── .codex/config.toml                         # Codex CLI MCP & profile config
├── .agents/
│   ├── mcp_config.json                        # Antigravity workspace MCP config
│   └── skills/
│       └── egobone-rig/                       # AAIF standard SKILL.md + references/ for external model guidance
├── src/
│   ├── EgoBone.Core/                          # [net10.0;net8.0] .ebone (EGOB) container, AI input intake, ECC pixel-graft, 3D head 25-pose fit, XPBD springs
│   ├── EgoBone.Exporters.Spine/               # [net10.0;net8.0] Multi-dialect Spine exporter (3.8, 4.1, 4.2 physics, 4.3 constraints)
│   ├── EgoBone.Exporters.Live2D/              # [net10.0;net8.0] Pure-C# Big-Endian layered PSD writer (with lsct folder groups)
│   ├── EgoBone.Live2D.CubismInterop/          # [net10.0;net8.0] [LibraryImport] P/Invoke wrapper for user-supplied Live2DCubismCore
│   ├── EgoBone.Godot/                         # [net10.0;net8.0] Godot 4.3+ C# runtime node & unified puppet interface (ebone / gd_cubism / spine)
│   ├── EgoBone.Mcp/                           # [net10.0] Official C# MCP Server (stdio/HTTP, transactional checkpoints, guidance envelopes)
│   └── EgoBone.Cli/                           # [net10.0] NativeAOT zero-reflection CLI (ConsoleAppFramework v5, --json fallback)
├── runtimes/
│   ├── web/                                   # Zero-dependency TypeScript + WebGL2 micro-runtime (<ego-bone> Web Component + Stencil masking)
│   └── godot-gdscript-fallback/               # Thin typed-GDScript loader (addons/egobone/) for non-.NET Godot HTML5 Web exports
└── tests/
    └── EgoBone.Tests/                         # [net10.0] TUnit test suite (intake preprocessing, matrix roundtrip, EGOB framing, Spine 4-version schemas, PSD alignment)
```

## 2. Source Input Intake & Multi-Model Collaboration Protocol

`EgoBone` natively supports **hand-drawn character sheets**, **NovelAI Diffusion V5 (NAI5) character outputs**, **local ComfyUI / SD WebUI generations** (e.g., `832x1216`, `1024x1536`, `2048x2048`), and **pre-layered `.psd` files**. All workflows coordinate through deterministic files inside `workspace/tasks/<taskId>/`:

### A. Step 0 — Deterministic Input Intake (`egobone_plan_task`)

Before dispatching any layer decomposition jobs, the C# intake analyzer automatically runs three zero-AI inspections on the input PNG/WebP:

1. **Background & Matte Triage (Preventing White-Fringe Grafting)**:
   * **Native RGBA**: If clean transparency already exists, sanitize edge `alpha <= 2` noise and save `00_source_clean.png`.
   * **Solid / Studio Background (Common in NAI5 / Local AI `simple background, white background`)**: Sample border/corner variance. If uniform, run border-seeded flood-fill + edge color unmultiplication to strip the matte while preserving internal whites (sclera, teeth, white aprons/frills), saving `00_source_clean.png`.
   * **Complex Scenic Background**: Do **NOT** guess with crude thresholding. Prepend a Stage-0 job `00_source_cutout.png` in `layer_jobs.json` so an external image-capable agent or local ComfyUI background-removal workflow extracts the clean foreground character first.
2. **PNG Metadata Tag Sniffing (`tEXt` / `iTXt` / `zTXt` Chunks)**:
   * Parse embedded NAI5 (`Comment` / `Description` JSON), A1111 `parameters`, or ComfyUI `prompt` chunks via pure C# binary chunk scanning.
   * Dynamically prune irrelevant optional layer jobs: only schedule `tail`, `wings`, `cape`, `ahoge`, `headwear`, `apron`, or `held_prop` layers when corroborated by prompt tags or silhouette heuristics (overrideable via CLI/MCP flags).
3. **Framing & Silhouette Classification (`FullBody` | `CowboyShot` | `UpperBodyBust`)**:
   * Detect whether opaque character pixels terminate inside the canvas (`FullBody`) or touch/bleed across the bottom canvas border (`CowboyShot` / `UpperBodyBust`, combined with prompt tags like `cowboy shot`, `upper body`, `portrait`).
   * Automatically omit lower-leg/foot jobs for cropped shots and mark bottom-border mesh vertices as **`BottomEdgePinned`** so 2.5D parallax or breathing motions never expose a floating cut edge at the bottom of the frame.

### B. Multi-Agent Role Routing (T3 Code / Codex / Antigravity / DeepSeek / Local Tools)

1. **Image-Capable Models (e.g., OpenAI Codex with `image_gen`, Google Antigravity, or External ComfyUI/NAI5 Watchers)**:
   * Call `egobone_plan_task` (or `egobone plan --json`) to generate `layer_jobs.json`.
   * Use your **built-in transparent PNG generation tool** directly (max 3 concurrent layers, exact in-place canvas alignment to `00_source_clean.png`, rounded circular joint caps, floating facial features without head outlines or UI text).
   * **NEVER** write ad-hoc Python/Node scripts to call external paid image APIs.
2. **Reasoning & Code-Specialized Models Without Native Image Generation (e.g., DeepSeek)**:
   * **For codebase development**: Implement C# 14 algorithms, exporters, shaders, GDScript/TypeScript runtimes, and TUnit tests directly.
   * **For character rigging from flat images**: Run `egobone_plan_task` to emit `layer_jobs.json` and `HANDOFF_PROMPT.md`. When `requiredCapability == "image_generation"`, hand off image generation to an image-capable model/session (or user's local ComfyUI/NAI5 folder drop) sharing the workspace. Once `raw_layers/*.png` exist, resume immediately at `egobone_verify_layers`, parametric rigging, and multi-target export.
   * **For existing layered `.psd` files**: Call `egobone_import_psd` and complete the entire verification, rigging, and export loop autonomously without needing image generation.
3. **Text-Readable Quantitative QA (`egobone_verify_layers`)**:
   * Normalizes resolution drift back to exact source `W x H` (`SKCubicResampler.Mitchell`) and pushes near-opaque alpha (`252..254 -> 255`), runs OpenCV ECC alignment, unmultiplies white halos on translucent blush, grafts unoccluded original pixels from `00_source_clean.png`, and returns `overallSsim` (target `>= 0.96`) plus structured `failedLayers[]` (`layerFile`, `issueCode`, `pixelBbox`, `fixPromptHint`) so text-only models can diagnose defects without vision input.
4. **Transactional Checkpoints**:
   * Every mutating MCP/CLI rig operation creates an automatic snapshot (`cp_XXX`) prior to writing changes. If an edit causes mesh folding or pivot drift, call `egobone_restore(checkpointId)`.

## 3. Modern C# 14 & .NET 10 / .NET 8 Coding Standards

* **SDK & Target Frameworks**:
  * Build with `.NET 10 SDK` using `EgoBone.slnx` and Central Package Management (`Directory.Packages.props`).
  * Core and Exporter libraries **MUST** multi-target `<TargetFrameworks>net10.0;net8.0</TargetFrameworks>`.
  * Executables (`EgoBone.Cli`, `EgoBone.Mcp`) target `<TargetFramework>net10.0</TargetFramework>` with `<IsAotCompatible>true</IsAotCompatible>`.
* **Mandatory C# 14 Idioms (`<LangVersion>14.0</LangVersion>`)**:
  * File-scoped namespaces, primary constructors, collection expressions (`[...]`), and `readonly record struct` for small value types (`CanvasSize`, `Vec2`, `AtlasRegion`, `BoneWeight`).
  * Use the C# 14 `field` contextual keyword inside property accessors for inline clamping/validation instead of declaring private `_backingField` variables.
  * Use C# 14 `extension(Type)` blocks to organize instance and static extensions on `Matrix3x2`, `Vector2`, and `Vec2`.
  * Wrap `.NET 9/10`-only runtime types (such as `System.Threading.Lock`) in `#if NET9_0_OR_GREATER` so `net8.0` builds compile without warnings.
* **Zero-Allocation Binary IO & Endianness**:
  * Use `Span<byte>`, `ReadOnlySpan<byte>`, `stackalloc`, `ArrayPool<byte>.Shared`, `Stream.ReadExactly`, and UTF-8 byte literals (`"EGOB"u8`, `"8BPS"u8`, `"\x89PNG\r\n\x1a\n"u8`).
  * `.ebone` binary containers (`EGOB` 16-byte header + UTF-8 JSON chunk + WebP/PNG atlas chunk) use **Little-Endian** via `BinaryPrimitives`.
  * PNG chunk parsers (`IHDR`, `tEXt`, `iTXt`, `zTXt`) and Adobe `.psd` writers use **Big-Endian** via `BinaryPrimitives` (`ReadUInt32BigEndian` / `WriteInt16BigEndian` / `WriteInt32BigEndian`) with PackBits RLE compression and `lsct` section divider records for Live2D Cubism folder hierarchies.
* **Zero-Reflection Serialization**:
  * Use `System.Text.Json` Source Generation (`partial class ... : JsonSerializerContext`) and `Utf8JsonWriter` exclusively. **NEVER** use `Newtonsoft.Json` or reflection-based `JsonSerializer` overloads.
* **Approved MIT / Apache-2.0 Dependency Stack**:
  * **Graphics & Vision**: `SkiaSharp` (`3.119+`, MIT — do **NOT** introduce `SixLabors.ImageSharp` v3/v4 due to commercial Split License restrictions), `OpenCvSharp4` (ECC alignment), `Delaunator` (2D triangulation), `System.Numerics.Tensors` (`TensorPrimitives` SIMD math).
  * **MCP, CLI, LINQ & Testing**: `ModelContextProtocol` (`2.5+`, with `LogToStandardErrorThreshold = Trace` in `stdio` mode so `stdout` stays pure JSON-RPC), `ConsoleAppFramework` (`v5`), `ZLinq`, and `TUnit` (do **NOT** use `FluentAssertions` v8+).

## 4. Coordinate Space, Adaptive Framing Origin & Format Specifications

1. **`System.Numerics.Matrix3x2` Row-Vector Convention (CRITICAL)**:
   * `.NET` `Matrix3x2` uses **row-vector right multiplication**: `worldMatrix = localMatrix * parentWorldMatrix`.
   * Parent-relative local transforms **MUST** be computed as `localMatrix = boneWorldMatrix * invParentWorldMatrix` (where `Matrix3x2.Invert(parentWorldMatrix, out var invParentWorldMatrix)`). Every change to rig math must pass roundtrip zero-drift tests.
2. **Coordinate System & Framing-Aware Root Origin**:
   * **Source Image Space**: Origin `(0, 0)` at top-left, `+X` right, `+Y` down.
   * **EgoBone & Spine World Space**: `+X` right, `+Y` up (`worldX = imgX - originX`, `worldY = originY - imgY`), where `(originX, originY)` adapts deterministically to framing:
     * `FullBody`: Horizontal midpoint between ankles/feet, lowest opaque foot pixel `Y`.
     * `CowboyShot` / `UpperBodyBust`: Horizontal center of the character torso at `originY = canvasHeight` (bottom canvas edge), with root/hip anchored stably and bottom-border mesh vertices given `0.0` vertical parallax displacement (`BottomEdgePinned`).
   * **Godot 2D Space**: `+X` right, `+Y` down (negate `Y` translation and `rotation_degrees` when constructing `Bone2D` / `Polygon2D`).
3. **Spine Multi-Version Dialect Rules (`3.8` / `4.1` / `4.2` / `4.3`)**:
   * `3.8.99`: Rotate timeline keyframes use `"angle"`; Bezier curves use scalar `"curve"` + `"c2"`, `"c3"`, `"c4"`; no native physics block.
   * `4.1.24`: Rotate timeline keyframes use `"value"`; Bezier curves use 4-float array `"curve": [cx1, cy1, cx2, cy2]`.
   * `4.2.xx`: Map `EgoSpring` chains to top-level `"physics": [...]` constraint objects with `"order"`.
   * `4.3.xx`: Consolidate IK, transform, path, and physics constraints into the unified top-level ordered `"constraints": [{ "type": "physics", ... }]` array.

## 5. Clean-Room & Licensing Guardrails

* **No AGPL / Non-Commercial Leakage**: When implementing 4-round decomposition order (`body -> head_hair -> eyes_mouth -> expressions`), neck-head stabilization, or hardware stencil brow-through-bangs masking inspired by public workflows (such as `langcore-live2d-studio`), write 100% clean-room C# / GLSL / GDScript from scratch. **NEVER** copy AGPL-3.0 code or CC BY-NC-ND artwork.
* **No Proprietary SDK Binaries in Git**: **NEVER** commit `Live2DCubismCore` dynamic libraries (`.dll`, `.so`, `.dylib`) or proprietary Spine binaries. `EgoBone.Live2D.CubismInterop` (`NativeMemory.AlignedAlloc` with 64-byte moc / 16-byte model alignment) and Godot adapters (`gd_cubism` / `spine-godot`) must probe user-supplied binaries dynamically at runtime and degrade gracefully when absent.

## 6. Build, Test & Phased Implementation Milestones

### Essential Commands

```bash
# Build all targets (net10.0 + net8.0) with zero warnings
dotnet build EgoBone.slnx -c Release

# Run TUnit test suite
dotnet test EgoBone.slnx -c Release

# Pre-compile fast-startup MCP binary (prevents stdio handshake timeouts in Codex / T3 Code)
dotnet publish src/EgoBone.Mcp/EgoBone.Mcp.csproj -c Release -o ./bin/mcp
```

### Execution Milestones (Implement & Verify Sequentially)

* **Milestone 1 — Solution Foundation & `.ebone` Core**:
  Create `EgoBone.slnx`, `Directory.Build.props`, `Directory.Packages.props`, `EgoBone.Core` (`EgoDocument` models including `CharacterFramingMode` and `BottomEdgePinned` flags, `EGOB` zero-allocation container, `Matrix3x2` right-multiplied rig math), and `EgoBone.Tests` (`TUnit`). Verify `dotnet test` passes on both `net10.0` and `net8.0`.
* **Milestone 2 — AI Source Intake, Pixel-Graft QA Pipeline, CLI & Self-Guiding MCP**:
  Implement `SourceIntakeAnalyzer` (PNG `tEXt`/`iTXt`/`zTXt` NAI5/ComfyUI tag sniffer, solid-background flood-fill + color unmultiplication vs. scenic cutout job triage, `FullBody`/`CowboyShot`/`UpperBodyBust` auto-origin detection), `SkiaSharp` + `OpenCvSharp4` + `TensorPrimitives` resolution/alpha normalization, blush white-matte unmultiplication, ECC alignment, original pixel grafting, SSIM + bbox fault reporting, checkpoint snapshots, `EgoBone.Cli`, and `EgoBone.Mcp` (`Tools` + `Resources` + `Prompts`).
* **Milestone 3 — Multi-Target Exporters & Live2D Interop**:
  Implement `EgoBone.Exporters.Spine` (`3.8`, `4.1`, `4.2`, `4.3` + MaxRects Atlas), `EgoBone.Exporters.Live2D` (Big-Endian `.psd` with `lsct` folder hierarchy), and `EgoBone.Live2D.CubismInterop` (`[LibraryImport]` + aligned memory RAII wrapper).
* **Milestone 4 — Godot 4 & WebGL2 Runtimes + Universal Skill**:
  Implement `EgoBone.Godot` (C# `IEgoPuppetController` + `runtimes/godot-gdscript-fallback` HTML5-safe loader), `runtimes/web` (`<ego-bone>` zero-dependency WebGL2 component with stencil masking, bottom-edge pinning for bust/cowboy shots, and 2.5D spring physics), and finalize `.agents/skills/egobone-rig/SKILL.md`.

## 7. Reference Projects & Architectural Inspiration Matrix

Agents working on `EgoBone` may consult the following upstream repositories and official SDK specifications for architectural inspiration, data schema alignment, and algorithmic patterns (strictly observing Section 5 clean-room licensing rules):

### A. AI Decomposition, Pixel-Graft QA & MCP Rigging Workflows

* **maobao-ai/banana3-25d-parallax** — https://github.com/maobao-ai/banana3-25d-parallax
  * *Key Inspiration*: In-place full-canvas RGBA layer decomposition (3-way concurrency cap), OpenCV ECC affine alignment, **original pixel grafting** onto unoccluded foregrounds (`SSIM >= 0.96`), difference heatmaps (`qa_diff_heatmap.png`), and multi-plane homography parallax instead of edge-stretching monocular depth maps.
  * *C# Port Target*: `EgoBone.Core/Pipeline` (`SkiaSharp` + `OpenCvSharp4` + `TensorPrimitives`).
* **sayaka-aiart/StandRig** — https://github.com/sayaka-aiart/StandRig
  * *Key Inspiration*: Zero-built-in-AI MCP modeling server architecture, self-documenting contract resources (`egobone://docs/contract`), **automatic transactional checkpoints (`checkpoint` / `restore`)** before every mutating edit, 3D head ellipsoid fitting to bake 25-direction `ParamAngleX/Y` parallax poses, XPBD hair/cloth physics, ARKit 52 + 5-vowel (`a/i/u/e/o`) blendshapes, and single-file embedded atlas containers.
  * *C# Port Target*: `EgoBone.Mcp` & `EgoBone.Core/Rigging`.
* **Misakago/langcore-live2d-studio** — https://github.com/Misakago/langcore-live2d-studio
  * *Key Inspiration*: 4-round progressive decomposition & inspection workflow (`body -> head & hair -> split left/right eyes -> expressions`), `Body -> Neck -> Head` parent-chain stabilization to eliminate neck drift, and **WebGL2 hardware stencil buffer masking** for iris clipping and anime brow-through-bangs transparency.
  * *License Guardrail*: Upstream source is **AGPL-3.0** and assets are **CC BY-NC-ND 4.0** — study high-level workflow concepts only; **never** copy code, shaders, or artwork.
* **EvoLinkAI/Awesome-Nano-Banana-3-usecases-library** — https://github.com/EvoLinkAI/Awesome-Nano-Banana-3-usecases-library
  * *Key Inspiration*: Cross-agent portable `SKILL.md` packaging patterns, transparent sprite-sheet prompting conventions, and automated visual QA loops.
  * *Target*: `.agents/skills/egobone-rig/`.

### B. Spine Multi-Version Runtimes & Format Specifications

* **EsotericSoftware/spine-runtimes** — https://github.com/EsotericSoftware/spine-runtimes
  * *Key Inspiration*: Reference `spine-csharp`, `spine-godot`, and `spine-ts` (WebGL) implementations across branches **`3.8`**, **`4.1`**, **`4.2`** (native `physics` constraints), and **`4.3`** (unified ordered `constraints` array & high-FPS physics interpolation).
  * *License Guardrail*: Generate Spine JSON and `.atlas` files via clean-room `Utf8JsonWriter` serialization in `EgoBone.Exporters.Spine` without bundling proprietary Spine Runtime source code.

### C. Live2D Cubism Native / C# / Godot Ecosystem

* **Live2D Cubism Official Portal** — https://www.live2d.com/
* **Live2D Cubism SDK Download & Specs** — https://www.live2d.com/download/cubism-sdk/
* **Live2D Official GitHub Organization** — https://github.com/Live2D
* **Live2D/CubismNativeFramework** — https://github.com/Live2D/CubismNativeFramework
  * *Key Inspiration*: Memory alignment contract for `Live2DCubismCore` C API (`csmAlignmentofMoc = 64`, `csmAlignmentofModel = 16`, caller-managed `NativeMemory.AlignedAlloc`), plus upper-layer parameter evaluation order (eye blink, breath, physics pendulum chains, lip-sync, pose fade) to port cleanly into idiomatic C# 14 under `EgoBone.Live2D.CubismInterop`.
* **MizunagiKB/gd_cubism** — https://github.com/MizunagiKB/gd_cubism
  * *Key Inspiration*: MIT-licensed Godot 4.3+ GDExtension wrapping `CubismNativeFramework` with direct canvas rendering and C# `GDCubismUserModel` bindings. Used as the reference bridge target for `EgoBone.Godot`'s unified C# `IEgoPuppetController` adapter.