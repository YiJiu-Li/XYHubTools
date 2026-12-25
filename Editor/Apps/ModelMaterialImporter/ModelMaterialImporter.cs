using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YZJ
{
    /// <summary>
    /// 模型材质处理工具
    /// 使用ShaderMaterialTemplate模板系统来配置不同Shader的属性映射
    /// </summary>
    public class ModelMaterialImporter
    {
        internal static Shader TemplateShader(ShaderMaterialTemplate template)
        {
            if (!template) return null;
            if (template.targetShader) return template.targetShader;
            return template.templateName == "PBR_SG" ? Shader.Find("Shader Graphs/PBR_SG") : null;
        }

        internal static string ProcessModels(IEnumerable<string> paths) =>
            ProcessModels(paths, ModelMaterialImporterSettings.GetCurrentTemplate());

        internal static string ProcessModels(IEnumerable<string> paths, ShaderMaterialTemplate template)
        {
            var shader = TemplateShader(template);
            if (!shader) throw new InvalidOperationException(!template ? "请先选择材质模板。" :
                $"模板 {template.templateName} 缺少目标 Shader，请先关联正确的 Shader。");

            var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var models = paths.Where(p => !string.IsNullOrEmpty(p) && IsModelFile(p))
                              .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            int ok = 0, skipped = 0;
            var errors = new List<string>();
            try
            {
                foreach (string path in models)
                {
                    EditorUtility.DisplayProgressBar("批量提取模型材质", path, (ok + skipped + errors.Count) / (float)models.Length);
                    try
                    {
                        if (ProcessModelMaterials(path, template, shader, changed)) ok++;
                        else { skipped++; Debug.LogWarning($"跳过 {path}，没有可处理的新材质。"); }
                    }
                    catch (Exception ex) { errors.Add(path + " — " + ex.Message); }
                }
                if (changed.Count > 0) AssetDatabase.SaveAssets();
            }
            finally { EditorUtility.ClearProgressBar(); }
            string summary = $"模型成功 {ok}，跳过 {skipped}，失败 {errors.Count}，处理材质 {changed.Count} 个。";
            if (errors.Count > 0) throw new InvalidOperationException(summary + "\n" + string.Join("\n", errors));
            return summary;
        }

        private static bool ProcessModelMaterials(string path, ShaderMaterialTemplate template, Shader shader,
            HashSet<string> changed)
        {
            var importer = AssetImporter.GetAtPath(path) as ModelImporter;
            if (!importer || !path.StartsWith("Assets/", StringComparison.Ordinal))
                throw new InvalidOperationException("无可用 ModelImporter 或路径不可编辑。");
            if (template.materialLocation != TemplateMaterialLocation.Ignore &&
                importer.materialLocation != (ModelImporterMaterialLocation)(int)template.materialLocation)
            {
                importer.materialLocation = (ModelImporterMaterialLocation)(int)template.materialLocation;
                importer.SaveAndReimport();
            }
            string dir = Path.GetDirectoryName(path).Replace('\\', '/');
            string folder = dir + "/Materials";
            // Only touch this model's explicit bindings and its own extracted sub-assets.
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var remaps = importer.GetExternalObjectMap();
            foreach (var entry in remaps)
                if (entry.Value is Material linked) targets.Add(AssetDatabase.GetAssetPath(linked));
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (model)
                foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
                    foreach (Material mat in renderer.sharedMaterials)
                        if (mat && AssetDatabase.IsMainAsset(mat)) targets.Add(AssetDatabase.GetAssetPath(mat));
            bool remapped = false;
            foreach (var mat in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Material>())
            {
                var key = new AssetImporter.SourceAssetIdentifier(mat);
                if (remaps.TryGetValue(key, out var existing) && existing) continue;
                if (!AssetDatabase.IsValidFolder(folder) && string.IsNullOrEmpty(AssetDatabase.CreateFolder(dir, "Materials")))
                    throw new IOException("无法创建 " + folder);
                string name = string.Join("_", mat.name.Split(Path.GetInvalidFileNameChars()));
                var target = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + name + ".mat");
                var copy = new Material(mat);
                AssetDatabase.CreateAsset(copy, target);
                if (!AssetDatabase.Contains(copy)) throw new IOException("创建材质失败 " + target);
                importer.AddRemap(key, copy);
                targets.Add(target);
                remapped = true;
            }
            if (remapped) importer.SaveAndReimport();
            int count = changed.Count;
            foreach (var target in targets)
            {
                if (!target.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) ||
                    !target.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)) continue;
                var guid = AssetDatabase.AssetPathToGUID(target);
                if (string.IsNullOrEmpty(guid) || changed.Contains(guid)) continue;
                var material = AssetDatabase.LoadAssetAtPath<Material>(target);
                if (!material) throw new IOException("不能读取材质 " + target);
                Undo.RecordObject(material, "应用模型材质模板");
                ProcessMaterial(material, target, dir, template, shader);
                changed.Add(guid);
            }
            return count != changed.Count;
        }

        private static void ProcessMaterial(Material material, string materialPath, string modelDirectory,
            ShaderMaterialTemplate template, Shader targetShader)
        {
            // 替换Shader
            material.shader = targetShader;

            // 设置默认材质参数（从模板读取）
            ApplyTemplateProperties(material, template);

            // 查找并匹配贴图
            string materialName = Path.GetFileNameWithoutExtension(materialPath);
            AssignTextures(material, materialName, modelDirectory, template);

            // 保存更改
            EditorUtility.SetDirty(material);
        }

        /// <summary>
        /// 应用模板中的默认参数
        /// </summary>
        private static void ApplyTemplateProperties(
            Material material,
            ShaderMaterialTemplate template
        )
        {
            // 设置Float参数
            foreach (var param in template.floatParameters)
            {
                if (material.HasProperty(param.propertyName))
                {
                    material.SetFloat(param.propertyName, param.value);
                }
            }

            // 设置Int参数（枚举类型，如 Surface_Type, Blend_Mode 等）
            foreach (var param in template.intParameters)
            {
                if (material.HasProperty(param.propertyName))
                {
                    material.SetInt(param.propertyName, param.value);
                }
            }

            // 设置颜色参数
            foreach (var param in template.colorParameters)
            {
                if (material.HasProperty(param.propertyName))
                {
                    material.SetColor(param.propertyName, param.value);
                }
            }

            // 启用Keyword
            foreach (var keyword in template.enableKeywords)
            {
                if (!string.IsNullOrEmpty(keyword))
                {
                    material.EnableKeyword(keyword);
                }
            }

            // 禁用Keyword
            foreach (var keyword in template.disableKeywords)
            {
                if (!string.IsNullOrEmpty(keyword))
                {
                    material.DisableKeyword(keyword);
                }
            }

            // 设置RenderType标签
            if (template.renderType != MaterialRenderType.None)
            {
                material.SetOverrideTag("RenderType", template.renderType.ToString());
            }

            // ── Surface Options ────────────────────────────────────────────

            // Workflow Mode (_WorkflowMode: 0=Specular, 1=Metallic)
            if (template.workflowMode != TemplateWorkflowMode.Ignore &&
                material.HasProperty("_WorkflowMode"))
            {
                material.SetFloat("_WorkflowMode", (int)template.workflowMode);
            }

            // Surface Type (_Surface: 0=Opaque, 1=Transparent)
            if (template.surfaceType != TemplateSurfaceType.Ignore &&
                material.HasProperty("_Surface"))
            {
                material.SetFloat("_Surface", (int)template.surfaceType);
            }

            // Render Face (_Cull: Front→2, Back→1, Both→0)
            if (template.renderFace != TemplateRenderFace.Ignore &&
                material.HasProperty("_Cull"))
            {
                int cullValue = template.renderFace switch
                {
                    TemplateRenderFace.Front => 2,   // CullMode.Back  = 显示正面
                    TemplateRenderFace.Back  => 1,   // CullMode.Front = 显示背面
                    TemplateRenderFace.Both  => 0,   // CullMode.Off   = 双面
                    _                        => 2,
                };
                material.SetFloat("_Cull", cullValue);
            }

            // Depth Write (_ZWriteControl: 0=Auto, 1=ForceEnabled, 2=ForceDisabled)
            if (template.depthWrite != TemplateDepthWrite.Ignore &&
                material.HasProperty("_ZWriteControl"))
            {
                material.SetFloat("_ZWriteControl", (int)template.depthWrite);
            }

            // Depth Test (_ZTest: Never=1 … Always=8)
            if (template.depthTest != TemplateDepthTest.Ignore &&
                material.HasProperty("_ZTest"))
            {
                material.SetFloat("_ZTest", (int)template.depthTest);
            }

            // Alpha Clipping (_AlphaClip + keyword _ALPHATEST_ON + _Cutoff)
            if (template.alphaClipping != TemplateToggle.Ignore)
            {
                bool enabled = template.alphaClipping == TemplateToggle.Enabled;
                if (material.HasProperty("_AlphaClip"))
                    material.SetFloat("_AlphaClip", enabled ? 1f : 0f);
                if (enabled)
                {
                    material.EnableKeyword("_ALPHATEST_ON");
                    if (material.HasProperty("_Cutoff"))
                        material.SetFloat("_Cutoff", template.alphaCutoff);
                }
                else
                {
                    material.DisableKeyword("_ALPHATEST_ON");
                }
            }

            // Cast Shadows (通过 ShadowCaster Pass 开关控制)
            if (template.castShadows != TemplateToggle.Ignore)
            {
                material.SetShaderPassEnabled("ShadowCaster",
                    template.castShadows == TemplateToggle.Enabled);
            }

            // Receive Shadows (_ReceiveShadows + keyword _RECEIVE_SHADOWS_OFF)
            if (template.receiveShadows != TemplateToggle.Ignore)
            {
                bool recv = template.receiveShadows == TemplateToggle.Enabled;
                if (material.HasProperty("_ReceiveShadows"))
                    material.SetFloat("_ReceiveShadows", recv ? 1f : 0f);
                if (recv)
                    material.DisableKeyword("_RECEIVE_SHADOWS_OFF");
                else
                    material.EnableKeyword("_RECEIVE_SHADOWS_OFF");
            }
        }

        /// <summary>
        /// 自动匹配并分配贴图
        /// </summary>
        private static void AssignTextures(
            Material material,
            string materialName,
            string searchDirectory,
            ShaderMaterialTemplate template
        )
        {
            // 使用模型同级的Texture文件夹
            string textureFolder = Path.Combine(searchDirectory, "Texture").Replace("\\", "/");

            List<string> allTexturePaths = new List<string>();

            if (AssetDatabase.IsValidFolder(textureFolder))
            {
                // 只搜索Texture目录下的贴图，不递归子文件夹
                string[] allFiles = AssetDatabase.FindAssets(
                    "t:Texture2D",
                    new[] { textureFolder }
                );
                foreach (string guid in allFiles)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    string fileDir = Path.GetDirectoryName(path).Replace("\\", "/");
                    if (fileDir.Equals(textureFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        allTexturePaths.Add(path);
                    }
                }
            }
            else
            {
                Debug.LogWarning($"[ModelMaterialImporter] 未找到贴图目录: {textureFolder}");
            }

            // 备选：也搜索Textures目录
            string texturesFolder = Path.Combine(searchDirectory, "Textures").Replace("\\", "/");
            if (AssetDatabase.IsValidFolder(texturesFolder))
            {
                string[] guids = AssetDatabase.FindAssets("t:Texture2D", new[] { texturesFolder });
                foreach (string guid in guids)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    string fileDir = Path.GetDirectoryName(path).Replace("\\", "/");
                    if (fileDir.Equals(texturesFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        allTexturePaths.Add(path);
                    }
                }
            }

            allTexturePaths = allTexturePaths.Distinct().ToList();

            Debug.Log(
                $"<color=yellow>[ModelMaterialImporter]</color> 材质 {materialName} 搜索到 {allTexturePaths.Count} 张贴图"
            );

            // 从模板获取贴图映射，为每个贴图属性查找匹配的贴图
            var missingProperties = new List<string>();
            foreach (var mapping in template.texturePropertyMappings)
            {
                string propertyName = mapping.shaderPropertyName;
                string[] suffixes = mapping.textureSuffixes.ToArray();

                if (!material.HasProperty(propertyName))
                    continue;

                Texture2D texture = FindMatchingTexture(allTexturePaths, materialName, suffixes);
                if (texture != null)
                {
                    material.SetTexture(propertyName, texture);

                    // 如果是法线贴图，确保设置正确的贴图类型
                    if (mapping.isNormalMap)
                    {
                        SetTextureAsNormalMap(texture);
                    }

                    Debug.Log(
                        $"<color=cyan>[ModelMaterialImporter]</color> 材质 {material.name} 分配贴图 {propertyName}: {texture.name}"
                    );
                }
                else
                {
                    missingProperties.Add(propertyName);
                }
            }

            // 每个材质只汇总一条警告，避免映射多、贴图缺失时刷屏
            if (missingProperties.Count > 0)
            {
                Debug.LogWarning(
                    $"[ModelMaterialImporter] 材质 {materialName} 未找到贴图: {string.Join(", ", missingProperties)}"
                );
            }
        }

        /// <summary>
        /// 查找匹配的贴图
        /// 材质名如：MoNiDian_DiZuo_m_BaseColor
        /// 贴图名如：MoNiDian_DiZuo_m_BaseColor, MoNiDian_DiZuo_m_Normal, MoNiDian_DiZuo_m_ARM
        /// 提取基础名 MoNiDian_DiZuo，然后匹配不同后缀
        /// </summary>
        private static Texture2D FindMatchingTexture(
            List<string> texturePaths,
            string materialName,
            string[] suffixes
        )
        {
            // 从材质名中提取基础名（去掉 _m_BaseColor, _m_Normal, _m_ARM 等后缀）
            string baseName = materialName;
            string[] knownSuffixes =
            {
                "_m_BaseColor",
                "_m_Normal",
                "_m_ARM",
                "_m_AO",
                "_BaseColor",
                "_Normal",
                "_ARM",
            };
            foreach (string knownSuffix in knownSuffixes)
            {
                if (materialName.EndsWith(knownSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    baseName = materialName.Substring(0, materialName.Length - knownSuffix.Length);
                    break;
                }
            }

            Debug.Log(
                $"<color=orange>[ModelMaterialImporter]</color> 材质: {materialName}, 基础名: {baseName}, 后缀: {string.Join(", ", suffixes)}"
            );

            foreach (string texturePath in texturePaths)
            {
                string textureName = Path.GetFileNameWithoutExtension(texturePath);

                foreach (string suffix in suffixes)
                {
                    string cleanSuffix = suffix.TrimStart('_'); // m_ARM, m_Normal, m_BaseColor

                    // 匹配模式: 基础名_后缀 (如: MoNiDian_DiZuo_m_ARM)
                    string pattern = $"{baseName}_{cleanSuffix}";

                    if (textureName.Equals(pattern, StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.Log(
                            $"<color=green>[ModelMaterialImporter]</color> 匹配成功: {textureName}"
                        );
                        Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
                        if (texture != null)
                            return texture;
                    }
                }
            }

            // 备用匹配：贴图名按 '_' 边界包含完整基础名且以 '_' + 后缀结尾（如 T_MoNiDian_DiZuo_m_ARM）。
            // 加边界约束，避免 Cube 误配到 BigCube_m_ARM 这类包含关系的贴图。
            foreach (string texturePath in texturePaths)
            {
                string textureName = Path.GetFileNameWithoutExtension(texturePath);
                if (!ContainsNameToken(textureName, baseName))
                    continue;

                foreach (string suffix in suffixes)
                {
                    string cleanSuffix = suffix.TrimStart('_');

                    if (textureName.EndsWith("_" + cleanSuffix, StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.Log(
                            $"<color=green>[ModelMaterialImporter]</color> 备用匹配成功: {textureName}"
                        );
                        Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
                        if (texture != null)
                            return texture;
                    }
                }
            }

            return null;
        }

        /// <summary>name 是否按 '_' 边界包含完整 token（大小写不敏感）。</summary>
        private static bool ContainsNameToken(string name, string token)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(token))
                return false;

            int index = 0;
            while ((index = name.IndexOf(token, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                bool startOk = index == 0 || name[index - 1] == '_';
                int end = index + token.Length;
                bool endOk = end == name.Length || name[end] == '_';
                if (startOk && endOk)
                    return true;
                index = end;
            }
            return false;
        }

        /// <summary>
        /// 设置贴图为法线贴图类型
        /// </summary>
        private static void SetTextureAsNormalMap(Texture2D texture)
        {
            string texturePath = AssetDatabase.GetAssetPath(texture);
            TextureImporter importer = AssetImporter.GetAtPath(texturePath) as TextureImporter;
            if (importer != null && importer.textureType != TextureImporterType.NormalMap)
            {
                importer.textureType = TextureImporterType.NormalMap;
                importer.SaveAndReimport();
            }
        }

        #region 手动处理菜单

        [MenuItem("Assets/XY Hub Tools/Model Material Importer/处理模型材质", false, 100)]
        private static void ProcessSelectedModels()
        {
            try { Debug.Log(ProcessModels(Selection.objects.Select(o => AssetDatabase.GetAssetPath(o)))); }
            catch (Exception ex) { Debug.LogError(ex.Message); }
        }

        [MenuItem("Assets/XY Hub Tools/Model Material Importer/处理模型材质", true)]
        private static bool ProcessSelectedModelsValidate()
        {
            foreach (var obj in Selection.objects)
            {
                string path = AssetDatabase.GetAssetPath(obj);
                if (IsModelFile(path))
                    return true;
            }
            return false;
        }

        private static bool IsModelFile(string path)
        {
            string ext = Path.GetExtension(path).ToLower();
            return ext == ".fbx"
                || ext == ".obj"
                || ext == ".blend"
                || ext == ".dae"
                || ext == ".gltf"
                || ext == ".glb";
        }

        #endregion
    }

    /// <summary>
    /// 模型材质导入器设置
    /// </summary>
    public static class ModelMaterialImporterSettings
    {
        private const string PREFS_TEMPLATE_GUID = "ModelMaterialImporter_TemplateGuid";

        /// <summary>
        /// 当前选中的模板GUID
        /// </summary>
        public static string TemplateGuid
        {
            get => EditorPrefs.GetString(PREFS_TEMPLATE_GUID, "");
            set => EditorPrefs.SetString(PREFS_TEMPLATE_GUID, value);
        }

        /// <summary>
        /// 获取当前选中的模板
        /// </summary>
        public static ShaderMaterialTemplate GetCurrentTemplate()
        {
            string guid = TemplateGuid;
            if (string.IsNullOrEmpty(guid))
                return null;

            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path))
                return null;

            return AssetDatabase.LoadAssetAtPath<ShaderMaterialTemplate>(path);
        }

        /// <summary>
        /// 设置当前模板
        /// </summary>
        public static void SetCurrentTemplate(ShaderMaterialTemplate template)
        {
            if (template == null)
            {
                TemplateGuid = "";
                return;
            }

            string path = AssetDatabase.GetAssetPath(template);
            TemplateGuid = AssetDatabase.AssetPathToGUID(path);
        }
    }
}
