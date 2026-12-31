using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace YZJ
{
    // SessionState survives assembly reloads on both sides of Play Mode.
    [InitializeOnLoad]
    internal static partial class PlayTransformKeeper
    {
        private const string Prefix = "XY.NodeTools.PlayTransforms.";
        [Serializable] private class Entry
        {
            public string source, parent, key, label;
            public Vector3 position, scale;
            public Quaternion rotation;
            public bool withRotation, withScale, pending;
        }
        [Serializable] private class Queue { public List<Entry> entries = new List<Entry>(); }
        private static readonly Queue queue = JsonUtility.FromJson<Queue>(SessionState.GetString(Prefix + "queue", "{}")) ?? new Queue();
        private static readonly Dictionary<string, Transform> targets = new Dictionary<string, Transform>();
        private static Dictionary<string, string> originalIds;

        static PlayTransformKeeper()
        {
            EditorApplication.playModeStateChanged += OnMode;
        }

        private static string PackedId(GlobalObjectId id) =>
            id.assetGUID + "/" + ((id.targetObjectId ^ id.targetPrefabId) & 0x7fffffffffffffffUL);

        // Unity can unpack a scene prefab instance in Play Mode. Its scene file ID
        // then corresponds to the combination of the original object and instance IDs.
        private static void OnMode(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode)
            {
                var nodes = new List<Transform>();
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    if (!scene.isLoaded || string.IsNullOrEmpty(scene.path) || EditorSceneManager.IsPreviewScene(scene)) continue;
                    foreach (var root in scene.GetRootGameObjects())
                        nodes.AddRange(root.GetComponentsInChildren<Transform>(true));
                }
                var ids = new GlobalObjectId[nodes.Count];
                GlobalObjectId.GetGlobalObjectIdsSlow(nodes.ToArray(), ids);
                SessionState.SetString(Prefix + "ids", string.Join("\n", ids.Select(id => id.ToString())));
                SessionState.SetString(Prefix + "session", Guid.NewGuid().ToString("N"));
                originalIds = null;
            }
            if (state == PlayModeStateChange.EnteredEditMode)
            {
                Restore();
                originalIds = null;
                SessionState.EraseString(Prefix + "ids");
            }
        }

        private static string Original(Transform node)
        {
            if (!node) return "";
            if (originalIds == null)
            {
                originalIds = new Dictionary<string, string>();
                foreach (var line in SessionState.GetString(Prefix + "ids", "").Split('\n'))
                {
                    if (!GlobalObjectId.TryParse(line, out var id) || id.targetObjectId == 0) continue;
                    originalIds[line] = line;
                    var packed = PackedId(id);
                    originalIds[packed] = originalIds.ContainsKey(packed) ? "" : line;
                }
            }
            var current = GlobalObjectId.GetGlobalObjectIdSlow(node);
            if (current.targetObjectId == 0) return "";
            if (originalIds.TryGetValue(current.ToString(), out var exact)) return exact;
            return originalIds.TryGetValue(PackedId(current), out var unpacked) ? unpacked : "";
        }

        internal static void Capture(IEnumerable<Transform> nodes, bool rotation, bool scale)
        {
            foreach (var t in nodes)
            {
                if (!t || EditorUtility.IsPersistent(t) || !t.gameObject.scene.IsValid()) continue;
                var id = Original(t);
                var parent = Original(t.parent);
                string key = string.IsNullOrEmpty(id) ? SessionState.GetString(Prefix + "session", "") + "/" + t.GetInstanceID() : id;
                queue.entries.RemoveAll(e => e.key == key);
                queue.entries.Add(new Entry {
                    key = key, source = id, parent = parent, label = SelectionHelper.GetGameObjectPath(t),
                    position = t.localPosition, rotation = t.localRotation, scale = t.localScale,
                    withRotation = rotation, withScale = scale, pending = id == "" || (t.parent && parent == "")
                });
            }
            Save();
        }

        private static void Save() => SessionState.SetString(Prefix + "queue", JsonUtility.ToJson(queue));

        private static void Apply(Entry entry, Transform t)
        {
            Undo.RecordObject(t, "应用运行时点位");
            t.localPosition = entry.position;
            if (entry.withRotation) t.localRotation = entry.rotation;
            if (entry.withScale) t.localScale = entry.scale;
            if (PrefabUtility.IsPartOfPrefabInstance(t)) PrefabUtility.RecordPrefabInstancePropertyModifications(t);
        }

        private static void Restore()
        {
            if (!queue.entries.Any(e => !e.pending)) return;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("应用运行时点位");
            foreach (var e in queue.entries.ToArray())
            {
                if (e.pending) continue;
                var t = GlobalObjectId.TryParse(e.source, out var id) ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as Transform : null;
                if (!t || (t.parent ? GlobalObjectId.GetGlobalObjectIdSlow(t.parent).ToString() : "") != e.parent)
                {
                    e.pending = true;
                    continue;
                }
                Apply(e, t);
                queue.entries.Remove(e);
            }
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(group);
            Save();
        }

        internal static void Draw(UnityEngine.Object[] inspected)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("保留运行时点位", EditorStyles.boldLabel);
            if (EditorApplication.isPlaying)
            {
                bool rot = GUILayout.Toggle(SessionState.GetBool(Prefix + "rotation", false), "同时保留旋转");
                bool scale = GUILayout.Toggle(SessionState.GetBool(Prefix + "scale", false), "同时保留缩放");
                SessionState.SetBool(Prefix + "rotation", rot);
                SessionState.SetBool(Prefix + "scale", scale);
                var nodes = inspected.OfType<Transform>().Where(t => t && !EditorUtility.IsPersistent(t) && t.gameObject.scene.IsValid()).ToArray();
                using (new EditorGUI.DisabledScope(nodes.Length == 0))
                    if (GUILayout.Button($"保留所选本地位置（{nodes.Length}）")) Capture(nodes, rot, scale);
                EditorGUILayout.LabelField($"已记录 {queue.entries.Count} 个点位");
                return;
            }
            if (queue.entries.Count == 0)
                EditorGUILayout.LabelField("运行时可多选并分批记录，停止后应用到原场景对象。", EditorStyles.wordWrappedMiniLabel);
            if (queue.entries.Count > 0)
                EditorGUILayout.HelpBox("请选择场景或 Prefab 编辑模式中的目标。位置按目标父节点的本地坐标应用。", MessageType.Info);
            foreach (var e in queue.entries.ToArray())
            {
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.LabelField("待应用：" + e.label, EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField("本地位置 " + e.position.ToString("G6"));
                targets.TryGetValue(e.key, out var target);
                target = (Transform)EditorGUILayout.ObjectField("编辑目标", target, typeof(Transform), true);
                targets[e.key] = target;
                using (new EditorGUI.DisabledScope(!target || EditorUtility.IsPersistent(target)))
                    if (GUILayout.Button("应用到指定目标")) ApplyPending(e, target);
                if (GUILayout.Button("丢弃此记录")) Remove(e);
                EditorGUILayout.EndVertical();
            }
        }

        private static void ApplyPending(Entry e, Transform target)
        {
            Apply(e, target);
            Remove(e);
        }

        private static void Remove(Entry e)
        {
            targets.Remove(e.key);
            queue.entries.Remove(e);
            Save();
        }
    }
}
