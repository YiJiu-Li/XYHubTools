# 左右挥手（翻页、切换）
## 玩法效果

从相机画面中央向两侧挥出时，报告发起操作的手和挥动方向。每只手分别记住它进入中央区域时的位置，离开后才判定一次。

## 如何接入

### AI 接入步骤

从本文同名子目录复制下列文件到点位运行时程序集，命名空间为 `XY.UxrGestures`。依赖的 [手部位姿输入](hand-pose.md) 在同一程序集只保留一份。 本模板文件为 HandWave.cs，依赖 HandPoseInput.cs。输入使用中指掌指关节的位置。将实际眼镜相机传入 Bind，正前方可视区域按相机视口归一化。

把示例放入点位已有控制器，使用 `UnityEngine` 和 `XY.UxrGestures`。由点位在资源就绪后调用进入方法，并在离开交互阶段时调用退出方法。示例中的进入与退出方法属于调用方。

### 完整接入示例

由点位在资源就绪时调用 Begin 方法；阶段结束时调用 End 方法。OnDisable 处理宿主中途被关闭的情况。

```csharp
using UnityEngine;
using XY.UxrGestures;

public sealed class WavePointExample : MonoBehaviour
{
    private HandWave wave;
    public void BeginWave(HandPoseInput hands, Camera view)
    {
        EndWave();
        wave = gameObject.AddComponent<HandWave>();
        wave.Bind(hands, view);
        wave.Waved += OnWave;
    }
    private void OnWave(PoseHand side, WaveDirection direction)
    {
        Debug.Log($"{side}: {direction}"); // 在这里翻页
    }
    public void EndWave()
    {
        if (wave == null) return;
        wave.Waved -= OnWave;
        wave.enabled = false;
        Destroy(wave);
        wave = null;
    }
    private void OnDisable() => EndWave();
}
```

中央区域为视口 X/Y 各 0.2 至 0.8，离开时水平位移绝对值须大于 0.1。离开后重新进入才开始下一轮；遮手或移动到相机背后会取消当前识别。Editor 按住 R，把鼠标从画面中心移出右边界，应只收到一次 Right；失追后从边界外恢复应无事件。

### 参数、方向与回调时序

| 输入或条件 | 行为 |
|---|---|
| Camera | 使用点位传入的眼镜相机。位置先转为其视口坐标；相机背后、无相机或无 middleRoot 时取消该手的候选动作 |
| 中央区域 | X/Y 均在 [0.2, 0.8) 时进入，记录第一次进入的 X。停留期间保留起点 |
| 水平离开 | 从左/右边缘移出，并且对应方向的水平位移严格超过视口宽度的 10%，才发出一次 Left / Right。仅从上下边缘离开会取消 |
| 事件参数 | PoseHand 指发起手，WaveDirection 指屏幕方向。左手可以向右翻页；同一帧两只手可各完成一次 |
| 失追与重进 | 新的追踪序列重新取起点。中途 Bind 或禁用 HandWave 都会清除两手的未完成动作 |

当前实现按屏幕位移判断，未设置速度阈值。点位若一轮只允许翻一页，可在 OnWave 里依据当前页和转场状态消费事件。业务回调中若关闭交互，后续阶段应重新绑定。

### 验证与排查

1. 右手从视口 (0.5, 0.5) 到 (0.9, 0.5)，预期一次 Right；停在外侧不会继续触发。
2. 从 (0.5, 0.5) 到 (0.65, 0.9)，预期零次。这样可检查自然抬手是否被误认作翻页。
3. 从中央失追，随后在边缘外重现，预期零次；回到中央后再向左挥，预期一次 Left。
4. 若键鼠正常而设备无事件，检查传入的 Camera 是否与头显视图一致，以及该手是否提供 middleRoot。不要只检查手掌模型是否可见。
