using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Framework.XYEditor.ArtWorkbench
{
    internal static class WorkBuddyWire
    {
        public static string Input(string prompt, string schema, byte[][] images)
        {
            if (string.IsNullOrWhiteSpace(prompt) || string.IsNullOrWhiteSpace(schema))
                throw new InvalidOperationException("请检查 WorkBuddy 的指令和参数格式。");
            var text = prompt + "\n严格按以下 JSON Schema 只输出一个 JSON 对象。不要使用 Markdown、代码块或附加说明。" +
                "禁止调用工具、执行命令、访问文件或网络。只根据本条消息和随附图片判断。\n" + schema;
            var escaped = Regex.Replace(text, @"[""\\\x00-\x1f\u0085\u2028\u2029]", m => "\\u" + ((int)m.Value[0]).ToString("x4"));
            var line = new StringBuilder("{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":[{\"type\":\"text\",\"text\":\"");
            line.Append(escaped).Append("\"}");
            if (images != null)
            {
                foreach (var image in images)
                {
                    if (image == null || image.Length == 0) throw new InvalidOperationException("缩略图为空，请重新扫描素材。");
                    line.Append(",{\"type\":\"image\",\"source\":{\"type\":\"base64\",\"media_type\":\"image/png\",\"data\":\"")
                        .Append(Convert.ToBase64String(image)).Append("\"}}");
                }
            }
            return line.Append("]}}\n").ToString();
        }

        static InvalidOperationException Invalid() => new InvalidOperationException("WorkBuddy 返回的结果格式不完整或不唯一。请检查 CLI 版本后重试。");

        public static SignIn InspectAccount(string stdout)
            => InspectInit(stdout, out _, out _, out _);

        public static SignIn InspectInit(string stdout, out string currentModel, out List<string> modelIds, out List<string> modelLabels)
        {
            currentModel = "";
            modelIds = new List<string>();
            modelLabels = new List<string>();
            using (var r = new StringReader(stdout ?? ""))
            {
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    line = line.TrimStart('\uFEFF', ' ', '\t');
                    if (!line.StartsWith("{", StringComparison.Ordinal)) continue;
                    try
                    {
                        var evt = ArtJson.ParseObject(line);
                        if (ArtJson.GetString(evt, "type") != "control_response") continue;
                        var resp = ArtJson.GetObject(evt, "response");
                        if (resp == null || ArtJson.GetString(resp, "request_id") != "studio-init"
                            || ArtJson.GetString(resp, "subtype") != "success") continue;
                        var payload = ArtJson.GetObject(resp, "response");
                        if (payload == null) return SignIn.Unknown;
                        currentModel = ArtJson.GetString(payload, "currentModelId", "");
                        var models = ArtJson.GetList(payload, "models");
                        if (models != null)
                        {
                            foreach (var mObj in models)
                            {
                                if (mObj is Dictionary<string, object> mDict)
                                {
                                    string id = ArtJson.GetString(mDict, "id", "");
                                    string nm = ArtJson.GetString(mDict, "name", id);
                                    if (!string.IsNullOrWhiteSpace(id))
                                    {
                                        modelIds.Add(id);
                                        modelLabels.Add(string.IsNullOrWhiteSpace(nm) || nm == id ? id : $"{nm} ({id})");
                                    }
                                }
                            }
                        }
                        if (!payload.TryGetValue("account", out object acctObj)) return SignIn.Unknown;
                        if (acctObj == null) return SignIn.SignedOut;
                        if (acctObj is Dictionary<string, object> acct && acct.Count > 0) return SignIn.Ready;
                    }
                    catch { }
                }
            }
            return SignIn.Unknown;
        }

        public static string Parse(string stdout)
        {
            if (string.IsNullOrWhiteSpace(stdout)) throw Invalid();
            string answer = null;
            using (var reader = new StringReader(stdout))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    line = line.TrimStart('\uFEFF', ' ', '\t');
                    if (line.Length == 0 || line[0] != '{') continue;
                    Dictionary<string, object> fields;
                    try { fields = ArtJson.ParseObject(line); }
                    catch { continue; }
                    string type = ArtJson.GetString(fields, "type");
                    if (type == "error") throw Failure(line);
                    if (type != "result") continue;
                    if (ArtJson.GetBool(fields, "is_error") ||
                        (!string.IsNullOrEmpty(ArtJson.GetString(fields, "subtype")) && ArtJson.GetString(fields, "subtype") != "success") ||
                        (fields.TryGetValue("error", out object errObj) && errObj != null))
                        throw Failure(line);
                    string payload = null;
                    if (fields.TryGetValue("structured_output", out object so) && so != null)
                        payload = so is string s1 ? s1 : ArtJson.Stringify(so);
                    else if (fields.TryGetValue("result", out object res) && res != null)
                        payload = res is string s2 ? s2 : ArtJson.Stringify(res);
                    if (string.IsNullOrWhiteSpace(payload)) throw Invalid();
                    answer = ArtJson.ExtractJsonObject(payload);
                }
            }
            return answer ?? throw Invalid();
        }

        static InvalidOperationException Failure(string line)
        {
            var s = (line ?? "").ToLowerInvariant();
            if (s.Contains("401") || s.Contains("unauthorized") || s.Contains("not logged") || s.Contains("login") || s.Contains("authentication required") || s.Contains("sign in") || s.Contains("登录"))
                return new InvalidOperationException("WorkBuddy CLI 令牌已失效（401）。请打开「AI 设置 → WorkBuddy → 登录/切换账号」，在弹出的终端中输入 /login 回车重新授权（桌面端与 CLI 登录态独立）；或切换至 Codex CLI / HTTP API。");
            if (s.Contains("quota") || s.Contains("rate limit") || s.Contains("额度") || s.Contains("积分"))
                return new InvalidOperationException("WorkBuddy 额度或调用频率受限，请检查账号后重试。");
            return new InvalidOperationException("WorkBuddy 未完成任务，请检查登录、网络和所选模型的能力。");
        }
    }
}
