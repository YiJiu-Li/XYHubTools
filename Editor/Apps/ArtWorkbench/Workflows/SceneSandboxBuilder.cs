using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using UnityEngine.Timeline;

namespace Framework.XYEditor.ArtWorkbench
{
    /// <summary>
    /// 通用美术沙盒场景创建器（不含任何硬编码业务 Demo），用于在空白工程快速体验搭景、材质、UI 与 Timeline。
    /// </summary>
    public static class SceneSandboxBuilder
    {
        public const string RootFolder = "Assets/XYArtWorkbench";
        public const string PracticeRoot = RootFolder + "/Practice";

        public static void EnsureFolder(string assetFolder)
        {
            var parts = assetFolder.Split('/');
            string cur = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = cur + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(cur, parts[i]);
                cur = next;
            }
        }

        public static PlayableDirector CreatePracticeScene()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                AnimationMode.InAnimationMode() || PrefabStageUtility.GetCurrentPrefabStage() != null)
                throw new InvalidOperationException("请先退出播放、预制体编辑或 Timeline 预览，并等待编译完成。");

            var previous = SceneManager.GetActiveScene();
            if (previous.IsValid() && previous.isDirty && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return null;

            string folder = null;
            Scene scene = default;
            try
            {
                scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                if (!scene.IsValid() || !scene.isLoaded)
                    throw new InvalidOperationException("无法创建独立练习场景。");

                EnsureFolder(PracticeRoot);
                string folderId = AssetDatabase.CreateFolder(PracticeRoot, "Studio_8s_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                folder = AssetDatabase.GUIDToAssetPath(folderId);

                var rig = new GameObject("主镜头轨").AddComponent<Animator>();
                rig.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                var camGo = new GameObject("Main Camera");
                var cam = camGo.AddComponent<Camera>();
                cam.tag = "MainCamera";
                camGo.AddComponent<AudioListener>();
                cam.transform.SetParent(rig.transform, false);
                cam.transform.position = new Vector3(0, 1.2f, -6f);
                cam.transform.LookAt(Vector3.zero);
                cam.clearFlags = CameraClearFlags.SolidColor;
                ColorUtility.TryParseHtmlString("#1D2C38", out var bg);
                cam.backgroundColor = bg;
                cam.fieldOfView = 36f;

                var light = new GameObject("Directional Light").AddComponent<Light>();
                light.type = LightType.Directional;
                light.transform.rotation = Quaternion.Euler(48, -32, 0);
                ColorUtility.TryParseHtmlString("#FFEAD4", out var lc);
                light.color = lc;
                light.intensity = 1.15f;

                var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
                var plinth = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                plinth.name = "展示台";
                plinth.transform.position = new Vector3(0, -.68f, 0);
                plinth.transform.localScale = new Vector3(3.25f, .08f, 3.25f);
                if (pipeline && pipeline.defaultMaterial && EditorUtility.IsPersistent(pipeline.defaultMaterial))
                    plinth.GetComponent<Renderer>().sharedMaterial = pipeline.defaultMaterial;
                UnityEngine.Object.DestroyImmediate(plinth.GetComponent<Collider>());

                var hero = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                hero.name = "主体占位球";
                hero.transform.position = new Vector3(0, .15f, 0);
                hero.transform.localScale = Vector3.one * .9f;
                if (pipeline && pipeline.defaultMaterial && EditorUtility.IsPersistent(pipeline.defaultMaterial))
                    hero.GetComponent<Renderer>().sharedMaterial = pipeline.defaultMaterial;
                UnityEngine.Object.DestroyImmediate(hero.GetComponent<Collider>());

                var director = new GameObject("主时间轴").AddComponent<PlayableDirector>();
                var motion = new MotionSpec();
                motion.Capture(cam.transform, false);
                motion.Capture(cam.transform, true);
                motion.toPosition = motion.fromPosition * .82f;
                var anim = motion.Build(cam.name, 8, 30);
                anim.name = "CameraPush";
                AssetDatabase.CreateAsset(anim, folder + "/CameraPush.anim");

                var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
                timeline.name = "Studio_8s";
                AssetDatabase.CreateAsset(timeline, folder + "/Studio_8s.playable");
                timeline.editorSettings.frameRate = 30;
                timeline.durationMode = TimelineAsset.DurationMode.FixedLength;
                timeline.fixedDuration = 8;

                var track = timeline.CreateTrack<AnimationTrack>(null, "镜头推进");
                track.trackOffset = TrackOffset.ApplyTransformOffsets;
                var shot = track.CreateClip(anim);
                shot.displayName = "缓慢推近";
                shot.start = 0;
                shot.duration = 8;
                var playable = (AnimationPlayableAsset)shot.asset;
                playable.removeStartOffset = false;
                playable.loop = AnimationPlayableAsset.LoopMode.Off;

                director.playableAsset = timeline;
                director.SetGenericBinding(track, rig);
                director.extrapolationMode = DirectorWrapMode.Hold;

                EditorUtility.SetDirty(playable);
                EditorUtility.SetDirty(track);
                EditorUtility.SetDirty(timeline);
                AssetDatabase.SaveAssetIfDirty(timeline);
                EditorSceneManager.MarkSceneDirty(scene);
                if (!EditorSceneManager.SaveScene(scene, folder + "/Studio_8s.unity"))
                    throw new IOException("练习场景保存失败，请检查目录写入权限。");
                return director;
            }
            catch
            {
                if (!string.IsNullOrEmpty(folder) && AssetDatabase.IsValidFolder(folder))
                    AssetDatabase.DeleteAsset(folder);
                throw;
            }
        }
    }
}
