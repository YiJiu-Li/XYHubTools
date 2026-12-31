# XY Hub Tools

> Unity 编辑器工具集 + AI 操作层：本机 MCP Bridge、智能体技能与实用工具套件

[![Unity Version](https://img.shields.io/badge/Unity-2022.3%2B-blue)](https://unity.com/)
[![License](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![Python](https://img.shields.io/badge/Python-3.8%2B%20%C2%B7%20stdlib%20only-3776AB)](https://www.python.org/)

XY 自有代码使用 MIT；随附 Pipeline 及第三方组件遵循各自许可证，详见 [Pipeline 分发说明](Pipeline~/README.md)。

> **2.0 起 Bridge 走本机 TCP（`127.0.0.1` + 一次性令牌），Windows / macOS / Linux 同一套代码，
> 不再需要 pywin32。** 升级说明见 [CHANGELOG](CHANGELOG.md)。


## Bridge 2.12.0 使用说明

配套使用 XY Hub Tools 2.12.0、Python MCP 2.6.0、Editor TCP 2.2.0 和 XY Unity Agent 1.8.0。重连后用 `unity_status` 查看工程、脚本来源和运行进程。工程独立脚本已匹配时，无需为消除信息提示覆盖共享安装。旧端缺少会话字段时会被拒绝。单步或批量属性写入限于编辑态场景对象。Git 或 TGZ 安装如需运行专用测试，在测试工程 `Packages/manifest.json` 顶层 `testables` 数组中加入 `com.yzj.xyhubtools`，保留其他项。

同一工程身份贯穿 TCP 与 Pipeline；连接或域变化后旧计划失效，断线后结果未知不会自动重放。以下入口由同一个 `MCP~/xy_mcp_server.py` 提供，无新增 Python 模块依赖。

| 入口 / 分组 | 何时使用 |
|---|---|
| `unity_module_context` / scene | 按任务传 `focus`，支持预制体摘要、子树、属性及引用差异和字符预算。 |
| `unity_collect` / assets | 合并读取场景组件、预制体与素材预览。检查每项结果和失败序号。 |
| `unity_find_assets` / assets | 按目录筛选，使用 `nextCursor` 续读。 |
| `unity_asset_preview` / inspect | 等比缩略图、编号总览、隔离网格预览。 |
| `unity_screenshot_to_file` / scene | 分档抓取 GameView，支持对象裁剪、活动 UI 编号和像素差异。详见[按任务采集](Agent~/skills/xy-unity-agent/references/collection.md)。 |
| `unity_trace` / events | 读取显式业务探针和可选的组件观察。参考[媒体与会话接入](MCP~/Adapters/README.md)。 |
| `unity_verify` / scene | 按已绑定工程与源码指纹请求编译检查；仅获准的专用 Editor 可显式运行四个隔离用例。 |

`unity_batch` 默认仅检查结构。先用 `mode:semantic` 获取只读计划，核对目标与新旧值后才用 `mode:execute` 和一次性 `planId`。工程体检可用 `reviewReferences=true` 分批复核引用，默认索引只存内存。详见[工具与验证](Agent~/skills/xy-unity-agent/references/tools-verification.md)和[独立回归入口](MCP~/Regression/README.md)。

## ✨ 功能特性

### 🎞️ 视频压缩
- 选择项目内的 VideoClip，按可配置的视频/音频参数输出 MP4，默认 720p、24 fps、AAC
- 按需自动下载并校验 Windows FFmpeg（跨工程缓存共用），支持多选批量、进度显示、取消、覆盖已有输出或覆盖源文件
- 使用说明见 [视频压缩工具](Editor/Apps/VideoCompressor/README.md)

### 🖼️ 贴图压缩
- 选择项目内的 PNG / JPG / TGA / TIFF / BMP 贴图（支持多选或选择文件夹），用内置开源工具压缩源贴图，默认输出到各自源目录的 `Compressed/`
- 内置 Windows **oxipng 10.2.1**（MIT，PNG 无损）、**pngquant 2.17.0**（GPLv3，PNG 有损）、**jpegoptim 1.5.7**（GPLv3，JPG 无损优化 / 有损重编码，MozJPEG 库）与 **FFmpeg 9.1**（TGA RLE / TIFF Deflate 无损，TGA/TIFF/BMP 8 位调色板有损）
- 只有比原文件更小且结构有效才写入；覆盖已有输出仅限固定 `.compressed` 路径，覆盖源文件前可选备份原件（默认工程根目录 `TextureBackups/`）；支持原图/结果对比窗口、批量、进度、取消
- 使用说明见 [贴图压缩工具](Editor/Apps/TextureCompressor/README.md)

### 🎬 材质透明度动画创建器
- 支持 **透明度**、**轴向溶解**、**整体溶解** 三种动画类型
- 可视化时间轴预览
- 支持 MeshRenderer、SkinnedMeshRenderer、SpriteRenderer
- 自动创建 AnimatorController 和动画剪辑
- 自定义动画曲线和参数
- 快速模板创建

### 🎨 模型材质导入器
- 批量导入和管理模型材质
- 支持自定义材质模板
- 自动应用 Shader 配置
- 批量材质替换

### 🌫️ GPU 噪声生成器
- GPU 加速的实时噪声纹理生成
- 支持多种噪声类型（Perlin、Simplex、Worley 等）
- 可自定义噪声参数
- 实时预览和导出

### 🔧 Asset GUID 重生成器
- 安全地重新生成资源 GUID
- 避免资源冲突
- 批量处理资源

### 📋 Copy App
- 快速复制和管理资源
- 支持自定义复制规则
- 批量操作支持

### 🤖 MCP Bridge
- 通过 MCP 让 AI Agent 查询和操作 Unity Editor
- 提供 `unity_*` 工具：C# 代码执行、场景/组件读写、Prefab 结构、资源管理、Console、截图、事件订阅、多工程切换；实际清单和版本通过 MCP 查询
- `unity_cli` 直接通过 HTTP 调用 `com.unity.pipeline` 的 **160 个命令**（构建、测试、烘焙、动画、Project Settings、包管理等），
  两条通道互不影响
- 支持本机 TCP 本地桥接（`127.0.0.1` 随机端口 + 一次性令牌，跨平台）
- MCP 侧只用 Python 标准库，无需 `pip install` 任何依赖
- 支持 Codex stdio 连接
- 支持 VS Code stdio 连接

### 🔍 只读体检器（`unity_audit_module`）
- **Unity 只负责采集事实，判断交给 Python 侧按 JSON 规则包求值**：加规则只改 `Agent~/rules/<pack>/rules.json`，不重编译 Unity 程序集
- `scope: "scene"` 检查当前场景对象（需要 Unity 开着）；`scope: "project"` 检查工程资产（**直接读文件，不需要 Unity**，CI 也能跑）
- 内置 `unity-core` 四条规则：丢失的脚本引用、重复 GUID、asmdef 引用断裂、悬空引用
- 只读、不落盘、不改工程；不支持的 scope 直接报错，不会返回"半份干净结果"
- 自己加规则：

```json
{
  "id": "my.rule",
  "severity": "warning",
  "title": "一句话说清问题",
  "scope": "object",
  "when": [{ "fact": "missingScripts", "gt": 0 }],
  "evidence": ["path", "missingScripts"],
  "expected": "missingScripts == 0",
  "fixHint": "怎么修"
}
```

可用算子：`equals / notEquals / gt / gte / lt / lte / in / exists`，条件之间是 AND。

### XY Unity 智能体

- 在 XY 编辑器 Hub 的 **AI** 分类中使用。
- 内置点位开发、问题诊断、音视频、手势、资源检查和批量验证工作流。
- 随包提供 Shader/VFX 专项技能，按任务匹配，不自动换模型。
- 一键安装工程级 Codex Skill，生成带当前工程、场景和选中对象的任务指令。
- 复用现有 Codex 与 XY MCP；保留分析 / 修改范围，安装更新保护本地改动并备份旧版本。
- 见 [智能体使用说明](Agent~/README.md)；原始对话不会随插件分发。

### 🔔 Git 推送监听
- 检测远端分支是否有新推送
- 使用可拖动的非模态小窗提醒，不阻塞开发
- 只执行 `git fetch` 和 refs 比对，不自动 pull / merge / rebase
- 支持自定义仓库路径、远程名、追踪分支和轮询间隔

## 📦 安装

### 方法 1: 通过 Git URL 安装 (推荐)

1. 打开 Unity Package Manager (`Window > Package Manager`)
2. 点击左上角 `+` 按钮
3. 选择 `Add package from git URL...`
4. 输入:
   ```
   https://github.com/YiJiu-Li/XYHubTools.git
   ```

> **国内免代理自动镜像说明**：本仓库已内置 [`.github/workflows/mirror.yml`](.github/workflows/mirror.yml)。在 GitHub 仓库 `Settings > Secrets and variables > Actions` 配置 `MIRROR_REPO_URL`（如 CNB `https://cnb.cool/<组织或个人>/XYHubTools.git` 或 GitCode 地址）、`MIRROR_TOKEN`（及可选 `MIRROR_USER`，默认 `cnb`）后，每次推送 `main` 或 `v*` 标签都会自动同步到国内仓库，团队 `manifest.json` 可直接改用国内镜像地址免 VPN 安装。

### 方法 2: 通过 manifest.json 安装

在项目的 `Packages/manifest.json` 文件中，添加以下内容到 `dependencies` 部分：

```json
{
  "dependencies": {
    "com.yzj.xyhubtools": "https://github.com/YiJiu-Li/XYHubTools.git"
  }
}
```

### 方法 3: 指定版本安装

```json
"com.yzj.xyhubtools": "https://github.com/YiJiu-Li/XYHubTools.git#v2.13.0"
```

## 🚀 快速开始

### 打开工具面板

在 Unity 菜单栏选择 `XY Tools > 编辑器工具集`（Alt+E）打开唯一的工具集顶栏入口。在左侧选择工具；通过 Hub 右上角的独立窗口操作可将当前工具弹出，关闭浮窗后收回 Hub（包括 AI 美术工作台）。

项目资源和场景节点的右键入口统一位于 `Assets > XY Tools`、`GameObject > XY Tools`；创建模板与噪声资源位于 `Assets > Create > XY Tools`。

### 使用材质透明度动画创建器

1. 在工具中心选择 **材质透明度动画创建器**
2. 在场景中选择带有 Renderer 组件的 GameObject
3. 选择或创建动画模板
4. 点击 **创建动画** 按钮
5. 自动生成动画剪辑和 AnimatorController

### 使用 GPU 噪声生成器

1. 在工具中心选择 **GPU 噪声生成器**
2. 选择噪声类型和参数
3. 实时预览效果
4. 导出为纹理资源

### 使用 MCP Bridge

1. 在工具中心选择 **MCP Bridge**
2. 点击 **启动服务**（`127.0.0.1` 上的端口由系统分配）
3. 点击 **安装 / 更新 MCP（一次性）**
4. 不需要安装任何 Python 依赖（只用标准库）；本机需有 Python 3.8+
5. 若要在 Play Mode 自动观察 PoiMgr 及音视频组件，在 MCP Bridge 的 **运行时媒体观察** 中切换 **观察 PoiMgr 与音视频**。此设置仅保留在当前编辑器会话。

#### Pipeline 命令浏览器

MCP Bridge 面板内可浏览当前服务的全部 Pipeline 命令，支持名称、功能说明和标签搜索、分类筛选。点击命令查看官方功能说明、参数类型和必填项，支持复制命令名称及完整参数 Schema。列表只用于查看，不会执行命令；服务更新后可点击“刷新命令”重新读取。

#### Pipeline：只引入 XY，无需 Unity CLI

首次加载时，缺少 `com.unity.pipeline` 的 Unity 6 项目通过 UPM 安装固定版本官方包，
Unity 2022.3 项目安装 XY 随附兼容包。由 XY 生成的旧版 `XYBridge~/pipeline-*.tgz`
引用会在 XY 包升级后自动切换到新版；官方包、自定义本地包和嵌入式源码包仍保留、不覆盖。依赖由 UPM
解析，首次安装可能需要网络。面板显示安装状态，可点 **检查 / 重试**。

MCP 直接访问目标项目的 Pipeline HTTP 服务，不再寻找或启动 `unity.exe`：

| 工具 | 用法 |
|---|---|
| `unity_cli` | 保留旧入口，例如 `{"spec":"editor_status"}`；空 spec 返回精简命令列表 |
| `unity_pipeline` | 结构化调用，例如 `{"command":"editor_status","parameters":{}}` |
| `unity_pipeline_commands` | 默认分类索引；用 query/tag 筛选、nextOffset 翻页；`{"command":"eval"}` 返回完整参数 |
| `unity_pipeline_job` | `unity_pipeline` 加 `job:true` 提交后，传返回的完整 `xyJob` 查询或取消后台任务 |

命令参数由 Pipeline 自己解析，端口和认证令牌从当前目标项目读取。切换工程后不复用
旧项目的连接信息。构建、测试等异步命令仍需查询对应 `*_status`；连接超时不会自动
重复执行命令，以免重复修改资源。Pipeline 失败结果会返回 MCP `isError: true`。
旧 `unity_cli` 名称仅作为兼容入口，不支持 CLI 自身的全局选项或 Player 目标选择。

当前兼容包为 `1.0.1-xy.1`，由校验过的官方 `1.0.1` 原包加独立补丁重建，已验证 Unity 2022.3.53f1。
Unity 6 官方路线需在对应编辑器中单独验收。Bridge 只需 Python 3.8+ 标准库，不需要 pywin32。更新包后需更新 MCP 脚本并
重启 MCP 服务，才能使用新入口。

团队项目请一并提交自动生成的 `Packages/XYBridge~/`、`Packages/manifest.json`
和 `Packages/packages-lock.json`。非 XY 管理的已有 Pipeline 不自动升级；显式升级方法见
[Pipeline 分发说明](Pipeline~/README.md)。

#### 配置只写一次（Hub 模式）

点击 **安装 / 更新 MCP（一次性）** 后，插件会把 `xy_mcp_server.py` 安装到与工程无关的固定位置：

```
~/.xybridge/xy_mcp_server.py      # Windows: %USERPROFILE%\.xybridge\
```

该脚本会**自动发现所有存活的 Unity 实例**（扫描 `~/.xybridge/instances/` 下由 Editor 写入的
端口与令牌，能否连上才算存活），因此 MCP 配置只需写一次，
之后把插件导入任何新工程都不用再改。安装时会同时写入三处（均为单条 `xybridge`）：

| 客户端 | 位置 |
|---|---|
| Codex | `~/.codex/config.toml` → `[mcp_servers.xybridge]` |
| VS Code | `<工程>/.vscode/mcp.json` |
| WorkBuddy | `~/.workbuddy-ai/mcp.json` |

```toml
[mcp_servers.xybridge]
command = "python"            # macOS / Linux 自动写成 python3
args = ["~/.xybridge/xy_mcp_server.py", "--transport=stdio"]
startup_timeout_sec = 30
```

> 解释器命令名由插件探测（真的执行一次并确认是 Python 3），也可用 `XYBRIDGE_PYTHON` 覆盖。
> 旧版本按工程生成的 `xybridge_<工程名>` 条目会在安装时自动清理，配置不再随工程数量增长。

修改后需要重启客户端或新开会话，当前会话通常不会热加载新增 MCP。

#### 同时开着多个 Unity 工程

Hub 会自动发现所有实例：

- `unity_list_projects` — 列出所有存活的 Unity（工程路径、PID、当前绑定）
- `unity_use_project "<工程名或路径片段>"` — 切换目标

只有一个实例存活时自动绑定；**多个实例且未指定时会报错并列出候选，不会乱猜**。
也可以用 `--project=<关键字>` 参数或 `XYBRIDGE_PROJECT` 环境变量固定目标。

## 📋 系统要求

- Unity 2022.3（当前验证基线，其他版本需另行适配）
- .NET Framework 4.x 或更高
- 编辑器工具与 MCP Bridge 均支持 Windows / macOS / Linux
- MCP Bridge 需要 Python 3.8+，只用标准库，**不需要 pywin32 或其他第三方包**

## 📖 文档

详细文档请访问：[XYHubTools Wiki](https://github.com/YiJiu-Li/XYHubTools)

## 🤝 贡献

欢迎提交 Issue 和 Pull Request！

## 📝 更新日志

### v2.2.0 (2026-11-23)
- 📦 随附 Pipeline 升级为官方 `1.0.1` 的 Unity 2022.3 兼容分发版 `1.0.1-xy.1`
- 🗂️ Shader 库升级为通用资源库，支持任意文本/二进制资源和 `/api/assets/*`
- 🔗 首次导入前生成本地 GUID、保留 `.meta` 设置并修正内部引用，避免跨路径错误关联
- 🤖 智能体精简为 Unity/Rokid 与 Shader/VFX 两项，补充点位资源隔离、动态挂载、Prefab 预建、UXR 手势和 Android 宏规则
- 🧭 移除智能体独立菜单窗口，只保留 XY 编辑器 Hub 入口

### v2.1.0 (2026-10-23)
- 🔍 **新增只读体检器 `unity_audit_module`**：Unity 采场景事实、Python 按 JSON 规则包求值，加规则不用重编译
- 📦 内置 `unity-core` 四条规则：丢失的脚本引用、重复 GUID、asmdef 引用断裂、悬空引用
- 🎯 `scope: project` 直接读文件，**不打开 Unity 也能体检**；`scope: scene` 检查当前场景
- 🧪 单测 50 → 66 项，覆盖规则求值、悬空引用定位、内置 GUID 不误报、同名规则包去重

### v2.0.0 (2026-10-23)
- 🔀 **Bridge 传输层改为本机 TCP**：`127.0.0.1` 随机端口 + 一次性令牌，Windows / macOS / Linux 同一套代码，取代 Windows Named Pipe
- 🧹 **不再需要 pywin32**：MCP 脚本只用 Python 标准库，安装不再需要 `pip install`
- 🧭 实例发现改为 `~/.xybridge/instances/*.json`（端口、令牌、工程路径、PID），能否建立连接才是存活判据，崩溃残留自动失效
- 🛡️ 令牌逐条校验；令牌不匹配在握手阶段就报错，不必等每个工具调用失败
- 🧪 可靠性测试改为真实 TCP 回环 + 假 Unity 服务端，覆盖握手、令牌拒绝、断开/超时后不重放

### v1.5.0 (2026-09-29)
- 🔗 MCP Bridge 改为 **Hub 模式**：server 自动发现所有存活的 Unity 管道，脚本安装到固定位置 `~/.xybridge/`，**MCP 配置只写一次**，导入新工程无需再改
- 🧩 新增 `unity_list_projects`（列出所有 Unity 实例及工程路径/PID）与 `unity_use_project`（多开时切换目标），工具数 23 → 25
- 🐛 修复 `unity_ping` 恒返回 `PID: 0`；`status` / `ping` 现在回传工程路径（`projectPath`）

### v1.4.0 (2026-09-29)
- 🧩 MCP Bridge 新增 `unity_set_property`（改组件属性，走 Undo）和 `unity_get_prefab_structure`（读 Prefab 结构），工具数 21 → 23
- ⚡ Python 侧复用长连接，不再每次工具调用后断开重连
- 🐛 统一 JSON 转义，修复对象名含引号/反斜杠时产出非法 JSON 的问题

### v1.3.0 (2026-06-29)
- 🔔 Git 推送通知窗口显示每个 commit 的作者、时间、邮箱和完整标题（可滚动）
- 🔔 通知窗口顶部多出"作者"行；高度按 commit 数量自动伸缩
- 📁 设置面板「仓库路径」行新增「当前项目」按钮，一键填入当前 Unity 工程根
- 🔧 commit 解析用 `git log --pretty=format` 一次拿到所有元数据，避免多次调用 git

### v1.2.9 (2026-06-18)
- 🔧 MCP Bridge 恢复生成 VS Code 项目级 MCP 配置，使用 stdio，不再依赖 SSE
- 🔧 Codex 配置写入会先清理当前项目 server 的旧残留块，避免重复配置

### v1.2.8 (2026-06-18)
- 🐛 修复 MCP Bridge 重复安装配置可能导致 Codex `config.toml` 报 `duplicate key` 的问题

### v1.2.7 (2026-06-18)
- 🐛 修复 Git 推送通知可能被误标记为已读导致没有弹窗的问题
- 🔧 通知默认不自动消失，点击「知道了」后才确认当前推送

### v1.2.6 (2026-06-18)
- 🔧 MCP Bridge 移除 VS Code SSE 服务，收敛为 Codex stdio + Unity Named Pipe

### v1.2.5 (2026-06-18)
- 🐛 修复 Git 推送监听在未打开工具集窗口时不会弹出通知的问题

### v1.2.4 (2026-06-18)
- 🔔 新增 Git 推送监听工具：只检测远端是否有新推送，并在 Unity 内弹出可拖动小窗提醒

### v1.2.3 (2026-06-17)
- 🐛 Codex MCP 配置自动写入 `PYTHONIOENCODING=utf-8` 和 `PYTHONUTF8=1`

### v1.2.2 (2026-06-17)
- 🐛 修复 `printJson` 对匿名对象和字典输出 `{}` 的问题
- 🐛 `unity_get_component` 支持 `UnityEngine.Camera` 等完整组件类型名

### v1.2.1 (2026-06-17)
- 🐛 当前 Unity 项目可自动写入独立 Codex MCP server，避免多个项目共用固定 cwd

### v1.2.0 (2026-06-17)
- 🤖 新增 MCP Bridge
- 🔧 工具统一收拢到 XY Editor Hub
- 📝 更新 UPM 安装路径和 MCP 使用说明

### v1.0.0 (2026-03-04)
- ✨ 初始版本发布
- 🎬 材质透明度动画创建器
- 🎨 模型材质导入器
- 🌫️ GPU 噪声生成器
- 🔧 Asset GUID 重生成器
- 📋 Copy App 工具

## 📄 许可证

MIT License - 详见 [LICENSE](LICENSE) 文件

## 👨‍💻 作者

**YZJ** - [GitHub](https://github.com/YiJiu-Li)

---

⭐ 如果这个工具对你有帮助，请给个 Star！
