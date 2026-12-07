# 指尖触碰与按压按钮
## 玩法效果

食指进入空间按钮时触发进入，最后一根手指离开时触发退出。普通按钮在初次接触时点击；带行程的 3D 按钮沿按压轴压到 80% 才点击。持续停留只点击一次。

## 如何接入

### AI 接入步骤

从本文同名子目录复制下列文件到点位运行时程序集，命名空间为 `XY.UxrGestures`。依赖的 [手部位姿输入](hand-pose.md) 在同一程序集只保留一份。 本模板文件为 FingerButton.cs、FingerProbe.cs。依赖 HandPoseInput.cs、HandPoseFollower.cs。可为左右手分别绑定 IndexTip。

1. 预建独立的指尖代理，根上放一个小 Trigger Collider 和关闭重力的 kinematic Rigidbody。每只代理挂一个 FingerProbe。点位活动节点上的 HandPoseFollower 负责跟踪和失追显隐。
2. 按钮触发区使用单个 Collider，并把 FingerButton 加在同一个节点。3D 版本准备行程起点 top、终点 bottom 和可缩放的可视节点 cap；两个端点分别固定在按钮两端，和 cap 分开。碰撞层须允许接触。
3. 通过下例绑定。单纯触碰时省略 ConfigurePress。Entered、Clicked、Exited 是无参事件；在退出时解绑业务回调，并禁用本轮代理以结束接触。复用组件时避免重复订阅。

### 完整接入示例

由点位在资源就绪时调用 Begin 方法；阶段结束时调用 End 方法。OnDisable 处理宿主中途被关闭的情况。

```csharp
using UnityEngine;
using XY.UxrGestures;

public sealed class ButtonPointExample : MonoBehaviour
{
    private FingerButton button;
    private HandPoseFollower follower;
    public void BeginButton(HandPoseInput hands, GameObject probe, GameObject zone,
        Transform top, Transform bottom, Transform cap)
    {
        EndButton();
        if (!probe.TryGetComponent(out FingerProbe tip))
            probe.AddComponent<FingerProbe>();
        if (!zone.TryGetComponent(out button))
            button = zone.AddComponent<FingerButton>();
        button.ConfigurePress(top, bottom, cap);
        button.Clicked += OnClick;
        follower = gameObject.AddComponent<HandPoseFollower>();
        follower.Bind(hands, probe.transform, PoseHand.Right, PoseSource.IndexTip);
    }
    private void OnClick() => Debug.Log("按钮确认");
    public void EndButton()
    {
        if (button != null) button.Clicked -= OnClick;
        if (follower != null)
        {
            follower.enabled = false;
            Destroy(follower);
        }
        follower = null;
        button = null;
    }
    private void OnDisable() => EndButton();
}
```

Editor 可用 R 和鼠标移动已绑定的手代理。测试浅触、超过 80%、按住、移出再按，以及按住中失追；每轮深入按压应只点击一次，离开时 cap 恢复原尺寸。轴向与屏幕垂直时，用测试样本 Submit 沿 top → bottom 移动指尖，或调整模拟组件的 depth。

### 资源与按压行程

| 配置 | 作用与默认行为 |
|---|---|
| 普通按钮 | BeginButton 最后三个参数传 null。首次进入立即发 Entered、Clicked，全部手指退出时发 Exited |
| top / bottom | 两个独立锚点定义世界空间的按压轴与总行程。只提供一端会被 ConfigurePress 拒绝。端点重合时无法计算行程 |
| cap | 可选视觉件。沿其本地 Y 缩放，最低保留原尺寸的 10%。将锚点放在 cap 外，避免按压过程中行程也跟着缩短 |
| 双手接触 | 每只手一个独立 FingerProbe，同一按钮取当前最深接触位置；达到 80% 只点击一次。所有手指退出后复位 |
| 物理层 | 每个按钮触发区及指尖各使用单个 Collider。FingerButton 位于触发区 Collider 同一对象。跟随器放在保持活动的宿主上 |

示例复用 probe/zone 上的组件，退出时解绑自己的回调并隐藏指尖。若同时配置左右手，让两个跟随器分别绑定 Left 和 Right，共用同一个按钮及一次业务订阅。

### 验证与排查

1. 用深度 0%、50%、85% 依次接触，预期浅按时只发 Entered，过阈值后恰好一次 Clicked。停在底部不重复提交。
2. 两只手分别停在 20% 和 60%，按钮帽应保持 60% 的按下效果；较深手退出后回到较浅手的深度。已确认的按钮等所有手退出才重新开放。
3. 失追或点位中途退出时，指尖代理被禁用，最后一次接触释放、按钮帽复位。再次进入应能正常点击。
4. 只有 Entered 时，先检查锚点世界坐标和手指投影是否达到 80%；连 Entered 都没有时，先查两组 Collider、Rigidbody、Layer 碰撞矩阵及 GameObject 激活状态。
