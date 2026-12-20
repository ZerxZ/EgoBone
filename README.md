<img src="assets/icon.svg" width="64" height="64" alt="EgoBone Logo">

# EgoBone

**简体中文** | [English](README.en.md)

> [!WARNING]
> **实验性库 / AI 编写声明**：本仓库是一个**实验性库（Experimental）**，目前**不适合投入生产环境使用**。仓库内的核心代码、工具链实现、WebGL2 / Godot 运行时、测试套件与文档均由 **Google Gemini** 编写，接口、`.ebone` 二进制格式与绑定算法均可能随时发生不兼容变更，仅供研究、原型验证与学习参考。

**EgoBone** 是一套干净室（Clean-Room）、**AGPL-3.0 开源协议**的 2D / 2.5D 骨骼网格与 Live2D 视差绑定工具链，采用 **C# 14 / .NET 10（核心库与导出器同时兼容 .NET 8）** 编写，定位为 DragonBones 的现代开源实验性替代方案。

> **零内置 AI 模型边界**：`EgoBone` 自身**不内置任何 LLM SDK、图像生成 API 客户端、本地神经网络权重或 API Key**。它是一个 100% 确定性的 C# 几何、像素嫁接与编译引擎，通过自文档化的 **MCP 服务**（`EgoBone.Mcp`）、零反射 **CLI**（`EgoBone.Cli`）和通用 **Agent Skill**（`.agents/skills/egobone-rig/`），与外部 AI 代理（Codex、Antigravity、DeepSeek、Claude 或本地 ComfyUI / NAI5 工作流）基于任务目录协同完成立绘拆层、质检与绑骨。

## 核心特性

- **确定性立绘输入预处理（Step 0）**：自动解析 PNG `tEXt`/`iTXt`/`zTXt`（NAI5 / A1111 / ComfyUI）元数据标签，识别背景类型（原生透明 / 纯色棚拍去背 / 复杂场景待抠图）与构图模式（全身 `FullBody` / 半身 `CowboyShot` / 胸像 `UpperBodyBust`，自动启用底边顶点钉死 `BottomEdgePinned`）。
- **4-Pass 渐进裁剪批量拆图工具箱**：支持 `P1 全身 -> (P2 五官 ∥ P3 头发) -> P4 眼部特写` 4 轮拆层工作流，内置头部 `1.25×` 限高防缩头裁切、`2×2` 绿幕表自动十字线切分与代数去绿边（Despill）、OpenCV SIFT/ORB + RANSAC 相似变换自动配准（支持兄弟/联合配准）、最空垂直列左右眼切分、长鬓发跨裁剪续接，以及脸后发 5% 腐蚀空洞离线审计。
- **像素级质检与单文件 `.ebone` 打包**：支持两阶段色调锁定 + 遮挡感知原图羽化像素嫁接、4px RGB Alpha Bleed（消除线性采样黑边/白边）、MaxRects 紧凑图集打包，以及带 CRC32 校验的小端序单文件 `EGOB`（`.ebone`）二进制容器。
- **多目标干净室导出与运行时**：
  - **Spine 多版本导出**：零第三方依赖 `Utf8JsonWriter` 输出 Spine `3.8.99`、`4.1.24`、`4.2.43`（原生 `physics`）与 `4.3.00`（统一 `constraints`）JSON + `.atlas`。
  - **Live2D 分层 PSD 导出**：纯 C# 大端序 PackBits RLE 分层 `.psd` 写入器，完整包含 Live2D Cubism `lsct` 文件夹层级结构。
  - **Live2D Cubism 原生互操作**：`[LibraryImport]` P/Invoke 封装 + 64B/16B 内存对齐 RAII 缓冲区，运行时动态探测用户自备的 `Live2DCubismCore` 动态库，缺失时优雅降级。
  - **零依赖 WebGL2 微运行时与 Photino.NET 桌面预览器**：`<ego-bone>` 原生 Web Component，支持统一 3D 头部曲面投影、双眼硬件 Stencil 蒙版裁切、自然随机眨眼（眼睑压扁 + 闭眼层切换）、鼠标视线追踪、68%/28% 日漫透发眉睫、60Hz 发梢/尾翼弹性物理，以及 `EgoBone.Viewer` 的 `--snapshot-dir` 多角度 GPU 调试快照模式。
  - **Godot 4.3+ 支持**：提供 C# `EgoBonePuppet2D` 与统一控制接口 `IEgoPuppetController`（兼容 `ebone` / `gd_cubism` / `spine-godot`），另附纯 GDScript 轻量加载插件以兼容非 .NET 的 HTML5 Web 导出。

## 仓库结构

| 路径 | 目标框架 | 职责说明 |
| --- | --- | --- |
| `src/EgoBone.Core` | `net10.0;net8.0` | `.ebone`（`EGOB`）零分配容器、Step-0 输入预处理、PNG 标签嗅探、4-Pass 拆图与 SIFT/ORB 配准工具箱、遮挡感知像素嫁接 QA、RGB Alpha Bleed、Delaunator 三角网格、4×4 三次贝塞尔变形器、25 姿态头部椭球拟合、XPBD 弹簧、事务检查点 |
| `src/EgoBone.Exporters.Spine` | `net10.0;net8.0` | 干净室 `Utf8JsonWriter` Spine 多版本导出器（`3.8.99` / `4.1.24` / `4.2.43` / `4.3.00`）+ MaxRects `.atlas` |
| `src/EgoBone.Exporters.Live2D` | `net10.0;net8.0` | 纯 C# 大端序分层 `.psd` 写入器（PackBits RLE + `luni` + `lsct` Live2D Cubism 目录分组） |
| `src/EgoBone.Live2D.CubismInterop` | `net10.0;net8.0` | `[LibraryImport]` 原生绑定与 64B/16B 对齐内存托管，支持用户自备 `Live2DCubismCore` 动态探测 |
| `src/EgoBone.Godot` | `net10.0;net8.0` | Godot 4.3+ C# `EgoBonePuppet2D` 节点与统一 `IEgoPuppetController` 适配层 |
| `src/EgoBone.Mcp` | `net10.0` | 官方 C# MCP 服务器（`stdio` 模式纯 `stderr` 日志，14 个工具、3 份自文档契约资源、2 个提示模板） |
| `src/EgoBone.Cli` | `net10.0` | 零反射 `ConsoleAppFramework` v5 CLI（`plan`、`import-psd`、`slice-grid`、`crop-pass`、`split-lr`、`check-rear-hair`、`assemble-4pass`、`verify`、`rig`、`pack`、`inspect`、`export`、`--json`） |
| `src/EgoBone.Viewer` | `net10.0` | 基于 Photino.NET（WebView2）的桌面端 WebGL2 预览器，内置环回资源服务、`.ebone` 热切换及 `--snapshot-dir` 多姿势 GPU 自动截图 |
| `runtimes/web` | TypeScript / WebGL2 | 零依赖 `<ego-bone>` Web Component（统一 3D 头部投影、硬件 Stencil 眼部裁切、自动眨眼与鼠标凝视、透发眉睫、60Hz 弹簧物理） |
| `runtimes/godot-gdscript-fallback` | GDScript 4.3+ | 面向非 .NET Godot HTML5 导出的轻量类型化 GDScript 加载插件（`addons/egobone/`） |
| `tests/EgoBone.Tests` | `net10.0;net8.0` | TUnit 单元测试套件（`net10.0` 与 `net8.0` 双目标共 38 项测试，覆盖矩阵运算、容器校验、拆图工具、后发审计、贝塞尔变形、Alpha Bleed、Spine 四版本与 PSD 写入） |

## 构建、测试与预览

需要提前安装 **.NET 10 SDK** 与 **Node.js**（用于编译 WebGL2 运行时）。

```bash
# 1. 编译全套项目（net10.0 + net8.0，零警告要求）
dotnet build EgoBone.slnx -c Release

# 2. 运行双目标 TUnit 单元测试套件
dotnet test --solution EgoBone.slnx -c Release

# 3. 预编译快速启动的 MCP 可执行文件（供 .mcp.json / .codex/config.toml / .agents/mcp_config.json 调用）
dotnet publish src/EgoBone.Mcp/EgoBone.Mcp.csproj -c Release -o ./bin/mcp

# 4. 编译零依赖 TypeScript WebGL2 微运行时
cd runtimes/web && npm install && npm run build
```

### 快速上手：从已有分层 PSD 一键绑定并桌面预览

```bash
# 导入分层 PSD -> 校验 -> 多骨骼绑定 -> 打包 .ebone
dotnet run --project src/EgoBone.Cli/EgoBone.Cli.csproj -c Release -- import-psd path/to/character.psd --task-id my_char
dotnet run --project src/EgoBone.Cli/EgoBone.Cli.csproj -c Release -- verify ./workspace/tasks/my_char --disable-ecc
dotnet run --project src/EgoBone.Cli/EgoBone.Cli.csproj -c Release -- rig ./workspace/tasks/my_char --name my_char
dotnet run --project src/EgoBone.Cli/EgoBone.Cli.csproj -c Release -- pack ./workspace/tasks/my_char --output ./workspace/tasks/my_char/my_char.ebone

# 启动 Photino.NET 桌面 WebGL2 实时预览
dotnet run --project src/EgoBone.Viewer/EgoBone.Viewer.csproj -c Release -- ./workspace/tasks/my_char/my_char.ebone

# 或者一键输出 4 角度 GPU 调试快照（正面 / 右转低头 / 左转抬头 / 闭眼）
dotnet run --project src/EgoBone.Viewer/EgoBone.Viewer.csproj -c Release -- ./workspace/tasks/my_char/my_char.ebone --snapshot-dir ./qa_snapshots
```

## 开源协议与架构说明

Copyright (C) 2026 ZerxZ

本项目采用 **GNU Affero General Public License v3.0（AGPL-3.0-or-later）** 许可证发布，详见 [LICENSE](LICENSE)。完整的架构规范、坐标系约定、多代理协作协议与干净室边界详见 [AGENTS.md](AGENTS.md)；后续功能与版本路线图详见 [ROADMAP.md](ROADMAP.md)。
