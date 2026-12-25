using System.IO;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.AssetPipeline
{
    /// <summary>
    /// 导入超大贴图或视频时的非阻断轻量提醒。
    /// </summary>
    internal sealed class AssetBudgetImportWatcher : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            if (!AssetBudgetSettings.EnableImportWarning || importedAssets == null || importedAssets.Length == 0)
                return;

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            long maxTexBytes = (long)AssetBudgetSettings.MaxTextureSizeKB * 1024L;
            long maxVidBytes = (long)AssetBudgetSettings.MaxVideoSizeMB * 1024L * 1024L;

            foreach (string assetPath in importedAssets)
            {
                if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets/"))
                    continue;
                string low = "/" + assetPath.ToLowerInvariant();
                if (low.Contains("/xyhubtools/") || low.Contains("/compressed/") || low.Contains("/texturebackups/"))
                    continue;

                string ext = Path.GetExtension(assetPath).ToLowerInvariant();
                string disk = Path.Combine(projectRoot, assetPath);
                if (!File.Exists(disk)) continue;
                long bytes = new FileInfo(disk).Length;

                if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".tga" || ext == ".tif" || ext == ".tiff" || ext == ".bmp")
                {
                    if (bytes > maxTexBytes)
                    {
                        Debug.LogWarning(
                            $"[XY 资产预算提醒] 贴图超出体积阈值（{AssetBudgetScanner.FormatBytes(bytes)} > {AssetBudgetSettings.MaxTextureSizeKB} KB）：{assetPath}\n可在「XY Tools > 编辑器工具集 > 资产预算与批处理」中一键压缩。"
                        );
                    }
                }
                else if (ext == ".mp4" || ext == ".mov" || ext == ".m4v" || ext == ".avi" || ext == ".webm")
                {
                    if (bytes > maxVidBytes)
                    {
                        Debug.LogWarning(
                            $"[XY 资产预算提醒] 视频超出体积阈值（{AssetBudgetScanner.FormatBytes(bytes)} > {AssetBudgetSettings.MaxVideoSizeMB} MB）：{assetPath}\n可在「XY Tools > 编辑器工具集 > 资产预算与批处理」中一键转码。"
                        );
                    }
                }
            }
        }
    }
}
