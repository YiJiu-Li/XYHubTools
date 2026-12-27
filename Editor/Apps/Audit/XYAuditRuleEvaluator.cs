using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Framework.XYEditor.Bridge;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace Framework.XYEditor.Audit
{
    public sealed class AuditFindingItem
    {
        public string RuleId;
        public string Pack;
        public string Severity;
        public string Title;
        public string TargetPath;
        public string ScenePath;
        public string Scope;
        public string Expected;
        public string FixHint;
        public string EvidenceText;
        public bool Selected = true;
    }

    public sealed class AuditRunReport
    {
        public string Scope;
        public string ModuleFilter;
        public string ExecutedAt;
        public int RulesEvaluated;
        public int TargetCount;
        public int CandidateCount;
        public bool Complete => TargetCount > 0 && RulesEvaluated > 0 && Warnings.Count == 0 && TargetCount == CandidateCount;
        public readonly List<AuditFindingItem> Findings = new List<AuditFindingItem>();
        public readonly List<string> Warnings = new List<string>();
    }

    /// <summary>
    /// 与 Python MCP 共用 Agent~/rules/&lt;pack&gt;/rules.json 的轻量 C# 求值器，
    /// 供 Hub 面板一键体检并生成 AI 修复上下文，无需重编译即可生效新规则。
    /// </summary>
    internal static class XYAuditRuleEvaluator
    {
        private static readonly Regex MetaGuidRegex = new Regex(@"^guid:\s*([0-9a-fA-F]{32})\s*$", RegexOptions.Multiline | RegexOptions.Compiled);

        public static AuditRunReport Run(string scope, string moduleFilter, string prefabFilter, int maxObjects = 2000)
        {
            var report = new AuditRunReport
            {
                Scope = scope,
                ModuleFilter = moduleFilter ?? "",
                ExecutedAt = DateTime.Now.ToString("HH:mm:ss"),
            };

            if (scope == "project")
            {
                EvaluateProject(report, moduleFilter);
                return report;
            }

            var req = new AuditService.AuditArgs
            {
                scope = scope,
                modulePath = string.IsNullOrEmpty(moduleFilter) ? null : moduleFilter.Trim(),
                prefabPath = string.IsNullOrEmpty(prefabFilter) ? null : prefabFilter.Trim(),
                maxObjects = maxObjects,
            };

            var factsObj = AuditService.CollectFactsObject(scope, maxObjects, req);
            report.CandidateCount = factsObj.candidateCount;
            if (factsObj.truncated) report.Warnings.Add("达到扫描上限，未覆盖全部目标。");
            if (factsObj.warnings != null)
                report.Warnings.AddRange(factsObj.warnings);

            string factsJson = JsonUtility.ToJson(factsObj);
            var rootDict = MiniJson.Parse(factsJson) as Dictionary<string, object>;
            if (rootDict == null)
            {
                report.Warnings.Add("体检事实反序列化失败。");
                return report;
            }

            var rulePacks = factsObj.rulePacks;
            if (rulePacks == null || rulePacks.Length == 0)
            {
                report.Warnings.Add("未找到任何 rules.json 规则包。");
                return report;
            }

            var objectTargets = GetList(rootDict, "objects");
            var prefabTargets = GetList(rootDict, "prefabs");
            var rokidScriptTargets = GetList(rootDict, "rokidScripts");

            if (scope == "scene") report.TargetCount = objectTargets.Count;
            else if (scope == "prefab") report.TargetCount = prefabTargets.Count;
            else if (scope == "rokid") report.TargetCount = prefabTargets.Count + rokidScriptTargets.Count;

            if (scope == "scene") report.CandidateCount = report.TargetCount;
            if (report.TargetCount == 0) report.Warnings.Add("没有可检查的目标。");
            var evaluated = new HashSet<string>();
            foreach (var pack in rulePacks)
            {
                if (pack == null || string.IsNullOrEmpty(pack.json)) continue;
                Dictionary<string, object> packObj;
                try { packObj = MiniJson.Parse(pack.json) as Dictionary<string, object>
                    ?? throw new FormatException("规则包必须是对象"); }
                catch (FormatException ex) { report.Warnings.Add(pack.name + " 解析失败 " + ex.Message); continue; }
                if (packObj == null) continue;
                var rules = GetList(packObj, "rules");
                foreach (var ruleObj in rules)
                {
                    var rule = ruleObj as Dictionary<string, object>;
                    if (rule == null) continue;
                    string kind = GetStr(rule, "scope", "object");
                    List<object> targets = null;
                    if (kind == "object" && scope == "scene") targets = objectTargets;
                    else if (kind == "prefab" && (scope == "prefab" || scope == "rokid")) targets = prefabTargets;
                    else if (kind == "rokidScript" && scope == "rokid") targets = rokidScriptTargets;
                    if (targets == null) continue;

                    evaluated.Add(GetStr(rule, "id", ""));
                    report.RulesEvaluated++;
                    EvaluateTargetsAgainstRule(report, pack.name, kind, rule, targets);
                }
            }

            if (scope == "prefab" || scope == "rokid")
            {
                foreach (var id in new[] { "rokid.prefab-missing-script", "rokid.prefab-business-script",
                    "rokid.prefab-cross-module-ref", "rokid.prefab-dangling-ref",
                    "rokid.android-macro-missing", "rokid.android-macro-mismatch" })
                    if ((scope == "rokid" || id.StartsWith("rokid.prefab-")) && !evaluated.Contains(id))
                        report.Warnings.Add("缺少必需规则 " + id);
            }
            if (report.RulesEvaluated == 0) report.Warnings.Add("没有可执行的规则。");
            SortFindings(report.Findings);
            return report;
        }

        private static void EvaluateProject(AuditRunReport report, string moduleFilter)
        {
            var warnings = new List<string>();
            var rulePacks = AuditService.LoadRulePacks(warnings);
            report.Warnings.AddRange(warnings);

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string assetsDir = Path.Combine(projectRoot, "Assets");

            // 1. 重复 GUID 统计
            var guidOwners = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            int metaCount = 0;
            if (Directory.Exists(assetsDir))
            {
                foreach (string metaFile in Directory.EnumerateFiles(assetsDir, "*.meta", SearchOption.AllDirectories))
                {
                    metaCount++;
                    try
                    {
                        string text = ReadHead(metaFile, 512);
                        var m = MetaGuidRegex.Match(text);
                        if (!m.Success) continue;
                        string g = m.Groups[1].Value.ToLowerInvariant();
                        string rel = MakeRelative(projectRoot, metaFile);
                        if (!guidOwners.TryGetValue(g, out var list))
                            guidOwners[g] = list = new List<string>();
                        list.Add(rel);
                    }
                    catch (Exception ex) { report.Warnings.Add(metaFile + " " + ex.Message); }
                }
            }
            var duplicateGuids = new List<object>();
            foreach (var kv in guidOwners)
            {
                if (kv.Value.Count > 1)
                {
                    kv.Value.Sort(StringComparer.OrdinalIgnoreCase);
                    duplicateGuids.Add(new Dictionary<string, object>
                    {
                        { "guid", kv.Key },
                        { "paths", new List<object>(kv.Value.ToArray()) },
                    });
                }
            }

            // 2. asmdef 引用断裂检查（两遍扫描：先收全量名称，避免字母序顺序依赖）
            var knownAsmNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var asm in CompilationPipeline.GetAssemblies())
                knownAsmNames.Add(asm.name);

            var parsedAsmdefs = new List<(string path, Dictionary<string, object> doc)>();
            foreach (string asmGuid in AssetDatabase.FindAssets("t:AssemblyDefinitionAsset", new[] { "Assets" }))
            {
                string asmPath = AssetDatabase.GUIDToAssetPath(asmGuid);
                if (string.IsNullOrEmpty(asmPath)) continue;
                try
                {
                    string raw = File.ReadAllText(Path.Combine(projectRoot, asmPath), Encoding.UTF8);
                    var doc = MiniJson.Parse(raw) as Dictionary<string, object>;
                    if (doc == null) continue;
                    if (doc.TryGetValue("name", out var nm) && nm is string sName && !string.IsNullOrEmpty(sName))
                        knownAsmNames.Add(sName);
                    if (string.IsNullOrEmpty(moduleFilter) || asmPath.StartsWith(moduleFilter, StringComparison.OrdinalIgnoreCase))
                        parsedAsmdefs.Add((asmPath, doc));
                }
                catch (Exception ex)
                {
                    if (string.IsNullOrEmpty(moduleFilter) || asmPath.StartsWith(moduleFilter, StringComparison.OrdinalIgnoreCase))
                        report.Warnings.Add(asmPath + " " + ex.Message);
                }
            }

            var brokenAsmdefs = new List<object>();
            foreach (var (asmPath, doc) in parsedAsmdefs)
            {
                var refs = GetList(doc, "references");
                for (int idx = 0; idx < refs.Count; idx++)
                {
                    string r = refs[idx] as string ?? "";
                    if (r.StartsWith("GUID:", StringComparison.OrdinalIgnoreCase))
                    {
                        string refGuid = r.Substring(5).Trim();
                        string resolved = AssetDatabase.GUIDToAssetPath(refGuid);
                        if (string.IsNullOrEmpty(resolved) || !resolved.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase))
                        {
                            brokenAsmdefs.Add(new Dictionary<string, object>
                            {
                                { "file", asmPath },
                                { "referenceIndex", (double)idx },
                                { "reference", r },
                                { "reason", string.IsNullOrEmpty(resolved) ? "GUID not found in AssetDatabase" : "Target is not an .asmdef: " + resolved },
                                { "candidates", new List<object>() },
                            });
                        }
                    }
                    else if (!string.IsNullOrEmpty(r) && !knownAsmNames.Contains(r))
                    {
                        brokenAsmdefs.Add(new Dictionary<string, object>
                        {
                            { "file", asmPath },
                            { "referenceIndex", (double)idx },
                            { "reference", r },
                            { "reason", "Assembly name not found in CompilationPipeline" },
                            { "candidates", new List<object>() },
                        });
                    }
                }
            }

            report.CandidateCount = report.TargetCount = metaCount;
            var projectFact = new Dictionary<string, object>
            {
                { "path", projectRoot.Replace('\\', '/') },
                { "projectPath", projectRoot.Replace('\\', '/') },
                { "duplicateGuidCount", (double)duplicateGuids.Count },
                { "duplicateGuids", duplicateGuids },
                { "brokenAsmdefRefCount", (double)brokenAsmdefs.Count },
                { "brokenAsmdefRefs", brokenAsmdefs },
                { "danglingRefCount", 0.0 },
                { "danglingRefs", new List<object>() },
            };

            var targets = new List<object> { projectFact };
            foreach (var pack in rulePacks)
            {
                if (pack == null || string.IsNullOrEmpty(pack.json)) continue;
                Dictionary<string, object> packObj;
                try { packObj = MiniJson.Parse(pack.json) as Dictionary<string, object>
                    ?? throw new FormatException("规则包必须是对象"); }
                catch (FormatException ex) { report.Warnings.Add(pack.name + " 解析失败 " + ex.Message); continue; }
                if (packObj == null) continue;
                foreach (var ruleObj in GetList(packObj, "rules"))
                {
                    var rule = ruleObj as Dictionary<string, object>;
                    if (rule == null) continue;
                    string kind = GetStr(rule, "scope", "object");
                    if (kind != "project") continue;
                    string rid = GetStr(rule, "id", "");
                    if (rid == "unity.dangling-reference") continue; // 深度资产悬空引用由 prefab / MCP 分页扫描承担
                    report.RulesEvaluated++;
                    EvaluateTargetsAgainstRule(report, pack.name, kind, rule, targets);
                }
            }
            SortFindings(report.Findings);
        }

        private static void EvaluateTargetsAgainstRule(AuditRunReport report, string packName, string kind, Dictionary<string, object> rule, List<object> targets)
        {
            string rid = GetStr(rule, "id", "");
            string severity = GetStr(rule, "severity", "warning");
            string title = GetStr(rule, "title", rid);
            string expected = GetStr(rule, "expected", "");
            string fixHint = GetStr(rule, "fixHint", "");
            var whenList = GetList(rule, "when");
            var evidenceKeys = GetList(rule, "evidence");

            foreach (var targetObj in targets)
            {
                var target = targetObj as Dictionary<string, object>;
                if (target == null) continue;
                if (!RuleMatch(whenList, target)) continue;

                string targetPath = GetStr(target, "path", GetStr(target, "projectPath", "project"));
                var sb = new StringBuilder();
                foreach (var kObj in evidenceKeys)
                {
                    string key = kObj as string;
                    if (string.IsNullOrEmpty(key) || key == "path") continue;
                    if (TryFactGet(target, key, out object val) && val != null)
                    {
                        if (sb.Length > 0) sb.Append(" | ");
                        sb.Append(key).Append(": ").Append(FormatValue(val));
                    }
                }

                report.Findings.Add(new AuditFindingItem
                {
                    RuleId = rid,
                    Pack = packName,
                    Severity = severity,
                    Title = title,
                    TargetPath = targetPath,
                    ScenePath = kind == "object" ? targetPath : "",
                    Scope = kind,
                    Expected = expected,
                    FixHint = fixHint,
                    EvidenceText = sb.ToString(),
                    Selected = true,
                });
            }
        }

        private static void SortFindings(List<AuditFindingItem> findings)
        {
            findings.Sort((a, b) =>
            {
                int sa = a.Severity == "error" ? 0 : 1;
                int sb = b.Severity == "error" ? 0 : 1;
                int cmp = sa.CompareTo(sb);
                if (cmp != 0) return cmp;
                return string.Compare(a.TargetPath, b.TargetPath, StringComparison.OrdinalIgnoreCase);
            });
        }

        private static bool RuleMatch(List<object> whenList, Dictionary<string, object> target)
        {
            foreach (var condObj in whenList)
            {
                var cond = condObj as Dictionary<string, object>;
                if (cond == null) return false;
                string fact = GetStr(cond, "fact", "");
                if (!TryFactGet(target, fact, out object actual)) return false;

                string op = null;
                object expected = null;
                foreach (var kv in cond)
                {
                    if (kv.Key != "fact") { op = kv.Key; expected = kv.Value; break; }
                }
                if (string.IsNullOrEmpty(op) || !EvalOp(op, actual, expected))
                    return false;
            }
            return true;
        }

        private static bool EvalOp(string op, object actual, object expected)
        {
            switch (op)
            {
                case "equals": return JsonEquals(actual, expected);
                case "notEquals": return !JsonEquals(actual, expected);
                case "gt": return ToDouble(actual, out double a1) && ToDouble(expected, out double b1) && a1 > b1;
                case "gte": return ToDouble(actual, out double a2) && ToDouble(expected, out double b2) && a2 >= b2;
                case "lt": return ToDouble(actual, out double a3) && ToDouble(expected, out double b3) && a3 < b3;
                case "lte": return ToDouble(actual, out double a4) && ToDouble(expected, out double b4) && a4 <= b4;
                case "exists": return (actual != null) == (expected is bool b && b);
                case "in":
                    if (expected is List<object> list)
                        foreach (var item in list) if (JsonEquals(actual, item)) return true;
                    return false;
                default: return false;
            }
        }

        private static bool TryFactGet(object obj, string path, out object value)
        {
            value = obj;
            if (string.IsNullOrEmpty(path)) return true;
            foreach (string seg in path.Split('.'))
            {
                if (value is Dictionary<string, object> dict)
                {
                    if (!dict.TryGetValue(seg, out value)) { value = null; return false; }
                }
                else if (value is List<object> list)
                {
                    if (!int.TryParse(seg, out int idx) || idx < 0 || idx >= list.Count) { value = null; return false; }
                    value = list[idx];
                }
                else
                {
                    value = null;
                    return false;
                }
            }
            return true;
        }

        private static bool JsonEquals(object a, object b)
        {
            if (a == null && b == null) return true;
            if (a == null || b == null) return false;
            if (ToDouble(a, out double da) && ToDouble(b, out double db))
                return Math.Abs(da - db) < 1e-9;
            return string.Equals(Convert.ToString(a, CultureInfo.InvariantCulture),
                Convert.ToString(b, CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        private static bool ToDouble(object v, out double d)
        {
            if (v is double dv) { d = dv; return true; }
            if (v is int iv) { d = iv; return true; }
            if (v is long lv) { d = lv; return true; }
            if (v is float fv) { d = fv; return true; }
            d = 0;
            return false;
        }

        private static string FormatValue(object val)
        {
            if (val is List<object> list)
            {
                var items = new List<string>();
                int limit = Math.Min(list.Count, 4);
                for (int i = 0; i < limit; i++) items.Add(FormatValue(list[i]));
                if (list.Count > limit) items.Add($"+{list.Count - limit} 项");
                return "[" + string.Join(", ", items) + "]";
            }
            if (val is Dictionary<string, object> dict)
            {
                var parts = new List<string>();
                foreach (var kv in dict)
                    parts.Add(kv.Key + "=" + FormatValue(kv.Value));
                return "{" + string.Join(", ", parts) + "}";
            }
            return Convert.ToString(val, CultureInfo.InvariantCulture) ?? "null";
        }

        public static string BuildAiRepairContext(AuditRunReport report)
        {
            if (report == null) return "";
            var selected = new List<AuditFindingItem>();
            foreach (var f in report.Findings)
                if (f.Selected) selected.Add(f);

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..")).Replace('\\', '/');
            var sb = new StringBuilder();
            sb.AppendLine($"请帮我诊断并修复当前 Unity 工程（`{projectRoot}`）的体检问题，先复核证据再给出/执行最小修改方案：");
            sb.AppendLine($"- 体检范围：`{report.Scope}`" + (string.IsNullOrEmpty(report.ModuleFilter) ? "" : $" | 模块过滤：`{report.ModuleFilter}`"));
            sb.AppendLine($"- 勾选问题数：{selected.Count} / 总命中：{report.Findings.Count}");
            sb.AppendLine();

            for (int i = 0; i < selected.Count; i++)
            {
                var f = selected[i];
                sb.AppendLine($"{i + 1}. **[{f.Severity.ToUpperInvariant()}] {f.Title}** (`{f.RuleId}`)");
                sb.AppendLine($"   - 目标：`{f.TargetPath}`");
                if (!string.IsNullOrEmpty(f.EvidenceText))
                    sb.AppendLine($"   - 证据：{f.EvidenceText}");
                if (!string.IsNullOrEmpty(f.Expected))
                    sb.AppendLine($"   - 预期：`{f.Expected}`");
                if (!string.IsNullOrEmpty(f.FixHint))
                    sb.AppendLine($"   - 建议：{f.FixHint}");
            }

            sb.AppendLine();
            sb.AppendLine("执行要求：先核对目标源码与 Prefab 真实状态，若需批量修改场景或组件属性，请先用 `unity_batch(mode=\"semantic\")` 预检并确认后执行，完成后再用 `unity_audit_module` 复查验证。");
            return sb.ToString();
        }

        private static List<object> GetList(Dictionary<string, object> dict, string key)
        {
            if (dict != null && dict.TryGetValue(key, out object v) && v is List<object> list)
                return list;
            return new List<object>();
        }

        private static string GetStr(Dictionary<string, object> dict, string key, string fallback)
        {
            if (dict != null && dict.TryGetValue(key, out object v) && v is string s)
                return s;
            return fallback;
        }

        private static string ReadHead(string path, int maxBytes)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int len = (int)Math.Min(maxBytes, fs.Length);
                byte[] buf = new byte[len];
                int read = fs.Read(buf, 0, len);
                return Encoding.UTF8.GetString(buf, 0, read);
            }
        }

        private static string MakeRelative(string root, string fullPath)
        {
            string r = root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (fullPath.StartsWith(r, StringComparison.OrdinalIgnoreCase))
                return fullPath.Substring(r.Length).Replace('\\', '/');
            return fullPath.Replace('\\', '/');
        }

        // ─────────────── 零依赖轻量 JSON 解析器 ───────────────
        internal static class MiniJson
        {
            public static object Parse(string text)
            {
                if (string.IsNullOrEmpty(text)) throw Invalid(0);
                int i = 0;
                var result = ParseValue(text, ref i, 0);
                SkipWs(text, ref i);
                if (i != text.Length) throw Invalid(i);
                return result;
            }

            private static FormatException Invalid(int i) => new FormatException($"JSON 格式错误，字符偏移 {i}");
            private static bool Take(string s, ref int i, char c)
            {
                SkipWs(s, ref i);
                if (i == s.Length || s[i] != c) return false;
                i++;
                return true;
            }

            private static object ParseValue(string s, ref int i, int depth)
            {
                SkipWs(s, ref i);
                if (depth > 128 || i >= s.Length) throw Invalid(i);
                if (Take(s, ref i, '{'))
                {
                    var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                    if (Take(s, ref i, '}')) return dict;
                    do
                    {
                        SkipWs(s, ref i);
                        string key = ParseString(s, ref i);
                        if (dict.ContainsKey(key) || !Take(s, ref i, ':')) throw Invalid(i);
                        dict.Add(key, ParseValue(s, ref i, depth + 1));
                    } while (Take(s, ref i, ','));
                    if (!Take(s, ref i, '}')) throw Invalid(i);
                    return dict;
                }
                if (Take(s, ref i, '['))
                {
                    var list = new List<object>();
                    if (Take(s, ref i, ']')) return list;
                    do { list.Add(ParseValue(s, ref i, depth + 1)); } while (Take(s, ref i, ','));
                    if (!Take(s, ref i, ']')) throw Invalid(i);
                    return list;
                }
                if (s[i] == '"') return ParseString(s, ref i);
                if (s[i] == 't' && string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
                if (s[i] == 'f' && string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
                if (s[i] == 'n' && string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
                var number = Number.Match(s, i);
                if (!number.Success || !double.TryParse(number.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                    || double.IsInfinity(d)) throw Invalid(i);
                i += number.Length;
                return d;
            }

            private static readonly Regex Number = new Regex(@"\G-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?");

            private static string ParseString(string s, ref int i)
            {
                if (i >= s.Length || s[i] != '"') throw Invalid(i);
                i++;
                var sb = new StringBuilder();
                while (i < s.Length)
                {
                    char c = s[i++];
                    if (c == '"') return sb.ToString();
                    if (c < 32) throw Invalid(i - 1);
                    if (c != '\\') { sb.Append(c); continue; }
                    if (i >= s.Length) break;
                    char esc = s[i++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 > s.Length || !ushort.TryParse(s.Substring(i, 4), NumberStyles.AllowHexSpecifier,
                                CultureInfo.InvariantCulture, out var code)) throw Invalid(i);
                            sb.Append((char)code);
                            i += 4;
                            break;
                        default: throw Invalid(i - 1);
                    }
                }
                throw Invalid(i);
            }

            private static void SkipWs(string s, ref int i)
            {
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            }
        }
    }
}
