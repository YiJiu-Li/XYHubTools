using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;

namespace Framework.XYEditor.ArtWorkbench
{
    public enum AiService { Codex, WorkBuddy, OpenAiCompat }
    public enum SignIn { Checking, Missing, Broken, Unknown, SignedOut, Ready }

    [Serializable]
    public sealed class OpenAiCompatConfig
    {
        public string baseUrl = "https://api.deepseek.com/v1";
        public string model = "deepseek-chat";
        public string apiKey = "";
        public float temperature = 0.2f;
        public bool supportsVision = false;

        const string PrefPrefix = "XYArtWorkbench.OpenAiCompat.";

        public static OpenAiCompatConfig Load()
        {
            return new OpenAiCompatConfig
            {
                baseUrl = EditorPrefs.GetString(PrefPrefix + "BaseUrl", "https://api.deepseek.com/v1"),
                model = EditorPrefs.GetString(PrefPrefix + "Model", "deepseek-chat"),
                apiKey = EditorPrefs.GetString(PrefPrefix + "ApiKey", ""),
                temperature = EditorPrefs.GetFloat(PrefPrefix + "Temp", 0.2f),
                supportsVision = EditorPrefs.GetBool(PrefPrefix + "Vision", false)
            };
        }

        public void Save()
        {
            EditorPrefs.SetString(PrefPrefix + "BaseUrl", (baseUrl ?? "").Trim());
            EditorPrefs.SetString(PrefPrefix + "Model", (model ?? "").Trim());
            EditorPrefs.SetString(PrefPrefix + "ApiKey", (apiKey ?? "").Trim());
            EditorPrefs.SetFloat(PrefPrefix + "Temp", temperature);
            EditorPrefs.SetBool(PrefPrefix + "Vision", supportsVision);
        }

        public OpenAiCompatConfig Clone() => (OpenAiCompatConfig)MemberwiseClone();

        public bool IsLocalhost()
        {
            string u = (baseUrl ?? "").Trim().ToLowerInvariant();
            return u.StartsWith("http://localhost") || u.StartsWith("http://127.0.0.1") || u.StartsWith("http://[::1]");
        }

        public bool IsConfigured =>
            !string.IsNullOrWhiteSpace(baseUrl)
            && !string.IsNullOrWhiteSpace(model)
            && (IsLocalhost() || !string.IsNullOrWhiteSpace(apiKey));

        public string ChatCompletionsUrl
        {
            get
            {
                string u = (baseUrl ?? "").Trim().TrimEnd('/');
                if (u.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return u;
                return u + "/chat/completions";
            }
        }

        public string ModelsUrl
        {
            get
            {
                string u = (baseUrl ?? "").Trim().TrimEnd('/');
                if (u.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                    u = u.Substring(0, u.Length - "/chat/completions".Length);
                return u + "/models";
            }
        }

        public static void ApplyPreset(OpenAiCompatConfig cfg, string preset)
        {
            switch (preset)
            {
                case "DeepSeek":
                    cfg.baseUrl = "https://api.deepseek.com/v1";
                    cfg.model = "deepseek-chat";
                    cfg.supportsVision = false;
                    break;
                case "Ollama (本机)":
                    cfg.baseUrl = "http://127.0.0.1:11434/v1";
                    cfg.model = "qwen2.5:14b";
                    cfg.apiKey = "ollama";
                    cfg.supportsVision = false;
                    break;
                case "OpenAI":
                    cfg.baseUrl = "https://api.openai.com/v1";
                    cfg.model = "gpt-4o-mini";
                    cfg.supportsVision = true;
                    break;
                case "Gemini (OpenAI 兼容)":
                    cfg.baseUrl = "https://generativelanguage.googleapis.com/v1beta/openai";
                    cfg.model = "gemini-2.5-flash";
                    cfg.supportsVision = true;
                    break;
                case "通义千问 (DashScope)":
                    cfg.baseUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1";
                    cfg.model = "qwen-vl-max";
                    cfg.supportsVision = true;
                    break;
            }
        }
    }

    internal sealed class AiEndpoint
    {
        internal const string WorkBuddyArgs = "-p --input-format stream-json --output-format stream-json --verbose --tools \"\" --strict-mcp-config --no-session-persistence --setting-sources project --permission-mode dontAsk --settings settings.json --disallowedTools Agent,Read,Write,Edit,Bash,PowerShell,Glob,Grep,EnterPlanMode,ExitPlanMode,TaskCreate,TaskGet,TaskUpdate,TaskList,WebFetch,WebSearch,TaskStop,TaskOutput,Skill,SkillManage,Component,Mods,AskUserQuestion,AskUserForStructuredInput,StructuredOutput,Compact,ToolSearch,DeferExecuteTool,SendMessage,SendUserMessage,TeamCreate,TeamDelete,NotebookEdit,LSP,ImageGen,LibraryUpload,ViewImage,VideoGen,AudioTranscribe,EnterWorktree,LeaveWorktree,CronCreate,CronDelete,CronList,WeChatReply,WeComReply,WeComChannel,PushNotification,ReportFindings,ComputerUse,ListMcpResources,ReadMcpResource,WaitForMcpServers,Workflow,Monitor,REPL,A2AGetAgentCard,A2ASendMessage,A2AGetTask,A2ACancelTask,MessageColleague,SpeakInChannel,ChannelTasks,CreateColleague,CreateChannel,ListColleagues,ManageChannel,DeleteColleague,ManageColleague";
        internal const string SafeSettings = "{\"disableAllHooks\":true,\"permissions\":{\"deny\":[\"Agent\",\"Read\",\"Write\",\"Edit\",\"Bash\",\"PowerShell\",\"Glob\",\"Grep\",\"EnterPlanMode\",\"ExitPlanMode\",\"TaskCreate\",\"TaskGet\",\"TaskUpdate\",\"TaskList\",\"WebFetch\",\"WebSearch\",\"TaskStop\",\"TaskOutput\",\"Skill\",\"SkillManage\",\"Component\",\"Mods\",\"AskUserQuestion\",\"AskUserForStructuredInput\",\"StructuredOutput\",\"Compact\",\"ToolSearch\",\"DeferExecuteTool\",\"SendMessage\",\"SendUserMessage\",\"TeamCreate\",\"TeamDelete\",\"NotebookEdit\",\"LSP\",\"ImageGen\",\"LibraryUpload\",\"ViewImage\",\"VideoGen\",\"AudioTranscribe\",\"EnterWorktree\",\"LeaveWorktree\",\"CronCreate\",\"CronDelete\",\"CronList\",\"WeChatReply\",\"WeComReply\",\"WeComChannel\",\"PushNotification\",\"ReportFindings\",\"ComputerUse\",\"ListMcpResources\",\"ReadMcpResource\",\"WaitForMcpServers\",\"Workflow\",\"Monitor\",\"REPL\",\"A2AGetAgentCard\",\"A2ASendMessage\",\"A2AGetTask\",\"A2ACancelTask\",\"MessageColleague\",\"SpeakInChannel\",\"ChannelTasks\",\"CreateColleague\",\"CreateChannel\",\"ListColleagues\",\"ManageChannel\",\"DeleteColleague\",\"ManageColleague\"]}}";

        public readonly AiService service;
        public readonly string program, entry;
        public readonly OpenAiCompatConfig httpConfig;

        public bool IsHttp => service == AiService.OpenAiCompat;
        public bool Tencent => service == AiService.WorkBuddy;
        public string Name => service == AiService.OpenAiCompat
            ? "HTTP API" + (httpConfig != null && !string.IsNullOrEmpty(httpConfig.model) ? " (" + httpConfig.model + ")" : "")
            : Tencent ? "WorkBuddy AI" : "Codex";
        public string Location => IsHttp ? (httpConfig?.ChatCompletionsUrl ?? "") : (entry ?? program);

        static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        static readonly string Programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        AiEndpoint(AiService service, string program, string entry = null, OpenAiCompatConfig httpConfig = null)
        {
            this.service = service;
            this.program = program;
            this.entry = entry;
            this.httpConfig = httpConfig;
        }

        public static AiEndpoint ForHttp(OpenAiCompatConfig cfg)
        {
            if (cfg == null || !cfg.IsConfigured) return null;
            return new AiEndpoint(AiService.OpenAiCompat, null, null, cfg.Clone());
        }

        static IEnumerable<string> SystemDirs()
        {
            var cwd = Path.GetFullPath(Environment.CurrentDirectory).TrimEnd('\\', '/');
            foreach (var part in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                var path = part.Trim().Trim('"');
                if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) || path.StartsWith(@"\\") ||
                    path.TrimEnd('\\', '/').Equals(cwd, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(path)) continue;
                yield return path;
            }
        }

        static string Package(string folder, AiService service) => Path.Combine(folder, "node_modules",
            service == AiService.WorkBuddy ? "@tencent-ai" : "@openai",
            service == AiService.WorkBuddy ? "codebuddy-code" : "codex",
            "bin", service == AiService.WorkBuddy ? "codebuddy" : "codex.js");

        static AiEndpoint Node(AiService id, string script)
        {
            if (!File.Exists(script)) return null;
            string node = new[] { Path.Combine(Programs, "nodejs", "node.exe"), Path.Combine(Local, "Programs", "nodejs", "node.exe") }
                .Concat(SystemDirs().Select(p => Path.Combine(p, "node.exe"))).FirstOrDefault(File.Exists);
            return node == null ? null : new AiEndpoint(id, node, script);
        }

        public static AiEndpoint Locate(AiService id, string manual, OpenAiCompatConfig httpCfg = null)
        {
            if (id == AiService.OpenAiCompat) return ForHttp(httpCfg);
            bool wb = id == AiService.WorkBuddy;
            string exe = wb ? "codebuddy.exe" : "codex.exe";
            if (!string.IsNullOrWhiteSpace(manual))
            {
                if (!Path.IsPathRooted(manual) || !File.Exists(manual)) return null;
                string file = Path.GetFileName(manual);
                if (file.Equals(exe, StringComparison.OrdinalIgnoreCase)) return new AiEndpoint(id, manual);
                if (file.Equals(Path.ChangeExtension(exe, "cmd"), StringComparison.OrdinalIgnoreCase))
                    return Node(id, Package(Path.GetDirectoryName(manual), id));
                return null;
            }
            if (!wb)
            {
                var bin = Path.Combine(Local, "OpenAI", "Codex", "bin");
                if (Directory.Exists(bin))
                {
                    var found = Directory.GetDirectories(bin).Select(d => Path.Combine(d, exe))
                        .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                    if (found != null) return new AiEndpoint(id, found);
                }
            }
            if (wb)
            {
                var endpoint = Node(id, Package(Path.Combine(Local, "XYArtWorkbench", "Providers", "WorkBuddy"), id))
                    ?? Node(id, Package(Path.Combine(Local, "QinStudio", "Providers", "WorkBuddy"), id));
                if (endpoint != null) return endpoint;
            }
            var dirs = new[] { Path.Combine(Profile, ".local", "bin"), Path.Combine(Profile, wb ? ".codebuddy" : ".codex", "bin"),
                Path.Combine(Roaming, "npm") }.Concat(SystemDirs()).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (string dir in dirs)
            {
                string candidate = Path.Combine(dir, exe);
                if (File.Exists(candidate)) return new AiEndpoint(id, candidate);
                var endpoint = Node(id, Package(dir, id));
                if (endpoint != null) return endpoint;
            }
            return null;
        }

        public static bool DesktopInstalled()
        {
            foreach (var folder in new[] { Path.Combine(Local, "Programs"), Programs })
                foreach (var exe in new[] { "WorkBuddyAI", "WorkBuddy" })
                    if (File.Exists(Path.Combine(folder, exe, exe + ".exe"))) return true;
            foreach (string name in new[] { "WorkBuddyAI-app", "WorkBuddyAI", "WorkBuddy" })
            {
                var running = Process.GetProcessesByName(name);
                foreach (var p in running) p.Dispose();
                if (running.Length > 0) return true;
            }
            return false;
        }

        public ProcessStartInfo Launch(string folder, string args, bool interactive = false)
        {
            var info = new ProcessStartInfo
            {
                FileName = program,
                WorkingDirectory = folder,
                Arguments = (entry == null ? "" : "\"" + entry + "\" ") + args,
                UseShellExecute = interactive,
                CreateNoWindow = !interactive,
                WindowStyle = interactive ? ProcessWindowStyle.Normal : ProcessWindowStyle.Hidden
            };
            if (!interactive)
            {
                info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
                info.StandardOutputEncoding = info.StandardErrorEncoding = Utf8;
                info.EnvironmentVariables["NO_COLOR"] = "1";
                if (Tencent)
                {
                    info.EnvironmentVariables["CODEBUDDY_CODE_DISABLE_BACKGROUND_TASKS"] = "1";
                    info.EnvironmentVariables["CODEBUDDY_DISABLE_AUTO_MEMORY"] = "1";
                    info.EnvironmentVariables["CODEBUDDY_DISABLE_PARENT_MEMORY"] = "1";
                }
            }
            return info;
        }
    }
}
