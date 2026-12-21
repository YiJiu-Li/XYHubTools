# 在 ARMaz 测试副本接入 XYBridge Trace

先确认 Unity 已加载含本适配器的工具包，并且 Python MCP 已绑定对应的工程和 Editor 会话。只有 `unity_trace` 读接口开放给 MCP。以下代码仅适用于本机 Editor Play Mode，不会自动修改业务脚本。

## 先观察组件

在 `XY Tools/Bridge/观察 PoiMgr 与音视频` 勾选观察，进入 Play Mode，再进入点位。开关默认关闭，只在当前 Editor 会话保留。无需复制脚本即可观察已激活、类名恰为 `PoiMgr` 的 MonoBehaviour。开关关闭后停止自动观察，显式传入根对象的接线仍然有效。

| 事件 | 可确认的事实 |
| --- | --- |
| `PoiMgr.active` / `PoiMgr.observationEnded` | 发现已激活组件或停止观察，不能代替业务进入、退出、释放回调 |
| `video.attached` / `video.prepareCompleted` / `video.started` / `video.loopPointReached` / `video.errorReceived` | 已挂接 VideoPlayer 或实际收到对应事件。到达循环点可能继续播放。事件只记录实例 ID，不上传 URL 或错误正文 |
| `audio.isPlaying` | AudioSource 的采样状态，包含初始值。不区分暂停、停止与自然结束，也不代表设备实际发声 |

组件按约 0.5 秒间隔发现，音频约 0.1 秒采样一次，Editor 忙碌时可能更慢。不会补记挂接前的回调。自动发现的模块名以 `observed:` 开头，事件类型为 `observed`。第三方播放器、其他名称的业务控制器或层级外的媒体需通过公共框架接线。

## 可选 AVPro 监听

已启用观察或通过入口传入明确根对象后，适配器在该层级检查 `RenderHeads.Media.AVProVideo.MediaPlayer`。读取 `unity_trace` 的 `avProAvailable` 和 `avProListeners` 区分当前域里发现 SDK 类型及已成功订阅的数量。模块退出前就要开始读取。每次读取返回的是当下的监听数。

适配器按 [AVPro 事件接口](https://www.renderheads.com/content/docs/AVProVideo/articles/feature-events.html) 订阅已有播放器，不改事件过滤、不开关媒体、不主动调用 Render。监听 `avpro.Started`、`FirstFrameReady`、`Error`、`Closing` 等同前缀事件。版本不支持时检查 `eventsUnavailable`、`samplingIncomplete` 或 `samplingUnavailable`。首次挂接前、禁用的回调和过短的会话均可能漏观测。

`avpro.mediaOpened` 是 [MediaOpened](https://www.renderheads.com/content/docs/AVProVideo/api/RenderHeads.Media.AVProVideo.MediaPlayer.html) 的状态采样，不能证明调用 OpenMedia 的准确时刻。进度约每 0.5 秒采一次 [GetCurrentTime](https://www.renderheads.com/content/docs/AVProVideo/api/RenderHeads.Media.AVProVideo.IMediaControl.html)，有变化时记录 `avpro.positionSeconds`。首帧和播放进度分别核对。打开状态或 Started 单独出现均不能证明画面已显示。

## 在公共代码保留会话和请求

仅在获准的工程副本，把同目录 `XYModuleTrace.cs` 复制到入口和加载器都能访问的运行时程序集一次。它通过本机委托连接 Editor。文件、业务中的引用、字段和调用均用 `UNITY_EDITOR` 保护。不要在共享加载器保存单个“当前会话”静态字段。

每次实际进入时，在该次生命周期对象上保存会话。并发实例使用不同标识，同一槽位重入沿用相同标识。参数 `poiRoot` 是该点位的运行时 GameObject。可省略根对象，仅观察显式回调。传入根对象会立即挂接已有媒体，后续扫描动态添加的组件。

```csharp
#if UNITY_EDITOR
var session = new XY.Bridge.Diagnostics.XYModuleTrace(moduleInstanceKey, poiRoot);
#endif
```

在加载前捕获本次请求。下例保留原来的 await 位置，适合 UniTask 或自定义等待类型。将其放进现有方法，沿用该方法的异常处理、取消、时序校验和真实赋值。不要为了验证而新增业务写入。

```csharp
#if UNITY_EDITOR
var request = session.Begin("Util.Loader.LoadMaterial", RES_SKYBOX);
#endif
var loaded = await Util.Loader.LoadMaterial(RES_SKYBOX);
#if UNITY_EDITOR
request.Complete(loaded == null ? "returned-null" : "returned");
#endif
```

若原加载器使用 `Task<T>`，可将已有等待表达式包成 `await request.Run(() => ExistingLoadAsync(key))`，自动记录返回、取消或失败并保留异常。不要再显式调用 `Complete`。使用手工回调时，失败或取消在原有处理路径记录一次，避免把失败记为成功。

只有原程序确实设置了天空盒且读回成功，才在该分支记录下列事件。旧请求必须沿用自己的 `request`。

```csharp
#if UNITY_EDITOR
if (loaded != null && UnityEngine.RenderSettings.skybox == loaded)
    request.Written("RenderSettings", "skybox", UnityEngine.RenderSettings.skybox.name);
#endif
```

退出开始时调用本次会话的 `session.Exit()`，清理确实完成时调用 `session.Cleanup()`，两处也放在 `#if UNITY_EDITOR` 内。异步退出要在 await 前保留本次会话对象。不要从后来重入的控制器字段取代它。探针只接受非敏感的短标识、资源键和结果。

## 如何判读

1. 进入 Play Mode 后保存一次 `unity_trace({"limit":128})` 的 `nextCursor`。在停止 Play Mode 或域重载前，用 `cursor` 分页读到 `hasMore=false`。检查 `gap` 以及 `dropped`，缓冲区为 1,024 条。
2. 用 `originEpoch`、`session`、`request` 串起入口、调度、完成与实际写入。旧会话只返回时应出现 `late_return`。写入被业务拦截就不应有对应 `write`。旧请求确实写入时检查 `stale_write`、`activeSession`、文件和行号。
3. 空记录先查开关、脚本接线、对应模块实例及游标。退出后 `mediaRoots=0` 只证明观察器已卸载。是否释放了业务资源需另做断言。
