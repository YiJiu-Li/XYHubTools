# 双手射击

把这份模板复制到点位工程后，玩家不需要手柄或按钮：抬起一只手，在手势追踪有效时，掌心会出现一条约 6 米的虚线，弹体从掌心前方持续发出。移动手掌改变起点，转头改变方向；双手同时有效时左右各一条线、各自发射。遮住或放下某一只手，该手停发并隐藏虚线，另一只手继续；重新被追踪到后恢复射击。

模板只负责“手势输入 → 瞄准线 → 发射 → 命中/超时回收”这一段通用能力。命中后扣血、计分、播放音效、推进剧情仍由点位自己的命中回调决定。

## 玩法效果

- **持续发射，不是一次一发。** 只要手部追踪有效且射击开关打开，控制器按每只手独立的冷却持续生成弹体。默认每只手 0.8 秒一发。
- **掌心是起点。** 瞄准虚线从掌心开始；弹体从掌心沿瞄准方向前移约 0.2 米生成，避开手部网格。手掌移动时，起点跟着移动。
- **方向来自头显，不来自手骨朝向。** 手只提供位置，方向统一使用相机朝向。平视和抬头沿视线发射；低头时只保留一半俯角，避免近距离射击时弹道过度下压。这个比例可以改。
- **左右完全独立。** 左右手分别记录追踪状态、上次发射时间和瞄准线。左手冷却不影响右手；一只手丢失追踪时另一只手照常工作。
- **追踪丢失立即停发并隐藏。** 当平台报告追踪失败、手势类型为 None 或手掌朝向为 None 时，该手不再产生新弹体，虚线隐藏；再次收到有效手势后恢复，不需要重新进入点位。
- **只打目标，穿过其他实体。** 弹体自身的碰撞体会在运行时设为 Trigger，因此会实际穿过非目标层的实体墙、道具和其他弹体，不会被挡住，也不会和它们互相弹开；只有目标层内的碰撞体才会触发命中。命中时在接触点生成可选命中特效，并回调目标、手别、接触点、法线和弹体。弹体随后回收；未命中任何目标层时按存活时间超时回收。
- **退出可清理、可快速重进。** 点位退出时调用清理方法会结束输入会话、清空双手有效状态、隐藏两条线、销毁在飞弹体和仍在播放的命中特效，并重置冷却；同一控制器再次进入时以新的手部样本为准，新有效样本的第一发不需要等待上一轮冷却。临时关闭射击不会清空手部状态，重新开放后可立即续发。

示例手感参考：发射间隔 `0.8` 秒，弹速 `18` 米/秒，存活 `2` 秒，虚线 `6` 米，低头俯角保留 `0.5`。这些值是控制器的私有序列化字段，可在 Inspector 查看。当前公开 API 没有对应的调参方法。

## 如何接入

### AI 接入步骤

适用于“手被追踪期间，从掌心持续发射”。要实现“拿住一个物体再挥手抛出”，读取同级文档 [手势抛掷](hand-throw.md)。

1. **定位接入点。** 找到目标点位开放射击的阶段、离开该阶段的方法，以及接收命中结果的业务方法。确认玩家相机、左右弹体 Prefab 和目标 Collider 所在层的实际来源。资源就绪后再开始。
2. **定位实现。** 检查目标运行时程序集是否已有兼容的 `XY.DualHandShooting.DualHandShootingController`。需要引入时，从本文同名子目录 `dual-hand-shooting/` 取下表五个文件。演示场景中的 `XY.GestureDemo` 类型仅用于编辑器演示。
3. **接线顺序。** 进入阶段时运行时取得或添加控制器，调用 `Initialize(viewCamera, leftProjectile, rightProjectile, targetLayers, hitEffect)`，绑定一次 `ShotHit`，再调用 `SetShootingEnabled(true)`。其中 `targetLayers` 是位掩码；已知层索引时用 `1 << layerIndex` 构造。
4. **退出与重进。** 本阶段的退出路径先解绑同一个命名回调，再调用 `StopAndCleanup()`。短暂暂停才使用 `SetShootingEnabled(false)`。重复进入前结束上一会话。
5. **最小验收。** Editor 仅打开左手，确认只有左侧发射；打开右手后命中目标，观察每发只通知一次。带着在飞弹体退出并重进，确认没有残留弹体或重复计分。Android 手部追踪另行记录设备实测结果。

### 1. 复制源码

把同名子目录 `dual-hand-shooting/` 下的 5 个 C# 文件复制到点位自己的脚本目录或程序集：

| 文件 | 作用 |
|---|---|
| `DualHandShootingController.cs` | 运行时初始化、左右手状态、持续发射、冷却、命中回调、退出清理 |
| `DualHandProjectile.cs` | 弹体飞行、目标层命中、接触点、超时回收、单次回调保护 |
| `DualHandAimGuide.cs` | 左右两条约 6 米虚线、材质与销毁 |
| `RokidHandTrackingInput.cs` | Android 真机的 Rokid 手部 SDK 订阅、骨骼读取和解绑 |
| `DualHandEditorInput.cs` | Editor 独立模拟，不引用 Rokid SDK |

全部文件使用命名空间 `XY.DualHandShooting`。如果点位工程里已经复制过同名类型，改成一个点位自己的命名空间，或只保留一份公共实现，不要在同一程序集里放两份。

源码不依赖示例点位的 Prefab、资源名、资源标识、日志前缀或业务类型。复制后只需要绑定点位自己的相机、弹体和目标层。

### 2. 准备资源

- **相机**：通常传 `Camera.main` 或点位自己的 AR 相机。为空时控制器会回退 `Camera.main`，仍为空则暂停发射并输出一次警告。
- **左手弹体 / 右手弹体**：任意带可视表现的 Prefab。没有 `Rigidbody` 时控制器会自动添加；没有碰撞体时会补一个约 0.35 米半径的球形碰撞体。弹体上的碰撞体会在运行时统一设为 Trigger，用来穿过非目标实体；请把碰撞体挂在弹体根节点或与弹体同一个刚体下。两路可以只配置一路，缺少的一路只显示瞄准线、不发射。左右可以使用同一 Prefab，也可以各自换模型。
- **命中特效（可选）**：空值时命中仍然回调，只是不生成特效。特效生成在场景根，不跟随点位对象；可以包含多个粒子系统，控制器按最长播放时间销毁，退出清理时立即收回仍在播放的特效。
- **目标层**：只有位于该 `LayerMask` 内的碰撞体会被判为命中。演示或测试时记得把目标物体放到对应层，否则弹体会穿过并超时回收。
- **瞄准线材质**：运行时自动创建，不占项目资源。优先使用 URP Unlit，找不到时依次回退到 Sprites/Default、Unlit/Transparent、Standard。

### 3. 创建并初始化控制器

控制器要求挂在场景中的普通 GameObject 上。点位进入时创建或复用，然后调用：

```csharp
controller.Initialize(
    viewCamera,          // Camera，手部起点和瞄准方向都基于它
    leftProjectile,      // 左手弹体 Prefab
    rightProjectile,     // 右手弹体 Prefab，可为 null
    targetLayers,        // LayerMask，只有这些层算命中
    hitEffect);          // 可选命中特效 Prefab，可为 null
```

`Initialize` 会创建瞄准线、绑定平台输入并重置冷却，但不会自动开放射击。确认点位已经进入可战斗状态后，再调用：

```csharp
controller.SetShootingEnabled(true);
```

关闭射击用 `SetShootingEnabled(false)`：立即停发并隐藏两条线，保留手部追踪状态，已经在飞的弹体保留到命中或超时；重新开放后有效手可以立即续发。点位退出时用 `StopAndCleanup()`：结束输入会话、清空双手有效状态、停发、隐藏、销毁在飞弹体和仍在播放的命中特效，并重置冷却。

### 4. 接收命中

```csharp
// 进入时绑定；退出时使用 controller.ShotHit -= OnShotHit。
controller.ShotHit += OnShotHit;
```

回调在弹体命中目标层时触发一次。不要在回调里再次销毁弹体或调用清理；弹体随后会自行回收。点位可以在回调里扣血、加分、播放音效或推进流程。

### 5. 退出与再次进入

```csharp
private void OnDisable()
{
    if (controller == null) return;
    controller.ShotHit -= OnShotHit;
    controller.StopAndCleanup();
}
```

同一个控制器清理后，若沿用已有资源，调用 `SetShootingEnabled(true)` 即可重新开放；若需要更换资源，先调用 `Initialize` 再调用 `SetShootingEnabled(true)`。`Initialize` 会清空上一会话的双手状态，`SetShootingEnabled(true)` 会恢复输入并重置冷却；两者都要等新的有效手部样本到达后才发射，新样本的第一发立即有效。如果点位每次进入都新建控制器，销毁旧对象前同样调用 `StopAndCleanup()`，避免旧弹体、旧特效或旧手部状态残留。

### 6. 完整接入示例

下面的组件演示一个最小点位：进入时创建控制器并开放射击，命中后打印手别和接触点，退出时清理。

```csharp
using UnityEngine;
using XY.DualHandShooting;

public sealed class DualHandShootingPointExample : MonoBehaviour
{
    private DualHandShootingController controller;

    // 由点位在资源就绪且允许射击时调用。
    public void BeginShooting(Camera viewCamera, GameObject leftProjectile,
        GameObject rightProjectile, LayerMask targetLayers, GameObject hitEffect = null)
    {
        EndShooting();
        EnsureController();
        controller.Initialize(
            viewCamera != null ? viewCamera : Camera.main,
            leftProjectile,
            rightProjectile,
            targetLayers,
            hitEffect);
        controller.ShotHit += OnShotHit;
        controller.SetShootingEnabled(true);
    }

    public void EndShooting()
    {
        if (controller == null)
            return;
        controller.ShotHit -= OnShotHit;
        controller.StopAndCleanup();
    }

    private void OnDisable() => EndShooting();

    private void EnsureController()
    {
        if (controller != null)
            return;
        var go = new GameObject("DualHandShooting");
        go.transform.SetParent(transform, false);
        controller = go.AddComponent<DualHandShootingController>();
    }

    private void OnShotHit(DualHandShotHit hit)
    {
        Debug.Log($"命中 {hit.Target.name}，手别 {hit.Hand}，接触点 {hit.Point}");
    }
}
```

BeginShooting 和 EndShooting 是示例提供的点位方法。分别从已有的交互阶段入口和退出回调调用；OnDisable 兼顾宿主被禁用的情况。

### 7. 参数

| 参数 | 默认值 | 说明 |
|---|---:|---|
| `fireInterval` | 0.8 秒 | 同一只手两次发射的最小间隔 |
| `projectileSpeed` | 18 米/秒 | 弹体速度 |
| `projectileLifetime` | 2 秒 | 未命中时的最长存活时间 |
| `downwardAimScale` | 0.5 | 低头时保留的俯角比例，0.5 表示只下压一半 |
| `muzzleOffset` | 0.2 米 | 弹体从掌心沿瞄准方向前移的距离；瞄准虚线仍从掌心起 |
| `guideLength` | 6 米 | 掌心虚线长度 |

`Initialize` 传入的目标层、左右弹体和命中特效会覆盖 Inspector 中的同名字段。运行中还可以通过 `AimRotation`、`IsHandTracked(side)`、`ActiveProjectileCount` 读取当前状态。

## 平台与输入

### Android 真机

`RokidHandTrackingInput.cs` 只在 `UNITY_ANDROID && !UNITY_EDITOR` 下编译，通过 `GesEventInput.OnTrackedFailed` 和 `GesEventInput.OnRenderHand` 订阅，读取 `SkeletonIndexFlag.PALM` 的掌心 Pose。手势有效的判定是：

```text
gesture_type != GestureType.None && hand_orientation != HandOrientation.None
```

不要求必须张开五指，也不要求先握拳再张开。收到空的手势数据、`GesEventInput.Instance` 不可用或追踪失败时，该手会立即标记为无效，不会保留上一帧的有效状态。订阅与解绑使用完全相同的宏条件；控制器清理和销毁时都会解绑，避免重建点位后重复回调。

真机要求目标工程已经包含 Rokid UXR 手部 SDK。没有 SDK 的工程只能运行 Editor 模拟，不能编译 Android 真机包。

### Editor 模拟

Editor 下控制器会自动挂上 `DualHandEditorInput`，不引用 Rokid SDK：

- 运行后按住 `L` / `R` 模拟左手 / 右手；也可以在 Game 视图左上角点开关。
- 手掌位置固定在相机前下方，移动或旋转相机会同步改变起点和方向。
- 关闭 `keyboardSimulation` 和 `showOverlay` 后，可以纯脚本调用 `controller.SetHandInput(DualHandSide.Left, true, palmPosition)` 做自动化验证。
- 调用 `SetHandInput(side, false, ...)` 可模拟追踪丢失；再次传 `true` 即恢复。

## 验证

建议按下面顺序验证，Editor 和 Android 真机分别记录：

1. **编译**：5 个源码文件复制到点位程序集后无编译错误；Editor 模拟文件在非 Editor 平台不参与编译。
2. **单手持有效路径**：开放射击，只给左手有效输入。左手出现虚线并按间隔持续发射；右手无线、无弹体。
3. **双手与冷却**：左右手同时有效，两条线颜色和起点分开；两只手各自按 `fireInterval` 发射，互不占用冷却。
4. **方向修正**：相机平视时弹道与视线一致；低头约 40° 时弹道约下压 20°；抬头不额外修正。
5. **失追与恢复**：对控制器调用 `SetHandInput(DualHandSide.Left, false, default)`，左手线立即隐藏、不再新增弹体，右手继续；恢复左手后线重新出现并继续发射。
6. **开关**：`SetShootingEnabled(false)` 后两条线隐藏、没有新增弹体；重新开放后首发立即出现。
7. **命中**：目标位于 `targetLayers` 内时只回调一次，手别正确，接触点在目标表面，命中特效出现在接触点；非目标层碰撞不触发回调。
8. **超时**：朝空处发射，弹体在 `projectileLifetime` 后消失，不产生命中回调。
9. **退出清理**：有弹体在飞时调用 `StopAndCleanup()`，场景中无残留弹体、无线、无后续回调；双手都变为未追踪，适配器在清理后迟到的写回不会让旧手复活。重新开放后没有新样本时零弹零线；只恢复一只手时只发一路；新有效样本的第一发立即出现。
10. **命中反馈生命周期**：命中特效生成在场景根，按最长粒子时长销毁；命中当帧调用 `StopAndCleanup()` 时特效立即停止并回收，快速重进不会看到旧特效。
11. **穿过非目标实体**：在发射路径上放一堵非 Trigger 的实体墙，墙后放目标层物体；弹体应穿过墙并命中后方目标。两个弹体对向飞行时应互相穿过，不触发命中回调。
12. **刚体配置**：弹体 Prefab 使用 kinematic 或 dynamic `Rigidbody` 都能运行；kinematic 配置下日志中不应出现 velocity/angularVelocity 相关警告。
13. **缺资源**：只配置左手弹体、命中特效留空，右手只显示虚线；全过程无空引用异常。
14. **Android**：用包含 Rokid UXR 手部 SDK 的工程构建 Android，确认真机左右手追踪、失追恢复、空手势/空实例失效和退出重进。没有设备时明确记录为未验证，不要用 Editor 结果代替真机结论。

## 常见问题

- **有虚线但不发射**：检查对应手的弹体 Prefab 是否为空、射击开关是否打开、目标是否只影响命中而不影响发射。
- **弹体穿过目标**：弹体自身是 Trigger，会穿过非目标实体；如果连目标也没命中，确认目标在 `targetLayers` 内并且有碰撞体（Trigger 或非 Trigger 都可以）。目标不在目标层时弹体会按预期穿过去。
- **Editor 没反应**：确认进入了 Play Mode，Game 视图有焦点；或直接调用 `SetHandInput` 排除输入模拟问题。
- **两条线颜色很淡**：检查当前渲染管线是否支持所选 Shader；模板会按 URP Unlit → Sprites/Default → Unlit/Transparent → Standard 回退。
- **重进后第一发要等**：不要在关闭射击后手工保留旧冷却；使用 `SetShootingEnabled(true)` 或 `StopAndCleanup()`，两者都会重置冷却。
- **同一工程复制多份报类型重复**：每个点位使用独立程序集，或只保留一份公共实现并从各点位引用。

## 与点位业务的分界

模板不包含开场视频、Boss 阶段、NPC、奖励、计分、血条、连击或任何示例点位资源。它只依赖 Unity 基础组件和目标工程提供的 Rokid 手部 SDK（仅 Android 真机路径）。点位决定何时开放射击、命中后发生什么，以及何时退出清理。
