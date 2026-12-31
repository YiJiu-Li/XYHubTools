using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Framework.XYEditor.ArtWorkbench
{
    internal sealed class AiProbe : IDisposable
    {
        public AiEndpoint endpoint;
        public SignIn state;
        public bool desktop;
        public string version;
        public string defaultModel;
        public List<string> modelIds = new List<string>();
        public List<string> modelLabels = new List<string>();
        public readonly Task Done;
        readonly CancellationTokenSource cancel = new CancellationTokenSource();
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        const string Hello = "{\"type\":\"control_request\",\"request_id\":\"studio-init\",\"request\":{\"subtype\":\"initialize\",\"hooks\":{},\"capabilities\":{},\"hasPrompt\":true}}\n";

        public AiProbe(AiService service, string manual, OpenAiCompatConfig httpCfg = null)
        {
            state = SignIn.Checking;
            Done = Task.Run(() => Probe(service, manual, httpCfg));
        }

        void Probe(AiService service, string manual, OpenAiCompatConfig httpCfg)
        {
            if (service == AiService.OpenAiCompat)
            {
                endpoint = AiEndpoint.ForHttp(httpCfg);
                if (endpoint == null)
                {
                    state = SignIn.SignedOut;
                    return;
                }
                version = httpCfg.model;
                state = OpenAiCompatWire.Probe(httpCfg, cancel.Token);
                return;
            }

            string path = null;
            try
            {
                if (service == AiService.WorkBuddy) desktop = AiEndpoint.DesktopInstalled();
                endpoint = AiEndpoint.Locate(service, manual);
                if (endpoint == null) { state = string.IsNullOrEmpty(manual) ? SignIn.Missing : SignIn.Broken; return; }
                path = Path.Combine(Path.GetTempPath(), "XYArtProbe-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(path);
                var cli = Run(path, "--version", null, out var code);
                if (code != 0) { state = SignIn.Broken; return; }
                var match = System.Text.RegularExpressions.Regex.Match(cli, @"\b\d+\.\d+\.\d+");
                version = match.Success ? match.Value : "";
                if (endpoint.Tencent)
                {
                    File.WriteAllText(Path.Combine(path, "settings.json"), AiEndpoint.SafeSettings, Utf8);
                    string response = Run(path, AiEndpoint.WorkBuddyArgs, Hello, out code);
                    state = code == 0 ? WorkBuddyWire.InspectInit(response, out defaultModel, out modelIds, out modelLabels) : SignIn.Unknown;
                }
                else
                {
                    string text = Run(path, "login status", null, out code);
                    if (code == 0 && text.IndexOf("logged in", StringComparison.OrdinalIgnoreCase) >= 0)
                        state = SignIn.Ready;
                    else state = text.IndexOf("not logged", StringComparison.OrdinalIgnoreCase) >= 0 ? SignIn.SignedOut : SignIn.Unknown;
                }
            }
            catch (Exception) { state = endpoint == null ? SignIn.Broken : SignIn.Unknown; }
            finally
            {
                if (path != null)
                {
                    try { File.Delete(Path.Combine(path, "settings.json")); Directory.Delete(path, false); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        string Run(string folder, string args, string stdin, out int code)
        {
            var token = cancel.Token;
            token.ThrowIfCancellationRequested();
            using (var p = new Process { StartInfo = endpoint.Launch(folder, args) })
            {
                if (!p.Start()) throw new IOException();
                void Stop() { try { if (!p.HasExited) p.Kill(); } catch { } }
                using (token.Register(Stop))
                try
                {
                    var output = p.StandardOutput.ReadToEndAsync();
                    var error = p.StandardError.ReadToEndAsync();
                    using (var writer = p.StandardInput.BaseStream)
                    {
                        if (stdin != null) { var bytes = Utf8.GetBytes(stdin); writer.Write(bytes, 0, bytes.Length); }
                    }
                    if (!p.WaitForExit(20000) || !Task.WaitAll(new Task[] { output, error }, 2000)) throw new TimeoutException();
                    code = p.ExitCode;
                    return endpoint.Tencent ? output.Result : output.Result + "\n" + error.Result;
                }
                finally { Stop(); }
            }
        }

        public void Dispose() { cancel.Cancel(); }
    }
}
