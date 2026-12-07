#if UNITY_EDITOR
using UnityEngine;

namespace XY.UxrGestures
{
    // Optional editor input. Attach to the active hand-input host.
    [RequireComponent(typeof(HandPoseInput))]
    public sealed class HandPoseEditorInput : MonoBehaviour
    {
        public Camera view;
        public float depth = .7f;
        private HandPoseInput input;
        private void Awake() => input = GetComponent<HandPoseInput>();
        private void Update()
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            var camera = view != null ? view : Camera.main;
            if (camera == null) { Clear(); return; }
            var cursor = camera.ScreenToViewportPoint(Input.mousePosition);
            Sample(PoseHand.Right, Input.GetKey(KeyCode.R), cursor.x, cursor.y, camera);
            Sample(PoseHand.Left, Input.GetKey(KeyCode.L), 1f - cursor.x, cursor.y, camera);
#endif
        }
#if ENABLE_LEGACY_INPUT_MANAGER
        private void Sample(PoseHand side, bool tracked, float x, float y, Camera camera)
        {
            var p = new Pose(camera.ViewportToWorldPoint(new Vector3(x, y, depth)), camera.transform.rotation);
            bool grip = Input.GetKey(KeyCode.G);
            bool pinch = Input.GetKey(KeyCode.P);
            input.Submit(side, new HandSample {
                tracked = tracked, hand = p, finger = p, wrist = p, middleRoot = p.position,
                grip = grip, pinch = pinch, palm = !grip && !pinch, backFacing = true
            });
        }
#endif
        private void OnDisable() => Clear();
        private void Clear()
        {
            if (input == null) return;
            input.Submit(PoseHand.Left, default);
            input.Submit(PoseHand.Right, default);
        }
    }
}
#endif
