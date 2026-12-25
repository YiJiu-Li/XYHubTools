using UnityEditor;

namespace Framework.XYEditor.Tools
{
    /// <summary>
    /// Project 窗口右键快捷菜单：直达 Rokid 体检与资产预算扫描。
    /// </summary>
    internal static class XYProjectContextMenus
    {
        [MenuItem("Assets/XY Tools/体检此目录或 Prefab (Rokid)", false, 200)]
        private static void AuditSelectedPath()
        {
            string path = GetSelectedAssetPath();
            if (string.IsNullOrEmpty(path)) return;
            var tool = XY_EditorHub.OpenAndSelectTool<XYProjectAuditTool>();
            tool?.Panel?.RunForAssetPath(path);
        }

        [MenuItem("Assets/XY Tools/体检此目录或 Prefab (Rokid)", true)]
        private static bool AuditSelectedPathValidate()
            => !string.IsNullOrEmpty(GetSelectedAssetPath());

        [MenuItem("Assets/XY Tools/扫描此目录超标资产", false, 201)]
        private static void ScanAssetBudgetSelectedPath()
        {
            string path = GetSelectedAssetPath();
            if (string.IsNullOrEmpty(path)) return;
            var tool = XY_EditorHub.OpenAndSelectTool<AssetBudgetTool>();
            tool?.Panel?.ScanForFolder(path);
        }

        [MenuItem("Assets/XY Tools/扫描此目录超标资产", true)]
        private static bool ScanAssetBudgetSelectedPathValidate()
            => !string.IsNullOrEmpty(GetSelectedAssetPath());

        private static string GetSelectedAssetPath()
        {
            if (Selection.activeObject == null) return null;
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", System.StringComparison.OrdinalIgnoreCase))
                return null;
            return path;
        }
    }
}
