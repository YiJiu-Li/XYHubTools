using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor.Agent
{
    [XYTool(order: 0, tags: new[] { "智能体", "Agent", "Codex", "AI", "点位", "Rokid", "诊断", "批量验证" })]
    public sealed class XYUnityAgentTool : IXYUIToolkitTool
    {
        public string ToolName => "XY Unity 智能体";
        public string Category => "AI";
        public string Description => "查看智能体安装状态；日常直接在 Codex 描述 Unity 需求即可。";
        public string DocumentPath => Path.Combine(XYUnityAgentService.SourceRoot, "README.md");
        public Texture2D Icon => EditorGUIUtility.FindTexture("d_UnityEditor.ConsoleWindow");

        private AgentManifest _manifest;
        private string[] _titles;
        private int _workflow;
        private bool _analysisOnly = true;
        private string _task = "";
        private string _module = "";
        private string _prompt = "";
        private string _status = "";
        private string _notice = "";
        private bool _noticeIsError;
        private bool _showPrompt;
        private bool _showAdvanced;
        private string StateKey => "XYUnityAgent:" + XYUnityAgentService.ProjectRoot + ":";

        public void OnEnable()
        {
            _task = SessionState.GetString(StateKey + "task", "");
            _module = SessionState.GetString(StateKey + "module", "");
            _analysisOnly = SessionState.GetBool(StateKey + "analysisOnly", true);
            _workflow = SessionState.GetInt(StateKey + "workflow", 0);
            RunAction(() => {
                _manifest = XYUnityAgentService.LoadManifest();
                _titles = _manifest.workflows?.Select(w => w.title).ToArray();
                if (_titles == null || _titles.Length == 0) { _manifest = null; throw new InvalidDataException("未找到可用的智能体工作流。"); }
                _workflow = Mathf.Clamp(_workflow, 0, _titles.Length - 1);
                _status = XYUnityAgentService.InstallationStatus();
                return "";
            });
        }

        public void OnDisable() => SaveTask();

        private void SaveTask()
        {
            SessionState.SetString(StateKey + "task", _task);
            SessionState.SetString(StateKey + "module", _module);
            SessionState.SetBool(StateKey + "analysisOnly", _analysisOnly);
            SessionState.SetInt(StateKey + "workflow", _workflow);
        }

        private void RunAction(Func<string> action)
        {
            try { _notice = action(); _noticeIsError = false; }
            catch (Exception ex) { _notice = ex.Message; _noticeIsError = true; }
        }

        public void OnGUI(Rect rect) { } // Compatibility contract only; the host mounts CreateGUI.

        public VisualElement CreateGUI()
        {
            var root = XYUIToolkit.CreateRoot();
            var scroll = new ScrollView();
            root.Add(scroll);
            void Build()
            {
                scroll.Clear();
                var intro = XYUIToolkit.Card("直接在 Codex 里说你要做什么");
                intro.Add(XYUIToolkit.Text("安装 Skill 并连接 XY MCP 后，在当前工程的 Codex 聊天里描述需求即可。无需在这里选择任务或复制指令。"));
                intro.Add(XYUIToolkit.Text("例如：检查 1001 点位第二次进入后按钮不响应的原因，先别改代码。", "xy-description"));
                scroll.Add(intro);
                if (_manifest == null)
                {
                    intro.Add(XYUIToolkit.HelpBox(_notice, HelpBoxMessageType.Error));
                    intro.Add(XYUIToolkit.PrimaryButton("重新读取智能体资源", () => { OnEnable(); Build(); }));
                    return;
                }
                var install = XYUIToolkit.Card("工程智能体");
                install.Add(XYUIToolkit.StatusBadge("内置版本 " + _manifest.version));
                install.Add(XYUIToolkit.Text("当前工程：" + XYUnityAgentService.ProjectRoot));
                var state = XYUIToolkit.Text("");
                install.Add(state);
                var actions = XYUIToolkit.Row();
                actions.style.flexWrap = Wrap.Wrap;
                var note = XYUIToolkit.HelpBox("");
                void UpdateStatus()
                {
                    state.text = "Skill 状态：" + _status;
                    note.text = _notice ?? "";
                    note.messageType = _noticeIsError ? HelpBoxMessageType.Error : HelpBoxMessageType.Info;
                    note.style.display = string.IsNullOrEmpty(_notice) ? DisplayStyle.None : DisplayStyle.Flex;
                }
                actions.Add(XYUIToolkit.PrimaryButton("安装 / 更新当前工程智能体技能包", () =>
                {
                    RunAction(() => {
                        string message = XYUnityAgentService.InstallToProject();
                        _status = XYUnityAgentService.InstallationStatus();
                        return message + "\n接下来直接在 Codex 描述需求即可。若未发现 Skill，重新打开聊天或显式使用 $xy-unity-agent。";
                    });
                    UpdateStatus();
                }));
                actions.Add(XYUIToolkit.SecondaryButton("检查状态", () => { RunAction(() => _status = XYUnityAgentService.InstallationStatus()); UpdateStatus(); }));
                install.Add(actions);
                scroll.Add(install);
                var advanced = new Foldout { text = "高级选项：手动生成交接任务（可选）", value = _showAdvanced };
                advanced.RegisterValueChangedCallback(e => { if (e.target == advanced) _showAdvanced = e.newValue; });
                var card = XYUIToolkit.Card();
                card.Add(advanced);
                scroll.Add(card);
                advanced.Add(XYUIToolkit.Text("仅在需要把当前选择固定成上下文快照，或交给另一个聊天时使用。", "xy-description"));
                var flow = new DropdownField("任务类型", new List<string>(_titles), _workflow);
                var guide = XYUIToolkit.Text(_manifest.workflows[_workflow].guidance);
                var mode = new DropdownField("执行范围", new List<string> { "仅分析", "修改并验证" }, _analysisOnly ? 0 : 1);
                var module = new TextField("模块 / 点位提示") { value = _module };
                var task = new TextField("本次任务") { multiline = true, value = _task };
                task.AddToClassList("xy-multiline");
                task.style.minHeight = 92;
                task.style.whiteSpace = WhiteSpace.Normal;
                var example = XYUIToolkit.Text("示例：" + _manifest.workflows[_workflow].example, "xy-description");
                foreach (var field in new VisualElement[] { flow, guide, mode, module, task, example }) advanced.Add(field);
                foreach (var field in new VisualElement[] { flow, mode, module, task }) field.AddToClassList("xy-input");
                var buttons = XYUIToolkit.Row();
                buttons.style.flexWrap = Wrap.Wrap;
                advanced.Add(buttons);
                var preview = new Foldout { text = "生成的任务指令", value = _showPrompt };
                preview.RegisterValueChangedCallback(e => { if (e.target == preview) _showPrompt = e.newValue; });
                var output = new TextField { multiline = true, isReadOnly = true, value = _prompt };
                output.AddToClassList("xy-multiline");
                output.style.whiteSpace = WhiteSpace.Normal;
                preview.Add(output);
                advanced.Add(preview);
                void Generate(bool copy)
                {
                    RunAction(() => {
                        _prompt = XYUnityAgentService.BuildPrompt(_manifest.workflows[_workflow].id, _analysisOnly, _task, _module);
                        if (copy) EditorGUIUtility.systemCopyBuffer = _prompt;
                        preview.value = true;
                        output.SetValueWithoutNotify(_prompt);
                        return copy ? "已复制。粘贴到当前工程的 Codex 聊天即可。" : "已生成；场景和选择发生变化后，请刷新上下文。";
                    });
                    UpdateStatus();
                }
                buttons.Add(XYUIToolkit.PrimaryButton("生成 / 刷新上下文", () => Generate(false)));
                buttons.Add(XYUIToolkit.SecondaryButton("复制任务到 Codex", () => Generate(true)));
                void Invalidate()
                {
                    SaveTask();
                    _prompt = "";
                    output.SetValueWithoutNotify("");
                    buttons.SetEnabled(!string.IsNullOrWhiteSpace(_task));
                }
                flow.RegisterValueChangedCallback(e => {
                    _workflow = flow.index; guide.text = _manifest.workflows[_workflow].guidance;
                    example.text = "示例：" + _manifest.workflows[_workflow].example; Invalidate();
                });
                mode.RegisterValueChangedCallback(e => { _analysisOnly = mode.index == 0; Invalidate(); });
                module.RegisterValueChangedCallback(e => { _module = e.newValue; Invalidate(); });
                task.RegisterValueChangedCallback(e => { _task = e.newValue; Invalidate(); });
                buttons.SetEnabled(!string.IsNullOrWhiteSpace(_task));
                scroll.Add(note);
                UpdateStatus();
            }
            Build();
            return root;
        }
    }
}
