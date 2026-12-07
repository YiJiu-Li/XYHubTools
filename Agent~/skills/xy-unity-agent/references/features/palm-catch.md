# 掌心接取下落物
## 玩法效果

物体在点位指定区域生成并下落旋转。张开手掌接住后，物体缩小并短暂跟随手掌，再回到池中；碰到地面则报告漏接。每次生成最多产生一个接住或漏接结果。

## 如何接入

### AI 接入步骤

从本文同名子目录复制下列文件到点位运行时程序集，命名空间为 `XY.UxrGestures`。依赖的 [手部位姿输入](hand-pose.md) 在同一程序集只保留一份。 本模板文件为 PalmCatch.cs、CatchItem.cs。依赖 HandPoseInput.cs、HandPoseFollower.cs。由目标点位先加载自己的下落物 Prefab，再传入 Begin。

1. 准备预建的掌心 Trigger 和覆盖生成区域的地面 Collider，物理层允许碰撞。将掌心节点和保持启用的 host 分开，使用 BackFacingPalm 跟随右手。地面参数接收 Transform，子级碰撞体也可命中。
2. 在生成区域中心的活动节点上创建或取得 PalmCatch。每种 Prefab 建议在根节点配置一个与模型匹配的 Collider。管理器将实例配置为 Trigger 和运动学刚体，并在池中循环使用。
3. 开始前绑定 Caught / Missed，点位根据回调计数。事件参数是池中实例，持久特效应另行创建。结束时先解绑，再调用 Stop 回收本轮创建的所有实例。

### 完整接入示例

由点位在资源就绪时调用 Begin 方法；阶段结束时调用 End 方法。OnDisable 处理宿主中途被关闭的情况。

```csharp
using UnityEngine;
using XY.UxrGestures;

public sealed class CatchPointExample : MonoBehaviour
{
    private PalmCatch catcher;
    private HandPoseFollower follower;
    public void BeginCatch(HandPoseInput hands, Collider palm, Transform floor, GameObject[] prefabs)
    {
        EndCatch();
        follower = gameObject.AddComponent<HandPoseFollower>();
        follower.Bind(hands, palm.transform, PoseHand.Right, PoseSource.BackFacingPalm);
        catcher = gameObject.AddComponent<PalmCatch>();
        catcher.Caught += OnCaught;
        catcher.Missed += OnMissed;
        catcher.Begin(prefabs, palm, floor, 10);
    }
    private void OnCaught(GameObject item) => Debug.Log("接住 " + item.name);
    private void OnMissed(GameObject item) => Debug.Log("漏接 " + item.name);
    public void EndCatch()
    {
        if (catcher != null)
        {
            catcher.Caught -= OnCaught;
            catcher.Missed -= OnMissed;
            catcher.enabled = false;
            Destroy(catcher);
            catcher = null;
        }
        if (follower != null)
        {
            follower.enabled = false;
            Destroy(follower);
            follower = null;
        }
    }
    private void OnDisable() => EndCatch();
}
```

默认每 0.2 秒尝试生成一个，起点为管理器局部坐标下高度 1 米、X/Z 各 ±1.5 米，物体沿世界向下以 0.5 米/秒下落。池已用完时等待下一次生成；调整 poolSize、interval、spawnHalfSize、height 和 fallSpeed 可改变节奏。地面应覆盖全部轨迹，跨出地面范围的落物达到 maxDropDistance 后也会判漏。Editor 用鼠标将模拟右掌置于落物路径上，确认接取一次；移开后确认漏接一次。中途退出再进入，应无旧实例继续下落。

### 生成参数和池中实例

| 参数 | 默认值 | 调整依据 |
|---|---|---|
| interval / poolSize | 0.2 秒 / 10 个 | 每个间隔尝试取一个空槽。池满时跳过本次生成；空闲槽轮流使用，多个 Prefab 按槽位循环分配 |
| spawnHalfSize / height | X、Z 各 ±1.5 米 / 局部 Y 为 1 米 | 相对管理器的局部空间生成，再沿世界向下运动。地面与眼镜坐标应在同一场景空间 |
| fallSpeed | 0.5 米/秒 | 决定玩家反应时间；从生成点到地面的垂直距离越大，在飞的实例越多 |
| catchDisplaySeconds | 1 秒 | 接住即通知 Caught，物体缩小并跟随掌心。展示结束或掌心消失后释放池位 |
| maxDropDistance | 10 米 | 从单个实例的出生世界高度累计下落到阈值即判漏，避免飞出地面后耗尽池位。设为 0 关闭；深井等场景可提高阈值 |

池在 Begin 时预建。完成后实例会被复用，业务若要长期保存结果，请保存分数、种类或世界位置；不要销毁池中实例，也不要把永久显示物挂在实例下。Stop 关闭并销毁本轮实例，管理器下次 Begin 时重新建池。Caught 表示触到指定掌心，Missed 可由触地或超过下落距离触发；停止点位不会把正在落下的物体计为漏接。

### 验证与排查

- 用单槽池接住一次并移开手，预期 Caught 一次，展示结束后同一槽可以再次生成。随后让物体穿过掌心外侧，预期 Missed 一次。
- 把生成区域移到地面边缘外，把 maxDropDistance 暂设为 0.5 米。持续运行多个周期，预期有连续漏接事件且还能生成新物体。
- 生成时中途退出，下一帧检查管理器子节点，预期无旧实例。再次进入后每个结果只计一次。
- 掌心可见却接不到时，确认 Begin 传入的是实际参与碰撞的那个 Collider，代理有 Trigger 且物理层允许接触。间隔正常但看不到连续生成时，检查池容量和在飞时间。
