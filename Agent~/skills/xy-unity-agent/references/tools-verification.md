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

- **context（scene）**：`unity_module_context` 提供 `projectPath`、`module`（可用 `Assets/...`），先读默认摘要，再用 `mode:"expand"`、`sections` 和分页取证。可选 `prefabSnapshot` 只查已绑定工程中的明确资产。模块配置和 SDK 命名是可选适配，源码/Prefab 静态解析不能代替真实挂载和回调。
- **trace（events）**：`unity_trace({"limit":128})` 只读取当前已接线的探针；后续用本读者的 `nextCursor`。缓存满或跨域时出现 gap，不能证明区间完整。接线时实际进入保留入口，调度时捕获该请求；从回调闭包携带原请求，在实际 setter 成功后记录目标、值、来源。迟到返回 ≠ 实际污染；不从空列表推断“没有旧写”。
- **verify（scene）**：`unity_verify` 需要精确 `projectPath`、`changeId` 和 `changes:[{"path":"Assets/...","sha256":"<64位>"}]`，校对本次源码并请求编译验证。只有在获准的专用隔离 Editor 才传 `isolatedFixture:true`，这会实际提交四个固定 EditMode 用例。默认不运行测试场景；不是设备、打包 DLL 或资源部署验证。

Pipeline 另有 `batch` 命令，可能支持事务 Undo 与结果引用；先查实时 schema 和允许命令，不混淆两种 batch 的保证。

## 隔离工程接入追踪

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
