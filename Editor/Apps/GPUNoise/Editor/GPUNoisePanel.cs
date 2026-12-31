using UnityEngine.UIElements;
using UnityEditor.UIElements;
using System;
using System.Collections.Generic;
using System.IO;
using Framework.XYEditor;
using UnityEditor;
using UnityEngine;

namespace Framework.GPUNoise.Editor
{
    /// <summary>
    /// GPU 噪声面板：Hub 与独立窗共享同一原生 UI Toolkit 界面，
    /// 也可由 GPUNoiseToolWindow 作为独立窗口使用。
    /// </summary>
    public class GPUNoisePanel : IXYUIToolkitPanel
    {
        // ── 噪声设置 ──────────────────────────────────────────────────────
        private ComputeShader computeShader;
        private NoiseType noiseType = NoiseType.Perlin;
        private int resolution = 512;
        private float scale = 10f;
        private Vector2 offset = Vector2.zero;
        private float seed = 0f;

        // ── FBM / Ridged / Turbulence ────────────────────────────────────
        private int octaves = 4;
        private float persistence = 0.5f;
        private float lacunarity = 2f;

        // ── 输出设置 ─────────────────────────────────────────────────────
        private bool invert = false;
        private Color tintColor = Color.white;
        private bool seamless = false;
        private float contrast = 1f;
        private float brightness = 0f;

        // ── 法线贴图 ─────────────────────────────────────────────────────
        private float normalStrength = 1f;

        // ── 域变形 ───────────────────────────────────────────────────────
        private bool enableDomainWarp = false;
        private float warpStrength = 0.5f;
        private float warpScale = 5f;
        private int warpIterations = 2;

        // ── 渐变映射 ─────────────────────────────────────────────────────
        private bool enableGradientMap = false;
        private Texture2D gradientTexture;

        // ── 噪声混合 ─────────────────────────────────────────────────────
        private bool enableBlend = false;
        private Texture2D blendTexture;
        private NoiseBlendMode blendMode = NoiseBlendMode.Mix;
        private float blendFactor = 0.5f;

        // ── 预览 ─────────────────────────────────────────────────────────
        private Texture2D previewTexture;
        private GPUNoiseGenerator _generator;
        private NoisePreset[] _builtInPresets;
        private bool autoPreview = true;

        // ── 批量生成 ─────────────────────────────────────────────────────
        private bool batchMode = false;
        private int batchCount = 4;
        private string batchPrefix = "Noise";

        // ── 预设系统 ─────────────────────────────────────────────────────
        private NoisePreset currentPreset;
        private int selectedBuiltInPreset = -1;

        // ── 历史记录 ─────────────────────────────────────────────────────
        private List<NoiseHistoryEntry> history = new List<NoiseHistoryEntry>();
        private int historyIndex = -1;
        private const int MaxHistoryCount = 20;

        // ── 折叠状态 ─────────────────────────────────────────────────────
        private bool showDomainWarp = false;
        private bool showGradientMap = false;
        private bool showNoiseBlend = false;
        private bool showPresets = false;
        private bool showHistory = false;

        // ── 重绘回调（供主窗口/工具集调用 Repaint）─────────────────────
        private Action _repaintAction;

        // ── 静态数据 ─────────────────────────────────────────────────────
        private static readonly string[] noiseTypeNames =
        {
            "Perlin (柏林噪声)",
            "Simplex (单形噪声)",
            "Worley (细胞噪声)",
            "Value (值噪声)",
            "FBM (分形噪声)",
            "Ridged (山脊噪声)",
            "Turbulence (湍流噪声)",
            "VoronoiEdge (沃罗诺伊边缘)",
        };

        private static readonly string[] blendModeNames =
        {
            "Mix (混合)",
            "Add (叠加)",
            "Multiply (正片叠底)",
            "Screen (滤色)",
            "Overlay (叠加)",
            "Difference (差值)",
        };

        private static readonly string[] builtInPresetNames =
        {
            "无",
            "Clouds (云层)",
            "Marble (大理石)",
            "Terrain (地形)",
            "Cells (细胞)",
            "Wood (木纹)",
            "Fire (火焰)",
        };

        [Serializable]
        private class NoiseHistoryEntry
        {
            public NoiseType noiseType;
            public int resolution;
            public float scale;
            public Vector2 offset;
            public float seed;
            public int octaves;
            public float persistence;
            public float lacunarity;
            public bool invert;
            public Color tintColor;
            public bool seamless;
            public float contrast;
            public float brightness;
            public float normalStrength;
            public bool enableDomainWarp;
            public float warpStrength;
            public float warpScale;
            public int warpIterations;
            public bool enableGradientMap;
            public Texture2D gradientTexture;
            public bool enableBlend;
            public Texture2D blendTexture;
            public NoiseBlendMode blendMode;
            public float blendFactor;
            public string timestamp;
        }

        // ═══════════════════════════════════════════════════════════════════
        //  公共 API
        // ═══════════════════════════════════════════════════════════════════

        /// <param name="repaint">当需要刷新时调用的委托，通常传入 EditorWindow.Repaint</param>
        public GPUNoisePanel(Action repaint = null)
        {
            _repaintAction = repaint ?? (() => { });
        }

        /// <summary>激活时调用（自动查找 Compute Shader）</summary>
        public void Init()
        {
            if (computeShader != null)
                return;

            string[] guids = AssetDatabase.FindAssets("NoiseCompute t:ComputeShader");
            if (guids.Length > 0)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[0]);
                computeShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
            }
        }

        /// <summary>停用时调用（清理预览纹理与缓存的生成器 / 预设）</summary>
        public void Cleanup()
        {
            CleanupPreview();
            if (_generator != null)
            {
                UnityEngine.Object.DestroyImmediate(_generator);
                _generator = null;
            }
            if (_builtInPresets != null)
            {
                foreach (var p in _builtInPresets)
                    if (p != null)
                        UnityEngine.Object.DestroyImmediate(p);
                _builtInPresets = null;
            }
        }

        public VisualElement CreateGUI()
        {
            var page = MediaForm.Page();
            var controls = new VisualElement();
            page.Add(controls);
            var image = new Image
            {
                scaleMode = ScaleMode.ScaleToFit
            };
            image.style.height = 260;
            image.style.flexGrow = 1;
            var preview = MediaForm.Card(page, "实时预览");
            preview.Add(image);
            bool pending = false;
            void SyncImage()
            {
                image.image = previewTexture;
                MediaForm.Visible(image, previewTexture != null);
            }

            void Changed()
            {
                if (!autoPreview || pending)
                    return;
                pending = true;
                page.schedule.Execute(() =>
                {
                    pending = false;
                    if (autoPreview && computeShader)
                        GeneratePreview();
                    SyncImage();
                }).StartingIn(40);
            }

            void Build()
            {
                controls.Clear();
                var common = MediaForm.Card(controls, "噪声生成");
                common.Add(XYUIToolkit.CreateObjectField<ComputeShader>("Compute Shader", computeShader, v =>
                {
                    computeShader = v;
                    Build();
                    Changed();
                }));
                MediaForm.Visible(preview, computeShader != null);
                if (!computeShader)
                {
                    MediaForm.Help(common, "请指定 NoiseCompute.compute。", HelpBoxMessageType.Warning);
                    return;
                }

                MediaForm.Choice(common, "噪声类型", (int)noiseType, noiseTypeNames, i =>
                {
                    noiseType = (NoiseType)i;
                    Build();
                    Changed();
                });
                int[] resolutions =
                {
                    128,
                    256,
                    512,
                    1024,
                    2048,
                    4096
                };
                MediaForm.Choice(common, "分辨率", Array.IndexOf(resolutions, resolution), Array.ConvertAll(resolutions, n => n.ToString()), i =>
                {
                    resolution = resolutions[i];
                    Changed();
                });
                void Range(VisualElement p, string n, float val, float min, float max, Action<float> change) => MediaForm.Field(p, new Slider(n, min, max) { showInputField = true }, val, v =>
                {
                    change(v);
                    Changed();
                });
                void Whole(VisualElement p, string n, int val, int min, int max, Action<int> change) => MediaForm.Field(p, new SliderInt(n, min, max) { showInputField = true }, val, v =>
                {
                    change(v);
                    Changed();
                });
                Range(common, "缩放", scale, .1f, 100, v => scale = v);
                MediaForm.Field(common, new Vector2Field("偏移"), offset, v =>
                {
                    offset = v;
                    Changed();
                });
                var seedField = MediaForm.Field(common, new FloatField("种子"), seed, v =>
                {
                    seed = v;
                    Changed();
                });
                MediaForm.Button(common, "随机种子", () => seedField.value = UnityEngine.Random.Range(-10000f, 10000f));
                if (noiseType == NoiseType.FBM || noiseType == NoiseType.Ridged || noiseType == NoiseType.Turbulence)
                {
                    Whole(common, "八度数", octaves, 1, 8, v => octaves = v);
                    Range(common, "持续度", persistence, 0, 1, v => persistence = v);
                    Range(common, "隙度", lacunarity, 1, 4, v => lacunarity = v);
                }

                MediaForm.Check(common, "反转", invert, v =>
                {
                    invert = v;
                    Changed();
                });
                MediaForm.Check(common, "无缝", seamless, v =>
                {
                    seamless = v;
                    Changed();
                });
                common.Add(XYUIToolkit.CreateColorField("色调", tintColor, v =>
                {
                    tintColor = v;
                    Changed();
                }));
                Range(common, "对比度", contrast, .5f, 3, v => contrast = v);
                Range(common, "亮度", brightness, -.5f, .5f, v => brightness = v);
                var extra = MediaForm.Card(controls, "高级设置");
                var warp = MediaForm.Fold(extra, "域变形 · Domain Warping", showDomainWarp, v => showDomainWarp = v);
                MediaForm.Check(warp, "启用域变形", enableDomainWarp, v =>
                {
                    enableDomainWarp = v;
                    Build();
                    Changed();
                });
                if (enableDomainWarp)
                {
                    Range(warp, "变形强度", warpStrength, 0, 2, v => warpStrength = v);
                    Range(warp, "变形缩放", warpScale, .1f, 50, v => warpScale = v);
                    Whole(warp, "迭代次数", warpIterations, 1, 4, v => warpIterations = v);
                }

                var grad = MediaForm.Fold(extra, "渐变映射", showGradientMap, v => showGradientMap = v);
                MediaForm.Check(grad, "启用渐变映射", enableGradientMap, v =>
                {
                    enableGradientMap = v;
                    Build();
                    Changed();
                });
                if (enableGradientMap)
                {
                    grad.Add(XYUIToolkit.CreateObjectField<Texture2D>("渐变纹理", gradientTexture, v =>
                    {
                        gradientTexture = v;
                        Changed();
                    }));
                    MediaForm.Note(grad, "使用 1×N 或 N×1 的渐变纹理进行颜色映射。");
                }

                var blend = MediaForm.Fold(extra, "噪声混合", showNoiseBlend, v => showNoiseBlend = v);
                MediaForm.Check(blend, "启用噪声混合", enableBlend, v =>
                {
                    enableBlend = v;
                    Build();
                    Changed();
                });
                if (enableBlend)
                {
                    blend.Add(XYUIToolkit.CreateObjectField<Texture2D>("混合纹理", blendTexture, v =>
                    {
                        blendTexture = v;
                        Changed();
                    }));
                    MediaForm.Choice(blend, "混合模式", (int)blendMode, blendModeNames, i =>
                    {
                        blendMode = (NoiseBlendMode)i;
                        Changed();
                    });
                    Range(blend, "混合因子", blendFactor, 0, 1, v => blendFactor = v);
                }

                var presets = MediaForm.Fold(extra, "预设", showPresets, v => showPresets = v);
                MediaForm.Choice(presets, "内置预设", selectedBuiltInPreset + 1, builtInPresetNames, i =>
                {
                    selectedBuiltInPreset = i - 1;
                    if (i > 0)
                        ApplyBuiltInPreset(i - 1);
                    Build();
                    SyncImage();
                });
                presets.Add(XYUIToolkit.CreateObjectField<NoisePreset>("自定义预设", currentPreset, v =>
                {
                    currentPreset = v;
                    Build();
                }));
                var pr = MediaForm.Row(presets);
                MediaForm.Button(pr, "加载预设", () =>
                {
                    LoadFromPreset(currentPreset);
                    Build();
                    SyncImage();
                }).SetEnabled(currentPreset != null);
                MediaForm.Button(pr, "保存预设", () =>
                {
                    SaveToPreset();
                    Build();
                });
                var hist = MediaForm.Fold(extra, $"历史记录（{history.Count}）", showHistory, v => showHistory = v);
                void Restore(int i)
                {
                    historyIndex = i;
                    RestoreFromHistory(i);
                    Build();
                    SyncImage();
                }

                var hr = MediaForm.Row(hist);
                MediaForm.Button(hr, "撤销", () => Restore(historyIndex - 1)).SetEnabled(historyIndex > 0);
                MediaForm.Button(hr, "重做", () => Restore(historyIndex + 1)).SetEnabled(historyIndex < history.Count - 1);
                MediaForm.Button(hr, "清除", () =>
                {
                    history.Clear();
                    historyIndex = -1;
                    Build();
                });
                for (int i = history.Count - 1; i >= Mathf.Max(0, history.Count - 5); i--)
                {
                    int idx = i;
                    var entry = history[i];
                    MediaForm.Button(hist, (i == historyIndex ? "● " : "") + entry.timestamp + " · " + noiseTypeNames[(int)entry.noiseType], () => Restore(idx));
                }

                var exports = MediaForm.Card(controls, "生成与导出");
                Range(exports, "法线强度", normalStrength, .1f, 10, v => normalStrength = v);
                var batch = MediaForm.Fold(exports, "批量生成", batchMode, v => batchMode = v);
                var batchButton = MediaForm.Button(batch, "批量生成", BatchSave);
                Whole(batch, "数量", batchCount, 2, 16, v =>
                {
                    batchCount = v;
                    batchButton.text = $"批量生成（{v} 张）";
                });
                batchButton.text = $"批量生成（{batchCount} 张）";
                MediaForm.Field(batch, new TextField("前缀"), batchPrefix, v => batchPrefix = v);
                MediaForm.Check(exports, "自动预览", autoPreview, v =>
                {
                    autoPreview = v;
                    Changed();
                });
                var actions = MediaForm.Row(exports);
                MediaForm.Button(actions, "生成预览", () =>
                {
                    GeneratePreview();
                    SyncImage();
                }, true);
                MediaForm.Button(actions, "保存 PNG", SaveAsPNG);
                MediaForm.Button(actions, "保存法线", SaveNormalMap);
            }

            Build();
            SyncImage();
            MediaForm.Footer(page);
            return page;
        }


        private void GeneratePreview()
        {
            if (computeShader == null)
                return;
            CleanupPreview();

            var generator = EnsureGenerator();
            generator.Resolution = Mathf.Min(resolution, 256);

            previewTexture = generator.GenerateNoiseTexture2D();

            _repaintAction?.Invoke();
        }

        private void CleanupPreview()
        {
            if (previewTexture != null)
            {
                UnityEngine.Object.DestroyImmediate(previewTexture);
                previewTexture = null;
            }
        }

        private Texture2D GenerateFullTexture()
        {
            var generator = EnsureGenerator();
            return generator.GenerateNoiseTexture2D();
        }

        /// <summary>复用同一个生成器实例，避免每次生成都 CreateInstance / DestroyImmediate。</summary>
        private GPUNoiseGenerator EnsureGenerator()
        {
            if (_generator == null)
                _generator = ScriptableObject.CreateInstance<GPUNoiseGenerator>();
            ConfigureGenerator(_generator);
            return _generator;
        }

        /// <summary>判断路径是否位于工程的 Assets 目录内（规范化后比较，避免大小写/分隔符误判）。</summary>
        private static bool IsUnderAssets(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;
            try
            {
                string assets = Path.GetFullPath(Application.dataPath)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string full = Path.GetFullPath(path);
                return full.StartsWith(
                        assets + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase
                    )
                    || string.Equals(full, assets, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private void ConfigureGenerator(GPUNoiseGenerator generator)
        {
            generator.NoiseComputeShader = computeShader;
            generator.NoiseType = noiseType;
            generator.Resolution = resolution;
            generator.Scale = scale;
            generator.Offset = offset;
            generator.Seed = seed;
            generator.Octaves = octaves;
            generator.Persistence = persistence;
            generator.Lacunarity = lacunarity;
            generator.Invert = invert;
            generator.TintColor = tintColor;
            generator.Seamless = seamless;
            generator.Contrast = contrast;
            generator.Brightness = brightness;
            generator.NormalStrength = normalStrength;
            generator.EnableDomainWarp = enableDomainWarp;
            generator.WarpStrength = warpStrength;
            generator.WarpScale = warpScale;
            generator.WarpIterations = warpIterations;
            generator.EnableGradientMap = enableGradientMap;
            generator.GradientTexture = gradientTexture;
            generator.EnableBlend = enableBlend;
            generator.BlendTexture = blendTexture;
            generator.BlendMode = blendMode;
            generator.BlendFactor = blendFactor;
        }

        private void SaveAsPNG()
        {
            if (computeShader == null)
            {
                EditorUtility.DisplayDialog("错误", "请先设置 Compute Shader!", "确定");
                return;
            }
            string path = EditorUtility.SaveFilePanel(
                "保存噪声图",
                Application.dataPath,
                $"Noise_{noiseType}_{resolution}",
                "png"
            );
            if (string.IsNullOrEmpty(path))
                return;
            var tex = GenerateFullTexture();
            if (tex == null)
                return;
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            if (IsUnderAssets(path))
                AssetDatabase.Refresh();
            EditorUtility.DisplayDialog("成功", $"噪声图已保存到:\n{path}", "确定");
        }

        private void SaveNormalMap()
        {
            if (computeShader == null)
            {
                EditorUtility.DisplayDialog("错误", "请先设置 Compute Shader!", "确定");
                return;
            }
            string path = EditorUtility.SaveFilePanel(
                "保存法线贴图",
                Application.dataPath,
                $"Normal_{noiseType}_{resolution}",
                "png"
            );
            if (string.IsNullOrEmpty(path))
                return;
            var generator = EnsureGenerator();
            var normalTex = generator.GenerateNormalMap();
            if (normalTex == null)
                return;
            File.WriteAllBytes(path, normalTex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(normalTex);
            if (IsUnderAssets(path))
                AssetDatabase.Refresh();
            EditorUtility.DisplayDialog("成功", $"法线贴图已保存到:\n{path}", "确定");
        }

        private void BatchSave()
        {
            string folder = EditorUtility.SaveFolderPanel(
                "选择保存文件夹",
                Application.dataPath,
                ""
            );
            if (string.IsNullOrEmpty(folder))
                return;
            float originalSeed = seed;
            try
            {
                for (int i = 0; i < batchCount; i++)
                {
                    seed = originalSeed + i * 100f;
                    var tex = GenerateFullTexture();
                    if (tex == null)
                        continue;
                    try
                    {
                        File.WriteAllBytes(
                            Path.Combine(folder, $"{batchPrefix}_{noiseType}_{i:D2}.png"),
                            tex.EncodeToPNG()
                        );
                    }
                    finally
                    {
                        UnityEngine.Object.DestroyImmediate(tex);
                    }
                    EditorUtility.DisplayProgressBar(
                        "批量生成",
                        $"正在生成 {i + 1}/{batchCount}",
                        (float)(i + 1) / batchCount
                    );
                }
            }
            finally
            {
                seed = originalSeed;
                EditorUtility.ClearProgressBar();
            }
            if (IsUnderAssets(folder))
                AssetDatabase.Refresh();
            EditorUtility.DisplayDialog("完成", $"已生成 {batchCount} 张噪声图!", "确定");
        }

        // ═══════════════════════════════════════════════════════════════════
        //  预设 / 历史
        // ═══════════════════════════════════════════════════════════════════

        private void ApplyBuiltInPreset(int index)
        {
            if (_builtInPresets == null)
                _builtInPresets = NoisePreset.CreateBuiltInPresets();
            if (index >= 0 && index < _builtInPresets.Length)
                LoadFromPreset(_builtInPresets[index]);
        }

        private void LoadFromPreset(NoisePreset preset)
        {
            SaveToHistory();
            noiseType = preset.noiseType;
            resolution = preset.resolution;
            scale = preset.scale;
            offset = preset.offset;
            seed = preset.seed;
            octaves = preset.octaves;
            persistence = preset.persistence;
            lacunarity = preset.lacunarity;
            invert = preset.invert;
            tintColor = preset.tintColor;
            seamless = preset.seamless;
            contrast = preset.contrast;
            brightness = preset.brightness;
            normalStrength = preset.normalStrength;
            enableDomainWarp = preset.enableDomainWarp;
            warpStrength = preset.warpStrength;
            warpScale = preset.warpScale;
            warpIterations = preset.warpIterations;
            enableGradientMap = preset.enableGradientMap;
            gradientTexture = preset.gradientTexture;
            enableBlend = preset.enableBlend;
            blendTexture = preset.blendTexture;
            blendMode = preset.blendMode;
            blendFactor = preset.blendFactor;
            if (autoPreview)
                GeneratePreview();
        }

        private void SaveToPreset()
        {
            string path = EditorUtility.SaveFilePanelInProject(
                "保存预设",
                "NewNoisePreset",
                "asset",
                "选择保存位置"
            );
            if (string.IsNullOrEmpty(path))
                return;
            var preset = ScriptableObject.CreateInstance<NoisePreset>();
            preset.noiseType = noiseType;
            preset.resolution = resolution;
            preset.scale = scale;
            preset.offset = offset;
            preset.seed = seed;
            preset.octaves = octaves;
            preset.persistence = persistence;
            preset.lacunarity = lacunarity;
            preset.invert = invert;
            preset.tintColor = tintColor;
            preset.seamless = seamless;
            preset.contrast = contrast;
            preset.brightness = brightness;
            preset.normalStrength = normalStrength;
            preset.enableDomainWarp = enableDomainWarp;
            preset.warpStrength = warpStrength;
            preset.warpScale = warpScale;
            preset.warpIterations = warpIterations;
            preset.enableGradientMap = enableGradientMap;
            preset.gradientTexture = gradientTexture;
            preset.enableBlend = enableBlend;
            preset.blendTexture = blendTexture;
            preset.blendMode = blendMode;
            preset.blendFactor = blendFactor;
            AssetDatabase.CreateAsset(preset, path);
            AssetDatabase.SaveAssets();
            currentPreset = preset;
            EditorGUIUtility.PingObject(preset);
        }

        private void SaveToHistory()
        {
            if (historyIndex < history.Count - 1)
                history.RemoveRange(historyIndex + 1, history.Count - historyIndex - 1);
            history.Add(
                new NoiseHistoryEntry
                {
                    noiseType = noiseType,
                    resolution = resolution,
                    scale = scale,
                    offset = offset,
                    seed = seed,
                    octaves = octaves,
                    persistence = persistence,
                    lacunarity = lacunarity,
                    invert = invert,
                    tintColor = tintColor,
                    seamless = seamless,
                    contrast = contrast,
                    brightness = brightness,
                    normalStrength = normalStrength,
                    enableDomainWarp = enableDomainWarp,
                    warpStrength = warpStrength,
                    warpScale = warpScale,
                    warpIterations = warpIterations,
                    enableGradientMap = enableGradientMap,
                    gradientTexture = gradientTexture,
                    enableBlend = enableBlend,
                    blendTexture = blendTexture,
                    blendMode = blendMode,
                    blendFactor = blendFactor,
                    timestamp = DateTime.Now.ToString("HH:mm:ss"),
                }
            );
            historyIndex = history.Count - 1;
            if (history.Count > MaxHistoryCount)
            {
                history.RemoveAt(0);
                historyIndex--;
            }
        }

        private void RestoreFromHistory(int index)
        {
            if (index < 0 || index >= history.Count)
                return;
            var e = history[index];
            noiseType = e.noiseType;
            resolution = e.resolution > 0 ? e.resolution : resolution;
            scale = e.scale;
            offset = e.offset;
            seed = e.seed;
            octaves = e.octaves;
            persistence = e.persistence;
            lacunarity = e.lacunarity;
            invert = e.invert;
            tintColor = e.tintColor;
            seamless = e.seamless;
            contrast = e.contrast;
            brightness = e.brightness;
            normalStrength = e.normalStrength;
            enableDomainWarp = e.enableDomainWarp;
            warpStrength = e.warpStrength;
            warpScale = e.warpScale;
            warpIterations = e.warpIterations;
            enableGradientMap = e.enableGradientMap;
            gradientTexture = e.gradientTexture;
            enableBlend = e.enableBlend;
            blendTexture = e.blendTexture;
            blendMode = e.blendMode;
            blendFactor = e.blendFactor;
            if (autoPreview)
                GeneratePreview();
        }
    }
}
