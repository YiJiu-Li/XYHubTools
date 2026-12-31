using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace Framework.XYEditor.ArtWorkbench
{
    [Serializable]
    public sealed class ScheduleRow
    {
        public AnimationClip clip;
        public double start, duration, blendIn;
        public bool stretch;
        // Preserve authored clip offsets, curves, positions, extrapolation and ease-out on round trips.
        [NonSerialized] internal TimelineClip original;
        [NonSerialized] internal double originalRate;
    }

    public sealed class TimelineAuditIssue
    {
        public string severity { get; internal set; }
        public string description { get; internal set; }
        public bool canAutoFix => fix != null;
        internal Action fix;
    }

    /// <summary>Edits the supplied director, never a sandbox. No scene/asset saves, no play or selection changes.</summary>
    public static class NativeTimelineCopilotService
    {
        public const string Characters = "角色动画", Effects = "粒子特效", Ui = "UI", Audio = "音频";
        const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        const double MaxTime = 1000000;
        static readonly Type Native = Type.GetType("UnityEditor.Timeline.TimelineEditor, Unity.Timeline.Editor");
        static readonly Type Extensions = Native?.Assembly.GetType("UnityEditor.Timeline.TrackExtensions");
        static readonly PropertyInfo MasterTime = Native?.GetProperty("masterSequenceTime", Static);
        static readonly MethodInfo Refresh = Native?.GetMethod("Refresh", Static);
        static readonly object RefreshContents = Refresh == null ? null :
            Enum.Parse(Refresh.GetParameters()[0].ParameterType, "ContentsAddedOrRemoved");
        static ShiftStamp lastShift;

        public static PlayableDirector GetInspectedDirector() =>
            Native?.GetProperty("inspectedDirector", Static)?.GetValue(null) as PlayableDirector;

        public static bool OpenNativeTimelineWindow(PlayableDirector dir)
        {
            if (!dir || !(dir.playableAsset is TimelineAsset)) return false;
            var window = Native?.GetMethod("GetOrCreateWindow", Static)?.Invoke(null, null) as EditorWindow;
            if (!window) return false;
            var set = window.GetType().GetMethod("SetTimeline", new[] { typeof(PlayableDirector) });
            if (set == null) return false;
            set.Invoke(window, new object[] { dir });
            window.Show(); window.Repaint();
            return GetInspectedDirector() == dir;
        }

        public static void RefreshNativeTimeline() { Refresh?.Invoke(null, new[] { RefreshContents }); }
        public static double GetMasterTime() => (double?)MasterTime?.GetValue(null) ?? 0;
        public static void SetMasterTime(double t)
        {
            Time(t, "播放头");
            if (!GetInspectedDirector() || MasterTime == null) throw Error("请先打开原生 Timeline 并选择场景导演。");
            MasterTime.SetValue(null, t);
        }
        public static double GetInspectedTime()
        {
            var convert = Native?.GetMethod("GetInspectedTimeFromMasterTime", Static);
            var master = GetMasterTime();
            return (double?)convert?.Invoke(null, new object[] { master }) ?? master;
        }

        static InvalidOperationException Error(string message) => new InvalidOperationException(message);
        static void Time(double t, string label, bool positive = false)
        {
            if (double.IsNaN(t) || double.IsInfinity(t) || t < 0 || t > MaxTime || (positive && t <= 0))
                throw Error(label + "须为" + (positive ? "大于零" : "非负") + "的有效秒数（最多 100 万秒）。");
        }
        static TimelineAsset Timeline(PlayableDirector dir)
        {
            if (!dir || EditorUtility.IsPersistent(dir) || !dir.gameObject.scene.IsValid() || !dir.gameObject.scene.isLoaded ||
                !(dir.playableAsset is TimelineAsset tl)) throw Error("请选择已加载场景中绑定真实 Timeline 的导演。");
            return tl;
        }
        static bool BusinessSource(string path) =>
            !string.IsNullOrEmpty(path) && path.StartsWith("Assets/Modules/com.xyani.", StringComparison.OrdinalIgnoreCase);
        static void Writable(TimelineAsset tl)
        {
            if (!tl || EditorApplication.isPlayingOrWillChangePlaymode) throw Error("只能在编辑模式修改时间轴。");
            var path = AssetDatabase.GetAssetPath(tl);
            if (BusinessSource(path)) throw Error("此 Timeline 位于业务源包。请将时间轴复制到独立工作目录并重新绑定后再编辑。");
            if (path.Length != 0 && (!path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
                !AssetDatabase.IsOpenForEdit(tl))) throw Error("Timeline 不可编辑；请先将资产复制到可写的 Assets 目录。");
        }
        static T Edit<T>(PlayableDirector dir, string label, Func<T> action)
        {
            var tl = Timeline(dir); Writable(tl);
            if (PrefabStageUtility.GetPrefabStage(dir.gameObject) != null || BusinessSource(dir.gameObject.scene.path))
                throw Error("不在 Prefab 编辑模式或业务场景原件上进行批量写入。请使用独立场景实例。");
            Undo.IncrementCurrentGroup(); int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(label);
            try
            {
                Undo.RegisterCompleteObjectUndo(new Object[] { dir, tl }, label);
                var result = action();
                PrefabUtility.RecordPrefabInstancePropertyModifications(dir);
                EditorUtility.SetDirty(tl); EditorUtility.SetDirty(dir);
                EditorSceneManager.MarkSceneDirty(dir.gameObject.scene);
                RefreshNativeTimeline();
                Undo.CollapseUndoOperations(group);
                return result;
            }
            catch
            {
                Undo.FlushUndoRecordObjects(); Undo.RevertAllDownToGroup(group); throw;
            }
        }
        static IEnumerable<TrackAsset> Walk(TrackAsset track)
        {
            yield return track;
            foreach (var child in track.GetChildTracks())
                foreach (var t in Walk(child)) yield return t;
        }
        static IEnumerable<TrackAsset> Tracks(TimelineAsset tl) => tl.GetRootTracks().SelectMany(Walk);
        static double RawFixed(TimelineAsset tl) => new SerializedObject(tl).FindProperty("m_FixedDuration").doubleValue;
        static void Extend(TimelineAsset tl)
        {
            double end = Tracks(tl).SelectMany(t => t.GetClips()).Select(c => c.end).DefaultIfEmpty(0).Max();
            if (end > RawFixed(tl)) tl.fixedDuration = end; // Never truncate intentional end padding / markers.
        }

        public static GroupTrack EnsureGroup(TimelineAsset tl, string groupName)
        {
            if (!tl || !(groupName == Characters || groupName == Effects || groupName == Ui || groupName == Audio))
                throw Error("分组须为角色动画、粒子特效、UI 或音频。");
            var match = tl.GetRootTracks().OfType<GroupTrack>().Where(t => t.name == groupName).ToList();
            if (match.Count > 1) throw Error("存在同名分组：" + groupName + "。请先在原生 Timeline 整理。");
            if (match.Count == 1) return match[0];
            Writable(tl);
            return tl.CreateTrack<GroupTrack>(null, groupName);
        }
        static GroupTrack EditableGroup(TimelineAsset tl, string name)
        {
            var group = EnsureGroup(tl, name); EditableTrack(group); return group;
        }
        static void EditableTrack(TrackAsset track)
        {
            if (track.lockedInHierarchy) throw Error("轨道已锁定：" + track.name);
        }
        static Transform BoundTransform(Object binding) =>
            binding is Component c ? c.transform : binding is GameObject g ? g.transform : null;

        static List<AnimationTrack> CharacterTracks(PlayableDirector dir, Transform root, Transform target)
        {
            if (!root || root.gameObject.scene != dir.gameObject.scene) throw Error("请选择导演同场景中的角色根节点。");
            return Timeline(dir).GetOutputTracks().OfType<AnimationTrack>().Where(t =>
            {
                var bound = BoundTransform(dir.GetGenericBinding(t));
                return bound && (target ? bound == target : bound == root || bound.IsChildOf(root));
            }).ToList();
        }
        public static List<ScheduleRow> ReadCharacterSchedule(PlayableDirector dir, Transform npcRoot)
        {
            Timeline(dir);
            var tracks = CharacterTracks(dir, npcRoot, null);
            if (tracks.Count > 1) throw Error("角色下有多条绑定动画轨，请缩小选择范围或先在原生 Timeline 整理。");
            return tracks.SelectMany(t => t.GetClips()).OrderBy(c => c.start).Select(c =>
            {
                var source = c.asset as AnimationPlayableAsset;
                if (!source || !source.clip) throw Error("动画轨存在空片段，请先在原生 Timeline 检查。");
                return new ScheduleRow { clip = source.clip, start = c.start, duration = c.duration,
                    blendIn = c.hasBlendIn ? c.blendInDuration : c.easeInDuration, stretch = c.timeScale != 1,
                    original = c, originalRate = c.timeScale };
            }).ToList();
        }
        static void ValidRow(ScheduleRow r)
        {
            if (r == null || !r.clip || r.clip.legacy) throw Error("请选择非 Legacy 的动画片段。");
            Time(r.start, "开始"); Time(r.duration, "时长", true); Time(r.start + r.duration, "结束"); Time(r.blendIn, "融合");
            if (r.blendIn > r.duration) throw Error("融合不能超过片段时长。");
            if (r.stretch && (r.clip.length / r.duration < TimelineClip.kTimeScaleMin ||
                             r.clip.length / r.duration > TimelineClip.kTimeScaleMax))
                throw Error("拉伸倍率超出 Timeline 可用范围。");
        }
        public static List<string> ScheduleWarnings(IList<ScheduleRow> rows)
        {
            var sorted = rows.Where(r => r?.clip).OrderBy(r => r.start).ToList();
            var result = new List<string>();
            for (int i = 1; i < sorted.Count; i++)
            {
                var a = sorted[i-1]; var b = sorted[i];
                var overlap = Math.Min(a.start+a.duration,b.start+b.duration)-b.start;
                if (overlap > 0.35 && (ScaleHeavy(a.clip) || ScaleHeavy(b.clip)))
                    result.Add(a.clip.name + " / " + b.clip.name + " 重叠 " + overlap.ToString("0.##") +
                        " 秒，含多条缩放曲线；建议缩短交叠，避免骨架变形。");
            }
            return result;
        }
        static bool ScaleHeavy(AnimationClip c) =>
            AnimationUtility.GetCurveBindings(c).Count(b => b.propertyName.StartsWith("m_LocalScale", StringComparison.Ordinal)) >= 6;

        public static AnimationTrack ApplyCharacterSchedule(PlayableDirector dir, Transform npcRoot,
            IList<ScheduleRow> rows, bool clearExistingOnTrack)
        {
            var tl = Timeline(dir);
            if (!npcRoot || npcRoot.gameObject.scene != dir.gameObject.scene || rows == null || rows.Count == 0)
                throw Error("请选择同场景角色并至少添加一行动作。");
            foreach (var r in rows) ValidRow(r);
            var targets = rows.Select(r => TimelineBoard.ResolveAnimationTarget(npcRoot, r.clip)).Distinct().ToList();
            if (targets.Count != 1) throw Error("动作指向不同骨架；请选择同一角色的一组动作。");
            var target = targets[0];
            var matches = CharacterTracks(dir, npcRoot, target);
            if (matches.Count > 1) throw Error("该 Animator 存在多条竞争动画轨；请先手工合并，不会自动覆盖。");
            var track = matches.FirstOrDefault();
            if (track && (track.mutedInHierarchy || track.infiniteClip || track.GetChildTracks().Any()))
                throw Error("已有轨道静音、含无限片段或子层；请先在原生 Timeline 整理。");
            if (track) EditableTrack(track);
            var previous = track ? track.GetClips().ToList() : new List<TimelineClip>();
            var keep = new HashSet<TimelineClip>(rows.Where(r=>r.original!=null).Select(r=>r.original));
            if (!keep.IsSubsetOf(previous) || keep.Count != rows.Count(r=>r.original!=null))
                throw Error("原片段已变化或重复，请重新读取排期。");
            // Timeline 1.7 DeleteClip also destroys curves and a recordable clip's source. Never let it
            // destroy a source outside this timeline or a subasset still used by a different clip.
            if (clearExistingOnTrack)
            {
                var all = Tracks(tl).SelectMany(t => t.GetClips()).ToList();
                bool Unsafe(Object asset, TimelineClip owner) => asset &&
                    (AssetDatabase.GetAssetPath(asset) != AssetDatabase.GetAssetPath(tl) ||
                     all.Any(c => c != owner && (c.asset == asset || c.curves == asset ||
                        ((c.asset as AnimationPlayableAsset)?.clip == asset))));
                foreach (var c in previous.Where(c => !keep.Contains(c)))
                    if (Unsafe(c.curves,c) || Unsafe(c.asset,c) ||
                        (c.recordable && Unsafe((c.asset as AnimationPlayableAsset)?.clip,c)))
                        throw Error("该片段使用共享或外部子资产，不能安全移除。请在原生 Timeline 中人工处理。");
            }
            foreach (var row in rows.Where(r=>r.original!=null && ((AnimationPlayableAsset)r.original.asset).clip!=r.clip))
                if (AssetDatabase.GetAssetPath(row.original.asset) != AssetDatabase.GetAssetPath(tl) ||
                    Tracks(tl).SelectMany(t=>t.GetClips()).Any(c=>c!=row.original && c.asset==row.original.asset))
                    throw Error("原片段使用共享 PlayableAsset。请先在原生 Timeline 中独立复制该片段。");
            return Edit(dir, "编排角色动作", () =>
            {
                var group = EditableGroup(tl, Characters);
                if (track && track.parent != group)
                {
                    var move = Extensions?.GetMethod("ReparentTracks", Static);
                    if (move == null || !Equals(move.Invoke(null, new object[] { new List<TrackAsset>{track}, group, null, false }), true))
                        throw Error("当前 Timeline 版本不支持安全移动原轨道。");
                }
                if (!track)
                {
                    track = tl.CreateTrack<AnimationTrack>(group, target.name);
                    var animator = target.GetComponent<Animator>() ?? Undo.AddComponent<Animator>(target.gameObject);
                    dir.SetGenericBinding(track, animator);
                }
                Undo.RegisterCompleteObjectUndo(track, "编排动作");
                if (clearExistingOnTrack)
                    foreach (var c in previous.Where(c=>!keep.Contains(c)))
                        if (!track.DeleteClip(c)) throw Error("无法移除原片段。");
                foreach (var r in rows)
                {
                    var c = r.original ?? track.CreateClip(r.clip);
                    var a = (AnimationPlayableAsset)c.asset;
                    var unchangedSource = a.clip == r.clip;
                    if (!unchangedSource)
                    {
                        Undo.RecordObject(a, "替换动画引用"); a.clip = r.clip;
                        EditorUtility.SetDirty(a); c.displayName = r.clip.name;
                    }
                    double rate = r.stretch ? (r.original != null && unchangedSource && r.duration == c.duration &&
                        r.originalRate != 1 ? r.originalRate : r.clip.length / r.duration) : 1;
                    c.start = r.start; c.duration = r.duration; c.timeScale = rate;
                    if (!c.hasBlendIn || c.blendInDuration != r.blendIn) c.easeInDuration = r.blendIn;
                }
                var blend = Extensions?.GetMethod("ComputeBlendsFromOverlaps", Static, null, new[]{typeof(TrackAsset)}, null);
                if (blend == null) throw Error("当前 Timeline 版本不支持安全计算交叠融合。");
                blend.Invoke(null,new object[]{track});
                EditorUtility.SetDirty(track); Extend(tl); return track;
            });
        }
        public static void AutoChainRows(IList<ScheduleRow> rows, double blendSec)
        {
            Time(blendSec, "融合"); if (rows == null) throw Error("没有排期行。");
            double end = 0, prior = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                if (r == null) throw Error("排期有空行。");
                Time(r.duration,"时长",true);
                // Half-length cap prevents three simultaneous clips on short actions.
                double mix = i == 0 ? 0 : Math.Min(blendSec, Math.Min(prior, r.duration)*0.5);
                r.start = end - mix; r.blendIn = mix; prior = r.duration; end = r.start + r.duration;
            }
        }
        public static void FillToAudioDuration(IList<ScheduleRow> rows, AudioClip voiceClip, AnimationClip fillerClip)
        {
            if (rows == null || !voiceClip || voiceClip.length <= 0) throw Error("请选择有效配音片段。");
            foreach (var r in rows) ValidRow(r);
            double goal = voiceClip.length;
            double end = rows.Select(r=>r.start+r.duration).DefaultIfEmpty(0).Max();
            if (end < goal && (!fillerClip || fillerClip.legacy || fillerClip.length <= 0)) throw Error("需要有效的补齐动作。");
            if (end >= goal)
            {
                for (int i = rows.Count-1; i >= 0; i--)
                {
                    var r = rows[i];
                    if (r.start >= goal) rows.RemoveAt(i);
                    else { r.duration = Math.Min(r.duration, goal-r.start); r.blendIn = Math.Min(r.duration,r.blendIn); }
                }
                return;
            }
            // Restart non-looping filler clips at each cycle instead of holding their final pose.
            if ((goal-end)/fillerClip.length > 10000) throw Error("补齐将产生超过一万行，请改用更长的动作。");
            while (goal-end > 1e-8)
            {
                double length = Math.Min(fillerClip.length, goal-end);
                rows.Add(new ScheduleRow {clip=fillerClip,start=end,duration=length}); end += length;
            }
        }

        sealed class ShiftStamp
        {
            public TimelineAsset timeline;
            public double pivot, delta, fixedBefore, fixedAfter;
            public Dictionary<TimelineClip,double> before, after;
            public Dictionary<TimelineClip,(double duration,double inSec,double outSec)> blendBefore, blendAfter;
        }
        // Keep exact IEEE doubles for an immediate inverse; no lossy decimal/tick rounding of source data.
        public static int ShiftClipsAfter(PlayableDirector dir, double pivotSec, double deltaSec)
        {
            Time(pivotSec, "起点"); Time(Math.Abs(deltaSec),"平移");
            var tl = Timeline(dir);
            var all = Tracks(tl).SelectMany(t=>t.GetClips().Select(c => (track:t,clip:c))).ToList();
            var undo = lastShift;
            bool inverse = undo != null && undo.timeline == tl && undo.pivot == pivotSec && undo.delta == -deltaSec &&
                RawFixed(tl) == undo.fixedAfter && all.Count == undo.after.Count &&
                all.All(p=>undo.after.TryGetValue(p.clip,out var v) && p.clip.start==v &&
                    undo.blendAfter[p.clip].Equals((p.clip.duration,p.clip.blendInDuration,p.clip.blendOutDuration)));
            var moved = all.Where(p=>inverse ? undo.after[p.clip]!=undo.before[p.clip] : p.clip.start>=pivotSec).ToList();
            if (moved.Count==0 || deltaSec==0) return 0;
            foreach (var p in moved)
            {
                EditableTrack(p.track);
                double start = inverse ? undo.before[p.clip] : p.clip.start+deltaSec;
                Time(start,"平移后的开始"); Time(start+p.clip.duration,"平移后的结束");
            }
            var stamp = new ShiftStamp { timeline=tl, pivot=pivotSec, delta=deltaSec, fixedBefore=RawFixed(tl),
                before=all.ToDictionary(p=>p.clip,p=>p.clip.start),
                blendBefore=all.ToDictionary(p=>p.clip,p=>(p.clip.duration,p.clip.blendInDuration,p.clip.blendOutDuration)) };
            int count = Edit(dir, "整体平移 Timeline 片段", () =>
            {
                foreach (var t in moved.Select(p=>p.track).Distinct())
                {
                    Undo.RegisterCompleteObjectUndo(t, "平移片段"); EditorUtility.SetDirty(t);
                }
                foreach (var p in moved) p.clip.start = inverse ? undo.before[p.clip] : p.clip.start+deltaSec;
                // Recompute newly intersecting native blends when only part of a track moves.
                foreach (var t in moved.Select(p=>p.track).Distinct())
                {
                    var cs = t.GetClips().ToArray();
                    if (inverse)
                    {
                        foreach(var c in cs.Where(c => (c.clipCaps & ClipCaps.Blending) != 0))
                        {
                            var old=undo.blendBefore[c];
                            if (old.inSec!=c.blendInDuration) c.blendInDuration=old.inSec;
                            if (old.outSec!=c.blendOutDuration) c.blendOutDuration=old.outSec;
                        }
                        continue;
                    }
                    var stationary=cs.Where(c=>stamp.before[c]==c.start).ToList();
                    if (stationary.Count==0 || !cs.Any(c=>(c.clipCaps & ClipCaps.Blending)!=0)) continue;
                    var boundaryEnd=stationary.Max(c=>c.end);
                    if (cs.Any(c=>stamp.before[c]!=c.start && Math.Min(c.start,stamp.before[c])<boundaryEnd))
                        Extensions?.GetMethod("ComputeBlendsFromOverlaps", Static, null,
                            new[]{typeof(TrackAsset)}, null)?.Invoke(null,new object[]{t});
                }
                if (inverse) tl.fixedDuration=undo.fixedBefore; else Extend(tl);
                return moved.Count;
            });
            stamp.after=all.ToDictionary(p=>p.clip,p=>p.clip.start); stamp.fixedAfter=RawFixed(tl);
            stamp.blendAfter=all.ToDictionary(p=>p.clip,p=>(p.clip.duration,p.clip.blendInDuration,p.clip.blendOutDuration));
            lastShift=inverse ? null : stamp; return count;
        }

        static GameObject NewChild(Transform parent, string name)
        {
            var go=new GameObject(name);
            SceneManager.MoveGameObjectToScene(go, parent.gameObject.scene);
            go.transform.SetParent(parent,false);
            Undo.RegisterCreatedObjectUndo(go,"创建 " + name);
            return go;
        }
        static AudioSource MakeSource(PlayableDirector dir, AudioTrack track, string clipName)
        {
            // Flow stages live under Ani, so share Ani/Audio rather than another hidden container.
            var root = dir.transform;
            for (var a=root; a; a=a.parent)
                if (a.name=="Ani" && a.Find("Audio")) { root=a; break; }
            var container=root.Find("Audio");
            if (!container) container=NewChild(root,"Audio").transform;
            var go=NewChild(container,GameObjectUtility.GetUniqueNameForSibling(container,"音源_" + clipName));
            var source=Undo.AddComponent<AudioSource>(go);
            source.playOnAwake=false; source.loop=false; source.spatialBlend=0; source.volume=SafeVolume(clipName);
            dir.SetGenericBinding(track,source); return source;
        }
        public static float SafeVolume(string name)
        {
            string n=(name??"").ToLowerInvariant();
            return n.Contains("bgm") ? 0.25f :
                n.Contains("voice") || n.Contains("dub") || n.Contains("speak") ? 1f : 0.7f;
        }
        static IEnumerable<T> InScene<T>(Scene scene) where T:Component =>
            scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<T>(true));

        static GameObject ListenerTarget(PlayableDirector dir)
        {
            var scene=dir.gameObject.scene;
            // Do not enable an intentionally disabled listener or double up listeners in additive scenes.
            if (InScene<AudioListener>(scene).Any() || Object.FindObjectsOfType<AudioListener>().Any(l=>l.isActiveAndEnabled))
                return null;
            var cams=InScene<Camera>(scene).Where(c=>c.isActiveAndEnabled).ToList();
            var main=cams.Where(c=>c.CompareTag("MainCamera")).ToList();
            if (main.Count==1) return main[0].gameObject;
            if (cams.Count==1) return cams[0].gameObject;
            if (cams.Count==0 && dir.gameObject.activeInHierarchy) return dir.gameObject;
            return null;
        }
        public static int AddAudioTracksSmart(PlayableDirector dir, IList<AudioClip> clips, double start)
        {
            var tl=Timeline(dir); Time(start,"开始");
            if (clips==null || clips.Count==0 || clips.Any(c=>!c || c.length<=0)) throw Error("请选择有效音频。");
            foreach (var c in clips) Time(start+c.length,"音频结束");
            return Edit(dir,"批量添加独立音轨",()=>
            {
                var group=EditableGroup(tl,Audio);
                foreach(var c in clips)
                {
                    var t=tl.CreateTrack<AudioTrack>(group,c.name); var item=t.CreateClip(c); item.start=start;
                    MakeSource(dir,t,c.name); EditorUtility.SetDirty(t);
                }
                var listener=ListenerTarget(dir); if (listener) Undo.AddComponent<AudioListener>(listener);
                Extend(tl); return clips.Count;
            });
        }
        public static int AddParticleControlTracks(PlayableDirector dir,IList<GameObject> fxObjects,double start,double duration)
        {
            var tl=Timeline(dir); Time(start,"开始"); Time(duration,"时长",true); Time(start+duration,"特效结束");
            if (fxObjects==null || fxObjects.Count==0) throw Error("请选择场景粒子对象。");
            var fx=fxObjects.Distinct().ToList();
            if (fx.Any(go=>!go || go.scene!=dir.gameObject.scene || !go.GetComponentInChildren<ParticleSystem>(true) ||
                dir.transform.IsChildOf(go.transform))) throw Error("目标须为导演同场景的粒子对象，不能是导演或其父节点。");
            return Edit(dir,"批量添加特效控制轨",()=>
            {
                var group=EditableGroup(tl,Effects);
                foreach(var go in fx)
                {
                    var t=tl.CreateTrack<ControlTrack>(group,go.name);
                    var c=t.CreateDefaultClip(); c.displayName=go.name; c.start=start; c.duration=duration;
                    var asset=(ControlPlayableAsset)c.asset;
                    var key=new PropertyName("XY_FX_"+Guid.NewGuid().ToString("N"));
                    asset.sourceGameObject=new ExposedReference<GameObject>{exposedName=key};
                    asset.active=true; asset.updateParticle=true; asset.searchHierarchy=true;
                    asset.updateDirector=false; asset.updateITimeControl=false; dir.SetReferenceValue(key,go);
                    EditorUtility.SetDirty(asset); EditorUtility.SetDirty(t);
                }
                Extend(tl); return fx.Count;
            });
        }

        public static List<TimelineAuditIssue> AuditTimeline(PlayableDirector dir)
        {
            var list=new List<TimelineAuditIssue>();
            void Issue(string severity,string message,Action fix=null) =>
                list.Add(new TimelineAuditIssue{severity=severity,description=message,fix=fix});
            if (!dir || !dir.gameObject.scene.IsValid() || !(dir.playableAsset is TimelineAsset tl))
            { Issue("Error","请选择绑定真实 Timeline 的场景导演。"); return list; }
            var seen=new Dictionary<Animator,AnimationTrack>();
            foreach(var t in tl.GetOutputTracks())
            {
                if (t is ControlTrack || t is GroupTrack || t is MarkerTrack) continue;
                var bound=dir.GetGenericBinding(t);
                if (t is AudioTrack audio && !(bound is AudioSource))
                {
                    Action fix=null;
                    if (!audio.lockedInHierarchy && !bound)
                        fix=()=>MakeSource(dir,audio,audio.GetClips().FirstOrDefault()?.displayName ?? audio.name);
                    Issue("Error","音频轨未绑定独立 AudioSource："+audio.name,fix); continue;
                }
                if (!bound && t.outputs.Any(o=>o.outputTargetType!=null))
                { Issue("Error","轨道未绑定："+t.name); continue; }
                if (t is AnimationTrack anim && !t.mutedInHierarchy)
                {
                    var target=BoundTransform(bound);
                    var animator=target ? target.GetComponent<Animator>() : null;
                    if (!animator) { Issue("Error","动画轨未绑定有效 Animator："+t.name); continue; }
                    if (seen.TryGetValue(animator,out var other))
                        Issue("Warning","同一 Animator 有竞争动画轨："+other.name+"、"+anim.name+"；请人工确认，不自动合并。");
                    else seen.Add(animator,anim);
                }
            }
            var scene=dir.gameObject.scene;
            if (!InScene<AudioListener>(scene).Any(l=>l.isActiveAndEnabled))
            {
                var target=ListenerTarget(dir);
                Action fix=null; if (target) fix=()=>Undo.AddComponent<AudioListener>(target);
                Issue("Warning","当前场景无启用的 AudioListener。"+(target ? "可添加到 "+target.name : "请确认活动相机、其他加载场景及禁用状态。"),fix);
            }
            var lights=InScene<Light>(scene).Where(l=>l.type==LightType.Directional && l.isActiveAndEnabled).ToList();
            if (lights.Count>1) Issue("Warning","有 "+lights.Count+" 盏启用的方向光，可能叠加过曝；保留原美术设置。");
            var tmp=Type.GetType("TMPro.TMP_Text, Unity.TextMeshPro");
            if (tmp!=null)
            {
                var prop=tmp.GetProperty("font"); var txt=tmp.GetProperty("text");
                foreach(var component in scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren(tmp,true)))
                {
                    var font=prop?.GetValue(component) as Object;
                    if (!font) { Issue("Warning","文字未指定字体："+component.name); continue; }
                    var str=txt?.GetValue(component) as string ?? "";
                    var chars=str.Where(ch=>ch>='\u3400' && ch<='\u9fff').Distinct().ToArray();
                    if (chars.Length==0 && font.name.IndexOf("Arial",StringComparison.OrdinalIgnoreCase)<0) continue;
                    if (chars.Length==0) chars=new[]{'中'};
                    if (!Covers(font,chars))
                    {
                        // Swapping custom font/materials can change authored typography; leave the decision to the artist.
                        Issue("Warning","字体或其后备字库未覆盖中文字形："+component.name+" / "+font.name+"。");
                    }
                }
            }
            return list;
        }
        static bool Covers(Object font,char[] chars)
        {
            // tryAddCharacter=false: audit must not modify dynamic font atlases.
            var test=font.GetType().GetMethod("HasCharacter",new[]{typeof(char),typeof(bool),typeof(bool)});
            if (test!=null) return chars.All(ch=>(bool)test.Invoke(font,new object[]{ch,true,false}));
            var basic=font.GetType().GetMethod("HasCharacter",new[]{typeof(char)});
            return basic!=null && chars.All(ch=>(bool)basic.Invoke(font,new object[]{ch}));
        }
        public static int AutoFixAuditIssues(PlayableDirector dir)
        {
            var fixes=AuditTimeline(dir).Where(x=>x.canAutoFix).ToList();
            if (fixes.Count==0) return 0;
            return Edit(dir,"修复 Timeline 安全项",()=>{ foreach(var issue in fixes) issue.fix(); return fixes.Count; });
        }
    }
}
