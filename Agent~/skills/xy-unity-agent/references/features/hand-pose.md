# 手部位姿输入（掌心、握拳、食指尖、手腕）
## 玩法效果

让掌心提示、握拳道具、指尖代理或腕表跟随玩家。每只手独立记录世界空间位姿和当前手势。失追会隐藏对应代理，新的有效样本到来后恢复。

## 如何接入

### AI 接入步骤

从本文同名子目录 `hand-pose/` 取 HandPoseInput.cs 和 HandPoseFollower.cs；需要键鼠演示时一并复制 HandPoseEditorInput.cs。命名空间为 `XY.UxrGestures`。先在点位交互根节点取得或运行时添加一个 HandPoseInput，同一会话的缩放、挥手等组件都读它。Android 运行时程序集需引用提供 `Rokid.UXR.Interaction` 的 SDK。

| 来源与需求 | 选用方式 | 有效条件 |
|---|---|---|
| UPalm，右手张掌显示提示 | BackFacingPalm + Right | Palm 且朝向 Back |
| UGrip，握拳时出现道具 | Grip | Grip |
| UPalmWorld，任意追踪手的世界位姿 | WorldHand | 有手部数据；张掌标志另读 sample.palm |
| UFingerTip，食指尖 | IndexTip | 食指尖骨骼位置可读 |
| UWatch / UGesWrist，腕表定位 | Wrist | 手腕骨骼位置可读 |

旧 UPalmWorld 优先右手、右手不可用时选左手。要保留这个选择规则，可先读 `hands.Read(PoseHand.Right)`，其 tracked 为 false 时改读 Left。若需要在开始张掌时只触发一次，请保存上一帧 palm 值并比较。腕部的两份同名旧实现统一使用 Wrist。

### 创建共享输入

在点位进入阶段使用已有的活动交互根 host 初始化一次，再把 hands 传给各玩法的 Begin 方法。只使用一个模拟数据源，自动化用 Submit 时关闭键鼠组件。

```csharp
if (!host.TryGetComponent(out HandPoseInput hands))
    hands = host.AddComponent<HandPoseInput>();
hands.enabled = true;
#if UNITY_EDITOR
if (!host.TryGetComponent(out HandPoseEditorInput simulator))
    simulator = host.AddComponent<HandPoseEditorInput>();
simulator.view = viewCamera;
#endif
```

此片段使用可选的 HandPoseEditorInput.cs；只做程序注入时省略 Editor 段。独占输入的会话退出时，先停止所有玩法，再禁用专用 host 或 hands。独立玩法退出时，仍在使用该输入的其他玩法应继续接收样本。

### 完整接入示例

由点位在资源就绪时调用 Begin 方法；阶段结束时调用 End 方法。OnDisable 处理宿主中途被关闭的情况。

```csharp
using UnityEngine;
using XY.UxrGestures;

public sealed class WristPointExample : MonoBehaviour
{
    private HandPoseFollower wrist;
    public void BeginWrist(HandPoseInput hands, Transform watch)
    {
        EndWrist();
        wrist = gameObject.AddComponent<HandPoseFollower>();
        wrist.Bind(hands, watch, PoseHand.Right, PoseSource.Wrist);
    }
    public void EndWrist()
    {
        if (wrist == null) return;
        wrist.enabled = false;
        Destroy(wrist);
        wrist = null;
    }
    private void OnDisable() => EndWrist();
}
```

每个代理持有一个 follower，在本轮结束时禁用并销毁本轮创建的 follower，或复用后重新 Bind。proxy 应与 host 分开，隐藏 proxy 时仍需 host 接收新样本。由创建共享输入的点位在所有消费者退出后禁用它，以解绑 SDK 并清空两只手；恢复时启用并等待新样本。

### Editor 与验收

在 Editor 运行时给 host 添加 HandPoseEditorInput，可显式设置 view 相机。使用旧输入或 Both，Game 视图内按住 R / L 模拟右 / 左手，鼠标移动控制位置（左手水平镜像）；G 握拳，P 捏合，默认张掌。测试脚本也可直接调用 `hands.Submit(side, sample)`，此时关闭键鼠模拟组件。代理失追、恢复、单手丢失和重进应分别验证；Editor 共用模拟位姿，真实骨骼精度需上机确认。

### 输入字段和资源归属

| 接入对象 | 数据与用途 |
|---|---|
| HandPoseInput | 一个点位可共用一个实例。在保持活动的根节点取得或添加；最后一个消费者退出后由点位关闭 |
| HandSample.hand | 世界空间 Pose。先读 tracked；无效样本中的默认坐标不能作为可见位置 |
| finger / wrist | 可空的食指尖、腕骨 Pose。位置缺失时相应代理隐藏；仅旋转缺失时使用该手整体旋转 |
| middleRoot | 中指掌指关节的世界坐标，供左右挥手识别；与作为掌心提示位置的 hand 有不同用途 |
| TrackingSequence / PinchSequence | 连续追踪与连续有效捏合的标识，用于判断两次读取之间是否已经开始新动作。按相等性判断，无需将其保存到场景数据 |

把 watch 放在点位自己的可见物根下。可以将它设为 follower 宿主的子节点；若 watch 本身包含输入组件或 follower，Bind 会抛出参数异常，避免失追时关闭整条输入链。示例中 EndWrist 只释放自己创建的跟随组件，其他消费者仍可继续读手部数据。

### 验证与排查

| 操作 | 可观察结果 | 异常时先查 |
|---|---|---|
| 仅输入右手腕骨，移动手腕 | 右腕代理显示并按世界位姿跟随 | Bind 选择的手别、骨骼、模型父级 |
| 整只手有效但 wrist 为空 | 腕表隐藏，WorldHand 代理仍可工作 | 目标 SDK 骨骼数组长度及对应索引 |
| 保持左手可见，遮住右手再恢复 | 只隐藏右侧，新样本到达后右侧恢复 | 是否由一个代理脚本抢写两个对象 |
| 带着有效样本退出，再次进入 | 退出时腕表隐藏。禁用后重启独占输入时需等待新样本 | 是否只关闭了视觉物体；共享输入是否仍有其他消费者 |

Editor 可用 Submit 精确注入缺失骨骼或失追样本。Android 事件订阅、实际骨骼朝向和设备遮挡恢复需在眼镜上核对。
