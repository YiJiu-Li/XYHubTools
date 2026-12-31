using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Framework.XYEditor.Agent;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor.Tools
{
    /// <summary>
    /// Rokid / 功能模板：按智能体安装目录动态列出功能模板 Markdown。
    /// 页面按「玩法效果 → 如何接入 → 逐文件源码预览与复制」组织；
    /// 模板正文与源码都读取智能体安装目录（与 AI 读取同一份文件），面板不另存副本。
    /// 新增模板只需放入同格式 Markdown，并把源码放进与 Markdown 同名的目录。
    /// </summary>
    [XYTool(tags: new[] { "Rokid", "功能模板", "模板", "双手射击" })]
    public sealed class FeatureTemplatesTool : IXYUIToolkitTool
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
        private string _status = "";
        private string _notice = "";
        private bool _statusIsError;
        private string _featuresDirectory = "";
        private bool _readingInstalledCopy;
        private string _importTargetDir = "Assets/Modules/MyPoi/Main/Scripts";
        private string _importNamespace = "";
        private bool _importOverwrite;

        public string ToolName => "功能模板";
        public string Category => "Rokid";
        public string Description => "先看玩法效果，再看接入步骤，最后逐文件查看并复制源码。";
        public string DocumentPath => null;
        public Texture2D Icon => EditorGUIUtility.FindTexture("TextAsset Icon");

        public void OnEnable() => Scan();
        public void OnDisable() { }

        private void Scan()
        {
            _entries.Clear();
            _status = "";
            _notice = "";
            _statusIsError = false;
            _sourceIndex = 0;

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

        public void OnGUI(Rect rect) { }

        public VisualElement CreateGUI()
        {
            var root = new VisualElement();
            root.style.flexGrow = 1;
            var header = XYUIToolkit.Card();
            var headerRow = RokidFields.Actions();
            header.Add(headerRow);
            var source = XYUIToolkit.StatusBadge("");
            headerRow.Add(source);
            var path = XYUIToolkit.Text("");
            header.Add(path);
            root.Add(header);
            var status = new VisualElement();
            root.Add(status);
            var pane = new VisualElement();
            pane.style.flexGrow = 1;
            pane.style.minHeight = 0;
            root.Add(pane);
            var list = new ScrollView();
            list.style.width = TemplateListWidth;
            list.style.flexShrink = 0;
            var detail = new VisualElement();
            detail.style.flexGrow = 1;
            detail.style.minWidth = 0;
            detail.style.minHeight = 0;
            pane.Add(list); pane.Add(detail);
            var narrow = new VisualElement();
            var selectedView = new VisualElement();
            selectedView.style.flexGrow = 1;
            selectedView.style.minHeight = 0;
            detail.Add(narrow); detail.Add(selectedView);

            void Adapt(float width)
            {
                bool wide = width >= WideLayoutWidth;
                pane.style.flexDirection = wide ? FlexDirection.Row : FlexDirection.Column;
                list.style.display = wide ? DisplayStyle.Flex : DisplayStyle.None;
                narrow.style.display = wide ? DisplayStyle.None : DisplayStyle.Flex;
            }
            root.RegisterCallback<GeometryChangedEvent>(e => Adapt(e.newRect.width));
            void ShowSelection()
            {
                selectedView.Clear();
                if (_entries.Count > 0)
                    BuildSelectedTemplate(selectedView, _entries[_selected]);
            }
            void Choose(int index)
            {
                if (index < 0 || index >= _entries.Count || index == _selected) return;
                Select(index); Render();
            }
            void Render()
            {
                status.Clear(); list.Clear(); narrow.Clear();
                source.text = _readingInstalledCopy ? "智能体安装目录" : "插件内置目录";
                path.text = "模板目录：" + _featuresDirectory;
                path.tooltip = _featuresDirectory;
                if (!string.IsNullOrEmpty(_status))
                    status.Add(XYUIToolkit.HelpBox(_status, _statusIsError ? HelpBoxMessageType.Warning : HelpBoxMessageType.Info));
                if (_entries.Count > 0)
                {
                    var names = new List<string>();
                    list.Add(XYUIToolkit.SectionHeader("功能模板（" + _entries.Count + "）"));
                    for (int i = 0; i < _entries.Count; i++)
                    {
                        int index = i;
                        var entry = _entries[i];
                        var name = string.IsNullOrEmpty(entry.Name) ? entry.FileName : entry.Name;
                        names.Add(name);
                        var row = XYUIToolkit.Element("xy-nav-item");
                        var button = XYUIToolkit.SecondaryButton(name, () => Choose(index));
                        button.AddToClassList("xy-nav-button");
                        button.style.whiteSpace = WhiteSpace.Normal;
                        row.Add(button);
                        row.EnableInClassList("xy-selected", i == _selected);
                        list.Add(row);
                        list.Add(XYUIToolkit.Text(entry.HasSources ? entry.SourceCount + " 个源码文件" : "无源码", "xy-description"));
                    }
                    var choice = new DropdownField("模板", names, _selected);
                    choice.RegisterValueChangedCallback(e => Choose(choice.index));
                    narrow.Add(choice);
                }
                ShowSelection();
            }
            headerRow.Add(XYUIToolkit.SecondaryButton("重新扫描", () => { Scan(); Render(); }));
            Adapt(0); Render();
            return root;
        }

        private void Select(int index)
        {
            _selected = Mathf.Clamp(index, 0, _entries.Count - 1);
            _tab = 0;
            _sourceIndex = 0;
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

        private void BuildSelectedTemplate(VisualElement parent, FeatureEntry entry)
        {
            var head = XYUIToolkit.Card(entry.Name);
            parent.Add(head);
            head.Add(XYUIToolkit.Text("文档：" + entry.FileName + (entry.HasSources ? "  ·  源码 " + entry.SourceCount + " 个文件" : "  ·  无源码")));
            var actions = RokidFields.Actions();
            head.Add(actions);
            var notice = new HelpBox("", HelpBoxMessageType.Info);
            void UpdateNotice()
            {
                notice.text = _notice;
                notice.style.display = string.IsNullOrEmpty(_notice) ? DisplayStyle.None : DisplayStyle.Flex;
            }
            var copy = XYUIToolkit.SecondaryButton("复制文档全文", () => { CopyText(entry.Content, "已复制文档全文：" + entry.Name); UpdateNotice(); });
            copy.SetEnabled(entry.Readable && !string.IsNullOrEmpty(entry.Content));
            actions.Add(copy);
            if (entry.FileName == "dual-hand-shooting.md" || entry.FileName == "hand-throw.md")
            {
                var open = XYUIToolkit.SecondaryButton("打开手势演示场景", () => {
                    if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                    string path = AssetDatabase.GUIDToAssetPath("b8e55ac7c58e00c489f5f56ab9eac946");
                    if (string.IsNullOrEmpty(path))
                    {
                        string[] found = AssetDatabase.FindAssets("GesturePlayground t:Scene");
                        if (found.Length > 0) path = AssetDatabase.GUIDToAssetPath(found[0]);
                    }
                    if (string.IsNullOrEmpty(path)) { _notice = "未找到 GesturePlayground 演示场景"; UpdateNotice(); }
                    else if (UnityEditor.SceneManagement.EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                        UnityEditor.SceneManagement.EditorSceneManager.OpenScene(path);
                });
                open.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
                open.schedule.Execute(() => open.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode)).Every(500);
                actions.Add(open);
            }

            var body = new ScrollView();
            body.style.flexGrow = 1;
            body.style.minHeight = 0;
            void ShowTab()
            {
                body.Clear(); body.scrollOffset = Vector2.zero;
                if (!entry.Readable || string.IsNullOrEmpty(entry.Content))
                    body.Add(XYUIToolkit.HelpBox(string.IsNullOrEmpty(entry.Error) ? "模板正文为空。" : "读取失败：" + entry.Error, HelpBoxMessageType.Error));
                else if (_tab == 2) BuildSourceView(body, entry, UpdateNotice);
                else
                {
                    string heading = _tab == 0 ? "玩法效果" : "如何接入";
                    string section = ExtractSection(entry.Content, heading);
                    if (section == null)
                    {
                        section = (heading == "如何接入" ? ExtractSection(entry.Content, "完整接入示例") : null) ?? entry.Content;
                        body.Add(XYUIToolkit.HelpBox("模板没有「" + heading + "」章节，下面显示可用的原文。"));
                    }
                    var doc = XYUIToolkit.Card();
                    body.Add(doc);
                    BuildMarkdown(doc, section);
                }
            }
            head.Add(XYUIToolkit.TabBar(Tabs, _tab, i => { _tab = i; _notice = ""; UpdateNotice(); ShowTab(); }));
            head.Add(notice); UpdateNotice();
            parent.Add(body); ShowTab();
        }

        private void BuildSourceView(ScrollView body, FeatureEntry entry, Action updateNotice)
        {
            if (!entry.HasSources)
            {
                body.Add(XYUIToolkit.HelpBox(string.IsNullOrEmpty(entry.SourceError) ? "此模板没有附带源码文件。" : entry.SourceError));
                return;
            }
            var columns = new VisualElement();
            body.Add(columns);
            var sourceList = XYUIToolkit.Card("源码文件（" + entry.SourceCount + "）");
            sourceList.style.width = SourceListWidth;
            var preview = new VisualElement();
            preview.style.flexGrow = 1;
            preview.style.minWidth = 0;
            columns.Add(sourceList); columns.Add(preview);
            var names = new List<string>();
            entry.Sources.ForEach(s => names.Add(s.FileName));
            var choice = new DropdownField("源码文件", names, _sourceIndex);
            preview.Add(choice);
            var content = new VisualElement();
            preview.Add(content);
            var rows = new List<VisualElement>();
            var summaries = new List<Label>();
            void ShowSource(int index)
            {
                if (index < 0 || index >= entry.Sources.Count) return;
                _sourceIndex = index;
                var source = entry.Sources[index];
                source.EnsureLoaded();
                for (int i = 0; i < rows.Count; i++)
                    rows[i].EnableInClassList("xy-selected", i == index);
                summaries[index].text = source.Summary;
                choice.SetValueWithoutNotify(source.FileName);
                content.Clear();
                var commands = XYUIToolkit.Card("源码操作");
                content.Add(commands);
                var actions = RokidFields.Actions();
                commands.Add(actions);
                var current = XYUIToolkit.SecondaryButton("复制当前源码", () => { CopyText(source.Content, "已复制源码：" + source.FileName); updateNotice(); });
                current.SetEnabled(source.Readable);
                actions.Add(current);
                actions.Add(XYUIToolkit.SecondaryButton("复制全部源码", () => { CopyText(BuildAllSources(entry), "已复制全部源码：" + entry.SourceCount + " 个文件"); updateNotice(); }));
                var target = RokidFields.Input("导入到目录", _importTargetDir, v => _importTargetDir = v);
                commands.Add(target);
                commands.Add(XYUIToolkit.MiniButton("用当前选中", () => { UseSelectedImportDirectory(); target.SetValueWithoutNotify(_importTargetDir); updateNotice(); }));
                commands.Add(RokidFields.Input("命名空间（可选）", _importNamespace, v => _importNamespace = v));
                commands.Add(RokidFields.Check("覆盖已有文件", _importOverwrite, v => _importOverwrite = v));
                var imports = RokidFields.Actions();
                var one = XYUIToolkit.SecondaryButton("导入当前文件", () => { ImportSourcesToDirectory(new[] { source }); updateNotice(); });
                one.SetEnabled(source.Readable);
                imports.Add(one);
                imports.Add(XYUIToolkit.PrimaryButton("一键导入全部（" + entry.SourceCount + " 个文件）", () => { ImportSourcesToDirectory(entry.Sources); updateNotice(); }));
                commands.Add(imports);
                var folder = XYUIToolkit.Text("源码与技能安装、AI 读取同一份文件：\nreferences/features/" + Path.GetFileName(entry.SourceDirectory) + "/");
                folder.tooltip = entry.SourceDirectory;
                commands.Add(folder);
                if (!source.Readable) { content.Add(XYUIToolkit.HelpBox("读取失败：" + source.Error, HelpBoxMessageType.Error)); return; }
                var code = XYUIToolkit.Card(source.FileName + " · " + source.Summary + " · " + source.Content.Length + " 字符");
                // Split large source text into chunks, below a single TextElement's mesh limit.
                var lines = source.Content.Replace("\r\n", "\n").Split('\n');
                for (int i = 0; i < lines.Length; i += 32)
                    code.Add(XYUIToolkit.Text(string.Join("\n", lines, i, Math.Min(32, lines.Length - i)), "xy-doc-code"));
                content.Add(code);
            }
            void Choose(int index)
            {
                if (index == _sourceIndex) return;
                _notice = ""; updateNotice(); ShowSource(index);
                body.scrollOffset = Vector2.zero;
            }
            for (int i = 0; i < entry.Sources.Count; i++)
            {
                int index = i;
                var row = XYUIToolkit.Element("xy-nav-item");
                var b = XYUIToolkit.SecondaryButton(names[index], () => Choose(index));
                b.AddToClassList("xy-nav-button");
                b.style.whiteSpace = WhiteSpace.Normal;
                row.Add(b); rows.Add(row); sourceList.Add(row);
                var summary = XYUIToolkit.Text(entry.Sources[index].Summary, "xy-description");
                sourceList.Add(summary); summaries.Add(summary);
            }
            choice.RegisterValueChangedCallback(e => Choose(choice.index));
            void Fit(float width)
            {
                bool wide = width >= WideLayoutWidth;
                columns.style.flexDirection = wide ? FlexDirection.Row : FlexDirection.Column;
                sourceList.style.display = wide ? DisplayStyle.Flex : DisplayStyle.None;
                choice.style.display = wide ? DisplayStyle.None : DisplayStyle.Flex;
            }
            columns.RegisterCallback<GeometryChangedEvent>(e => Fit(e.newRect.width));
            Fit(0); ShowSource(_sourceIndex);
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

        private static void BuildMarkdown(VisualElement parent, string markdown)
        {
            if (string.IsNullOrEmpty(markdown)) { parent.Add(XYUIToolkit.HelpBox("本章节为空。")); return; }
            bool inCode = false;
            foreach (var line in markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) { inCode = !inCode; continue; }
                if (inCode) { parent.Add(XYUIToolkit.Text(line, "xy-doc-code")); continue; }
                if (line.StartsWith("---", StringComparison.Ordinal)) { parent.Add(XYUIToolkit.Divider()); continue; }
                string value = line;
                string style = "xy-doc-text";
                bool rich = false;
                if (line.StartsWith("### ", StringComparison.Ordinal)) { style = "xy-doc-h3"; value = line.Substring(4); }
                else if (line.StartsWith("## ", StringComparison.Ordinal)) { style = "xy-doc-h2"; value = line.Substring(3); }
                else if (line.StartsWith("# ", StringComparison.Ordinal)) { style = "xy-doc-h1"; value = line.Substring(2); }
                else if (line.TrimStart().StartsWith("|", StringComparison.Ordinal)) { value = FormatTableRow(line); if (value == null) continue; rich = true; }
                else
                {
                    value = line.StartsWith("- ", StringComparison.Ordinal) ? "•  " + FormatInline(line.Substring(2))
                        : (IsNumberedListItem(line) ? "    " : "") + FormatInline(line);
                    rich = true;
                }
                var label = XYUIToolkit.Text(value, style);
                label.enableRichText = rich;
                label.style.whiteSpace = WhiteSpace.Normal;
                parent.Add(label);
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


    }
}
