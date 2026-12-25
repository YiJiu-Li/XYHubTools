#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

        // Set to "Assets/" folder only. We don't want to include other directories of the root folder
        private static readonly string[] SearchDirectories = { "Assets" };

        public static void RegenerateGUIDs(string[] selectedGUIDs)
        {
            var assetGUIDs = AssetDatabase.FindAssets(SearchFilter, SearchDirectories);

            var updatedAssets = new Dictionary<string, int>();
            var skippedAssets = new List<string>();

            var inverseReferenceMap = new Dictionary<string, HashSet<string>>();

            /*
            * PREPARATION PART 1 - Initialize map to store all paths that have a reference to our selectedGUIDs
            */
            foreach (var selectedGUID in selectedGUIDs)
            {
                inverseReferenceMap[selectedGUID] = new HashSet<string>();
            }

            /*
             * PREPARATION PART 2 - Scan all assets and store the inverse reference if contains a reference to any selectedGUI...
             */
            var scanProgress = 0;
            var referencesCount = 0;
            try
            {
                foreach (var guid in assetGUIDs)
                {
                    scanProgress++;
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    if (string.IsNullOrEmpty(path) || IsDirectory(path))
                        continue;

                    // 进度条按资产更新（不要放进依赖循环里逐条刷新，否则大工程会被 UI 刷新拖死）
                    EditorUtility.DisplayProgressBar(
                        "扫描 GUID 引用...",
                        path,
                        (float)scanProgress / Mathf.Max(1, assetGUIDs.Length)
                    );

                    string[] dependencies;
                    try
                    {
                        dependencies = AssetDatabase.GetDependencies(path);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning($"GUID 重生成：读取依赖失败 {path}: {e.Message}");
                        continue;
                    }

                    foreach (var dependency in dependencies)
                    {
                        var dependencyGUID = AssetDatabase.AssetPathToGUID(dependency);
                        if (inverseReferenceMap.ContainsKey(dependencyGUID))
                        {
                            inverseReferenceMap[dependencyGUID].Add(path);
                            referencesCount++;
                        }
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            var countProgress = 0;

            foreach (var selectedGUID in selectedGUIDs)
            {
                var newGUID = GUID.Generate().ToString();
                try
                {
                    /*
                     * PART 1 - Replace the GUID of the selected asset itself. If the .meta file does not exists or does not match the guid (which shouldn't happen), do not proceed to part 2
                     */
                    var assetPath = AssetDatabase.GUIDToAssetPath(selectedGUID);
                    var metaPath = AssetDatabase.GetTextMetaFilePathFromAssetPath(assetPath);

                    if (!File.Exists(metaPath))
                    {
                        skippedAssets.Add(assetPath);
                        throw new FileNotFoundException(
                            $"The meta file of selected asset cannot be found. Asset: {assetPath}"
                        );
                    }

                    var metaContents = File.ReadAllText(metaPath);

                    // Check if guid in .meta file matches the guid of selected asset
                    if (!metaContents.Contains(selectedGUID))
                    {
                        skippedAssets.Add(assetPath);
                        throw new ArgumentException(
                            $"The GUID of [{assetPath}] does not match the GUID in its meta file."
                        );
                    }

                    // Allow regenerating guid of folder because modifying it doesn't seem to be harmful
                    // if (IsDirectory(assetPath)) continue;

                    // Skip scene files
                    if (assetPath.EndsWith(".unity"))
                    {
                        skippedAssets.Add(assetPath);
                        continue;
                    }

                    var metaAttributes = File.GetAttributes(metaPath);
                    var bIsInitiallyHidden = false;

                    // If the .meta file is hidden, unhide it temporarily
                    if (metaAttributes.HasFlag(FileAttributes.Hidden))
                    {
                        bIsInitiallyHidden = true;
                        HideFile(metaPath, metaAttributes);
                    }

                    metaContents = metaContents.Replace(selectedGUID, newGUID);
                    File.WriteAllText(metaPath, metaContents);

                    if (bIsInitiallyHidden)
                        UnhideFile(metaPath, metaAttributes);

                    if (IsDirectory(assetPath))
                    {
                        // Skip PART 2 for directories as they should not have any references in assets or scenes
                        updatedAssets.Add(AssetDatabase.GUIDToAssetPath(selectedGUID), 0);
                        continue;
                    }

                    /*
                     * PART 2 - Update the GUID for all assets that references the selected GUID
                     */
                    var countReplaced = 0;
                    var referencePaths = inverseReferenceMap[selectedGUID];
                    foreach (var referencePath in referencePaths)
                    {
                        countProgress++;

                        EditorUtility.DisplayProgressBar(
                            $"Regenerating GUID: {assetPath}",
                            referencePath,
                            (float)countProgress / referencesCount
                        );

                        if (IsDirectory(referencePath))
                            continue;

                        // 二进制资源（.fbx / .png / 二进制 .asset 等）无法安全按文本改写，直接跳过
                        if (IsBinaryFile(referencePath))
                        {
                            Debug.LogWarning(
                                $"GUID 重生成：跳过二进制引用文件 {referencePath}"
                            );
                            continue;
                        }

                        var contents = File.ReadAllText(referencePath);

                        if (!contents.Contains(selectedGUID))
                            continue;

                        contents = contents.Replace(selectedGUID, newGUID);
                        File.WriteAllText(referencePath, contents);

                        countReplaced++;
                    }

                    updatedAssets.Add(AssetDatabase.GUIDToAssetPath(selectedGUID), countReplaced);
                }
                catch (Exception e)
                {
                    Debug.LogError(e);
                }
                finally
                {
                    EditorUtility.ClearProgressBar();
                }
            }

            if (
                EditorUtility.DisplayDialog(
                    "Tools",
                    $"Regenerated GUID for {updatedAssets.Count} assets. \nSee console logs for detailed report.",
                    "Done"
                )
            )
            {
                var message = $"<b>GUID Regenerator {AssetGUIDRegeneratorMenu.Version}</b>\n";

                if (updatedAssets.Count > 0)
                    message +=
                        $"<b><color=green>{updatedAssets.Count} Updated Asset/s</color></b>\tSelect this log for more info\n";
                message = updatedAssets.Aggregate(
                    message,
                    (current, kvp) => current + $"{kvp.Value} references\t{kvp.Key}\n"
                );

                if (skippedAssets.Count > 0)
                    message +=
                        $"\n<b><color=red>{skippedAssets.Count} Skipped Asset/s</color></b>\n";
                message = skippedAssets.Aggregate(
                    message,
                    (current, skipped) => current + $"{skipped}\n"
                );

                Debug.Log($"{message}");
            }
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

            return finalGuids.ToArray();
        }

        private static void HideFile(string path, FileAttributes attributes)
        {
            attributes &= ~FileAttributes.Hidden;
            File.SetAttributes(path, attributes);
        }

        private static void UnhideFile(string path, FileAttributes attributes)
        {
            attributes |= FileAttributes.Hidden;
            File.SetAttributes(path, attributes);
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
