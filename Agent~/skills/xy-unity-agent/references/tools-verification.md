# XY MCP 和可验证编辑

根据当前工具清单发现能力，不硬编码工具总数。没有 XY MCP 时仍可分析工程文件；需要编辑器或设备状态而无法取得时，说明限制。

## 工具选择

- 轻量查询：工程/状态、选中对象、场景根、资源搜索、组件、Prefab 结构和 Console。
- Pipeline：先用 `unity_pipeline_commands` 按分类或命令查询实时 schema，再用结构化 `unity_pipeline` 调用，保留数字与布尔类型。异步命令按各自 status 查询，后台 job 返回不等于实际构建完成。
- 专项工具：Shader Graph、Physics、Profiler、Asset Preview、Frame Debugger，先查询状态；不能因工具已注册就宣称专项操作全部已验证。
- 截图优先 `unity_screenshot_to_file`，取回文件后实际查看；不要拉取巨量 base64。
- `unity_execute_code` 用于确实需要的 API 操作。编辑资产时使用适当 Undo/SerializedObject/Prefab 保存机制，不用任意代码绕过当前任务范围。

## 批量编辑

以当前 `tools/list` 为准。有 `mode` 的新版 `unity_batch` 分三个阶段：

1. `{"mode":"schemaOnly","steps":[...]}` 只检查结构，不查询 Unity。旧版只有 `dry_run` 时不要误把它称为语义预检。
2. `{"mode":"semantic","steps":[{"tool":"unity_set_property","arguments":{"spec":"Target|Light.m_Enabled|false"}}]}` 在同工程 Editor 只读定位对象、字段、旧值和拟写值。示例路径须替换成现场唯一目标。歧义或任何一步不支持就停，不生成可执行票据。
3. 核对整批计划、确认在授权范围后才调用 `{"mode":"execute","planId":"<刚返回的计划>"}`。不要再传 steps；票据只用一次。读回逐步结果，区分已验证、失败、未执行和结果未知。不承诺事务、回滚或断线重放。旧 `dry_run=false` 只保留纯只读断言批次。

## 点位定位与运行证据

- **context（scene）**：`unity_module_context` 提供 `projectPath`、`module`（可用 `Assets/...`），按[采集策略](collection.md)选择 focus，范围不明确时读默认摘要，再用 `mode:"expand"`、`sections` 和分页取证。可选 `prefabSnapshot` 只查已绑定工程中的明确资产。模块配置和 SDK 命名是可选适配，源码/Prefab 静态解析不能代替真实挂载和回调。
- **trace（events）**：`unity_trace({"limit":128})` 只读取当前已接线的探针；后续用本读者的 `nextCursor`。缓存满或跨域时出现 gap，不能证明区间完整。接线时实际进入保留入口，调度时捕获该请求；从回调闭包携带原请求，在实际 setter 成功后记录目标、值、来源。迟到返回 ≠ 实际污染；不从空列表推断“没有旧写”。
- **verify（scene）**：`unity_verify` 需要精确 `projectPath`、`changeId` 和 `changes:[{"path":"Assets/...","sha256":"<64位>"}]`，校对本次源码并请求编译验证。只有在获准的专用隔离 Editor 才传 `isolatedFixture:true`，默认执行四个生命周期用例。指定 `suite=auto` 按改动选测，`suite=all` 执行完整受控 EditMode 用例。详见[从故障到复测](ai-workflows.md)。默认不运行测试场景；不是设备、打包 DLL 或资源部署验证。

Pipeline 另有 `batch` 命令，可能支持事务 Undo 与结果引用；先查实时 schema 和允许命令，不混淆两种 batch 的保证。

## 现场复测

- 已绑定工程的独立脚本与包内哈希一致时，查看 `projectIndependent` 和 `activeScriptMatchesSource`。此时 `shared_install_differs` 是共享副本提示，`installUpdateRequired` 仅对应共享安装。不要为消除提示改动其他工程的服务。
- `indexPersistence` 默认为 `memory`。要复用跨进程索引，先在获准落盘的测试副本用 `readWrite` 创建或增量更新 `Library/XYBridge/audit-index-v1.json`，重启服务后用 `readOnly` 只读复用。检查 `indexCache.diskRead`、`diskHits`、`metadataReads`。重启或内容改变后从首个资产页开始。
- `reviewReferences=true` 时先收集本页 `scanProgress.referenceSampleThisPage`。保持相同工程和筛选参数，单独传 `referenceContinuation=nextReferenceContinuation` 取 `referenceReview.details`，直至该游标为空。再用原 `nextContinuation` 作为 `continuation` 取下一资产页。两种游标不能同时传递。`referenceReview` 计数是当前资产页累计值。跨页按 guid 去重，按 file、line、column 核对位置。检查 `skippedThroughPage` 与 `allOccurrencesVerified`，查无 GUID 路径只表示当前 Editor 无法定位。
- `LoadVideo` 默认看第三个参数。自定义签名可传 `loaderArguments=[{"method":"Util.Loader.LoadAudio","argument":2}]`，序号从 1 起。同名 Prefab 先核对顶层 `ok`、`errorCode` 与 `editorPrefab.candidates`，再用具体 `indexPath` 查询。

- 先绑定目标工程。核对 `unity_status.bridge` 内的 `projectSource`、`installed`、`server`、`agent` 和 `warnings`。临时启动包内脚本时，`restartRequired=false` 仍可能同时出现 `installUpdateRequired=true`。升级前先核对本地改动和共享工程，安装或覆盖需要相应授权。
- 以四位编号查询时，若 `requiresExactSelection=true`，核对候选标识，改用完整 `modulePath`。静态资源键检查 `constant` 的声明位置和调用点。同名文件只是候选，实际包内内容、加载和写入各需证据。
- 大 Prefab 首次用精确目录和 `prefabSnapshot`，后续可用 `prefabOnly:true` 跳过工程扫描。原样保留 `prefabRoot`、`prefabComponent`、`prefabIncludeInactive`、`prefabSince`，把 `editorPrefab.nextCursor` 传给 `prefabCursor`。仅在 `editorPrefab.status=observed` 时使用结果。用 `snapshotId` 作下次 `prefabSince` 检查结构差异，组件属性值需另查。
- 体检记录 `indexCache`、`scanProgress`、跳过项和续扫进度。查看 `referenceSampleThisPage` 中的 `impact` 与 `impactEvidence`。疑似历史残留仍须检查 Shader 切换和动态访问，禁止仅凭分级清理引用。可选依赖只按已确认的 `optionalDependencyGuids` 指定。

## 隔离工程接入追踪

在获准的 Play Mode 测试副本中，可勾选 `XY Tools/Bridge/观察 PoiMgr 与音视频`，仅当前编辑器会话有效。检查 `unity_trace` 的 `poiObserverEnabled` 和 `mediaRoots`。组件发现约每 0.5 秒一次，音频状态约每 0.1 秒一次，短暂变化可能漏掉。视频事件来自已挂接的 VideoPlayer。`kind=observed` 表示组件观察，不能证明模块回调已执行、视频自然结束或资源已释放。真实入口、加载和写入可用工具包 `MCP~/Adapters/XYModuleTrace.cs`，按同目录 README 接入公共代码。设备构建排除适配器。

在测试副本中，Editor 程序集可参考 `Editor/Apps/Bridge/VerifyTests/XYLifecycleCase.cs`。普通运行时程序集不能引用 Editor 程序集。需要在 Editor Play Mode 观测实际回调时，可把以下方法放进测试适配器。方法与所有调用都放在 `#if UNITY_EDITOR` 内，设备构建不包含探针。

```csharp
#if UNITY_EDITOR
static object Observe(string op, object origin = null, string subject = "", string key = "", string value = "",
    [System.Runtime.CompilerServices.CallerFilePath] string file = "",
    [System.Runtime.CompilerServices.CallerMemberName] string member = "",
    [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
{
    var sink = System.AppDomain.CurrentDomain.GetData("Framework.XYEditor.Bridge.Trace.v1")
        as System.Func<string, object, string, string, string, string, string, int, object>;
    if (sink == null || (op != "enter" && origin == null)) return null;
    return sink(op, origin, subject, key, value, file, member, line);
}
#endif
```

1. 每次真实进入执行 `var entry = Observe("enter", subject: moduleKey);`，保留本次入口对象。并存的实例使用不同的稳定标识，同一实例重入沿用相同标识。
2. 发起加载前执行 `var request = Observe("start", entry, "loader", value: resourceKey);`。由本次回调闭包捕获 request，返回时执行 `Observe("complete", request);`，不要临时改读当前会话。
3. 仅在业务实际写入成功后记录 `Observe("write", request, targetId, propertyName, observedValue);`，值取实际读回的简短字符串。被业务拦截的写入不产生 write。
4. 退出时执行 `Observe("exit", entry);`，清理结束后执行 `Observe("cleanup", entry);`。从各自的 `nextCursor` 继续读。发生 `gap` 时保留缺口信息，重新采样。

## 完成标准

同时检查 MCP `isError` 与返回体错误。传输失败、超时或域重载期间执行状态可能未知，先读回再决定重试，不盲目重放写操作。

脚本修改检查 Unity 编译；Prefab/组件修改检查引用和属性读回；资源改名检查 GUID 与依赖；流程修改检查重入和退出。标明哪些已实际测试，哪些只是静态分析，以及真机未测的部分。
