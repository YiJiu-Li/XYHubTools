using System;
using UnityEngine;

namespace XY.HandThrow
{
    /// <summary>
    /// 手掌抛掷管理器：吸附 → 持物 → 挥手抛出 → 落地 → 回收。
    /// 精简自 PalmThrowController，手势层由 UThrow 提供，物体回调由 UThrowItem 提供。
    /// 运行时参数通过 ApplySettings(UThrowToolSettings) 配置；抛出物理参数为内置常量不可改。
    /// </summary>
    public class UThrowManager : MonoBehaviour
    {
        /// <summary>抛掷生命周期状态。</summary>
        private enum ThrowState
        {
            Idle,           // 等待手掌靠近
            MovingToHand,   // 飞向手掌
            Holding,        // 持物跟手，采样挥手
            Flying,         // 物理抛出飞行中
            Landed,         // 已碰地，等待停止
            Returning       // 回收动画中
        }

        // —— 以下抛出/落地参数为固定常量 ——

        private const float ThrowUpwardBoost = 0.65f;
        private const float DefaultMinimumHoldTime = 0.1f;
        private const float UpwardMoveBlockDistance = 0.35f;
        private const float UpwardMoveBlockMinY = 0.18f;
        private const float ThrowSpinStrength = 1.2f;
        private const float ThrowEndFlightTime = 0.8f;
        private const float ThrowEndReachDistance = 0.2f;
        private const float FirstBounceVelocity = 0.35f;
        private const float MaxLandedHorizontalSpeed = 0.85f;
        private const float StopSpeedThreshold = 0.15f;
        private const float StopAngularThreshold = 0.35f;
        private const float ReturnDelay = 2f;
        private const float MaxLandWaitTime = 4f;
        private const float LandLinearDamping = 4.5f;
        private const float LandAngularDamping = 3f;
        private const float MinimumRollingAngularSpeed = 7f;
        private const float GroundProbeDistance = 0.04f;
        private const float MinimumGroundNormalY = 0.55f;
        private const float ReturnSpeed = 1.4f;
        private const float MaxReturnTime = 2f;

        // —— 以下参数可通过 ApplySettings 按场景覆盖 ——

        private bool shrinkOnHold = true;
        private bool requireOpenPalmToGrab;
        private bool alignHeldRotationToCamera = true;
        private float holdScale = 0.4f;
        private float toHandTime = 0.35f;
        private float minimumHoldTime = DefaultMinimumHoldTime;
        private Vector3 handOffset = new Vector3(0f, 0.12f, 0.02f);
        private bool enableBounce = true;
        private bool returnAfterFinish = true;
        private float nonReturnLandDuration = 0.65f;
        private float throwSampleTime = 0.12f;
        private float throwMinDistance = 0.08f;
        private float throwMinForwardDot = 0.35f;
        private float throwPower = 2f;
        private float minimumThrowSpeed = 0.6f;

        private bool useThrowEndPoint;
        private Vector3 throwEndPoint;

        /// <summary>
        /// 抛出完成回调。无需回收时首次落地触发；需要回收时落地稳定后触发。
        /// </summary>
        public Action onThrowFinished;
        public Action<GameObject, Vector3> onThrowFinishedWithTarget;

        /// <summary>是否播放飞向手掌动画；false 时物体初始位置应在手中。</summary>
        public bool UsesShrinkToHand => shrinkOnHold;
        public bool IsPalmVisible => m_palmOn;

        private bool m_hasThrowEndPoint;
        private ThrowState m_state = ThrowState.Idle;
        private GameObject m_target;
        private UThrowItem m_throwItem;
        private Rigidbody m_rigidbody;
        private Collider m_collider;
        private Vector3 m_originalScale;
        private Vector3 m_expectedTargetScale;
        private Vector3 m_homePosition;
        private Quaternion m_homeRotation;
        private Vector3 m_handPosition;
        private bool m_palmOn;
        private bool m_gripOn;
        private bool m_openPalmOn;
        private float m_holdTimer;
        private float m_moveToHandTimer;
        private float m_throwSampleTimer;
        private Vector3 m_throwSampleStartPosition;
        private Vector3 m_moveToHandStartPosition;
        private Vector3 m_moveToHandStartScale;
        private float m_stoppedTimer;
        private float m_returnTimer;
        private Vector3 m_returnStartPosition;
        private Quaternion m_returnStartRotation;
        private bool m_throwFinishedInvoked;
        private bool m_landNotified;
        private float m_landedTimer;
        private Transform m_groundRoot;
        private int m_grabEnableFrame = -1;
        private bool m_finishAtEndPoint = true;
        private UThrow m_uThrow;
        private ThrowHand m_activeHand = ThrowHand.None;
        private UThrowPar m_leftHandState;
        private UThrowPar m_rightHandState;
        private Camera m_userCamera;

        private void Awake()
        {
            m_uThrow = gameObject.GetComponent<UThrow>();
            if (m_uThrow == null)
                m_uThrow = gameObject.AddComponent<UThrow>();

            m_uThrow.action += OnPalmUpdate;
        }

        private void OnDestroy()
        {
            if (m_uThrow != null)
                m_uThrow.action -= OnPalmUpdate;
            m_uThrow = null;
            m_leftHandState = null;
            m_rightHandState = null;
            m_activeHand = ThrowHand.None;
            onThrowFinished = null;
            onThrowFinishedWithTarget = null;
        }

        /// <summary>注入用户相机；未注入时使用 Camera.main。</summary>
        public void SetCamera(Camera userCamera)
        {
            m_userCamera = userCamera;
            m_uThrow?.SetCamera(userCamera);
        }

        private void FixedUpdate()
        {
            if (m_target == null || m_rigidbody == null)
                return;

            if (m_state != ThrowState.Landed)
                return;

            ApplyLandDamping();
        }

        private void LateUpdate()
        {
            if (m_target != null && m_target.activeInHierarchy)
                m_target.transform.localScale = m_expectedTargetScale;
        }

        private void Update()
        {
            if (m_target == null)
                return;

            // 状态优先级：回收 > 飞向手 > 飞行落地 > 吸附/持物抛出
            if (m_state == ThrowState.Returning)
            {
                UpdateReturn();
                return;
            }

            if (m_state == ThrowState.MovingToHand)
            {
                UpdateMoveToHand();
                return;
            }

            if (m_state == ThrowState.Flying || m_state == ThrowState.Landed)
            {
                CheckThrowEndPointReached();
                CheckGroundContact();
                CheckLaunchedStop();
                return;
            }

            if (m_state == ThrowState.Idle)
                SelectHandForGrab();

            bool canGrab = CanGrabWithActiveHand();
            if (canGrab && m_state == ThrowState.Idle && Time.frameCount >= m_grabEnableFrame)
                StartMoveToHand();

            if (m_state == ThrowState.Holding)
            {
                if (!m_palmOn)
                {
                    ResetTargetAfterHandLoss();
                    return;
                }

                UpdateHeldTarget();
                TryThrowByWave();
            }
        }

        /// <summary>
        /// 工具化入口：只覆盖 settings 中显式赋值的参数，未赋值时保留当前默认值。
        /// </summary>
        public void ApplySettings(UThrowToolSettings settings)
        {
            if (settings.enableShrinkToHand.HasValue)
                shrinkOnHold = settings.enableShrinkToHand.Value;

            if (settings.requireOpenPalmToGrab.HasValue)
            {
                requireOpenPalmToGrab = settings.requireOpenPalmToGrab.Value;
                m_uThrow?.SetRequireOpenPalmForEditor(
                    requireOpenPalmToGrab
                );
            }

            if (settings.alignHeldRotationToCamera.HasValue)
            {
                alignHeldRotationToCamera =
                    settings.alignHeldRotationToCamera.Value;
            }

            if (settings.holdScale.HasValue)
                holdScale = Mathf.Clamp(settings.holdScale.Value, 0.1f, 1f);

            if (settings.moveToHandDuration.HasValue)
                toHandTime = Mathf.Max(settings.moveToHandDuration.Value, 0.05f);

            if (settings.minimumHoldDuration.HasValue)
                minimumHoldTime = Mathf.Max(settings.minimumHoldDuration.Value, 0f);

            if (settings.handOffset.HasValue)
                handOffset = settings.handOffset.Value;

            if (settings.enableBounce.HasValue)
                enableBounce = settings.enableBounce.Value;

            if (settings.returnAfterFinish.HasValue)
                returnAfterFinish = settings.returnAfterFinish.Value;

            if (settings.nonReturnLandDuration.HasValue)
                nonReturnLandDuration = Mathf.Clamp(
                    settings.nonReturnLandDuration.Value,
                    0.1f,
                    2f
                );

            if (settings.throwSampleTime.HasValue)
                throwSampleTime = Mathf.Clamp(
                    settings.throwSampleTime.Value,
                    0.06f,
                    0.3f
                );

            if (settings.throwMinDistance.HasValue)
                throwMinDistance = Mathf.Clamp(
                    settings.throwMinDistance.Value,
                    0.02f,
                    0.2f
                );

            if (settings.throwMinForwardDot.HasValue)
                throwMinForwardDot = Mathf.Clamp(
                    settings.throwMinForwardDot.Value,
                    -0.2f,
                    0.9f
                );

            if (settings.throwPower.HasValue)
                throwPower = Mathf.Clamp(settings.throwPower.Value, 0.5f, 5f);

            if (settings.minimumThrowSpeed.HasValue)
                minimumThrowSpeed = Mathf.Clamp(
                    settings.minimumThrowSpeed.Value,
                    0.3f,
                    3f
                );
        }

        /// <summary>设置固定抛出结束点，抛出后按抛体公式飞向该世界坐标。</summary>
        public void SetThrowEndPoint(Vector3 worldPoint)
        {
            throwEndPoint = worldPoint;
            useThrowEndPoint = true;
            m_hasThrowEndPoint = true;
            m_finishAtEndPoint = true;
        }

        /// <summary>清除固定抛出结束点，恢复按挥手方向抛出。</summary>
        public void ClearThrowEndPoint()
        {
            useThrowEndPoint = false;
            m_hasThrowEndPoint = false;
            m_finishAtEndPoint = true;
        }

        /// <summary>设置抛出完成回调。</summary>
        public void SetThrowFinishedAction(Action callback)
        {
            onThrowFinished = callback;
        }

        /// <summary>设置带最终物体和停止位置的完成回调。</summary>
        public void SetThrowFinishedAction(Action<GameObject, Vector3> callback)
        {
            onThrowFinishedWithTarget = callback;
        }

        /// <summary>
        /// 辅助模式：把当前物体从手中抛向指定地面点，仍走飞行、碰地、滚动与停止流程。
        /// </summary>
        public bool ThrowTargetToGroundPoint(Vector3 worldPoint)
        {
            if (
                m_target == null
                || m_state == ThrowState.Flying
                || m_state == ThrowState.Landed
                || m_state == ThrowState.Returning
            )
            {
                return false;
            }

            throwEndPoint = worldPoint;
            useThrowEndPoint = true;
            m_hasThrowEndPoint = true;
            m_finishAtEndPoint = false;

            if (m_state != ThrowState.Holding)
            {
                m_target.SetActive(true);
                SetHeldPhysics(true);
                m_target.transform.position = GetHoldPosition();
                m_target.transform.rotation = GetHeldRotation();
                m_state = ThrowState.Holding;
                m_holdTimer = minimumHoldTime;
            }

            LaunchThrow(GetCameraForward(), 0.25f);
            return true;
        }

        /// <summary>外层更换手上物体入口，等同 SetTarget。</summary>
        public void SetHandObject(GameObject handObject)
        {
            SetTarget(handObject);
        }

        /// <summary>指定地板对象，确保有 Collider 且非 Trigger。</summary>
        public void SetGround(GameObject ground)
        {
            if (ground == null)
                return;

            Collider groundCollider = ground.GetComponent<Collider>();
            if (groundCollider == null)
                groundCollider = ground.GetComponentInChildren<Collider>(true);
            if (groundCollider == null)
                groundCollider = ground.AddComponent<BoxCollider>();

            groundCollider.isTrigger = false;
            groundCollider.enabled = true;
            m_groundRoot = ground.transform;

            Rigidbody groundRb = groundCollider.attachedRigidbody;
            if (groundRb != null)
            {
                groundRb.isKinematic = true;
                groundRb.useGravity = false;
            }
        }

        /// <summary>
        /// 绑定要抛掷的目标物体，自动补齐 Rigidbody / Collider / UThrowItem / 碰撞转发。
        /// </summary>
        public void SetTarget(GameObject target)
        {
            if (target == null)
            {
                m_target = null;
                m_throwItem = null;
                m_rigidbody = null;
                m_collider = null;
                ReleaseActiveHand();
                return;
            }

            m_target = target;
            m_throwItem = target.GetComponent<UThrowItem>();
            if (m_throwItem == null)
                m_throwItem = target.AddComponent<UThrowItem>();

            m_state = ThrowState.Idle;
            ReleaseActiveHand();
            m_throwFinishedInvoked = false;
            m_landNotified = false;
            m_landedTimer = 0f;
            m_stoppedTimer = 0f;
            m_holdTimer = 0f;
            m_throwSampleTimer = 0f;
            m_throwSampleStartPosition = m_handPosition;
            m_originalScale = target.transform.localScale;
            m_homePosition = target.transform.position;
            m_homeRotation = target.transform.rotation;
            SetTargetScale(m_originalScale);

            m_rigidbody = target.GetComponent<Rigidbody>();
            if (m_rigidbody == null)
                m_rigidbody = target.AddComponent<Rigidbody>();

            m_rigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            m_rigidbody.interpolation = RigidbodyInterpolation.Interpolate;
            m_rigidbody.useGravity = false;
            m_rigidbody.isKinematic = true;

            m_collider = target.GetComponent<Collider>();
            if (m_collider == null)
                m_collider = target.GetComponentInChildren<Collider>(true);
            if (m_collider == null)
                m_collider = target.AddComponent<SphereCollider>();

            m_collider.isTrigger = false;
            m_collider.enabled = true;

            EnsureCollisionRelay();
            SetIdlePhysics();

            if (!shrinkOnHold && CanGrabWithActiveHand())
            {
                m_grabEnableFrame = Time.frameCount;
                StartMoveToHand();
            }
            else
            {
                SyncSpawnTransform(target.transform.position, target.transform.rotation);
                m_grabEnableFrame = shrinkOnHold ? Time.frameCount + 1 : Time.frameCount;
                if (!shrinkOnHold)
                    target.SetActive(false);
            }
        }

        /// <summary>外部重新放置生成点后，同步 home 坐标与刚体位置（仅 shrinkOnHold 为 true 时生效）。</summary>
        public void SyncSpawnTransform(Vector3 worldPosition, Quaternion worldRotation)
        {
            if (m_target == null || !shrinkOnHold)
                return;

            m_target.transform.SetPositionAndRotation(worldPosition, worldRotation);
            m_homePosition = worldPosition;
            m_homeRotation = worldRotation;

            if (m_rigidbody != null)
            {
                m_rigidbody.position = worldPosition;
                m_rigidbody.rotation = worldRotation;
            }
        }

        /// <summary>接收 UThrow 手势数据，更新手掌可见性与位置。</summary>
        private void OnPalmUpdate(UThrowPar par)
        {
            if (par == null)
                return;

            if (par.handType == ThrowHand.LeftHand)
                m_leftHandState = par;
            else if (par.handType == ThrowHand.RightHand)
                m_rightHandState = par;
            else
                return;

            // 一旦开始吸附或持有，始终跟随发起操作的那只手，避免双手间跳动。
            if (par.handType == m_activeHand)
                ApplyHandState(par);
        }

        private void SelectHandForGrab()
        {
            UThrowPar candidate = GetBetterGrabCandidate(m_rightHandState, m_leftHandState);
            if (candidate == null)
            {
                ReleaseActiveHand();
                return;
            }

            m_activeHand = candidate.handType;
            ApplyHandState(candidate);
        }

        private UThrowPar GetBetterGrabCandidate(UThrowPar first, UThrowPar second)
        {
            int firstScore = GetGrabScore(first);
            int secondScore = GetGrabScore(second);
            if (firstScore <= 0 && secondScore <= 0)
                return null;

            // 同分时保留右手优先以兼容原体验；握拳优先于单纯张掌。
            return secondScore > firstScore ? second : first;
        }

        private int GetGrabScore(UThrowPar hand)
        {
            if (hand == null || !hand.status)
                return 0;
            if (requireOpenPalmToGrab)
                return hand.isPalm ? 2 : 0;
            if (hand.isGrip)
                return 2;
            return shrinkOnHold ? 1 : 0;
        }

        private void ApplyHandState(UThrowPar hand)
        {
            m_palmOn = hand.status;
            m_gripOn = hand.status && hand.isGrip;
            m_openPalmOn = hand.status && hand.isPalm;
            if (hand.status)
                m_handPosition = hand.position;
        }

        private void ReleaseActiveHand()
        {
            m_activeHand = ThrowHand.None;
            m_palmOn = false;
            m_gripOn = false;
            m_openPalmOn = false;
        }

        private bool CanGrabWithActiveHand()
        {
            if (requireOpenPalmToGrab)
                return m_palmOn && m_openPalmOn;
            return shrinkOnHold ? m_palmOn : m_gripOn;
        }

        /// <summary>
        /// 手掌靠近时开始吸附。
        /// shrinkOnHold 为 true 时播放缩小飞向手掌动画；为 false 时直接缩小并出现在手掌中。
        /// </summary>
        private void StartMoveToHand()
        {
            m_target.SetActive(true);
            SetHeldPhysics(true);

            if (!shrinkOnHold)
            {
                m_target.transform.position = GetHoldPosition();
                m_target.transform.rotation = GetHeldRotation();
                CompleteHold();
                return;
            }

            m_state = ThrowState.MovingToHand;
            m_moveToHandTimer = 0f;
            m_moveToHandStartPosition = m_target.transform.position;
            m_moveToHandStartScale = m_target.transform.localScale;
        }

        /// <summary>插值驱动物体飞向手掌，同时缩小到持物尺寸。</summary>
        private void UpdateMoveToHand()
        {
            if (!m_palmOn)
            {
                ResetTargetAfterHandLoss();
                return;
            }

            m_moveToHandTimer += Time.deltaTime;
            float progress = Mathf.Clamp01(m_moveToHandTimer / Mathf.Max(toHandTime, 0.01f));
            float eased = Mathf.SmoothStep(0f, 1f, progress);
            Vector3 holdPos = GetHoldPosition();
            Vector3 holdScaleVec = m_originalScale * holdScale;

            m_target.transform.position = Vector3.Lerp(m_moveToHandStartPosition, holdPos, eased);
            SetTargetScale(Vector3.Lerp(m_moveToHandStartScale, holdScaleVec, eased));
            m_target.transform.rotation = GetHeldRotation();

            if (progress < 1f)
                return;

            CompleteHold();
        }

        /// <summary>吸附完成，进入持物态并开始采样手部位移。</summary>
        private void CompleteHold()
        {
            m_state = ThrowState.Holding;
            m_holdTimer = 0f;
            m_throwSampleTimer = 0f;
            m_stoppedTimer = 0f;
            m_throwSampleStartPosition = m_handPosition;
            SetHeldPhysics(true);
            SetTargetScale(m_originalScale * holdScale);
            m_target.transform.position = GetHoldPosition();
            m_throwItem?.OnGrab();
        }

        /// <summary>持物阶段每帧贴合手掌位置。</summary>
        private void UpdateHeldTarget()
        {
            m_holdTimer += Time.deltaTime;
            Vector3 holdPos = GetHoldPosition();
            m_target.transform.position = holdPos;
            m_target.transform.rotation = GetHeldRotation();
        }

        /// <summary>
        /// 采样窗口内检测手部位移，过滤抖动/上抬/侧挥，满足条件则抛出。
        /// </summary>
        private void TryThrowByWave()
        {
            if (m_holdTimer < minimumHoldTime)
            {
                // 锁定期间持续重置采样起点，不能把物体刚出现前后的手部位移
                // 累积到解锁后的第一次抛掷判定中。
                m_throwSampleTimer = 0f;
                m_throwSampleStartPosition = m_handPosition;
                return;
            }

            m_throwSampleTimer += Time.deltaTime;
            if (m_throwSampleTimer < throwSampleTime)
                return;

            Vector3 displacement = m_handPosition - m_throwSampleStartPosition;
            float distance = displacement.magnitude;
            m_throwSampleTimer = 0f;
            m_throwSampleStartPosition = m_handPosition;

            if (distance < throwMinDistance)
                return;

            // 过滤快速上抬，避免举起物体误判为抛出
            if (distance > UpwardMoveBlockDistance && displacement.y > UpwardMoveBlockMinY)
                return;

            Vector3 direction = displacement.normalized;
            if (Vector3.Dot(direction, GetCameraForward()) < throwMinForwardDot)
                return;

            LaunchThrow(direction, distance);
        }

        /// <summary>退出持物态，交给 Rigidbody 物理抛出。</summary>
        private void LaunchThrow(Vector3 direction, float distance)
        {
            m_state = ThrowState.Flying;
            m_throwFinishedInvoked = false;
            m_landNotified = false;
            m_landedTimer = 0f;
            m_stoppedTimer = 0f;
            SetTargetScale(m_originalScale);
            m_target.transform.SetParent(null, true);
            SetHeldPhysics(false);

            float speed = Mathf.Max(
                distance * throwPower / Mathf.Max(throwSampleTime, 0.01f),
                minimumThrowSpeed
            );
            m_rigidbody.velocity = GetThrowVelocity(direction, speed);
            m_rigidbody.angularVelocity = UnityEngine.Random.insideUnitSphere * ThrowSpinStrength;
            m_throwItem?.OnThrow();
        }

        private void ResetTargetAfterHandLoss()
        {
            m_state = ThrowState.Idle;
            SetIdlePhysics();
            m_target.transform.SetPositionAndRotation(m_homePosition, m_homeRotation);
            SetTargetScale(m_originalScale);
            if (!shrinkOnHold)
                m_target.SetActive(false);
            ReleaseActiveHand();
        }

        /// <summary>固定结束点模式下，到达目标点附近时触发完成回调。</summary>
        private void CheckThrowEndPointReached()
        {
            if (
                !useThrowEndPoint
                || !m_hasThrowEndPoint
                || !m_finishAtEndPoint
                || m_target == null
            )
                return;

            if (Vector3.Distance(m_target.transform.position, throwEndPoint) <= ThrowEndReachDistance)
                FinishThrowFlow();
        }

        /// <summary>计算抛出初速度：挥手模式或固定落点抛体模式。</summary>
        private Vector3 GetThrowVelocity(Vector3 throwDirection, float speed)
        {
            if (!useThrowEndPoint || !m_hasThrowEndPoint)
                return throwDirection * speed + Vector3.up * ThrowUpwardBoost;

            float flightTime = Mathf.Max(ThrowEndFlightTime, 0.1f);
            Vector3 start = m_target.transform.position;
            Vector3 gravity = Physics.gravity;
            return (throwEndPoint - start - 0.5f * gravity * flightTime * flightTime) / flightTime;
        }

        /// <summary>由 UThrowCollisionRelay 转发，处理首次落地与回弹。</summary>
        internal void NotifyTargetCollision(Collision collision)
        {
            if (m_state != ThrowState.Flying || collision == null)
                return;

            if (
                !IsGroundCollider(collision.collider)
                && !HasGroundLikeContact(collision)
            )
                return;

            OnTargetLanded();
        }

        /// <summary>射线/球体探测地面，弥补 OnCollisionEnter 漏检或地面名层级不一致。</summary>
        private void CheckGroundContact()
        {
            if (m_state != ThrowState.Flying || m_collider == null)
                return;

            if (!TryProbeGround(out RaycastHit hit))
                return;

            if (
                !IsGroundCollider(hit.collider)
                && hit.normal.y < MinimumGroundNormalY
            )
                return;

            OnTargetLanded();
        }

        private void OnTargetLanded()
        {
            if (m_state != ThrowState.Flying)
                return;

            m_state = ThrowState.Landed;
            m_stoppedTimer = 0f;
            m_landedTimer = 0f;
            NotifyLand();

            if (m_rigidbody == null)
                return;

            Vector3 velocity = m_rigidbody.velocity;
            Vector3 horizontalVelocity = Vector3.ProjectOnPlane(
                velocity,
                Vector3.up
            );
            if (horizontalVelocity.magnitude > MaxLandedHorizontalSpeed)
            {
                horizontalVelocity =
                    horizontalVelocity.normalized * MaxLandedHorizontalSpeed;
            }
            velocity.x = horizontalVelocity.x;
            velocity.z = horizontalVelocity.z;

            // 位移保持很短，但给物体一个清晰可见的滚动旋转。
            if (horizontalVelocity.sqrMagnitude > 0.0025f)
            {
                Vector3 rollingAxis = Vector3.Cross(
                    Vector3.up,
                    horizontalVelocity.normalized
                );
                m_rigidbody.angularVelocity = rollingAxis * MinimumRollingAngularSpeed;
            }

            if (enableBounce)
            {
                velocity.y = FirstBounceVelocity;
                m_rigidbody.velocity = velocity;
                return;
            }

            if (velocity.y > 0f)
                velocity.y = 0f;
            m_rigidbody.velocity = velocity;
        }

        /// <summary>落地后衰减线速度与角速度，避免球在地面无限滚动。</summary>
        private void ApplyLandDamping()
        {
            if (m_rigidbody == null)
                return;

            float linearDamp =
                1f - Mathf.Exp(-LandLinearDamping * Time.fixedDeltaTime);
            float angularDamp =
                1f - Mathf.Exp(-LandAngularDamping * Time.fixedDeltaTime);
            m_rigidbody.velocity = Vector3.Lerp(
                m_rigidbody.velocity,
                Vector3.zero,
                linearDamp
            );
            m_rigidbody.angularVelocity = Vector3.Lerp(
                m_rigidbody.angularVelocity,
                Vector3.zero,
                angularDamp
            );
        }

        /// <summary>
        /// 不回收模式保留一小段落地滚动；回收模式等待刚体稳定后再完成。
        /// </summary>
        private void CheckLaunchedStop()
        {
            if (m_rigidbody == null)
                return;

            if (m_state != ThrowState.Landed)
                return;

            m_landedTimer += Time.deltaTime;
            if (!returnAfterFinish)
            {
                if (m_landedTimer >= nonReturnLandDuration)
                {
                    StopLandedMotion();
                    FinishThrowFlow();
                }
                return;
            }

            if (m_landedTimer >= MaxLandWaitTime)
            {
                FinishThrowFlow();
                return;
            }

            bool isSlow =
                m_rigidbody.velocity.magnitude <= StopSpeedThreshold
                && m_rigidbody.angularVelocity.magnitude <= StopAngularThreshold;

            if (!isSlow)
            {
                m_stoppedTimer = 0f;
                return;
            }

            m_stoppedTimer += Time.deltaTime;
            if (m_stoppedTimer < ReturnDelay)
                return;

            FinishThrowFlow();
        }

        /// <summary>到达配置的滚动时长后强制停止，避免物体继续滑行或旋转。</summary>
        private void StopLandedMotion()
        {
            if (m_rigidbody == null)
                return;

            m_rigidbody.velocity = Vector3.zero;
            m_rigidbody.angularVelocity = Vector3.zero;
        }

        private bool TryProbeGround(out RaycastHit hit)
        {
            hit = default;
            Bounds bounds = m_collider.bounds;
            float distance = GroundProbeDistance + bounds.extents.y;
            Vector3 origin = bounds.center;

            // 从碰撞体中心向下探测，仅在底部非常接近地面时作为碰撞回调的兜底。
            // 不能使用大半径 SphereCast，否则物体还悬在空中就会提前进入 Landed，
            // 落地计时和阻尼也会被提前消耗，真正触地时看不到滚动。
            return Physics.Raycast(
                origin,
                Vector3.down,
                out hit,
                distance,
                Physics.AllLayers,
                QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// 场景可见地面不一定挂在名为 Ground 的节点下；只要首次碰撞面明显朝上，
        /// 就按落地处理，让滚动计时从用户肉眼看到的接触时刻开始。
        /// </summary>
        private static bool HasGroundLikeContact(Collision collision)
        {
            int contactCount = collision.contactCount;
            for (int i = 0; i < contactCount; i++)
            {
                if (collision.GetContact(i).normal.y >= MinimumGroundNormalY)
                    return true;
            }

            return false;
        }

        /// <summary>落地稳定后触发完成回调；returnAfterFinish 为 false 时删除物体。</summary>
        private void FinishThrowFlow()
        {
            NotifyLand();

            if (!returnAfterFinish)
            {
                GameObject finishedTarget = m_target;
                Vector3 finishedPosition =
                    finishedTarget != null ? finishedTarget.transform.position : Vector3.zero;
                ReleaseTargetControl();
                m_state = ThrowState.Idle;

                InvokeThrowFinished(finishedTarget, finishedPosition);
                if (finishedTarget != null)
                    Destroy(finishedTarget);
                return;
            }

            InvokeThrowFinished(
                m_target,
                m_target != null ? m_target.transform.position : Vector3.zero
            );
            BeginReturn();
        }

        private void NotifyLand()
        {
            if (m_landNotified)
                return;

            m_landNotified = true;
            m_throwItem?.OnLand();
        }

        /// <summary>抛出流程结束且不再管理目标时，释放内部引用（不销毁 GameObject）。</summary>
        private void ReleaseTargetControl()
        {
            m_target = null;
            m_throwItem = null;
            m_rigidbody = null;
            m_collider = null;
            ReleaseActiveHand();
        }

        /// <summary>每次抛出流程只回调一次。</summary>
        private void InvokeThrowFinished(GameObject finishedTarget, Vector3 finishedPosition)
        {
            if (m_throwFinishedInvoked)
                return;

            m_throwFinishedInvoked = true;
            onThrowFinishedWithTarget?.Invoke(finishedTarget, finishedPosition);
            onThrowFinished?.Invoke();
        }

        /// <summary>开始回收动画，冻结物理。</summary>
        private void BeginReturn()
        {
            m_state = ThrowState.Returning;
            m_returnTimer = 0f;
            m_returnStartPosition = m_target.transform.position;
            m_returnStartRotation = m_target.transform.rotation;
            SetTargetScale(m_originalScale);
            SetIdlePhysics();
        }

        /// <summary>插值回收至手掌或初始位置。</summary>
        private void UpdateReturn()
        {
            Vector3 targetPos = m_palmOn ? GetHoldPosition() : m_homePosition;
            Quaternion targetRot = m_palmOn
                ? GetHeldRotation()
                : m_homeRotation;
            Vector3 targetScale = m_palmOn ? m_originalScale * holdScale : m_originalScale;

            m_returnTimer += Time.deltaTime;
            float dist = Vector3.Distance(m_returnStartPosition, targetPos);
            float duration = Mathf.Max(dist / Mathf.Max(ReturnSpeed, 0.01f), 0.2f);
            duration = Mathf.Min(duration, Mathf.Max(MaxReturnTime, 0.2f));
            float progress = Mathf.Clamp01(m_returnTimer / duration);

            m_target.transform.position = Vector3.Lerp(m_returnStartPosition, targetPos, progress);
            m_target.transform.rotation = Quaternion.Slerp(m_returnStartRotation, targetRot, progress);
            SetTargetScale(Vector3.Lerp(m_originalScale, targetScale, progress));

            if (progress < 1f)
                return;

            m_throwItem?.OnReturn();

            if (m_palmOn)
            {
                CompleteHold();
                return;
            }

            m_target.transform.position = m_homePosition;
            m_target.transform.rotation = m_homeRotation;
            SetTargetScale(m_originalScale);
            m_state = ThrowState.Idle;
            ReleaseActiveHand();
        }

        private void SetTargetScale(Vector3 scale)
        {
            m_expectedTargetScale = scale;
            if (m_target != null)
                m_target.transform.localScale = scale;
        }

        /// <summary>手掌位置 + 相机空间偏移，得到物体持握位置。</summary>
        private Vector3 GetHoldPosition()
        {
            Camera camera = m_userCamera != null ? m_userCamera : Camera.main;
            if (camera == null)
                return m_handPosition;

            return m_handPosition
                + camera.transform.right * handOffset.x
                + camera.transform.up * handOffset.y
                + camera.transform.forward * handOffset.z;
        }

        private Quaternion GetHeldRotation()
        {
            return alignHeldRotationToCamera
                ? Quaternion.LookRotation(GetCameraForward(), Vector3.up)
                : m_homeRotation;
        }

        /// <summary>取相机水平前向，用于抛出方向判定与物体朝向。</summary>
        private Vector3 GetCameraForward()
        {
            Camera camera = m_userCamera != null ? m_userCamera : Camera.main;
            if (camera == null)
                return Vector3.forward;

            Vector3 forward = camera.transform.forward;
            forward.y = 0f;
            return forward.sqrMagnitude > 0.001f ? forward.normalized : camera.transform.forward;
        }

        /// <summary>持物时关闭物理，抛出时恢复动态刚体。</summary>
        private void SetHeldPhysics(bool isHeld)
        {
            if (m_rigidbody == null || m_collider == null)
                return;

            m_rigidbody.useGravity = !isHeld;
            m_rigidbody.isKinematic = isHeld;
            m_rigidbody.velocity = Vector3.zero;
            m_rigidbody.angularVelocity = Vector3.zero;
            m_rigidbody.constraints = isHeld ? RigidbodyConstraints.FreezeRotation : RigidbodyConstraints.None;
            m_collider.enabled = !isHeld;
        }

        /// <summary>空闲/回收阶段：悬浮不受重力。</summary>
        private void SetIdlePhysics()
        {
            if (m_rigidbody == null || m_collider == null)
                return;

            m_rigidbody.useGravity = false;
            m_rigidbody.isKinematic = true;
            m_rigidbody.velocity = Vector3.zero;
            m_rigidbody.angularVelocity = Vector3.zero;
            m_rigidbody.constraints = RigidbodyConstraints.FreezeRotation;
            m_collider.enabled = true;
        }

        /// <summary>确保目标物体上有碰撞转发组件。</summary>
        private void EnsureCollisionRelay()
        {
            UThrowCollisionRelay relay = m_target.GetComponent<UThrowCollisionRelay>();
            if (relay == null)
                relay = m_target.AddComponent<UThrowCollisionRelay>();

            relay.Initialize(this);
        }

        /// <summary>沿碰撞体父链查找地面名称，或匹配 SetGround 指定的根节点。</summary>
        private bool IsGroundCollider(Collider collider)
        {
            if (collider == null)
                return false;

            if (m_groundRoot != null && collider.transform.IsChildOf(m_groundRoot))
                return true;

            string groundName = m_throwItem != null ? m_throwItem.groundName : "Ground";
            Transform t = collider.transform;
            while (t != null)
            {
                if (t.name == groundName)
                    return true;
                t = t.parent;
            }

            return false;
        }
    }

    /// <summary>
    /// 碰撞转发器。Unity 碰撞回调在被碰撞物体上触发，通过本组件转发给 UThrowManager。
    /// </summary>
    public class UThrowCollisionRelay : MonoBehaviour
    {
        private UThrowManager m_manager;

        public void Initialize(UThrowManager manager)
        {
            m_manager = manager;
        }

        private void OnCollisionEnter(Collision collision)
        {
            m_manager?.NotifyTargetCollision(collision);
        }

        private void OnCollisionStay(Collision collision)
        {
            m_manager?.NotifyTargetCollision(collision);
        }
    }
}
