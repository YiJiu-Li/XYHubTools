# 按任务选择采集方式

先查 tools/list 并绑定工程。核对 unity_status 中的实际 Editor、共享脚本和包版本。旧 Editor 不支持新参数时回退到明确的旧查询，标明未验证范围。仅分析任务遵守原授权边界，不自动启动播放、执行代码或写业务资产。所有截图和素材结果都要检查文件内容。

## 第一次请求

| 要解决的问题 | 首选 | 何时扩大范围 |
|---|---|---|
| 运行报错或二次进入 | unity_diagnose 定位首个错误，unity_module_context 传 focus=logic | mode=expand 逐页查完入口、挂载、生命周期和异步风险，再对照 unity_flow_compare 和日志 |
| 音视频时序 | focus=media | 对照实际加载版本和会话回调；涉及修改时补完整 logic |
| 引用、缺失、影响 | focus=references | 保留正反向和跨点位检查，出现 scanBudget 时用 unity_audit_module 续查。外部同步保留时间戳时用 refreshIndex=true |
| 预制体结构 | 精确 module 和 prefabSnapshot，focus=prefab | 按 indexPath 传 prefabRoot 和 prefabDepth=1 展开。omitted 表示摘要省略的普通节点 |
| 进度条或图片 | focus=ui 默认筛 UnityEngine.UI.Image | 按需改 prefabComponent 为 Button、Canvas 或实际类型。自定义按钮须跟到交互脚本，不以 Image 判定点击链路 |
| 批量读取 | unity_collect 传 projectPath 和 items，最多 16 项 | 按原顺序查 failedIndices、error、pending 和 nextCursor。大分支改用单独快照。涉及修改仍走 unity_batch 的预检 |
| 素材选择 | unity_find_assets 带 folder、filter，随后 unity_asset_preview 用 op=sheet | 按 id 找 assetPath，单图用 get，独立网格用 model。静态网格不含脚本、动画、UI 和粒子 |
| 布局与视觉验收 | unity_screenshot_to_file 传 spec=game\|、quality=quick 初筛 | 需要定位用 standard、annotate=true。用返回的完整路径单独传 target 裁剪。最终用 full、unity_visual_qa 和原始 PNG 核实 |

## 读回和续页

- unity_module_context 使用 projectPath 和 module。focus 默认 8192 字符预算，可传 maxChars 调整。先附上 pageCursor=nextPageCursor 取完同一冻结分片组，再移除 pageCursor，用 prefabCursor=editorPrefab.nextCursor 翻节点页。静态分区按 mode=expand、offset 和 limit 读完。游标过期或工程变化后重新取证。
- compact 和 summary 的 rows 按 columns 解读，types 为零基组件字典。名称可重名，使用 indexPath 定位本次快照。inactive、missing 和 typeCounts 针对筛选后的范围。对比修改前后用相同筛选、prefabDetails=true 和 prefabSince=先前的 snapshotId，查 changedFields、valueHash、referenceHash 和激活状态。限定子树避免超出详情预算。兄弟重排会改变索引，重新核实身份。
- 资源查询用 cursor=nextCursor 保持原 filter 和 folder。预览路径用换行分隔。batch 或 sheet 中 failed 逐项报告，pending 只补未完成项。检查 truncated 并提交剩余项。模型预览包含禁用节点，不能证明实际运行可见。
- 截图读取最近一次渲染帧。先确认目标在活动场景并已刷新。annotate 和 target 分开用。标注只覆盖活动 UGUI，最多 64 个对象。baseline=true 保留参考帧，同场景、同裁剪与分辨率传 compareTo=返回的 baseline。像素变化含动画、光照和相机位移，静态复核前统一视角和时序。asyncReadback=false 适合单次延迟敏感或平台回读失败。不要把空画面、未匹配或零差异当作验收成功。

## 只读请求示例

下例将三项读取合并到 unity_collect。工程根、素材路径和对象路径都要换成本次已核实的值。

```json
{"projectPath":"<工程绝对路径>","items":[
  {"kind":"prefab","path":"Assets/Demo.prefab","prefabComponent":"Image","prefabPageSize":8},
  {"kind":"component","target":"Canvas/HUD","component_type":"RectTransform","properties":["m_SizeDelta"]},
  {"kind":"preview","path":"Assets/Icon.png","width":128}
]}
```
