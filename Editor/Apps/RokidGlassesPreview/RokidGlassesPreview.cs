using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace XY.EditorTools
{
    [InitializeOnLoad]
    internal static class RokidGlassesPreview
    {
        private const string SessionKey = "XY.Rokid.GameViewOverlay";
        private const string LayerName = "xy-rokid-gameview-overlay";
        private static readonly Type GameView = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView");
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        // GameView exposes the zoomed image and toolbar bounds only through editor internals.
        private static readonly PropertyInfo ImageRect = GameView?.GetProperty("targetInView", Instance);
        private static readonly PropertyInfo ViewRect = GameView?.GetProperty("viewInWindow", Instance);
        private static readonly PropertyInfo Display = GameView?.GetProperty("targetDisplay", Instance);
        private static double nextCheck;
        internal static bool Supported => ImageRect != null && ViewRect != null && Display != null;
        internal static bool Enabled => SessionState.GetBool(SessionKey, false);

        static RokidGlassesPreview()
        {
            if (Enabled && Supported)
                EditorApplication.update += Update;
            AssemblyReloadEvents.beforeAssemblyReload += RemoveLayers;
        }

        internal static void SetEnabled(bool enabled)
        {
            SessionState.SetBool(SessionKey, enabled);
            EditorApplication.update -= Update;
            if (enabled && Supported)
            {
                nextCheck = 0;
                EditorApplication.update += Update;
                Update();
            }
            else
                RemoveLayers();
        }

        private static void Update()
        {
            if (EditorApplication.timeSinceStartup < nextCheck) return;
            nextCheck = EditorApplication.timeSinceStartup + 0.2;
            foreach (EditorWindow window in Resources.FindObjectsOfTypeAll(GameView))
            {
                var root = window.rootVisualElement;
                var layer = root.Q<IMGUIContainer>(LayerName);
                if (layer == null)
                {
                    layer = new IMGUIContainer(() => Draw(window))
                    {
                        name = LayerName, pickingMode = PickingMode.Ignore, focusable = false
                    };
                    layer.StretchToParentSize();
                    root.Add(layer);
                }
                layer.MarkDirtyRepaint();
            }
        }

        private static void RemoveLayers()
        {
            if (GameView == null) return;
            foreach (EditorWindow window in Resources.FindObjectsOfTypeAll(GameView))
                window.rootVisualElement.Q<IMGUIContainer>(LayerName)?.RemoveFromHierarchy();
        }

        private static void Draw(EditorWindow window)
        {
            if (Event.current.type != EventType.Repaint) return;
            Rect view = (Rect)ViewRect.GetValue(window);
            Rect image = (Rect)ImageRect.GetValue(window);
            int display = (int)Display.GetValue(window);
            Camera camera = Camera.main;
            if (!RendersDisplay(camera, display))
            {
                camera = null;
                foreach (Camera candidate in Camera.allCameras)
                    if (RendersDisplay(candidate, display) && (!camera || candidate.depth < camera.depth))
                        camera = candidate;
            }
            if (!camera || camera.orthographic || image.width <= 0 || image.height <= 0) return;

            // The original preview fits a 16:9 frame to the Game image. FOV only informs binocular overlap.
            const float distance = 0.35f;
            float halfHeight = distance * Mathf.Tan(12f * Mathf.Deg2Rad);
            float halfWidth = halfHeight * 16f / 9f;
            Rect glasses = FitGlassesFrame(image.size);
            float overlap = Mathf.Clamp(camera.stereoSeparation / (4 * halfWidth), 0, 0.49f);
            float insetX = glasses.width * (overlap + (1 - 2 * overlap) * 0.085f);
            float insetY = glasses.height * 0.085f;
            Rect safe = Rect.MinMaxRect(glasses.xMin + insetX, glasses.yMin + insetY,
                glasses.xMax - insetX, glasses.yMax - insetY);

            GUI.BeginGroup(view);
            GUI.BeginClip(image);
            Outline(glasses, Color.cyan);
            Outline(safe, Color.green);
            string label = "Rokid · 0.35 m 安全区";
            if (Selection.activeTransform)
            {
                float depth = camera.WorldToViewportPoint(Selection.activeTransform.position).z;
                label += $"   {Selection.activeTransform.name} · 深度 {depth:F2} m";
            }
            GUI.Label(new Rect(safe.x + 4, safe.y + 2, safe.width, 20), label, EditorStyles.whiteMiniLabel);
            GUI.EndClip();
            GUI.EndGroup();
        }

        private static bool RendersDisplay(Camera camera, int display) =>
            camera && camera.isActiveAndEnabled && camera.cameraType == CameraType.Game &&
            camera.targetTexture == null && camera.targetDisplay == display;

        private static Rect FitGlassesFrame(Vector2 imageSize)
        {
            const float aspect = 16f / 9f;
            float width = Mathf.Min(imageSize.x, imageSize.y * aspect);
            float height = width / aspect;
            return new Rect((imageSize.x - width) * 0.5f, (imageSize.y - height) * 0.5f, width, height);
        }

        private static void Outline(Rect r, Color color)
        {
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1), color);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1, r.width, 1), color);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 1, r.height), color);
            EditorGUI.DrawRect(new Rect(r.xMax - 1, r.y, 1, r.height), color);
        }
    }
}
