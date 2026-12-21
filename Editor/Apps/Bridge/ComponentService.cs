// ═══════════════════════════════════════════════════════════════
//  ComponentService — 组件读写 + Prefab 结构分析
// ═══════════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Bridge
{
    internal static class ComponentService
    {
        // ═══════════════════════════════════════════════════════════
        //  get_component — 读取 GameObject 组件属性
        //  message 格式: "目标名称|可选组件类型"
        // ═══════════════════════════════════════════════════════════

        internal static string GetComponent(string targetAndType)
        {
            var parts = (targetAndType ?? "").Split('|');
            string targetName = parts.Length > 0 ? parts[0].Trim() : "";
            string typeName = parts.Length > 1 ? parts[1].Trim() : "";

            var go = FindGameObject(targetName);
            if (go == null)
                return "{\"error\":\"GameObject not found: "
                    + EscapeJson(targetName)
                    + "\"}";

            Component[] components;
            if (!string.IsNullOrEmpty(typeName))
            {
                var wantedType = ResolveComponentType(typeName);
                var comp = wantedType != null
                    ? go.GetComponent(wantedType)
                    : go.GetComponent(typeName);
                if (comp == null)
                    return "{\"error\":\"Component not found: "
                        + EscapeJson(typeName)
                        + "\"}";
                components = new[] { comp };
            }
            else
            {
                components = go.GetComponents<Component>();
            }

            var result = new StringBuilder();
            result.Append("{\"gameObject\":\"");
            result.Append(EscapeJson(go.name));
            result.Append("\",\"instanceId\":");
            result.Append(go.GetInstanceID());
            result.Append(",\"components\":[");

            bool first = true;
            foreach (var c in components)
            {
                if (c == null)
                    continue;
                if (!first)
                    result.Append(',');
                first = false;
                AppendComponentJson(result, c);
            }
            result.Append("]}");
            return result.ToString();
        }

        private static void AppendComponentJson(StringBuilder sb, Component comp)
        {
            var so = new SerializedObject(comp);
            sb.Append("{\"type\":\"");
            sb.Append(comp.GetType().FullName);
            sb.Append("\",\"properties\":{");

            var prop = so.GetIterator();
            bool firstProp = true;
            bool enterChildren = true;
            while (prop.NextVisible(enterChildren))
            {
                enterChildren = false;
                // Skip script reference and m_ObjectHideFlags
                if (prop.name == "m_Script" || prop.name == "m_ObjectHideFlags")
                    continue;
                if (prop.depth > 2)
                    continue;

                if (!firstProp)
                    sb.Append(',');
                firstProp = false;

                sb.Append('"');
                sb.Append(prop.name);
                sb.Append("\":");
                AppendSerializedValue(sb, prop);
            }
            sb.Append("}}");
        }

        private static void AppendSerializedValue(StringBuilder sb, SerializedProperty prop)
        {
            try
            {
                switch (prop.propertyType)
                {
                    case SerializedPropertyType.Boolean:
                        sb.Append(prop.boolValue ? "true" : "false");
                        break;
                    case SerializedPropertyType.Integer:
                    case SerializedPropertyType.Enum:
                        sb.Append(prop.intValue);
                        break;
                    case SerializedPropertyType.Float:
                        sb.Append(
                            prop.floatValue.ToString(
                                System.Globalization.CultureInfo.InvariantCulture
                            )
                        );
                        break;
                    case SerializedPropertyType.String:
                        sb.Append('"');
                        sb.Append(EscapeJson(prop.stringValue ?? ""));
                        sb.Append('"');
                        break;
                    case SerializedPropertyType.Vector2:
                        var v2 = prop.vector2Value;
                        sb.Append("{\"x\":")
                            .Append(
                                v2.x.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            )
                            .Append(",\"y\":")
                            .Append(
                                v2.y.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            )
                            .Append('}');
                        break;
                    case SerializedPropertyType.Vector3:
                        var v3 = prop.vector3Value;
                        sb.Append("{\"x\":")
                            .Append(
                                v3.x.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            )
                            .Append(",\"y\":")
                            .Append(
                                v3.y.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            )
                            .Append(",\"z\":")
                            .Append(
                                v3.z.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            )
                            .Append('}');
                        break;
                    case SerializedPropertyType.Vector4:
                        var v4 = prop.vector4Value;
                        sb.Append("{\"x\":")
                            .Append(
                                v4.x.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            )
                            .Append(",\"y\":")
                            .Append(
                                v4.y.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            )
                            .Append(",\"z\":")
                            .Append(
                                v4.z.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            )
                            .Append(",\"w\":")
                            .Append(
                                v4.w.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            )
                            .Append('}');
                        break;
                    case SerializedPropertyType.Quaternion:
                        var q = prop.quaternionValue;
                        sb.Append("{\"x\":")
                            .Append(q.x.ToString(System.Globalization.CultureInfo.InvariantCulture))
                            .Append(",\"y\":")
                            .Append(q.y.ToString(System.Globalization.CultureInfo.InvariantCulture))
                            .Append(",\"z\":")
                            .Append(q.z.ToString(System.Globalization.CultureInfo.InvariantCulture))
                            .Append(",\"w\":")
                            .Append(q.w.ToString(System.Globalization.CultureInfo.InvariantCulture))
                            .Append('}');
                        break;
                    case SerializedPropertyType.Color:
                        var c = prop.colorValue;
                        sb.Append("{\"r\":")
                            .Append(c.r.ToString(System.Globalization.CultureInfo.InvariantCulture))
                            .Append(",\"g\":")
                            .Append(c.g.ToString(System.Globalization.CultureInfo.InvariantCulture))
                            .Append(",\"b\":")
                            .Append(c.b.ToString(System.Globalization.CultureInfo.InvariantCulture))
                            .Append(",\"a\":")
                            .Append(c.a.ToString(System.Globalization.CultureInfo.InvariantCulture))
                            .Append('}');
                        break;
                    case SerializedPropertyType.ObjectReference:
                        if (prop.objectReferenceValue != null)
                        {
                            sb.Append("{\"name\":\"");
                            sb.Append(EscapeJson(prop.objectReferenceValue.name));
                            sb.Append("\",\"type\":\"");
                            sb.Append(prop.objectReferenceValue.GetType().Name);
                            sb.Append("\",\"instanceId\":");
                            sb.Append(prop.objectReferenceInstanceIDValue);
                            sb.Append('}');
                        }
                        else
                        {
                            sb.Append("null");
                        }
                        break;
                    case SerializedPropertyType.AnimationCurve:
                        sb.Append("\"<AnimationCurve>\"");
                        break;
                    default:
                        sb.Append("\"<");
                        sb.Append(prop.propertyType.ToString());
                        sb.Append(">\"");
                        break;
                }
            }
            catch
            {
                sb.Append("null");
            }
        }

        // ═══════════════════════════════════════════════════════════
        //  set_property — 修改序列化字段
        //  message 格式: "目标名称|属性路径|值"
        // ═══════════════════════════════════════════════════════════

        internal static string SetProperty(string spec) =>
            SemanticBatchService.Single(spec, BridgeServer.ProjectRoot, BridgeServer.EditorSessionId);

        // ═══════════════════════════════════════════════════════════
        private static Type ResolveComponentType(string name)
        {
            // 1) 直接在所有已加载程序集里找
            foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = asm.GetType(name, false);
                if (t != null)
                    return t;
            }
            // 2) 仅写短名时补常见命名空间
            if (!name.Contains("."))
            {
                string[] prefixes =
                {
                    "UnityEngine.",
                    "UnityEngine.UI.",
                    "UnityEditor.",
                    "UnityEngine.Rendering.Universal.",
                };
                foreach (var p in prefixes)
                {
                    foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type t = asm.GetType(p + name, false);
                        if (t != null)
                            return t;
                    }
                }
            }
            return null;
        }

        //  get_prefab_structure — 读取 Prefab 内部结构
        //  message: Prefab 资源路径
        // ═══════════════════════════════════════════════════════════

        // Exact-asset evidence only. Never select a scene object or fuzzy-match an asset.
        [Serializable]
        private sealed class ContextPrefabRequest
        {
            public string projectPath;
            public string assetPath;
        }

        [Serializable]
        private sealed class ContextPrefabSnapshot
        {
            public string projectPath;
            public string assetPath;
            public string structureJson;
            public string poiContext;
        }

        internal static string ModuleContextPrefab(string spec)
        {
            var request = JsonUtility.FromJson<ContextPrefabRequest>(spec ?? "");
            string current = System.IO.Path.GetFullPath(BridgeServer.ProjectRoot).TrimEnd('/', '\\');
            if (request == null || string.IsNullOrEmpty(request.projectPath) ||
                !string.Equals(current, System.IO.Path.GetFullPath(request.projectPath).TrimEnd('/', '\\'),
                    Application.platform == RuntimePlatform.WindowsEditor
                        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new ArgumentException("Editor project identity mismatch");
            string path = request.assetPath ?? "";
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) ||
                !path.EndsWith(".prefab", StringComparison.Ordinal) ||
                path.IndexOfAny(new[] { '\\', ':' }) >= 0)
                throw new ArgumentException("Expected an exact Assets/... prefab path");
            foreach (string segment in path.Split('/'))
                if (segment == "" || segment == "." || segment == "..")
                    throw new ArgumentException("Invalid prefab path");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!prefab || !string.Equals(AssetDatabase.GetAssetPath(prefab), path, StringComparison.Ordinal))
                throw new ArgumentException("Exact prefab not found");
            // The existing two readers recursively traverse the hierarchy. Bound their input.
            var todo = new System.Collections.Generic.Stack<System.Collections.Generic.KeyValuePair<Transform,int>>();
            todo.Push(new System.Collections.Generic.KeyValuePair<Transform,int>(prefab.transform, 0));
            int count = 0;
            while (todo.Count > 0)
            {
                var item = todo.Pop();
                if (++count > 512 || item.Value > 48 || count + todo.Count + item.Key.childCount > 512)
                    throw new ArgumentException("Prefab snapshot exceeds node/depth limit");
                for (int i = 0; i < item.Key.childCount; ++i)
                    todo.Push(new System.Collections.Generic.KeyValuePair<Transform,int>(item.Key.GetChild(i), item.Value + 1));
            }
            string snapshot = YZJ.PoiContext.BuildContext(new[] { prefab });
            string structure = GetPrefabStructure(path);
            if (snapshot.Length + structure.Length > 262144)
                throw new ArgumentException("Prefab snapshot exceeds evidence limit");
            return JsonUtility.ToJson(new ContextPrefabSnapshot
            {
                projectPath = current, assetPath = path, structureJson = structure, poiContext = snapshot
            });
        }

        internal static string GetPrefabStructure(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return "{\"error\":\"asset path required\"}";

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            if (prefab == null)
            {
                var guids = AssetDatabase.FindAssets(assetPath);
                if (guids.Length > 0 && AssetDatabase.GUIDToAssetPath(guids[0]).EndsWith(".prefab"))
                    prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                        AssetDatabase.GUIDToAssetPath(guids[0])
                    );
            }
            if (prefab == null)
                return "{\"error\":\"prefab not found: " + EscapeJson(assetPath) + "\"}";

            var sb = new StringBuilder();
            sb.Append("{\"name\":\"");
            sb.Append(EscapeJson(prefab.name));
            sb.Append("\",\"path\":\"");
            sb.Append(EscapeJson(assetPath));
            sb.Append("\",\"children\":[");
            AppendChildInfo(sb, prefab.transform, true);
            sb.Append("]}");
            return sb.ToString();
        }

        private static void AppendChildInfo(StringBuilder sb, Transform parent, bool isFirst)
        {
            for (int i = 0; i < parent.childCount; i++)
            {
                if (i > 0 || !isFirst)
                    sb.Append(',');
                var child = parent.GetChild(i);
                var comps = child.GetComponents<Component>();
                sb.Append("{\"name\":\"");
                sb.Append(EscapeJson(child.name));
                sb.Append("\",\"components\":[");
                bool firstComp = true;
                foreach (var c in comps)
                {
                    if (c == null)
                        continue;
                    if (!firstComp)
                        sb.Append(',');
                    firstComp = false;
                    sb.Append('"');
                    sb.Append(EscapeJson(c.GetType().Name));
                    sb.Append('"');
                }
                sb.Append("],\"children\":[");
                AppendChildInfo(sb, child, true);
                sb.Append("]}");
            }
        }

        // ═══════════════════════════════════════════════════════════
        //  工具
        // ═══════════════════════════════════════════════════════════

        private static GameObject FindGameObject(string target)
        {
            if (string.IsNullOrEmpty(target))
                return null;

            // Try by name
            var go = GameObject.Find(target);
            if (go != null)
                return go;

            // Try Selection
            if (Selection.activeGameObject != null)
            {
                if (Selection.activeGameObject.name == target)
                    return Selection.activeGameObject;
                // Try child
                var t = Selection.activeGameObject.transform.Find(target);
                if (t != null)
                    return t.gameObject;
            }

            // Try by instance ID
            if (int.TryParse(target, out int instanceId))
            {
                var obj = EditorUtility.InstanceIDToObject(instanceId);
                if (obj is GameObject g)
                    return g;
            }

            return null;
        }

        private static string EscapeJson(string s) => JsonEscape.String(s);
    }
}
