using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.ArtWorkbench
{
    public enum ArtAssetCategory
    {
        All,
        Prefab,
        Model,
        Fx,
        Ui,
        Material,
        Animation,
        Audio
    }

    [Serializable]
    public sealed class ArtItem
    {
        public string guid, hash, name, kind, hints, assetPath;
        public ArtAssetCategory category;
        public bool fx;
        public bool placeable;
        public int particles;
        public float span;

        public GameObject LoadChecked(string folderGuid)
        {
            if (!placeable)
                throw new InvalidOperationException(name + " 不是可摆放的预制体或模型。");
            string folder = ArtCatalog.Folder(AssetDatabase.GUIDToAssetPath(folderGuid));
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!path.StartsWith(folder + "/", StringComparison.Ordinal) || !File.Exists(path)
                || AssetDatabase.AssetPathToGUID(path) != guid || !ArtCatalog.IsLocal(path))
                throw new InvalidOperationException("素材已移出所选目录或丢失，请重新扫描。");
            if (AssetDatabase.GetAssetDependencyHash(path).ToString() != hash)
                throw new InvalidOperationException(name + " 或其依赖已变动，请重新扫描。");
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!root)
                throw new InvalidOperationException(name + " 加载失败，请重新扫描。");
            return root;
        }
    }

    [Serializable]
    public sealed class ArtCatalog
    {
        public string folderGuid, folderPath, summary;
        public int total, excluded;
        public List<ArtItem> items = new List<ArtItem>();
        public List<ArtItem> extraAssets = new List<ArtItem>();
        const int MaxCandidates = 160;
        const int MaxFiles = 10000;

        internal static bool IsLocal(string path)
        {
            try
            {
                for (string p = path; !string.IsNullOrEmpty(p) && p != "Assets";)
                {
                    if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) return false;
                    int slash = p.LastIndexOf('/');
                    if (slash < 0) return false;
                    p = p.Substring(0, slash);
                }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static string Folder(string raw)
        {
            var path = (raw ?? "").Replace('\\', '/').TrimEnd('/');
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) || path.Split('/').Any(s => s == "" || s == "." || s == "..")
                || !AssetDatabase.IsValidFolder(path) || !IsLocal(path))
                throw new InvalidOperationException("请选择 Assets 下的实际素材子目录。");
            return path;
        }

        public static ArtCatalog Scan(string folderPath)
        {
            var folder = Folder(folderPath);
            var result = new ArtCatalog
            {
                folderGuid = AssetDatabase.AssetPathToGUID(folder),
                folderPath = folder
            };
            var ids = AssetDatabase.FindAssets("", new[] { folder });
            if (ids.Length > MaxFiles)
                throw new InvalidOperationException("目录超过 10000 个条目，请选较小的子目录。");

            var types = new Dictionary<string, int>();
            var skipped = new Dictionary<string, int>();
            var candidates = new List<string>();
            void Count(Dictionary<string, int> groups, string key)
                => groups[key] = groups.TryGetValue(key, out int count) ? count + 1 : 1;

            foreach (var id in ids.Distinct(StringComparer.Ordinal))
            {
                string path = AssetDatabase.GUIDToAssetPath(id);
                if (!path.StartsWith(folder + "/", StringComparison.Ordinal) || AssetDatabase.IsValidFolder(path)) continue;
                result.total++;
                var type = AssetDatabase.GetMainAssetTypeAtPath(path);
                if (type == typeof(GameObject))
                {
                    Count(types, path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ? "预制体" : "模型");
                    candidates.Add(id);
                }
                else if (type == typeof(Material))
                {
                    Count(types, "材质");
                    result.extraAssets.Add(MakeExtra(id, path, "材质", ArtAssetCategory.Material));
                }
                else if (type == typeof(AnimationClip))
                {
                    Count(types, "动画");
                    result.extraAssets.Add(MakeExtra(id, path, "动画", ArtAssetCategory.Animation));
                }
                else if (type == typeof(AudioClip))
                {
                    Count(types, "音频");
                    result.extraAssets.Add(MakeExtra(id, path, "音频", ArtAssetCategory.Audio));
                }
                else if (type != null && typeof(Texture).IsAssignableFrom(type)) Count(types, "贴图");
                else Count(types, "其他");
            }

            if (candidates.Count > 1200)
                throw new InvalidOperationException("预制体和模型超过 1200 个，请选较小的子目录。");

            foreach (var id in candidates)
            {
                string path = AssetDatabase.GUIDToAssetPath(id);
                if (!IsLocal(path)) { Count(skipped, "链接或不可读"); continue; }
                try
                {
                    var item = Inspect(path, id, out _, out var why);
                    if (item == null) Count(skipped, why);
                    else result.items.Add(item);
                }
                catch (UnityException) { Count(skipped, "无法加载"); }
            }

            result.items = result.items
                .OrderBy(i => i.category == ArtAssetCategory.Ui ? 2 : i.category == ArtAssetCategory.Model ? 1 : 0)
                .ThenBy(i => i.name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.guid, StringComparer.Ordinal)
                .ToList();

            if (result.items.Count > MaxCandidates)
            {
                skipped["超出候选上限"] = result.items.Count - MaxCandidates;
                result.items.RemoveRange(MaxCandidates, result.items.Count - MaxCandidates);
            }
            result.excluded = candidates.Count - result.items.Count;

            string Describe(Dictionary<string, int> groups) => string.Join("，", groups.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => p.Key + " " + p.Value));
            result.summary = $"共 {result.total} 个文件，可摆放 {result.items.Count} 项，辅助资源 {result.extraAssets.Count} 项";
            if (types.Count > 0) result.summary += "\n" + Describe(types);
            if (result.excluded > 0) result.summary += "\n跳过 " + result.excluded + " 项（" + Describe(skipped) + "）";
            if (result.items.Count == 0 && result.extraAssets.Count == 0)
                result.summary += "\n请选择包含模型、预制体、特效、UI、材质、动画或音频的目录。";
            return result;
        }

        static ArtItem MakeExtra(string guid, string path, string kind, ArtAssetCategory cat)
        {
            return new ArtItem
            {
                guid = guid,
                hash = AssetDatabase.GetAssetDependencyHash(path).ToString(),
                name = Label(Path.GetFileNameWithoutExtension(path), 40),
                kind = kind,
                category = cat,
                assetPath = path,
                placeable = false,
                hints = Path.GetExtension(path).TrimStart('.').ToUpperInvariant()
            };
        }

        static string Label(string name, int limit)
        {
            var b = new StringBuilder();
            foreach (char c in name ?? "")
            {
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == ' ' || c == '(' || c == ')' || c == '.') b.Append(c);
                if (b.Length >= limit) break;
            }
            return b.ToString().Trim();
        }

        static bool Visible(Transform child, Transform root)
        {
            for (var t = child; t && t != root; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }

        /// <summary>
        /// 放宽旧版 QinStudio 的过度过滤：允许包含 UI、Light、Audio、MonoBehaviour 的正常美术预制体进入素材库，
        /// 仅跳过丢失脚本或完全无可见内容的资产，并自动归类为 3D/预制体/粒子特效/UI预制体。
        /// </summary>
        internal static ArtItem Inspect(string path, string id, out GameObject root, out string why)
        {
            why = "无法加载";
            root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!root) return null;
            var type = PrefabUtility.GetPrefabAssetType(root);
            if (type != PrefabAssetType.Regular && type != PrefabAssetType.Variant && type != PrefabAssetType.Model)
            { why = "无效预制体"; return null; }

            var components = root.GetComponentsInChildren<Component>(true);
            if (components.Length > 6000) { why = "层级过大"; return null; }

            int meshCount = 0, visibleFx = 0, systems = 0, uiCount = 0, scriptCount = 0;
            long maxParticles = 0;
            bool loops = false, hasGeometry = false, hasErrorMat = false;
            Bounds bounds = default;
            var names = new List<string>();

            foreach (var c in components)
            {
                if (!c) { why = "脚本丢失"; return null; }
                if (c is RectTransform || c is Canvas || c is CanvasRenderer)
                {
                    if (c is CanvasRenderer || c is Canvas) uiCount++;
                    continue;
                }
                if (c is ParticleSystem ps)
                {
                    systems++;
                    var main = ps.main;
                    maxParticles += main.maxParticles;
                    if (systems > 64 || main.maxParticles > 20000 || maxParticles > 50000)
                    { why = "粒子预算过高"; return null; }
                    if (Visible(c.transform, root.transform)) loops |= main.loop;
                    continue;
                }
                if (c is Renderer r)
                {
                    if (!r.enabled || !Visible(r.transform, root.transform)) continue;
                    var mats = r.sharedMaterials;
                    if (mats.Length == 0 || mats.Any(m => !m || !m.shader || m.shader.name == "Hidden/InternalErrorShader"))
                        hasErrorMat = true;
                    if (names.Count < 3 && r.gameObject != root)
                    {
                        string n = Label(r.name, 15);
                        if (n != "" && !names.Contains(n)) names.Add(n);
                    }
                    if (r is ParticleSystemRenderer pr)
                    {
                        var psRoot = r.GetComponent<ParticleSystem>();
                        if (!psRoot) continue;
                        if (pr.renderMode != ParticleSystemRenderMode.None || psRoot.trails.enabled) visibleFx++;
                        continue;
                    }
                    Bounds local;
                    if (r is MeshRenderer)
                    {
                        var filter = r.GetComponent<MeshFilter>();
                        if (!filter || !filter.sharedMesh) continue;
                        local = filter.sharedMesh.bounds;
                    }
                    else if (r is SkinnedMeshRenderer skin)
                    {
                        if (!skin.sharedMesh) continue;
                        local = skin.localBounds;
                    }
                    else if (r is SpriteRenderer sr)
                    {
                        if (!sr.sprite) continue;
                        local = sr.sprite.bounds;
                    }
                    else continue;

                    Matrix4x4 world = r.transform.localToWorldMatrix;
                    for (int mask = 0; mask < 8; mask++)
                    {
                        var corner = new Vector3(
                            (mask & 1) == 0 ? local.min.x : local.max.x,
                            (mask & 2) == 0 ? local.min.y : local.max.y,
                            (mask & 4) == 0 ? local.min.z : local.max.z);
                        var p = world.MultiplyPoint3x4(corner);
                        if (!hasGeometry) { bounds = new Bounds(p, Vector3.zero); hasGeometry = true; }
                        else bounds.Encapsulate(p);
                    }
                    meshCount++;
                }
                else if (c is MonoBehaviour)
                {
                    scriptCount++;
                }
            }

            float span = hasGeometry ? Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z) : 0f;
            bool isUi = uiCount > 0 && meshCount == 0 && visibleFx == 0;
            bool isFx = visibleFx > 0;
            if (!isUi && !isFx && (float.IsNaN(span) || float.IsInfinity(span) || span < .000001f))
            { why = "无可见几何或粒子"; return null; }

            ArtAssetCategory cat = isUi ? ArtAssetCategory.Ui
                : isFx ? ArtAssetCategory.Fx
                : type == PrefabAssetType.Model ? ArtAssetCategory.Model
                : ArtAssetCategory.Prefab;

            string kindStr = isUi ? "UI预制体" : isFx ? "粒子特效" : type == PrefabAssetType.Model ? "模型" : "预制体";
            var descParts = new List<string>();
            if (isUi) descParts.Add("UI节点 " + uiCount);
            else if (isFx) descParts.Add(loops ? "循环粒子" : "单次粒子");
            else descParts.Add("网格 " + meshCount);
            if (scriptCount > 0) descParts.Add("含组件");
            if (hasErrorMat) descParts.Add("需查材质");
            if (names.Count > 0) descParts.Add(string.Join(" ", names));

            return new ArtItem
            {
                guid = id,
                hash = AssetDatabase.GetAssetDependencyHash(path).ToString(),
                name = Label(root.name, 40),
                kind = kindStr,
                category = cat,
                assetPath = path,
                fx = isFx,
                placeable = !isUi,
                particles = systems,
                span = span,
                hints = Label(string.Join(" · ", descParts), 56)
            };
        }
    }
}
