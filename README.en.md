<img src="assets/icon.svg" width="64" height="64" alt="EgoBone Logo">

# EgoBone

[简体中文](README.md) | **English**

> [!WARNING]
> **Experimental Library / AI Authorship Notice**: This repository is an **experimental library** and is **NOT suitable for production use**. Its source code, tooling, WebGL2/Godot runtimes, test suite, and documentation were written by **Google Gemini**. APIs, the `.ebone` binary format, and rigging algorithms may change without notice; intended for research, prototyping, and experimentation only.

Clean-room, **AGPL-3.0-licensed** 2D/2.5D skeletal mesh and parallax rigging toolchain written in **C# 14 / .NET 10 (with .NET 8 library multi-targeting)** — built as an experimental open-source successor to DragonBones.

> **Zero Built-in AI Models**: `EgoBone` bundles no LLM SDKs, no image-generation API clients, no neural weights, and no API keys. External AI agents (Codex, Antigravity, DeepSeek, Claude, or local ComfyUI/NAI5 pipelines) collaborate through workspace task blackboards via self-documenting **MCP** (`EgoBone.Mcp`), zero-reflection **CLI** (`EgoBone.Cli`), and portable **Agent Skills** (`.agents/skills/egobone-rig/`).

## Repository Layout

| Path | Targets | Responsibility |
| --- | --- | --- |
| `src/EgoBone.Core` | `net10.0;net8.0` | `.ebone` (`EGOB`) zero-alloc container, Step-0 AI intake, PNG tag sniffer, 4-pass batch-split & SIFT/ORB registration toolkit, occlusion-aware pixel-graft QA, RGB Alpha Bleed, Delaunator meshes, 4x4 Cubic Bezier deformer, 25-pose head ellipsoid fit, XPBD springs, checkpoints |
| `src/EgoBone.Exporters.Spine` | `net10.0;net8.0` | Clean-room `Utf8JsonWriter` Spine exporter (`3.8.99`, `4.1.24`, `4.2.43` physics, `4.3.00` unified constraints) + MaxRects `.atlas` |
| `src/EgoBone.Exporters.Live2D` | `net10.0;net8.0` | Pure-C# Big-Endian layered `.psd` writer with PackBits RLE & `lsct` Live2D Cubism folder hierarchies |
| `src/EgoBone.Live2D.CubismInterop` | `net10.0;net8.0` | `[LibraryImport]` P/Invoke wrapper + 64B/16B aligned RAII memory buffers for user-supplied `Live2DCubismCore` (graceful degradation when absent) |
| `src/EgoBone.Godot` | `net10.0;net8.0` | Godot 4.3+ C# `EgoBonePuppet2D` & unified `IEgoPuppetController` (`ebone` / `gd_cubism` / `spine-godot`) |
| `src/EgoBone.Mcp` | `net10.0` | Official C# MCP Server (`stdio`, `stderr`-only logs, 14 tools, 3 contract resources, 2 prompt templates) |
| `src/EgoBone.Cli` | `net10.0` | Zero-reflection `ConsoleAppFramework` v5 CLI (`plan`, `import-psd`, `slice-grid`, `crop-pass`, `split-lr`, `check-rear-hair`, `assemble-4pass`, `verify`, `rig`, `pack`, `inspect`, `export`, `--json`) |
| `src/EgoBone.Viewer` | `net10.0` | Photino.NET (WebView2) desktop WebGL2 previewer with loopback asset server, `.ebone` hot-reload, and `--snapshot-dir` multi-pose GPU QA snapshots |
| `runtimes/web` | TypeScript / WebGL2 | Zero-dependency `<ego-bone>` Web Component with unified 3D head projection, hardware Stencil eye clipping, natural auto-blink & mouse gaze tracking, 68%/28% translucent anime over-bangs pass, `BottomEdgePinned` clamping, and 60Hz pendulum springs |
| `runtimes/godot-gdscript-fallback` | GDScript 4.3+ | HTML5-safe non-.NET Godot `.ebone` loader & puppet node (`addons/egobone/`) |
| `tests/EgoBone.Tests` | `net10.0;net8.0` | TUnit test suite (38 tests across `net10.0` & `net8.0`) covering Matrix3x2 math, EGOB container, intake triage, 4-pass batch split & rear-hair audit, Bezier deformer, Alpha Bleed, Spine 4-dialect schemas, PSD roundtrip, and Godot coordinate bridge |

## Build, Test & Preview

```bash
# Build all targets (net10.0 + net8.0) with zero warnings
dotnet build EgoBone.slnx -c Release

# Run TUnit test suite across both net10.0 and net8.0
dotnet test --solution EgoBone.slnx -c Release

# Pre-compile fast-startup MCP binary (used by .mcp.json / .codex/config.toml / .agents/mcp_config.json)
dotnet publish src/EgoBone.Mcp/EgoBone.Mcp.csproj -c Release -o ./bin/mcp

# Build zero-dependency TypeScript WebGL2 micro-runtime
cd runtimes/web && npm install && npm run build

# Launch Photino.NET desktop WebGL2 previewer (or pass --snapshot-dir <dir> for 4-pose GPU snapshots)
dotnet run --project src/EgoBone.Viewer/EgoBone.Viewer.csproj -c Release -- path/to/character.ebone
```

## License

Copyright (C) 2026 ZerxZ

Licensed under the **GNU Affero General Public License v3.0 (`AGPL-3.0-or-later`)** — see [LICENSE](LICENSE). See [AGENTS.md](AGENTS.md) for the full architecture and clean-room engineering specification, and [ROADMAP.md](ROADMAP.md) for the upcoming feature roadmap.
