using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Video;

namespace Framework.XYEditor.AssetPipeline
{
    public enum AssetBudgetKind
    {
        Texture,
        Video,
        ModelMaterial,
    }

    public sealed class AssetBudgetIssue
    {
        public AssetBudgetKind Kind;
        public string Guid;
        public string AssetPath;
        public string DiskPath;
        public string Summary;
        public long FileBytes;
        public bool Selected = true;
    }

    public sealed class AssetBudgetScanResult
    {
        public string RootFolder;
        public int ScannedTextures;
        public int ScannedVideos;
        public int ScannedModels;
        public long TotalOverBudgetBytes;
        public readonly List<AssetBudgetIssue> Issues = new List<AssetBudgetIssue>();
    }

    public static class AssetBudgetSettings
    {
        private const string PrefMaxTexKb = "XYAssetBudget_MaxTexKB";
        private const string PrefMaxTexDim = "XYAssetBudget_MaxTexDim";
        private const string PrefMaxVideoMb = "XYAssetBudget_MaxVideoMB";
        private const string PrefMaxVideoDim = "XYAssetBudget_MaxVideoDim";
        private const string PrefCheckModels = "XYAssetBudget_CheckModels";
        private const string PrefImportWarn = "XYAssetBudget_ImportWarn";

        public static int MaxTextureSizeKB
        {
            get => EditorPrefs.GetInt(PrefMaxTexKb, 1024);
            set => EditorPrefs.SetInt(PrefMaxTexKb, Mathf.Max(64, value));
        }

        public static int MaxTextureDimension
        {
            get => EditorPrefs.GetInt(PrefMaxTexDim, 2048);
            set => EditorPrefs.SetInt(PrefMaxTexDim, Mathf.Max(256, value));
        }

        public static int MaxVideoSizeMB
        {
            get => EditorPrefs.GetInt(PrefMaxVideoMb, 20);
            set => EditorPrefs.SetInt(PrefMaxVideoMb, Mathf.Max(1, value));
        }

        public static int MaxVideoDimension
        {
            get => EditorPrefs.GetInt(PrefMaxVideoDim, 1920);
            set => EditorPrefs.SetInt(PrefMaxVideoDim, Mathf.Max(320, value));
        }

        public static bool CheckModelMaterials
        {
            get => EditorPrefs.GetBool(PrefCheckModels, true);
            set => EditorPrefs.SetBool(PrefCheckModels, value);
        }

        public static bool EnableImportWarning
        {
            get => EditorPrefs.GetBool(PrefImportWarn, true);
            set => EditorPrefs.SetBool(PrefImportWarn, value);
        }
    }

    internal static class AssetBudgetScanner
    {
        private static readonly HashSet<string> TextureExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".tga", ".tif", ".tiff", ".bmp"
        };

        private static readonly HashSet<string> VideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mov", ".m4v", ".avi", ".webm"
        };

        private static readonly HashSet<string> ModelExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".fbx", ".obj", ".blend", ".dae", ".gltf", ".glb"
        };

        internal static string ResolveFolder(string folder)
        {
            string root = (folder ?? "").Trim().Replace('\\', '/').TrimEnd('/');
            if ((root != "Assets" && !root.StartsWith("Assets/", StringComparison.Ordinal)) ||
                root.Contains("..") || !AssetDatabase.IsValidFolder(root))
                throw new ArgumentException("请选择有效的 Assets 目录。扫描全工程请明确填写 Assets。");
            return root;
        }

        public static AssetBudgetScanResult Scan(string folder)
        {
            string searchRoot = ResolveFolder(folder);
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

            var result = new AssetBudgetScanResult { RootFolder = searchRoot };
            long maxTexBytes = (long)AssetBudgetSettings.MaxTextureSizeKB * 1024L;
            int maxTexDim = AssetBudgetSettings.MaxTextureDimension;
            long maxVidBytes = (long)AssetBudgetSettings.MaxVideoSizeMB * 1024L * 1024L;
            int maxVidDim = AssetBudgetSettings.MaxVideoDimension;

            foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { searchRoot }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (ShouldSkip(searchRoot, path)) continue;
                string ext = Path.GetExtension(path);
                if (!TextureExts.Contains(ext)) continue;

                string disk = Path.Combine(projectRoot, path);
                if (!File.Exists(disk)) continue;
                result.ScannedTextures++;

                long bytes = new FileInfo(disk).Length;
                int w = 0, h = 0;
                var texImporter = AssetImporter.GetAtPath(path) as TextureImporter;
                if (texImporter != null)
                {
                    texImporter.GetSourceTextureWidthAndHeight(out w, out h);
                }
                else
                {
                    var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                    if (tex != null) { w = tex.width; h = tex.height; }
                }
                bool overSize = bytes > maxTexBytes;
                bool overDim = w > maxTexDim || h > maxTexDim;

                if (overSize || overDim)
                {
                    result.TotalOverBudgetBytes += bytes;
                    result.Issues.Add(new AssetBudgetIssue
                    {
                        Kind = AssetBudgetKind.Texture,
                        Guid = guid,
                        AssetPath = path,
                        DiskPath = disk,
                        FileBytes = bytes,
                        Summary = $"{w}x{h} · {FormatBytes(bytes)}（阈值: {maxTexDim}px / {AssetBudgetSettings.MaxTextureSizeKB} KB）",
                    });
                }
            }

            foreach (string guid in AssetDatabase.FindAssets("t:VideoClip", new[] { searchRoot }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (ShouldSkip(searchRoot, path)) continue;
                string ext = Path.GetExtension(path);
                if (!VideoExts.Contains(ext)) continue;

                string disk = Path.Combine(projectRoot, path);
                if (!File.Exists(disk)) continue;
                result.ScannedVideos++;

                long bytes = new FileInfo(disk).Length;
                var clip = AssetDatabase.LoadAssetAtPath<VideoClip>(path);
                int w = clip != null ? (int)clip.width : 0;
                int h = clip != null ? (int)clip.height : 0;
                if (bytes > maxVidBytes || w > maxVidDim || h > maxVidDim)
                {
                    result.TotalOverBudgetBytes += bytes;
                    result.Issues.Add(new AssetBudgetIssue
                    {
                        Kind = AssetBudgetKind.Video,
                        Guid = guid,
                        AssetPath = path,
                        DiskPath = disk,
                        FileBytes = bytes,
                        Summary = $"{w}x{h} · {FormatBytes(bytes)}（阈值: {maxVidDim}px / {AssetBudgetSettings.MaxVideoSizeMB} MB）",
                    });
                }
            }

            if (AssetBudgetSettings.CheckModelMaterials)
            {
                foreach (string guid in AssetDatabase.FindAssets("t:Model", new[] { searchRoot }))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (ShouldSkip(searchRoot, path)) continue;
                    if (!ModelExts.Contains(Path.GetExtension(path))) continue;
                    string disk = Path.Combine(projectRoot, path);
                    if (!File.Exists(disk)) continue;
                    result.ScannedModels++;

                    var importer = AssetImporter.GetAtPath(path) as ModelImporter;
                    if (importer == null) continue;
                    string reason = EvaluateModelMaterialIssue(path, importer);
                    if (!string.IsNullOrEmpty(reason))
                    {
                        result.Issues.Add(new AssetBudgetIssue
                        {
                            Kind = AssetBudgetKind.ModelMaterial,
                            Guid = guid,
                            AssetPath = path,
                            DiskPath = disk,
                            FileBytes = new FileInfo(disk).Length,
                            Summary = reason,
                        });
                    }
                }
            }

            result.Issues.Sort((a, b) => b.FileBytes.CompareTo(a.FileBytes));
            return result;
        }

        private static string EvaluateModelMaterialIssue(string path, ModelImporter importer)
        {
            if (importer.materialImportMode == ModelImporterMaterialImportMode.None)
                return "ModelImporter 未导入材质 (Material Import Mode = None)";

            if (importer.materialLocation == ModelImporterMaterialLocation.InPrefab)
            {
                string dir = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
                string matsDir = dir + "/Materials";
                if (!AssetDatabase.IsValidFolder(matsDir))
                    return "材质仍内嵌在模型中（未提取到同级 Materials/ 目录）";
            }

            var mainGo = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (mainGo != null)
            {
                int nullMats = 0;
                foreach (var r in mainGo.GetComponentsInChildren<Renderer>(true))
                {
                    foreach (var mat in r.sharedMaterials)
                    {
                        if (mat && AssetDatabase.GetAssetPath(mat) == path) return "模型仍引用内嵌材质";
                        if (mat == null || (mat.shader != null && mat.shader.name == "Hidden/InternalErrorShader"))
                            nullMats++;
                    }
                }
                if (nullMats > 0)
                    return $"存在 {nullMats} 个缺失或 Error Shader 材质槽";
            }
            return null;
        }

        private static bool ShouldSkip(string root, string path)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                return true;
            string low = "/" + path.ToLowerInvariant();
            if (low.Contains("/compressed/") || low.Contains("/texturebackups/")) return true;
            if (!string.Equals(root, "Assets", StringComparison.OrdinalIgnoreCase))
                return false;
            return low.Contains("/xyhubtools/") || low.Contains("/plugins/") || low.Contains("/textmesh pro/");
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024.0) return kb.ToString("0.0") + " KB";
            return (kb / 1024.0).ToString("0.00") + " MB";
        }
    }
}
