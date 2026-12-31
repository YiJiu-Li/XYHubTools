using UnityEditor.UIElements;
using UnityEngine.UIElements;
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.ArtWorkbench
{
    public sealed partial class ArtWorkbenchPanel
    {
        bool _showApiKey;

        static string NameOf(AiService id)
        {
            switch (id)
            {
                case AiService.Codex: return "Codex CLI";
                case AiService.WorkBuddy: return "WorkBuddy AI";
                default: return "OpenAI 兼容 HTTP";
            }
        }

        static string ShortProviderName(AiService id)
        {
            switch (id)
            {
                case AiService.Codex: return "Codex";
                case AiService.WorkBuddy: return "WorkBuddy";
                default: return "HTTP API";
            }
        }

        static string PathKey(AiService id) => id == AiService.Codex ? CodexPrefKey : BuddyPrefKey;

        SignIn Status(AiService id)
        {
            var probe = _probes != null && (int)id < _probes.Length ? _probes[(int)id] : null;
            if(probe==null) return _localEndpoints[(int)id]!=null ? SignIn.Unknown : id==AiService.OpenAiCompat ? SignIn.SignedOut : SignIn.Missing;
            return !probe.Done.IsCompleted ? SignIn.Checking : probe.state;
        }

        static string StateLabel(SignIn state)
        {
            switch (state)
            {
                case SignIn.Checking: return "检测中";
                case SignIn.Missing: return "未安装";
                case SignIn.Broken: return "异常";
                case SignIn.SignedOut: return "未登录/未配";
                case SignIn.Ready: return "就绪";
                default: return "待验证";
            }
        }

        void DetectConnections()
        {
            if (Busy) return;
            StopConnections();
            _lastProbe = EditorApplication.timeSinceStartup;
            _probes = new[]
            {
                new AiProbe(AiService.Codex, EditorPrefs.GetString(CodexPrefKey, "")),
                new AiProbe(AiService.WorkBuddy, EditorPrefs.GetString(BuddyPrefKey, "")),
                new AiProbe(AiService.OpenAiCompat, null, _httpConfig)
            };
            _checking = true;
            _repaint();
        }

        void StopConnections()
        {
            if (_probes != null) foreach (var p in _probes) p.Dispose();
            _probes = null;
            _checking = false;
        }

        void TickConnections()
        {
            if (_checking && _probes != null && _probes[0].Done.IsCompleted && _probes[1].Done.IsCompleted && _probes[2].Done.IsCompleted)
            {
                _checking = false;
                RequestBuild();
                if (Status(_provider) == SignIn.Ready) _waitingLogin = false;
                _repaint();
            }
            if (_waitingLogin && !Busy && !_checking && EditorApplication.timeSinceStartup - _lastProbe > 12)
            {
                _waitingLogin = false;
                DetectConnections();
            }
        }

        void ChooseProvider(AiService id)
        {
            if (Busy) return;
            _provider = id;
            EditorPrefs.SetInt(ChoicePrefKey, (int)id);
            _waitingLogin = false;
            var st = Status(id);
            if (st == SignIn.Missing || st == SignIn.SignedOut || st == SignIn.Broken) _showSettings = true;
            Say("已切换至 " + NameOf(id) + "。");
            RequestBuild();
        }

        AiEndpoint RequireProvider()
        {
            if (_provider == AiService.OpenAiCompat)
            {
                var ep = AiEndpoint.ForHttp(_httpConfig);
                if (ep == null)
                {
                    _showSettings = true;
                    throw new InvalidOperationException("HTTP API 尚未配置 Base URL、模型名或 API Key，请在右侧 AI 设置中完成配置。");
                }
                return ep;
            }
            var state = Status(_provider);
            if (state == SignIn.Checking) throw new InvalidOperationException("正在检测 " + NameOf(_provider) + "，请稍候。");
            if (state == SignIn.SignedOut || state == SignIn.Missing || state == SignIn.Broken)
            {
                _showSettings = true;
                throw new InvalidOperationException($"{NameOf(_provider)} · {StateLabel(state)}，请在 AI 设置中处理或切换到 HTTP API。");
            }
            var endpoint = _probes?[(int)_provider]?.endpoint ?? _localEndpoints[(int)_provider];
            if (endpoint == null || !File.Exists(endpoint.Location) || !File.Exists(endpoint.program))
                throw new InvalidOperationException("找不到 " + NameOf(_provider) + " 程序，请重新检测。");
            return endpoint;
        }

        void MarkProvider(SignIn state)
        {
            var probe = _probes != null && (int)_provider < _probes.Length ? _probes[(int)_provider] : null;
            if (probe != null && probe.Done.IsCompleted) probe.state = state;
        }

        static readonly string[] CodexModelPresets = { "", "gpt-5.4", "gpt-5.3-codex", "gpt-5.2-codex", "gpt-5.1-codex-mini", "o3" };
        static readonly string[] CodexModelLabels = { "跟随 CLI 默认", "gpt-5.4", "gpt-5.3-codex", "gpt-5.2-codex", "gpt-5.1-codex-mini", "o3" };
        static readonly string[] WorkBuddyFallbackIds = { "", "hy4std", "hy4flash-free", "hy4flash", "deepseek-v4-pro", "deepseek-v4.1-flash", "glm-5.4", "glm-5.3", "minimax-m4", "kimi-k3.1-pro" };
        static readonly string[] WorkBuddyFallbackLabels = { "跟随 CLI 默认", "Hy4 (hy4std)", "Hy4 flash 免费 (hy4flash-free)", "Hy4 flash (hy4flash)", "DeepSeek-V4-Pro (deepseek-v4-pro)", "DeepSeek-V4.1-Flash (deepseek-v4.1-flash)", "GLM-5.4 (glm-5.4)", "GLM-5.3 (glm-5.3)", "MiniMax-M4 (minimax-m4)", "Kimi-K3.1-Pro (kimi-k3.1-pro)" };

        string ActiveModelId(AiService id)
        {
            switch (id)
            {
                case AiService.Codex: return (_codexModel ?? "").Trim();
                case AiService.WorkBuddy: return (_workBuddyModel ?? "").Trim();
                default: return (_httpConfig?.model ?? "").Trim();
            }
        }

        string ActiveModelDisplay(AiService id)
        {
            string m = ActiveModelId(id);
            if (!string.IsNullOrEmpty(m)) return m;
            var probe = _probes != null && (int)id < _probes.Length ? _probes[(int)id] : null;
            if (probe != null && !string.IsNullOrEmpty(probe.defaultModel)) return "默认:" + probe.defaultModel;
            return "默认模型";
        }

        void SetCliModel(AiService id, string model)
        {
            string clean = (model ?? "").Trim();
            if (id == AiService.Codex)
            {
                _codexModel = clean;
                EditorPrefs.SetString(CodexModelPrefKey, clean);
            }
            else if (id == AiService.WorkBuddy)
            {
                _workBuddyModel = clean;
                EditorPrefs.SetString(BuddyModelPrefKey, clean);
            }
        }

        void SignInCli(AiEndpoint endpoint)
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XYArtWorkbench", "SignIn");
            Directory.CreateDirectory(dir);
            using (var process = System.Diagnostics.Process.Start(endpoint.Launch(dir, endpoint.Tencent ? "" : "login", true)))
                if (process == null) throw new InvalidOperationException("无法打开 CLI 登录窗口。");
            _waitingLogin = true;
            Say(endpoint.Tencent
                ? "已打开 WorkBuddy CLI 窗口：请在终端中输入 /login 回车完成重新授权（桌面端与 CLI 登录态独立），完成后点「检测全部通道」。"
                : $"请在弹出的 {endpoint.Name} 窗口中完成登录，完成后回到工作台自动检测。");
        }

        readonly AiEndpoint[] _localEndpoints = new AiEndpoint[3];
        void ReadLocalEndpoints()
        {
            // Opening the workbench must not start a CLI, contact a network endpoint, or create a probe folder.
            foreach (var id in new[]{AiService.Codex,AiService.WorkBuddy})
                try{_localEndpoints[(int)id]=AiEndpoint.Locate(id,EditorPrefs.GetString(PathKey(id),""));}catch{_localEndpoints[(int)id]=null;}
            _localEndpoints[(int)AiService.OpenAiCompat]=AiEndpoint.ForHttp(_httpConfig);
        }
        void BuildSettings(VisualElement host)
        {
            var c=Card(host,"AI 服务通道");Note(c,"打开时只检查本地配置与程序位置。主动检测会验证 CLI 登录状态和 HTTP 连接，密钥仅保存在本机。");
            Btn(c,_checking?"正在检测三个通道…":"检测全部通道",DetectConnections,true,!_checking&&!Busy);
            c=Card(host,"OpenAI 兼容 HTTP");Add(c,XYUIToolkit.StatusBadge(StateLabel(Status(AiService.OpenAiCompat))));
            var presets=new[]{"选择预设","DeepSeek","Ollama (本机)","OpenAI","Gemini (OpenAI 兼容)","通义千问 (DashScope)"};
            Choice(c,"填入预设",presets,0,i=>{if(i<=0)return;OpenAiCompatConfig.ApplyPreset(_httpConfig,presets[i]);_httpConfig.Save();ReadLocalEndpoints();Say("已套用预设："+presets[i]);RequestBuild();});
            Text(c,"Base URL",_httpConfig.baseUrl,v=>_httpConfig.baseUrl=v);Text(c,"模型名称",_httpConfig.model,v=>_httpConfig.model=v);
            var key=Text(c,"API Key",_httpConfig.apiKey,v=>_httpConfig.apiKey=v);key.isPasswordField=!_showApiKey;
            Toggle(c,"显示密钥",_showApiKey,v=>{_showApiKey=v;key.isPasswordField=!v;});
            Toggle(c,"支持看图",_httpConfig.supportsVision,v=>_httpConfig.supportsVision=v);
            Slide(c,"随机度",_httpConfig.temperature,0,1,v=>_httpConfig.temperature=v);
            var r=Row(c);Btn(r,"设为当前通道",()=>ChooseProvider(AiService.OpenAiCompat),_provider==AiService.OpenAiCompat,!Busy);
            Btn(r,"保存并测试",()=>{_httpConfig.Save();ReadLocalEndpoints();ChooseProvider(AiService.OpenAiCompat);DetectConnections();},enabled:!Busy&&!_checking);
            Btn(r,"清空 Key",()=>{_httpConfig.apiKey="";_httpConfig.Save();ReadLocalEndpoints();StopConnections();},enabled:!Busy);
            foreach(var id in new[]{AiService.Codex,AiService.WorkBuddy}){
                var sol=Status(id);var probe=sol==SignIn.Checking?null:_probes?[(int)id];var ep=probe?.endpoint??_localEndpoints[(int)id];
                c=Card(host,NameOf(id));Add(c,XYUIToolkit.StatusBadge(StateLabel(sol)+" "+probe?.version));
                Note(c,ep?.Location??"尚未找到可执行文件，可手动指定路径。");
                if(id==AiService.WorkBuddy)
                    Note(c,"提示：WorkBuddy 桌面端与 codebuddy CLI 登录态独立。若遇 401 提示重新登录，点下方「登录/切换账号」并在终端输入 /login 回车授权。");
                // 指定模型下拉 + 手动模型 ID 输入
                var modelIds = new System.Collections.Generic.List<string>();
                var modelLabels = new System.Collections.Generic.List<string>();
                if (id == AiService.WorkBuddy && probe != null && probe.modelIds != null && probe.modelIds.Count > 0)
                {
                    modelIds.Add("");
                    modelLabels.Add(string.IsNullOrEmpty(probe.defaultModel) ? "跟随 CLI 默认" : $"跟随 CLI 默认 ({probe.defaultModel})");
                    modelIds.AddRange(probe.modelIds);
                    modelLabels.AddRange(probe.modelLabels);
                }
                else
                {
                    modelIds.AddRange(id == AiService.WorkBuddy ? WorkBuddyFallbackIds : CodexModelPresets);
                    modelLabels.AddRange(id == AiService.WorkBuddy ? WorkBuddyFallbackLabels : CodexModelLabels);
                }
                string currentVal = ActiveModelId(id);
                int selIdx = modelIds.FindIndex(x => string.Equals(x, currentVal, StringComparison.OrdinalIgnoreCase));
                if (selIdx < 0) { modelIds.Add(currentVal); modelLabels.Add("自定义: " + currentVal); selIdx = modelIds.Count - 1; }
                var captureId = id;
                Choice(c, "常用模型", modelLabels.ToArray(), selIdx, idx =>
                {
                    if (idx < 0 || idx >= modelIds.Count) return;
                    SetCliModel(captureId, modelIds[idx]);
                    Say($"{NameOf(captureId)} 模型已设为：{(string.IsNullOrEmpty(modelIds[idx]) ? "跟随 CLI 默认" : modelIds[idx])}");
                    RequestBuild();
                });
                Text(c, "指定模型 ID", currentVal, v => SetCliModel(captureId, v));
                r=Row(c);
                Btn(r,"切换使用",()=>ChooseProvider(id),id==_provider,!Busy);
                if(ep!=null)Btn(r,sol==SignIn.Ready?"切换账号":"/login 登录",()=>SignInCli(ep),enabled:!Busy);
                Btn(r,"指定路径",()=>{var path=EditorUtility.OpenFilePanelWithFilters("选择 "+NameOf(id),"",new[]{"CLI","exe,cmd"});
                    if(string.IsNullOrEmpty(path))return;if(AiEndpoint.Locate(id,path)==null){Say("请选择官方 CLI 可执行文件。",true);return;}
                    EditorPrefs.SetString(PathKey(id),path);StopConnections();ReadLocalEndpoints();},enabled:!Busy);
                Btn(r,"重置",()=>{EditorPrefs.DeleteKey(PathKey(id));SetCliModel(captureId,"");StopConnections();ReadLocalEndpoints();},enabled:!Busy);
            }
            Btn(host,"返回创作工作台",()=>_showSettings=false);
        }
        void BuildHistory(VisualElement host)
        {
            var c=Card(host,$"多轮创作记录 ({_chatHistory.Entries.Count})");var r=Row(c);
            Btn(r,"返回",()=>_showHistory=false);Btn(r,"清空",()=>_chatHistory.Clear(),enabled:_chatHistory.Entries.Count>0);
            if(_chatHistory.Entries.Count==0)Note(c,"尚无创作记录。后续请求会带上同域最近记录。");
            for(int i=_chatHistory.Entries.Count-1;i>=0;i--){var e=_chatHistory.Entries[i];var entry=Card(host,e.domain+" · "+e.provider);
                Add(entry,XYUIToolkit.StatusBadge(e.timestamp,e.ok?"success":"error"));Note(entry,"需求："+e.prompt);Note(entry,string.IsNullOrEmpty(e.diff)?e.summary:e.diff);}
        }

    }
}
