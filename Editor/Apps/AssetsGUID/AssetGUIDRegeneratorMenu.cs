#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace D.Tools
{
    public class AssetGUIDRegeneratorMenu
    {
        public const string Version = "1.0.4";

        [MenuItem("Assets/XY Hub Tools/Regenerate GUIDs/Files Only", true)]
        public static bool RegenerateGUID_Validation()
        {
            return DoValidation();
        }

        [MenuItem("Assets/XY Hub Tools/Regenerate GUIDs/Files and Folders", true)]
        public static bool RegenerateGUIDWithFolders_Validation()
        {
            return DoValidation();
        }

        private static bool DoValidation()
        {
            var selected = Selection.assetGUIDs;
            if (selected == null || selected.Length == 0)
                return false;

            // 任一选中项 GUID 无效即禁用菜单（原实现只保留最后一个的结果）
            foreach (var guid in selected)
            {
                if (string.IsNullOrEmpty(guid) || guid == "0")
                    return false;
            }
            return true;
        }

        [MenuItem("Assets/XY Hub Tools/Regenerate GUIDs/Files Only")]
        public static void RegenerateGUID_Implementation()
        {
            DoImplementation(false);
        }

        [MenuItem("Assets/XY Hub Tools/Regenerate GUIDs/Files and Folders")]
        public static void RegenerateGUIDWithFolders_Implementation()
        {
            DoImplementation(true);
        }

        private static void DoImplementation(bool includeFolders)
        {
            var assetGUIDS = AssetGUIDRegenerator.ExtractGUIDs(
                Selection.assetGUIDs,
                includeFolders
            );

            var option = EditorUtility.DisplayDialogComplex(
                $"Tools for {assetGUIDS.Length} asset/s",
                "DISCLAIMER: Intentionally modifying asset GUID is not recommended unless certain issues are encountered. "
                    + "\n\nMake sure you have a backup or is using a version control system. \n\nThis operation can take a long time on larger projects. Do you want to proceed?",
                "Yes, please",
                "Nope",
                "I need more info"
            );

            if (option == 0)
            {
                AssetDatabase.StartAssetEditing();
                try
                {
                    AssetGUIDRegenerator.RegenerateGUIDs(assetGUIDS);
                }
                catch (Exception ex)
                {
                    Debug.LogError("GUID 重生成已停止。" + ex.Message);
                    return;
                }
                finally
                {
                    // 中途抛异常也必须恢复资产导入，否则编辑器会一直处于批处理状态
                    AssetDatabase.StopAssetEditing();
                }
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }
            else if (option == 2)
            {
                Application.OpenURL(
                    "https://github.com/jeffjads/unity-guid-regenerator/blob/master/README.md"
                );
            }
        }
    }

    internal class AssetGUIDRegenerator
    {
        // Basically, we want to limit the types here (e.g. "t:GameObject t:Scene t:Material").
        // But to support ScriptableObjects dynamically, we just include the base of all assets which is "t:Object"
        private const string SearchFilter = "t:Object";

        private static readonly Regex RefPattern = new Regex(
            @"(?i)(?<=\bguid:)[ \t]*([a-f0-9]{32})\b", RegexOptions.Compiled);
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void RegenerateGUIDs(string[] selectedGUIDs)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string guid in selectedGUIDs.Distinct())
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.StartsWith("Assets/", StringComparison.Ordinal) || path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("不支持的目标 " + path);
                if (!File.ReadLines(path + ".meta").Any(line => line.TrimEnd() == "guid: " + guid))
                    throw new IOException("无法确认原 GUID " + path);
                map.Add(guid, GUID.Generate().ToString());
            }
            if (map.Count == 0) return;
            var plan = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var originals = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            // Inspect direct dependencies and importer metadata separately. Never rewrite arbitrary binaries.
            var assets = AssetDatabase.GetAllAssetPaths().Where(p => p.StartsWith("Assets/", StringComparison.Ordinal)).ToArray();
            try
            {
                for (int i = 0; i < assets.Length; i++)
                {
                    string path = assets[i];
                    if (i % 50 == 0 && EditorUtility.DisplayCancelableProgressBar("GUID 引用预检", path, i / (float)assets.Length))
                        throw new OperationCanceledException("已取消预检，未改写文件。");
                    var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    Inspect(path + ".meta", found);
                    if (AssetDatabase.IsValidFolder(path)) continue;
                    var required = AssetDatabase.GetDependencies(path, false)
                        .Where(d => d != path).Select(AssetDatabase.AssetPathToGUID).Where(map.ContainsKey).ToArray();
                    string ext = Path.GetExtension(path).ToLowerInvariant();
                    if (required.Length > 0 || ext == ".asmdef" || ext == ".asmref" || ext == ".shadergraph" || ext == ".shadersubgraph")
                        Inspect(path, found);
                    if (required.Any(g => !found.Contains(g)))
                        throw new IOException("无法完整重写依赖，未改写文件 " + path);
                }
                foreach (string path in Directory.EnumerateFiles("ProjectSettings", "*", SearchOption.AllDirectories))
                {
                    if (IsBinaryFile(path)) throw new IOException("无法预检二进制工程设置 " + path);
                    Inspect(path, new HashSet<string>());
                }
                foreach (string g in map.Keys)
                    if (!plan.ContainsKey(AssetDatabase.GUIDToAssetPath(g) + ".meta"))
                        throw new IOException("目标缺少可编辑的 .meta " + g);
                string backup = ApplyPlan(plan, originals);
                Debug.Log($"已更新 {map.Count} 个 GUID，涉及 {plan.Count} 个文件。备份目录 {backup}");
            }
            finally { EditorUtility.ClearProgressBar(); }

            void Inspect(string path, HashSet<string> found)
            {
                if (IsBinaryFile(path)) throw new IOException("引用文件为二进制或不可读 " + path);
                byte[] before = File.ReadAllBytes(path);
                string source = Utf8.GetString(before);
                string updated = RefPattern.Replace(source, match =>
                {
                    string old = match.Groups[1].Value;
                    if (!map.TryGetValue(old, out var next)) return match.Value;
                    found.Add(old);
                    return match.Value.Replace(old, next);
                });
                if (source == updated) return;
                if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0 ||
                    !AssetDatabase.IsOpenForEdit(path, StatusQueryOptions.UseCachedIfPossible))
                    throw new IOException("引用文件不可写 " + path);
                originals.Add(path, before);
                plan.Add(path, Utf8.GetBytes(updated));
            }
        }

        internal static string ApplyPlan(Dictionary<string, byte[]> plan, Dictionary<string, byte[]> originals)
        {
            string backup = Path.GetFullPath(Path.Combine("Library", "XYGuidBackups", Guid.NewGuid().ToString("N")));
            foreach (string path in plan.Keys)
            {
                string dest = Path.Combine(backup, path);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.WriteAllBytes(dest, originals[path]);
            }
            var written = new List<string>();
            try
            {
                foreach (var entry in plan)
                {
                    if (!File.ReadAllBytes(entry.Key).SequenceEqual(originals[entry.Key]))
                        throw new IOException("预检后文件发生变更 " + entry.Key);
                    written.Add(entry.Key);
                    File.WriteAllBytes(entry.Key, entry.Value);
                }
            }
            catch (Exception ex)
            {
                var failures = new List<string>();
                foreach (string path in written)
                {
                    try { File.Copy(Path.Combine(backup, path), path, true); }
                    catch { failures.Add(path); }
                }
                throw new IOException(ex.Message + (failures.Count == 0 ? "，已回滚。" :
                    "，部分恢复失败 " + string.Join(", ", failures)) + " 备份 " + backup, ex);
            }
            return backup;
        }

        // Searches for Directories and extracts all asset guids inside it using AssetDatabase.FindAssets
        public static string[] ExtractGUIDs(string[] selectedGUIDs, bool includeFolders)
        {
            var finalGuids = new List<string>();
            foreach (var guid in selectedGUIDs)
            {
                var assetPath = AssetDatabase.GUIDToAssetPath(guid);
                if (IsDirectory(assetPath))
                {
                    string[] searchDirectory = { assetPath };

                    if (includeFolders)
                        finalGuids.Add(guid);
                    finalGuids.AddRange(AssetDatabase.FindAssets(SearchFilter, searchDirectory));
                }
                else
                {
                    finalGuids.Add(guid);
                }
            }

            return finalGuids.Distinct().Where(g => includeFolders || !AssetDatabase.IsValidFolder(AssetDatabase.GUIDToAssetPath(g))).ToArray();
        }

        public static bool IsDirectory(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;
            try
            {
                return (File.GetAttributes(path) & FileAttributes.Directory) != 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>粗判文件是否为二进制（读取前 8KB 检查是否含 NUL 字节），避免误改二进制资源。</summary>
        private static bool IsBinaryFile(string path)
        {
            try
            {
                using (
                    var fs = new FileStream(
                        path,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite
                    )
                )
                {
                    byte[] buffer = new byte[8192];
                    int read = fs.Read(buffer, 0, buffer.Length);
                    for (int i = 0; i < read; i++)
                        if (buffer[i] == 0)
                            return true;
                }
            }
            catch
            {
                return true; // 无法读取时按不可改处理
            }
            return false;
        }
    }
}

#endif
