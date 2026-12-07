#if UNITY_EDITOR
using System;
#if UNITY_ANDROID && !UNITY_EDITOR
using Rokid.UXR.Interaction;
#endif
using UnityEngine;

namespace XY.GestureDemo.HandThrow
{
    public enum ThrowHand { None, LeftHand, RightHand }

    /// <summary>手掌抛掷手势数据，由 UThrow 每帧输出。</summary>
    public class UThrowPar
    {
        /// <summary>本次数据所属的手。</summary>
        public ThrowHand handType;

        /// <summary>当前手势是否可用于抛掷（手掌可见）。</summary>
        public bool status;

        /// <summary>手掌世界坐标。</summary>
        public Vector3 position;

        /// <summary>手掌欧拉角。</summary>
        public Vector3 rotation;

        /// <summary>当前是否为握拳手势。</summary>
        public bool isGrip;

        /// <summary>当前是否为张开掌心手势。</summary>
        public bool isPalm;
    }

    /// <summary>
    /// 手掌抛掷手势追踪组件。模式参考 UPalm / UGrip。
    /// 订阅 Rokid 左右手手势事件，每帧分别通过 action 回调输出 UThrowPar。
    /// </summary>
    public class UThrow : MonoBehaviour
    {
        /// <summary>手势数据更新回调，由 UThrowManager 订阅。</summary>
        public Action<UThrowPar> action;

#if UNITY_ANDROID && !UNITY_EDITOR
        private readonly UThrowPar m_leftHandData = new UThrowPar
        {
            handType = ThrowHand.LeftHand
        };
#endif
#if UNITY_EDITOR || UNITY_ANDROID
        private readonly UThrowPar m_rightHandData = new UThrowPar
        {
            handType = ThrowHand.RightHand
        };
#endif
#if UNITY_EDITOR
        private UThrowPar m_editorHandData;
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
        private GestureBean m_leftBean;
        private GestureBean m_rightBean;
#endif
#if UNITY_EDITOR
        private Camera m_userCamera;
        private bool m_requireOpenPalmForEditor;
        private const float EditorGrabDuration = 2.2f;
        private const float EditorWaveDuration = 0.3f;
        private const float EditorWaveDistance = 0.4f;
        private bool m_editorThrowActive;
        private float m_editorThrowTimer;
#endif

        private void OnEnable()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            GesEventInput.OnTrackedFailed += OnTrackedFailed;
            GesEventInput.OnRenderHand += OnRenderHand;
#endif
        }

        private void OnDisable()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            GesEventInput.OnTrackedFailed -= OnTrackedFailed;
            GesEventInput.OnRenderHand -= OnRenderHand;
            m_leftBean = null;
            m_rightBean = null;
#elif UNITY_EDITOR
            ResetEditorHand();
#endif
        }

        /// <summary>注入用户相机；未注入时使用 Camera.main。</summary>
        public void SetCamera(Camera userCamera)
        {
#if UNITY_EDITOR
            m_userCamera = userCamera;
#endif
        }

        /// <summary>同步 Manager 的拿取模式，供 Editor 自动模拟选择张掌或握拳。</summary>
        public void SetRequireOpenPalmForEditor(bool requireOpenPalm)
        {
#if UNITY_EDITOR
            m_requireOpenPalmForEditor = requireOpenPalm;
#endif
        }

        private void Update()
        {
#if UNITY_EDITOR
            UpdateEditor();
            action?.Invoke(m_editorHandData);
#elif UNITY_ANDROID
            UpdateFromBean(m_leftBean, m_leftHandData);
            UpdateFromBean(m_rightBean, m_rightHandData);
            action?.Invoke(m_leftHandData);
            action?.Invoke(m_rightHandData);
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        /// <summary>
        /// 真机：将 GestureBean 规整为 UThrowPar。
        /// 接受 Palm、Grip 或 gesture=-1 的未知手势，保证握拳抛出时仍持续更新掌心位置。
        /// </summary>
        private static void UpdateFromBean(GestureBean bean, UThrowPar handData)
        {
            if (bean == null)
            {
                handData.status = false;
                handData.isGrip = false;
                handData.isPalm = false;
                handData.position = Vector3.zero;
                handData.rotation = Vector3.zero;
                return;
            }

            bool isPalm = bean.gesture_type == (int)GestureType.Palm;
            bool isGrip = bean.gesture_type == (int)GestureType.Grip;
            bool isUnknown = bean.gesture_type < 0;
            bool active = isPalm || isGrip || isUnknown;

            handData.status = active;
            handData.isGrip = isGrip;
            handData.isPalm = isPalm;
            handData.position = active ? GetPalmCenter(bean) : Vector3.zero;
            handData.rotation = active ? bean.rotation.eulerAngles : Vector3.zero;
        }

        private static Vector3 GetPalmCenter(GestureBean bean)
        {
            if (bean == null || bean.skeletons == null)
                return bean != null ? bean.position : Vector3.zero;

            int wristIndex = (int)SkeletonIndexFlag.WRIST;
            int middleRootIndex = (int)SkeletonIndexFlag.MIDDLE_FINGER_MCP;
            if (
                wristIndex < 0
                || middleRootIndex < 0
                || wristIndex >= bean.skeletons.Length
                || middleRootIndex >= bean.skeletons.Length
            )
            {
                return bean.position;
            }

            Vector3 wrist = bean.skeletons[wristIndex];
            Vector3 middleRoot = bean.skeletons[middleRootIndex];
            float handLength = Vector3.Distance(wrist, middleRoot);
            if (handLength < 0.02f || handLength > 0.35f)
                return bean.position;

            // 掌心位于手腕与中指掌指关节之间，略偏向中指根。
            return Vector3.Lerp(wrist, middleRoot, 0.58f);
        }

#endif

#if UNITY_EDITOR
        /// <summary>
        /// 编辑器调试：H 模拟张掌，G 模拟握拳；按一次 J 自动完成当前拿取模式与向前挥手。
        /// </summary>
        public void SimulateThrow()
        {
            m_editorThrowActive = true;
            m_editorThrowTimer = 0f;
        }

        private void UpdateEditor()
        {
            m_editorHandData = m_rightHandData;
            Camera camera = m_userCamera != null ? m_userCamera : Camera.main;
            if (camera == null)
            {
                ResetEditorHand();
                return;
            }

            if (Input.GetKeyDown(KeyCode.J))
                SimulateThrow();

            if (m_editorThrowActive)
            {
                m_editorThrowTimer += Time.deltaTime;
                float waveProgress = Mathf.Clamp01(
                    (m_editorThrowTimer - EditorGrabDuration) / EditorWaveDuration
                );
                Vector3 simulatedHandPosition =
                    camera.transform.position
                    + camera.transform.forward * 0.6f
                    + camera.transform.right * 0.15f
                    + camera.transform.forward * (waveProgress * EditorWaveDistance);

                m_editorHandData.status = true;
                bool isWaveStarted = m_editorThrowTimer >= EditorGrabDuration;
                m_editorHandData.isGrip =
                    !m_requireOpenPalmForEditor || isWaveStarted;
                m_editorHandData.isPalm =
                    m_requireOpenPalmForEditor && !isWaveStarted;
                m_editorHandData.position = simulatedHandPosition;
                m_editorHandData.rotation = camera.transform.eulerAngles;

                if (m_editorThrowTimer >= EditorGrabDuration + EditorWaveDuration)
                    m_editorThrowActive = false;
                return;
            }

            bool palmPressed = Input.GetKey(KeyCode.H);
            bool gripPressed = Input.GetKey(KeyCode.G);
            m_editorHandData.status = palmPressed || gripPressed;
            m_editorHandData.isGrip = gripPressed;
            m_editorHandData.isPalm = palmPressed && !gripPressed;
            if (!m_editorHandData.status)
            {
                m_editorHandData.position = Vector3.zero;
                m_editorHandData.rotation = Vector3.zero;
                return;
            }

            Vector3 handPos =
                camera.transform.position
                + camera.transform.forward * 0.6f
                + camera.transform.right * 0.15f;

            m_editorHandData.position = handPos;
            m_editorHandData.rotation = camera.transform.eulerAngles;
        }

        private void ResetEditorHand()
        {
            m_editorThrowActive = false;
            m_editorThrowTimer = 0f;
            m_editorHandData = m_rightHandData;
            m_editorHandData.status = false;
            m_editorHandData.isGrip = false;
            m_editorHandData.isPalm = false;
            m_editorHandData.position = Vector3.zero;
            m_editorHandData.rotation = Vector3.zero;
        }
#endif

#if UNITY_ANDROID && !UNITY_EDITOR
        private void OnTrackedFailed(HandType handType)
        {
            if (handType == HandType.None || handType == HandType.LeftHand)
                m_leftBean = null;
            if (handType == HandType.None || handType == HandType.RightHand)
                m_rightBean = null;
        }

        private void OnRenderHand(HandType handType, GestureBean gestureBean)
        {
            if (handType == HandType.LeftHand)
                m_leftBean = gestureBean;
            if (handType == HandType.RightHand)
                m_rightBean = gestureBean;
        }
#endif
    }
}

#endif
