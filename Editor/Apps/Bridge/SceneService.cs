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
