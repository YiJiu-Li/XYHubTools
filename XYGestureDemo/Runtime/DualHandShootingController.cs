#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

namespace XY.GestureDemo.DualHandShooting
{
    /// <summary>射击手别。左右手各自维护追踪状态、瞄准线和冷却。</summary>
    public enum DualHandSide
    {
        Left = 0,
        Right = 1
    }

    /// <summary>一次有效命中。手别、目标、接触点和弹体都随回调提供。</summary>
    public struct DualHandShotHit
    {
        public DualHandSide Hand;
        public GameObject Target;
        public Collider Collider;
        public Vector3 Point;
        public Vector3 Normal;
        public GameObject Projectile;
    }

    /// <summary>
    /// 双手掌心射击控制器。点位在进入时调用 Initialize 传入相机、左右弹体、
    /// 命中特效和目标层，再用 SetShootingEnabled 开放/关闭射击；退出时调用
    /// StopAndCleanup 清理在飞弹体、瞄准线和冷却。
    /// 手势追踪由平台输入适配器写入；Editor 使用独立的模拟输入组件。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DualHandShootingController : MonoBehaviour
    {
        private sealed class HandRuntime
        {
            public readonly DualHandSide Side;
            public bool Valid;
            public Vector3 PalmPosition;
            public float LastFireTime = float.NegativeInfinity;

            public HandRuntime(DualHandSide side)
            {
                Side = side;
            }

            public int Index => (int)Side;
        }

        [Header("运行时资源（也可由 Initialize 传入）")]
        [SerializeField] private Camera viewCamera;
        [SerializeField] private GameObject leftProjectilePrefab;
        [SerializeField] private GameObject rightProjectilePrefab;
        [SerializeField] private GameObject hitEffectPrefab;
        [SerializeField] private LayerMask targetLayers = ~0;

        [Header("射击参数")]
        [Tooltip("同一只手两次发射的最小间隔（秒）。")]
        [SerializeField, Min(0.05f)] private float fireInterval = 0.8f;
        [Tooltip("弹体飞行速度（米/秒）。")]
        [SerializeField, Min(0.1f)] private float projectileSpeed = 18f;
        [Tooltip("弹体最长存活时间（秒），超时自动回收。")]
        [SerializeField, Min(0.1f)] private float projectileLifetime = 2f;
        [Tooltip("低头时保留的俯角比例。0.5 表示只下压一半俯角。")]
        [SerializeField, Range(0f, 1f)] private float downwardAimScale = 0.5f;
        [Tooltip("弹体从掌心沿瞄准方向前移的距离（米）。示例默认两段各 0.1 米，合计 0.2 米。")]
        [SerializeField, Min(0f)] private float muzzleOffset = 0.2f;
        [Tooltip("掌心瞄准虚线长度（米）。")]
        [SerializeField, Min(0.5f)] private float guideLength = 6f;

        /// <summary>命中指定层目标时触发一次；接触点、手别和目标都在参数中。</summary>
        public event Action<DualHandShotHit> ShotHit;

        private readonly HandRuntime[] hands =
        {
            new HandRuntime(DualHandSide.Left),
            new HandRuntime(DualHandSide.Right)
        };
        private readonly List<DualHandProjectile> activeProjectiles = new List<DualHandProjectile>();
        private readonly List<GameObject> activeHitEffects = new List<GameObject>();
        private DualHandAimGuide aimGuide;
        private bool initialized;
        private bool shootingEnabled;
        private bool acceptingHandInput = true;
        private bool shuttingDown;
        private bool warnedCamera;
        private bool warnedLeftProjectile;
        private bool warnedRightProjectile;

        public bool IsInitialized => initialized;
        public bool ShootingEnabled => shootingEnabled;
        public bool AcceptsHandInput => acceptingHandInput;
        public bool IsHandTracked(DualHandSide side) => hands[(int)side].Valid;
        public int ActiveProjectileCount => activeProjectiles.Count;
        public float MuzzleOffset => muzzleOffset;
        public float GuideLength => guideLength;
        public Vector3 LastSpawnPosition { get; private set; }

        /// <summary>当前仍在场景中播放的命中特效数量。</summary>
        public int ActiveHitEffectCount
        {
            get
            {
                PruneHitEffects();
                return activeHitEffects.Count;
            }
        }

        /// <summary>当前头显朝向经过低头半俯角修正后的瞄准旋转。</summary>
        public Quaternion AimRotation
        {
            get
            {
                Camera camera = ResolveCamera();
                Quaternion view = camera != null ? camera.transform.rotation : transform.rotation;
                return ResolveShootingRotation(view, downwardAimScale);
            }
        }

        /// <summary>
        /// 运行时初始化。相机为空时回退 Camera.main；左右弹体允许只配置一路；
        /// 命中特效可空；目标层用于判断弹体是否算命中。
        /// </summary>
        public void Initialize(
            Camera camera,
            GameObject leftProjectile,
            GameObject rightProjectile,
            LayerMask targetLayerMask,
            GameObject hitEffect = null)
        {
            viewCamera = camera != null ? camera : viewCamera;
            leftProjectilePrefab = leftProjectile;
            rightProjectilePrefab = rightProjectile;
            hitEffectPrefab = hitEffect;
            targetLayers = targetLayerMask;
            warnedCamera = false;
            warnedLeftProjectile = false;
            warnedRightProjectile = false;
            EnsureInitialized();
            // 重新进入时丢弃上一会话的手部状态，等待新的有效样本。
            acceptingHandInput = true;
            BindPlatformInput();
            ClearHands();
            ResetCooldowns();
        }

        /// <summary>开放或关闭射击。关闭时立即隐藏两条瞄准线，但保留在飞弹体。</summary>
        public void SetShootingEnabled(bool enabled)
        {
            if (shootingEnabled == enabled)
                return;

            shootingEnabled = enabled;
            if (!enabled)
            {
                // 临时关闭只停发并隐藏瞄准线，保留手部追踪状态，重新开放后可立即续发。
                HideGuides();
                return;
            }

            // 重新开放（包括退出后快速重进）时恢复输入、清除上一轮冷却，保证首发立即生效。
            acceptingHandInput = true;
            BindPlatformInput();
            ResetCooldowns();
        }

        /// <summary>
        /// 停止射击并彻底清理：结束输入会话、清空双手有效状态、隐藏瞄准线、
        /// 销毁在飞弹体和仍在播放的命中特效，并重置冷却。
        /// </summary>
        public void StopAndCleanup()
        {
            shootingEnabled = false;
            acceptingHandInput = false;
            UnbindPlatformInput();
            ClearHands();
            shuttingDown = true;
            for (int i = activeProjectiles.Count - 1; i >= 0; i--)
            {
                DualHandProjectile projectile = activeProjectiles[i];
                if (projectile != null)
                    projectile.Abort();
            }
            activeProjectiles.Clear();
            ClearHitEffects();
            shuttingDown = false;
            ResetCooldowns();
        }

        /// <summary>
        /// 平台输入适配器和 Editor 模拟都通过这里写入一只手的状态。
        /// tracked 为 false 时该手停发并隐藏瞄准线，另一只手不受影响。
        /// </summary>
        public void SetHandInput(DualHandSide side, bool tracked, Vector3 palmPosition)
        {
            // 退出清理后、重新初始化/开放射击前，忽略适配器迟到的写回，避免旧会话状态复活。
            if (!acceptingHandInput)
                return;

            HandRuntime hand = hands[(int)side];
            bool wasValid = hand.Valid;
            bool valid = tracked && IsFinite(palmPosition);
            hand.Valid = valid;
            hand.PalmPosition = valid ? palmPosition : default;

            if (!valid && wasValid)
                aimGuide?.SetHand(hand.Index, false, default, default, guideLength);
        }

        /// <summary>
        /// 头显朝向修正：平视和抬头保持原方向；低头时只保留 downwardScale 比例的俯角。
        /// 例如俯角 40°、比例 0.5 时输出俯角 20°。
        /// </summary>
        public static Quaternion ResolveShootingRotation(Quaternion viewRotation, float downwardScale)
        {
            float scale = Mathf.Clamp01(downwardScale);
            Vector3 forward = viewRotation * Vector3.forward;
            if (forward.y >= 0f)
                return viewRotation;

            Vector3 horizontalRight = Vector3.Cross(Vector3.up, forward);
            if (horizontalRight.sqrMagnitude < 0.000001f)
                horizontalRight = Vector3.ProjectOnPlane(viewRotation * Vector3.right, Vector3.up);
            if (horizontalRight.sqrMagnitude < 0.000001f)
                return viewRotation;

            float downwardPitch = Mathf.Asin(Mathf.Clamp01(-forward.y)) * Mathf.Rad2Deg;
            float pitchCorrection = downwardPitch * (1f - scale);
            return Quaternion.AngleAxis(-pitchCorrection, horizontalRight.normalized) * viewRotation;
        }

        private Camera ResolveCamera()
        {
            if (viewCamera != null)
                return viewCamera;
            viewCamera = Camera.main;
            if (viewCamera == null && !warnedCamera)
            {
                warnedCamera = true;
                Debug.LogWarning("[双手射击] 未指定相机，暂停发射。");
            }
            return viewCamera;
        }

        private void Awake()
        {
            EnsureInitialized();
        }

        private void OnEnable()
        {
            EnsureInitialized();
            // 组件重新启用等同一次进入：恢复输入并允许新样本立即首发。
            acceptingHandInput = true;
            BindPlatformInput();
            ResetCooldowns();
        }

        private void OnDisable()
        {
            StopAndCleanup();
        }

        private void OnDestroy()
        {
            StopAndCleanup();
            UnbindPlatformInput();
            if (aimGuide != null)
                aimGuide.Dispose();
            aimGuide = null;
            initialized = false;
        }

        private void EnsureInitialized()
        {
            if (initialized)
                return;

            aimGuide = GetComponent<DualHandAimGuide>();
            if (aimGuide == null)
                aimGuide = gameObject.AddComponent<DualHandAimGuide>();
            aimGuide.Initialize(transform, guideLength);
            BindPlatformInput();
            initialized = true;
        }

        private void BindPlatformInput()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            RokidHandTrackingInput input = GetComponent<RokidHandTrackingInput>();
            if (input == null)
                input = gameObject.AddComponent<RokidHandTrackingInput>();
            input.Bind(this);
#elif UNITY_EDITOR
            DualHandEditorInput input = GetComponent<DualHandEditorInput>();
            if (input == null)
                input = gameObject.AddComponent<DualHandEditorInput>();
            input.Bind(this);
#else
            // 非 Android 播放器没有默认手部输入，点位可通过 SetHandInput 自行注入。
#endif
        }

        private void UnbindPlatformInput()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            RokidHandTrackingInput input = GetComponent<RokidHandTrackingInput>();
            if (input != null)
                input.Unbind();
#elif UNITY_EDITOR
            DualHandEditorInput input = GetComponent<DualHandEditorInput>();
            if (input != null)
                input.Unbind();
#endif
        }

        private void Update()
        {
            if (!initialized || !shootingEnabled || shuttingDown || !acceptingHandInput)
                return;

            Camera camera = ResolveCamera();
            if (camera == null)
            {
                HideGuides();
                return;
            }

            Quaternion aim = ResolveShootingRotation(camera.transform.rotation, downwardAimScale);
            Vector3 forward = aim * Vector3.forward;
            for (int i = 0; i < hands.Length; i++)
            {
                HandRuntime hand = hands[i];
                if (!hand.Valid)
                {
                    aimGuide?.SetHand(hand.Index, false, default, default, guideLength);
                    continue;
                }

                aimGuide?.SetHand(hand.Index, true, hand.PalmPosition, forward, guideLength);
                if (Time.time - hand.LastFireTime < fireInterval)
                    continue;

                if (TryFire(hand, aim))
                    hand.LastFireTime = Time.time;
            }
        }

        private bool TryFire(HandRuntime hand, Quaternion aim)
        {
            GameObject prefab = hand.Side == DualHandSide.Left
                ? leftProjectilePrefab
                : rightProjectilePrefab;
            if (prefab == null)
            {
                if (hand.Side == DualHandSide.Left)
                {
                    if (!warnedLeftProjectile)
                    {
                        warnedLeftProjectile = true;
                        Debug.LogWarning("[双手射击] 左手弹体未配置，保持瞄准但不发射。");
                    }
                }
                else if (!warnedRightProjectile)
                {
                    warnedRightProjectile = true;
                    Debug.LogWarning("[双手射击] 右手弹体未配置，保持瞄准但不发射。");
                }
                return false;
            }

            Vector3 position = hand.PalmPosition + aim * Vector3.forward * Mathf.Max(0f, muzzleOffset);
            LastSpawnPosition = position;
            GameObject instance = Instantiate(prefab, position, aim);
            instance.SetActive(true);

            DualHandProjectile projectile = instance.GetComponent<DualHandProjectile>();
            if (projectile == null)
                projectile = instance.AddComponent<DualHandProjectile>();

            activeProjectiles.Add(projectile);
            projectile.Launch(
                hand.Side,
                aim * Vector3.forward,
                projectileSpeed,
                projectileLifetime,
                targetLayers,
                HandleProjectileHit,
                HandleProjectileExpired);
            return true;
        }

        private void HandleProjectileHit(
            DualHandProjectile projectile,
            Collider other,
            Vector3 point,
            Vector3 normal)
        {
            activeProjectiles.Remove(projectile);
            if (shuttingDown || other == null)
                return;

            // 先放特效再回调，保证业务在回调里能看到接触点特效已经生成。
            SpawnHitEffect(point, normal);

            ShotHit?.Invoke(new DualHandShotHit
            {
                Hand = projectile.Hand,
                Target = other.gameObject,
                Collider = other,
                Point = point,
                Normal = normal,
                Projectile = projectile != null ? projectile.gameObject : null
            });
        }

        private void HandleProjectileExpired(DualHandProjectile projectile)
        {
            activeProjectiles.Remove(projectile);
        }

        private void SpawnHitEffect(Vector3 point, Vector3 normal)
        {
            if (hitEffectPrefab == null)
                return;

            Quaternion rotation = normal.sqrMagnitude > 0.000001f
                ? Quaternion.FromToRotation(Vector3.up, normal.normalized)
                : Quaternion.identity;
            GameObject effect = Instantiate(hitEffectPrefab, point, rotation);
            // 反馈始终挂在场景根，不跟随点位对象一起被回收。
            effect.transform.SetParent(null, true);
            effect.SetActive(true);

            float duration = 1f;
            ParticleSystem[] systems = effect.GetComponentsInChildren<ParticleSystem>(true);
            foreach (ParticleSystem particles in systems)
            {
                if (particles == null)
                    continue;
                ParticleSystem.MainModule main = particles.main;
                duration = Mathf.Max(
                    duration,
                    main.startDelay.constantMax + main.duration + main.startLifetime.constantMax);
            }

            PruneHitEffects();
            activeHitEffects.Add(effect);
            Destroy(effect, duration);
        }

        private void ClearHitEffects()
        {
            for (int i = activeHitEffects.Count - 1; i >= 0; i--)
            {
                GameObject effect = activeHitEffects[i];
                if (effect == null)
                    continue;
                // 先停掉渲染和粒子，再销毁，退出当帧就不再显示。
                effect.SetActive(false);
                DestroyOwned(effect);
            }
            activeHitEffects.Clear();
        }

        private void PruneHitEffects()
        {
            for (int i = activeHitEffects.Count - 1; i >= 0; i--)
            {
                if (activeHitEffects[i] == null)
                    activeHitEffects.RemoveAt(i);
            }
        }

        private void ClearHands()
        {
            for (int i = 0; i < hands.Length; i++)
            {
                hands[i].Valid = false;
                hands[i].PalmPosition = default;
            }
            HideGuides();
        }

        private static void DestroyOwned(UnityEngine.Object target)
        {
            if (target == null)
                return;
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                UnityEngine.Object.DestroyImmediate(target);
                return;
            }
#endif
            UnityEngine.Object.Destroy(target);
        }

        private void HideGuides()
        {
            if (aimGuide == null)
                return;
            aimGuide.SetHand(0, false, default, default, guideLength);
            aimGuide.SetHand(1, false, default, default, guideLength);
        }

        private void ResetCooldowns()
        {
            for (int i = 0; i < hands.Length; i++)
                hands[i].LastFireTime = float.NegativeInfinity;
        }

        private static bool IsFinite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x)
                && !float.IsNaN(value.y) && !float.IsInfinity(value.y)
                && !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }

        private void OnValidate()
        {
            fireInterval = Mathf.Max(0.05f, fireInterval);
            projectileSpeed = Mathf.Max(0.1f, projectileSpeed);
            projectileLifetime = Mathf.Max(0.1f, projectileLifetime);
            muzzleOffset = Mathf.Max(0f, muzzleOffset);
            guideLength = Mathf.Max(0.5f, guideLength);
        }
    }
}

#endif
