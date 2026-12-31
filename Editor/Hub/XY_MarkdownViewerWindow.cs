using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor
{
    /// <summary>
    /// 简易 Markdown 文档查看器
    /// 支持：# 标题、**粗体**、`行内代码`、``` 代码块、- 列表、--- 分割线
    /// </summary>
    internal class XY_MarkdownViewerWindow : EditorWindow
    {
        [SerializeField] private string _docTitle;
        [SerializeField] private string[] _lines;
        // ─── 预渲染行缓存（避免每帧重复做行内格式化） ─────────────
        private const byte KindBody = 0;
        private const byte KindH1 = 1;
        private const byte KindH2 = 2;
        private const byte KindH3 = 3;
        private const byte KindHr = 4;
        private const byte KindBullet = 5;
        private const byte KindCode = 6;
        private const byte KindBlank = 7;
        private const byte KindSpace = 8;

        private struct MdLine
        {
            public byte kind;
            public string text;
            public bool indent;
        }

        private List<MdLine> _renderedLines;
        private bool _renderedDark;

        private static string s_packageRoot;

        // ─── 入口 ────────────────────────────────────────────────
        /// <summary>
        /// 解析文档路径：支持绝对路径、工程相对路径（Assets/...），
        /// 以及相对包根目录的路径（Editor/Apps/...，兼容 Assets/ 内嵌与 Packages/ 安装两种方式）。
        /// </summary>
        internal static string ResolveDocPath(string mdPath)
        {
            if (string.IsNullOrEmpty(mdPath))
                return mdPath;

            if (Path.IsPathRooted(mdPath))
                return mdPath;

            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            string direct = Path.GetFullPath(Path.Combine(projectRoot, mdPath));
            if (File.Exists(direct))
                return direct;

            string packageRoot = FindPackageRoot();
            if (!string.IsNullOrEmpty(packageRoot))
            {
                string candidate = Path.GetFullPath(
                    Path.Combine(
                        packageRoot,
                        mdPath.Replace('/', Path.DirectorySeparatorChar)
                    )
                );
                if (File.Exists(candidate))
                    return candidate;
            }

            return direct;
        }

        /// <summary>定位 XYHubTools 包的根目录（无论它位于 Assets/ 还是 Packages/）。</summary>
        private static string FindPackageRoot()
        {
            if (!string.IsNullOrEmpty(s_packageRoot))
                return s_packageRoot;
            try
            {
                const string suffix = "/Editor/Hub/XY_EditorHub.cs";
                foreach (string guid in AssetDatabase.FindAssets("XY_EditorHub t:MonoScript"))
                {
                    string assetPath = AssetDatabase.GUIDToAssetPath(guid);
                    if (string.IsNullOrEmpty(assetPath))
                        continue;
                    string norm = assetPath.Replace('\\', '/');
                    if (!norm.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string rootAssetPath = norm.Substring(0, norm.Length - suffix.Length);
                    if (rootAssetPath.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
                    {
                        var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
                        if (pkg != null && !string.IsNullOrEmpty(pkg.resolvedPath))
                        {
                            s_packageRoot = pkg.resolvedPath;
                            return s_packageRoot;
                        }
                    }
                    string projectRoot = Path.GetDirectoryName(Application.dataPath);
                    s_packageRoot = Path.GetFullPath(
                        Path.Combine(
                            projectRoot,
                            rootAssetPath.Replace('/', Path.DirectorySeparatorChar)
                        )
                    );
                    return s_packageRoot;
                }
            }
            catch
            {
                // 定位失败时退回工程相对路径
            }
            return null;
        }

        internal static void Open(string toolName, string mdPath)
        {
            string resolved = ResolveDocPath(mdPath);

            if (!File.Exists(resolved))
            {
                EditorUtility.DisplayDialog(
                    "文档未找到",
                    $"找不到文档文件：\n{(string.IsNullOrEmpty(resolved) ? mdPath : resolved)}",
                    "确定"
                );
                return;
            }

            var win = GetWindow<XY_MarkdownViewerWindow>(true, $"📖 {toolName} 文档");
            win._docTitle = toolName;
            win._lines = File.ReadAllLines(resolved);
            win.minSize = new Vector2(520, 560);
            win.CreateGUI();
            win._renderedLines = null;
            win.Show();
        }

        public void CreateGUI()
        {
            rootVisualElement.Clear();
            var root = XYUIToolkit.CreateRoot();
            rootVisualElement.Add(root);
            var header = XYUIToolkit.Element("xy-toolbar");
            XYUIToolkit.AddBrand(header, _docTitle ?? "工具文档");
            root.Add(header);
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            scroll.contentContainer.AddToClassList("xy-doc");
            root.Add(scroll);
            _renderedLines = null;
            BuildRenderedLines();
            foreach (var line in _renderedLines)
            {
                if (line.kind == KindHr) { scroll.Add(XYUIToolkit.Divider()); continue; }
                if (line.kind == KindSpace || line.kind == KindBlank)
                {
                    var spacer = new VisualElement();
                    spacer.style.height = 5;
                    scroll.Add(spacer);
                    continue;
                }
                string css = line.kind == KindH1 ? "xy-doc-h1" : line.kind == KindH2 ? "xy-doc-h2" :
                    line.kind == KindH3 ? "xy-doc-h3" : line.kind == KindCode ? "xy-doc-code" : "xy-doc-text";
                var label = XYUIToolkit.Text(line.text, css);
                label.enableRichText = line.kind != KindCode;
                label.style.whiteSpace = WhiteSpace.Normal;
                label.selection.isSelectable = true;
                if (line.indent || line.kind == KindBullet) label.style.marginLeft = 12;
                scroll.Add(label);
            }
            root.schedule.Execute(() => { if (_renderedDark != EditorGUIUtility.isProSkin) CreateGUI(); }).Every(800);
        }
        // ─── 行解析（只在打开文档或皮肤切换时执行一次） ──────────
        private void BuildRenderedLines()
        {
            bool dark = EditorGUIUtility.isProSkin;
            if (_renderedLines != null && _renderedDark == dark)
                return;
            _renderedDark = dark;

            var list = new List<MdLine>(_lines != null ? _lines.Length : 0);
            _renderedLines = list;
            if (_lines == null)
                return;

            bool inCodeBlock = false;
            foreach (var rawLine in _lines)
            {
                // ── 代码块切换 ──
                if (rawLine.TrimStart().StartsWith("```"))
                {
                    inCodeBlock = !inCodeBlock;
                    list.Add(new MdLine { kind = KindSpace });
                    continue;
                }

                if (inCodeBlock)
                {
                    list.Add(new MdLine { kind = KindCode, text = rawLine });
                    continue;
                }

                // ── 标题 ──
                if (rawLine.StartsWith("# "))
                {
                    list.Add(
                        new MdLine
                        {
                            kind = KindH1,
                            text = EscapeLiteral(rawLine.Substring(2)),
                        }
                    );
                    continue;
                }
                if (rawLine.StartsWith("## "))
                {
                    list.Add(
                        new MdLine
                        {
                            kind = KindH2,
                            text = EscapeLiteral(rawLine.Substring(3)),
                        }
                    );
                    continue;
                }
                if (rawLine.StartsWith("### "))
                {
                    list.Add(
                        new MdLine
                        {
                            kind = KindH3,
                            text = EscapeLiteral(rawLine.Substring(4)),
                        }
                    );
                    continue;
                }

                // ── 分割线（整行只有 --- / *** / ___） ──
                if (IsHorizontalRule(rawLine))
                {
                    list.Add(new MdLine { kind = KindHr });
                    continue;
                }

                // ── 空行 ──
                if (string.IsNullOrWhiteSpace(rawLine))
                {
                    list.Add(new MdLine { kind = KindBlank });
                    continue;
                }

                // ── 无序列表 ──
                if (rawLine.StartsWith("- ") || rawLine.StartsWith("* "))
                {
                    list.Add(
                        new MdLine
                        {
                            kind = KindBullet,
                            text = "•  " + ProcessInline(rawLine.Substring(2), dark),
                        }
                    );
                    continue;
                }

                // ── 有序列表（1. 2. …）──
                if (rawLine.Length > 2 && char.IsDigit(rawLine[0]) && rawLine[1] == '.')
                {
                    list.Add(
                        new MdLine
                        {
                            kind = KindBody,
                            text = ProcessInline(rawLine, dark),
                            indent = true,
                        }
                    );
                    continue;
                }

                // ── 普通段落 ──
                list.Add(
                    new MdLine
                    {
                        kind = KindBody,
                        text = ProcessInline(rawLine, dark),
                    }
                );
            }
        }

        private static bool IsHorizontalRule(string line)
        {
            string t = line.Trim();
            if (t.Length < 3)
                return false;
            char c = t[0];
            if (c != '-' && c != '*' && c != '_')
                return false;
            for (int i = 0; i < t.Length; i++)
            {
                if (t[i] == c || t[i] == ' ' || t[i] == '\t')
                    continue;
                return false;
            }
            return true;
        }

        // ─── 行内格式处理 ────────────────────────────────────────
        private static string ProcessInline(string text, bool dark)
        {
            string codeCol = dark ? "#E5C07B" : "#9C3300";

            var sb = new StringBuilder(text.Length + 16);
            int i = 0;

            while (i < text.Length)
            {
                // **bold**
                if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
                {
                    int end = text.IndexOf("**", i + 2);
                    if (end >= 0)
                    {
                        sb.Append("<b>")
                            .Append(EscapeLiteral(text.Substring(i + 2, end - i - 2)))
                            .Append("</b>");
                        i = end + 2;
                        continue;
                    }
                }
                // `code`
                if (text[i] == '`')
                {
                    int end = text.IndexOf('`', i + 1);
                    if (end >= 0)
                    {
                        sb.Append($"<color={codeCol}>")
                            .Append(EscapeLiteral(text.Substring(i + 1, end - i - 1)))
                            .Append("</color>");
                        i = end + 1;
                        continue;
                    }
                }

                // 普通文本段
                int next = i;
                while (next < text.Length)
                {
                    if (
                        next + 1 < text.Length
                        && text[next] == '*'
                        && text[next + 1] == '*'
                    )
                        break;
                    if (text[next] == '`')
                        break;
                    next++;
                }
                if (next == i)
                    next = i + 1;
                sb.Append(EscapeLiteral(text.Substring(i, next - i)));
                i = next;
            }
            return sb.ToString();
        }

        /// <summary>
        /// 转义文本中可能被富文本解析器误认成标签的 '&lt;'：
        /// 在 '&lt;' 后插入零宽空格，视觉上无变化，但不会被当成 &lt;color&gt; 等标签。
        /// </summary>
        private static string EscapeLiteral(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('<') < 0)
                return s;
            return s.Replace("<", "<\u200B");
        }

    }
}
