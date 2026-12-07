using System;
using UnityEngine;

namespace XY.UxrGestures
{
    public enum WaveDirection { Left, Right }
    public sealed class HandWave : MonoBehaviour
    {
        public event Action<PoseHand, WaveDirection> Waved;
        private HandPoseInput input;
        private Camera view;
        private readonly float?[] entry = new float?[2];
        private readonly uint[] tracking = new uint[2];
        public void Bind(HandPoseInput hands, Camera camera)
        {
            input = hands;
            view = camera;
            Array.Clear(entry, 0, entry.Length);
        }
        private void OnDisable() => Array.Clear(entry, 0, entry.Length);
        private void Update()
        {
            Check(PoseHand.Left);
            Check(PoseHand.Right);
        }
        private void Check(PoseHand side)
        {
            int i = (int)side;
            var s = input != null ? input.Read(side) : default;
            if (view == null || !s.tracked || !s.middleRoot.HasValue) { entry[i] = null; return; }
            if (tracking[i] != s.TrackingSequence)
            {
                entry[i] = null;
                tracking[i] = s.TrackingSequence;
            }
            var p = view.WorldToViewportPoint(s.middleRoot.Value);
            if (p.z <= 0) { entry[i] = null; return; }
            if (p.x >= .2f && p.x < .8f && p.y >= .2f && p.y < .8f)
            {
                if (!entry[i].HasValue) entry[i] = p.x;
                return;
            }
            if (!entry[i].HasValue) return;
            float dx = p.x - entry[i].Value;
            entry[i] = null;
            if (p.x >= .8f && dx > .1f) Waved?.Invoke(side, WaveDirection.Right);
            else if (p.x < .2f && dx < -.1f) Waved?.Invoke(side, WaveDirection.Left);
        }
    }
}
