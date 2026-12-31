using System;
using System.Collections.Generic;
using System.IO;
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
    /// <summary>
    /// 双模式时间轴与场景构建器：
    /// 1) Preview / Export：在隔离预览场景与独立副本目录中安全预览与另存版本（零污染原场景）；
    /// 2) ApplyDirect：直接把改动写入当前活动场景与 Timeline，并完整包裹 Unity Undo 组支持 Ctrl+Z 回退。
    /// </summary>
    public sealed class TimelineVersionBuilder : IDisposable
    {
        [Serializable] class LayoutRecipe { public LayoutFrame framing; public LayoutPlan layout; }

        public const string Base = "Assets/XYArtWorkbench";
        public const string Output = Base + "/Versions";
        public const string ClipsOutput = Base + "/Clips";

        public PlayableDirector director { get; private set; }
        public TimelineAsset timeline { get; private set; }
        public string sceneFile { get; private set; }
        public Camera camera { get; private set; }
        public RenderTexture image { get; private set; }

        Scene sandbox;
        string folder;
        bool preview, committed;
        SkinnedMeshRenderer[] previewSkins;
        readonly List<AnimationClip> temporary = new List<AnimationClip>();

        public static TimelineVersionBuilder Preview(TimelineBoard plan)
        {
            var v = new TimelineVersionBuilder();
            try { v.Create(plan, true); return v; }
            catch { v.Dispose(); throw; }
        }

        public static string Export(TimelineBoard plan)
        {
            using (var v = new TimelineVersionBuilder())
            {
                v.Create(plan, false);
                return v.sceneFile;
            }
        }

        /// <summary>
        /// 将草稿中的 Timeline 改动与布景直接应用到当前活动场景（带 Unity Undo 组）。
        /// </summary>
        public static string ApplyDirect(TimelineBoard plan)
        {
            plan.Check(allowEmpty: false, requireSavedScene: false);
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded || scene.handle != plan.sceneHandle)
                throw new InvalidOperationException("当前活动场景已变化，请先重新读取。");

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("XY 美术工作台：应用草稿");

            int appliedTracks = 0, appliedClips = 0, placedObjects = 0;

            PlayableDirector targetDirector = plan.source;
            TimelineAsset targetTimeline = plan.asset;

            bool hasTimelineChanges = plan.rows.Any(r => r.Changed)
                || (plan.asset && (Math.Abs(plan.asset.duration - plan.length) > 0.001 || Math.Abs(plan.asset.editorSettings.frameRate - plan.fps) > 0.001));

            if (hasTimelineChanges || plan.layout != null)
            {
                if (!targetDirector)
                {
                    var hostGo = new GameObject("XY_TimelineDirector");
                    SceneManager.MoveGameObjectToScene(hostGo, scene);
                    Undo.RegisterCreatedObjectUndo(hostGo, "创建 PlayableDirector");
                    targetDirector = hostGo.AddComponent<PlayableDirector>();
                    targetDirector.playOnAwake = true;
                    targetDirector.extrapolationMode = DirectorWrapMode.Hold;
                }
                if (!targetTimeline)
                {
                    SceneSandboxBuilder.EnsureFolder(ClipsOutput);
                    string tlPath = AssetDatabase.GenerateUniqueAssetPath(ClipsOutput + "/" + (string.IsNullOrEmpty(scene.name) ? "Sequence" : scene.name) + "_Timeline.playable");
                    targetTimeline = ScriptableObject.CreateInstance<TimelineAsset>();
                    targetTimeline.name = Path.GetFileNameWithoutExtension(tlPath);
                    AssetDatabase.CreateAsset(targetTimeline, tlPath);
                    Undo.RecordObject(targetDirector, "绑定新建 Timeline");
                    targetDirector.playableAsset = targetTimeline;
                    plan.source = targetDirector;
                    plan.asset = targetTimeline;
                }

                Undo.RecordObject(targetTimeline, "更新 Timeline 参数");
                Undo.RecordObject(targetDirector, "更新 Director 绑定");
                targetTimeline.editorSettings.frameRate = plan.fps;
                targetTimeline.durationMode = TimelineAsset.DurationMode.FixedLength;
                targetTimeline.fixedDuration = plan.length;

                var existingTracks = targetTimeline.GetOutputTracks().ToArray();
                var existingClips = existingTracks.Select(t => t.GetClips().ToArray()).ToArray();

                SceneSandboxBuilder.EnsureFolder(ClipsOutput);
                int clipNum = 0;
                foreach (var row in plan.rows)
                {
                    clipNum++;
                    if (row.removed)
                    {
                        if (!row.IsNew && row.track >= 0 && row.track < existingTracks.Length && row.index >= 0 && row.index < existingClips[row.track].Length)
                        {
                            Undo.RecordObject(existingTracks[row.track], "移除片段");
                            targetTimeline.DeleteClip(existingClips[row.track][row.index]);
                            appliedClips++;
                        }
                        continue;
                    }
                    if (!row.Changed) continue;

                    TrackAsset track;
                    TimelineClip clip;
                    if (row.IsNew)
                    {
                        track = CreateTrackForRow(targetTimeline, targetDirector, row, row.target, out clip, directUndo: true);
                        appliedTracks++;
                    }
                    else
                    {
                        if (row.track >= existingTracks.Length || row.index >= existingClips[row.track].Length)
                            continue;
                        track = existingTracks[row.track];
                        clip = existingClips[row.track][row.index];
                        if (row.protectedTrack) continue;
                        Undo.RecordObject(track, "修改 Timeline 轨道");
                    }

                    ApplyRowToClip(row, track, clip, plan, ClipsOutput, clipNum, isPreview: false, temporaryClips: null);
                    appliedClips++;
                }

                if (plan.layout != null)
                {
                    var spawned = LayoutStage.Build(plan, scene, targetDirector, targetTimeline, directUndo: true);
                    placedObjects = spawned.Count;
                }

                // 若时间轴含音频轨，确保主相机拥有 AudioListener，避免 Play Mode 无声
                if (plan.rows.Any(r => !r.removed && r.kind == Kind.Audio))
                {
                    bool hasListener = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<AudioListener>(true)).Any();
                    if (!hasListener)
                    {
                        var sceneCam = LayoutFrame.FindCamera(scene);
                        if (sceneCam) Undo.AddComponent<AudioListener>(sceneCam.gameObject);
                    }
                }

                EditorUtility.SetDirty(targetTimeline);
                EditorUtility.SetDirty(targetDirector);
                AssetDatabase.SaveAssetIfDirty(targetTimeline);
                EditorSceneManager.MarkSceneDirty(scene);
            }

            Undo.CollapseUndoOperations(undoGroup);
            return $"已直接应用到当前场景（可 Ctrl+Z 撤销）：更新 {appliedClips} 个片段，新增 {appliedTracks} 条轨道，摆放 {placedObjects} 个物体。";
        }

        static TrackAsset CreateTrackForRow(TimelineAsset tl, PlayableDirector dir, Shot row, Transform target, out TimelineClip clip, bool directUndo)
        {
            if (row.kind == Kind.Visibility)
            {
                var at = tl.CreateTrack<ActivationTrack>(null, row.trackName + " · 显隐");
                clip = at.CreateDefaultClip();
                dir.SetGenericBinding(at, target.gameObject);
                at.postPlaybackState = ActivationTrack.PostPlaybackState.Revert;
                clip.displayName = row.label;
                return at;
            }
            if (row.kind == Kind.Effect)
            {
                var ct = tl.CreateTrack<ControlTrack>(null, row.trackName + " · 特效控制");
                clip = ct.CreateDefaultClip();
                clip.displayName = row.label;
                var fx = (ControlPlayableAsset)clip.asset;
                fx.sourceGameObject = new ExposedReference<GameObject> { exposedName = new PropertyName("XYArtFX_" + Guid.NewGuid().ToString("N")) };
                if (target) dir.SetReferenceValue(fx.sourceGameObject.exposedName, target.gameObject);
                fx.active = true;
                fx.updateParticle = true;
                fx.updateDirector = false;
                fx.updateITimeControl = false;
                fx.searchHierarchy = true;
                fx.particleRandomSeed = (uint)(4101 + Math.Abs(row.track * 37 + row.label.GetHashCode() % 997));
                EditorUtility.SetDirty(fx);
                return ct;
            }
            if (row.kind == Kind.Audio)
            {
                var aud = tl.CreateTrack<AudioTrack>(null, row.trackName + " · 音频");
                clip = aud.CreateClip(row.audioClip);
                AudioSource src = null;
                if (target)
                {
                    src = target.GetComponent<AudioSource>();
                    if (!src) src = directUndo ? Undo.AddComponent<AudioSource>(target.gameObject) : target.gameObject.AddComponent<AudioSource>();
                }
                else if (dir)
                {
                    // 关键修复(D11)：未选音源时自动在 Director 下创建专属 2D AudioSource 并绑定，否则 Play Mode 无声
                    string safeName = "XY_Audio_" + (row.audioClip ? row.audioClip.name : "Track");
                    var audioGo = new GameObject(safeName);
                    audioGo.transform.SetParent(dir.transform, false);
                    if (directUndo) Undo.RegisterCreatedObjectUndo(audioGo, "创建音频轨道音源");
                    src = audioGo.AddComponent<AudioSource>();
                    src.playOnAwake = false;
                    src.loop = false;
                    src.spatialBlend = 0f;
                }
                if (src)
                {
                    src.playOnAwake = false;
                    src.volume = Mathf.Clamp01(row.volume);
                    dir.SetGenericBinding(aud, src);
                }
                clip.displayName = row.audioClip ? row.audioClip.name : row.label;
                return aud;
            }

            if (row.replacement != null)
                target = TimelineBoard.ResolveAnimationTarget(target, row.replacement);
            var anim = target.GetComponent<Animator>();
            if (!anim) anim = directUndo ? Undo.AddComponent<Animator>(target.gameObject) : target.gameObject.AddComponent<Animator>();
            if (row.motion != null && row.motion.mode == MotionChannelMode.CanvasGroupAlpha && !target.GetComponent<CanvasGroup>())
            {
                if (directUndo) Undo.AddComponent<CanvasGroup>(target.gameObject);
                else target.gameObject.AddComponent<CanvasGroup>();
            }

            // 关键修复(D2)：同 Animator 的后续动画优先并入已有 AnimationTrack，避免多条竞争轨互相覆盖冻结姿势
            AnimationTrack tr = FindReusableAnimationTrack(tl, dir, anim, row);
            if (tr == null)
            {
                tr = tl.CreateTrack<AnimationTrack>(null, row.trackName + " · 动画");
                tr.trackOffset = TrackOffset.ApplyTransformOffsets;
                dir.SetGenericBinding(tr, anim);
            }
            clip = tr.CreateClip<AnimationPlayableAsset>();
            clip.displayName = row.label;
            return tr;
        }

        static AnimationTrack FindReusableAnimationTrack(TimelineAsset tl, PlayableDirector dir, Animator anim, Shot row)
        {
            if (!tl || !dir || !anim) return null;
            foreach (var existing in tl.GetOutputTracks().OfType<AnimationTrack>())
            {
                if (existing.lockedInHierarchy || existing.mutedInHierarchy) continue;
                var bound = dir.GetGenericBinding(existing);
                bool sameAnimator = bound == anim || (bound is GameObject g && g == anim.gameObject);
                if (!sameAnimator) continue;
                // 避免把大段重叠的并发通道强行挤到一条轨，但允许 <= 1.2s 的正常动作融合过渡
                bool heavyOverlap = existing.GetClips().Any(c =>
                {
                    double overlap = Math.Min(c.end, row.End) - Math.Max(c.start, row.start);
                    return overlap > 1.25;
                });
                if (!heavyOverlap) return existing;
            }
            return null;
        }

        static void ApplyRowToClip(Shot row, TrackAsset t, TimelineClip c, TimelineBoard plan, string clipFolder, int number, bool isPreview, List<AnimationClip> temporaryClips)
        {
            if (row.kind == Kind.Audio)
            {
                if (c.asset is AudioPlayableAsset ap && row.audioClip)
                {
                    ap.clip = row.audioClip;
                    c.displayName = row.audioClip.name;
                    EditorUtility.SetDirty(ap);
                }
                if (plan?.source)
                {
                    var boundSrc = plan.source.GetGenericBinding(t) as AudioSource;
                    if (boundSrc)
                    {
                        boundSrc.volume = Mathf.Clamp01(row.volume);
                        EditorUtility.SetDirty(boundSrc);
                    }
                }
            }
            else if (row.motion != null || row.replacement)
            {
                var a = c.asset as AnimationPlayableAsset;
                if (a != null)
                {
                    var clip = row.replacement;
                    if (row.motion != null)
                    {
                        clip = row.motion.Build(row.path, (float)row.duration, (float)plan.fps);
                        clip.name = "Motion_" + number.ToString("00");
                        if (isPreview) temporaryClips?.Add(clip);
                        else
                        {
                            string path = AssetDatabase.GenerateUniqueAssetPath(clipFolder + "/" + clip.name + ".anim");
                            AssetDatabase.CreateAsset(clip, path);
                        }
                    }
                    a.clip = clip;
                    a.removeStartOffset = false;
                    a.position = Vector3.zero;
                    a.eulerAngles = Vector3.zero;
                    a.loop = AnimationPlayableAsset.LoopMode.Off;
                    c.displayName = row.motion != null ? row.label + " · " + clip.name : clip.name;
                    c.clipIn = 0;
                    c.timeScale = row.stretch && row.motion == null && clip.length > 0.0001f ? Rate(clip.length / row.duration) : 1;
                    EditorUtility.SetDirty(a);
                }
            }
            else if (!row.IsNew && row.kind == Kind.Animation && row.stretch && row.duration != row.originalLength)
            {
                c.timeScale = Rate(c.timeScale * row.originalLength / row.duration);
            }
            c.start = row.start;
            c.duration = row.duration;
            if (!row.protectedTrack) t.locked = row.locked;
            EditorUtility.SetDirty(t);
        }

        static Scene OpenPreview(string path)
        {
            var op = typeof(EditorSceneManager).GetMethod("OpenPreviewScene",
                BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
            if (op == null) throw new NotSupportedException("当前 Unity 版本不支持隔离预览，可使用「直接应用到当前场景」或「生成新版本」。");
            return (Scene)op.Invoke(null, new object[] { path });
        }

        public Transform CopyOf(Transform original) => FindCopy(original);

        Transform FindCopy(Transform original)
        {
            var ids = new Stack<int>();
            for (var n = original; n; n = n.parent) ids.Push(n.GetSiblingIndex());
            var roots = sandbox.GetRootGameObjects();
            int rootIdx = ids.Pop();
            if (rootIdx < 0 || rootIdx >= roots.Length)
                throw new InvalidOperationException("场景层级与已保存文件不一致，请先保存场景。");
            var copy = roots[rootIdx].transform;
            while (ids.Count > 0) copy = copy.GetChild(ids.Pop());
            if (copy.name != original.name || copy.gameObject.scene != sandbox)
                throw new InvalidOperationException("场景层级与已保存文件不一致。");
            return copy;
        }

        void Create(TimelineBoard plan, bool isPreview)
        {
            plan.Check(isPreview, requireSavedScene: true);
            preview = isPreview;
            string slug = Path.GetFileNameWithoutExtension(plan.scenePath);
            SceneSandboxBuilder.EnsureFolder(preview ? Base + "/Scratch" : Output);
            string parent = preview ? Base + "/Scratch" : Output;
            string label = preview ? "Scratch_" + Guid.NewGuid().ToString("N") : slug + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string dst = AssetDatabase.GenerateUniqueAssetPath(parent + "/" + label);
            string guid = AssetDatabase.CreateFolder(parent, Path.GetFileName(dst));
            if (string.IsNullOrEmpty(guid)) throw new IOException("无法创建工作目录。");
            folder = AssetDatabase.GUIDToAssetPath(guid);
            string playable = folder + "/Sequence.playable";

            if (plan.asset)
            {
                if (!AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(plan.asset), playable))
                    throw new IOException("时间轴复制失败。");
                timeline = AssetDatabase.LoadAssetAtPath<TimelineAsset>(playable);
            }
            else
            {
                timeline = ScriptableObject.CreateInstance<TimelineAsset>();
                timeline.name = "Sequence";
                AssetDatabase.CreateAsset(timeline, playable);
            }
            if (!timeline || timeline == plan.asset) throw new InvalidOperationException("未能创建独立时间轴。");

            if (preview) sandbox = OpenPreview(plan.scenePath);
            else
            {
                sceneFile = folder + "/" + slug + "_Edit.unity";
                if (!AssetDatabase.CopyAsset(plan.scenePath, sceneFile)) throw new IOException("场景复制失败。");
                sandbox = EditorSceneManager.OpenScene(sceneFile, OpenSceneMode.Additive);
            }
            if (!sandbox.IsValid() || !sandbox.isLoaded || sandbox.handle == plan.sceneHandle)
                throw new InvalidOperationException("无法打开隔离场景。");

            if (plan.source)
            {
                var list = plan.source.GetComponents<PlayableDirector>();
                director = FindCopy(plan.source.transform).GetComponents<PlayableDirector>()[Array.IndexOf(list, plan.source)];
                if (!director || director.playableAsset != plan.asset)
                    throw new InvalidOperationException("导演与源时间轴不匹配。");
            }
            else
            {
                foreach (var other in sandbox.GetRootGameObjects().SelectMany(go => go.GetComponentsInChildren<PlayableDirector>(true)))
                    other.playOnAwake = false;
                var host = sandbox.GetRootGameObjects().FirstOrDefault(go => go.activeInHierarchy && go.scene == sandbox);
                if (!host) throw new InvalidOperationException("空白时间轴需要至少一个启用的场景根对象。");
                director = host.GetComponent<PlayableDirector>();
                if (director)
                {
                    if (director.playableAsset is TimelineAsset prior)
                        foreach (var track in prior.GetOutputTracks()) director.ClearGenericBinding(track);
                }
                else
                {
                    director = host.AddComponent<PlayableDirector>();
                }
                director.enabled = true;
                director.playOnAwake = true;
                director.extrapolationMode = DirectorWrapMode.Hold;
            }

            var old = plan.asset ? plan.asset.GetOutputTracks().ToArray() : Array.Empty<TrackAsset>();
            var tracks = timeline.GetOutputTracks().ToArray();
            for (int i = 0; i < Math.Min(tracks.Length, old.Length); i++)
            {
                var target = director.GetGenericBinding(old[i]);
                director.ClearGenericBinding(old[i]);
                if (target) director.SetGenericBinding(tracks[i], target);
            }

            director.playableAsset = timeline;
            timeline.editorSettings.frameRate = plan.fps;
            timeline.durationMode = TimelineAsset.DurationMode.FixedLength;
            timeline.fixedDuration = plan.length;

            var clips = tracks.Select(t => t.GetClips().ToArray()).ToArray();
            int number = 0;
            foreach (var row in plan.rows)
            {
                number++;
                if (row.removed)
                {
                    if (!row.IsNew && row.track >= 0 && row.track < tracks.Length && row.index >= 0 && row.index < clips[row.track].Length)
                        timeline.DeleteClip(clips[row.track][row.index]);
                    continue;
                }
                TrackAsset t;
                TimelineClip c;
                if (row.IsNew)
                {
                    var targetCopy = row.target ? FindCopy(row.target) : null;
                    t = CreateTrackForRow(timeline, director, row, targetCopy, out c, directUndo: false);
                }
                else
                {
                    t = tracks[row.track];
                    c = clips[row.track][row.index];
                    if (row.protectedTrack) continue;
                }
                if (row.Changed)
                    ApplyRowToClip(row, t, c, plan, folder, number, preview, temporary);
            }

            LayoutStage.Build(plan, sandbox, director, timeline, directUndo: false);
            EditorUtility.SetDirty(timeline);
            EditorUtility.SetDirty(director);

            if (preview)
            {
                camera = LayoutFrame.FindCamera(sandbox);
                if (!camera) throw new InvalidOperationException("场景没有相机，请添加相机再预览。");
                camera.scene = sandbox;
                camera.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(sandbox);
                image = new RenderTexture(960, 540, 24, RenderTextureFormat.ARGB32) { hideFlags = HideFlags.HideAndDontSave, antiAliasing = 1 };
                camera.targetTexture = image;
                // 关键修复(D4)：在隔离预览沙盒内将 ScreenSpaceOverlay 画布临时挂到预览相机，实现所见即所得（不影响原场景）
                foreach (var cv in sandbox.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<Canvas>(true)))
                {
                    if (cv && cv.renderMode == RenderMode.ScreenSpaceOverlay)
                    {
                        cv.renderMode = RenderMode.ScreenSpaceCamera;
                        cv.worldCamera = camera;
                        cv.planeDistance = Mathf.Clamp(camera.nearClipPlane * 3f, 0.5f, 1.5f);
                    }
                }
                Canvas.ForceUpdateCanvases();
                previewSkins = sandbox.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<SkinnedMeshRenderer>(true)).ToArray();
                director.RebuildGraph();
            }
            else
            {
                if (PrefabUtility.IsPartOfPrefabInstance(director)) PrefabUtility.RecordPrefabInstancePropertyModifications(director);
                AssetDatabase.SaveAssetIfDirty(timeline);
                EditorSceneManager.MarkSceneDirty(sandbox);
                if (!EditorSceneManager.SaveScene(sandbox, sceneFile)) throw new IOException("未保存场景副本。");
                if (plan.layout != null)
                {
                    string recipe = folder + "/Layout.json";
                    File.WriteAllText(recipe, JsonUtility.ToJson(new LayoutRecipe { framing = plan.framing, layout = plan.layout }, true));
                    AssetDatabase.ImportAsset(recipe);
                }
                committed = true;
            }
        }

        static double Rate(double speed)
        {
            if (speed < .001 || speed > 1000) throw new ArgumentException("缩放后的播放速度超出范围，请调整时长。");
            return speed;
        }

        public void Sample(double time)
        {
            if (!camera || !image || !director) throw new InvalidOperationException("请重新生成预览。");
            var previous = RenderTexture.active;
            try
            {
                director.time = Math.Min(Math.Max(time, 0), timeline.duration);
                director.Evaluate();
                foreach (var skin in previewSkins)
                {
                    if (skin && skin.enabled && !skin.forceRenderingOff && skin.gameObject.activeInHierarchy && skin.gameObject.scene == sandbox)
                    {
                        skin.enabled = false;
                        skin.enabled = true;
                    }
                }
                Canvas.ForceUpdateCanvases();
                camera.Render();
            }
            finally { RenderTexture.active = previous; }
        }

        static MethodInfo s_playPreviewClip, s_stopAllPreviewClips;
        static bool s_audioUtilResolved;
        AudioClip _activePreviewClip;
        double _activePreviewClipEnd;

        static void EnsureAudioUtil()
        {
            if (s_audioUtilResolved) return;
            s_audioUtilResolved = true;
            var t = typeof(Editor).Assembly.GetType("UnityEditor.AudioUtil");
            if (t == null) return;
            s_playPreviewClip = t.GetMethod("PlayPreviewClip", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null, new[] { typeof(AudioClip), typeof(int), typeof(bool) }, null);
            s_stopAllPreviewClips = t.GetMethod("StopAllPreviewClips", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null, Type.EmptyTypes, null);
        }

        /// <summary>
        /// 关键修复(D11)：在工作台隔离预览播放时同步驱动活跃音频片段（优先播报人声/音效，再回退 BGM），暂停或退出即停。
        /// </summary>
        public void SyncPreviewAudio(double time, bool playing, bool seeked = false)
        {
            EnsureAudioUtil();
            if (!playing || !timeline || s_playPreviewClip == null)
            {
                StopPreviewAudio();
                return;
            }
            AudioClip chosen = null;
            double chosenStart = 0, chosenEnd = 0;
            double bestPriority = double.MinValue;
            foreach (var tr in timeline.GetOutputTracks().OfType<AudioTrack>())
            {
                if (tr.mutedInHierarchy) continue;
                var boundSrc = director ? director.GetGenericBinding(tr) as AudioSource : null;
                float vol = boundSrc ? boundSrc.volume : 1f;
                foreach (var c in tr.GetClips())
                {
                    if (time < c.start || time >= c.end) continue;
                    var ap = c.asset as AudioPlayableAsset;
                    if (ap == null || !ap.clip) continue;
                    // 人声/短音效优先级高于长 BGM；音量越高越优先
                    double priority = vol * 100.0 - Math.Min(c.duration, 120.0) * 0.5 + c.start * 0.1;
                    if (priority > bestPriority)
                    {
                        bestPriority = priority;
                        chosen = ap.clip;
                        chosenStart = c.start;
                        chosenEnd = c.end;
                    }
                }
            }
            if (!chosen)
            {
                StopPreviewAudio();
                return;
            }
            if (seeked || chosen != _activePreviewClip || time >= _activePreviewClipEnd)
            {
                StopPreviewAudio();
                double offset = Math.Max(0, time - chosenStart);
                int sample = Mathf.Clamp((int)(offset * chosen.frequency), 0, Math.Max(0, chosen.samples - 1));
                try
                {
                    s_playPreviewClip.Invoke(null, new object[] { chosen, sample, false });
                    _activePreviewClip = chosen;
                    _activePreviewClipEnd = chosenEnd;
                }
                catch { }
            }
        }

        public void StopPreviewAudio()
        {
            if (!_activePreviewClip) return;
            _activePreviewClip = null;
            _activePreviewClipEnd = 0;
            EnsureAudioUtil();
            try { s_stopAllPreviewClips?.Invoke(null, null); } catch { }
        }

        public void Dispose()
        {
            try
            {
                StopPreviewAudio();
                if (preview && director) director.Stop();
            }
            finally { Release(); }
        }

        void Release()
        {
            if (image)
            {
                if (camera) camera.targetTexture = null;
                image.Release();
                Object.DestroyImmediate(image);
            }
            try
            {
                if (sandbox.IsValid() && sandbox.isLoaded)
                {
                    if (preview) EditorSceneManager.ClosePreviewScene(sandbox);
                    else if (sandbox.path == sceneFile) EditorSceneManager.CloseScene(sandbox, true);
                }
            }
            finally
            {
                foreach (var clip in temporary) if (clip && !AssetDatabase.Contains(clip)) Object.DestroyImmediate(clip);
                temporary.Clear();
                if (!committed && !string.IsNullOrEmpty(folder) && folder.StartsWith(Base + "/", StringComparison.Ordinal) && AssetDatabase.IsValidFolder(folder))
                    AssetDatabase.DeleteAsset(folder);
                folder = null;
            }
        }
    }
}
