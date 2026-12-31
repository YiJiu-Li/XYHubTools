using UnityEngine.UIElements;
using System;
using System.IO;
using Framework.XYEditor;
using UnityEditor;
using UnityEngine;
using YZJ;

/// <summary>
/// 模型材质导入面板：Hub 与独立窗共享同一原生 UI Toolkit 界面，
/// 也可由 ModelMaterialImporterWindow 作为独立窗口使用。
/// </summary>
public class ModelMaterialImporterPanel : IXYUIToolkitPanel
{
    // ── 状态 ──────────────────────────────────────────────────────────────
    private ShaderMaterialTemplate _currentTemplate;

    // ── 重绘回调 ──────────────────────────────────────────────────────────
    private readonly Action _repaint;

    // ═══════════════════════════════════════════════════════════════════════
    //  公共 API
    // ═══════════════════════════════════════════════════════════════════════

    public ModelMaterialImporterPanel(Action repaint = null)
    {
        _repaint = repaint ?? (() => { });
    }

    /// <summary>激活时调用</summary>
    public void Init()
    {
        _currentTemplate = ModelMaterialImporterSettings.GetCurrentTemplate();
    }

    /// <summary>停用时调用</summary>
    public void Cleanup() { }

    public VisualElement CreateGUI()
    {
        var page = MediaForm.Page();
        var card = MediaForm.Card(page, "Shader 模板");
        var details = new VisualElement();
        UnityEditor.UIElements.ObjectField field = null;
        field = XYUIToolkit.CreateObjectField<ShaderMaterialTemplate>("当前模板", _currentTemplate, v =>
        {
            _currentTemplate = v;
            ModelMaterialImporterSettings.SetCurrentTemplate(v);
            UpdateDetails();
        });
        card.Add(field);
        card.Add(details);
        int revision = -1;
        void UpdateDetails()
        {
            details.Clear();
            field.SetValueWithoutNotify(_currentTemplate);
            revision = _currentTemplate ? EditorUtility.GetDirtyCount(_currentTemplate) : -1;
            if (!_currentTemplate)
            {
                MediaForm.Help(details, "请选择或创建 Shader 模板。");
                return;
            }

            var shader = YZJ.ModelMaterialImporter.TemplateShader(_currentTemplate);
            MediaForm.Note(details, $"{_currentTemplate.templateName} · {(shader ? shader.name : "缺少目标 Shader")}");
            MediaForm.Note(details, $"贴图映射 {_currentTemplate.texturePropertyMappings?.Count ?? 0} 项 · 默认参数 {_currentTemplate.floatParameters?.Count ?? 0} 项");
            if (!shader)
                MediaForm.Help(details, "请关联有效的目标 Shader。", HelpBoxMessageType.Warning);
            MediaForm.Button(details, "在 Inspector 编辑模板", () => Selection.activeObject = _currentTemplate);
        }

        UpdateDetails();
        page.schedule.Execute(() =>
        {
            if ((_currentTemplate ? EditorUtility.GetDirtyCount(_currentTemplate) : -1) != revision)
                UpdateDetails();
        }).Every(400);
        var row = MediaForm.Row(card);
        MediaForm.Button(row, "创建 URP/Lit 模板", () =>
        {
            CreateAndSaveTemplate(ShaderMaterialTemplate.CreateURPLitTemplate(), "URPLit_Template");
            UpdateDetails();
        }, true);
        MediaForm.Button(row, "创建 PBR_SG 模板", () =>
        {
            CreateAndSaveTemplate(ShaderMaterialTemplate.CreatePBRSGTemplate(), "PBRSG_Template");
            UpdateDetails();
        }).SetEnabled(Shader.Find("Shader Graphs/PBR_SG") != null);
        var guide = MediaForm.Card(page, "使用说明");
        MediaForm.Note(guide, "在模型同级放置 Texture/ 作为贴图目录，Materials/ 用作输出。配置模板的贴图属性、Float/Color 和 Keyword 后，右键模型 → XY Hub Tools → Model Material Importer → 处理模型材质。");
        MediaForm.Footer(page);
        return page;
    }

    private void CreateAndSaveTemplate(ShaderMaterialTemplate template, string defaultName)
    {
        const string prefDir = "XYModelMaterialImporter_TemplateDir";
        string lastDir = EditorPrefs.GetString(prefDir, "Assets");
        string path = EditorUtility.SaveFilePanelInProject(
            "保存Shader模板",
            defaultName,
            "asset",
            "选择保存位置",
            lastDir
        );

        if (!string.IsNullOrEmpty(path))
        {
            string dir = Path.GetDirectoryName(path)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(dir))
                EditorPrefs.SetString(prefDir, dir);
            AssetDatabase.CreateAsset(template, path);
            AssetDatabase.SaveAssets();
            _currentTemplate = template;
            ModelMaterialImporterSettings.SetCurrentTemplate(template);
            Selection.activeObject = template;
            Debug.Log($"<color=green>[ModelMaterialImporter]</color> 已创建模板: {path}");
            _repaint();
        }
    }
}
