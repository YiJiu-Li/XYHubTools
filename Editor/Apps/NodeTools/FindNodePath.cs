using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public class FindNodePath : EditorWindow
{
    [MenuItem("GameObject/XY Tools/导出节点路径", false, 0)]
    private static void ExportNodePath()
    {
        var lines = new List<string>();
        foreach (var node in Selection.gameObjects)
        {
            lines.Add(SourcePath(node) + " → " + YZJ.SelectionHelper.GetGameObjectPath(node.transform));
        }
        if (lines.Count > 0)
            EditorGUIUtility.systemCopyBuffer = string.Join("\n", lines);
    }

    internal static string SourcePath(GameObject node)
    {
        var stage = PrefabStageUtility.GetPrefabStage(node);
        if (stage != null) return stage.assetPath;
        string asset = AssetDatabase.GetAssetPath(node);
        if (!string.IsNullOrEmpty(asset)) return asset;
        return string.IsNullOrEmpty(node.scene.path) ? "未保存场景" : node.scene.path;
    }
}
