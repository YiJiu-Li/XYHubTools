// ═══════════════════════════════════════════════════════════════
//  SceneService — 场景层级 + Play Mode 控制
// ═══════════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Framework.XYEditor.Bridge
{
    internal static class SceneService
    {
        [Serializable]
        internal class GameObjectInfo
        {
            public string name;
            public int instanceId;
            public bool activeInHierarchy;
            public string tag;
            public int layer;
            public string[] components;
            public GameObjectInfo[] children;
        }

        [Serializable]
        internal class SceneGraphResult
        {
            public string sceneName;
            public string scenePath;
            public int rootCount;
            public int totalCount;
            /// <summary>对象数超过上限被截断。</summary>
            public bool truncated;
            public GameObjectInfo[] roots;
        }

        /// <summary>单次场景图最多输出的对象数（与 AuditService.DefaultMaxObjects 一致）。</summary>
        private const int MaxGraphObjects = 2000;

        /// <summary>获取场景层级结构（指定深度，0=无限；对象总数有上限，超出置 truncated）</summary>
        internal static string GetGraph(int maxDepth)
        {
            var scene = EditorSceneManager.GetActiveScene();
            var roots = scene.GetRootGameObjects();
            var result = new SceneGraphResult
            {
                sceneName = scene.name,
                scenePath = scene.path ?? "",
                rootCount = roots.Length,
            };

            var list = new List<GameObjectInfo>(roots.Length);
            int counter = 0;
            bool truncated = false;
            foreach (var go in roots)
            {
                var info = BuildGameObjectInfo(
                    go,
                    maxDepth > 0 ? maxDepth : int.MaxValue,
                    ref counter,
                    ref truncated
                );
                if (info != null)
                    list.Add(info);
            }
            result.roots = list.ToArray();
            result.totalCount = counter;
            result.truncated = truncated;
            return JsonUtility.ToJson(result);
        }

        private static GameObjectInfo BuildGameObjectInfo(
            GameObject go,
            int remainingDepth,
            ref int counter,
            ref bool truncated
        )
        {
            if (go == null)
                return null;
            if (counter >= MaxGraphObjects)
            {
                truncated = true;
                return null;
            }
            counter++;

            var components = go.GetComponents<Component>();
            var compNames = new List<string>(components.Length);
            foreach (var c in components)
            {
                if (c != null)
                    compNames.Add(c.GetType().Name);
            }

            var info = new GameObjectInfo
            {
                name = go.name,
                instanceId = go.GetInstanceID(),
                activeInHierarchy = go.activeInHierarchy,
                // 场景里引用了未注册的 tag 时 go.tag 会抛 UnityException，单对象容错
                tag = SafeTag(go),
                layer = go.layer,
                components = compNames.ToArray(),
            };

            if (remainingDepth > 1 && go.transform.childCount > 0)
            {
                var children = new List<GameObjectInfo>(go.transform.childCount);
                for (int i = 0; i < go.transform.childCount; i++)
                {
                    var child = BuildGameObjectInfo(
                        go.transform.GetChild(i).gameObject,
                        remainingDepth - 1,
                        ref counter,
                        ref truncated
                    );
                    if (child != null)
                        children.Add(child);
                }
                info.children = children.ToArray();
            }

            return info;
        }

        private static string SafeTag(GameObject go)
        {
            try
            {
                return go.tag;
            }
            catch
            {
                return "";
            }
        }

        [Serializable]
        private class GraphFilterRequest
        {
            public int depth;
            public string rootPath;
            public string nameFilter;
            public string componentFilter;
            public bool activeOnly;
            public int maxObjects = 500;
        }

        [Serializable]
        internal class FlatMatchNode
        {
            public string path;
            public int instanceId;
            public bool active;
            public string[] components;
        }

        [Serializable]
        internal class FilteredSceneGraphResult
        {
            public string sceneName;
            public string scenePath;
            public string rootPath;
            public int matchedCount;
            public bool truncated;
            public FlatMatchNode[] matches;
        }

        internal static string GetGraphFiltered(string rawInput)
        {
            string trimmed = (rawInput ?? "").Trim();
            int plainDepth = 0;
            if (string.IsNullOrEmpty(trimmed) || int.TryParse(trimmed, out plainDepth))
                return GetGraph(plainDepth);

            GraphFilterRequest req = null;
            try { req = JsonUtility.FromJson<GraphFilterRequest>(trimmed); }
            catch { req = null; }
            if (req == null)
                return GetGraph(0);

            bool hasFilter = !string.IsNullOrWhiteSpace(req.nameFilter)
                || !string.IsNullOrWhiteSpace(req.componentFilter)
                || req.activeOnly;

            var scene = EditorSceneManager.GetActiveScene();
            var roots = scene.GetRootGameObjects();

            Transform startNode = null;
            if (!string.IsNullOrWhiteSpace(req.rootPath))
            {
                string rp = req.rootPath.Trim().Trim('/');
                foreach (var r in roots)
                {
                    if (r == null) continue;
                    if (r.name == rp) { startNode = r.transform; break; }
                    if (rp.StartsWith(r.name + "/", StringComparison.Ordinal))
                    {
                        startNode = r.transform.Find(rp.Substring(r.name.Length + 1));
                        if (startNode != null) break;
                    }
                }
                if (startNode == null)
                    return "{\"error\":\"rootPath not found: " + JsonEscape.String(req.rootPath) + "\"}";
            }

            if (!hasFilter)
            {
                int maxDepth = req.depth > 0 ? req.depth : int.MaxValue;
                int counter = 0;
                bool truncated = false;
                var list = new List<GameObjectInfo>();
                if (startNode != null)
                {
                    var info = BuildGameObjectInfo(startNode.gameObject, maxDepth, ref counter, ref truncated);
                    if (info != null) list.Add(info);
                }
                else
                {
                    foreach (var go in roots)
                    {
                        var info = BuildGameObjectInfo(go, maxDepth, ref counter, ref truncated);
                        if (info != null) list.Add(info);
                    }
                }
                var res = new SceneGraphResult
                {
                    sceneName = scene.name,
                    scenePath = scene.path ?? "",
                    rootCount = roots.Length,
                    totalCount = counter,
                    truncated = truncated,
                    roots = list.ToArray(),
                };
                return JsonUtility.ToJson(res);
            }

            int maxMatches = req.maxObjects > 0 ? Math.Min(req.maxObjects, MaxGraphObjects) : 500;
            string nameSub = string.IsNullOrWhiteSpace(req.nameFilter) ? null : req.nameFilter.Trim();
            string compSub = string.IsNullOrWhiteSpace(req.componentFilter) ? null : req.componentFilter.Trim();
            var matches = new List<FlatMatchNode>();
            bool matchTruncated = false;

            IEnumerable<Transform> startRoots = startNode != null
                ? new[] { startNode }
                : Array.ConvertAll(roots, g => g != null ? g.transform : null);

            foreach (var sr in startRoots)
            {
                if (sr == null) continue;
                CollectFilteredMatches(sr, req.depth > 0 ? req.depth : int.MaxValue, nameSub, compSub, req.activeOnly, maxMatches, matches, ref matchTruncated);
                if (matchTruncated) break;
            }

            return JsonUtility.ToJson(new FilteredSceneGraphResult
            {
                sceneName = scene.name,
                scenePath = scene.path ?? "",
                rootPath = req.rootPath ?? "",
                matchedCount = matches.Count,
                truncated = matchTruncated,
                matches = matches.ToArray(),
            });
        }

        private static void CollectFilteredMatches(
            Transform tr,
            int remainingDepth,
            string nameFilter,
            string compFilter,
            bool activeOnly,
            int maxMatches,
            List<FlatMatchNode> matches,
            ref bool truncated)
        {
            if (tr == null) return;
            var go = tr.gameObject;
            if (activeOnly && !go.activeInHierarchy) return;

            var comps = go.GetComponents<Component>();
            var compNames = new List<string>(comps.Length);
            bool compHit = compFilter == null;
            foreach (var c in comps)
            {
                if (c == null) { compNames.Add("<missing>"); continue; }
                string tname = c.GetType().Name;
                compNames.Add(tname);
                if (!compHit && (string.Equals(tname, compFilter, StringComparison.OrdinalIgnoreCase)
                    || (c.GetType().FullName ?? "").IndexOf(compFilter, StringComparison.OrdinalIgnoreCase) >= 0))
                    compHit = true;
            }

            bool nameHit = nameFilter == null || go.name.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) >= 0;
            if (nameHit && compHit)
            {
                if (matches.Count >= maxMatches) { truncated = true; return; }
                matches.Add(new FlatMatchNode
                {
                    path = XyGo.Path(tr),
                    instanceId = go.GetInstanceID(),
                    active = go.activeInHierarchy,
                    components = compNames.ToArray(),
                });
            }

            if (remainingDepth > 1)
            {
                for (int i = 0; i < tr.childCount; i++)
                {
                    CollectFilteredMatches(tr.GetChild(i), remainingDepth - 1, nameFilter, compFilter, activeOnly, maxMatches, matches, ref truncated);
                    if (truncated) return;
                }
            }
        }

        [Serializable]
        private class SnapshotSelection
        {
            public string name;
            public string type;
            public string assetPath;
            public string hierarchyPath;
            public int instanceId;
            public string[] components;
        }

        [Serializable]
        private class EditorSnapshotResult
        {
            public string projectPath;
            public string unityVersion;
            public string scene;
            public string scenePath;
            public bool sceneDirty;
            public bool isPlaying;
            public bool isCompiling;
            public bool isUpdating;
            public bool roslynReady;
            public int sceneRootCount;
            public string[] sceneRoots;
            public SnapshotSelection selection;
            public ConsoleService.FilteredLogEntry[] errorSummary;
            public ConsoleService.CompilerErrorEntry[] compilerErrors;
        }

        internal static string GetEditorSnapshot()
        {
            ConsoleService.EnsureHooked();
            var scene = EditorSceneManager.GetActiveScene();
            var roots = scene.GetRootGameObjects();
            int rootCap = Math.Min(roots.Length, 30);
            var rootNames = new string[rootCap];
            for (int i = 0; i < rootCap; i++)
                rootNames[i] = roots[i] != null ? roots[i].name : "";

            SnapshotSelection selInfo = null;
            var sel = Selection.activeObject;
            if (sel != null)
            {
                string[] compNames = Array.Empty<string>();
                string hPath = "";
                if (sel is GameObject go)
                {
                    hPath = XyGo.Path(go.transform);
                    var comps = go.GetComponents<Component>();
                    var list = new List<string>(comps.Length);
                    foreach (var c in comps) list.Add(c != null ? c.GetType().Name : "<missing>");
                    compNames = list.ToArray();
                }
                selInfo = new SnapshotSelection
                {
                    name = sel.name,
                    type = sel.GetType().Name,
                    assetPath = AssetDatabase.GetAssetPath(sel) ?? "",
                    hierarchyPath = hPath,
                    instanceId = sel.GetInstanceID(),
                    components = compNames,
                };
            }

            var snapshot = new EditorSnapshotResult
            {
                projectPath = BridgeServer.ProjectRoot,
                unityVersion = Application.unityVersion,
                scene = scene.name,
                scenePath = scene.path ?? "",
                sceneDirty = scene.isDirty,
                isPlaying = EditorApplication.isPlaying,
                isCompiling = EditorApplication.isCompiling,
                isUpdating = EditorApplication.isUpdating,
                roslynReady = CompilationService.ReferencesReady,
                sceneRootCount = roots.Length,
                sceneRoots = rootNames,
                selection = selInfo,
                errorSummary = ConsoleService.GetRecentErrorSummary(15).ToArray(),
                compilerErrors = ConsoleService.GetCompilerErrorsSnapshot(),
            };
            return JsonUtility.ToJson(snapshot);
        }

        /// <summary>获取根 GameObject 名称列表（轻量版）</summary>
        internal static string GetRootNames()
        {
            var scene = EditorSceneManager.GetActiveScene();
            var roots = scene.GetRootGameObjects();
            var names = new string[roots.Length];
            for (int i = 0; i < roots.Length; i++)
                names[i] = roots[i] != null ? roots[i].name : null;
            var sb = new StringBuilder();
            sb.Append("{\"scene\":\"");
            sb.Append(JsonEscape.String(scene.name));
            sb.Append("\",\"roots\":[");
            for (int i = 0; i < names.Length; i++)
            {
                if (i > 0)
                    sb.Append(',');
                sb.Append('"');
                sb.Append(JsonEscape.String(names[i]));
                sb.Append('"');
            }
            sb.Append("]}");
            return sb.ToString();
        }
    }
}
