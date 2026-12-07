using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using Rokid.UXR.Interaction;
#endif

namespace XY.UxrGestures
{
    public enum PoseHand { Left, Right }
    public struct HandSample
    {
        public bool tracked, palm, backFacing, grip, pinch;
        // Tokens change when a new continuous tracking or pinch sequence begins.
        public uint TrackingSequence { get; internal set; }
        public uint PinchSequence { get; internal set; }
        public Pose hand;
        public Pose? finger, wrist;
        public Vector3? middleRoot;
    }

    [DisallowMultipleComponent]
    public sealed class HandPoseInput : MonoBehaviour
    {
        private readonly HandSample[] hands = new HandSample[2];
        private uint nextSequence;
        public HandSample Read(PoseHand side) => hands[(int)side];

        public void Submit(PoseHand side, HandSample sample)
        {
            if (!isActiveAndEnabled) return;
            int index = (int)side;
            var previous = hands[index];
            if (!sample.tracked)
            {
                hands[index] = default;
                return;
            }
            sample.TrackingSequence = previous.tracked ? previous.TrackingSequence : ++nextSequence;
            sample.PinchSequence = sample.pinch && sample.finger.HasValue
                ? (previous.pinch && previous.finger.HasValue ? previous.PinchSequence : ++nextSequence)
                : 0;
            hands[index] = sample;
        }

        private void OnEnable()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            GesEventInput.OnRenderHand += Receive;
            GesEventInput.OnTrackedFailed += Lost;
#endif
        }

        private void OnDisable()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            GesEventInput.OnRenderHand -= Receive;
            GesEventInput.OnTrackedFailed -= Lost;
#endif
            System.Array.Clear(hands, 0, hands.Length);
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void Lost(HandType side)
        {
            if (side == HandType.None || side == HandType.LeftHand) Submit(PoseHand.Left, default);
            if (side == HandType.None || side == HandType.RightHand) Submit(PoseHand.Right, default);
        }

        private static Vector3? Joint(GestureBean b, SkeletonIndexFlag joint)
        {
            int i = (int)joint;
            return b.skeletons != null && i >= 0 && i < b.skeletons.Length ? (Vector3?)b.skeletons[i] : null;
        }

        private static Pose? JointPose(GestureBean b, SkeletonIndexFlag joint)
        {
            var p = Joint(b, joint);
            if (!p.HasValue) return null;
            int i = (int)joint;
            var rotation = b.skeletonsRot != null && i < b.skeletonsRot.Length ? b.skeletonsRot[i] : b.rotation;
            return new Pose(p.Value, rotation);
        }

        private void Receive(HandType side, GestureBean b)
        {
            if (b == null || side == HandType.None) { Lost(side); return; }
            if (side != HandType.LeftHand && side != HandType.RightHand) return;
            Submit(side == HandType.LeftHand ? PoseHand.Left : PoseHand.Right, new HandSample {
                tracked = true, hand = new Pose(b.position, b.rotation),
                palm = b.gesture_type == (int)GestureType.Palm,
                backFacing = b.hand_orientation == (int)HandOrientation.Back,
                grip = b.gesture_type == (int)GestureType.Grip,
                pinch = b.gesture_type == (int)GestureType.Pinch,
                finger = JointPose(b, SkeletonIndexFlag.INDEX_FINGER_TIP),
                wrist = JointPose(b, SkeletonIndexFlag.WRIST),
                middleRoot = Joint(b, SkeletonIndexFlag.MIDDLE_FINGER_MCP)
            });
        }
#endif
    }
}
