using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Framework.XYEditor.Agent;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Tools
{
    /// <summary>
    /// Rokid / 功能模板：按智能体安装目录动态列出功能模板 Markdown。
    /// 页面按「玩法效果 → 如何接入 → 逐文件源码预览与复制」组织；
    /// 模板正文与源码都读取智能体安装目录（与 AI 读取同一份文件），面板不另存副本。
    /// 新增模板只需放入同格式 Markdown，并把源码放进与 Markdown 同名的目录。
    /// </summary>
    [XYTool(tags: new[] { "Rokid", "功能模板", "模板", "双手射击" })]
    public sealed class FeatureTemplatesTool : IXYEditorTool
    {
        private const float WideLayoutWidth = 640f;
        private const float TemplateListWidth = 200f;
        private const float SourceListWidth = 190f;
        private static readonly string[] Tabs = { "玩法效果", "如何接入", "源码" };

        private sealed class SourceFile
        {
            public string FileName;
            public string Path;
            public string Content;
            public string Error;
            public int LineCount;
            public bool Loaded;
            public bool Readable => Error == null && Content != null;
            public string Summary =>
                LineCount > 0 ? LineCount + " 行" : (Loaded ? "空文件" : "…");

            /// <summary>首次需要时才读取文件内容（避免 OnEnable 时一次性读入全部模板源码）。</summary>
            public void EnsureLoaded()
            {
                if (Loaded)
                    return;
                Loaded = true;
                try
                {
                    Content = File.ReadAllText(Path, Encoding.UTF8);
                    LineCount = Content == null
                        ? 0
                        : Content.Replace("\r\n", "\n").Split('\n').Length;
                }
                catch (Exception ex)
                {
                    Error = ex.Message;
                }
            }
        }

        private sealed class FeatureEntry
        {
            public string FileName;
            public string Name;
            public string Path;
            public string Content;
            public string Error;
            public string SourceDirectory;
            public string SourceError;
            public readonly List<SourceFile> Sources = new List<SourceFile>();
            public bool Readable => Error == null;
            public bool HasSources => Sources.Count > 0;
            public int SourceCount => Sources.Count;
        }

        private readonly List<FeatureEntry> _entries = new List<FeatureEntry>();
        private int _selected;
        private int _tab;
        private int _sourceIndex;
        private Vector2 _listScroll;
        private Vector2 _bodyScroll;
        private Vector2 _sourceScroll;
        private Vector2 _sourceListScroll;
        private string _status = "";
        private string _notice = "";
        private bool _statusIsError;
        private string _featuresDirectory = "";
        private bool _readingInstalledCopy;
        private float _panelWidth;
        private string _importTargetDir = "Assets/Modules/MyPoi/Main/Scripts";
        private string _importNamespace = "";
        private bool _importOverwrite;

        public string ToolName => "功能模板";
        public string Category => "Rokid";
        public string Description => "先看玩法效果，再看接入步骤，最后逐文件查看并复制源码。";
        public string DocumentPath => null;
        public Texture2D Icon => EditorGUIUtility.FindTexture("TextAsset Icon");

        private static GUIStyle _bodyStyle;
        private static GUIStyle _codeStyle;
        private static GUIStyle _h2Style;
        private static GUIStyle _h3Style;
        private static GUIStyle _bulletStyle;

        public void OnEnable() => Scan();
        public void OnDisable() { }

        private void Scan()
        {
            _entries.Clear();
            _status = "";
            _notice = "";
            _statusIsError = false;
            _sourceIndex = 0;
            _sourceScroll = Vector2.zero;
            _sourceListScroll = Vector2.zero;

            string dir = ResolveFeaturesDirectory();
            if (!Directory.Exists(dir))
            {
                _status = "模板目录不存在：" + dir + "\n请确认插件已安装为最新版本。";
                _statusIsError = true;
                return;
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(dir, "*.md", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex)
            {
                _status = "读取模板目录失败：" + ex.Message;
                _statusIsError = true;
                return;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                var entry = new FeatureEntry
                {
                    FileName = Path.GetFileName(file),
                    Path = file
                };
                try
                {
                    entry.Content = File.ReadAllText(file, Encoding.UTF8);
                    entry.Name = ExtractTitle(entry.Content) ?? Path.GetFileNameWithoutExtension(file);
                }
                catch (Exception ex)
                {
                    // 单个文件不可读只影响该条目，其余条目照常可用。
                    entry.Name = Path.GetFileNameWithoutExtension(file) + "（读取失败）";
                    entry.Error = ex.Message;
                }

                LoadSources(entry, dir);
                _entries.Add(entry);
            }

            if (_entries.Count == 0)
            {
                _status = "模板目录为空：" + dir + "\n新增 Markdown 后点击“重新扫描”。";
                _statusIsError = true;
            }
            _selected = Mathf.Clamp(_selected, 0, Mathf.Max(0, _entries.Count - 1));
            ClampSourceIndex();
        }

        /// <summary>
        /// 优先读智能体安装目录（面板与 AI 同一份文件）；安装缺失时回退到插件内置副本。
        /// </summary>
        private string ResolveFeaturesDirectory()
        {
            string installed = Path.Combine(XYUnityAgentService.InstallPath, "references", "features");
            if (Directory.Exists(installed))
            {
                _featuresDirectory = installed;
                _readingInstalledCopy = true;
                return _featuresDirectory;
            }

            _featuresDirectory = Path.Combine(
                XYUnityAgentService.SourceRoot, "skills", XYUnityAgentService.SkillId, "references", "features");
            _readingInstalledCopy = false;
            return _featuresDirectory;
        }

        private static void LoadSources(FeatureEntry entry, string featuresDirectory)
        {
            entry.SourceDirectory = Path.Combine(
                featuresDirectory, Path.GetFileNameWithoutExtension(entry.FileName));
            if (!Directory.Exists(entry.SourceDirectory))
            {
                entry.SourceError = "此模板没有附带源码文件。";
                return;
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(entry.SourceDirectory, "*.cs", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex)
            {
                entry.SourceError = "读取源码目录失败：" + ex.Message;
                return;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                // 只登记路径，内容等真正显示/复制时再读取
                entry.Sources.Add(
                    new SourceFile { FileName = Path.GetFileName(file), Path = file }
                );
            }

            if (entry.Sources.Count == 0)
                entry.SourceError = "源码目录中没有 .cs 文件：" + entry.SourceDirectory;
        }

        private static string ExtractTitle(string content)
        {
            using (var reader = new StringReader(content))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (!line.StartsWith("# ", StringComparison.Ordinal))
                        continue;
                    string title = line.Substring(2).Trim();
                    if (title.Length > 0)
                        return title;
                }
            }
            return null;
        }

        /// <summary>
        /// 取从指定标题到下一个同级（或更高级）标题之间的原文。
        /// 标题层级不限（## / ### 都认），并容忍 "6. 完整接入示例" 这类带编号的写法。
        /// 找不到时返回 null，由调用方决定回退策略。
        /// </summary>
        private static string ExtractSection(string content, string heading)
        {
            if (string.IsNullOrEmpty(content) || string.IsNullOrEmpty(heading))
                return null;

            string[] lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int start = -1;
            int level = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                int candidateLevel = HeadingLevel(lines[i]);
                if (candidateLevel == 0 || !HeadingTextMatches(lines[i], heading))
                    continue;
                start = i + 1;
                level = candidateLevel;
                break;
            }
            if (start < 0)
                return null;

            int end = lines.Length;
            for (int i = start; i < lines.Length; i++)
            {
                int candidateLevel = HeadingLevel(lines[i]);
                if (candidateLevel > 0 && candidateLevel <= level)
                {
                    end = i;
                    break;
                }
            }

            var builder = new StringBuilder();
            for (int i = start; i < end; i++)
            {
                if (builder.Length > 0)
                    builder.Append('\n');
                builder.Append(lines[i]);
            }
            return builder.ToString().Trim('\n');
        }

        /// <summary>返回 Markdown 标题层级（1~6），不是标题则返回 0。</summary>
        private static int HeadingLevel(string line)
        {
            if (string.IsNullOrEmpty(line))
                return 0;
            int level = 0;
            while (level < line.Length && line[level] == '#')
                level++;
            if (level == 0 || level > 6)
                return 0;
            if (level < line.Length && line[level] != ' ')
                return 0;
            return level;
        }

        /// <summary>标题文字是否与目标一致：去掉层级井号、编号前缀和首尾空白后比较。</summary>
        private static bool HeadingTextMatches(string line, string heading)
        {
            int level = HeadingLevel(line);
            if (level == 0)
                return false;
            string text = line.Substring(level).Trim();
            int dot = text.IndexOf('.');
            if (dot > 0 && dot < text.Length - 1)
            {
                bool allDigits = true;
                for (int i = 0; i < dot; i++)
                {
                    if (!char.IsDigit(text[i]))
                    {
                        allDigits = false;
                        break;
                    }
                }
                if (allDigits && text[dot + 1] == ' ')
                    text = text.Substring(dot + 1).Trim();
            }
            return string.Equals(text, heading, StringComparison.Ordinal);
        }

        public void OnGUI(Rect rect)
        {
            EnsureStyles();
            _panelWidth = rect.width;
            GUILayout.BeginArea(rect);

            DrawHeader();
            if (!string.IsNullOrEmpty(_status))
                EditorGUILayout.HelpBox(_status, _statusIsError ? MessageType.Warning : MessageType.Info);

            if (_entries.Count > 0)
            {
                bool wide = rect.width >= WideLayoutWidth;
                if (wide)
                {
                    using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandHeight(true)))
                    {
                        DrawTemplateList();
                        using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
                            DrawSelectedTemplate();
                    }
                }
                else
                {
                    // 窄窗口不进入左右分栏，避免残留一列空白。
                    using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
                    {
                        DrawNarrowSelector();
                        DrawSelectedTemplate();
                    }
                }
            }

            GUILayout.EndArea();
        }

        private void DrawHeader()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("重新扫描", GUILayout.Width(90)))
                    Scan();
                GUILayout.FlexibleSpace();
            }
            // 来源单独占一行，窄窗口也能完整显示。
            EditorGUILayout.LabelField(
                _readingInstalledCopy ? "模板来源：智能体安装目录（与 AI 同一份文件）" : "模板来源：插件内置目录（尚未安装到工程）",
                EditorStyles.miniBoldLabel);
            // 目录可能很长，窄窗口下用 HelpBox 自动换行，避免路径被横向截断。
            EditorGUILayout.HelpBox("模板目录：\n" + _featuresDirectory, MessageType.None);
        }

        private void DrawTemplateList()
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(TemplateListWidth)))
            {
                EditorGUILayout.LabelField("功能模板（" + _entries.Count + "）", EditorStyles.miniBoldLabel);
                _listScroll = EditorGUILayout.BeginScrollView(_listScroll, GUILayout.ExpandHeight(true));
                for (int i = 0; i < _entries.Count; i++)
                {
                    FeatureEntry entry = _entries[i];
                    string label = string.IsNullOrEmpty(entry.Name) ? entry.FileName : entry.Name;
                    Color previous = GUI.backgroundColor;
                    if (i == _selected)
                        GUI.backgroundColor = new Color(0.35f, 0.6f, 0.9f, 0.45f);
                    if (GUILayout.Button(label, GUILayout.MinHeight(28)))
                    {
                        if (i != _selected)
                            Select(i);
                    }
                    GUI.backgroundColor = previous;
                    EditorGUILayout.LabelField(
                        "　" + (entry.HasSources ? entry.SourceCount + " 个源码文件" : "无源码"),
                        EditorStyles.miniLabel);
                }
                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawNarrowSelector()
        {
            var names = new string[_entries.Count];
            for (int i = 0; i < _entries.Count; i++)
            {
                names[i] = string.IsNullOrEmpty(_entries[i].Name) ? _entries[i].FileName : _entries[i].Name;
            }
            int next = EditorGUILayout.Popup("模板", _selected, names);
            if (next != _selected)
                Select(next);
        }

        private void Select(int index)
        {
            _selected = Mathf.Clamp(index, 0, _entries.Count - 1);
            _tab = 0;
            _sourceIndex = 0;
            _sourceScroll = Vector2.zero;
            _sourceListScroll = Vector2.zero;
            _bodyScroll = Vector2.zero;
            _notice = "";
            ClampSourceIndex();
        }

        private void ClampSourceIndex()
        {
            FeatureEntry entry = _entries.Count > 0 ? _entries[_selected] : null;
            if (entry == null || entry.Sources.Count == 0)
            {
                _sourceIndex = 0;
                return;
            }
            _sourceIndex = Mathf.Clamp(_sourceIndex, 0, entry.Sources.Count - 1);
        }

        private void DrawSelectedTemplate()
        {
            FeatureEntry entry = _entries[_selected];
            EditorGUILayout.LabelField(entry.Name, EditorStyles.boldLabel);
            if (entry.FileName == "dual-hand-shooting.md" || entry.FileName == "hand-throw.md")
            {
                using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
                {
                    if (GUILayout.Button("打开手势演示场景"))
                    {
                        string path = AssetDatabase.GUIDToAssetPath("b8e55ac7c58e00c489f5f56ab9eac946");
                        if (string.IsNullOrEmpty(path))
                        {
                            // GUID 被重新生成过时，按文件名兜底查找
                            string[] found = AssetDatabase.FindAssets("GesturePlayground t:Scene");
                            if (found.Length > 0)
                                path = AssetDatabase.GUIDToAssetPath(found[0]);
                        }
                        if (string.IsNullOrEmpty(path))
                            _notice = "未找到 GesturePlayground 演示场景";
                        else if (UnityEditor.SceneManagement.EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                            UnityEditor.SceneManagement.EditorSceneManager.OpenScene(path);
                    }
                }
            }
            EditorGUILayout.LabelField(
                "文档：" + entry.FileName + (entry.HasSources ? "　·　源码 " + entry.SourceCount + " 个文件" : "　·　无源码"),
                EditorStyles.wordWrappedMiniLabel);

            using (new EditorGUILayout.HorizontalScope())
            {
                int nextTab = GUILayout.Toolbar(_tab, Tabs, EditorStyles.toolbarButton, GUILayout.Height(26));
                if (nextTab != _tab)
                {
                    _tab = nextTab;
                    _notice = "";
                    _sourceScroll = Vector2.zero;
                    _bodyScroll = Vector2.zero;
                }
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(!entry.Readable || string.IsNullOrEmpty(entry.Content)))
                {
                    if (GUILayout.Button("复制文档全文", GUILayout.Width(100), GUILayout.Height(24)))
                        CopyText(entry.Content, "已复制文档全文：" + entry.Name);
                }
            }

            if (!string.IsNullOrEmpty(_notice))
                EditorGUILayout.HelpBox(_notice, MessageType.Info);

            if (!entry.Readable || string.IsNullOrEmpty(entry.Content))
            {
                EditorGUILayout.HelpBox(
                    string.IsNullOrEmpty(entry.Error) ? "模板正文为空。" : "读取失败：" + entry.Error,
                    MessageType.Error);
                return;
            }

            if (_tab == 2)
                DrawSourceView(entry);
            else
                DrawDocumentView(entry, _tab == 0 ? "玩法效果" : "如何接入");
        }

        private void DrawDocumentView(FeatureEntry entry, string heading)
        {
            string section = ExtractSection(entry.Content, heading);
            bool exact = section != null;
            if (!exact)
            {
                // 兼容没有固定二级标题的旧模板：按“如何接入 → 完整接入示例 → 全文”依次回退。
                section = heading == "如何接入" ? ExtractSection(entry.Content, "完整接入示例") : null;
                if (section == null)
                    section = entry.Content;
            }

            _bodyScroll = EditorGUILayout.BeginScrollView(_bodyScroll, GUILayout.ExpandHeight(true));
            if (!exact)
                EditorGUILayout.HelpBox("模板没有「" + heading + "」章节，下面显示可用的原文。", MessageType.Info);
            DrawMarkdown(section);
            EditorGUILayout.EndScrollView();
        }

        private void DrawSourceView(FeatureEntry entry)
        {
            if (!entry.HasSources)
            {
                EditorGUILayout.HelpBox(
                    string.IsNullOrEmpty(entry.SourceError) ? "此模板没有附带源码文件。" : entry.SourceError,
                    MessageType.Info);
                return;
            }

            bool wide = _panelWidth >= WideLayoutWidth;
            if (wide)
            {
                using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandHeight(true)))
                {
                    DrawSourceList(entry);
                    using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
                        DrawSourcePreview(entry);
                }
            }
            else
            {
                // 窄窗口先选文件，再在下方预览，避免文件下拉被按钮挤窄。
                using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
                {
                    DrawSourcePopup(entry);
                    DrawSourcePreview(entry);
                }
            }
        }

        private void DrawSourceList(FeatureEntry entry)
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(SourceListWidth)))
            {
                EditorGUILayout.LabelField("源码文件（" + entry.Sources.Count + "）", EditorStyles.miniBoldLabel);
                _sourceListScroll = EditorGUILayout.BeginScrollView(_sourceListScroll, GUILayout.ExpandHeight(true));
                for (int i = 0; i < entry.Sources.Count; i++)
                {
                    SourceFile source = entry.Sources[i];
                    source.EnsureLoaded();
                    Color previous = GUI.backgroundColor;
                    if (i == _sourceIndex)
                        GUI.backgroundColor = new Color(0.35f, 0.6f, 0.9f, 0.45f);
                    if (GUILayout.Button(source.FileName, GUILayout.MinHeight(24)))
                    {
                        if (i != _sourceIndex)
                        {
                            _sourceIndex = i;
                            _sourceScroll = Vector2.zero;
                            _notice = "";
                        }
                    }
                    GUI.backgroundColor = previous;
                    EditorGUILayout.LabelField("　" + source.Summary, EditorStyles.miniLabel);
                }
                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawSourcePopup(FeatureEntry entry)
        {
            var names = new string[entry.Sources.Count];
            for (int i = 0; i < entry.Sources.Count; i++)
                names[i] = entry.Sources[i].FileName;
            int next = EditorGUILayout.Popup("源码文件", _sourceIndex, names);
            if (next != _sourceIndex)
            {
                _sourceIndex = next;
                _sourceScroll = Vector2.zero;
                _notice = "";
            }
        }

        private void DrawSourcePreview(FeatureEntry entry)
        {
            SourceFile source = entry.Sources[_sourceIndex];
            source.EnsureLoaded();

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!source.Readable))
                {
                    if (GUILayout.Button("复制当前源码", GUILayout.Width(105)))
                        CopyText(source.Content, "已复制源码：" + source.FileName);
                }
                if (GUILayout.Button("复制全部源码", GUILayout.Width(105)))
                    CopyText(BuildAllSources(entry), "已复制全部源码：" + entry.Sources.Count + " 个文件");
                GUILayout.FlexibleSpace();
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    _importTargetDir = EditorGUILayout.TextField("导入到目录", _importTargetDir);
                    if (GUILayout.Button("用当前选中", GUILayout.Width(86)))
                        UseSelectedImportDirectory();
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    _importNamespace = EditorGUILayout.TextField("命名空间(可选)", _importNamespace);
                    _importOverwrite = EditorGUILayout.ToggleLeft("覆盖已有文件", _importOverwrite, GUILayout.Width(100));
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(!source.Readable))
                    {
                        if (GUILayout.Button("导入当前文件"))
                            ImportSourcesToDirectory(new[] { source });
                    }
                    if (GUILayout.Button("一键导入全部 (" + entry.Sources.Count + " 个文件)"))
                        ImportSourcesToDirectory(entry.Sources);
                }
            }

            // 只展示相对目录并限制为两行，完整路径放在悬停提示里；避免窄窗口裁字。
            string relativeDirectory = "references/features/" + Path.GetFileName(entry.SourceDirectory) + "/";
            EditorGUILayout.LabelField(
                new GUIContent(
                    "源码与技能安装、AI 读取同一份文件：\n" + relativeDirectory,
                    entry.SourceDirectory),
                EditorStyles.wordWrappedMiniLabel,
                GUILayout.Height(EditorStyles.wordWrappedMiniLabel.lineHeight * 2f + 4f));

            if (!source.Readable)
            {
                EditorGUILayout.HelpBox("读取失败：" + source.Error, MessageType.Error);
                return;
            }

            EditorGUILayout.LabelField(
                source.FileName + " · " + source.Summary + " · " + source.Content.Length + " 字符",
                EditorStyles.miniLabel);

            _sourceScroll = EditorGUILayout.BeginScrollView(_sourceScroll, GUILayout.ExpandHeight(true));
            // 用普通标签而不是 SelectableLabel：后者会记住内部滚动位置，切换文件后可能从中段开始，
            // 复制入口由上方按钮负责。
            EditorGUILayout.LabelField(source.Content, _codeStyle, GUILayout.ExpandWidth(true));
            EditorGUILayout.EndScrollView();
        }

        private void UseSelectedImportDirectory()
        {
            var obj = Selection.activeObject;
            if (obj == null)
            {
                _notice = "请先在 Project 窗口选中目标文件夹或文件。";
                return;
            }
            string path = AssetDatabase.GetAssetPath(obj);
            if (string.IsNullOrEmpty(path)) return;
            _importTargetDir = AssetDatabase.IsValidFolder(path)
                ? path
                : (Path.GetDirectoryName(path)?.Replace('\\', '/') ?? _importTargetDir);
            _notice = "已填入导入目录：" + _importTargetDir;
        }

        private void ImportSourcesToDirectory(IReadOnlyList<SourceFile> files)
        {
            string relDir = (_importTargetDir ?? "").Replace('\\', '/').Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(relDir) || !relDir.StartsWith("Assets/", StringComparison.Ordinal)
                || relDir.Contains(".."))
            {
                _notice = "导入目录必须以 Assets/ 开头且不包含 ..";
                return;
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string diskDir = Path.Combine(projectRoot, relDir);
            Directory.CreateDirectory(diskDir);

            int written = 0;
            int skipped = 0;
            string ns = (_importNamespace ?? "").Trim();
            foreach (SourceFile src in files)
            {
                src.EnsureLoaded();
                if (!src.Readable) continue;
                string targetFile = Path.Combine(diskDir, src.FileName);
                if (File.Exists(targetFile) && !_importOverwrite)
                {
                    skipped++;
                    continue;
                }
                string code = src.Content;
                if (!string.IsNullOrEmpty(ns))
                {
                    code = System.Text.RegularExpressions.Regex.Replace(
                        code,
                        @"^([ \t]*namespace[ \t]+)[\w.]+",
                        "$1" + ns,
                        System.Text.RegularExpressions.RegexOptions.Multiline
                    );
                }
                File.WriteAllText(targetFile, code, new UTF8Encoding(false));
                written++;
            }

            if (written > 0)
                AssetDatabase.Refresh();

            _notice = $"导入完成：写入 {written} 个文件" + (skipped > 0 ? $"，跳过已存在 {skipped} 个" : "") + $" → {relDir}";
        }

        /// <summary>把该模板的全部源码按文件名顺序合并，复制后可直接落成多个文件。</summary>
        private static string BuildAllSources(FeatureEntry entry)
        {
            var builder = new StringBuilder();
            for (int i = 0; i < entry.Sources.Count; i++)
            {
                SourceFile source = entry.Sources[i];
                source.EnsureLoaded();
                if (!source.Readable)
                    continue;
                if (builder.Length > 0)
                    builder.Append("\n\n");
                builder.Append("// ===== ").Append(source.FileName).Append(" =====\n");
                builder.Append(source.Content);
            }
            return builder.ToString();
        }

        private void CopyText(string text, string message)
        {
            if (text == null)
                return;
            EditorGUIUtility.systemCopyBuffer = text;
            _notice = message;
        }

        private void DrawMarkdown(string markdown)
        {
            if (string.IsNullOrEmpty(markdown))
            {
                EditorGUILayout.HelpBox("本章节为空。", MessageType.Info);
                return;
            }

            string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            bool inCode = false;
            foreach (string raw in lines)
            {
                string line = raw ?? "";
                if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    inCode = !inCode;
                    EditorGUILayout.Space(4);
                    continue;
                }

                if (inCode)
                {
                    EditorGUILayout.LabelField(line, _codeStyle);
                    continue;
                }

                if (line.Length == 0)
                {
                    EditorGUILayout.Space(5);
                    continue;
                }

                if (line.StartsWith("### ", StringComparison.Ordinal))
                {
                    EditorGUILayout.Space(6);
                    EditorGUILayout.LabelField(line.Substring(4), _h3Style);
                    continue;
                }

                if (line.StartsWith("## ", StringComparison.Ordinal))
                {
                    EditorGUILayout.Space(8);
                    EditorGUILayout.LabelField(line.Substring(3), _h2Style);
                    continue;
                }

                if (line.StartsWith("# ", StringComparison.Ordinal))
                {
                    EditorGUILayout.Space(8);
                    EditorGUILayout.LabelField(line.Substring(2), _h2Style);
                    continue;
                }

                if (line.StartsWith("---", StringComparison.Ordinal))
                {
                    Rect separator = GUILayoutUtility.GetRect(
                        GUIContent.none, GUIStyle.none, GUILayout.Height(1));
                    EditorGUI.DrawRect(separator, new Color(0.5f, 0.5f, 0.5f, 0.35f));
                    EditorGUILayout.Space(4);
                    continue;
                }

                if (line.StartsWith("- ", StringComparison.Ordinal))
                {
                    EditorGUILayout.LabelField("•  " + FormatInline(line.Substring(2)), _bulletStyle);
                    continue;
                }

                if (line.TrimStart().StartsWith("|", StringComparison.Ordinal))
                {
                    string row = FormatTableRow(line);
                    if (row != null)
                        EditorGUILayout.LabelField(row, _bulletStyle);
                    continue;
                }

                if (IsNumberedListItem(line))
                {
                    EditorGUILayout.LabelField("    " + FormatInline(line), _bulletStyle);
                    continue;
                }

                EditorGUILayout.LabelField(FormatInline(line), _bodyStyle);
            }
        }

        private static bool IsNumberedListItem(string line)
        {
            int i = 0;
            while (i < line.Length && char.IsDigit(line[i]))
                i++;
            return i > 0 && i + 1 < line.Length && line[i] == '.' && line[i + 1] == ' ';
        }

        /// <summary>把 Markdown 表格行转成可读的一行；分隔行返回 null。</summary>
        private static string FormatTableRow(string line)
        {
            string[] rawCells = line.Trim().Trim('|').Split('|');
            var cells = new List<string>(rawCells.Length);
            bool allSeparator = true;
            foreach (string rawCell in rawCells)
            {
                string cell = rawCell.Trim();
                if (cell.Length == 0)
                    continue;
                bool separator = true;
                for (int i = 0; i < cell.Length; i++)
                {
                    char c = cell[i];
                    if (c != '-' && c != ':' && c != ' ')
                    {
                        separator = false;
                        break;
                    }
                }
                if (!separator)
                    allSeparator = false;
                cells.Add(cell);
            }

            if (cells.Count == 0 || allSeparator)
                return null;

            var builder = new StringBuilder();
            for (int i = 0; i < cells.Count; i++)
            {
                if (i > 0)
                    builder.Append("    ");
                builder.Append(FormatInline(cells[i]));
            }
            return builder.ToString();
        }

        private static string FormatInline(string text)
        {
            if (string.IsNullOrEmpty(text) || (!text.Contains("**") && !text.Contains("`")))
                return text;

            string codeColor = EditorGUIUtility.isProSkin ? "#E5C07B" : "#9C3300";
            var builder = new StringBuilder();
            int i = 0;
            while (i < text.Length)
            {
                if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
                {
                    int end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                    if (end >= 0)
                    {
                        builder.Append("<b>").Append(text, i + 2, end - i - 2).Append("</b>");
                        i = end + 2;
                        continue;
                    }
                }
                if (text[i] == '`')
                {
                    int end = text.IndexOf('`', i + 1);
                    if (end >= 0)
                    {
                        builder.Append("<color=").Append(codeColor).Append('>')
                            .Append(text, i + 1, end - i - 1).Append("</color>");
                        i = end + 1;
                        continue;
                    }
                }
                builder.Append(text[i]);
                i++;
            }
            return builder.ToString();
        }

        private static void EnsureStyles()
        {
            if (_bodyStyle != null)
                return;

            bool dark = EditorGUIUtility.isProSkin;
            _bodyStyle = new GUIStyle(EditorStyles.label)
            {
                wordWrap = true,
                richText = true
            };
            _h2Style = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 15,
                wordWrap = true,
                normal = { textColor = dark ? new Color(0.75f, 0.92f, 1f) : new Color(0.12f, 0.32f, 0.64f) }
            };
            _h3Style = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 13,
                wordWrap = true,
                normal = { textColor = dark ? new Color(0.85f, 0.95f, 1f) : new Color(0.18f, 0.38f, 0.68f) }
            };
            _codeStyle = new GUIStyle(EditorStyles.label)
            {
                fontSize = 11,
                wordWrap = true,
                richText = false,
                padding = new RectOffset(8, 4, 0, 0),
                normal =
                {
                    textColor = dark ? new Color(0.9f, 0.8f, 0.6f) : new Color(0.3f, 0.12f, 0.05f)
                }
            };
            _bulletStyle = new GUIStyle(_bodyStyle)
            {
                wordWrap = true,
                richText = true
            };
        }
    }
}
