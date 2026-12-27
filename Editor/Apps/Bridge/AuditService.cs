// ═══════════════════════════════════════════════════════════════
//  AuditService — 体检器的「事实采集」层
// ═══════════════════════════════════════════════════════════════
//  设计原则（重要，别改）：
//    这一层**只记录看到什么，不判断对错**。
//      · 采集：场景里有哪些对象、每个对象挂了哪些组件、哪些组件是 missing
//      · 不采集判断结果，不写 severity，不拼错误文案
//    判断由规则包（JSON）在 MCP 侧完成 —— 这样加规则不用重编译 Unity 程序集，
//    也不会把规则散落到 C# 里。
//
//  规则包随包分发在 Agent~/rules/<pack>/rules.json，本层只负责把原文读出来塞进
//  返回结果（Unity 不解释规则内容）。
// ═══════════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Framework.XYEditor.Bridge
{
    /// <summary>
    /// 只采集事实、不做判断。public 是为了让用户自己的编辑器脚本也能直接调用
    /// （例如在 CI 里跑一遍 AuditService.CollectFacts 存档）。
    /// </summary>
    public static class AuditService
    {
        /// <summary>单次体检最多采集的对象数，超出置 truncated，避免大场景把通道打满。</summary>
        private const int DefaultMaxObjects = 2000;

        // ───────────────── 事实结构（字段名即 JSON 字段名）─────────────────

        [Serializable]
        internal class ComponentFact
        {
            public string type;
            public bool missing;
            public bool enabled;
            /// <summary>在 GameObject 组件列表中的位置，用于定位缺失项。</summary>
            public int index;
        }

        [Serializable]
        internal class ObjectFact
        {
            public string path;
            public bool active;
            public string tag;
            public int layer;
            public int componentCount;
            /// <summary>missing 组件数（Unity 官方口径，等价于丢失脚本的 MonoBehaviour 个数）。</summary>
            public int missingScripts;
            public ComponentFact[] components;
        }

        [Serializable]
        internal class RulePackFact
        {
            public string name;
            public string path;
            /// <summary>rules.json 原文。Unity 不解析它。</summary>
            public string json;
        }

        [Serializable]
        internal class BusinessScriptFact
        {
            public string node;
            public string script;
            public int line;
        }

        [Serializable]
        internal class CrossModuleRefFact
        {
            public string guid;
            public string targetPath;
            public string targetModule;
            public int line;
        }

        [Serializable]
        internal class DanglingRefFact
        {
            public string guid;
            public int line;
        }

        [Serializable]
        internal class PrefabFact
        {
            public string path;
            public string modulePath;
            public int nodeCount;
            public int nestedPrefabCount;
            public int missingScripts;
            public string[] missingScriptNodes;
            public int businessScriptCount;
            public BusinessScriptFact[] businessScripts;
            public int crossModuleRefCount;
            public CrossModuleRefFact[] crossModuleRefs;
            public int danglingRefCount;
            public DanglingRefFact[] danglingRefs;
        }

        [Serializable]
        internal class SdkCallFact
        {
            public int line;
            public string symbol;
            public string macro;
        }

        [Serializable]
        internal class MacroMismatchFact
        {
            public string @event;
            public int[] subscribeLines;
            public string[] subscribeMacros;
            public int[] unsubscribeLines;
            public string[] unsubscribeMacros;
        }

        [Serializable]
        internal class RokidScriptFact
        {
            public string path;
            public int unguardedSdkCallCount;
            public SdkCallFact[] unguardedSdkCalls;
            public int macroMismatchCount;
            public MacroMismatchFact[] macroMismatches;
        }

        [Serializable]
        internal class AuditFacts
        {
            public string scope;
            public string scene;
            public string scenePath;
            public bool isPlaying;
            public bool dirty;
            public string unityVersion;
            public int objectCount;
            public int candidateCount;
            public int prefabCount;
            public int rokidScriptCount;
            public int maxObjects;
            public bool truncated;
            public string nextSceneContinuation;
            public ObjectFact[] objects;
            public PrefabFact[] prefabs;
            public RokidScriptFact[] rokidScripts;
            public RulePackFact[] rulePacks;
            public string[] warnings;
        }

        // ═══════════════════════════════════════════════════════════════
        //  采集入口
        // ═══════════════════════════════════════════════════════════════

        /// <summary>
        /// 采集场景、Prefab 或 Rokid 点位事实。
        /// 参数示例：{"scope":"scene","maxObjects":2000} / {"scope":"prefab","modulePath":"Assets/Modules/1001"}
        /// </summary>
        public static string CollectFacts(string argsJson)
        {
            string scope = "scene";
            int maxObjects = DefaultMaxObjects;
            AuditArgs request = null;
            if (!string.IsNullOrEmpty(argsJson))
            {
                var args = request = JsonUtility.FromJson<AuditArgs>(argsJson);
                if (args != null)
                {
                    if (!string.IsNullOrEmpty(args.scope))
                        scope = args.scope;
                    if (args.maxObjects > 0)
                        maxObjects = Math.Min(args.maxObjects, 20000);
                }
            }

            if (scope == "assemblyIndex" || scope == "assetGuids") return CollectProjectIndex(request);
            return JsonUtility.ToJson(CollectFactsObject(scope, maxObjects, request));
        }

        internal static AuditFacts CollectFactsObject(string scope, int maxObjects, AuditArgs request)
        {
            var warnings = new List<string>();
            var facts = new AuditFacts
            {
                scope = scope,
                isPlaying = EditorApplication.isPlaying,
                unityVersion = Application.unityVersion,
                maxObjects = maxObjects,
            };

            if ((scope == "rokid" || scope == "prefab") && !string.IsNullOrEmpty(request?.modulePath))
            {
                var path = request.modulePath.TrimEnd('/');
                if ((path != "Assets" && !path.StartsWith("Assets/", StringComparison.Ordinal)) ||
                    !AssetDatabase.IsValidFolder(path))
                    throw new ArgumentException("检查目录无效 " + request.modulePath);
                if (!string.IsNullOrEmpty(request.prefabPath) &&
                    !request.prefabPath.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("指定的 Prefab 不在检查目录内。");
            }
            if (scope == "scene")
            {
                CollectSceneFacts(facts, maxObjects, warnings, request?.sceneContinuation);
            }
            else if (scope == "prefab")
            {
                CollectPrefabFacts(facts, maxObjects, warnings, request?.modulePath, request?.prefabPath);
            }
            else if (scope == "rokid")
            {
                CollectPrefabFacts(facts, maxObjects, warnings, request?.modulePath, request?.prefabPath);
                CollectRokidScriptFacts(facts, maxObjects, warnings, request?.modulePath);
            }
            else
            {
                // 明确失败，不返回半份数据 —— 让调用方知道是没实现，而不是「工程很干净」
                throw new NotSupportedException(
                    "AuditService 支持 scene / prefab / rokid / assemblyIndex / assetGuids，收到: " + scope
                );
            }

            facts.rulePacks = LoadRulePacks(warnings).ToArray();
            facts.warnings = warnings.ToArray();
            return facts;
        }

        [Serializable]
        internal class AssemblyIdentity
        {
            public string name, path, guid;
            public string[] references;
        }

        [Serializable]
        internal class PackageIdentity
        {
            public string name, version, resolvedPath;
        }

        [Serializable]
        internal class GuidIdentity
        {
            public string guid, path;
        }

        [Serializable]
        internal class MaterialQuery
        {
            public string file, property;
        }

        [Serializable]
        internal class MaterialPropertyFact
        {
            public string file, property, shader;
            public bool hasProperty, textureProperty;
        }

        [Serializable]
        internal class ProjectIndexFacts
        {
            public string scope, projectPath;
            public bool stable;
            public AssemblyIdentity[] assemblies;
            public PackageIdentity[] packages;
            public GuidIdentity[] guidPaths;
            public MaterialPropertyFact[] materialProperties;
        }

        private static string CollectProjectIndex(AuditArgs args)
        {
            var root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            var comparer = Application.platform == RuntimePlatform.WindowsEditor
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.IsNullOrEmpty(args.projectPath) || !Path.IsPathRooted(args.projectPath)
                || !string.Equals(root.TrimEnd('/', '\\'), Path.GetFullPath(args.projectPath).TrimEnd('/', '\\'), comparer))
                throw new ArgumentException("Audit target project mismatch");
            var facts = new ProjectIndexFacts {
                scope = args.scope, projectPath = root.Replace('\\', '/'),
                stable = !EditorApplication.isCompiling && !EditorApplication.isUpdating
            };
            if (!facts.stable) return JsonUtility.ToJson(facts);
            if (args.scope == "assetGuids")
            {
                var guids = args.guids ?? Array.Empty<string>();
                if (guids.Length > 60) throw new ArgumentException("Maximum 60 GUID lookups per request");
                var paths = new List<GuidIdentity>();
                foreach (string guid in guids)
                {
                    Guid value;
                    if (!Guid.TryParseExact(guid, "N", out value)) throw new ArgumentException("Invalid asset GUID");
                    paths.Add(new GuidIdentity { guid = guid, path = AssetDatabase.GUIDToAssetPath(guid) ?? "" });
                }
                facts.guidPaths = paths.ToArray();
                facts.materialProperties = CollectMaterialProperties(args.materialProperties);
            }
            else
            {
                var assemblies = new List<AssemblyIdentity>();
                foreach (var assembly in UnityEditor.Compilation.CompilationPipeline.GetAssemblies())
                {
                    string path = UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(assembly.name) ?? "";
                    var references = new List<string>();
                    if (assembly.assemblyReferences != null)
                        foreach (var dependency in assembly.assemblyReferences)
                            if (dependency != null) references.Add(dependency.name);
                    references.Sort(StringComparer.Ordinal);
                    assemblies.Add(new AssemblyIdentity { name = assembly.name, path = path, references = references.ToArray(),
                        guid = string.IsNullOrEmpty(path) ? "" : AssetDatabase.AssetPathToGUID(path) });
                }
                var packages = new List<PackageIdentity>();
                foreach (var package in PackageInfo.GetAllRegisteredPackages())
                    packages.Add(new PackageIdentity { name = package.name, version = package.version, resolvedPath = package.resolvedPath });
                assemblies.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
                packages.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
                facts.assemblies = assemblies.ToArray();
                facts.packages = packages.ToArray();
            }
            facts.stable = !EditorApplication.isCompiling && !EditorApplication.isUpdating;
            return JsonUtility.ToJson(facts);
        }

        // Only report declarations from a clean imported material and shader.
        // Missing evidence must remain distinguishable from HasProperty == false.
        private static MaterialPropertyFact[] CollectMaterialProperties(MaterialQuery[] queries)
        {
            if (queries == null) return Array.Empty<MaterialPropertyFact>();
            if (queries.Length > 60) throw new ArgumentException("Maximum 60 material property lookups per request");
            var result = new List<MaterialPropertyFact>();
            foreach (var q in queries)
            {
                if (q == null || string.IsNullOrEmpty(q.file) || string.IsNullOrEmpty(q.property)
                    || q.property.Length > 256 || !q.file.StartsWith("Assets/", StringComparison.Ordinal)
                    || !q.file.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)
                    || q.file.Contains("/../") || q.file.Contains("/./") || q.file.Contains("//")
                    || q.file.Contains("\\") || q.file.Contains(":")) continue;
                try
                {
                    var material = AssetDatabase.LoadMainAssetAtPath(q.file) as Material;
                    if (material == null || EditorUtility.IsDirty(material) || AssetDatabase.GetAssetPath(material) != q.file)
                        continue;
                    var shader = material.shader;
                    if (shader == null || shader.name == "Hidden/InternalErrorShader" || ShaderUtil.ShaderHasError(shader)) continue;
                    // Unity 2022.3 can mark its built-in Standard shader dirty on first use.
                    // Only immutable engine resources are exempt from the project asset dirty check.
                    var shaderPath = AssetDatabase.GetAssetPath(shader);
                    if (EditorUtility.IsDirty(shader) && shaderPath != "Resources/unity_builtin_extra"
                        && shaderPath != "Library/unity default resources") continue;
                    int index = shader.FindPropertyIndex(q.property);
                    bool declared = material.HasProperty(q.property);
                    if (declared != (index >= 0)) continue;
                    result.Add(new MaterialPropertyFact {
                        file = q.file, property = q.property, shader = shader.name, hasProperty = declared,
                        textureProperty = declared && shader.GetPropertyType(index) == UnityEngine.Rendering.ShaderPropertyType.Texture
                    });
                }
                catch (Exception) { /* An unavailable property must not discard GUID evidence. */ }
            }
            return result.ToArray();
        }

        // Navigation bookmarks expire on hierarchy/scene changes or a domain reload.
        // These are current-page observations, not a frozen snapshot of component values.
        private static string hierarchyEpoch = Guid.NewGuid().ToString("N");
        static AuditService()
        {
            EditorApplication.hierarchyChanged += () => hierarchyEpoch = Guid.NewGuid().ToString("N");
        }

        private static void CollectSceneFacts(AuditFacts facts, int maxObjects, List<string> warnings, string cursor)
        {
            var scene = EditorSceneManager.GetActiveScene();
            var roots = scene.GetRootGameObjects();
            string prefix = hierarchyEpoch + ":" + scene.handle + ":";
            int skip = 0;
            if (!string.IsNullOrEmpty(cursor) && (!cursor.StartsWith(prefix, StringComparison.Ordinal)
                || !int.TryParse(cursor.Substring(prefix.Length), out skip) || skip < 0))
                throw new ArgumentException("Scene continuation expired; restart without sceneContinuation");
            var stack = new Stack<Transform>();
            for (int i = roots.Length - 1; i >= 0; i--)
                if (roots[i] != null) stack.Push(roots[i].transform);
            var objects = new List<ObjectFact>(Math.Min(roots.Length, maxObjects));
            int visited = 0;
            while (stack.Count != 0)
            {
                var current = stack.Pop();
                if (current == null) continue;
                if (visited++ >= skip)
                {
                    var parts = new Stack<string>();
                    for (var t = current; t != null; t = t.parent) parts.Push(t.name);
                    objects.Add(BuildObjectFact(current.gameObject, string.Join("/", parts)));
                }
                for (int i = current.childCount - 1; i >= 0; i--) stack.Push(current.GetChild(i));
                if (objects.Count >= maxObjects) break;
            }
            facts.scene = scene.name;
            facts.scenePath = scene.path ?? "";
            facts.dirty = scene.isDirty;
            facts.objectCount = objects.Count;
            facts.truncated = stack.Count > 0;
            facts.nextSceneContinuation = facts.truncated ? prefix + visited : "";
            facts.objects = objects.ToArray();
            if (facts.truncated) warnings.Add("Scene object budget reached; use nextSceneContinuation.");
        }

        [Serializable]
        internal class AuditArgs
        {
            public string scope, projectPath, sceneContinuation, modulePath, prefabPath;
            public string[] guids;
            public MaterialQuery[] materialProperties;
            public int maxObjects;
        }

        // ───────────────── Prefab / Rokid 静态事实采集 ─────────────────

        private static readonly string[] SharedScriptSegments =
        {
            "/plugins/", "/thirdparty/", "/textmesh pro/", "/tmpro/", "/framework/",
            "/rokid/", "/uxr/", "/xyhubtools/", "/samples/", "/demos/", "/editor/"
        };
        private static readonly Regex GuidRefRegex = new Regex(@"guid:\s*([0-9a-fA-F]{32})", RegexOptions.Compiled);
        private static readonly Regex RokidSdkRegex = new Regex(
            @"\b(?:RKCameraRig|RKHand|RKVirtualController|GesEventInput|GestureType|HandType|" +
            @"ARSession|NativeInterface|UPalm|UGrip|UScale|UThrow|UButton|UAccept|UGesWrist|Rokid\.\w+)\b",
            RegexOptions.Compiled);
        private static readonly Regex SubRegex = new Regex(@"\b([\w.]+)\s*(?:\+=|\.AddListener\s*\()", RegexOptions.Compiled);
        private static readonly Regex UnsubRegex = new Regex(@"\b([\w.]+)\s*(?:-=|\.RemoveListener\s*\()", RegexOptions.Compiled);
        private static readonly Regex StringOrCommentRegex = new Regex(
            @"//[^\n]*|/\*[\s\S]*?(?:\*/|$)|@""(?:""""|[^""])*""|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*'",
            RegexOptions.Compiled);
        private static readonly Regex NonNewlineRegex = new Regex(@"[^\n]", RegexOptions.Compiled);
        private static readonly Regex DocHeaderRegex = new Regex(@"^--- !u!(\d+) &(-?\d+)(?:\s+stripped)?[ \t]*$", RegexOptions.Compiled);
        private static readonly Regex GoNameRegex = new Regex(@"^  m_Name:\s*(.*?)\s*$", RegexOptions.Compiled);
        private static readonly Regex MbGoRegex = new Regex(@"^  m_GameObject:\s*\{fileID:\s*(-?\d+)", RegexOptions.Compiled);
        private static readonly Regex MbScriptRegex = new Regex(@"^  m_Script:\s*\{fileID:\s*(-?\d+)(?:,\s*guid:\s*([0-9a-fA-F]{32}))?", RegexOptions.Compiled);
        private static readonly Regex HashIfRegex = new Regex(@"^#\s*if\s+(.+)$", RegexOptions.Compiled);
        private static readonly Regex HashElifRegex = new Regex(@"^#\s*elif\s+(.+)$", RegexOptions.Compiled);
        private static readonly Regex HashElseRegex = new Regex(@"^#\s*else\b", RegexOptions.Compiled);
        private static readonly Regex HashEndifRegex = new Regex(@"^#\s*endif\b", RegexOptions.Compiled);
        private static readonly Regex WhitespaceCollapseRegex = new Regex(@"\s+", RegexOptions.Compiled);

        internal static List<string> DiscoverModuleRoots()
        {
            var modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string guid in AssetDatabase.FindAssets("ModuleConfigAsset", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!string.IsNullOrEmpty(path) && path.EndsWith("/ModuleConfigAsset.asset", StringComparison.OrdinalIgnoreCase))
                    modules.Add(Path.GetDirectoryName(path).Replace('\\', '/'));
            }
            if (AssetDatabase.IsValidFolder("Assets/Modules"))
            {
                foreach (string sub in AssetDatabase.GetSubFolders("Assets/Modules"))
                    modules.Add(sub.Replace('\\', '/'));
            }
            var sorted = new List<string>(modules);
            sorted.Sort(StringComparer.OrdinalIgnoreCase);
            return sorted;
        }

        private static string ResolveOwningModule(string assetPath, List<string> modules)
        {
            if (string.IsNullOrEmpty(assetPath)) return "";
            string best = "";
            foreach (string mod in modules)
            {
                if ((string.Equals(assetPath, mod, StringComparison.OrdinalIgnoreCase)
                    || assetPath.StartsWith(mod + "/", StringComparison.OrdinalIgnoreCase))
                    && mod.Length > best.Length)
                {
                    best = mod;
                }
            }
            return best;
        }

        private static bool IsBusinessScriptPath(string scriptPath)
        {
            if (string.IsNullOrEmpty(scriptPath)
                || !scriptPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                || !scriptPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                return false;
            string low = "/" + scriptPath.ToLowerInvariant();
            foreach (string seg in SharedScriptSegments)
            {
                if (low.Contains(seg)) return false;
            }
            return true;
        }

        private static void CollectPrefabFacts(AuditFacts facts, int maxObjects, List<string> warnings, string moduleFilter, string prefabFilter)
        {
            var modules = DiscoverModuleRoots();
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(prefabFilter))
            {
                string normalized = prefabFilter.Replace('\\', '/').Trim();
                if (normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                    && !normalized.Contains("..")
                    && normalized.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
                    && File.Exists(Path.Combine(Path.GetFullPath(Path.Combine(Application.dataPath, "..")), normalized)))
                {
                    candidates.Add(normalized);
                }
                else
                {
                    warnings.Add("指定的 Prefab 不存在或不在 Assets 下: " + prefabFilter);
                }
            }
            else
            {
                string searchRoot = !string.IsNullOrEmpty(moduleFilter) && AssetDatabase.IsValidFolder(moduleFilter.TrimEnd('/'))
                    ? moduleFilter.TrimEnd('/')
                    : "Assets";
                foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { searchRoot }))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                    string low = "/" + path.ToLowerInvariant();
                    if (searchRoot == "Assets" && (low.Contains("/xyhubtools/") || low.Contains("/plugins/") || low.Contains("/textmesh pro/")))
                        continue;
                    candidates.Add(path);
                }
                candidates.Sort(StringComparer.OrdinalIgnoreCase);
            }

            facts.candidateCount += candidates.Count;
            if (candidates.Count > maxObjects)
            {
                facts.truncated = true;
                candidates = candidates.GetRange(0, maxObjects);
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            var guidPathCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var directDepsCache = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            Func<string, string> resolveGuid = g =>
            {
                if (string.IsNullOrEmpty(g)) return "";
                if (!guidPathCache.TryGetValue(g, out string resolved))
                {
                    resolved = AssetDatabase.GUIDToAssetPath(g) ?? "";
                    guidPathCache[g] = resolved;
                }
                return resolved;
            };
            Func<string, string[]> getDirectDeps = assetPath =>
            {
                if (string.IsNullOrEmpty(assetPath)) return Array.Empty<string>();
                if (!directDepsCache.TryGetValue(assetPath, out string[] deps))
                {
                    deps = AssetDatabase.GetDependencies(assetPath, false) ?? Array.Empty<string>();
                    directDepsCache[assetPath] = deps;
                }
                return deps;
            };

            var result = new List<PrefabFact>(candidates.Count);
            foreach (string relPath in candidates)
            {
                string owningModule = ResolveOwningModule(relPath, modules);
                var missingNodes = new List<string>();
                var businessScripts = new List<BusinessScriptFact>();
                var crossRefs = new List<CrossModuleRefFact>();
                var danglingRefs = new List<DanglingRefFact>();
                int nodeCount = 0;
                int nestedCount = 0;

                string diskPath = Path.Combine(projectRoot, relPath);
                bool parsedFromYaml = false;
                try
                {
                    if (File.Exists(diskPath) && new FileInfo(diskPath).Length <= 16 * 1024 * 1024)
                    {
                        string[] lines = File.ReadAllLines(diskPath);
                        bool isBinary = Array.Exists(lines, line => line.IndexOf('\0') >= 0);
                        if (!isBinary)
                        {
                            parsedFromYaml = true;
                            var goNames = new Dictionary<string, string>(StringComparer.Ordinal);
                            var docs = new List<(int start, string kind, string fid)>();
                            var seenDangling = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                            for (int i = 0; i < lines.Length; i++)
                            {
                                string line = lines[i];
                                var hm = DocHeaderRegex.Match(line);
                                if (hm.Success)
                                    docs.Add((i, hm.Groups[1].Value, hm.Groups[2].Value));

                                foreach (Match m in GuidRefRegex.Matches(line))
                                {
                                    string g = m.Groups[1].Value.ToLowerInvariant();
                                    if (g.StartsWith("0000000000000000", StringComparison.Ordinal)) continue;
                                    if (string.IsNullOrEmpty(resolveGuid(g)) && seenDangling.Add(g) && danglingRefs.Count < 20)
                                        danglingRefs.Add(new DanglingRefFact { guid = g, line = i + 1 });
                                }
                            }

                            for (int d = 0; d < docs.Count; d++)
                            {
                                int end = d + 1 < docs.Count ? docs[d + 1].start : lines.Length;
                                string kind = docs[d].kind;
                                if (kind == "1001")
                                {
                                    nestedCount++;
                                }
                                else if (kind == "1")
                                {
                                    nodeCount++;
                                    for (int j = docs[d].start + 1; j < end; j++)
                                    {
                                        var nm = GoNameRegex.Match(lines[j]);
                                        if (nm.Success) { goNames[docs[d].fid] = nm.Groups[1].Value; break; }
                                    }
                                }
                            }

                            for (int d = 0; d < docs.Count; d++)
                            {
                                if (docs[d].kind != "114") continue;
                                int end = d + 1 < docs.Count ? docs[d + 1].start : lines.Length;
                                string goFid = null, scriptFid = null, scriptGuid = null;
                                int scriptLine = docs[d].start + 1;
                                for (int j = docs[d].start + 1; j < end; j++)
                                {
                                    if (goFid == null)
                                    {
                                        var mg = MbGoRegex.Match(lines[j]);
                                        if (mg.Success) goFid = mg.Groups[1].Value;
                                    }
                                    if (scriptFid == null)
                                    {
                                        var ms = MbScriptRegex.Match(lines[j]);
                                        if (ms.Success)
                                        {
                                            scriptFid = ms.Groups[1].Value;
                                            scriptGuid = ms.Groups[2].Success ? ms.Groups[2].Value.ToLowerInvariant() : null;
                                            scriptLine = j + 1;
                                        }
                                    }
                                }
                                string nodeName = (goFid != null && goNames.TryGetValue(goFid, out string gn)) ? gn : "(PrefabInstance/Root)";
                                if (scriptFid == "0" || (scriptFid != null && string.IsNullOrEmpty(scriptGuid)))
                                {
                                    if (missingNodes.Count < 20) missingNodes.Add(nodeName);
                                }
                                else if (!string.IsNullOrEmpty(scriptGuid) && !scriptGuid.StartsWith("0000000000000000", StringComparison.Ordinal))
                                {
                                    string scriptPath = resolveGuid(scriptGuid);
                                    if (string.IsNullOrEmpty(scriptPath))
                                    {
                                        if (missingNodes.Count < 20) missingNodes.Add(nodeName);
                                    }
                                    else if (IsBusinessScriptPath(scriptPath) && businessScripts.Count < 20)
                                    {
                                        businessScripts.Add(new BusinessScriptFact { node = nodeName, script = scriptPath, line = scriptLine });
                                    }
                                }
                            }
                        }
                    }
                    else
                    {
                        warnings.Add("无法扫描文本内容，Prefab 超过 16 MiB 或不存在 " + relPath);
                    }
                }
                catch (Exception ex)
                {
                    warnings.Add("解析 Prefab 文本失败 " + relPath + ": " + ex.Message);
                }

                // 仅当为二进制序列化 Prefab 时才回退到 LoadPrefabContents
                if (!parsedFromYaml)
                {
                    GameObject root = null;
                    try
                    {
                        root = PrefabUtility.LoadPrefabContents(relPath);
                        if (root != null)
                        {
                            var transforms = root.GetComponentsInChildren<Transform>(true);
                            nodeCount = transforms.Length;
                            foreach (var tr in transforms)
                            {
                                var go = tr.gameObject;
                                if (go != root && PrefabUtility.IsAnyPrefabInstanceRoot(go))
                                    nestedCount++;

                                foreach (var comp in go.GetComponents<Component>())
                                {
                                    if (comp == null)
                                    {
                                        if (missingNodes.Count < 20)
                                            missingNodes.Add(GetRelativeNodePath(root.transform, tr));
                                        continue;
                                    }
                                    var mb = comp as MonoBehaviour;
                                    if (mb == null) continue;
                                    var monoScript = MonoScript.FromMonoBehaviour(mb);
                                    string scriptPath = monoScript != null ? AssetDatabase.GetAssetPath(monoScript) : "";
                                    if (IsBusinessScriptPath(scriptPath) && businessScripts.Count < 20)
                                    {
                                        businessScripts.Add(new BusinessScriptFact
                                        {
                                            node = GetRelativeNodePath(root.transform, tr),
                                            script = scriptPath,
                                            line = 0,
                                        });
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        warnings.Add("检查二进制 Prefab 失败 " + relPath + ": " + ex.Message);
                        continue;
                    }
                    finally
                    {
                        if (root != null) PrefabUtility.UnloadPrefabContents(root);
                    }
                }

                // 检查跨点位依赖（使用缓存的非递归直接依赖 BFS，最大深度 3，避免重复遍历全图）
                if (!string.IsNullOrEmpty(owningModule))
                {
                    var seenCross = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var visitedDeps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { relPath };
                    var queue = new Queue<(string path, int depth)>();
                    queue.Enqueue((relPath, 0));

                    while (queue.Count > 0 && crossRefs.Count < 20 && visitedDeps.Count < 1024)
                    {
                        var (cur, depth) = queue.Dequeue();
                        if (depth >= 3) continue;
                        foreach (string dep in getDirectDeps(cur))
                        {
                            if (string.IsNullOrEmpty(dep) || !dep.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (!visitedDeps.Add(dep))
                                continue;
                            string depModule = ResolveOwningModule(dep, modules);
                            if (!string.IsNullOrEmpty(depModule)
                                && !string.Equals(depModule, owningModule, StringComparison.OrdinalIgnoreCase)
                                && seenCross.Add(dep) && crossRefs.Count < 20)
                            {
                                crossRefs.Add(new CrossModuleRefFact
                                {
                                    guid = AssetDatabase.AssetPathToGUID(dep) ?? "",
                                    targetPath = dep,
                                    targetModule = depModule,
                                    line = 0,
                                });
                            }
                            if (depth + 1 < 3 && IsExpandableAssetPath(dep))
                                queue.Enqueue((dep, depth + 1));
                        }
                    }
                }

                result.Add(new PrefabFact
                {
                    path = relPath,
                    modulePath = owningModule,
                    nodeCount = nodeCount,
                    nestedPrefabCount = nestedCount,
                    missingScripts = missingNodes.Count,
                    missingScriptNodes = missingNodes.ToArray(),
                    businessScriptCount = businessScripts.Count,
                    businessScripts = businessScripts.ToArray(),
                    crossModuleRefCount = crossRefs.Count,
                    crossModuleRefs = crossRefs.ToArray(),
                    danglingRefCount = danglingRefs.Count,
                    danglingRefs = danglingRefs.ToArray(),
                });
            }

            facts.prefabs = result.ToArray();
            facts.prefabCount = result.Count;
        }

        private static bool IsExpandableAssetPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".prefab" || ext == ".mat" || ext == ".controller" || ext == ".anim"
                || ext == ".overridecontroller" || ext == ".playable" || ext == ".asset";
        }

        private static string GetRelativeNodePath(Transform root, Transform node)
        {
            if (node == root) return root.name;
            var stack = new Stack<string>();
            for (var cur = node; cur != null && cur != root; cur = cur.parent)
                stack.Push(cur.name);
            return root.name + "/" + string.Join("/", stack);
        }

        private static void CollectRokidScriptFacts(AuditFacts facts, int maxObjects, List<string> warnings, string moduleFilter)
        {
            string searchRoot = !string.IsNullOrEmpty(moduleFilter) && AssetDatabase.IsValidFolder(moduleFilter.TrimEnd('/'))
                ? moduleFilter.TrimEnd('/')
                : "Assets";
            var scripts = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:MonoScript", new[] { searchRoot }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (IsBusinessScriptPath(path))
                    scripts.Add(path);
            }
            scripts.Sort(StringComparer.OrdinalIgnoreCase);
            facts.candidateCount += scripts.Count;
            if (scripts.Count > maxObjects)
            {
                facts.truncated = true;
                scripts = scripts.GetRange(0, maxObjects);
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            var result = new List<RokidScriptFact>(scripts.Count);
            foreach (string rel in scripts)
            {
                try
                {
                    string diskPath = Path.Combine(projectRoot, rel);
                    if (!File.Exists(diskPath) || new FileInfo(diskPath).Length > 2 * 1024 * 1024) throw new IOException("脚本不存在或超过 2 MiB");
                    string raw = File.ReadAllText(diskPath, Encoding.UTF8);
                    result.Add(InspectRokidScript(rel, raw));
                }
                catch (Exception ex)
                {
                    warnings.Add("读取脚本失败 " + rel + ": " + ex.Message);
                }
            }
            facts.rokidScripts = result.ToArray();
            facts.rokidScriptCount = result.Count;
        }

        internal static RokidScriptFact InspectRokidScript(string relPath, string sourceText)
        {
            string masked = StringOrCommentRegex.Replace(sourceText, m => NonNewlineRegex.Replace(m.Value, " "));
            string[] lines = masked.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            var macroStack = new Stack<string>();
            var unguarded = new List<SdkCallFact>();
            var subs = new Dictionary<string, List<KeyValuePair<int, string>>>(StringComparer.Ordinal);
            var unsubs = new Dictionary<string, List<KeyValuePair<int, string>>>(StringComparer.Ordinal);

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (string.IsNullOrEmpty(line)) continue;
                int lineNo = i + 1;

                if (line.StartsWith("#", StringComparison.Ordinal))
                {
                    var mIf = HashIfRegex.Match(line);
                    if (mIf.Success) { macroStack.Push(WhitespaceCollapseRegex.Replace(mIf.Groups[1].Value.Trim(), " ")); continue; }
                    var mElif = HashElifRegex.Match(line);
                    if (mElif.Success && macroStack.Count > 0)
                    {
                        string prev = macroStack.Pop();
                        macroStack.Push("!(" + prev + ") && (" + WhitespaceCollapseRegex.Replace(mElif.Groups[1].Value.Trim(), " ") + ")");
                        continue;
                    }
                    if (HashElseRegex.IsMatch(line) && macroStack.Count > 0)
                    {
                        macroStack.Push("!(" + macroStack.Pop() + ")");
                        continue;
                    }
                    if (HashEndifRegex.IsMatch(line) && macroStack.Count > 0)
                    {
                        macroStack.Pop();
                        continue;
                    }
                    continue;
                }

                if (line.StartsWith("using ", StringComparison.Ordinal) || line.StartsWith("namespace ", StringComparison.Ordinal))
                    continue;

                string sig = macroStack.Count > 0 ? string.Join(" && ", ReverseArray(macroStack)) : "<none>";
                if (!HasAndroidOrEditorGuard(macroStack))
                {
                    var mSdk = RokidSdkRegex.Match(line);
                    if (mSdk.Success && unguarded.Count < 20)
                        unguarded.Add(new SdkCallFact { line = lineNo, symbol = mSdk.Value, macro = sig });
                }

                foreach (Match ms in SubRegex.Matches(line))
                {
                    string target = ms.Groups[1].Value;
                    if (!subs.TryGetValue(target, out var list)) subs[target] = list = new List<KeyValuePair<int, string>>();
                    list.Add(new KeyValuePair<int, string>(lineNo, sig));
                }
                foreach (Match mu in UnsubRegex.Matches(line))
                {
                    string target = mu.Groups[1].Value;
                    if (!unsubs.TryGetValue(target, out var list)) unsubs[target] = list = new List<KeyValuePair<int, string>>();
                    list.Add(new KeyValuePair<int, string>(lineNo, sig));
                }
            }

            var mismatches = new List<MacroMismatchFact>();
            foreach (var kv in subs)
            {
                if (!unsubs.TryGetValue(kv.Key, out var unsubList)) continue;
                var subMacros = UniqueSortedMacros(kv.Value);
                var unsubMacros = UniqueSortedMacros(unsubList);
                if (!ArraysEqual(subMacros, unsubMacros) && mismatches.Count < 20)
                {
                    mismatches.Add(new MacroMismatchFact
                    {
                        @event = kv.Key,
                        subscribeLines = ExtractLines(kv.Value, 8),
                        subscribeMacros = subMacros,
                        unsubscribeLines = ExtractLines(unsubList, 8),
                        unsubscribeMacros = unsubMacros,
                    });
                }
            }

            return new RokidScriptFact
            {
                path = relPath,
                unguardedSdkCallCount = unguarded.Count,
                unguardedSdkCalls = unguarded.ToArray(),
                macroMismatchCount = mismatches.Count,
                macroMismatches = mismatches.ToArray(),
            };
        }

        private static string[] ReverseArray(Stack<string> stack)
        {
            var arr = stack.ToArray();
            Array.Reverse(arr);
            return arr;
        }

        private static bool HasAndroidOrEditorGuard(Stack<string> stack)
        {
            // 若当前任意外层 #if 条件在 UNITY_ANDROID=false 且 UNITY_EDITOR=false 时严格求值为 False，
            // 说明此代码块绝不会在非 Android 且非 Editor 目标下被编译。
            foreach (string expr in stack)
            {
                if (MacroParser.EvalWhenNoAndroidOrEditor(expr) == MacroParser.TriBool.False)
                    return true;
            }
            return false;
        }

        private static class MacroParser
        {
            internal enum TriBool { False, True, Unknown }

            internal static TriBool EvalWhenNoAndroidOrEditor(string expr)
            {
                if (string.IsNullOrWhiteSpace(expr)) return TriBool.Unknown;
                try
                {
                    int pos = 0;
                    TriBool result = ParseOr(expr, ref pos);
                    SkipWs(expr, ref pos);
                    return pos == expr.Length ? result : TriBool.Unknown;
                }
                catch
                {
                    return TriBool.Unknown;
                }
            }

            private static TriBool ParseOr(string s, ref int pos)
            {
                TriBool left = ParseAnd(s, ref pos);
                while (MatchOp(s, ref pos, "||"))
                {
                    TriBool right = ParseAnd(s, ref pos);
                    if (left == TriBool.True || right == TriBool.True) left = TriBool.True;
                    else if (left == TriBool.False && right == TriBool.False) left = TriBool.False;
                    else left = TriBool.Unknown;
                }
                return left;
            }

            private static TriBool ParseAnd(string s, ref int pos)
            {
                TriBool left = ParseEq(s, ref pos);
                while (MatchOp(s, ref pos, "&&"))
                {
                    TriBool right = ParseEq(s, ref pos);
                    if (left == TriBool.False || right == TriBool.False) left = TriBool.False;
                    else if (left == TriBool.True && right == TriBool.True) left = TriBool.True;
                    else left = TriBool.Unknown;
                }
                return left;
            }

            private static TriBool ParseEq(string s, ref int pos)
            {
                TriBool left = ParseUnary(s, ref pos);
                while (true)
                {
                    bool eq = MatchOp(s, ref pos, "==");
                    bool ne = !eq && MatchOp(s, ref pos, "!=");
                    if (!eq && !ne) break;
                    TriBool right = ParseUnary(s, ref pos);
                    if (left == TriBool.Unknown || right == TriBool.Unknown) left = TriBool.Unknown;
                    else
                    {
                        bool same = left == right;
                        left = (eq ? same : !same) ? TriBool.True : TriBool.False;
                    }
                }
                return left;
            }

            private static TriBool ParseUnary(string s, ref int pos)
            {
                SkipWs(s, ref pos);
                if (pos < s.Length && s[pos] == '!' && (pos + 1 >= s.Length || s[pos + 1] != '='))
                {
                    pos++;
                    TriBool v = ParseUnary(s, ref pos);
                    if (v == TriBool.False) return TriBool.True;
                    if (v == TriBool.True) return TriBool.False;
                    return TriBool.Unknown;
                }
                return ParsePrimary(s, ref pos);
            }

            private static TriBool ParsePrimary(string s, ref int pos)
            {
                SkipWs(s, ref pos);
                if (pos >= s.Length) throw new FormatException();
                if (s[pos] == '(')
                {
                    pos++;
                    TriBool inner = ParseOr(s, ref pos);
                    SkipWs(s, ref pos);
                    if (pos >= s.Length || s[pos] != ')') throw new FormatException();
                    pos++;
                    return inner;
                }
                int start = pos;
                while (pos < s.Length && (char.IsLetterOrDigit(s[pos]) || s[pos] == '_')) pos++;
                if (pos == start) throw new FormatException();
                string ident = s.Substring(start, pos - start);
                if (ident == "UNITY_ANDROID" || ident == "UNITY_EDITOR" || ident == "false")
                    return TriBool.False;
                if (ident == "true") return TriBool.True;
                return TriBool.Unknown;
            }

            private static bool MatchOp(string s, ref int pos, string op)
            {
                SkipWs(s, ref pos);
                if (pos + op.Length <= s.Length && string.CompareOrdinal(s, pos, op, 0, op.Length) == 0)
                {
                    pos += op.Length;
                    return true;
                }
                return false;
            }

            private static void SkipWs(string s, ref int pos)
            {
                while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
            }
        }

        private static string[] UniqueSortedMacros(List<KeyValuePair<int, string>> rows)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in rows) set.Add(r.Value);
            var arr = new List<string>(set);
            arr.Sort(StringComparer.Ordinal);
            return arr.ToArray();
        }

        private static int[] ExtractLines(List<KeyValuePair<int, string>> rows, int limit)
        {
            int count = Math.Min(rows.Count, limit);
            var arr = new int[count];
            for (int i = 0; i < count; i++) arr[i] = rows[i].Key;
            return arr;
        }

        private static bool ArraysEqual(string[] a, string[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
            return true;
        }


        private static ObjectFact BuildObjectFact(GameObject go, string path)
        {
            // GetComponents<Component>() 对丢失脚本会返回 null 占位项 —— 这正是要记录的事实。
            var all = go.GetComponents<Component>();
            var list = new List<ComponentFact>(all.Length);
            int missing = 0;
            for (int i = 0; i < all.Length; i++)
            {
                var component = all[i];
                if (component == null)
                {
                    missing++;
                    list.Add(
                        new ComponentFact
                        {
                            type = "<missing>",
                            missing = true,
                            enabled = false,
                            index = i,
                        }
                    );
                    continue;
                }

                var behaviour = component as Behaviour;
                list.Add(
                    new ComponentFact
                    {
                        type = component.GetType().FullName,
                        missing = false,
                        enabled = behaviour == null || behaviour.enabled,
                        index = i,
                    }
                );
            }

            return new ObjectFact
            {
                path = path,
                active = go.activeInHierarchy,
                // 场景里引用了未注册的 tag 时 go.tag 会抛 UnityException，单对象容错
                tag = SafeTag(go),
                layer = go.layer,
                componentCount = all.Length,
                // 用官方计数做交叉校验：两个口径不一致时，规则里以 missingScripts 为准
                missingScripts = missing,
                components = list.ToArray(),
            };
        }

        // ═══════════════════════════════════════════════════════════════
        //  规则包读取（只读原文，不解析）
        // ═══════════════════════════════════════════════════════════════

        internal static List<RulePackFact> LoadRulePacks(List<string> warnings)
        {
            var result = new List<RulePackFact>();
            string rulesRoot;
            try
            {
                rulesRoot = ResolveRulesRoot();
            }
            catch (Exception ex)
            {
                warnings.Add("无法定位规则包目录: " + ex.Message);
                return result;
            }

            if (rulesRoot == null || !Directory.Exists(rulesRoot))
            {
                warnings.Add("规则包目录不存在: " + (rulesRoot ?? "(未解析)"));
                return result;
            }

            foreach (string packDir in Directory.GetDirectories(rulesRoot))
            {
                string file = Path.Combine(packDir, "rules.json");
                if (!File.Exists(file))
                    continue;
                try
                {
                    result.Add(
                        new RulePackFact
                        {
                            name = Path.GetFileName(packDir),
                            path = file.Replace('\\', '/'),
                            json = File.ReadAllText(file, Encoding.UTF8),
                        }
                    );
                }
                catch (Exception ex)
                {
                    warnings.Add("读取规则包失败 " + file + ": " + ex.Message);
                }
            }

            if (result.Count == 0)
                warnings.Add("未找到任何 rules.json（应在 Agent~/rules/<pack>/rules.json）");
            return result;
        }

        /// <summary>
        /// 优先按包的实际安装位置解析（UPM 安装时在缓存目录），
        /// 找不到再退回内嵌路径，最后退回工程内 Assets 路径。
        /// </summary>
        private static string ResolveRulesRoot()
        {
            try
            {
                var info = PackageInfo.FindForAssembly(typeof(AuditService).Assembly);
                if (info != null && !string.IsNullOrEmpty(info.resolvedPath))
                {
                    string path = Path.Combine(info.resolvedPath, "Agent~", "rules");
                    if (Directory.Exists(path))
                        return path;
                }
            }
            catch
            {
                // 包信息不可用时继续走后面的兜底
            }

            string embedded = Path.Combine(Application.dataPath, "XYHubTools", "Agent~", "rules");
            return embedded;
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
    }
}
