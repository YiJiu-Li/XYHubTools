using UnityEngine.UIElements;
using System;
using System.Collections.Generic;
using Framework.XYEditor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using YZJ.AnimationCreator;

namespace YZJ
{
    /// <summary>
    /// 动画模板工具面板 —— 精简版，仅控制模板加载与动画创建。
    /// 所有动画参数（Shader 属性名、出现/消失配置等）均在模板 ScriptableObject 上编辑。
    /// </summary>
    public class MaterialTransparencyAnimationPanel : IXYUIToolkitPanel
    {
        // ── 模板 ──────────────────────────────────────────────────────────────
        private MaterialTransparencyAnimationTemplate _currentTemplate;

        // ── 保存路径 ──────────────────────────────────────────────────────────
        private string _animationFolder = "Assets/Animations";

        // ── 材质设置 ──────────────────────────────────────────────────────────
        private bool _animateAllMaterials = true;
        private int _specificMaterialIndex = 0;

        // ── 重绘回调 ──────────────────────────────────────────────────────────
        private readonly Action _repaint;

        public MaterialTransparencyAnimationPanel(Action repaint = null)
        {
            _repaint = repaint ?? (() => { });
        }

        public void Init()
        {
            _animationFolder = EditorPrefs.GetString("MatTransAnim_Folder", "Assets/Animations");
            _animateAllMaterials = EditorPrefs.GetBool("MatTransAnim_AllMaterials", true);
            _specificMaterialIndex = EditorPrefs.GetInt("MatTransAnim_MatIndex", 0);
        }

        public void Cleanup()
        {
            EditorPrefs.SetString("MatTransAnim_Folder", _animationFolder);
            EditorPrefs.SetBool("MatTransAnim_AllMaterials", _animateAllMaterials);
            EditorPrefs.SetInt("MatTransAnim_MatIndex", _specificMaterialIndex);
        }

        public VisualElement CreateGUI()
        {
            var page = MediaForm.Page();
            var select = MediaForm.Card(page, "当前选中对象");
            var template = MediaForm.Card(page, "动画模板");
            var info = new VisualElement();
            var commands = new VisualElement();
            UnityEditor.UIElements.ObjectField choice = null;
            choice = XYUIToolkit.CreateObjectField<MaterialTransparencyAnimationTemplate>("当前模板", _currentTemplate, v =>
            {
                _currentTemplate = v;
                SyncTemplate();
            });
            template.Add(choice);
            template.Add(info);
            var buttons = MediaForm.Row(template);
            void New(string label, Func<MaterialTransparencyAnimationTemplate> factory, string name)
            {
                MediaForm.Button(buttons, label, () =>
                {
                    CreateAndSaveTemplate(factory(), name);
                    SyncTemplate();
                });
            }

            New("透明度模板", MaterialTransparencyAnimationTemplate.CreateTransparencyTemplate, "Transparency_Template");
            New("轴向溶解模板", MaterialTransparencyAnimationTemplate.CreateAxisDissolveTemplate, "AxisDissolve_Template");
            New("整体溶解模板", MaterialTransparencyAnimationTemplate.CreateOverallDissolveTemplate, "OverallDissolve_Template");
            var output = MediaForm.Card(page, "保存路径");
            var folder = MediaForm.Field(output, new TextField("输出目录"), _animationFolder, v => _animationFolder = v);
            MediaForm.Button(output, "选择目录", () =>
            {
                var path = EditorUtility.OpenFolderPanel("选择文件夹", Application.dataPath, "");
                if (string.IsNullOrEmpty(path))
                    return;
                var relative = FileUtil.GetProjectRelativePath(path);
                if (relative == "Assets" || relative.StartsWith("Assets/", StringComparison.Ordinal))
                    folder.value = relative;
                else
                    EditorUtility.DisplayDialog("输出目录", "请选择当前工程的 Assets 或其子目录。", "确定");
            });
            var material = MediaForm.Card(page, "材质设置");
            page.Add(commands);
            int lastSelection = int.MinValue, revision = -1;
            void SyncSelection()
            {
                select.Clear();
                select.Add(XYUIToolkit.SectionHeader("当前选中对象"));
                material.Clear();
                material.Add(XYUIToolkit.SectionHeader("材质设置"));
                lastSelection = Selection.activeInstanceID;
                var go = Selection.activeGameObject;
                if (!go)
                {
                    MediaForm.Help(select, "请选择一个带有 Renderer 的对象。", HelpBoxMessageType.Warning);
                    return;
                }

                var(mesh, skin, sprite, total) = CountRenderers(go);
                var renderer = go.GetComponent<Renderer>();
                MediaForm.Note(select, $"{go.name} · 材质 {total} 个 · Mesh {mesh} / Skinned {skin} / Sprite {sprite}");
                if (renderer)
                    MediaForm.Note(select, $"根物体材质数量：{renderer.sharedMaterials.Length}");
                if (mesh + skin + sprite == 0)
                    MediaForm.Help(select, "选中的对象没有支持的 Renderer。", HelpBoxMessageType.Warning);
                int children = go.GetComponentsInChildren<Renderer>().Length;
                if (children > 1)
                    MediaForm.Note(material, $"将遍历 {children} 个 Renderer。");
                var mats = renderer ? renderer.sharedMaterials : null;
                if (mats == null || mats.Length < 2)
                    return;
                MediaForm.Check(material, "动画所有材质", _animateAllMaterials, v =>
                {
                    _animateAllMaterials = v;
                    SyncSelection();
                });
                if (!_animateAllMaterials)
                {
                    _specificMaterialIndex = Mathf.Clamp(_specificMaterialIndex, 0, mats.Length - 1);
                    var label = new Label();
                    void Index(int i)
                    {
                        _specificMaterialIndex = i;
                        label.text = "材质：" + (mats[i] ? mats[i].name : "未设置");
                    }

                    MediaForm.Field(material, new SliderInt("材质索引", 0, mats.Length - 1) { showInputField = true }, _specificMaterialIndex, Index);
                    material.Add(label);
                    Index(_specificMaterialIndex);
                }
            }

            void SyncTemplate()
            {
                var t = _currentTemplate;
                revision = t ? EditorUtility.GetDirtyCount(t) : -1;
                choice.SetValueWithoutNotify(t);
                info.Clear();
                commands.Clear();
                if (!t)
                {
                    MediaForm.Help(info, "请选择动画模板，或使用下方按钮创建。");
                    return;
                }

                string modules = (t.useTransparency ? "渐显 " : "") + (t.useOverall ? "整体 " : "") + (t.useAxisDissolve ? "轴向溶解 " : "") + (t.controlChildParticles ? "粒子" : "");
                MediaForm.Note(info, $"{t.templateName} · {t.frameRate} fps · 模块：{modules}");
                MediaForm.Note(info, $"出现 {t.appearConfig.duration:F2}s / 消失 {t.disappearConfig.duration:F2}s");
                MediaForm.Button(info, "在 Inspector 中编辑模板", () =>
                {
                    Selection.activeObject = t;
                    EditorGUIUtility.PingObject(t);
                });
                if (t.ActiveModuleCount == 0)
                {
                    MediaForm.Help(commands, "模板中没有启用任何动画模块。", HelpBoxMessageType.Warning);
                    return;
                }

                commands.Add(AnimationCreator.Editor.TimelinePreviewDrawer.CreatePreview(t));
                var actions = MediaForm.Card(commands, "创建动画");
                MediaForm.Button(actions, $"创建完整动画组（{t.ActiveModuleCount * 2} 个动画 + Controller）", CreateFullAnimationGroup, true);
                void Clips(string phase, string title, PhaseAnimationConfig cfg)
                {
                    actions.Add(XYUIToolkit.SectionHeader(title));
                    var row = MediaForm.Row(actions);
                    if (t.useAxisDissolve)
                        MediaForm.Button(row, phase + "_Axis", () => CreateSingleClip(phase, ClipType.Axis, cfg));
                    if (t.useOverall)
                        MediaForm.Button(row, phase + "_OverRall", () => CreateSingleClip(phase, ClipType.OverRall, cfg));
                    if (t.useTransparency)
                        MediaForm.Button(row, phase + "_Transprance", () => CreateSingleClip(phase, ClipType.Transprance, cfg));
                }

                Clips("chuxian", "出现", t.appearConfig);
                Clips("xiaoshi", "消失", t.disappearConfig);
            }

            SyncSelection();
            SyncTemplate();
            page.schedule.Execute(() =>
            {
                if (lastSelection != Selection.activeInstanceID)
                    SyncSelection();
                if (revision != (_currentTemplate ? EditorUtility.GetDirtyCount(_currentTemplate) : -1))
                    SyncTemplate();
            }).Every(300);
            MediaForm.Footer(page);
            return page;
        }

        /// <summary>统计所有支持的渲染器数量</summary>
        private (int meshCount, int skinnedCount, int spriteCount, int totalMats) CountRenderers(
            GameObject go
        )
        {
            var meshRenderers = go.GetComponentsInChildren<MeshRenderer>(true);
            var skinnedRenderers = go.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var spriteRenderers = go.GetComponentsInChildren<SpriteRenderer>(true);

            int totalMats = 0;
            foreach (var r in meshRenderers)
                if (r != null)
                    totalMats += r.sharedMaterials.Length;
            foreach (var r in skinnedRenderers)
                if (r != null)
                    totalMats += r.sharedMaterials.Length;
            foreach (var r in spriteRenderers)
                if (r != null)
                    totalMats += r.sharedMaterials.Length;

            return (
                meshRenderers.Length,
                skinnedRenderers.Length,
                spriteRenderers.Length,
                totalMats
            );
        }


        #region Animation Creation

        private void CreateSingleClip(string phase, ClipType type, PhaseAnimationConfig cfg)
        {
            var go = Selection.activeGameObject;
            if (!ValidateSelection(go))
                return;

            InstantiateParticlePrefabs(go);

            if (type == ClipType.Axis)
                MaterialKeywordHelper.ApplyAxisKeywordToMaterials(
                    go,
                    cfg.axisDirection,
                    _currentTemplate.axisProperty
                );

            var builder = new AnimationClipBuilder(
                _currentTemplate,
                _animateAllMaterials,
                _specificMaterialIndex
            );
            string clipName = $"{go.name}_{phase}_{type}";
            var clip = builder.BuildClip(clipName, type, cfg, go, phase == "chuxian");

            if (clip != null)
                SaveClip(clip, clipName);
        }

        private void CreateFullAnimationGroup()
        {
            var go = Selection.activeGameObject;
            if (!ValidateSelection(go))
                return;

            InstantiateParticlePrefabs(go);
            EnsureFolder(_animationFolder);

            var builder = new AnimationClipBuilder(
                _currentTemplate,
                _animateAllMaterials,
                _specificMaterialIndex
            );
            var appearCfg = _currentTemplate.appearConfig;
            var disappearCfg = _currentTemplate.disappearConfig;

            // 收集启用的模块
            var enabledTypes = new List<ClipType>();
            if (_currentTemplate.useAxisDissolve)
                enabledTypes.Add(ClipType.Axis);
            if (_currentTemplate.useOverall)
                enabledTypes.Add(ClipType.OverRall);
            if (_currentTemplate.useTransparency)
                enabledTypes.Add(ClipType.Transprance);

            // 设置 Axis keyword
            if (_currentTemplate.useAxisDissolve)
            {
                MaterialKeywordHelper.ApplyAxisKeywordToMaterials(
                    go,
                    appearCfg.axisDirection,
                    _currentTemplate.axisProperty
                );
                if (disappearCfg.axisDirection != appearCfg.axisDirection)
                    MaterialKeywordHelper.ApplyAxisKeywordToMaterials(
                        go,
                        disappearCfg.axisDirection,
                        _currentTemplate.axisProperty
                    );
            }

            // 构建剪辑
            var savedClips = new List<(string name, AnimationClip clip, string path)>();
            foreach (ClipType type in enabledTypes)
            {
                string appearName = $"{go.name}_chuxian_{type}";
                var appearClip = builder.BuildClip(appearName, type, appearCfg, go, true);
                if (appearClip != null)
                {
                    string path = AssetDatabase.GenerateUniqueAssetPath(
                        $"{_animationFolder}/{appearName}.anim"
                    );
                    AssetDatabase.CreateAsset(appearClip, path);
                    savedClips.Add((appearName, appearClip, path));
                }

                string disappearName = $"{go.name}_xiaoshi_{type}";
                var disappearClip = builder.BuildClip(disappearName, type, disappearCfg, go, false);
                if (disappearClip != null)
                {
                    string path = AssetDatabase.GenerateUniqueAssetPath(
                        $"{_animationFolder}/{disappearName}.anim"
                    );
                    AssetDatabase.CreateAsset(disappearClip, path);
                    savedClips.Add((disappearName, disappearClip, path));
                }
            }

            // 创建 Controller
            CreateAnimatorController(go, savedClips);
        }

        private void CreateAnimatorController(
            GameObject go,
            List<(string name, AnimationClip clip, string path)> clips
        )
        {
            string ctrlPath = AssetDatabase.GenerateUniqueAssetPath(
                $"{_animationFolder}/{go.name}_TransparencyController.controller"
            );
            var controller = AnimatorController.CreateAnimatorControllerAtPath(ctrlPath);

            var rootSM = controller.layers[0].stateMachine;
            var idleState = rootSM.AddState("Idle");
            rootSM.defaultState = idleState;

            foreach (var (name, clip, _) in clips)
            {
                string triggerName = name.Replace(go.name + "_", "");
                controller.AddParameter(triggerName, AnimatorControllerParameterType.Trigger);
                var state = rootSM.AddState(triggerName);
                state.motion = clip;
            }

            // 挂载 Animator (支持 Prefab)
            var animator = go.GetComponent<Animator>();
            if (animator == null)
            {
                animator = Undo.AddComponent<Animator>(go);
            }
            animator.runtimeAnimatorController = controller;
            EditorUtility.SetDirty(go);

            AssetDatabase.SaveAssets();

            Debug.Log($"✓ 已创建完整动画组 ({clips.Count} 个剪辑): {ctrlPath}");
            EditorUtility.DisplayDialog(
                "完成",
                $"已创建 {clips.Count} 个动画剪辑 + AnimatorController",
                "确定"
            );

            Selection.activeObject = controller;
            EditorGUIUtility.PingObject(controller);
        }

        #endregion

        #region Utilities

        private void CreateAndSaveTemplate(
            MaterialTransparencyAnimationTemplate tpl,
            string defaultName
        )
        {
            string path = EditorUtility.SaveFilePanelInProject(
                "保存动画模板",
                defaultName,
                "asset",
                "选择模板保存位置",
                "Assets/Editor/Apps/AnimationCreator"
            );

            if (string.IsNullOrEmpty(path))
                return;

            AssetDatabase.CreateAsset(tpl, path);
            AssetDatabase.SaveAssets();
            _currentTemplate = tpl;
            Selection.activeObject = tpl;
            Debug.Log($"<color=green>[MaterialTransparencyAnim]</color> 已创建模板: {path}");
            _repaint();
        }

        private void InstantiateParticlePrefabs(GameObject go)
        {
            if (_currentTemplate == null || !_currentTemplate.controlChildParticles)
                return;

            var prefab = _currentTemplate.particlePrefab;
            if (prefab == null)
                return;

            // 获取所有支持的渲染器类型
            var allRenderers = new System.Collections.Generic.List<Renderer>();
            allRenderers.AddRange(go.GetComponentsInChildren<MeshRenderer>(true));
            allRenderers.AddRange(go.GetComponentsInChildren<SkinnedMeshRenderer>(true));
            allRenderers.AddRange(go.GetComponentsInChildren<SpriteRenderer>(true));

            int count = 0;

            foreach (var renderer in allRenderers)
            {
                if (renderer == null)
                    continue;

                bool alreadyExists = false;
                foreach (Transform child in renderer.transform)
                {
                    if (child.name == prefab.name || child.name.StartsWith(prefab.name))
                    {
                        alreadyExists = true;
                        break;
                    }
                }

                if (alreadyExists)
                    continue;

                var instance = (GameObject)
                    PrefabUtility.InstantiatePrefab(prefab, renderer.transform);
                if (instance != null)
                {
                    instance.name = prefab.name;
                    instance.transform.localPosition = Vector3.zero;
                    instance.transform.localRotation = Quaternion.identity;
                    instance.transform.localScale = Vector3.one;

                    // 根据渲染器类型设置粒子系统形状
                    var ps = instance.GetComponent<ParticleSystem>();
                    if (ps != null)
                    {
                        var shape = ps.shape;
                        if (renderer is MeshRenderer meshRenderer)
                        {
                            shape.shapeType = ParticleSystemShapeType.MeshRenderer;
                            shape.meshRenderer = meshRenderer;
                        }
                        else if (renderer is SkinnedMeshRenderer skinnedRenderer)
                        {
                            shape.shapeType = ParticleSystemShapeType.SkinnedMeshRenderer;
                            shape.skinnedMeshRenderer = skinnedRenderer;
                        }
                        else if (renderer is SpriteRenderer spriteRenderer)
                        {
                            shape.shapeType = ParticleSystemShapeType.SpriteRenderer;
                            shape.spriteRenderer = spriteRenderer;
                        }
                    }

                    Undo.RegisterCreatedObjectUndo(instance, "Instantiate Particle Prefab");
                    count++;
                }
            }

            if (count > 0)
                Debug.Log(
                    $"[MaterialTransparencyAnim] 已为 {count} 个 Renderer 创建粒子预制体实例"
                );
        }

        private bool ValidateSelection(GameObject go)
        {
            if (go == null)
            {
                EditorUtility.DisplayDialog("提示", "请选择带有 Renderer 的对象", "确定");
                return false;
            }

            // 检查是否有任何支持的渲染器类型
            bool hasMesh =
                go.GetComponent<MeshRenderer>() != null
                || go.GetComponentInChildren<MeshRenderer>() != null;
            bool hasSkinned =
                go.GetComponent<SkinnedMeshRenderer>() != null
                || go.GetComponentInChildren<SkinnedMeshRenderer>() != null;
            bool hasSprite =
                go.GetComponent<SpriteRenderer>() != null
                || go.GetComponentInChildren<SpriteRenderer>() != null;

            if (!hasMesh && !hasSkinned && !hasSprite)
            {
                EditorUtility.DisplayDialog(
                    "提示",
                    "请选择带有 Renderer 的对象\n(支持: MeshRenderer, SkinnedMeshRenderer, SpriteRenderer)",
                    "确定"
                );
                return false;
            }
            return true;
        }

        private void SaveClip(AnimationClip clip, string clipName)
        {
            EnsureFolder(_animationFolder);
            string path = AssetDatabase.GenerateUniqueAssetPath(
                $"{_animationFolder}/{clipName}.anim"
            );
            AssetDatabase.CreateAsset(clip, path);
            AssetDatabase.SaveAssets();
            Debug.Log($"✓ 动画已创建: {path}");
            Selection.activeObject = clip;
            EditorGUIUtility.PingObject(clip);
        }

        private void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
                return;

            string[] folders = path.Split('/');
            string currentPath = folders[0];
            for (int i = 1; i < folders.Length; i++)
            {
                string newPath = currentPath + "/" + folders[i];
                if (!AssetDatabase.IsValidFolder(newPath))
                    AssetDatabase.CreateFolder(currentPath, folders[i]);
                currentPath = newPath;
            }
        }

        #endregion
    }
}
