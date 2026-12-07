# 手势抛掷

## 玩法效果

玩家伸出左手或右手，握拳把物体拿到掌心，稍作停留，再向前挥手。物体沿挥动方向飞出，受重力下落，在地面滚动一小段。点位可以在刚碰地时播放音效，在滚动结束时按最终位置放置特效或推进下一步。

### 拿取、持有与脱手

- **哪只手拿，就跟哪只手。** 点位预设下，单纯张掌时物体隐藏；握拳后物体立即出现在掌心，保持原始大小和绑定时的朝向。双手同时握拳时优先右手；持有期间另一只手伸过来也不会把物体抢走。
- **向前挥就能抛，无需松拳。** 拿起后的前 0.5 秒用于展示。之后，每 0.15 秒比较一次掌心的位置；这一段移动至少 0.10 米，方向与相机水平前向的点积至少为 0.25，才触发抛掷。快速上举会被过滤。慢慢把手伸远，累计距离很长，也可能达不到单个采样窗口的阈值。
- **丢手与脱手有不同表现。** 持有中丢失有效手部数据，物体回到绑定时的位置，按预设隐藏，下次握拳可重新拿取。已经抛出的物体继续飞行，此时收回手也能看到落地。
- **首次触地和最终位置是两个时刻。** 自由抛掷预设关闭首次回弹。识别到地面后开始计算滚动时间，约 0.6 秒后停止，报告最终世界坐标，并销毁本轮实例。在这里记录落点，标记才会和物体停止的位置一致。

### 在编辑器里看一遍

在功能模板页点击「打开手势演示场景」，按 Play，在 Game 视图右上角选「手势抛掷」。按住 G 观察物体出现在掌心，松开观察取消拿取；按一次 J 或点「模拟一次抛掷」，观察完整飞行、落点标记和计数。演示场景会为下一轮准备新球。

## 如何接入

### AI 接入步骤

适用于“每轮持有一个物体，挥动后交给物理系统飞行”。若要求左右手同时持续发射，读取同级文档 [双手射击](dual-hand-shooting.md)。

1. **定位接入点。** 在目标点位找到允许拿取、确认落点、退出交互的实际方法。记录眼镜相机、静态地面节点、抛掷物 Prefab 的资源来源。由点位提供计数、音效和剧情回调。
2. **定位实现。** 查找目标运行时程序集中的 `XY.HandThrow.UThrowManager`。需要引入时，从同名子目录 `hand-throw/` 复制下表四个脚本。演示专用的 `XY.GestureDemo` 类型及按钮方法不属于这套 API。
3. **按顺序开始。** 在活动节点上运行时添加管理器，其 Awake 会取得或创建输入组件。调用 `SetCamera(view)`、`ApplySettings(UThrowToolSettings.GripAndThrow)`、`SetGround(ground)`、`SetThrowFinishedAction(OnFinished)`。实例化本轮物体后调用 `SetTarget(instance)`。要张掌拿取时在 ApplySettings 之前修改预设。示例中的 BeginThrow、EndThrow 是点位自己实现的方法。
4. **明确所有权。** 把 Prefab 保存在点位资源中，另存本轮实例引用。默认预设会在完成回调后销毁实例；在飞行中退出则由点位清理实例及输入节点。一个管理器同一时刻绑定一个实例。
5. **最小验收。** Editor 按 G 拿取，松开时取消；按 J 完成一轮，自由抛掷只记录一次最终位置。再在球飞行中退出并重进，确认旧球消失且下一轮仍能完成。左右手真实追踪与失追恢复需要设备验证。

### 1. 复制四个脚本

从本文同名子目录 `hand-throw/` 或 Hub「源码」页复制到点位的运行时程序集，四个文件共享命名空间 `XY.HandThrow`。若项目已引入这套模板，可直接使用现有类型。

| 文件 | 负责的行为 |
|---|---|
| UThrow.cs | 在 Android 接收左右手数据，计算掌心位置；在 Editor 用键盘模拟右手 |
| UThrowManager.cs | 选择持有手、采样位移、驱动刚体、判断落地、完成与回收；包含碰撞转发组件 |
| UThrowToolSettings.cs | 定义可覆盖的参数和点位使用的 GripAndThrow 预设 |
| UThrowItem.cs | 给当前实例提供拿起、脱手、落地、回收四个阶段的事件 |

### 2. 准备相机、地面和目标物

- **相机**传玩家实际使用的眼镜相机。手上偏移沿相机的右、上、前轴计算，挥动方向用相机前向在水平面上的投影判断。未注入时回退到 Camera.main。
- **地面**传静态地面节点，最好预先配置与可见地面吻合的实体 Collider。SetGround 会启用该节点或子级的碰撞体，关闭 Trigger；缺少碰撞体时会在根节点补 BoxCollider。若碰撞体附有刚体，会被设为运动学并关闭重力。
- **抛掷物**传从本点位 Prefab 创建的实例。建议预配贴合外形的 Collider；SetTarget 会补齐缺少的 Rigidbody、Collider、UThrowItem 和碰撞转发。GripAndThrow 会在本轮结束后销毁实例，请保留 Prefab 供下一轮创建。

### 3. 初始化与完整接入示例

把下面方法放入点位的 MonoBehaviour 控制器，并引入 `UnityEngine`。进入抛掷阶段调用 BeginThrow，退出阶段调用 EndThrow。一个管理器同一时刻管理一个物体，示例每次 BeginThrow 都会清理上一轮。物体飞出后会脱离父节点，因此退出时需要单独清理 activeItem。

```csharp
private GameObject throwRoot;
private GameObject activeItem;

private void BeginThrow(Camera view, GameObject ground, GameObject itemPrefab)
{
    EndThrow();
    throwRoot = new GameObject("HandThrow");
    throwRoot.transform.SetParent(transform, false);
    var manager = throwRoot.AddComponent<XY.HandThrow.UThrowManager>();
    manager.SetCamera(view);
    manager.ApplySettings(XY.HandThrow.UThrowToolSettings.GripAndThrow);
    manager.SetGround(ground);
    manager.SetThrowFinishedAction(OnFinished);
    activeItem = Instantiate(itemPrefab, throwRoot.transform);
    manager.SetTarget(activeItem);
}

private void OnFinished(GameObject item, Vector3 position)
{
    Debug.Log($"抛掷完成 {item.name}，落点 {position}");
}

private void EndThrow()
{
    if (throwRoot != null)
    {
        throwRoot.SetActive(false);
        Destroy(throwRoot);
        throwRoot = null;
    }
    if (activeItem != null)
    {
        activeItem.SetActive(false);
        Destroy(activeItem);
        activeItem = null;
    }
}
```

### 4. 选择业务回调

在 SetTarget 之后可通过 `activeItem.GetComponent<XY.HandThrow.UThrowItem>()` 取得阶段事件。若要监听同一帧可能发生的拿取，也可以先在实例上取得或添加 UThrowItem，绑定事件后再 SetTarget。

| 希望做什么 | 接入位置 | 触发时刻 |
|---|---|---|
| 隐藏拿取提示 | grabAction | 物体进入掌心持有状态 |
| 播放挥出音效 | throwAction | 切换到物理飞行，已经写入初速度 |
| 播放触地反馈 | landAction | 自由抛掷时首次认定落地；同一轮只通知一次 |
| 计数、放置落点标记 | SetThrowFinishedAction(OnFinished) | 自由抛掷预设滚动结束后，参数是本轮实例和最终世界坐标 |
| 提示可以再次拿取 | returnAction | 开启回收时，返回动画抵达目标位置 |

预设会在完成回调返回后销毁物体。持续显示的标记应放在点位自己的节点下，保存回调给出的 position。开启 returnAfterFinish 后，完成回调先于返回动画；需要等回收结束的逻辑应接 returnAction。回收模式下，管理器在完成回调返回后仍要访问当前实例并启动返回动画；在回调内保存结果，把替换目标或结束该会话安排到该次调用结束之后。

### 5. 调整手感

以下是 **GripAndThrow 点位预设**的值。`UThrowToolSettings.Default` 的字段均未赋值，传给 ApplySettings 会保留管理器当前参数。若只想把握拳换成张掌，可以这样写：

```csharp
var settings = XY.HandThrow.UThrowToolSettings.GripAndThrow;
settings.requireOpenPalmToGrab = true;
manager.ApplySettings(settings);
```

| 参数 | 点位预设 | 何时调整 |
|---|---|---|
| requireOpenPalmToGrab | false | 改为 true 后需先张掌拿取，拿到后仍可握拳挥出 |
| enableShrinkToHand / moveToHandDuration | false / 0.35 秒 | 开启后从出生点飞向掌心，时长只在飞向手时生效 |
| holdScale / alignHeldRotationToCamera | 1 / false | 调整掌心中物体的大小，或让它随相机水平朝向旋转 |
| handOffset | (0, 0, 0) 米 | 物体挡住手或穿进掌心时，沿相机局部轴微调 |
| minimumHoldDuration | 0.5 秒 | 刚拿到就误抛时增加；需要更快连续动作时缩短 |
| throwSampleTime / throwMinDistance | 0.15 秒 / 0.10 米 | 经常挥不出时，先检查单个窗口的位移，再调整距离 |
| throwMinForwardDot | 0.25 | 增大后需挥得更正，减小后允许更偏向侧面 |
| throwPower / minimumThrowSpeed | 3.5 / 1.8 米每秒 | 已能稳定脱手，但物体飞得太近时调整 |
| enableBounce / nonReturnLandDuration | false / 0.6 秒 | 控制首次落地回弹，以及不回收时触地后保留多久 |
| returnAfterFinish | false | 开启后回到可见手掌或原始位置，可重复使用同一实例 |

### 6. 自由抛、指定终点与辅助抛掷

- **自由抛**沿手的位移方向发射，初速度随挥动速度增加，并叠加少量向上速度。调用 ClearThrowEndPoint 可恢复这种模式。
- **固定终点**先调用 SetThrowEndPoint(worldPoint)，再等待玩家正常挥手。控制器按重力计算抵达该点的初速度；进入终点约 0.2 米范围即可走完成流程。这种模式的 landAction 也可能由到达终点触发，不能用它证明物体确实碰到了地面。
- **引导或超时辅助**调用 ThrowTargetToGroundPoint(worldPoint) 会立即发射当前物体，之后仍要经过碰地、滚动和停止。没有绑定实例，或当前正在飞行、落地、回收时，会返回 false。复用同一个管理器并切回自由抛时调用 ClearThrowEndPoint。

### 7. 平台输入与验证

| 环境或操作 | 预期表现 |
|---|---|
| Editor，Game 视图获得焦点 | G 模拟右手握拳，H 模拟右手张掌；J 自动持有约 2.2 秒，再用约 0.3 秒向前挥动 0.4 米。使用旧 Input Manager 或 Both |
| Android，分别只伸左手、只伸右手 | 两只手都能独立发起一轮。真机适配需要引用提供 Rokid.UXR.Interaction 的 SDK；掌心从手腕和中指掌指关节估算，骨骼不可用时回退到手部位置 |
| 持有时遮住当前手，再恢复追踪 | 当前拿取取消；重新满足拿取手势后能再次持有。只丢另一只手时，正在持有的手继续工作 |
| 抛出后立即退出，再进入 | 旧球和输入组件已清理，新球从等待拿取开始；一次抛出只记录一次完成 |
| 切换为张掌拿取 | 按住 H 能显示物体；只握拳不能开始拿取。真机再确认左右手切换、方向容差和实际力度 |

### 8. 常见问题

- **按 H 没有球，按 G 有。** 这是 GripAndThrow 的握拳拿取行为。若玩法需要摊开手就显示，修改 requireOpenPalmToGrab，并重新调用 ApplySettings。
- **球已在掌心，但挥不出去。** 先等持有保护结束，然后朝相机水平前方做一次短促挥动。只松拳、缓慢平移或快速上举都可能达不到触发条件。若 J 可抛、真机不可抛，优先核对眼镜相机、当前手的追踪状态与采样窗口内位移。
- **球飞出后一直不计数。** 自由抛的 0.6 秒从认定落地时开始。检查飞行路径下方是否有启用的实体地面、物理层是否允许碰撞，以及是否把计数接到了完成回调。球飞出地面范围时，模板没有按飞行时长自动完成的兜底。
- **落点特效一闪就消失。** 若特效是抛掷物的子节点，会随实例一起销毁。用完成回调的世界坐标，把特效创建在点位持有的独立节点下。
