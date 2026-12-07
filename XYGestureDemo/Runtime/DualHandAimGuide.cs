#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace XY.GestureDemo.DualHandShooting
{
    /// <summary>
    /// 两条固定长度、无碰撞的虚线瞄准辅助。左手青色、右手橙色；
    /// 只由控制器显示/隐藏，手别索引与 DualHandSide 一致。
    /// </summary>
    [DisallowMultipleComponent]
    internal sealed class DualHandAimGuide : MonoBehaviour, IDisposable
    {
        private const float GuideWidth = 0.007f;
        private const int DashRepeatCount = 30;
        private static readonly Color LeftGuideColor = new Color(0.33f, 0.83f, 1f, 0.72f);
        private static readonly Color RightGuideColor = new Color(1f, 0.445f, 0f, 0.72f);
        private readonly LineRenderer[] lines = new LineRenderer[2];
        private readonly Material[] materials = new Material[2];
        private Texture2D dashTexture;
        private float guideLength = 6f;
        private bool initialized;

        internal void Initialize(Transform owner, float length)
        {
            Dispose();
            guideLength = Mathf.Max(0.5f, length);
            Transform parent = owner != null ? owner : transform;
            dashTexture = CreateDashTexture();
            for (int i = 0; i < lines.Length; i++)
            {
                materials[i] = CreateGuideMaterial(dashTexture, i == 0 ? LeftGuideColor : RightGuideColor);
                lines[i] = CreateLine(parent, i, materials[i]);
            }
            initialized = true;
        }

        internal void SetHand(int handIndex, bool visible, Vector3 origin, Vector3 direction, float length)
        {
            if (!initialized || handIndex < 0 || handIndex >= lines.Length)
                return;

            LineRenderer line = lines[handIndex];
            if (line == null)
                return;

            if (!visible || !IsFinite(origin) || !IsFinite(direction) || direction.sqrMagnitude < 0.0001f)
            {
                line.enabled = false;
                return;
            }

            guideLength = Mathf.Max(0.5f, length);
            Vector3 forward = direction.normalized;
            line.SetPosition(0, origin);
            line.SetPosition(1, origin + forward * guideLength);
            line.enabled = true;
        }

        private static LineRenderer CreateLine(Transform parent, int handIndex, Material material)
        {
            var lineObject = new GameObject(handIndex == 0 ? "DualHandAimGuide-Left" : "DualHandAimGuide-Right");
            lineObject.layer = parent.gameObject.layer;
            lineObject.transform.SetParent(parent, false);
            var line = lineObject.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.positionCount = 2;
            line.startWidth = GuideWidth;
            line.endWidth = GuideWidth;
            line.numCapVertices = 0;
            line.numCornerVertices = 0;
            line.alignment = LineAlignment.View;
            line.textureMode = LineTextureMode.Stretch;
            line.sharedMaterial = material;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.lightProbeUsage = LightProbeUsage.Off;
            line.reflectionProbeUsage = ReflectionProbeUsage.Off;
            line.sortingOrder = 20;
            line.enabled = false;
            return line;
        }

        private static Texture2D CreateDashTexture()
        {
            var texture = new Texture2D(8, 1, TextureFormat.RGBA32, false, true)
            {
                name = "DualHandAimDash",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave
            };
            Color visible = Color.white;
            var gap = new Color(1f, 1f, 1f, 0f);
            texture.SetPixels(new[] { visible, visible, visible, visible, gap, gap, gap, gap });
            texture.Apply(false, true);
            return texture;
        }

        private static Material CreateGuideMaterial(Texture texture, Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("Unlit/Transparent")
                ?? Shader.Find("Standard");
            if (shader == null)
            {
                Debug.LogWarning("[双手射击] 找不到可用的虚线材质 Shader，瞄准线可能不可见。");
                return null;
            }

            var material = new Material(shader)
            {
                name = "DualHandAimGuide",
                hideFlags = HideFlags.DontSave,
                mainTexture = texture,
                mainTextureScale = new Vector2(DashRepeatCount, 1f),
                renderQueue = (int)RenderQueue.Transparent
            };
            var tiling = new Vector2(DashRepeatCount, 1f);
            if (material.HasProperty("_BaseMap"))
            {
                material.SetTexture("_BaseMap", texture);
                material.SetTextureScale("_BaseMap", tiling);
            }
            if (material.HasProperty("_MainTex"))
                material.SetTextureScale("_MainTex", tiling);
            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color"))
                material.SetColor("_Color", color);
            if (material.HasProperty("_Surface"))
                material.SetFloat("_Surface", 1f);
            if (material.HasProperty("_SrcBlend"))
                material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (material.HasProperty("_DstBlend"))
                material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (material.HasProperty("_ZWrite"))
                material.SetFloat("_ZWrite", 0f);
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            return material;
        }

        private static bool IsFinite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x)
                && !float.IsNaN(value.y) && !float.IsInfinity(value.y)
                && !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }

        private void OnDestroy()
        {
            Dispose();
        }

        public void Dispose()
        {
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i] != null)
                    DestroyOwned(lines[i].gameObject);
                lines[i] = null;
                if (materials[i] != null)
                    DestroyOwned(materials[i]);
                materials[i] = null;
            }
            if (dashTexture != null)
                DestroyOwned(dashTexture);
            dashTexture = null;
            initialized = false;
        }

        private static void DestroyOwned(UnityEngine.Object target)
        {
            if (target == null)
                return;
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                UnityEngine.Object.DestroyImmediate(target);
                return;
            }
#endif
            UnityEngine.Object.Destroy(target);
        }
    }
}

#endif
