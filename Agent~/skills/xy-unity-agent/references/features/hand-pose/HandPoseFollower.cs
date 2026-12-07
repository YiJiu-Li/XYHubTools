using UnityEngine;

namespace XY.UxrGestures
{
    public enum PoseSource { BackFacingPalm, Grip, WorldHand, IndexTip, Wrist }

    public sealed class HandPoseFollower : MonoBehaviour
    {
        private HandPoseInput input;
        private Transform proxy;
        private PoseHand side;
        private PoseSource source;

        public void Bind(HandPoseInput hands, Transform target, PoseHand hand, PoseSource feature)
        {
            if (target != null && (transform.IsChildOf(target) ||
                (hands != null && hands.transform.IsChildOf(target))))
                throw new System.ArgumentException("Proxy must not contain the follower or the hand input.", nameof(target));
            Hide();
            input = hands;
            proxy = target;
            side = hand;
            source = feature;
            Refresh();
        }

        private void LateUpdate() => Refresh();
        private void OnDisable() => Hide();
        private void Hide() { if (proxy != null && proxy.gameObject.activeSelf) proxy.gameObject.SetActive(false); }

        private void Refresh()
        {
            if (proxy == null) return;
            var s = input != null ? input.Read(side) : default;
            Pose? p = s.hand;
            if (source == PoseSource.IndexTip) p = s.finger;
            if (source == PoseSource.Wrist) p = s.wrist;
            if (!isActiveAndEnabled || !s.tracked || !p.HasValue ||
                (source == PoseSource.Grip && !s.grip) ||
                (source == PoseSource.BackFacingPalm && !(s.palm && s.backFacing)))
            {
                Hide();
                return;
            }
            proxy.SetPositionAndRotation(p.Value.position, p.Value.rotation);
            if (!proxy.gameObject.activeSelf) proxy.gameObject.SetActive(true);
        }
    }
}
