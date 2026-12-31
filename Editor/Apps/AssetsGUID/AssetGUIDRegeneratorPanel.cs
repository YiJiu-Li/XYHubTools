#if UNITY_EDITOR
using System;
using D.Tools;
using Framework.XYEditor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public class AssetGUIDRegeneratorPanel : IXYUIToolkitPanel
{
    private Action _updateSelection;

    public AssetGUIDRegeneratorPanel(Action repaint = null) { }
    public void Init() { Selection.selectionChanged += OnSelection; EditorApplication.projectChanged += OnSelection; }
    public void Cleanup()
    {
        Selection.selectionChanged -= OnSelection;
        EditorApplication.projectChanged -= OnSelection;
        _updateSelection = null;
    }
    private void OnSelection() => _updateSelection?.Invoke();

    public VisualElement CreateGUI()
    {
        var root = XYUIToolkit.CreateRoot();
        var page = new ScrollView();
        root.Add(page);
        var warning = XYUIToolkit.Card("使用说明");
        warning.Add(XYUIToolkit.HelpBox("请先备份或提交版本控制。选中 Project 中的资源，再选择模式；只有确认后才会修改 GUID。此操作不能自动撤销。", HelpBoxMessageType.Warning));
        page.Add(warning);
        var selection = XYUIToolkit.Card();
        page.Add(selection);
        var modes = XYUIToolkit.Card("重新生成 GUID");
        modes.Add(XYUIToolkit.Text("仅文件：递归处理所选文件夹的内容，但保留文件夹自身的 GUID。"));
        var files = XYUIToolkit.SecondaryButton("仅文件", () => {
            if (AssetGUIDRegeneratorMenu.RegenerateGUID_Validation()) AssetGUIDRegeneratorMenu.RegenerateGUID_Implementation();
        });
        modes.Add(files);
        modes.Add(XYUIToolkit.Divider());
        modes.Add(XYUIToolkit.Text("文件 + 文件夹：同时重新生成文件和文件夹自身的 GUID。"));
        var folders = XYUIToolkit.DangerButton("文件 + 文件夹", () => {
            if (AssetGUIDRegeneratorMenu.RegenerateGUIDWithFolders_Validation()) AssetGUIDRegeneratorMenu.RegenerateGUIDWithFolders_Implementation();
        });
        modes.Add(folders);
        page.Add(modes);
        page.Add(XYUIToolkit.SecondaryButton("作者：依旧 · GitHub", () => Application.OpenURL("https://github.com/YiJiu-Li")));
        _updateSelection = () => {
            var guids = Selection.assetGUIDs ?? Array.Empty<string>();
            bool valid = AssetGUIDRegeneratorMenu.RegenerateGUID_Validation();
            files.SetEnabled(valid); folders.SetEnabled(valid);
            selection.Clear();
            selection.Add(XYUIToolkit.SectionHeader($"当前选中资源（{guids.Length}）"));
            if (guids.Length == 0) selection.Add(XYUIToolkit.HelpBox("请在 Project 窗口中选择资源。"));
            else if (!valid) selection.Add(XYUIToolkit.HelpBox("选择包含无效 GUID，请重新选择。", HelpBoxMessageType.Error));
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                selection.Add(XYUIToolkit.Text((AssetDatabase.IsValidFolder(path) ? "目录  " : "文件  ") + path));
            }
        };
        OnSelection();
        return root;
    }
}
#endif
