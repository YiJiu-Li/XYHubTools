using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace Framework.XYEditor.ArtWorkbench
{
    /// <summary>
    /// OpenAI 兼容 HTTP 协议传输层（支持 DeepSeek、Ollama、OpenAI、Gemini 兼容端点、通义千问、自建中转）。
    /// 使用标准库 HttpWebRequest，零第三方依赖，支持多模态 PNG vision 与取消令牌。
    /// </summary>
    internal static class OpenAiCompatWire
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static SignIn Probe(OpenAiCompatConfig cfg, CancellationToken ct)
        {
            if (cfg == null || !cfg.IsConfigured) return SignIn.SignedOut;
            HttpWebRequest req = null;
            try
            {
                req = (HttpWebRequest)WebRequest.Create(cfg.ModelsUrl);
                req.Method = "GET";
                req.Timeout = 10000;
                req.ReadWriteTimeout = 10000;
                if (!string.IsNullOrWhiteSpace(cfg.apiKey))
                    req.Headers["Authorization"] = "Bearer " + cfg.apiKey.Trim();
                using (ct.Register(() => { try { req.Abort(); } catch { } }))
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    int code = (int)resp.StatusCode;
                    return code >= 200 && code < 300 ? SignIn.Ready : SignIn.Unknown;
                }
            }
            catch (WebException ex)
            {
                if (ct.IsCancellationRequested) return SignIn.Unknown;
                if (ex.Response is HttpWebResponse http)
                {
                    int code = (int)http.StatusCode;
                    if (code == 401 || code == 403) return SignIn.SignedOut;
                    // 部分中转或自定义代理不实现 GET /models，返回 404/405 仍可正常调用 chat/completions
                    if (code == 404 || code == 405) return SignIn.Ready;
                }
                return SignIn.Broken;
            }
            catch
            {
                return SignIn.Broken;
            }
        }

        public static string Send(OpenAiCompatConfig cfg, string prompt, string schema, byte[][] images, int timeoutMs, CancellationToken ct)
        {
            if (cfg == null || !cfg.IsConfigured)
                throw new InvalidOperationException("HTTP API 未配置完成，请填写 Base URL、模型名与 API Key。");

            bool useImages = images != null && images.Length > 0 && cfg.supportsVision;
            string systemMsg = "你是 Unity 美术工作台的结构化参数助手。严格只输出符合用户所提供 JSON Schema 的单个合法 JSON 对象，不要输出 Markdown 代码块或任何多余解释。";
            string userText = prompt + "\n\n严格按以下 JSON Schema 输出单个 JSON 对象：\n" + schema;

            object userContent;
            if (useImages)
            {
                var parts = new List<object>(images.Length + 1)
                {
                    new Dictionary<string, object> { ["type"] = "text", ["text"] = userText }
                };
                foreach (var img in images)
                {
                    if (img == null || img.Length == 0) continue;
                    parts.Add(new Dictionary<string, object>
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new Dictionary<string, object>
                        {
                            ["url"] = "data:image/png;base64," + Convert.ToBase64String(img)
                        }
                    });
                }
                userContent = parts;
            }
            else
            {
                userContent = userText;
            }

            var body = new Dictionary<string, object>
            {
                ["model"] = cfg.model.Trim(),
                ["temperature"] = Math.Max(0f, Math.Min(1.5f, cfg.temperature)),
                ["response_format"] = new Dictionary<string, object> { ["type"] = "json_object" },
                ["messages"] = new List<object>
                {
                    new Dictionary<string, object> { ["role"] = "system", ["content"] = systemMsg },
                    new Dictionary<string, object> { ["role"] = "user", ["content"] = userContent }
                }
            };

            string jsonBody = ArtJson.Stringify(body);
            string raw = PostJson(cfg, jsonBody, timeoutMs, ct, allowRetryWithoutResponseFormat: true);
            return ExtractAssistantJson(raw);
        }

        static string PostJson(OpenAiCompatConfig cfg, string jsonBody, int timeoutMs, CancellationToken ct, bool allowRetryWithoutResponseFormat)
        {
            var req = (HttpWebRequest)WebRequest.Create(cfg.ChatCompletionsUrl);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            if (!string.IsNullOrWhiteSpace(cfg.apiKey))
                req.Headers["Authorization"] = "Bearer " + cfg.apiKey.Trim();

            using (ct.Register(() => { try { req.Abort(); } catch { } }))
            {
                try
                {
                    byte[] data = Utf8.GetBytes(jsonBody);
                    req.ContentLength = data.Length;
                    using (var stream = req.GetRequestStream())
                        stream.Write(data, 0, data.Length);

                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var reader = new StreamReader(resp.GetResponseStream(), Utf8))
                        return reader.ReadToEnd();
                }
                catch (WebException ex)
                {
                    if (ct.IsCancellationRequested) throw new OperationCanceledException();
                    string errText = "";
                    int status = 0;
                    if (ex.Response is HttpWebResponse http)
                    {
                        status = (int)http.StatusCode;
                        try
                        {
                            using (var sr = new StreamReader(http.GetResponseStream(), Utf8))
                                errText = sr.ReadToEnd();
                        }
                        catch { }
                    }
                    // 部分模型/网关不支持 response_format=json_object，自动降级重试一次
                    if (allowRetryWithoutResponseFormat && status == 400 &&
                        (errText.IndexOf("response_format", StringComparison.OrdinalIgnoreCase) >= 0
                         || errText.IndexOf("json_object", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        var stripped = jsonBody.Replace("\"response_format\":{\"type\":\"json_object\"},", "");
                        return PostJson(cfg, stripped, timeoutMs, ct, false);
                    }
                    if (status == 401 || status == 403)
                        throw new InvalidOperationException("HTTP API 认证失败（401/403），请检查 API Key。");
                    if (status == 429)
                        throw new InvalidOperationException("HTTP API 频率或额度受限（429），请稍后重试。");
                    if (ex.Status == WebExceptionStatus.Timeout)
                        throw new TimeoutException("HTTP API 请求超时，请检查网络或切换模型。");
                    string brief = string.IsNullOrEmpty(errText) ? ex.Message : errText.Substring(0, Math.Min(220, errText.Length));
                    throw new InvalidOperationException($"HTTP API 请求失败（HTTP {status}）：{brief}");
                }
            }
        }

        static string ExtractAssistantJson(string rawResponse)
        {
            var root = ArtJson.ParseObject(rawResponse);
            var choices = ArtJson.GetList(root, "choices");
            if (choices == null || choices.Count == 0 || !(choices[0] is Dictionary<string, object> first))
                throw new InvalidOperationException("HTTP API 响应中缺少 choices 字段。");
            var msg = ArtJson.GetObject(first, "message");
            if (msg == null || !msg.TryGetValue("content", out object contentObj) || contentObj == null)
                throw new InvalidOperationException("HTTP API 响应中缺少 message.content。");

            string text;
            if (contentObj is string s) text = s;
            else if (contentObj is List<object> parts)
            {
                var sb = new StringBuilder();
                foreach (var p in parts)
                    if (p is Dictionary<string, object> d) sb.Append(ArtJson.GetString(d, "text"));
                text = sb.ToString();
            }
            else text = contentObj.ToString();

            return ArtJson.ExtractJsonObject(text);
        }
    }
}
