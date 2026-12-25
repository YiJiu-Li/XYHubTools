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

        [Serializable]
        private class ComponentQueryRequest
        {
            public string target;
            public string component_type;
            public string[] properties;
            public bool prefabOverridesOnly;
        }

        internal static string GetComponent(string targetAndType)
        {
            string targetName = "";
            string typeName = "";
            HashSet<string> propFilter = null;
            bool prefabOverridesOnly = false;

            string trimmed = (targetAndType ?? "").Trim();
            if (trimmed.StartsWith("{", StringComparison.Ordinal))
            {
                var req = JsonUtility.FromJson<ComponentQueryRequest>(trimmed);
                if (req != null)
                {
                    targetName = (req.target ?? "").Trim();
                    typeName = (req.component_type ?? "").Trim();
                    prefabOverridesOnly = req.prefabOverridesOnly;
                    if (req.properties != null && req.properties.Length > 0)
                    {
                        propFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (string p in req.properties)
                        {
                            if (string.IsNullOrWhiteSpace(p)) continue;
                            string clean = p.Trim();
                            propFilter.Add(clean);
                            if (!clean.StartsWith("m_", StringComparison.Ordinal) && clean.Length > 0)
                                propFilter.Add("m_" + char.ToUpperInvariant(clean[0]) + clean.Substring(1));
                        }
                    }
                }
            }
            else
            {
                targetName = trimmed;
            }

            int separator = targetName.IndexOf('|');
            if (separator >= 0)
            {
                string inline = targetName.Substring(separator + 1).Trim();
                targetName = targetName.Substring(0, separator).Trim();
                if (inline.Length != 0 && typeName.Length != 0 && inline != typeName)
                    return XyJ.Fail("Conflicting component types");
                if (typeName.Length == 0) typeName = inline;
            }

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
                AppendComponentJson(result, c, propFilter, prefabOverridesOnly);
            }
            result.Append("]}");
            return result.ToString();
        }

        private static void AppendComponentJson(
            StringBuilder sb,
            Component comp,
            HashSet<string> propFilter,
            bool prefabOverridesOnly)
        {
            using var so = new SerializedObject(comp);
            bool isPrefabInstance = prefabOverridesOnly && PrefabUtility.IsPartOfPrefabInstance(comp);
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
                if (propFilter != null && !propFilter.Contains(prop.name))
                    continue;
                if (prefabOverridesOnly && (!isPrefabInstance || !prop.prefabOverride))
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
            public string prefabRoot, prefabComponent, prefabCursor, prefabSince;
            public int prefabPageSize = -1, prefabDepth = -1;
            public bool prefabDetails, prefabSummary;
            public bool prefabIncludeInactive = true;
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
            var request = new ContextPrefabRequest();
            JsonUtility.FromJsonOverwrite(spec ?? "", request);
            string current = System.IO.Path.GetFullPath(BridgeServer.ProjectRoot).TrimEnd('/', '\\');
            if (string.IsNullOrEmpty(request.projectPath) ||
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
            // Keep the original recursive readers only for small unfiltered requests.
            if (request.prefabPageSize == -1 && request.prefabIncludeInactive &&
                string.IsNullOrEmpty(request.prefabRoot) && string.IsNullOrEmpty(request.prefabComponent) &&
                string.IsNullOrEmpty(request.prefabCursor) && string.IsNullOrEmpty(request.prefabSince) &&
                FitsLegacySnapshot(prefab.transform))
            {
                string snapshot = YZJ.PoiContext.BuildContext(new[] { prefab });
                string structure = GetPrefabStructure(path);
                if (snapshot.Length + structure.Length <= MaxPrefabPageChars)
                    return JsonUtility.ToJson(new ContextPrefabSnapshot
                    {
                        projectPath = current, assetPath = path, structureJson = structure, poiContext = snapshot
                    });
            }
            return PrefabPage(request, current, prefab.transform);
        }

        private static bool FitsLegacySnapshot(Transform root)
        {
            var todo = new Stack<(Transform node, int depth)>();
            todo.Push((root, 0));
            int count = 0;
            while (todo.Count > 0)
            {
                var item = todo.Pop();
                if (++count > 512 || item.depth > 48 || count + todo.Count + item.node.childCount > 512)
                    return false;
                for (int i = 0; i < item.node.childCount; ++i)
                    todo.Push((item.node.GetChild(i), item.depth + 1));
            }
            return true;
        }

        private const int MaxPrefabPageChars = 262144;
        private const int MaxPrefabNodes = 32768;

        [Serializable]
        private struct PrefabNode
        {
            public string nodePath, indexPath, change;
            public bool activeSelf, activeInPrefab;
            public int childCount, missingScripts;
            public string[] components;
            public string valueHash, referenceHash, changedFields;
            [NonSerialized] public Dictionary<string,string> Fields;

            public bool SameStructure(PrefabNode other)
            {
                if (valueHash != other.valueHash || referenceHash != other.referenceHash || nodePath != other.nodePath || activeSelf != other.activeSelf ||
                    activeInPrefab != other.activeInPrefab || childCount != other.childCount ||
                    missingScripts != other.missingScripts || components.Length != other.components.Length)
                    return false;
                for (int i = 0; i < components.Length; ++i)
                    if (components[i] != other.components[i]) return false;
                return true;
            }
        }

        [Serializable]
        private sealed class PrefabPageResult
        {
            public string projectPath, assetPath, snapshotId, nextCursor, since;
            public int total, offset, returned;
            public bool truncated;
            public List<PrefabNode> nodes;
            public int scanned, missing, inactive, omitted;
            public string[] typeCounts;
            public string coverage = "Imported Prefab hierarchy by sibling index, activation and component types. " +
                                     "Excludes property values, scene overrides and runtime state.";
        }

        [Serializable]
        private struct PrefabPathCandidate
        {
            public string nodePath, indexPath;
            public bool activeSelf;
            public int childCount;
        }

        [Serializable]
        private sealed class PrefabPathError
        {
            public string projectPath, assetPath;
            public bool ok = false, truncated;
            public string status = "unknown", errorCode = "ambiguousPrefabPath";
            public string reason = "Ambiguous Prefab path. Multiple siblings have the same name.";
            public string nextAction = "Choose a candidate indexPath as prefabRoot and query that branch again.";
            public int candidateCount;
            public List<PrefabPathCandidate> candidates = new List<PrefabPathCandidate>();
        }

        // Editor main thread only. Cache plain evidence, never Unity objects. Each snapshot
        // retains its full filtered rows so a delta can also serve as the next baseline.
        private sealed class PrefabBaseline
        {
            public readonly string Id = Guid.NewGuid().ToString("N");
            public readonly List<PrefabNode> Rows = new List<PrefabNode>();
            public readonly HashSet<int> IssuedOffsets = new HashSet<int>();
            public List<PrefabNode> Result;
            public ContextPrefabRequest Query;
            public Hash128 Revision;
            public int Missing, Inactive, Omitted;
            public string[] Types;
            public double Access;

            public bool Matches(ContextPrefabRequest q) =>
                Query.assetPath == q.assetPath && Query.prefabRoot == q.prefabRoot &&
                Query.prefabComponent == q.prefabComponent && Query.prefabIncludeInactive == q.prefabIncludeInactive &&
                Query.prefabDepth == q.prefabDepth && Query.prefabDetails == q.prefabDetails && Query.prefabSummary == q.prefabSummary;
        }

        private static readonly List<PrefabBaseline> PrefabHistory = new List<PrefabBaseline>();

        private static PrefabBaseline GetBaseline(string id, ContextPrefabRequest request)
        {
            var baseline = PrefabHistory.Find(x => x.Id == id);
            if (baseline == null || !baseline.Matches(request))
                throw new ArgumentException("Expired or mismatched Prefab snapshot. Restart with the same asset and filters.");
            baseline.Access = EditorApplication.timeSinceStartup;
            return baseline;
        }

        private static string PrefabPage(ContextPrefabRequest q, string project, Transform root)
        {
            int size = q.prefabPageSize == -1 ? 128 : q.prefabPageSize;
            if (size < 1 || size > 256)
                throw new ArgumentException("prefabPageSize must be 1..256");
            if (q.prefabRoot?.Length > 4096 || q.prefabComponent?.Length > 512 ||
                q.prefabCursor?.Length > 64 || q.prefabSince?.Length > 64)
                throw new ArgumentException("Invalid Prefab query length");
            double now = EditorApplication.timeSinceStartup;
            PrefabHistory.RemoveAll(x => now - x.Access > 600);
            var revision = AssetDatabase.GetAssetDependencyHash(q.assetPath);
            int offset = 0;
            PrefabBaseline current;
            if (!string.IsNullOrEmpty(q.prefabCursor))
            {
                var parts = q.prefabCursor.Split(':');
                if (parts.Length != 2 || !int.TryParse(parts[1], out offset) || offset <= 0)
                    throw new ArgumentException("Invalid Prefab cursor");
                current = GetBaseline(parts[0], q);
                if (current.Revision != revision || current.Query.prefabSince != q.prefabSince ||
                    !current.IssuedOffsets.Contains(offset) || q.prefabCursor != current.Id + ":" + offset)
                    throw new ArgumentException("Stale or mismatched Prefab cursor. Restart from the first page.");
            }
            else
            {
                var prior = string.IsNullOrEmpty(q.prefabSince) ? null : GetBaseline(q.prefabSince, q);
                current = new PrefabBaseline { Query = q, Access = now, Revision = revision };
                PrefabPathError error = ReadPrefabRows(root, q, current.Rows);
                if (error != null)
                {
                    error.projectPath = project;
                    error.assetPath = q.assetPath;
                    return JsonUtility.ToJson(error);
                }
                current.Result = prior == null ? current.Rows : DiffPrefabRows(prior.Rows, current.Rows);
                if (q.prefabSummary)
                {
                    var types = new Dictionary<string,int>();
                    var keys = new List<PrefabNode>();
                    foreach (var row in current.Result)
                    {
                        current.Missing += row.missingScripts;
                        if (!row.activeInPrefab) current.Inactive++;
                        bool key = row.missingScripts>0 || row.indexPath=="@0" || row.change!="" ||
                            row.indexPath.LastIndexOf('/')<=2;
                        foreach (var name in row.components)
                        {
                            types.TryGetValue(name,out int n);
                            types[name]=n+1;
                            if (name.StartsWith("UnityEngine.UI.") || name.EndsWith("Source") ||
                                name.EndsWith("Player") || !name.StartsWith("UnityEngine.")) key=true;
                        }
                        if (key) keys.Add(row);
                    }
                    current.Omitted=current.Result.Count-keys.Count;
                    var typeList=new List<string>();
                    foreach (var pair in types) typeList.Add(pair.Key+"="+pair.Value);
                    current.Types=typeList.ToArray();
                    current.Result=keys;
                }
                PrefabHistory.Sort((a, b) => a.Access.CompareTo(b.Access));
                if (PrefabHistory.Count == 4) PrefabHistory.RemoveAt(0);
                PrefabHistory.Add(current);
            }
            var rows = current.Result;
            var page = new PrefabPageResult
            {
                projectPath = project, assetPath = q.assetPath, snapshotId = current.Id, since = q.prefabSince ?? "",
                offset = offset, total = rows.Count, returned = Math.Min(size, rows.Count - offset)
            };
            page.scanned = rows.Count+current.Omitted;
            page.missing = current.Missing;
            page.inactive = current.Inactive;
            page.omitted = current.Omitted;
            page.typeCounts = current.Types;
            if (q.prefabDetails) page.coverage="Imported serialized components and references. Excludes scene and runtime. Deltas compare sibling positions.";
            if (q.prefabDepth>=0) page.coverage+=" Depth limited to "+q.prefabDepth+".";
            while (true)
            {
                page.nodes = rows.GetRange(offset, page.returned);
                int end = offset + page.returned;
                page.truncated = end < rows.Count;
                page.nextCursor = page.truncated ? current.Id + ":" + end : "";
                string json = JsonUtility.ToJson(page);
                if (json.Length <= MaxPrefabPageChars)
                {
                    if (page.truncated) current.IssuedOffsets.Add(end);
                    return json;
                }
                if (page.returned <= 1) throw new ArgumentException("Single Prefab row exceeds evidence limit");
                page.returned /= 2;
            }
        }

        private static List<PrefabNode> DiffPrefabRows(List<PrefabNode> prior, List<PrefabNode> rows)
        {
            var old = new Dictionary<string, PrefabNode>();
            foreach (var row in prior) old.Add(row.indexPath, row);
            var delta = new List<PrefabNode>();
            foreach (var row in rows)
            {
                var copy = row;
                if (old.TryGetValue(row.indexPath, out var previous))
                {
                    old.Remove(row.indexPath);
                    if (row.SameStructure(previous)) continue;
                    copy.change = "modified";
                    if (row.Fields!=null && previous.Fields!=null)
                    {
                        var names=new SortedSet<string>(row.Fields.Keys,StringComparer.Ordinal);
                        names.UnionWith(previous.Fields.Keys);
                        names.RemoveWhere(k=>row.Fields.TryGetValue(k,out var a) &&
                            previous.Fields.TryGetValue(k,out var b) && a==b);
                        copy.changedFields=string.Join(",",names);
                    }
                }
                else copy.change = "added";
                delta.Add(copy);
            }
            foreach (var row in prior)
            {
                if (!old.ContainsKey(row.indexPath)) continue;
                var copy = row;
                copy.change = "removed";
                delta.Add(copy);
            }
            return delta;
        }

        // Name paths round trip even when an object name contains a slash. @0 is
        // the asset root, @0/2 its third child, including inactive siblings.
        private static string PrefabSegment(string name) => string.IsNullOrEmpty(name) ? "%00" :
            name.Replace("%", "%25").Replace("/", "%2F").Replace("@", "%40");

        private static PrefabPathError ReadPrefabRows(Transform root, ContextPrefabRequest q, List<PrefabNode> rows)
        {
            string path = PrefabSegment(root.name), index = "@0";
            bool ancestorsActive = true;
            if (!string.IsNullOrEmpty(q.prefabRoot))
            {
                string[] parts = q.prefabRoot.Split('/');
                bool byIndex = parts[0] == "@0";
                if (!byIndex && parts[0] != path) throw new ArgumentException("Prefab root name mismatch");
                for (int i = 1; i < parts.Length; ++i)
                {
                    int selected = -1;
                    if (byIndex)
                    {
                        if (!int.TryParse(parts[i], out selected) || selected < 0 || selected >= root.childCount ||
                            parts[i] != selected.ToString()) throw new ArgumentException("Invalid Prefab indexPath");
                    }
                    else
                    {
                        var matches = new PrefabPathError();
                        for (int j = 0; j < root.childCount; ++j)
                        {
                            var child = root.GetChild(j);
                            if (PrefabSegment(child.name) != parts[i]) continue;
                            selected = j;
                            ++matches.candidateCount;
                            if (matches.candidates.Count < 16)
                                matches.candidates.Add(new PrefabPathCandidate
                                {
                                    nodePath = path + "/" + parts[i], indexPath = index + "/" + j,
                                    activeSelf = child.gameObject.activeSelf, childCount = child.childCount
                                });
                            else matches.truncated = true;
                        }
                        if (selected < 0) throw new ArgumentException("Prefab subtree not found");
                        if (matches.candidateCount > 1) return matches;
                    }
                    ancestorsActive &= root.gameObject.activeSelf;
                    root = root.GetChild(selected);
                    path += "/" + PrefabSegment(root.name);
                    index += "/" + selected;
                }
            }
            if (q.prefabDepth < -1 || q.prefabDepth>128) throw new ArgumentException("Invalid depth");
            int baseLength=index.Length, fieldBudget=50000;
            var todo = new Stack<(Transform node, string path, string index, bool ancestorsActive)>();
            todo.Push((root, path, index, ancestorsActive));
            int visited = 0, charBudget = 4 * 1024 * 1024 - path.Length - index.Length;
            Type matchedType = null;
            var components = new List<Component>();
            var types = new List<string>();
            while (todo.Count > 0)
            {
                var item = todo.Pop();
                var node = item.node;
                bool self = node.gameObject.activeSelf, active = self && item.ancestorsActive;
                if (!active && !q.prefabIncludeInactive) continue;
                if (++visited + todo.Count + node.childCount > MaxPrefabNodes || charBudget < 0)
                    throw new ArgumentException("Prefab scope too large. Request a smaller prefabRoot.");
                int level=0;
                for (int i=baseLength;i<item.index.Length;i++) if (item.index[i]=='/') level++;
                bool expand=q.prefabDepth<0 || level<q.prefabDepth;
                for (int i = node.childCount - 1; expand && i >= 0; --i)
                {
                    var child = node.GetChild(i);
                    string childPath = item.path + "/" + PrefabSegment(child.name), childIndex = item.index + "/" + i;
                    if ((charBudget -= childPath.Length + childIndex.Length) < 0)
                        throw new ArgumentException("Prefab scope too large. Request a smaller prefabRoot.");
                    todo.Push((child, childPath, childIndex, active));
                }
                bool match = string.IsNullOrEmpty(q.prefabComponent);
                int missing = 0;
                types.Clear();
                node.GetComponents(components);
                foreach (var component in components)
                {
                    if (!component) { ++missing; continue; }
                    Type type = component.GetType();
                    types.Add(type.FullName ?? type.Name);
                    if (q.prefabComponent != type.Name && q.prefabComponent != type.FullName) continue;
                    if (matchedType != null && matchedType != type)
                        throw new ArgumentException("Ambiguous component type. Use a fully qualified name.");
                    matchedType = type;
                    match = true;
                }
                if (!match) continue;
                foreach (var name in types)
                    if ((charBudget -= name.Length) < 0)
                        throw new ArgumentException("Prefab scope too large. Request a smaller prefabRoot.");
                var row=new PrefabNode
                {
                    nodePath = item.path, indexPath = item.index, activeSelf = self, activeInPrefab = active,
                    childCount = node.childCount, missingScripts = missing, components = types.ToArray(), change = ""
                };
                if (q.prefabDetails) Fingerprint(components,ref row,ref fieldBudget);
                rows.Add(row);
            }
            return null;
        }

        // Only names and digests leave the Editor. Never export serialized values here.
        static void Fingerprint(List<Component> components,ref PrefabNode row,ref int budget)
        {
            var values=new StringBuilder();
            var references=new StringBuilder();
            row.Fields=new Dictionary<string,string>();
            int index=0;
            foreach (var component in components)
            {
                if (!component) continue;
                string key=(index++)+"."+component.GetType().Name+".";
                using (var obj=new SerializedObject(component))
                using (var it=obj.GetIterator())
                {
                    while (it.Next(true))
                    {
                        if (--budget<0) throw new ArgumentException("Detail budget exceeded; filter by root/component");
                        string name=key+it.propertyPath;
                        string value=it.contentHash.ToString();
                        if (it.propertyType==SerializedPropertyType.ObjectReference)
                        {
                            var target=it.objectReferenceValue;
                            value=target && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(target,out string guid,out long id)
                                ? guid+":"+id : it.objectReferenceInstanceIDValue.ToString();
                            references.Append(name).Append('=').Append(value).Append(';');
                        }
                        else values.Append(name).Append('=').Append(value).Append(';');
                        row.Fields[name]=value;
                    }
                }
            }
            row.valueHash=Hash128.Compute(values.ToString()).ToString();
            row.referenceHash=Hash128.Compute(references.ToString()).ToString();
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
