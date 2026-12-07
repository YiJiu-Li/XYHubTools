#if UNITY_ANDROID && !UNITY_EDITOR
using Rokid.UXR.Interaction;
using UnityEngine;

namespace XY.DualHandShooting
{
    /// <summary>
    /// Rokid 手部 SDK 真机输入。只在 Android 真机宏下编译；读取掌心骨骼位置，
    /// 订阅/解绑与 GestureManager 使用同一组静态事件。
    /// 有效手势定义为：手势类型不是 None 且手掌朝向不是 None。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RokidHandTrackingInput : MonoBehaviour
    {
        private DualHandShootingController owner;
        private bool subscribed;

        public void Bind(DualHandShootingController controller)
        {
            owner = controller;
            Subscribe();
        }

        public void Unbind()
        {
            Unsubscribe();
            owner = null;
        }

        private void OnEnable()
        {
            Subscribe();
        }

        private void OnDisable()
        {
            Unsubscribe();
        }

        private void OnDestroy()
        {
            Unsubscribe();
            owner = null;
        }

        private void Subscribe()
        {
            if (subscribed)
                return;
            GesEventInput.OnTrackedFailed += HandleTrackedFailed;
            GesEventInput.OnRenderHand += HandleRenderHand;
            subscribed = true;
        }

        private void Unsubscribe()
        {
            if (!subscribed)
                return;
            GesEventInput.OnTrackedFailed -= HandleTrackedFailed;
            GesEventInput.OnRenderHand -= HandleRenderHand;
            subscribed = false;
        }

        private void HandleTrackedFailed(HandType handType)
        {
            if (owner == null)
                return;

            if (handType == HandType.None || handType == HandType.LeftHand)
                owner.SetHandInput(DualHandSide.Left, false, default);
            if (handType == HandType.None || handType == HandType.RightHand)
                owner.SetHandInput(DualHandSide.Right, false, default);
        }

        private void HandleRenderHand(HandType handType, GestureBean gestureBean)
        {
            if (owner == null)
                return;

            if (handType == HandType.None)
            {
                owner.SetHandInput(DualHandSide.Left, false, default);
                owner.SetHandInput(DualHandSide.Right, false, default);
                return;
            }
            if (handType != HandType.LeftHand && handType != HandType.RightHand)
                return;

            DualHandSide side = handType == HandType.LeftHand ? DualHandSide.Left : DualHandSide.Right;
            // 空手势数据表示这一帧没有有效样本，必须让该手失效，不能沿用旧状态。
            if (gestureBean == null)
            {
                owner.SetHandInput(side, false, default);
                return;
            }

            GestureType gesture = (GestureType)gestureBean.gesture_type;
            HandOrientation orientation = (HandOrientation)gestureBean.hand_orientation;
            if (gesture == GestureType.None || orientation == HandOrientation.None)
            {
                owner.SetHandInput(side, false, default);
                return;
            }

            GesEventInput input = GesEventInput.Instance;
            if (input == null)
            {
                owner.SetHandInput(side, false, default);
                return;
            }

            Pose palm = input.GetSkeletonPose(SkeletonIndexFlag.PALM, handType);
            owner.SetHandInput(side, true, palm.position);
        }
    }
}
#endif
