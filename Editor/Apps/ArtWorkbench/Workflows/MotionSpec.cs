using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.ArtWorkbench
{
    public enum EaseKind { Smooth, Linear, EaseIn, EaseOut }
    public enum MotionChannelMode { Transform, CanvasGroupAlpha, MaterialFloat }

    [Serializable]
    public class MotionSpec
    {
        public MotionChannelMode mode = MotionChannelMode.Transform;
        public bool move = true, rotate, scale;
        public Vector3 fromPosition, toPosition, fromEuler, toEuler;
        public Vector3 fromScale = Vector3.one, toScale = Vector3.one;
        public EaseKind easing = EaseKind.Smooth;
        public float sway;
        public int cycles = 1;

        // UI CanvasGroup 淡入淡出 或 材质浮点属性（如 _Transparency / _DissolveThreshold）
        public string materialProperty = "_Transparency";
        public float fromAlpha = 0f, toAlpha = 1f;

        public MotionSpec Clone() => (MotionSpec)MemberwiseClone();

        public void Capture(Transform target, bool end)
        {
            if (!target) throw new ArgumentException("请先选择要采样的对象。");
            if (mode == MotionChannelMode.CanvasGroupAlpha)
            {
                var cg = target.GetComponent<CanvasGroup>();
                float val = cg ? cg.alpha : (end ? 1f : 0f);
                if (!end) fromAlpha = val; else toAlpha = val;
                return;
            }
            if (!end)
            {
                fromPosition = target.localPosition;
                fromEuler = target.localEulerAngles;
                fromScale = target.localScale;
                return;
            }
            toPosition = target.localPosition;
            toScale = target.localScale;
            var angles = target.localEulerAngles;
            for (int i = 0; i < 3; i++)
                toEuler[i] = fromEuler[i] + Mathf.DeltaAngle(fromEuler[i], angles[i]);
        }

        public AnimationClip Build(string path, float seconds, float fps)
        {
            if (!Finite(seconds) || seconds <= 0 || !Finite(fps) || fps <= 0 || !Finite(seconds * fps))
                throw new ArgumentException("动画时长和帧率必须是有效的正数。");
            if (!Enum.IsDefined(typeof(EaseKind), easing))
                throw new ArgumentException("请选择有效的缓动方式。");
            path = path ?? "";
            if (path.StartsWith("/") || path.EndsWith("/") || path.Contains("//"))
                throw new ArgumentException("请使用相对于 Animator 的层级路径。");

            var bindings = new List<EditorCurveBinding>(9);
            var curves = new List<AnimationCurve>(9);

            if (mode == MotionChannelMode.CanvasGroupAlpha)
            {
                bindings.Add(EditorCurveBinding.FloatCurve(path, typeof(CanvasGroup), "m_Alpha"));
                curves.Add(Curve(Mathf.Clamp01(fromAlpha), Mathf.Clamp01(toAlpha), seconds, 0));
            }
            else if (mode == MotionChannelMode.MaterialFloat)
            {
                string prop = string.IsNullOrWhiteSpace(materialProperty) ? "_Transparency" : materialProperty.Trim();
                bindings.Add(EditorCurveBinding.FloatCurve(path, typeof(Renderer), "material." + prop));
                curves.Add(Curve(fromAlpha, toAlpha, seconds, 0));
            }
            else
            {
                if (!move && !rotate && !scale)
                    throw new ArgumentException("请至少启用一项动画通道。");
                if (move && !Finite(sway))
                    throw new ArgumentException("摆动幅度必须是有效数字。");
                if (move && sway != 0 && (cycles < 1 || cycles > 256))
                    throw new ArgumentException("摆动次数应为 1 到 256 之间的整数。");

                void Add(string property, Vector3 from, Vector3 to, float amplitude = 0)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        bindings.Add(EditorCurveBinding.FloatCurve(path, typeof(Transform), property + "." + "xyz"[i]));
                        curves.Add(Curve(from[i], to[i], seconds, i == 0 ? amplitude : 0));
                    }
                }
                if (move) Add("m_LocalPosition", fromPosition, toPosition, sway);
                if (rotate) Add("localEulerAnglesRaw", fromEuler, toEuler);
                if (scale) Add("m_LocalScale", fromScale, toScale);
            }

            var clip = new AnimationClip { name = "Motion", legacy = false, frameRate = fps, wrapMode = WrapMode.Once };
            try
            {
                AnimationUtility.SetEditorCurves(clip, bindings.ToArray(), curves.ToArray());
                var settings = AnimationUtility.GetAnimationClipSettings(clip);
                settings.loopTime = false;
                settings.startTime = 0;
                settings.stopTime = seconds;
                AnimationUtility.SetAnimationClipSettings(clip, settings);
                return clip;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(clip);
                throw;
            }
        }

        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        AnimationCurve Curve(float a, float b, float seconds, float amplitude)
        {
            int steps = amplitude == 0 ? 1 : 16 * cycles;
            var keys = new Keyframe[steps + 1];
            double omega = 2 * Math.PI * cycles;
            for (int i = 0; i <= steps; i++)
            {
                double t = (double)i / steps, u = t, rate = 1;
                switch (easing)
                {
                    case EaseKind.Smooth: u = t * t * (3 - 2 * t); rate = 6 * t * (1 - t); break;
                    case EaseKind.EaseIn: u = t * t; rate = 2 * t; break;
                    case EaseKind.EaseOut: u = t * (2 - t); rate = 2 * (1 - t); break;
                }
                double delta = (double)b - a;
                float value = i == 0 ? a : i == steps ? b : (float)(a + delta * u + amplitude * Math.Sin(omega * u));
                float slope = (float)((delta + amplitude * omega * Math.Cos(omega * u)) * rate / seconds);
                if (!Finite(value) || !Finite(slope))
                    throw new ArgumentException("关键帧数值无效，请检查起止值、幅度和时长。");
                keys[i] = new Keyframe((float)(seconds * t), value, slope, slope);
            }
            return new AnimationCurve(keys);
        }
    }
}
