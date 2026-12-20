# EgoBone 后续演进规划（Roadmap）

> [!WARNING]
> **实验性项目说明**：`EgoBone` 目前处于实验性阶段（`AGPL-3.0-or-later`），不适合直接投入生产环境使用。本规划用于指导后续版本迭代、功能优先级排序与验收标准收敛。

---

## 设计体验基准：融合四款标杆工具的交互精髓

`EgoBone Studio`（由 `EgoBone.Viewer` 演进）确立以下交互体验目标，让绑骨、换装与动画制作既具备专业上限，又保持极低上手门槛：

| 借鉴标杆 | 核心体验基因 | 在 EgoBone 中的落地形态 |
| --- | --- | --- |
| **Procreate** | 极简沉浸画布、手势直觉、笔刷化操作 | 全屏纯净舞台 + 贴边浮动工具抽屉；无极缩放/旋转画布；快捷撤销/重做直连 `CheckpointManager` 快照；**笔刷式涂抹骨骼权重与局部液化微调**（左侧双滑条控笔刷半径与羽化，告别手填权重表） |
| **Live2D Cubism** | 参数化关键形（Keyform）与曲面变形 | 参数条带关键形绿点吸附、**双轴联动面板（如 `AngleX × AngleY` 9/25 宫格自动四角合成）**、4×4 贝塞尔 Warp 网格拖拽、所见即所得裁剪蒙版（Clipping Mask）与实时物理摇摆测试 |
| **Spine** | 工业级骨骼动画与多皮肤管理 | **Setup（装配） / Animate（动画）一键切换**；IK 逆向动力学（拖手腕自动弯肘）；摄影表（Dopesheet）+ 贝塞尔缓动曲线编辑器 + 洋葱皮（Ghosting）；原生 **Skins 多服装槽位切换与混搭** |
| **DragonBones** | 轻量高效、模板驱动、游戏引擎友好 | 开箱即用的人形/兽耳/Q 版骨架模板与向导流；极速启动、单文件 `.ebone` 轻量化交付；一键直出 WebGL2 / Godot / Spine / Live2D PSD，大幅降低独立开发者与个人创作者的上手成本 |
| **Rive / Inochi2D** | 内嵌交互状态机、多通道光影与开放生态 | `.ebone` 内嵌轻量状态机与数据绑定契约（与纯数据热更新天然互补）；可选自发光（Emissive）/ 法线（Normal）材质通道；开放外部面捕协议（VMC / OSC）与透明桌宠 / Spout2 输出 |

---

## 当前基线（v0.1.0-experimental）

已完成并验证的能力：
- 9 个 .NET 项目（`net10.0` + `net8.0` 双目标核心库）零警告编译，38/38 条 TUnit 自动化测试通过。
- Step-0 确定性输入预处理（PNG 标签嗅探、背景分类去背、全身/半身/胸像构图与 `BottomEdgePinned` 自动钉死）。
- 4-Pass 渐进裁剪批量拆图工具箱（4 次 `2×2` 绿幕调用 → 20 层独立 Live2D 部件、代数去绿边 Despill、SIFT/ORB 相似配准、最空列左右切分、长鬓发续接、脸后发 100% 覆盖审计）。
- 多骨骼 LBS 蒙皮、`.ebone` 单文件容器（含 4px RGB Alpha Bleed 与 CRC32 校验）、Spine 3.8–4.3 导出、Live2D 分层 `.psd` 导出。
- 零依赖 WebGL2 微运行时（统一 3D 头部曲面投影、双眼硬件 Stencil 裁切、自然眨眼与视线追踪、68%/28% 透发眉睫、60Hz 弹簧物理）与 Photino.NET 桌面预览器（支持 `--snapshot-dir` 1 秒多姿势 GPU 调试快照）。

---

## 阶段一（P0 · v0.2）：面部表现力与变形地基

> 目标：补齐真实 3/4 侧脸变形、口型套件与自动化网格质量门禁，为后续“一键表情包”提供高质量动态驱动能力。

### 1.1 接入 4×4 三次贝塞尔曲面变形（Warp Deformer）与 3/4 侧脸重塑
- **涉及模块**：`EgoBone.Core/Models/EgoDocument.cs`、`EgoBone.Core/Rigging/Live2DBezierDeformer.cs`、`runtimes/web/src/bezier-deformer.ts`、`runtimes/web/src/webgl2-renderer.ts`
- **工作内容**：
  - 在 `EgoDocument` 中新增参数驱动的 2D 控制点网格键表（`ParamAngleX × ParamAngleY` 双线性插值）。
  - 对 `face_base` 自动加密至 `24×24` 网格，按逐行 Alpha 轮廓计算近侧压平、远侧收窄与下颌斜线偏移，消除大角度转头时的平面感。
- **验收标准**：`ParamAngleX = ±30°` 与 `ParamAngleY = ±20°` 下轮廓平滑无锯齿、无脸部折叠，且保持中性态 `0°` 零像素漂移。

### 1.2 口型套件（AIUEO 五元音 + 口腔 Stencil 裁切）与表情差分框架
- **涉及模块**：`EgoBone.Core/Pipeline/Live2DBatchSplitToolkit.cs`、`EgoBone.Core/Workspace/RigPipelineService.cs`、`runtimes/web/src/webgl2-renderer.ts`
- **工作内容**：
  - 新增可选 **Pass 5（口型套件）**：基于 `p2_head_1536.png` 共享张嘴参考图，通过 1 次 `2×2` 调用拆出 `mouth_cavity`（写 Stencil 蒙版）、`mouth_teeth`、`mouth_tongue`（裁切在口腔内）与 `mouth_lip_open`。
  - WebGL2 与 Godot 运行时接通 `ParamMouthOpenY`、`ParamMouthForm` 及音频 RMS / 五元音口型同步。
  - 在 `EgoDocument` 中新增 `Expressions` 表（支持槽位显隐切换、透明度/颜色叠加与参数偏置，如脸红倍率、泪目、星星眼、蚊香眼、猫耳下垂）。
- **验收标准**：张嘴/闭嘴过渡自然，牙齿与舌头严格裁切于口腔轮廓内部，无穿帮溢色。

### 1.3 动态染色（Multiply / Screen Color）、叠加式 Blend Shapes 与 9×9 网格审计
- **涉及模块**：`EgoBone.Core/Models/EgoDocument.cs`、`EgoBone.Core/Rigging/`、`runtimes/web/src/webgl2-renderer.ts`、`EgoBone.Cli`、`EgoBone.Mcp`
- **工作内容**：
  - 借鉴 Live2D Cubism 5.x，为每个槽位与变形器新增可动画化的 **正片叠底色（Multiply Color）** 与 **滤色发光（Screen Color）** 通道，无需额外贴图即可实现害羞泛红加深、黑化阴影、瞳孔/饰品发光与场景环境光同步。
  - 引入 **叠加式 Blend Shapes**，允许“微笑 + 脸红 + 眯眼 + 抬头”等多组表情参数无冲突并发叠加。
  - 遍历 `9×9` 角度采样网格，计算所有三角形有向面积与拉伸比，自动检测网格翻转（负面积）和顶点突跳并输出文本可读诊断报告。
- **验收标准**：`egobone rig` 与 `egobone_build_rig` 自动附带网格健康度指标；着色器支持逐槽位 Multiply/Screen 动态调色且零额外 DrawCall 开销。

---

## 阶段二（P1 · v0.3）：一键换装、一键表情包、一键动画与热更新闭环（核心特色能力）

> 目标：让已完成绑定的角色无需重新绑骨或重启客户端，即可实现“一键换装”、“一键批量出表情包”、“一键套用并导出动画”以及“开发期热重载 + 线上增量热更新”。

### 2.1 一键换装（Skins / `.eskin` 增量服装包 + 局部换装管线）
- **核心设计**：
  - **多服装槽位映射（`EgoSkin`）**：在 `EgoDocument` 中引入 `Skins` 列表，每套服装仅覆盖需替换的槽位（`body_inner`、`arm_l`、`arm_r`、`headwear`、`held_prop`、可选 `hair_*`），完全复用原骨架、头部 25 姿态、眼部/口型与弹簧链。
  - **增量服装包（`.eskin`）**：独立轻量化二进制扩展包，仅包含新服装的 WebP 图集与槽位映射，支持在 `EgoBone.Viewer`、WebGL2 与 Godot 中运行时热加载、一键瞬切与部位混搭（头饰 A + 服饰 B + 手持物 C）。
  - **Spine 原生兼容**：`EgoBone.Exporters.Spine` 将 `EgoSkin` 直接映射为 Spine 原生 `skins` 块。
  - **1 次调用局部换装拆层（`egobone plan-outfit` / `egobone_plan_outfit`）**：
    1. 自动导出带颈部、肩部、腰部与手腕定位参考的 `outfit_guide.png`（锁定原角色的头部与发型不变）。
    2. 外部图像模型 1 次 `2×2` 调用生成新服装大件（新素体服饰、左右袖臂、新头饰/配饰）。
    3. C# 自动完成多色键抠像（自动挑选服装零占比背景色 + 通用色度 Despill）、颈肩锚点 SIFT 配准、颈/手部肤色与原脸底一致化锁定、自动迁移原多骨骼 LBS 权重并写入目标 Skin。
- **验收标准**：同一角色挂入 2 套以上服装，桌面端与 Web 端点击即可 0 卡顿切装，转头/呼吸/摆手无断脖、无肩缝错位。

### 2.2 一键表情包（静态透明 PNG + 动态 GIF / WebP / APNG 批量导出）
- **核心设计**：
  - **零额外生图费用的纯骨架批量出图**：复用 `EgoBone.Viewer` 的 WebView2 真 GPU 透明离屏画布，基于已绑定的角色实时驱动参数组合批量出图。
  - **内置表情包动作模板库（`StickerPreset`）**：
    - 预置 16–25 套常用高频模板（打招呼、比心、得意、震惊、委屈、思考、问号、害羞、生气、点赞、打盹 `Zzz`、暗中观察、wink 等），每套模板声明：头转/倾角、视线方向、眨眼/眯眼开合度、口型、脸红强度、猫耳/尾巴姿态、手臂姿势与物理风力相位。
    - **纯矢量/透明贴纸特效层叠加**：支持可选叠加问号 `?`、感叹号 `!!`、汗滴、爱心、闪光、气泡文字与经典贴纸白边描边。
  - **多格式一键导出（`egobone export stickers` & 桌面端一键按钮）**：
    - **静态包**：自动按头胸构图居中裁切，批量输出微信 / QQ / Telegram / Discord 通用 `512×512` 32-bit 透明 PNG，并自动拼接 `4×4` 或 `5×5` 预览总表。
    - **动态包**：按 `24fps` 捕获连续透明 WebGL2 帧，直接编码输出循环 **动态 WebP / GIF / APNG**（兼容社交平台动态表情体积限制）。
  - **可选 1 次调用“夸张五官差分扩展包”**：若需要原图没有的特殊五官（星星眼、蚊香眼、泪目、波浪嘴、O 型嘴），通过 1 次 `2×2` 绿幕拆层 + 眼/嘴框自动配准一次性生成 4 组差分部件，永久供所有表情包模板复用。
- **验收标准**：单条 CLI 命令或桌面端点击一次按钮，10 秒内批量生成 16 张 `512×512` 透明静态表情 PNG（含总表）或动态循环 WebP/GIF，边缘无黑边/白边且构图居中统一。

### 2.3 一键动画（预设动作库 + 跨角色重定向 `.eanim` + 多格式直出）
- **核心设计**：
  - **零 K 帧开箱即用动作模板库（`EgoAnimationPreset`）**：
    - 按标准化 `BoneRole` 与相对骨长归一化编写程序化与关键帧动作模板，自动适配任意 `FullBody` / `CowboyShot` / `UpperBodyBust` 角色（半身/胸像自动跳过下肢轨道并保持 `BottomEdgePinned` 不穿帮）：
      - **日常互动**：`idle_breath`（呼吸微晃）、`wave_hello`（挥手打招呼）、`nod_yes`（点头赞同）、`shake_no`（摇头拒绝）、`head_tilt_curious`（歪头卖萌）、`shy_fidget`（害羞晃身）、`cheer_jump`（欢呼雀跃）、`sleepy_doze`（打盹点头）。
      - **游戏动作**：`walk_cycle` / `run_cycle`（无缝循环走跑 + 头发/裙摆/尾巴物理惯性联动）、`attack_slash` / `cast_spell`（前摇-爆发-收招三段贝塞尔打击感）、`hit_recoil`（受击后仰闪白）、`victory_pose`（胜利结算）。
      - **口播与展示**：`talk_gestures`（语音节奏自动手势与微表情）、`camera_showcase`（多角度展示运镜 + 眨眼情绪轮播）。
  - **独立动画包（`.eanim`）与跨角色重定向（Retargeting）**：
    - 动画轨道与角色图片解耦，支持导出独立轻量 `.eanim` 动作包，一键套用到任意符合标准骨架的新角色；支持动作间 **Cross-Fade 平滑混融** 与 **物理惯性预热（Pre-roll）** 确保首尾无缝循环。
    - 外部 AI Agent 可通过 MCP（`egobone_apply_animation_preset` / `egobone_compose_animation`）将分段脚本（如“挥手 1.5s → 歪头眨眼 1.0s → 回到待机”）确定性编排为贝塞尔关键帧曲线。
  - **一键多格式交付（`egobone export animation` & 桌面端一键按钮）**：
    - **游戏引擎轨道**：直接写入 `.ebone` `Animations[]` 与 Spine 3.8–4.3 原生 `animations` 块，在 Godot / WebGL2 中直接调用 `play("wave_hello")` 播放。
    - **视频与透明素材**：复用 `EgoBone.Viewer`（WebView2 真 GPU 离屏渲染）一键输出 **60fps 透明序列帧 PNG、循环动态 WebP / GIF / APNG、以及带透明或纯色背景的 WebM / MP4 短视频**。
- **验收标准**：对已绑定角色执行单条 CLI 命令或点击一次桌面按钮，即可在 3 秒内预览并写入完整可循环动作轨道，一键导出 60fps 透明序列帧或循环动画无首尾跳变、无物理穿帮。

### 2.4 创作期实时热重载 & 运行时纯数据增量热更新（Hot-Reload & Hot-Patching）
- **创作期实时热重载（Dev Hot-Reload）**：
  - 在 `EgoBone.Viewer`（Photino.NET）与 `runtimes/web` 中接入 `FileSystemWatcher` + WebMessage / SSE 变更推送。
  - 当外部画师修改任意图层 PNG、或 AI Agent 通过 CLI / MCP 调用 `egobone_edit_bone` / `egobone_restore` / `egobone_pack_ebone` 时，预览窗口**无需重启，自动保留当前镜头缩放、转头角度与参数状态并毫秒级热刷新**。
- **线上运行时增量热更新（Runtime DLC Hot-Patching）**：
  - **纯数据补丁清单（`manifest.json`）**：声明基础 `.ebone`、增量服装包 `.eskin`、表情差分包 `.eexpr` 与动作包 `.eanim` 的版本号、SHA-256 摘要、字节大小、依赖关系与最低兼容 `egob_version`。
  - **按需差分下载与原子热切换（Atomic Swap）**：WebGL2、Godot 4（C# / GDScript）与桌面端可在运行中动态拉取新服装/新表情/新动作补丁；先在后台完成 SHA-256 与容器 CRC32 校验及新纹理异步解码，再在帧边界原子替换 GPU 资源，**切换过程零黑屏、零卡顿**。
  - **安全回滚与审核友好**：热更新校验失败或格式不兼容时自动回退至上一已验证本地缓存版本；补丁包为 100% 纯几何/参数/动画/图集数据，不含任何可执行脚本或原生二进制，天然符合各平台热更安全规范。
- **验收标准**：
  - 创作期：保存修改后的 `document.json` 或重新打包 `.ebone` 后，打开中的 `EgoBone.Viewer` 在 `< 300ms` 内自动刷新画面且不重置用户视角。
  - 运行时：在运行中的 WebGL2 / Godot 演示场景中拉取新 `.eskin` / `.eexpr` / `.eanim` 清单，实现不重启客户端即刻穿上新服装、播放新动作并使用新表情；故意注入损坏补丁包时自动拒绝并回滚至旧版本。

### 2.5 拆图流水线鲁棒性与 MCP 完整闭环
- **涉及模块**：`SourceIntakeAnalyzer.cs`、`Live2DBatchSplitToolkit.cs`、`LayerQaVerifier.cs`、`EgoBoneTools.cs`
- **工作内容**：
  - 修复原图封闭白孔清理（结合外框泛洪与色度连通域识别），支持自动推荐色键背景色（绿 / 品红 / 蓝）及通用色度 Despill（支持穿绿衣角色）。
  - 在 `LayerQaVerifier` 中区分“前景可见区域 SSIM”与“整体轮廓 IoU”，消除原图杂物或封闭白孔造成的误报。
  - 将 `slice-grid`、`assemble-4pass`、`continue-side-hair`、`compose-compare`、`plan-outfit`、`export-stickers`、`apply-animation`、`export-animation` 及 `qa-snapshot` 全部补齐为标准 MCP 工具。

---

## 阶段三（P2 · v0.4）：`EgoBone Studio` 交互式创作工作台

> 目标：将 `EgoBone.Viewer` 升级为融合 **Procreate（画布/笔刷）× Live2D（参数/网格）× Spine（双模式/曲线/换装）× DragonBones（模板/轻量）** 体验的一体化桌面创作台（Photino.NET + WebGL2 GPU 画布）。

### 3.1 Procreate 风格沉浸画布与笔刷式绑骨
- **极简无遮挡舞台**：画布全屏居中，支持丝滑缩放、平移、画布旋转、单键重置视角与多步撤销/重做（直接映射到 `CheckpointManager` 事务快照）。
- **笔刷式蒙皮权重与网格微调**：选中骨骼后可直接在角色上以 Procreate 风格笔刷涂抹权重热力图（增加 / 平滑 / 锁定 / 擦除，贴边双滑条实时调笔刷大小与强度），并支持局部拖拽液化微调网格顶点。
- **图层独显与遮挡透视**：支持单层独显（Solo）、半透明线框叠加、一键隐藏刘海检查眼眉与脸后发遮挡。

### 3.2 Live2D 参数关键形（Keyform）与双轴联动面板
- **参数条与关键形绿点**：所有标准参数（头转、视线、眨眼、口型、呼吸、表情、物理）支持一键打关键形绿点，点击绿点自动吸附并实时预览插值。
- **双轴合成面板**：支持将任意两个参数（如 `ParamAngleX` × `ParamAngleY`、`ParamMouthOpenY` × `ParamMouthForm`）绑定为 2D 拖拽板，支持 4 角自动合成（Synthesize Corners），大幅减少手工调姿工作量。
- **实时物理沙盒**：支持在界面内拖动角色或调节风力、刚度、阻尼，实时观察头发、猫耳、衣摆与尾巴的 60Hz 弹性反馈。

### 3.3 Spine 4.3 级双模式动画、跨属性约束与换装工坊
- **Setup / Animate 一键双模式**：Setup 模式专注调骨骼 Pivot、编辑三角网格、刷权重、配置 `EgoSkin` 与物理链；Animate 模式专注时间轴关键帧，互不误改绑定基态。
- **跨属性约束映射（Cross-Property Constraints）与 Sliders**：借鉴 Spine 4.3，支持任意变换属性跨维度映射（如控制骨平移驱动旋转/缩放/显隐并支持范围钳位 Clamping），配合 2-Bone IK、Dopesheet 摄影表、智能句柄保持的贝塞尔曲线编辑器与洋葱皮残影（Onion Skin）。
- **Pixels Mode（像素风对齐）**：提供像素风角色专属的整数坐标吸附与最近邻采样模式，避免像素立绘运动发糊。
- **内置一键换装、一键动画与一键表情包工坊**：右侧浮动抽屉内置「服装切换 / 混搭（`.eskin`）」、「一键动作库与编排导出（`.eanim` / 60fps 序列帧 / WebM）」、「热重载状态指示」与「表情包一键批量预览导出（`512×512` 透明 PNG / 动态 GIF / WebP / APNG）」。

### 3.4 DragonBones 风格模板向导与一键多端交付
- **骨架模板库**：提供全身人形、半身立绘、胸像 VTuber、兽耳/尾巴、Q 版二头身等开箱即用骨架模板，自动按轮廓拟合关节位置。
- **事务写回与一键全平台导出**：所有工作台编辑均可安全写回 `document.json`（自动打 Checkpoint），支持一键打包 `.ebone` / `.eskin` / `.eexpr` / `.eanim` 热更新包、Spine 3.8–4.3 与 Live2D 分层 `.psd`。

---

## 阶段四（P3 · v0.5）：交互状态机、实时面捕/桌宠、多引擎实机与工程化交付

> 目标：拓展实时交互与直播/桌宠生态，完成多引擎真机验证、GPU 性能优化与自动化持续交付。

### 4.1 Rive 风格内嵌状态机（State Machine）与数据绑定（ViewModel）
- 在 `.ebone` 内部支持声明式状态机（多图层并发状态与条件过渡）与数据绑定契约（数值/布尔/枚举输入，如 `mood`、`hp`、`isSpeaking`、`outfitId`），让游戏与 App 只需更新业务变量即可驱动换装、表情与动画过渡，且支持通过纯数据热更新动态调整交互逻辑。

### 4.2 开放面捕协议接入、无边框透明桌宠与 OBS Spout2 直出
- **零内置 AI 边界下的开放面捕**：内置确定性 **VMC / OSC（UDP）** 与 **iFacialMocap / VTube Studio 兼容参数映射**接收器，Web 端支持桥接外部用户自载的 MediaPipe 参数流。
- **透明桌面宠物（Desktop Pet）模式**：`EgoBone.Viewer` 支持一键切换无边框、透明背景、置顶与鼠标穿透模式，让绑定角色常驻桌面并与光标/音频实时互动。
- **直播无损直出**：规划 Windows **Spout2** / macOS Syphon 透明纹理共享输出，零绿幕抠像直连 OBS Studio。

### 4.3 多通道材质与移动端 / Web 性能优化
- **多通道贴图**：借鉴 Inochi2D，支持可选 **自发光（Emissive）** 与 **法线（Normal）** 贴图通道，适配暗光与实时点光源游戏场景。
- **Alpha 紧贴多边形与纹理分级**：为每个部件自动生成贴合非透明轮廓的紧致三角网格（削减 40%–70% 透明像素 Overdraw），并提供多分辨率 LOD 与 WebP / KTX2 压缩档位，降低弱网热更新流量与移动端显存占用。

### 4.4 多引擎实机验证与 CI/CD 流水线
- **Godot 4.3+ 实机样例工程**：在 `examples/godot4-demo/` 中验证 C# `EgoBonePuppet2D` 与纯 GDScript HTML5 Web 导出加载真实 `.ebone` + `.eskin` 换装与表情切换。
- **Spine & Live2D 互操作实测**：在真实 Spine 4.2/4.3 运行时中验证导出 JSON + Skins + Physics 无报错加载；在具备 `Live2DCubismCore` 动态库的环境下验证 `CubismRuntimeHost` 实机驱动。
- **CI/CD 与 NativeAOT 发布验证**：
  - 增加 `.github/workflows/ci.yml`（Windows + Linux 自动构建 `.NET 10` / `net8.0`、跑 TUnit 测试与 `runtimes/web` `tsc` 检查）。
  - 增加 `EgoBone.Cli` / `EgoBone.Mcp` 的 NativeAOT 单文件裁剪发布验证与 `.ebone` 格式版本向后兼容黄金样本（Golden Fixtures）测试。

---

## 推荐执行顺序

1. **v0.2 精简先导**：先补齐 **表情差分数据结构 + 口型套件 + Multiply/Screen 动态染色**（让脸先能做出开心/委屈/震惊/闭眼/张嘴与光影情绪）。
2. **落地创作期热重载 +「一键表情包」与「一键动画」导出器**：先给 `EgoBone.Viewer` 加上 `FileSystemWatcher` 热重载，再利用现成 WebView2 GPU 离屏能力快速落地预设动作库（`.eanim`）、透明静态/动态表情包与 60fps 动画序列帧/视频一键导出。
3. **落地「一键换装（`EgoSkin` + `.eskin`）」与运行时热更新清单（`manifest.json` + Atomic Swap）**：让角色在同套骨架上无限换装，并支持 Web / Godot / 桌面端运行中增量热更服装、表情与动作补丁。
4. **同步补齐 GitHub Actions CI、3/4 侧脸 4×4 贝塞尔网格与多引擎实机 Demo**，持续夯实底层画质与工程稳定性。
