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
    [Serializable]
    public class LayoutFrame
    {
        public Vector3 origin;
        public Quaternion orientation;
        public float distance, height;
        public bool ortho;
        public const float Aspect = 16f / 9f;

        public static Camera FindCamera(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded) return null;
            return scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<Camera>(true))
                .OrderByDescending(c => c.isActiveAndEnabled).ThenByDescending(c => c.CompareTag("MainCamera"))
                .ThenByDescending(c => c.depth).FirstOrDefault();
        }

        public static LayoutFrame Capture(Camera cam, Transform focus)
        {
            if (!cam) throw new InvalidOperationException("请先在场景中添加相机。");
            float distance = cam.transform.InverseTransformDirection((focus ? focus.position : Vector3.zero) - cam.transform.position).z;
            if (distance <= cam.nearClipPlane * 1.6f || distance * 1.6f >= cam.farClipPlane)
            {
                if (focus) throw new InvalidOperationException("构图参考点超出相机范围，请选择镜头前方的物体。");
                distance = Mathf.Clamp(5f, cam.nearClipPlane * 2f, cam.farClipPlane * .5f);
            }
            var frame = new LayoutFrame
            {
                origin = cam.transform.position,
                orientation = cam.transform.rotation,
                distance = distance,
                ortho = cam.orthographic,
                height = cam.orthographic ? 2 * cam.orthographicSize : 2 * distance * Mathf.Tan(cam.fieldOfView * Mathf.Deg2Rad * .5f)
            };
            frame.Check();
            return frame;
        }

        public void Check()
        {
            if (!(height > .0001f && height < 100000f && distance > 0 && distance < 1000000f))
                throw new InvalidOperationException("请重新选取有效的构图参考点。");
        }

        public float Span(float depth) => height * (ortho ? 1 : depth);

        public Vector3 Point(Placement p)
        {
            float h = Span(p.depth);
            return origin + orientation * new Vector3((p.x - .5f) * h * Aspect, (p.y - .5f) * h, distance * p.depth);
        }

        public bool Drag(Camera cam, Placement p, float x, float y)
        {
            var ray = cam.ViewportPointToRay(new Vector3(x, y, 0));
            var plane = new Plane(orientation * Vector3.forward, Point(p));
            if (!plane.Raycast(ray, out float t)) return false;
            Vector3 q = Quaternion.Inverse(orientation) * (ray.GetPoint(t) - origin);
            p.x = Mathf.Clamp(.5f + q.x / (Span(p.depth) * Aspect), .02f, .98f);
            p.y = Mathf.Clamp(.5f + q.y / Span(p.depth), .02f, .98f);
            return true;
        }
    }

    internal static class LayoutStage
    {
        public static List<GameObject> Build(TimelineBoard board, Scene scene, PlayableDirector director, TimelineAsset tl, bool directUndo = false)
        {
            var created = new List<GameObject>();
            var plan = board.layout;
            if (plan == null) return created;
            if (!scene.IsValid() || (!directUndo && scene.handle == board.sceneHandle))
                throw new InvalidOperationException("目标场景不可用。");
            var lookup = new Dictionary<string, GameObject>();
            foreach (var p in plan.placements)
                if (!lookup.ContainsKey(p.item.guid)) lookup.Add(p.item.guid, p.item.LoadChecked(plan.folderGuid));

            Transform parentContainer = null;
            if (directUndo)
            {
                var containerGo = new GameObject("XY_AI_Layout_" + DateTime.Now.ToString("HHmmss"));
                SceneManager.MoveGameObjectToScene(containerGo, scene);
                Undo.RegisterCreatedObjectUndo(containerGo, "AI 场景布景");
                parentContainer = containerGo.transform;
            }

            int index = 0;
            foreach (var p in plan.placements)
            {
                index++;
                var source = lookup[p.item.guid];
                var go = PrefabUtility.InstantiatePrefab(source, scene) as GameObject;
                if (!go || go.scene != scene || EditorUtility.IsPersistent(go))
                    throw new InvalidOperationException("无法实例化 " + p.item.name);
                if (directUndo) Undo.RegisterCreatedObjectUndo(go, "AI 摆放素材");
                if (parentContainer) go.transform.SetParent(parentContainer, true);
                go.name = "Layout " + index.ToString("D2") + " - " + p.item.name;
                go.SetActive(false);
                foreach (var animator in go.GetComponentsInChildren<Animator>(true))
                {
                    animator.enabled = false;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
                }

                var frame = board.framing;
                float span = frame.Span(p.depth);
                var tr = go.transform;
                tr.rotation = Quaternion.AngleAxis(p.yaw, Vector3.up) * source.transform.localRotation;
                tr.position = frame.Point(p);

                var ps = go.GetComponentsInChildren<ParticleSystem>(true);
                if (p.item.fx)
                {
                    float baseSize = 1;
                    foreach (var system in ps)
                    {
                        var r = system.GetComponent<ParticleSystemRenderer>();
                        bool visible = r && r.enabled;
                        for (var node = system.transform; node && node != tr; node = node.parent)
                            if (!node.gameObject.activeSelf) { visible = false; break; }
                        if (visible) baseSize = Mathf.Max(baseSize, system.main.startSize.constantMax);
                    }
                    bool smoke = ps.Any(system => system.main.simulationSpace == ParticleSystemSimulationSpace.World)
                        && ps.All(system => !system.main.loop) && (p.item.name.IndexOf("smoke", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        p.item.name.IndexOf("mist", StringComparison.OrdinalIgnoreCase) >= 0 || p.item.name.Contains("雾"));
                    float preferred = smoke ? .34f : .18f;
                    float unit = Math.Max(.0001f, MaxAxis(source.transform.localScale));
                    tr.localScale = source.transform.localScale * (span * preferred * p.size / (unit * baseSize));
                    foreach (var system in ps)
                    {
                        var m = system.main;
                        m.scalingMode = ParticleSystemScalingMode.Hierarchy;
                        m.stopAction = ParticleSystemStopAction.None;
                        if (!m.loop && m.duration > .01f) m.loop = true;
                        if (smoke || p.opacity < 1f) m.startColor = StartColor(m.startColor, p.opacity, smoke);
                        PrefabUtility.RecordPrefabInstancePropertyModifications(system);
                    }
                }
                else
                {
                    float desired = .20f * span * p.size;
                    tr.localScale = source.transform.localScale * (desired / Math.Max(.00001f, p.item.span));
                }

                go.SetActive(true);
                if (!p.item.fx)
                {
                    var visible = go.GetComponentsInChildren<Renderer>().Where(r => r.enabled && !(r is ParticleSystemRenderer)).ToArray();
                    if (visible.Length > 0)
                    {
                        var bounds = visible[0].bounds;
                        foreach (var r in visible.Skip(1)) bounds.Encapsulate(r.bounds);
                        if (MaxAxis(bounds.size) > 0) tr.position += frame.Point(p) - bounds.center;
                    }
                }

                if (!Finite(tr.position) || !Finite(tr.localScale))
                    throw new InvalidOperationException("摆放参数超出范围。");
                PrefabUtility.RecordPrefabInstancePropertyModifications(tr);
                PrefabUtility.RecordPrefabInstancePropertyModifications(go);
                created.Add(go);

                if (ps.Length > 0 && tl && director)
                {
                    var track = tl.CreateTrack<ControlTrack>(null, go.name);
                    var clip = track.CreateDefaultClip();
                    clip.start = 0;
                    clip.duration = board.length + .00001;
                    clip.displayName = p.item.name;
                    var fx = (ControlPlayableAsset)clip.asset;
                    fx.sourceGameObject = new ExposedReference<GameObject> { exposedName = new PropertyName("XYStudioFX_" + Guid.NewGuid().ToString("N")) };
                    director.SetReferenceValue(fx.sourceGameObject.exposedName, go);
                    fx.active = true;
                    fx.updateParticle = true;
                    fx.updateDirector = false;
                    fx.updateITimeControl = false;
                    fx.searchHierarchy = true;
                    fx.particleRandomSeed = (uint)(2701 + index);
                    EditorUtility.SetDirty(fx);
                    EditorUtility.SetDirty(track);
                }
            }
            return created;
        }

        /// <summary>手动直接实例化单个素材到活动场景前方（支持自动激活、防重叠错位、接地与面向相机，带 Unity Undo）。</summary>
        public static GameObject PlaceSingleDirect(ArtItem item, string folderGuid, bool groundToZero = true, bool faceCamera = true)
        {
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded) throw new InvalidOperationException("当前无活动场景。");
            var cam = LayoutFrame.FindCamera(scene);
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(item.guid));
            if (!asset) throw new InvalidOperationException("无法加载素材: " + item.name);
            var go = PrefabUtility.InstantiatePrefab(asset, scene) as GameObject;
            if (!go) throw new InvalidOperationException("实例化失败: " + item.name);
            Undo.RegisterCreatedObjectUndo(go, "放置素材 " + item.name);
            if (!go.activeSelf) go.SetActive(true);
            if (item.category == ArtAssetCategory.Ui)
            {
                var canvas = UiBuilderService.EnsureCanvas(scene);
                go.transform.SetParent(canvas.transform, false);
            }
            else
            {
                Vector3 basePos = Vector3.zero;
                Vector3 rightAxis = Vector3.right;
                if (cam)
                {
                    Vector3 flatForward = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
                    if (flatForward.sqrMagnitude < 0.001f) flatForward = Vector3.forward;
                    flatForward.Normalize();
                    rightAxis = Vector3.Cross(Vector3.up, flatForward).normalized;
                    basePos = cam.transform.position + flatForward * 3.5f;
                    if (groundToZero) basePos.y = 0f;
                }
                // 防重叠错位：若目标点已有根物体，按 0, -1, +1, -2, +2... 横向错开
                var existing = scene.GetRootGameObjects().Where(r => r && r != go && !r.GetComponent<Camera>() && !r.GetComponent<Light>() && !r.GetComponent<Canvas>()).ToArray();
                float step = Mathf.Clamp(item.span > 0.1f ? item.span * 0.9f : 1.15f, 0.9f, 2.5f);
                Vector3 chosen = basePos;
                for (int attempt = 0; attempt < 15; attempt++)
                {
                    int ring = (attempt + 1) / 2;
                    int sign = (attempt % 2 == 1) ? -1 : 1;
                    Vector3 candidate = attempt == 0 ? basePos : basePos + rightAxis * (ring * sign * step);
                    bool occupied = existing.Any(e => Vector3.Distance(
                        new Vector3(e.transform.position.x, 0f, e.transform.position.z),
                        new Vector3(candidate.x, 0f, candidate.z)) < 0.45f);
                    if (!occupied) { chosen = candidate; break; }
                }
                go.transform.position = chosen;
                if (faceCamera && cam && !item.fx)
                {
                    Vector3 lookDir = cam.transform.position - go.transform.position;
                    lookDir.y = 0f;
                    if (lookDir.sqrMagnitude > 0.001f)
                        go.transform.rotation = Quaternion.LookRotation(lookDir.normalized, Vector3.up);
                }
                if (groundToZero) GroundToY(go, 0f);
            }
            Selection.activeGameObject = go;
            EditorGUIUtility.PingObject(go);
            return go;
        }

        public static void GroundToY(GameObject go, float targetY = 0f)
        {
            if (!go) return;
            var rends = go.GetComponentsInChildren<Renderer>(false).Where(r => r.enabled && !(r is ParticleSystemRenderer)).ToArray();
            if (rends.Length == 0)
            {
                var p = go.transform.position;
                p.y = targetY;
                go.transform.position = p;
                return;
            }
            var bounds = rends[0].bounds;
            for (int i = 1; i < rends.Length; i++) bounds.Encapsulate(rends[i].bounds);
            if (!float.IsNaN(bounds.min.y) && !float.IsInfinity(bounds.min.y))
            {
                var p = go.transform.position;
                p.y += targetY - bounds.min.y;
                go.transform.position = p;
            }
        }

        static ParticleSystem.MinMaxGradient StartColor(ParticleSystem.MinMaxGradient start, float opacity, bool smoke)
        {
            var multiplier = new Color(1f, 1f, 1f, opacity);
            switch (start.mode)
            {
                case ParticleSystemGradientMode.Color:
                    if (smoke) multiplier *= new Color(.52f, .8f, 1f, .16f);
                    start.color *= multiplier;
                    break;
                case ParticleSystemGradientMode.TwoColors:
                    start.colorMin *= multiplier;
                    start.colorMax *= multiplier;
                    break;
                case ParticleSystemGradientMode.TwoGradients:
                    start.gradientMin = WithOpacity(start.gradientMin, opacity);
                    start.gradientMax = WithOpacity(start.gradientMax, opacity);
                    break;
                case ParticleSystemGradientMode.Gradient:
                case ParticleSystemGradientMode.RandomColor:
                    start.gradient = WithOpacity(start.gradient, opacity);
                    break;
            }
            return start;
        }

        static Gradient WithOpacity(Gradient source, float opacity)
        {
            if (source == null || opacity == 1f) return source;
            var alpha = source.alphaKeys;
            for (int i = 0; i < alpha.Length; i++) alpha[i].alpha *= opacity;
            var copy = new Gradient { mode = source.mode, colorSpace = source.colorSpace };
            copy.SetKeys(source.colorKeys, alpha);
            return copy;
        }

        static float MaxAxis(Vector3 v) => Mathf.Max(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
        static bool Finite(Vector3 v) => MaxAxis(v) < 1e7f && !float.IsNaN(v.sqrMagnitude);
    }
}
