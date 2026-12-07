using System;
using UnityEngine;

namespace XY.UxrGestures
{
    public enum ScalePhase { Start, Move, End }
    public sealed class PinchScale : MonoBehaviour
    {
        public event Action<ScalePhase, float> Changed;
        private HandPoseInput input;
        private float baseline, ratio;
        private uint leftPinch, rightPinch;
        public void Bind(HandPoseInput hands) { End(); input = hands; }
        private void Update()
        {
            var l = input != null ? input.Read(PoseHand.Left) : default;
            var r = input != null ? input.Read(PoseHand.Right) : default;
            if (!l.pinch || !r.pinch || !l.finger.HasValue || !r.finger.HasValue) { End(); return; }
            float distance = Vector3.Distance(l.finger.Value.position, r.finger.Value.position);
            if (baseline != 0 && (l.PinchSequence != leftPinch || r.PinchSequence != rightPinch))
            {
                End();
                return;
            }
            if (baseline == 0)
            {
                if (distance < .001f) return;
                leftPinch = l.PinchSequence;
                rightPinch = r.PinchSequence;
                baseline = distance;
                ratio = 1f;
                Changed?.Invoke(ScalePhase.Start, ratio);
                return;
            }
            ratio = distance / baseline;
            Changed?.Invoke(ScalePhase.Move, ratio);
        }
        private void OnDisable() => End();
        private void End()
        {
            if (baseline == 0) return;
            baseline = 0;
            Changed?.Invoke(ScalePhase.End, ratio);
        }
    }
}
