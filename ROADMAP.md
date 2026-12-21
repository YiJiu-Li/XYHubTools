# ROADMAP — 地基封板 → 语义层

> 写于 2026-10-23。线 A（跨平台地基）代码完成、Windows 全绿。
>
> **2026-10-23 决策：不做对外分发，无 macOS 用户。** 跨平台代码保留（不花额外成本），
> 但**不做真机验收、不做 samples / OpenUPM / 双语 README**。G1 已回答 → 走内部垂直路线，
> 主线直接进入 P3 语义层。
>
> 本文件只管**顺序与闸门**，具体改动点见 `MCP~/LINE-A-CROSSPLATFORM.md`、语义层方向见 `Agent~/EXPERIENCE-ROADMAP.md`。

---

## 当前源码的验收边界（补充）

旧表保留原决策。本轮已接入工程身份约束、体检覆盖声明、只读语义计划及 context → trace → verify。离线回环、静态夹具、可控回调和使用真实 Unity 引用的 Roslyn 编译分别记录，不能改称“现场验证”。Windows 样本为 Unity 2022.3.53f1。测试包对应 XY Hub Tools 2.9.0 和 Python 服务 2.3.0。

下一道闸门：在授权的独立 Editor 中验证预览场景 EditMode 夹具、真实对象读回和跨 Editor 行为；需要设备的工作另核对 SDK、实际加载 DLL/资源包的指纹与真机日志。当前未对实际点位、打包产物或设备下结论。 [回归与待证项](Agent~/skills/xy-unity-agent/references/bridge-regressions.json)。

## 0. 一页看完

| 阶段 | 目标 | 主要产出 | 预估 | 状态 |
|---|---|---|---|---|
| **P0 封板** | 把线 A 冻结成 v2.0.0 | 一条提交 + git tag | 0.5 天 | **已完成** |
| ~~P1 mac 验收~~ | ~~真机验证跨平台~~ | — | — | **已关闭**（无 mac 用户） |
| ~~P2 最小分发~~ | ~~陌生人能装上~~ | — | — | **已关闭**（git 足够） |
| **P3 体检器 MVP** | 让 AI 有眼睛 | `unity_audit_module` + 规则包 schema + 4 条规则 | 1 周 | **已完成** |
| **P4 语义预检批量** | 让 AI 敢改 | 唯一对象解析 + 新旧值对比计划 | 1 周 | **主线** |
| **P5 经验复利** | 让插件越用越懂你的工程 | 规则数据化 + 案例回流 | 持续 | 主线 |

**唯一剩下的闸门是 G3**（P4 之后）：语义预检到底有没有让"敢让 AI 改"这件事成立。不成立就别再往上叠能力。

---

## P0 · 封板（0.5 天）

**做什么**
1. 提交为 `Release v2.0.0`：新增 `BridgeServer.cs`、删除 `PipeServer.cs`、8 个文件修改、3 个文档、2 个测试重写
2. 打 git tag `v2.0.0`
3. 确认 `package.json` 版本、`CHANGELOG` 顶条、`README` 徽章三者一致

**验收**：`git log` 一条干净提交；`package.json` 是 2.0.0。

**不做**：不再打 `.tgz` / `SHA256SUMS`。没有分发渠道，打包只是留一堆 5.8MB 的历史文件。

**注意**：封板后 Bridge 传输层**不再接受功能性改动**。发现 bug 只修 bug，不加能力。

---

## 已关闭：P1 / P2（决策记录）

- **P1 mac 验收**：没有 mac 用户，验收没有服务对象。代码本身无平台分支（无 `DllImport`、
  无 Windows 专有 API、`File.Replace` 已有 Unix 兜底），保持现状即可。**等真有 mac 用户再验**，
  成本那时也不会更高。
- **P2 分发**：自用 + 团队用，`git URL` 一行装完，`samples` 与 OpenUPM 的收益归零。
  `"samples": []` 保持空数组，不为"看起来完整"而填。

**代价**：如果哪天决定对外，P1 + P2 加起来仍是 2 天左右的工作量，且不阻塞 P3/P4。
所以这不是"放弃"，是"押后到有信号再说"。

---

## P3 · 体检器 MVP —— 已完成（2.1.0）

**做了什么**
1. 新增通道 `type: "audit_module"`，输出统一结构：`{ ruleId, severity, target, evidence, expected, actual, fixHint }`
2. 规则**数据化**：JSON 规则包在 `Agent~/rules/<pack>/rules.json`，C# 侧只负责"取事实"，判断逻辑在规则里 —— 加规则不重编译 Unity 程序集
3. 做了 4 条"零争议"规则：
   - `unity.missing-script` — 场景里有丢失的脚本引用（`scope: scene`）
   - `unity.duplicate-guid` — 工程内重复 GUID（`scope: project`）
   - `unity.asmdef-broken-ref` — asmdef 引用断裂（`scope: project`）
   - `unity.dangling-reference` — 资产引用了已不存在的资源（`scope: project`）

**架构上的一处修正**：`scope=project` 的事实原本放在 C# 里采集，后来挪到 Python 直接读文件。
理由：工程资产事实是纯文件内容（`.meta` 的 GUID、`.asmdef` 的引用、资产里写死的 GUID），
不需要打开编辑器。挪走之后 project 体检不依赖 Unity，CI 里也能跑，还省一次桥接往返。
`scope=scene` 仍然必须问 Unity —— 运行时状态没有替代来源。

**验收结果**
- 「在真实工程上跑出用户原本没注意到的真问题」—— **达成，两个**：
  - `E:\UnityProject\2024\WB\HZCity`：两个场景的 `m_LightingSettings` 都指向已删除的 Lighting Settings
    资产，Unity 里显示 None，之前调的光照参数静默丢失。
  - `XY_Editor` 自身：`PBR_SGTemplate.asset` 的 `targetShader` 指向不存在的 ShaderGraph，
    `ModelMaterialImporter.cs:134` 遇到 null 直接 `LogError` 返回 —— PBR_SG 模板功能实际是坏的。
- 这两个都不是「规则写得太宽」撞出来的，而是**先看文件事实、再回头读代码确认影响面**得到的。

**已知边界**
- 只支持 `scene` / `project` 两个作用域，`prefab` 未做。
- 悬空引用只扫 `.unity/.prefab/.mat/.asset/.controller/.anim/.overrideController`，
  且总量上限 64MB；超了给告警而不是静默少扫。
- 不检测"脚本编译错误"和"运行时报错"——那是 Console 的活，不是静态体检的活。

---

## P4 · 语义预检批量（1 周）

**做什么**：把 `unity_batch` 的 dry-run 从"参数结构校验"升级成"**语义预检**"：

- 每个 target 解析到唯一对象（解析不到 / 解析到多个 → 预检失败，不执行）
- 每个属性给出**新旧值对比计划**（`m_Enabled: true → false`）
- 整批预检通过才执行；任何一步预检失败，一条都不改

**验收（G3）**：构造一个 20 步的批量编辑，其中第 7 步会失败。预检必须指出"第 7 步目标解析到 2 个对象"，且**一步都不执行**。

**边界**：仍然不承诺 rollback。已执行的步骤就是已执行，这个口径不要改。

---

## P5 · 经验复利（持续）

**做什么**
1. 每次真实排查完，把「现象 → 根因 → 验证方式」写成一条案例，能落成规则的落成规则
2. 规则包按 SDK 分：Rokid/ARMaz 一套、通用 Unity 一套
3. 两个 Skill 从静态文档变成"引用规则包 + 案例索引"的入口

**验收**：连续 5 次真实排查，至少 2 条新规则来自案例而非拍脑袋。

**这是唯一别人抄不走的东西** —— 通用工具追得上 `unity_batch`，追不上"你这个工程的点位、模块、加载器、真机版本之间的关系"。

---

## 明确不做

- **不加 GUI 小工具**（GPU 噪声、CopyApp 这类边际价值已很低，每个都要背 Unity 版本兼容）
- **不造聊天窗口、不接 API Key**（`Agent~` 里"不另建聊天模型"的决策是对的）
- **不承诺 rollback**（`RELIABILITY.md` 的写法继续保留，这比假装能撤销有价值）
- **Timeline 专项继续暂缓**
- **不在 P0 封板后给 Bridge 加新能力**

---

## 排期原则

1. **一次只推进一条线**。两条线并行 = 两条都半成品。
2. 每个阶段先写"停止条件"，做完就停，不顺手加功能。
3. 时间是粗估，**闸门比日期重要**：G3 没过就别往上叠能力。
4. 新想法先写进本文件，不直接写代码。
5. **不为假想用户写代码**。没有 mac 用户就不做 mac 验收，没有外部用户就不做 samples —— 但要把代码保持在"将来要做也不难"的状态。
