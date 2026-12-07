#if UNITY_EDITOR
#if UNITY_EDITOR
using UnityEngine;

namespace XY.GestureDemo.DualHandShooting
{
    /// <summary>
    /// Editor 专用输入模拟，不引用 Rokid SDK。运行后可用 L / R 键（旧输入系统）
    /// 或 Game 视图左上角的开关模拟左右手；手掌位置固定在相机前下方。
    /// 自动化测试可关闭 overlay 和 keyboardSimulation 后直接调用控制器 SetHandInput。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DualHandEditorInput : MonoBehaviour
    {
        public bool keyboardSimulation = true;
        public bool showOverlay = true;
        public KeyCode leftKey = KeyCode.L;
        public KeyCode rightKey = KeyCode.R;
        public Vector3 leftPalmOffset = new Vector3(-0.25f, -0.2f, 0.45f);
        public Vector3 rightPalmOffset = new Vector3(0.25f, -0.2f, 0.45f);

        private DualHandShootingController owner;
        private bool leftActive;
        private bool rightActive;
        private bool guiLeft;
        private bool guiRight;

        public void Bind(DualHandShootingController controller)
        {
            owner = controller;
        }

        public void Unbind()
        {
            if (owner != null)
            {
                owner.SetHandInput(DualHandSide.Left, false, default);
                owner.SetHandInput(DualHandSide.Right, false, default);
            }
            owner = null;
        }

        private void OnDisable()
        {
            Unbind();
            leftActive = rightActive = guiLeft = guiRight = false;
        }

        private void Update()
        {
            if (owner == null)
                return;

            bool keyboardLeft = false;
            bool keyboardRight = false;
#if ENABLE_LEGACY_INPUT_MANAGER
            if (keyboardSimulation)
            {
                keyboardLeft = Input.GetKey(leftKey);
                keyboardRight = Input.GetKey(rightKey);
            }
#endif

            bool nextLeft = guiLeft || keyboardLeft;
            bool nextRight = guiRight || keyboardRight;
            if (nextLeft != leftActive)
            {
                leftActive = nextLeft;
                owner.SetHandInput(
                    DualHandSide.Left,
                    leftActive,
                    leftActive ? PalmPosition(DualHandSide.Left) : default);
            }
            else if (leftActive)
            {
                owner.SetHandInput(DualHandSide.Left, true, PalmPosition(DualHandSide.Left));
            }

            if (nextRight != rightActive)
            {
                rightActive = nextRight;
                owner.SetHandInput(
                    DualHandSide.Right,
                    rightActive,
                    rightActive ? PalmPosition(DualHandSide.Right) : default);
            }
            else if (rightActive)
            {
                owner.SetHandInput(DualHandSide.Right, true, PalmPosition(DualHandSide.Right));
            }
        }

        private Vector3 PalmPosition(DualHandSide side)
        {
            Transform origin = owner != null ? owner.transform : transform;
            Camera camera = Camera.main;
            if (camera != null)
                origin = camera.transform;
            Vector3 offset = side == DualHandSide.Left ? leftPalmOffset : rightPalmOffset;
            return origin.TransformPoint(offset);
        }

        private void OnGUI()
        {
            if (!showOverlay || owner == null)
                return;

            GUILayout.BeginArea(new Rect(12f, 12f, 190f, 96f), GUI.skin.box);
            GUILayout.Label("双手射击模拟");
            bool left = GUILayout.Toggle(guiLeft, "左手（L）");
            bool right = GUILayout.Toggle(guiRight, "右手（R）");
            if (left != guiLeft)
            {
                guiLeft = left;
                SendNow(DualHandSide.Left, left);
            }
            if (right != guiRight)
            {
                guiRight = right;
                SendNow(DualHandSide.Right, right);
            }
            GUILayout.EndArea();
        }

        private void SendNow(DualHandSide side, bool active)
        {
            if (owner == null)
                return;
            owner.SetHandInput(side, active, active ? PalmPosition(side) : default);
        }
    }
}
#endif

#endif
