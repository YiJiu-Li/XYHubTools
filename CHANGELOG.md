# 更新日志

所有重要的项目更改都将记录在此文件中。

格式基于 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.0.0/)，
本项目遵循 [语义化版本](https://semver.org/lang/zh-CN/)。

## [2.13.0] - 2026-12-31

### 新增
- **XY 编辑器工具集全量升级 UI Toolkit（Unity 2022.3）**：
  - `XY_EditorHub`、`XY_ToolFloatWindow`、`XY_MarkdownViewerWindow`、`XYEditorWindowBase`、`GitPushWatcherNotifier` 与全部 20 个内置工具全面迁移为原生 UI Toolkit（`IXYUIToolkitTool` + `XYHubTheme.uss` + `XYUIToolkit.cs`）。
  - 统一原生 Unity 2022.3 Pro/Personal 中性灰与钢蓝配色体系（`#323232` / `#3A72B0`），引入 `Microsoft YaHei / SDFAA` 动态中文字体及跨场景材质/图集防销毁保护（`PinFontAssetResources`）。
  - 顶部菜单收敛为唯一入口 `XY Tools/编辑器工具集 &e`；左侧导航收敛为 5 个有序分组（`AI 与服务` / `美术与资产` / `Rokid 专项` / `工程工具` / `关于`），统一图标对齐并优化搜索与折叠体验。
- **AI 美术工作台 v2（原生 Timeline 伴生编排台）**：
  - 整合原美术工作台能力至 `Editor/Apps/ArtWorkbench/`（受 `com.unity.timeline` 版本宏守卫），新增 4 个纯 C# 极速伴生服务并全面直连 Unity 原生 Timeline 窗口与 Scene/Game 视图：
    - **流程图拆段与规范模板（`FlowchartTemplateService`）**：支持表格粘贴与可选 1 次 AI 识图拆段，一键生成带 4 轨组 `.playable` 与规范层级骨架的模板预制体。
    - **FBX 动画批量切分与提取（`FbxClipSplitterService`）**：支持按帧/按秒粘贴切分表，单次重导写入 `ModelImporter.clipAnimations` 并批量提取独立 `.anim`。
    - **NPC 相机占屏标定与材质/UI 批处理（`NpcCameraFramingService`、`MaterialStudioService`、`UiBuilderService`）**：基于 8 顶点包围盒投影精确反算占屏高缩放/距离；支持整模型一键批量克隆独立材质、动态枚举全部 Shader Graph 属性，以及自动匹配工程中文字体的 TMP UI 快捷模板。
    - **原生 Timeline 伴生副驾（`NativeTimelineCopilotService`）**：反射实时联动 `UnityEditor.Timeline.TimelineEditor`，支持 4 标准 `TrackGroup`、NPC 动作秒级排期表（自动定位子层级骨架根与同轨合并）、播放头后全局平移 `±X 秒`、按配音时长补齐、批量粒子 `ControlTrack`、智能 2D `AudioSource` 绑定与音量配比，以及 Timeline 一键体检与自动修复。
  - **AI 三通道与指定模型选择**：支持 `Codex CLI`、`WorkBuddy CLI` 与 `OpenAI 兼容 HTTP API` 三通道切换，均为 CLI 与 HTTP 通道提供常用模型下拉与自定义模型 ID 指定，优化 WorkBuddy 401 `/login` 引导提示与内置 4 步「使用指南」。
  - **MCP 桥接扩展（`unity_art_workbench`）**：新增 `ArtWorkbenchBridgeService`、`ArtWorkbenchBridgeRegistration` 与 `MCP~/test_art_workbench.py` 单元测试，支持外部 AI Agent 协同操作材质、UI、光照相机、素材目录与 Timeline。

### 修复
- **Git 推送监听按 Unity 工程彻底隔离**：`GitPushWatcherSettings` 全部 10 项 `EditorPrefs` 改为按规范化工程根路径的 SHA256 前缀隔离（`XYGitWatcher_P_<hash>_*`），修复多工程共享旧监听路径与已读状态串项目的问题；一次性旧配置迁移拒绝跨工程覆盖路径（含符号链接防护），切换仓库时递增 `s_repoRevision` 并清空旧快照与历史。
- **UI 组件与真实素材细节修复**：修复横向 `Row` 内 `Toggle` 标签宽度被压扁竖排的问题；修复 `VisionCapture` 带滚动 UV/粒子特效双视角缩略图重拍漂移问题；修复 `MaterialStudioService` 兼容 `[MainColor]` 与 `_MainColor` 属性识别；修复 `Matte.shader` 混合换行。

## [2.12.0] - 2026-12-28

### 变更
- **FFmpeg 按需下载（包体积减负）**：将 `FFmpeg~/`（约 234 MB 二进制文件）从仓库与 Git 历史中剥离，改为在「视频压缩」「贴图压缩」与「资产预算」面板按需从国内 CNB Release（GitHub Release 兜底）一键下载、校验 SHA256 并缓存至 `~/.xybridge/tools/ffmpeg/Windows/`，一次下载全工程共用；下载器改为纯主线程 `EditorApplication.update` 回调、25 秒空闲超时快速切源与备份回滚式目录替换，进度条以 10 Hz 节流刷新。
- **全工程 Prefab 体检与 Bridge 性能优化**：`AuditService` 跨点位依赖排查改为缓存非递归直接依赖的广度优先遍历，预编译体检正则；`ConsoleService` 改用定长环形数组消除 `List.RemoveAt(0)`；`EventBus.Poll` 改为 `Monitor.Wait/PulseAll` 唤醒并修复 `_sub` 锁外读取；`SnippetCompiler` 仅在语法校验像表达式时才回退表达式编译。
- **MCP 协议与工作流加固**：`xy_mcp_server.py` 支持 `initialize` 协商 `protocolVersion`（`2025-06-18` / `2025-03-26` / `2024-11-05`），常规协议帧 stderr 日志改为 `--verbose` / `XYBRIDGE_DEBUG` 开关；移除失效随包模板 `PBR_SGTemplate.asset`。

### 修复
- **Rokid 宏守卫检测**：C# (`AuditService`) 与 Python (`xy_mcp_server.py`) 同步改用三值布尔求值，修复 `#if UNITY_ANDROID ... #else`、`#if !UNITY_ANDROID` 与 `UNITY_ANDROID || OTHER` 分支裸调漏报。
- **工程体检与资产预算面板**：`XYAuditRuleEvaluator` 改为两遍扫描 `.asmdef` 消除按字母序误报；修复 `AssetBudgetPanel` 视频批处理结果被无参 `RunScan()` 覆盖及手动扫描叠加旧状态的问题。
- **测试与镜像工作流**：修复 `Agent~/tests` 受 `__pycache__/*.pyc` 干扰；修复 `mirror.yml` 打 Tag 触发时强推覆盖镜像 `main` 的隐患。

### 新增
- **Project 窗口右键快捷入口**：在 `Assets/` 任意目录或 Prefab 上右键新增 `XY Tools / 体检此目录或 Prefab (Rokid)` 与 `XY Tools / 扫描此目录超标资产`。
- **C# EditMode 回归测试 & CI / 发版工作流**：新增 `XYHubToolsRegressionTests`、`.github/workflows/ci.yml` 与加固后的 `.github/workflows/release.yml`（发版前校验版本号、`.meta` 完整性与全量 Python 单测，打包排除 `__pycache__`/`*.pyc` 并附带 `SHA256SUMS`）。

## [2.11.0] - 2026-12-25

### 采集与阅读
- MCP 2.6.0 和 Unity 智能体 1.8.0 支持按任务采集、只读合并请求、增量引用索引、预制体摘要与序列化变化、字符预算和续页。
- GameView 支持异步回读、三档分辨率、局部截图、活动 UI 编号与像素对比。支持编号素材总览和隔离静态模型预览。
- 修复非方形贴图预览变形、批量失败项丢失和资源搜索无法翻页。新版 Editor 才能使用上述原生功能。

### 新增
- Unity 智能体 1.7.0 与 MCP 2.5.0 增加工程检索、诊断、Roslyn 影响分析、重入比较、审核稿验收、复现、视觉检查和项目案例复测。poi 预设包含按变更选测的 unity_verify。
- **AI 交互效率与 Bridge 性能优化**：
  - **Roslyn 后台预热与片段缓存**：Bridge 启动及域重载后自动在后台预热程序集元数据，`SnippetCompiler` 按源码与编译符号指纹 LRU 缓存（64 条）已编译片段，减少冷启动与重复执行耗时。
  - **一站式编辑器快照（`unity_editor_snapshot`）**：单次调用返回工程/场景/PlayMode/编译状态、Roslyn 就绪、选中对象及组件、根节点、去重错误摘要与结构化编译错误。
  - **Console 过滤、刷屏折叠与编译错误**：`unity_get_console_logs` 支持 `levels`、`search`、`deduplicate`、`stack_lines` 与 `CompilationPipeline` 结构化编译错误返回。
  - **场景树与组件精准过滤**：`unity_get_scene_graph` 支持 `root_path`、`name_filter`、`component_filter`、`active_only`；`unity_get_component` 支持 `properties` 白名单与 `prefab_overrides_only`。
  - **SemanticBatch 安全原语扩充**：`unity_set_property` / `unity_batch` 新增 `GameObject` 级语义操作（`activeSelf`、`tag`、`layer`、`addComponent`、`removeMissingScripts`）。
  - **MCP 工具档位选择**：`xy_mcp_server.py` 与 Bridge 面板支持切换「全量 / 点位精简 / 核心+场景 / Shader 专项」（`--groups=...`），按需缩减 Schema Token 开销。
- **体检器扩展（Prefab 与 Rokid 点位专项）**：`unity_audit_module` 与 `AuditService` 新增 `scope: "prefab"` 和 `scope: "rokid"`；新增 `Agent~/rules/rokid-poi/rules.json` 规则包（检查 Prefab 丢失脚本、业务脚本误挂、跨点位引用、悬空 GUID、直接调用 Rokid/UXR SDK 缺少 Android 宏保护，以及事件订阅与解绑宏不一致）。
- **工程与点位体检面板**：在 Hub **AI** 分类新增「工程与点位体检」，与 Python MCP 共用 `rules.json` 规则包，支持一键扫描 `scene / prefab / rokid / project`、点击「定位」跳转到对象或资产，以及勾选问题一键复制结构化 AI 修复上下文。
- **资产预算与批处理联动**：在 Hub **资源** 分类新增「资产预算与批处理」，可配置贴图、视频体积/分辨率上限与模型材质提取检查，扫描超标资源后一键派发贴图压缩、视频压缩与模型材质提取批处理；附带非阻断导入提醒（可在面板内开关）。
- **Rokid 点位工作台 & 模板一键导入**：在 Hub **Rokid** 分类新增「Rokid 点位工作台」，支持一键生成标准点位目录、不含业务脚本的预建交付 Prefab 与受控会话入口脚本，并整合规范体检 + 资产预算交付自检与报告导出；「功能模板」源码页新增一键导入到目标 `Assets/` 目录及可选命名空间替换。

### 编辑器修复
- 文档查看器：`DocumentPath` 改为相对包根解析（同时兼容绝对路径、工程相对路径与包相对路径），修复多个工具 README 打开失败；Markdown 渲染改为预渲染行缓存（仅在内容或皮肤变化时重建），不再每帧重复解析与分配；标题与行内代码/粗体做富文本转义，避免 `<` 破坏排版；水平线识别修正；临时纹理在皮肤切换与窗口关闭时销毁。
- 工具面板重绘：新增可选接口 `IXYRepaintHostAware`，由 Hub 或浮动窗口注入 `Repaint` 委托，后台操作完成后面板能正常刷新；`XYEditorToolBase` / `XYEditorWindowBase` 捕获面板绘制异常并显示错误与重试按钮，不再每帧刷屏报错。
- 编辑器 Hub：工具发现改用 `TypeCache`（不再遍历全部程序集）；分类折叠状态持久化到 `EditorPrefs`；关闭时清理浮动窗口引用。
- Git 推送监听：后台线程不再直接调用 Unity API（改用标志位交由主线程处理）；检查与拉取互斥（`s_isFetching`），拉取异常被捕获并回到主线程收尾；历史记录支持展开全部。
- GPU 噪声：计算核初始化幂等（切换 ComputeShader 时重置）；运行时渲染复用 RenderTexture（新增 `GenerateNoiseInto`）；面板复用单个生成器实例并释放内置预设资源；历史记录补全全部参数；随机种子写入 Undo；保存路径校验规范化；批量保存异常时恢复种子并清理进度条。
- 资源 GUID 重生成：进度条用 try/finally 清理；扫描时跳过二进制文件（避免按文本读取损坏）；依赖获取异常容错；选中信息按 GUID 缓存，不再每帧查询资源数据库。
- Shader Library：健康检查、登录、注销、刷新文件列表、加载元数据与分组下载全部改为后台线程 + 主线程队列，不再冻结编辑器；下载日志上限 500 条；HTTP 响应读取限制 256MB；JSON 字符串支持 `\uXXXX` 转义；错误响应对象正确释放。
- 资源复制（CopyApp）：移除 `SynchronizationContext`，改为主线程队列并合并进度刷新；仅实际写入文件时才调用 `AssetDatabase.Refresh()`；包列表 30 秒缓存。
- 贴图 / 视频压缩：外部引擎可用性检查改为 2 秒缓存，不再每次重绘都访问磁盘；贴图对比窗口 FFmpeg 转换超时真正生效（修复 `ReadToEnd` 阻塞导致超时失效）。
- 模型材质导入：模板保存目录记忆到 `EditorPrefs`，不再硬编码工程路径。
- 视频压缩自测：单个用例失败不再中断后续用例，并输出失败汇总。
- Pipeline 命令浏览器：过滤与选中结果缓存；刷新后的重绘延迟到下一帧。
- 功能模板：源码按需加载（懒读取），避免初始化时读入全部文件。

## [2.10.0] - 2026-12-21

### 新增
- 点位上下文提供 `asyncRisks`，提示等待后的全局资源赋值、组件访问、挂载和退出清理。Agent 增加共享资源会话模板和受控重入回归。
- 大型 Prefab 支持分页、子树、组件筛选和结构差异。同名节点返回可选的 `indexPath`，`prefabOnly` 可跳过静态工程扫描。
- 支持编号后缀候选、C# 字符串常量和自定义 Loader 参数位置。`LoadVideo` 默认检查第三个参数。
- Play Mode 可选观察 PoiMgr、Unity 音视频和 AVPro 事件。业务异步请求和实际写入仍需显式接入。包内提供三组可独立运行的 C# 回归入口。

### 变更
- 工程体检按变更复用索引，可选跨进程持久化。默认仅使用内存，显式传 `indexPersistence=readWrite` 才会更新工程 Library 下的索引。
- `reviewReferences=true` 可逐页复核未解析位置，按 GUID 去重、按来源分组，区分当前绑定、疑似残留、可选依赖及未确认风险。
- 安装状态区分工程脚本、共享安装和运行进程。正确匹配的工程独立模式将共享副本差异降为信息提示。请配套使用 Python MCP 2.4.0、Editor Bridge 2.2.0 和 XY Unity Agent 1.6.0。

## [2.9.0] - 2026-12-21

### 新增
- `unity_module_context` 按模块、Ident 或点位码定位入口、动态挂载、Prefab 节点、资源依赖与反向影响。多候选时列出歧义。
- `unity_trace` 在 Editor 中读取显式接入的生命周期和异步事件，区分旧请求返回与越界写入，支持独立游标和缺口提示。
- `unity_verify` 关联变更指纹与编译状态，在专用测试工程中可选运行四个 EditMode 用例。随包提供六个可检索回归案例。

### 变更
- 升级时请同时更新 Editor 包和 Python MCP 服务，重启服务。TCP 会核对工程、进程和会话身份，旧端缺少必要字段时拒绝连接。
- `unity_batch` 的默认预检只检查结构。批量写入先用 `mode=semantic` 生成只读计划，再用 `mode=execute` 和一次性 `planId` 提交。旧 `dry_run=false` 只保留只读操作。
- 单步和批量属性写入仅支持可唯一定位的编辑态场景对象。资源须提供准确路径或稳定标识，清空必须显式传 `null`。

### 修复
- 绑定后禁止跨工程回退。长请求按总截止时间等待，结果未知时不自动重放。
- 工程体检支持指定模块、优先依赖、分段续扫及范围说明，结合编译图与锁定包区分未知引用和已确认损坏。
- MCP 单行响应上限为 64 MiB，缓存工具索引和工具清单。

## [2.8.1] - 2026-12-17

### 修复
- MCP Bridge：`unity_set_property` 支持省略组件类型前缀（如 `Cube|m_LocalScale.x|2` 直接命中 Transform）；首段不是已知组件类型时回退为字段路径查找。
- MCP Bridge：`get_console_logs` / `clear_console` / `subscribe` 的日志与事件挂载改为加锁并切到主线程执行，避免 socket 线程重复订阅；编译完成事件改用编译状态给出成功/失败摘要。
- MCP Bridge：`.vscode/mcp.json` 改为合并写入（支持 JSONC 注释）：保留用户其它 MCP server 与顶层字段，只替换 `xybridge*` 条目；解析失败时保留原文件仅告警。
- MCP Bridge：服务端改为流式分块读行，累计超过单行上限（16MB）立即断开，不再整行读入内存；连接写锁在异常时也会释放。
- MCP Bridge：`unity_get_scene_graph` 增加 2000 对象上限并返回 `truncated` 标记；读取场景对象 tag 时对无效 tag 容错。
- MCP Bridge：截图失败时不再泄漏临时 RenderTexture / 贴图，错误信息正确转义；自检面板运行标志异常时也能复位。
- MCP Bridge：修复 `ShaderGraphService.LoadForWrite` 补全 `.shadergraph` 后缀的处理顺序。
- GitPushWatcher：分支解析与推送检测（git 进程调用）全部移到后台线程，不再在主线程同步阻塞；git 进程超时后的读取线程回收更安全。
- GitPushWatcher：通知面板对作者、分支、提交信息等来源字符串做富文本转义，避免特殊字符破坏排版。
- GPU 噪声：域变形 / 噪声混合 / 渐变映射改为双 RenderTexture 交替读写，修复同一张 RT 同时作为输入与输出的问题。
- 资源 GUID 重生成：`StartAssetEditing` 用 try/finally 保证 `StopAssetEditing` 一定执行；校验改为所有选中 GUID 均有效才算有效。
- 材质动画：`BuildClip` 显式传入「出现/消失」标记，不再依赖动画名是否包含拼音 `chuxian`。
- 模型材质导入：未找到贴图的警告改为每个材质汇总一条；备用贴图匹配增加名称分隔边界，避免前缀相同导致误配。
- Pipeline 自升级：版本比较将缺少 `-xy.N` 补丁号的版本视为补丁 0（如 `1.2.3` → `1.2.3-xy.5` 判定为升级）。
- 贴图压缩：对比窗口支持 BMP / TIFF（经内置 FFmpeg 转临时 PNG 后显示）；输入校验移入后台线程；取消任务不再弹出失败对话框；修正备份目录提示文案。
- 资源复制（CopyApp）：目标已存在同名资源被跳过时，新副本中对它的引用改指向目标已有资源；注册表包（PackageCache）依赖可正确解析；GUID 替换使用严格 UTF-8 解码，非 UTF-8 文本跳过并警告。
- Shader Library：下载路径拒绝 `..` 与绝对路径越界；HTTP 请求补充读写超时。
- 视频压缩：压缩结果未变小时给出提示；Git 推送监听命令行参数转义按 Windows argv 规则处理；Profiler 清空改用 `ProfilerDriver.ClearAllFrames()`。

## [2.8.0] - 2026-12-16

### 修复
- 修复资源复制工具副本仍引用旧资源的问题：
  - 目录模式新增 **包含外部依赖**（默认开启），复制被引用的文件夹外资源并重映射 GUID，副本成为独立的新资源；新增 **包含 Packages 依赖** 选项。
  - GUID 重映射范围收紧为**本次复制出的文件**：不再扫描整个目标目录（避免改写目标中已有资源的 GUID 及其引用），也不再从目标目录全部 `.meta` 生成映射表。
  - 修正二进制判定：不再把含非 ASCII 字节的 UTF-8 文本（中文注释等）误判为二进制而跳过 GUID 替换；改为按 NUL 字节与控制字符比例判断。
  - 新增 **覆盖目标已存在的文件** 开关（默认关闭）：目标已存在同名文件时跳过，避免覆盖并更换 GUID 导致原有引用失效。
  - 相对路径按项目根目录解析；校验源/目标不能相同或互相包含；单文件模式拒绝选择文件夹；日志与后台线程更新改为回到主线程执行。

## [2.7.0] - 2026-12-16

### 新增
- 贴图压缩工具支持 **TGA / TIFF / BMP** 贴图（Unity 常用源格式），复用包内已有的 Windows FFmpeg：
  - TGA：无损用 RLE 压缩并完整解码逐像素校验；有损转为 8 位调色板（高质量/平衡 256 色、小体积 128 色）。
  - TIFF：无损用 Deflate 压缩并用 framemd5 校验像素一致；有损转为 8 位调色板。
  - BMP：无无损压缩格式（无损模式保留原件并提示）；有损转为 8 位调色板。
- 含透明通道的 TGA / TIFF 有损会自动回退无损；32 位 BMP 有损无法调色板量化，保留原件并提示。
- 支持格式扩展为 `.png`、`.jpg`、`.jpeg`、`.tga`、`.tif`、`.tiff`、`.bmp`；PSD、EXR 等其他格式仍跳过并提示。
- 面板按当前列表分别统计各格式数量，引擎就绪判断按实际所需引擎校验（PNG/JPG/TGA/TIFF/BMP）。
- 自测扩展到 19 项，新增 TGA / TIFF / BMP 压缩服务用例（无损像素一致、有损调色板、透明回退、BMP 保留原件）。

### 修复
- 修正 BMP 文件头解析：读取 DIB 剩余字段时覆盖了前部数据导致宽高读成 0、有效 BMP 被误判为无效。

## [2.6.0] - 2026-12-15

### 新增
- 新增贴图压缩工具：选择项目内的 PNG / JPG 贴图（支持多选或选择文件夹），用内置开源工具压缩源贴图；默认输出到各自源目录的 `Compressed/`，保留 `.meta` 与 GUID，支持批量、进度显示、取消、输出防覆盖、覆盖已有输出或覆盖源文件。
- 内置 Windows 引擎：**oxipng 10.2.1**（MIT，PNG 无损优化，像素不变）、**pngquant 2.17.0**（GPLv3，PNG 有损颜色量化，最多 256 色）与 **jpegoptim 1.5.7 / MozJPEG**（GPLv3，JPG 无损优化或按质量上限重新编码）；PNG 有损量化未变小或质量不达标时自动回退无损结果。
- 安全保证：压缩结果先在临时目录校验结构（PNG 签名/IHDR/IDAT/IEND/CRC、JPG SOI/SOF）并确认严格变小后才写入；未变小时不写文件并显示「保留原件」；覆盖已有输出只允许固定 `.compressed` 路径；覆盖源文件前可选择是否备份原件（默认开启，默认备份到工程根目录 `TextureBackups/`，可自定义目录，禁止放在 `Assets/` 内）；替换使用原子替换与回滚副本，占用/权限/磁盘失败时提示原文件未被修改。
- 结果列表新增「对比」窗口（滑动分割 / 并排查看原图与结果）；选中疑似已压缩输出时给出重复有损压缩提示。
- 后台任务与 Unity 主线程更新分离，进度通过线程安全快照在 `EditorApplication.update` 中刷新；切换工具或取消后丢弃迟到的进度与结果。
- 提供 16 项编辑器自测（`Framework.XYEditor.TextureCompressor.TextureCompressorSelfTest.Run`），覆盖路径防覆盖、命令行参数、内置工具、PNG 无损/有损/回退、JPG 无损/有损、未减小保留原件、覆盖边界、损坏输入、目标占用回滚、透明像素、备份选项与目录、覆盖输出与源文件、批量与取消清理。

### 说明
- 支持 PNG、JPG、JPEG；TGA、PSD、BMP 等其他格式会被跳过并在状态栏提示。
- 工具只压缩源贴图文件本身，不缩放贴图、不修改 TextureImporter 导入设置（最大尺寸、压缩格式、Crunch、Mipmap 等）。

## [2.5.0] - 2026-12-07

- Rokid 功能模板提供 7 套可复制源码与接入说明，涵盖手部位姿、挥手、缩放、空间按钮、掌心接取、抛掷与双手射击。
- 双手射击和手势抛掷可从模板页打开同一演示场景，在编辑器中切换体验。
- 点位策划助手先生成可离线编辑的 HTML 流程审核稿和摘要，支持改文字、拖动卡片、调整连线、另存副本。明确批准当前版本后才实施。
- 项目内置 xy-unity-agent 更新至 1.4.0；已安装旧版的工程可在 XY Hub 的智能体安装入口更新。

## [2.4.0] - 2026-12-02

- 新增运行时点位保留：在 Transform 检查器中多选、分批记录本地位置，可选旋转和缩放。停止运行后按对象回写，Prefab 实例保留覆盖值，整批支持撤销。运行时创建或无法匹配的对象可手动指定目标。
- 修正 Global 模式下跨父节点粘贴位置和旋转。
- 新增 Rokid 分类：Game 窗口眼镜视野与安全区预览、节点路径与点位调整、点位策划助手。支持右键批量导出节点路径和点位上下文，以及按任务、策划、优先资源路径和工程快照生成 AI 输入。
- 移除 Tools 菜单下的 Pipeline 入口，保留 Bridge 面板的检查与重试。

## [2.3.0] - 2026-12-02

### 新增
- 新增视频压缩工具：选择项目内的 VideoClip，按 H.264/H.265、分辨率、帧率、CRF 质量与音频编码/采样率/码率/声道输出 MP4；默认 H.264 / 720p / 24 fps / CRF 23，音频 AAC / 22050 Hz / 64 kbps / 立体声。
- 随附 Windows FFmpeg 9.1 共享构建（GPLv3），支持多选批量、逐个执行、进度显示、取消、输出防覆盖、覆盖已有输出或覆盖源文件，并提供 8 项编辑器自测。
- 当前使用 CPU 编码器 libx264 / libx265，不探测硬件编码；只处理首条视频流和首条音频流。

## [2.2.1] - 2026-11-23

### 修复
- 修复更新 XY Hub Tools 后，项目中由 XY 管理的 `0.8.0-xy.*` Pipeline 仍被无条件保留的问题；现在仅对 `file:XYBridge~/pipeline-*.tgz` 的旧版本自动升级到当前分发版。
- 官方 UPM 包、自定义本地包和嵌入式 Pipeline 继续保持不自动覆盖，并保留升级前 manifest、lock file 与回退状态。
- 修正文档中仍把当前兼容包写成 `0.8.0-xy.2` 的过期说明。

## [2.2.0] - 2026-11-23

### 新增
- XY 随附 Pipeline 升级到官方 `1.0.1` 的 Unity 2022.3 兼容分发版 `1.0.1-xy.1`，保留官方包结构、许可证和版本来源；补充发行包重建、HTTP 协议与独立验收检查。
- Shader 库升级为通用资源库：切换 `/api/assets/*`，支持任意文本与二进制资源按原始字节下载，默认保留目录结构并写入 `Assets/ResourceLibrary`。
- 资源下载在首次导入前为每个目标路径确定本地 GUID，保留 `.meta` 导入设置，并修正资源内容及 `.meta` 内部引用。
- `xy-unity-agent` 增加 Rokid 点位资源隔离、运行时脚本挂载、Prefab 预建节点、AR 相机展示、UXR 手势参考与 Android 宏约束；`xy-unity-shader` 增加点位到渲染专项的交接边界。

### 调整
- 智能体技能保留 Unity/Rokid 与 Shader/VFX 两项；移除未使用的桌面 Agent 专项。
- 移除 `XY Tools/AI/XY Unity 智能体` 独立窗口菜单，只保留 XY 编辑器 Hub 内的 AI 分类入口。
- CodeGraph 不可用、索引过期或结果不足时立即回退源码搜索；简单材质问题不再强制执行完整平台与性能盘点。

### 修复
- 修复资源库把二进制文件按 UTF-8 文本写入导致资源损坏的问题。
- 修复服务器不同目录存在重复 GUID 时，引用被单值字典覆盖并关联到错误路径的问题；现在按来源目录选择候选并生成独立本地 GUID。
- 修复目标 `.meta` 的 GUID 已属于项目其他路径时仍继续复用的问题。
- Rokid 手势真机订阅、轮询和骨骼读取明确使用 Android 条件编译；非 Android Player 安全降级，不再由裸 `#else` 误入真机路径。

### 验证
- MCP/Pipeline Python 自动测试 71 项、智能体分发测试 6 项通过。
- Pipeline `1.0.1-xy.1` 在线验收通过：命令分类、分页发现、完整 Schema、结构化执行、错误传播和后台任务结果。
- Unity 2022.3.53f1 编译完成；资源库、智能体安装状态与重复 GUID 路径映射已读回验证。

## [2.1.0] - 2026-10-23

### 新增
- 新增只读体检器 `unity_audit_module`：**Unity 只负责采集场景事实，判断由 Python 侧按 JSON 规则包求值**。加规则只改 `Agent~/rules/<pack>/rules.json`，不需要重编译 Unity 程序集。
- 两个作用域，代价不同：
  - `scope=scene` —— 当前场景的对象树与组件，**需要 Unity 开着**（运行时状态只能问编辑器）。
  - `scope=project` —— 工程资产事实，**直接读文件，不需要 Unity**（CI 里也能跑）。支持 `projectPath` 指定工程，不填则用当前绑定的 Unity 工程。
- 新增 `Agent~/rules/unity-core/rules.json`，内置四条规则：
  - `unity.missing-script` — 对象引用了已丢失的脚本（scene）
  - `unity.duplicate-guid` — 两个资源共用同一个 GUID（Unity 自己不会报，只会静默认其中一个）
  - `unity.asmdef-broken-ref` — asmdef 引用了不存在的程序集
  - `unity.dangling-reference` — 资产引用了工程里已不存在的资源（**Unity 不报错，只在检视面板显示 None，设置静默回退默认值**）
- 条件算子：`equals / notEquals / gt / gte / lt / lte / in / exists`，条件之间是 AND；事实用点路径取值，数组可用下标（`duplicateGuids.0.guid`），与 `unity_batch` 的 `expect.path` 同一套写法。
- 支持 `rulePack` / `rulePackPath` / `ruleIds` / `maxObjects` / `maxFindings` 过滤，命中过多会截断并给出告警。
- 安装脚本时一并把 `Agent~/rules` 复制到 `~/.xybridge/rules`，project 体检才能脱离 Unity 找到规则包。

### 设计约束（写进代码注释，别改）
- 事实采集层**只记录看到什么，不判断对错**：不写 severity、不拼错误文案，判断全在规则包里。
- 失败不返回半份数据：不支持的 scope 直接抛错，避免被误读成「工程很干净」。
- 同名规则包只求值一次：显式 `rulePackPath` 覆盖安装目录里的同名包，否则命中会重复。
- 作用域不匹配的规则**静默跳过**（跑 scene 体检时 project 规则本就不适用）；只有调用方用 `ruleIds` 显式点名时才提示，避免每次体检都刷告警。
- 悬空引用扫描跳过 Unity 内置 GUID（前 16 位全 0，如 `0000000000000000f000000000000000`），否则全是误报。
- 扫描有 64MB 字节上限，超了给告警而不是悄悄少扫。

### 修复
- `PackageInfo.FindForPackageName` 是 Unity 2022.2 才加的 API，2021.3 上没有，导致整包在 2021.3 下编译失败（`CS0117`）。全部 6 处调用改为两个版本都支持的写法：找自己所在的包用 `FindForAssembly`，按包名找别的包用 `GetAllRegisteredPackages` 遍历。涉及 `BridgeSetup`、`XYUnityAgentService`、`PipelineInstaller`。
- `PackageInfo` 在 `UnityEditor` 与 `UnityEditor.PackageManager` 下各有一个，直接写短名会 `CS0104` 撞名，改为全限定。

### 验证
- `MCP~` 单测从 50 项扩到 66 项：缺失脚本按对象命中、重复 GUID、悬空引用的文件/行号/字段名、内置 GUID 不误报、asmdef 断裂、project 规则只出一条不按对象重复、同名规则包去重、工程路径缺失/非 Unity 目录的报错、未知算子报错、随包规则包格式校验。
- Unity 2022.3.53f1 编译干净；scene 作用域实机返回 SampleScene 2 个对象。
- **在真实工程上跑出两个真问题**（P3 验收）：
  - `E:\UnityProject\2024\WB\HZCity`：两个场景的 `m_LightingSettings` 都指向已删除的 Lighting Settings 资产（GUID `93345c4d…`），Unity 里显示 None，之前调的光照参数静默丢失。
  - `XY_Editor` 自身：`ModelMaterialImporter/PBR_SGTemplate.asset` 的 `targetShader` 指向不存在的 ShaderGraph（`bb809bfb…`），`ModelMaterialImporter.cs:134` 遇到 null 直接 `LogError` 返回 —— 用 PBR_SG 模板导材质会直接失败。

## [2.0.0] - 2026-10-23

### 变更（不兼容）
- Bridge 传输层由 Windows Named Pipe 改为本机 TCP：监听 `127.0.0.1` 上由系统分配的端口，Windows / macOS / Linux 使用同一套代码。`PipeServer` 移除，新增 `BridgeServer`；消息信封格式不变，`PipeEnvelope` 更名为 `BridgeEnvelope` 并新增 `token` 字段。
- 实例发现改为 `~/.xybridge/instances/xy-<工程指纹>-<pid>.json`，内容含 host/port/token/工程路径/PID/版本。文件存在不再等于实例存活，**能否建立 TCP 连接**才是判据，崩溃残留文件自动失效并定期清理。
- 一次性令牌每次 Editor 启动或域重载重新生成，服务端逐条校验；令牌不匹配在握手阶段即返回明确错误，不再让每个工具调用各自失败。
- 首次推送的 `unity_connected` 不含令牌与工程路径（此时尚未认证），相关字段改由必带令牌的 `ping` / `status` 返回。

### 移除
- 不再依赖 pywin32：`MCP~` 脚本只用 Python 标准库（socket / threading / json），安装时无需 `pip install`。
- 服务端 accept 循环不再串行等待连接处理结束，`unity_list_projects` 的探测连接不会阻塞主连接；命令执行仍由 `ExecuteCodeLock` 串行化。

### 修复
- `xy_mcp_server.py` 启动时残留调用已删除的 `resolve_pipe()` / `list_live_pipes()`，导致进程启动即 `NameError`；改为 `resolve_target()` / `list_instances()`。
- 域重载后第一次调用必定失败（客户端仍握着旧端口）：客户端每次调用前比对实例文件 mtime，变了就先断开重连。实测重载后首次 `ping` 0.0s 成功。
- `unity_execute_code` 的超时从 30s 放宽到 120s：冷启动要初始化 Roslyn（245 个引用），超时会被误报成「执行结果未知」。
- 安装配置时按平台解析 Python 命令名（Windows `python`，macOS / Linux `python3`），并真实执行一次确认是 Python 3，避免 Microsoft Store 占位程序或 Python 2 被写进配置；可用 `XYBRIDGE_PYTHON` 覆盖。
- 脚本安装的原子替换（`File.Replace`）在 Mono / Unix 上支持不一致且原先没有兜底，现改为失败时退回「备份 + 覆盖」，避免 macOS / Linux 上点安装直接失败。
- 实例文件写入原先只捕获 `IOException`，现覆盖权限与「不支持」类异常：否则写失败会被静默当成「没有实例」，表现为 Unity 开着但 MCP 报未发现。

### 验证
- `MCP~` 可靠性测试重写为真实 TCP 回环 + 假 Unity 服务端，23 项通过：实例发现、握手绑定工程、令牌拒绝、断开与超时后不重放、连接复用、stdio 错误透传、批量预检与断言。
- Windows 上 Unity 2022.3.53f1 编译通过；macOS / Linux 需在对应机器上按 `MCP~/RELIABILITY.md` 的清单验收。

## [1.8.0] - 2026-10-22

### 新增
- 新增 Shader Graph、物理查询、Profiler、资源预览和 Frame Debugger 五个 MCP 工具，并接入 Unity 主线程服务。
- 新增 `unity_batch`：整批参数预检、顺序执行、读回断言和首错停止；默认 dry-run，不承诺自动回滚。
- 内置工程级智能体技能包：Unity/Rokid 开发、Shader/VFX、Rust/Tauri/Vue 桌面 Agent 开发。按任务匹配，复用现有 Codex 与 XY MCP。
- Unity 智能体面板提供技能安装、更新与状态；日常直接在 Codex 描述需求，手动任务交接收进可选高级设置。
- 新增请求统计、专项工具自检、只读工程盘点脚本和可靠性/技能分发测试。

### 修复与可靠性
- MCP 统一传递服务 JSON 失败和管道失败，避免失败请求显示成功；参数与工具注册增加校验。
- 管道写入失败不再自动重放，避免执行状态未知时重复修改；stdio 统一使用 UTF-8。
- `unity_status` 报告运行版本、脚本路径与哈希、工具数量、安装一致性和重启需求。
- Bridge 安装器阻止低版本或工具数量减少的脚本覆盖，原子替换并保留 `.previous` 备份。
- 技能安装按文件清单校验，保护本地修改、未知文件和版本降级；更新时保留旧副本并隔离专项所有权。

### 验证与范围
- MCP/Pipeline 自动测试 40 项、技能分发/盘点测试 6 项通过；三个 Skill 格式校验通过。
- Unity 2022.3.53f1 脚本编译通过；实测场景/组件读取与断言，以及 URP 渐变 Shader Graph 创建、连线、导入和材质预览。
- 桌面 Agent 的四项隔离 Rust 状态测试通过，尚未覆盖完整 Tauri 应用、Rokid 真机或 VFX 性能。
- 技能仅分发提炼后的通用方法，不随包包含原始聊天记录；Timeline 专项继续暂缓。

## [1.7.0] - 2026-10-10

### 新增
- MCP Bridge 面板新增 Pipeline 命令浏览器：实时读取命令、搜索和分类筛选、功能与参数详情、复制名称和 Schema。
- `unity_pipeline_job` 开放官方后台任务查询/取消，任务句柄绑定工程和服务会话。
- 提供官方固定版本安装、随附版本升级和旧引用回退入口；升级前保存包引用及清单备份。
- 官方原包校验与独立兼容补丁重建流程，随附包更新为 `0.8.0-xy.2`；新增协议验收脚本。

### 调整
- 命令发现默认读取分类索引，支持 query/tag、精简列表、分页及单命令完整 Schema。
- Unity 6 首次安装选择固定版本官方包，Unity 2022.3 使用兼容包；已有安装不自动替换。

### 修复
- HTTP 工程绑定不再逐次依赖命名管道；绝对路径可直接绑定官方 Pipeline。
- 明确只读请求可重试、修改结果未知以及任务会话失效；保留不自动重放的行为。
- 编辑器退出时停止 XY 命名管道并取消自动启动，避免异步连接回调在 Mono 关闭时仍然运行。

## [1.6.0] - 2026-10-10

### 新增
- XY 随附 `0.8.0-xy.1` Pipeline UPM 安装包，缺少 Pipeline 的项目首次加载自动安装；保留已有安装。
- `unity_pipeline` 支持结构化参数，`unity_pipeline_commands` 查询实时命令 schema。
- Bridge 面板显示 Pipeline 安装状态并提供检查/重试入口。

### 调整
- `unity_cli` 保留命令字符串入口，改为直接调用 Pipeline HTTP，移除对 Unity CLI 可执行文件的依赖。
- 每次请求重新读取目标工程服务信息；超时不重放命令；Pipeline 失败透传 MCP `isError`。
- 随附 Pipeline 兼容基线为 Unity 2022.3，保留原始许可证及第三方声明。

### 修复
- 自检面板增加 Pipeline 分组及 4 项真实 HTTP 检查，异步执行避免阻塞主线程。
- 已有历史结果时仍显示新增的未运行用例。
- 修正包根目录 Git 安装地址，最低 Unity 版本统一为已验证的 2022.3。
- Bridge 支持并发管道连接、编译引用缓存及主线程预处理符号快照；修复 JSON 字符串转义。

## [1.5.0] - 2026-09-29

### 新增
- 🔗 **MCP Bridge 改为 Hub 模式 —— MCP 配置只写一次**
  - 原先管道名由 `xy_mcp_server.py` 所在目录推导，于是「一个工程 = 一份脚本 = 一条 MCP 配置」，
    每把一个插件导入新工程都要再写一条 `mcpServers`
  - 现在 server 枚举 `\\.\pipe\xybridge_unity_*` **自动发现所有存活的 Unity 实例**。
    目标解析优先级：`--project=<关键字>` / `XYBRIDGE_PROJECT` 环境变量
    → 脚本同目录推导（向后兼容旧的「一工程一脚本」用法）→ 唯一存活实例
    → 报错并列出候选（**多个实例时不会乱猜**）
  - 脚本安装到与工程无关的固定位置 `%USERPROFILE%\.xybridge\xy_mcp_server.py`
  - 安装时同时写入 Codex / VS Code / WorkBuddy 三处，均为**单条 `xybridge`**；
    旧版本按工程生成的 `xybridge_<工程名>` 条目会自动清理，配置不再随工程数量增长
- 🧩 新增 `unity_list_projects`：列出所有存活的 Unity（工程路径、PID、当前绑定）
- 🧩 新增 `unity_use_project`：多开 Unity 时切换目标，参数写工程名或路径片段即可
  - MCP 工具数 23 → 25

### 修复
- 🐛 **修复 `unity_ping` 恒返回 `PID: 0`**
  - Python 侧读的是 ping 响应里的 `processId`，而 `YZJBridge.Ok()` 未填该字段
    （真实 PID 只挂在 `unity_connected` 推送里，Python 收到后会丢弃）
- 🐛 `PipeEnvelope.processPath` 是「声明了但从未赋值」的死字段，改为语义正确的 `projectPath`，
  并在 `ping` / `status` 响应里填入 Unity 工程根目录 —— 多工程识别依赖它

### 变更
- 🔧 `BridgeSetup` 重写：server 名不再按工程生成（`xybridge_<工程名>` → 固定 `xybridge`）；
  Codex 配置改用脚本绝对路径并去掉 `cwd`，与工程彻底解耦
- 🔧 Bridge 状态面板新增「Hub 脚本」行，显示固定安装路径及是否已安装
- 🔧 WorkBuddy 的 `mcp.json` 合并交由 `python <script> --install-config` 完成
  （python 自带 `json` 模块，比在 C# 里手搓 JSON 合并可靠），且幂等

### 文档
- 📝 README 重写 MCP Bridge 配置章节，说明 Hub 模式与多工程切换

---

## [1.4.0] - 2026-09-29

### 新增
- 🧩 **MCP 工具补齐「组件写入」与「Prefab 读取」**
  - 新增 `unity_set_property`：修改 GameObject 组件属性，走 Undo，可 Ctrl+Z 撤销；
    属性路径支持友好名与序列化名（`Transform.localPosition` / `m_LocalScale.x`），
    支持 bool / int / float / string / enum / Vector2 / Vector3 / Color / ObjectReference
  - 新增 `unity_get_prefab_structure`：读取 Prefab 的子物体层级与每个物体的组件列表
  - 这两项后端（`ComponentService`）早已实现，但一直未接入路由；本次接线到
    `MessageDispatcher` 的 `set_property` / `get_prefab_structure`，MCP 工具数 21 → 23

### 优化
- ⚡ **MCP Bridge Python 侧复用长连接**，不再每次工具调用后断开重连
  （原先每次调用都要重新 `WaitNamedPipe` + 暖场 ping，最多多等 5 秒）
- 🔧 读管道超时时主动关闭句柄，避免残留读线程与后续读争抢同一条管道
- 🎨 **MCP Bridge 状态面板按框架规范重写 UI**
  - 改用 `GUILayout.BeginArea(rect)` + `EditorGUILayout.*` 自动布局，不再手算 Rect 高度、
    不再维护 `_contentHeight` 滚动高度；窗口缩放 / 面板变窄时自适应
  - 新增 `BridgeStyles` 样式缓存（对齐 `XY_HubStyles` 模式）：集中管理、延迟初始化、
    皮肤切换自动重建，消除 OnGUI 热路径里每帧 `new GUIStyle` / `new Texture2D`
  - 颜色改为皮肤感知（light / dark 双套），修复浅色皮肤下深色硬编码文字不可读的问题
  - 状态卡片、胶囊筛选、结果行、日志区统一为框架风格；分组标签按 core/assets/scene/events 着色

### 修复
- 🐛 **统一 Bridge 各服务的 JSON 字符串转义**，新增共享 `JsonEscape`
  - 修复 GameObject / 场景根节点名字含引号、反斜杠或换行时产出非法 JSON 的问题
  - `ComponentService`、`SceneService`、`MessageDispatcher` 的手工拼装统一走同一实现
- 🐛 **修复 Bridge 自检跑完后看不到结果**
  - 自检结果改为写入 `SessionState`，域重载（脚本重编译）后面板实例重建也能恢复显示
  - 每个用例跑完立即落盘，中途被打断也能保住已完成的部分；有历史结果时自动展开面板
  - 会触发重编译 / 资源刷新的用例标记为「破坏性」，默认「运行全部」跳过，
    需勾选「含破坏性用例」才执行
  - `unity_recompile_scripts` 自检不再真的调用 `RequestScriptCompilation`
    （那会把自检自己打断），改为验证编译服务与引用收集可用
  - `unity_set_property` 自检改用临时 GameObject 并测完销毁，不再改动用户场景里的对象

### 文档
- 📝 `MessageDispatcher` 头部注释由「11 种消息类型」更正为实际数量（25）
- 📝 Bridge 自检由 21 个 case 扩充到 23 个，状态面板文案同步

---

## [1.3.0] - 2026-06-29

### 新增
- 🔔 **Git 推送通知显示 commit 详情**
  - 通知窗口展示每条新 commit 的短 hash、提交时间、作者、邮箱以及完整标题（可换行/滚动）
  - 窗口高度按 commit 数量自动伸缩，最多展示 20 条
  - 顶部多出"作者"行，一眼看到这次推送的发起人
- 📁 **仓库路径一键设置**
  - 设置面板「仓库路径」行新增「当前项目」按钮，一键填入 `Application.dataPath` 的上一级目录

### 优化
- 通知窗口宽度 360 → 380，最小高度 280，长 commit 列表可滚动浏览
- commit 解析用 `git log --pretty=format:"%H\x00%an\x00%ae\x00%aI\x00%s"` 一次拿到所有元数据

---

## [1.2.9] - 2026-06-18

### 变更
- 🔧 MCP Bridge 恢复生成 VS Code 项目级 MCP 配置，改用 stdio，不再依赖 SSE 服务
- 🔧 Codex 配置写入改为先清理当前项目 server 的所有旧残留块，再写入干净配置

---

## [1.2.8] - 2026-06-18

### 修复
- 🐛 修复 MCP Bridge 重复点击「安装/更新配置」时，可能在 Codex `config.toml` 中留下重复 `.env` 子表，导致 Codex 报 `duplicate key` 的问题

---

## [1.2.7] - 2026-06-18

### 修复
- 🐛 修复 Git 推送通知可能在未被用户看到时就被标记为已读的问题
- 🔧 Git 推送通知默认不再自动消失，只有点击「知道了」才确认当前远端提交
- 🔧 同一个未确认推送会复用通知窗口，避免重复弹出多个小窗

---

## [1.2.6] - 2026-06-18

### 变更
- 🔧 MCP Bridge 移除 VS Code SSE 服务管理入口，收敛为 Unity Named Pipe + Codex stdio 配置
- 🔧 安装/更新配置不再生成 `.vscode/mcp.json`
- 🗑️ 删除不再使用的 `MCP~/mcp.template.json`

---

## [1.2.5] - 2026-06-18

### 修复
- 🐛 修复 Git 推送监听在未打开 XY 编辑器工具集窗口时不会弹出通知小窗的问题
- 🔧 Git 推送通知现在由后台监听服务直接触发，工具面板只负责显示状态和历史，避免重复弹窗

---

## [1.2.4] - 2026-06-18

### 新增
- 🔔 **Git 推送监听**（新工具）
  - 后台轮询 + FileSystemWatcher 双通道监听 `.git/refs/` 变化
  - 可拖动的非模态通知小窗，不阻塞开发
  - 自动执行 `git fetch` 并比对远端 refs，只提醒远端是否有新推送
  - 可配置轮询间隔（10-3600 秒）、远程名、追踪分支、通知方式、自动消失时间
  - 推送历史记录（最近 50 条），支持逐条重新显示通知
  - 全部设置通过 EditorPrefs 持久化

---

## [1.2.3] - 2026-06-17

### 修复
- 🐛 Codex MCP 配置自动写入 `PYTHONIOENCODING=utf-8` 和 `PYTHONUTF8=1`，避免 Windows 环境下中文输出编码异常

---

## [1.2.2] - 2026-06-17

### 修复
- 🐛 修复 `printJson` 对匿名对象、字典、数组等普通 C# 对象输出 `{}` 的问题
- 🐛 `unity_get_component` 支持 `Camera` 和 `UnityEngine.Camera` 等组件类型写法

---

## [1.2.1] - 2026-06-17

### 修复
- 🐛 当前 Unity 项目可自动写入独立 Codex MCP server，避免多个项目共用固定 cwd

---

## [1.2.0] - 2026-06-17

### 新增
- 🤖 **MCP Bridge**
  - 支持通过 Named Pipe 连接 Unity Editor
  - 支持 Codex stdio MCP 接入
  - 提供 Bridge 状态面板和工具自检面板

### 变更
- 🔧 工具入口统一收拢到 `XY Tools > 编辑器工具集`
- 🔧 右键资源菜单统一到 `Assets/XY Hub Tools`
- 📝 修正 Git URL 安装说明，支持 `?path=/Assets/XYHubTools`
- 📝 补充 MCP Bridge 的 Codex 配置说明
- 🔧 MCP Bridge 安装配置时自动为当前 Unity 项目写入 Codex MCP server

### 修复
- 🐛 修复 MCP ping 假成功的问题
- 🐛 优化 Codex stdio 下的 pipe 连接保持逻辑
- 🐛 修复部分中文显示和说明文案

---

## [1.0.0] - 2026-03-04

### 新增
- 🎬 **材质透明度动画创建器**
  - 支持透明度、轴向溶解、整体溶解三种动画类型
  - 可视化时间轴预览
  - 支持 MeshRenderer、SkinnedMeshRenderer、SpriteRenderer
  - 自动创建 AnimatorController
  - 自定义动画曲线和参数
  - 快速模板创建功能

- 🎨 **模型材质导入器**
  - 批量导入和管理模型材质
  - 自定义材质模板支持
  - 自动应用 Shader 配置
  - 批量材质替换功能

- 🌫️ **GPU 噪声生成器**
  - GPU 加速的实时噪声纹理生成
  - 支持多种噪声类型（Perlin、Simplex、Worley 等）
  - 可自定义噪声参数
  - 实时预览和导出功能

- 🔧 **Asset GUID 重生成器**
  - 安全地重新生成资源 GUID
  - 避免资源冲突
  - 批量处理资源

- 📋 **Copy App**
  - 快速复制和管理资源
  - 支持自定义复制规则
  - 批量操作支持

### 核心框架
- ✨ XY Editor Hub 工具中心系统
- 🔌 插件式工具架构
- 🎨 统一的编辑器 UI 风格
- 📝 Markdown 文档查看器
- 💾 工具状态持久化

### 文档
- 📖 完整的 README 文档
- 📋 详细的使用说明
- 🔖 MIT 开源协议

---

## 版本说明

### 版本号规则
- **主版本号**：重大架构变更或不兼容的 API 修改
- **次版本号**：向下兼容的功能性新增
- **修订号**：向下兼容的问题修正

### 图标说明
- ✨ 新增功能
- 🐛 Bug 修复
- 📝 文档更新
- 🎨 UI/UX 改进
- ⚡ 性能优化
- 🔧 配置/工具改进
- 🗑️ 移除功能
- 🔒 安全修复
