using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using UnityEngine.Timeline;

namespace Framework.XYEditor.ArtWorkbench
{
    public enum Kind { Animation, Visibility, Effect, Audio, Other }

    [Serializable]
    public class Shot
    {
        public int track, index;
        public string label, trackName;
        public Transform target;
        public Kind kind;
        public double start, duration, originalStart, originalLength;
        public bool locked, protectedTrack, stretch = true, removed;
        public AnimationClip original, replacement;
        public AudioClip audioClip, originalAudio;
        public float volume = 1f, originalVolume = 1f;
        [SerializeReference] public MotionSpec motion;
        public string path = "";

        public Shot Clone()
        {
            var s = (Shot)MemberwiseClone();
            s.motion = motion?.Clone();
            return s;
        }

        public bool IsNew => track < 0;
        public double End => start + duration;
        public bool Changed => IsNew || removed || start != originalStart || duration != originalLength
            || replacement || motion != null || audioClip != originalAudio || Mathf.Abs(volume - originalVolume) > 0.001f;
        public bool Timed => !locked && !protectedTrack && !removed;
        public string Title => motion != null
            ? label + (motion.mode == MotionChannelMode.CanvasGroupAlpha ? " · UI淡入淡出" : motion.mode == MotionChannelMode.MaterialFloat ? " · 材质动画" : " · 关键帧")
            : kind == Kind.Audio ? (audioClip ? audioClip.name : label)
            : replacement ? replacement.name : label;
        public string Caption => kind == Kind.Visibility ? "显隐"
            : kind == Kind.Effect ? "特效"
            : kind == Kind.Audio ? "音频"
            : kind == Kind.Animation ? "动画" : "片段";

        public void Reset()
        {
            start = originalStart;
            duration = originalLength;
            motion = null;
            replacement = null;
            audioClip = originalAudio;
            volume = originalVolume;
            removed = false;
            stretch = true;
            path = "";
        }

        public Transform Animated => !target || string.IsNullOrEmpty(path) ? target : target.Find(path);

        public void UseKeys()
        {
            if (!target || kind != Kind.Animation)
                throw new InvalidOperationException("请选择有绑定目标的动画片段。");
            var source = replacement ? replacement : original;
            var bindings = source ? AnimationUtility.GetCurveBindings(source) : Array.Empty<EditorCurveBinding>();

            // 检查是否已为 CanvasGroup 淡入淡出动画
            if (source && bindings.Length == 1 && bindings[0].type == typeof(CanvasGroup) && bindings[0].propertyName == "m_Alpha")
            {
                path = bindings[0].path;
                var c = AnimationUtility.GetEditorCurve(source, bindings[0]);
                motion = new MotionSpec
                {
                    mode = MotionChannelMode.CanvasGroupAlpha,
                    fromAlpha = c != null ? c.Evaluate(0) : 0f,
                    toAlpha = c != null ? c.Evaluate(source.length) : 1f
                };
                replacement = null;
                return;
            }

            var paths = bindings.Where(b => b.type == typeof(Transform)).Select(b => b.path).Distinct().ToArray();
            if (source && (paths.Length != 1 || bindings.Any(b => b.type != typeof(Transform))))
                throw new InvalidOperationException("骨骼或复杂曲线片段请使用替换动画，或新建单节点/UI淡入淡出/材质动画。");
            path = paths.Length == 1 ? paths[0] : "";
            var obj = Animated;
            if (!obj) throw new InvalidOperationException("找不到动画对应的子节点。");
            var m = new MotionSpec();
            m.Capture(obj, false);
            m.Capture(obj, true);
            if (source)
            {
                m.move = false;
                foreach (var b in bindings)
                {
                    int axis = "xyz".IndexOf(b.propertyName.Last());
                    var curve = AnimationUtility.GetEditorCurve(source, b);
                    if (curve == null || axis < 0)
                        throw new InvalidOperationException("请用单节点的位移、欧拉角或缩放动画。");
                    float a = curve.Evaluate(0), z = curve.Evaluate(source.length);
                    if (b.propertyName.StartsWith("m_LocalPosition.")) { m.move = true; m.fromPosition[axis] = a; m.toPosition[axis] = z; }
                    else if (b.propertyName.StartsWith("localEulerAngles")) { m.rotate = true; m.fromEuler[axis] = a; m.toEuler[axis] = z; }
                    else if (b.propertyName.StartsWith("m_LocalScale.")) { m.scale = true; m.fromScale[axis] = a; m.toScale[axis] = z; }
                    else throw new InvalidOperationException("此片段使用其他曲线类型，请选择替换动画。");
                }
            }
            else m.toPosition.y += .2f;
            replacement = null;
            motion = m;
        }
    }

    [Serializable]
    public class TimelineBoard
    {
        public PlayableDirector source;
        public TimelineAsset asset;
        public string scenePath, stamp;
        public int sceneHandle;
        public double length, fps;
        [SerializeReference] public LayoutPlan layout;
        public LayoutFrame framing;
        public List<Shot> rows = new List<Shot>();

        public TimelineBoard Clone()
        {
            var b = (TimelineBoard)MemberwiseClone();
            b.layout = layout?.Clone();
            b.rows = rows.Select(s => s.Clone()).ToList();
            return b;
        }

        public static TimelineBoard Read(PlayableDirector src)
        {
            var scene = src ? src.gameObject.scene : SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded)
                throw new InvalidOperationException("当前没有已加载的活动场景。");
            var tl = src ? src.playableAsset as TimelineAsset : null;
            var b = new TimelineBoard
            {
                source = src,
                asset = tl,
                scenePath = scene.path ?? "",
                sceneHandle = scene.handle,
                length = tl && tl.duration > 0 ? tl.duration : 8,
                fps = tl ? tl.editorSettings.frameRate : 30
            };
            b.stamp = b.Fingerprint();
            if (!tl) return b;
            int i = 0;
            foreach (var t in tl.GetOutputTracks())
            {
                var bound = src.GetGenericBinding(t);
                var binding = bound is Component comp ? comp.transform : bound is GameObject go ? go.transform : null;
                int j = 0;
                foreach (var c in t.GetClips())
                {
                    var a = c.asset as AnimationPlayableAsset;
                    var cp = c.asset as ControlPlayableAsset;
                    var ap = c.asset as AudioPlayableAsset;
                    var fx = cp ? cp.sourceGameObject.Resolve(src) : null;
                    Kind k = a ? Kind.Animation
                        : cp ? Kind.Effect
                        : ap ? Kind.Audio
                        : t is ActivationTrack ? Kind.Visibility
                        : Kind.Other;
                    var s = new Shot
                    {
                        track = i,
                        index = j++,
                        label = c.displayName,
                        trackName = t.name,
                        original = a ? a.clip : null,
                        audioClip = ap ? ap.clip : null,
                        originalAudio = ap ? ap.clip : null,
                        volume = bound is AudioSource asrc ? asrc.volume : 1f,
                        originalVolume = bound is AudioSource asrc2 ? asrc2.volume : 1f,
                        target = cp ? (fx ? fx.transform : null) : binding,
                        start = c.start,
                        originalStart = c.start,
                        duration = c.duration,
                        originalLength = c.duration,
                        kind = k,
                        locked = t.lockedInHierarchy,
                        protectedTrack = t.lockedInHierarchy || t.mutedInHierarchy || k == Kind.Other
                    };
                    b.rows.Add(s);
                }
                i++;
            }
            return b;
        }

        internal string Fingerprint()
            => string.IsNullOrEmpty(scenePath) ? "" : AssetDatabase.GetAssetDependencyHash(scenePath).ToString();

        public void Lock(Shot row, bool locked)
        {
            foreach (var r in rows.Where(s => s.track == row.track && !s.protectedTrack)) r.locked = locked;
        }

        /// <summary>
        /// 骨骼/层级动画目标智能匹配：根据 AnimationClip 曲线相对路径自动定位子层级中的真正骨架根节点，
        /// 避免在角色外层包装节点错误挂重复 Animator 导致动画不播放。
        /// </summary>
        public static Transform ResolveAnimationTarget(Transform selected, AnimationClip clip)
        {
            if (!selected || !clip) return selected;
            var bindings = AnimationUtility.GetCurveBindings(clip);
            string firstSeg = null;
            foreach (var b in bindings)
            {
                if (string.IsNullOrEmpty(b.path)) continue;
                int slash = b.path.IndexOf('/');
                firstSeg = slash > 0 ? b.path.Substring(0, slash) : b.path;
                break;
            }
            if (!string.IsNullOrEmpty(firstSeg))
            {
                if (selected.Find(firstSeg) != null) return selected;
                foreach (var child in selected.GetComponentsInChildren<Transform>(true))
                {
                    if (child == selected) continue;
                    if (child.Find(firstSeg) != null) return child;
                }
            }
            var ownAnim = selected.GetComponent<Animator>();
            if (ownAnim) return selected;
            var childAnim = selected.GetComponentInChildren<Animator>(true);
            return childAnim ? childAnim.transform : selected;
        }

        public Shot Add(Transform target, Kind kind, AnimationClip clip = null, AudioClip audio = null, MotionChannelMode motionMode = MotionChannelMode.Transform)
        {
            if (kind != Kind.Audio && (!target || target.gameObject.scene.handle != sceneHandle))
                throw new InvalidOperationException("请从当前场景层级中选择目标。");
            if (kind == Kind.Audio && !audio)
                throw new InvalidOperationException("请选择要添加的 AudioClip 音频资源。");
            if (kind == Kind.Animation && clip != null)
                target = ResolveAnimationTarget(target, clip);
            int nextTrack = Math.Min(0, rows.Select(s => s.track).DefaultIfEmpty().Min()) - 1;
            var shot = new Shot
            {
                track = nextTrack,
                label = kind == Kind.Audio ? audio.name : (clip ? clip.name : target.name),
                trackName = kind == Kind.Audio ? (target ? target.name : audio.name) : target.name,
                kind = kind,
                target = target,
                replacement = clip,
                audioClip = audio,
                volume = 1f,
                originalVolume = 1f,
                duration = Math.Min(length, clip ? clip.length : audio ? audio.length : kind == Kind.Effect ? 5.0 : 2.0),
                start = 0
            };
            if (kind == Kind.Animation && !clip)
            {
                if (motionMode == MotionChannelMode.CanvasGroupAlpha)
                {
                    shot.motion = new MotionSpec { mode = MotionChannelMode.CanvasGroupAlpha, fromAlpha = 0f, toAlpha = 1f };
                    shot.label = target.name + " 淡入";
                }
                else if (motionMode == MotionChannelMode.MaterialFloat)
                {
                    shot.motion = new MotionSpec { mode = MotionChannelMode.MaterialFloat, materialProperty = "_Transparency", fromAlpha = 0f, toAlpha = 1f };
                    shot.label = target.name + " 材质动画";
                }
                else
                {
                    shot.UseKeys();
                }
            }
            rows.Add(shot);
            return shot;
        }

        public Shot Duplicate(Shot source)
        {
            if (source == null || source.removed) throw new InvalidOperationException("无法复制此片段。");
            var copy = source.Clone();
            copy.track = Math.Min(0, rows.Select(s => s.track).DefaultIfEmpty().Min()) - 1;
            copy.index = 0;
            copy.original = null;
            copy.originalAudio = null;
            if (copy.kind == Kind.Animation && copy.motion == null && !copy.replacement && source.original)
                copy.replacement = source.original;
            copy.start = Math.Min(Math.Max(0, source.End), Math.Max(0, length - copy.duration));
            copy.label = source.label + " (副本)";
            copy.protectedTrack = false;
            copy.locked = false;
            rows.Add(copy);
            return copy;
        }

        public void Check(bool allowEmpty = false, bool requireSavedScene = true)
        {
            var scene = SceneManager.GetActiveScene();
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || AnimationMode.InAnimationMode())
                throw new InvalidOperationException("请退出播放和 Timeline 录制或预览模式，并等待编译结束。");
            if (scene.handle != sceneHandle)
                throw new InvalidOperationException("活动场景已切换，请点击「重新读取」。");
            if (requireSavedScene)
            {
                if (string.IsNullOrEmpty(scenePath) || !scenePath.StartsWith("Assets/"))
                    throw new InvalidOperationException("隔离预览和另存版本需要场景已保存到 Assets 下，请先按 Ctrl+S 保存场景（或使用「直接应用到当前场景」）。");
                if (scene.isDirty || Fingerprint() != stamp)
                    throw new InvalidOperationException("当前场景有未保存改动，请先 Ctrl+S 保存后刷新，或使用「直接应用到当前场景」。");
            }
            if (length <= 0 || length > 3600 || double.IsNaN(length) || fps <= 0 || (rows.Count(r => !r.removed) == 0 && layout == null && !allowEmpty))
                throw new InvalidOperationException("请添加片段并设置有效总时长（最长 3600 秒）。");

            if (layout != null)
            {
                layout.Check();
                if (framing == null) throw new InvalidOperationException("缺少构图参考，请重新摆放。");
                framing.Check();
                foreach (var p in layout.placements.GroupBy(p => p.item.guid).Select(group => group.First()))
                    p.item.LoadChecked(layout.folderGuid);
            }

            var tracks = asset ? asset.GetOutputTracks().ToArray() : Array.Empty<TrackAsset>();
            foreach (var s in rows)
            {
                if (s.removed) continue;
                if (s.protectedTrack && s.Changed) throw new InvalidOperationException(s.label + " 受保护，不能修改。");
                if (!s.IsNew && requireSavedScene && (s.track >= tracks.Length || tracks[s.track].name != s.trackName))
                    throw new InvalidOperationException("源轨道已变化，请重新读取。");
                if (s.start < 0 || s.duration <= 0 || double.IsNaN(s.End) || s.End > length + .0001 || (s.Changed && s.duration < 1 / fps - .000001))
                    throw new InvalidOperationException(s.label + " 超出时间范围或不足一帧，请调整起点、时长或总长。");
                if (!s.Changed) continue;
                if (s.kind != Kind.Audio && (!s.target || s.target.gameObject.scene.handle != sceneHandle))
                    throw new InvalidOperationException(s.label + " 缺少场景内绑定对象。");
                if (s.kind == Kind.Audio && !s.audioClip)
                    throw new InvalidOperationException(s.label + " 未指定 AudioClip。");
                if (s.kind == Kind.Animation && s.motion == null && !(s.replacement ? s.replacement : s.original))
                    throw new InvalidOperationException(s.label + " 未指定动画剪辑。");
                if (s.replacement && (s.replacement.legacy || !EditorUtility.IsPersistent(s.replacement)))
                    throw new InvalidOperationException("请选择项目中非 Legacy 的动画文件。");
                if (s.motion != null && !s.Animated) throw new InvalidOperationException("找不到动画子节点。");
                foreach (var other in rows.Where(o => o != s && !o.removed && o.track == s.track))
                {
                    double overlap = Math.Min(s.End, other.End) - Math.Max(s.start, other.start);
                    double existing = Math.Min(s.originalStart + s.originalLength, other.originalStart + other.originalLength)
                        - Math.Max(s.originalStart, other.originalStart);
                    if (overlap > Math.Max(0, existing) + .00001)
                        throw new InvalidOperationException(s.trackName + " 中的片段发生重叠，请错开时间。");
                }
            }
        }
    }
}
