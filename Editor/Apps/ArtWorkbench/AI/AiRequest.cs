using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Framework.XYEditor.ArtWorkbench
{
    /// <summary>
    /// 统一异步 AI 请求生命周期，透明支持 Codex CLI、WorkBuddy CLI 与 OpenAI 兼容 HTTP API。
    /// </summary>
    internal sealed class AiRequest : IDisposable
    {
        const string CodexArgs = " --ephemeral --skip-git-repo-check --ignore-user-config --sandbox read-only --web-search disabled --no-subagents --no-read-memories --disable shell_tool --disable apps --disable plugins --disable hooks --disable js_repl --effort low --color never --output-schema params.json -o reply.json -";
        const int TimeoutSeconds = 120;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        readonly object sync = new object();
        readonly CancellationTokenSource cts = new CancellationTokenSource();
        Process active;
        volatile bool cancelled;
        public readonly Task<string> Result;

        public AiRequest(AiEndpoint endpoint, string prompt, string schema, byte[][] images = null, string modelOverride = null)
        {
            if (endpoint == null) throw new ArgumentNullException(nameof(endpoint));
            if (string.IsNullOrWhiteSpace(prompt) || prompt.Length > 48000)
                throw new ArgumentException("提示词为空或超过长度上限，请精简上下文后重试。");
            var snapshots = SnapshotImages(images);
            string cleanModel = SanitizeModelId(modelOverride);
            Result = Task.Run(() => endpoint.IsHttp
                ? OpenAiCompatWire.Send(endpoint.httpConfig, prompt, schema, snapshots, (TimeoutSeconds + 10 * snapshots.Length) * 1000, cts.Token)
                : RunCli(endpoint, prompt, schema, snapshots, cleanModel));
        }

        static string SanitizeModelId(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var sb = new StringBuilder();
            foreach (char ch in raw.Trim())
                if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.' || ch == ':' || ch == '/')
                    sb.Append(ch);
            return sb.ToString();
        }

        static byte[][] SnapshotImages(byte[][] images)
        {
            if (images == null || images.Length == 0) return Array.Empty<byte[]>();
            if (images.Length > 10) throw new ArgumentException("单次视觉请求最多支持 10 张 PNG 图。");
            var copy = new byte[images.Length][];
            int total = 0;
            for (int i = 0; i < images.Length; i++)
            {
                var bytes = images[i];
                if (bytes == null || bytes.Length < 57 || bytes.Length > 16 * 1024 * 1024 || (total += bytes.Length) > 64 * 1024 * 1024)
                    throw new ArgumentException("图片为空、过大或不完整，请重新生成缩略图。");
                var png = copy[i] = (byte[])bytes.Clone();
                if (ReadUInt(png, 0) != 0x89504e47 || ReadUInt(png, 4) != 0x0d0a1a0a ||
                    ReadUInt(png, 8) != 13 || ReadUInt(png, 12) != 0x49484452)
                    throw new ArgumentException("第 " + (i + 1) + " 张图片不是有效 PNG。");
            }
            return copy;
        }

        static uint ReadUInt(byte[] data, int i)
            => ((uint)data[i] << 24) | ((uint)data[i + 1] << 16) | ((uint)data[i + 2] << 8) | data[i + 3];

        string RunCli(AiEndpoint endpoint, string prompt, string schema, byte[][] images, string modelOverride)
        {
            string folder = null;
            bool wb = endpoint.Tencent;
            string name = endpoint.Name + (string.IsNullOrEmpty(modelOverride) ? "" : " (" + modelOverride + ")");
            var files = new string[images.Length + 2];
            try
            {
                if (cancelled) throw new OperationCanceledException();
                folder = Path.Combine(Path.GetTempPath(), "XYArtWorkbench-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                string spec = files[0] = Path.Combine(folder, "params.json");
                string reply = files[1] = Path.Combine(folder, "reply.json");
                if (!wb) File.WriteAllText(spec, schema, Utf8);
                var args = new StringBuilder("exec");
                if (!wb && !string.IsNullOrEmpty(modelOverride))
                    args.Append(" -m ").Append(modelOverride);
                for (int i = 0; !wb && i < images.Length; i++)
                {
                    if (cancelled) throw new OperationCanceledException();
                    var fileName = "sheet" + (i + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture) + ".png";
                    files[i + 2] = Path.Combine(folder, fileName);
                    File.WriteAllBytes(files[i + 2], images[i]);
                    args.Append(" --image ").Append(fileName);
                }
                int timeout = TimeoutSeconds + 15 * images.Length;
                if (wb)
                {
                    files[0] = Path.Combine(folder, "settings.json");
                    File.WriteAllText(files[0], AiEndpoint.SafeSettings, Utf8);
                }
                string stdin = wb ? WorkBuddyWire.Input(prompt, schema, images) : prompt + "\n";
                string wbArgs = string.IsNullOrEmpty(modelOverride)
                    ? AiEndpoint.WorkBuddyArgs
                    : AiEndpoint.WorkBuddyArgs + " --model " + modelOverride;
                var info = endpoint.Launch(folder, wb ? wbArgs : args.Append(CodexArgs).ToString());
                using (var p = new Process { StartInfo = info })
                {
                    lock (sync)
                    {
                        if (cancelled) throw new OperationCanceledException();
                        if (!p.Start()) throw new InvalidOperationException(name + " 未启动，请检查连接设置。");
                        active = p;
                    }
                    try
                    {
                        var stdout = p.StandardOutput.ReadToEndAsync();
                        var stderr = p.StandardError.ReadToEndAsync();
                        var bytes = Utf8.GetBytes(stdin);
                        var writer = Task.Run(() =>
                        {
                            using (var input = p.StandardInput.BaseStream)
                                input.Write(bytes, 0, bytes.Length);
                        });
                        writer.ContinueWith(t => { var _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                        if (!p.WaitForExit(timeout * 1000))
                        {
                            Stop(p);
                            throw new TimeoutException(name + " 等待超过 " + timeout + " 秒，请检查网络后重试。");
                        }
                        if (cancelled) throw new OperationCanceledException();
                        if (!Task.WaitAll(new Task[] { stdout, stderr }, 4000))
                            throw new InvalidOperationException(name + " 回复读取超时，请重试。");
                        if (p.ExitCode != 0 || (!wb && !File.Exists(reply)))
                            throw new InvalidOperationException(Describe(name, stderr.Result + (wb ? stdout.Result : ""), p.ExitCode));
                        if (wb) return WorkBuddyWire.Parse(stdout.Result);
                        if (new FileInfo(reply).Length > 131072) throw new InvalidOperationException("参数回复过长，请分批处理。");
                        var json = File.ReadAllText(reply, Utf8).Trim();
                        if (json.Length < 2) throw new InvalidOperationException("没有收到可用的参数，请重试。");
                        return ArtJson.ExtractJsonObject(json);
                    }
                    finally
                    {
                        lock (sync) { Stop(p); active = null; }
                        p.WaitForExit(2000);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (TimeoutException) { throw; }
            catch (InvalidOperationException) { throw; }
            catch (Exception)
            {
                if (cancelled) throw new OperationCanceledException();
                throw new InvalidOperationException("无法准备或完成 " + name + " 请求，请检查程序和临时目录权限。");
            }
            finally
            {
                if (folder != null) Cleanup(folder, files);
            }
        }

        static void Cleanup(string folder, string[] files)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                foreach (var file in files)
                {
                    if (file == null) continue;
                    try { File.Delete(file); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                try { Directory.Delete(folder, false); return; }
                catch (DirectoryNotFoundException) { return; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                Thread.Sleep(50 * (attempt + 1));
            }
        }

        static string Describe(string name, string message, int code)
        {
            var s = (message ?? "").ToLowerInvariant();
            if (s.Contains("未登录") || s.Contains("login required") || s.Contains("authentication required") || s.Contains("401") || s.Contains("log in") || s.Contains("not logged") || s.Contains("unauthorized") || s.Contains("sign in"))
                return name.StartsWith("WorkBuddy", StringComparison.OrdinalIgnoreCase)
                    ? "WorkBuddy CLI 令牌已失效（401）。请在「AI 设置 → WorkBuddy → 登录/切换账号」弹出的终端里输入 /login 回车重新授权，或改用 Codex CLI / HTTP API。"
                    : name + " 需要登录，请在 AI 设置中重新登录。";
            if (s.Contains("usage limit") || s.Contains("quota") || s.Contains("429"))
                return name + " 额度或频率受限，请稍后重试。";
            if (s.Contains("unexpected argument") || s.Contains("unknown feature") || s.Contains("unrecognized"))
                return "本机 " + name + " CLI 版本与参数不兼容，请更新或改用 HTTP API。";
            if (s.Contains("image") || s.Contains("png"))
                return name + " 未能处理缩略图，请检查模型的视觉支持。";
            return name + " 未返回结构化参数（退出码 " + code + "）。请检查网络、登录或切换到 HTTP API。";
        }

        static void Stop(Process p)
        {
            try { if (p != null && !p.HasExited) p.Kill(); }
            catch { }
        }

        public void Dispose()
        {
            lock (sync) { cancelled = true; cts.Cancel(); Stop(active); }
            Result.ContinueWith(t => { var _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        }
    }
}
