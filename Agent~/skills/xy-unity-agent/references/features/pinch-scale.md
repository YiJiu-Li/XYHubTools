# 双手捏合缩放
## 玩法效果

双手同时捏合，以两食指尖的初始距离为基准。拉开时比例增大，合拢时比例减小。任一手松开、丢失或缺少指尖位置，本轮结束。

## 如何接入

### AI 接入步骤

从本文同名子目录复制下列文件到点位运行时程序集，命名空间为 `XY.UxrGestures`。依赖的 [手部位姿输入](hand-pose.md) 在同一程序集只保留一份。 本模板文件为 PinchScale.cs，依赖 HandPoseInput.cs。把示例放入点位已有控制器，使用 `UnityEngine` 和 `XY.UxrGestures`。由点位在资源就绪后调用进入方法，并在离开交互阶段时调用退出方法。示例中的进入与退出方法属于调用方。

### 完整接入示例

由点位在资源就绪时调用 Begin 方法；阶段结束时调用 End 方法。OnDisable 处理宿主中途被关闭的情况。

```csharp
using UnityEngine;
using XY.UxrGestures;

public sealed class ScalePointExample : MonoBehaviour
{
    private PinchScale scaler;
    private Transform scaledObject;
    private Vector3 initialScale;
    public void BeginScale(HandPoseInput hands, Transform model)
    {
        EndScale();
        scaledObject = model;
        scaler = gameObject.AddComponent<PinchScale>();
        scaler.Changed += ApplyScale;
        scaler.Bind(hands);
    }
    private void ApplyScale(ScalePhase phase, float ratio)
    {
        if (phase == ScalePhase.Start) initialScale = scaledObject.localScale;
        if (phase == ScalePhase.Move) scaledObject.localScale = initialScale * ratio;
    }
    public void EndScale()
    {
        if (scaler == null) return;
        scaler.enabled = false;
        scaler.Changed -= ApplyScale;
        Destroy(scaler);
        scaler = null;
    }
    private void OnDisable() => EndScale();
}
```

Start 的比例为 1，Move 给出相对于本轮起点的比例，End 带出最近比例。重复使用初始缩放作为基数，避免逐帧累乘；起始距离小于 1 毫米时等待双手分开。需要限定模型大小时由点位限制 ratio。Editor 将光标放在画面偏右，按住 L、R 和 P 后向外移动，应变大；松开一只手后停止，重新捏合时从当前大小开始。

### 参数与缩放基准

| 时机 | 回调值 | 点位应该做什么 |
|---|---|---|
| 两只手均捏合、食指尖有效且初始距离至少 0.001 米 | Start，比例为 1 | 保存当前模型 localScale，作为这一轮的初始值 |
| 持续捏合 | Move，当前距离 / 初始距离 | 用起始向量乘比例；如有尺寸上下限，在这里限制比例 |
| 任一手松开、位置缺失、输入失追或组件禁用 | End，最近一次有效比例 | 保留模型当前大小，结束本轮 UI/音效 |
| 再次捏合 | 新 Start | 重新采集双手距离和当前模型大小。即使两次 Update 之间已松开又捏合，也会结束旧轮 |

模型设计尺寸为 (2, 1, 0.5)，双手间距从 0.20 米变到 0.30 米时，应得到 (3, 1.5, 0.75)。示例保留三个轴之间的原有比例。若两手完全重合，进行中的 Move 可输出 0；需要保持模型可见的点位可在 ApplyScale 内用 Mathf.Clamp 设置业务下限。

### 验证与排查

- **单手或无骨骼**：持续只提交左手捏合，预期没有 Start。补齐右手后，两个指尖位置不能重合。
- **比例及重复进入**：注入距离 0.20 → 0.40 米，预期一次 Start、Move 为 2；松开右手一次，预期一次 End。下一轮从当前模型大小继续。
- **静止时模型仍越变越大**：检查 Move 是否使用了 Start 保存的 initialScale。按帧乘当前尺寸会造成累积。
- **只有 Editor 可以缩放**：先核对 Android 的 Pinch 分类和两只手的指尖骨骼是否同时有效，再检查业务是否替换或销毁了 scaledObject。
