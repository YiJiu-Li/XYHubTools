using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Framework.XYEditor.ArtWorkbench
{
    public struct NpcFrameMeasurement
    {
        public Bounds bounds;
        public Vector3 center => bounds.center;
        public float worldHeight => bounds.size.y;
        public float minY => bounds.min.y;
        public float distance, screenHeightRatio, horizontalNormalized, verticalNormalized;
    }

    /// <summary>Frame the world renderer envelope rather than the transform pivot or a flat plane.</summary>
    public static class NpcCameraFramingService
    {
        const float ReferenceAspect = 16f / 9f;
        static void Validate(Camera cam, GameObject npc)
        {
            if (!cam || !npc || !cam.gameObject.scene.IsValid() || !npc.scene.IsValid() || npc.scene != cam.gameObject.scene)
                throw new InvalidOperationException("请选择同一已加载场景中的相机和角色实例。");
            if (cam.transform.IsChildOf(npc.transform))
                throw new InvalidOperationException("相机不能位于待标定角色层级内。");
        }

        static Bounds Envelope(GameObject npc)
        {
            Bounds b = default;
            bool first = true;
            foreach (var r in npc.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled || r is ParticleSystemRenderer) continue;
                if (first) { b = r.bounds; first = false; } else b.Encapsulate(r.bounds);
            }
            if (first || !(b.size.y > 0.00001f))
                throw new InvalidOperationException("角色没有启用且有高度的非粒子 Renderer。");
            return b;
        }

        static NpcFrameMeasurement Project(Camera cam, Bounds b)
        {
            Vector3 e = b.extents, c = b.center;
            float l = float.PositiveInfinity, r = float.NegativeInfinity, lo = l, hi = r;
            for (int i = 0; i < 8; ++i)
            {
                Vector3 w = c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y,
                                             (i & 4) == 0 ? -e.z : e.z);
                Vector3 uv = cam.WorldToViewportPoint(w);
                if (!(uv.z >= cam.nearClipPlane)) return new NpcFrameMeasurement { bounds = b, screenHeightRatio = float.PositiveInfinity };
                l = Mathf.Min(l, uv.x); r = Mathf.Max(r, uv.x);
                lo = Mathf.Min(lo, uv.y); hi = Mathf.Max(hi, uv.y);
            }
            return new NpcFrameMeasurement { bounds = b, distance = cam.WorldToViewportPoint(c).z,
                screenHeightRatio = hi - lo, horizontalNormalized = (l + r - 1f) * cam.aspect / ReferenceAspect,
                verticalNormalized = lo + hi - 1f };
        }

        public static NpcFrameMeasurement MeasureNpc(Camera cam, GameObject npc)
        {
            Validate(cam, npc);
            var result = Project(cam, Envelope(npc));
            if (float.IsInfinity(result.screenHeightRatio)) throw new InvalidOperationException("角色包围盒位于相机之后或穿过近裁面。");
            return result;
        }

        // Offsets are expressed in the centered 16:9 frame (-1..1). Grounding takes precedence
        // over vertical offset. Pose parameters are solved in memory; do not dirty the scene for every trial.
        public static NpcFrameMeasurement ApplyFraming(Camera cam, GameObject npc, float distance, float horizontalOffset,
            float verticalOffset, float targetScreenHeightRatio, bool adjustScaleInsteadOfDistance, bool groundToZero, bool faceCamera)
        {
            Validate(cam, npc);
            if (!(distance > cam.nearClipPlane) || float.IsInfinity(distance) || !(targetScreenHeightRatio > 0f && targetScreenHeightRatio <= 1f) ||
                !(Mathf.Abs(horizontalOffset) <= 1f && Mathf.Abs(verticalOffset) <= 1f))
                throw new ArgumentException("距离须大于近裁面；占屏应在 0–100%，偏移应在 -1 至 1。");
            if (cam.orthographic && !adjustScaleInsteadOfDistance)
                throw new InvalidOperationException("正交相机中距离不影响占屏，请选择调整缩放。");
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            const string label = "标定角色相机占屏";
            Undo.SetCurrentGroupName(label);
            var t = npc.transform;
            Undo.RegisterCompleteObjectUndo(t, label);
            try
            {
                Vector3 Center(float depth, float halfHeight)
                {
                    var p = cam.ViewportToWorldPoint(new Vector3(.5f + .5f * horizontalOffset * ReferenceAspect / cam.aspect,
                        .5f + .5f * verticalOffset, depth));
                    if (groundToZero) p.y = halfHeight;
                    return p;
                }
                if (faceCamera)
                {
                    var towards = cam.transform.position - Center(distance, 0);
                    towards.y = 0;
                    if (towards.sqrMagnitude > 1e-8f) t.rotation = Quaternion.LookRotation(towards, Vector3.up);
                }
                for (int pass = 0; pass < (faceCamera ? 3 : 1); pass++)
                {
                    Bounds original = Envelope(npc);
                    Vector3 scaleNow = t.localScale;
                    float Ratio(float x)
                    {
                        float s = adjustScaleInsteadOfDistance ? x : 1f;
                        float d = adjustScaleInsteadOfDistance ? distance : x;
                        return Project(cam, new Bounds(Center(d, original.extents.y * s), original.size * s)).screenHeightRatio;
                    }
                    float lo = adjustScaleInsteadOfDistance ? 0f : cam.nearClipPlane;
                    float hi = adjustScaleInsteadOfDistance ? 1f : Mathf.Max(1f, distance);
                    bool Below(float v) => adjustScaleInsteadOfDistance ? v < targetScreenHeightRatio : v > targetScreenHeightRatio;
                    if (!Below(Ratio(lo))) throw new InvalidOperationException("固定机位与接地条件无法达到目标，请调整机位或取消接地。");
                    for (int n = 0; n < 28 && Below(Ratio(hi)); n++) hi *= 2f;
                    if (Below(Ratio(hi))) throw new InvalidOperationException("当前构图条件无法达到目标占屏。");
                    for (int n = 0; n < 40; n++)
                    {
                        float mid = (hi + lo) * .5f;
                        if (Below(Ratio(mid))) lo = mid; else hi = mid;
                    }
                    float solved = (hi + lo) * .5f;
                    if (adjustScaleInsteadOfDistance) t.localScale = scaleNow * solved;
                    var actual = Envelope(npc);
                    t.position += Center(adjustScaleInsteadOfDistance ? distance : solved, actual.extents.y) - actual.center;
                    if (faceCamera)
                    {
                        var toCam = cam.transform.position - t.position; toCam.y = 0;
                        if (toCam.sqrMagnitude < 1e-8f) break;
                        var q = Quaternion.LookRotation(toCam, Vector3.up);
                        if (Quaternion.Angle(q, t.rotation) < .02f) break;
                        t.rotation = q;
                    }
                }
                var result = MeasureNpc(cam, npc);
                if (Mathf.Abs(result.screenHeightRatio - targetScreenHeightRatio) > .005f)
                    throw new InvalidOperationException("当前包围盒受外部驱动，标定未收敛；未保留改动。");
                PrefabUtility.RecordPrefabInstancePropertyModifications(t);
                Undo.CollapseUndoOperations(group);
                EditorSceneManager.MarkSceneDirty(npc.scene);
                SceneView.RepaintAll();
                NativeTimelineCopilotService.RefreshNativeTimeline();
                return result;
            }
            catch { Undo.RevertAllDownToGroup(group); throw; }
        }

        [Serializable] sealed class Bookmark
        {
            public Vector3 camPosition, npcPosition, npcScale;
            public Quaternion camRotation, npcRotation;
            public float fov, orthoSize;
            public bool ortho;
        }

        static string BookmarkKey(Camera c, GameObject npc)
        {
            string Key(UnityEngine.Object o) {
                var id = GlobalObjectId.GetGlobalObjectIdSlow(o);
                return id.targetObjectId == 0 ? "session:" + o.GetInstanceID() : id.ToString();
            }
            return "XYArtWorkbench.FrameV2." + Hash128.Compute(Application.dataPath + "|" + Key(c) + "|" + Key(npc));
        }
        public static void SaveBookmark(Camera c, GameObject npc)
        {
            Validate(c, npc);
            var t = npc.transform;
            var b = new Bookmark { camPosition = c.transform.position, camRotation = c.transform.rotation,
                npcPosition = t.position, npcRotation = t.rotation, npcScale = t.localScale,
                fov = c.fieldOfView, orthoSize = c.orthographicSize, ortho = c.orthographic };
            EditorPrefs.SetString(BookmarkKey(c, npc), JsonUtility.ToJson(b));
        }
        public static bool HasBookmark(Camera c, GameObject npc) => c && npc && EditorPrefs.HasKey(BookmarkKey(c, npc));
        public static void RestoreBookmark(Camera c, GameObject npc)
        {
            Validate(c, npc);
            if (!HasBookmark(c, npc)) throw new InvalidOperationException("此相机和角色尚无本机书签。");
            var b = JsonUtility.FromJson<Bookmark>(EditorPrefs.GetString(BookmarkKey(c, npc)));
            Undo.IncrementCurrentGroup(); int group = Undo.GetCurrentGroup(); const string name = "恢复本机机位书签";
            Undo.SetCurrentGroupName(name);
            var t = npc.transform;
            Undo.RecordObjects(new UnityEngine.Object[] { c, c.transform, t }, name);
            c.transform.SetPositionAndRotation(b.camPosition, b.camRotation);
            c.orthographic = b.ortho; c.fieldOfView = b.fov; c.orthographicSize = b.orthoSize;
            t.SetPositionAndRotation(b.npcPosition, b.npcRotation); t.localScale = b.npcScale;
            foreach (var o in new UnityEngine.Object[] { c, c.transform, t }) PrefabUtility.RecordPrefabInstancePropertyModifications(o);
            Undo.CollapseUndoOperations(group); EditorSceneManager.MarkSceneDirty(npc.scene); SceneView.RepaintAll();
            NativeTimelineCopilotService.RefreshNativeTimeline();
        }
    }
}
