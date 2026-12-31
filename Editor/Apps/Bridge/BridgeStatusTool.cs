using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor.Bridge
{
    [XYTool(order: 100, tags: new[] { "MCP", "Bridge", "AI", "TCP", "连接" })]
    public class BridgeStatusTool : IXYUIToolkitTool
    {
        public string ToolName => "MCP Bridge";
        public string Category => "服务";
        public string Description => "AI MCP 桥接 — Unity 本机 TCP 服务 + Codex stdio 配置（Windows / macOS / Linux）";
        public string DocumentPath => null;
        public Texture2D Icon => EditorGUIUtility.FindTexture("d_NetworkAnimator Icon");

        // ── SessionState 键 ───────────────────────────────────────────────
        private const string SessionKeyResults = "XYBridge_SelfTestResults";
        private const string SessionKeyIncludeDestructive = "XYBridge_SelfTestIncludeDestructive";
        private const string SessionKeyShowTests = "XYBridge_ShowTests";
        private const string SessionKeyShowLog = "XYBridge_ShowLog";

        private readonly List<string> _statusLog = new List<string>(64);
        private bool _showLog = true;

        // 自检结果持久化到 SessionState：破坏性用例可能触发域重载，
        // 本工具实例会被 Hub 反射重建，只放实例字段的话结果会丢。
        private readonly List<BridgeSelfTest.Result> _testResults =
            new List<BridgeSelfTest.Result>();
        private bool _showTests = true;
        private string _testFilter = "all"; // all / core / assets / scene / events / shader / inspect / pipeline
        private string _testFilterStatus = "all"; // all / ok / fail
        private bool _includeDestructive;

        [Serializable]
        private class ResultStore
        {
            public List<BridgeSelfTest.Result> items = new List<BridgeSelfTest.Result>();
        }

        // ═══════════════════════════════════════════════════════════════
        //  生命周期
        // ═══════════════════════════════════════════════════════════════

        public void OnEnable()
        {
            _statusLog.Clear();
            LoadTestResults();
            _showTests = SessionState.GetBool(SessionKeyShowTests, true);
            _showLog = SessionState.GetBool(SessionKeyShowLog, true);
            _includeDestructive = SessionState.GetBool(SessionKeyIncludeDestructive, false);
        }

        public void OnDisable()
        {
            _testFold = null; _logFold = null; _progress = null; _testControls = _testRows = _logs = null;
            _commandBrowser.ReleaseView();
        }

        // ═══════════════════════════════════════════════════════════════
        //  结果持久化
        // ═══════════════════════════════════════════════════════════════

        private void LoadTestResults()
        {
            _testResults.Clear();
            try
            {
                string json = SessionState.GetString(SessionKeyResults, "");
                if (string.IsNullOrEmpty(json))
                    return;
                var store = JsonUtility.FromJson<ResultStore>(json);
                if (store != null && store.items != null)
                    _testResults.AddRange(store.items);
            }
            catch { }
        }

        private void SaveTestResults()
        {
            try
            {
                SessionState.SetString(
                    SessionKeyResults,
                    JsonUtility.ToJson(new ResultStore { items = _testResults })
                );
            }
            catch { }
        }

        private readonly PipelineCommandBrowser _commandBrowser = new PipelineCommandBrowser();
        private Foldout _testFold, _logFold;
        private VisualElement _testControls, _testRows, _logs;
        private Label _progress;

        public void OnGUI(Rect rect) { }

        public VisualElement CreateGUI()
        {
            var root = XYUIToolkit.CreateRoot();
            var page = new ScrollView();
            root.Add(page);
            page.Add(CreateStatus());
            page.Add(CreateMediaObserver());
            page.Add(_commandBrowser.CreateGUI());
            page.Add(CreateTests());
            page.Add(CreateLog());
            return root;
        }

        private static VisualElement Row()
        {
            var row = XYUIToolkit.Row();
            row.style.flexWrap = Wrap.Wrap;
            return row;
        }

        private VisualElement CreateStatus()
        {
            var card = XYUIToolkit.Card("本机 MCP 服务");
            var badges = Row();
            var state = XYUIToolkit.StatusBadge("");
            var connection = XYUIToolkit.StatusBadge("");
            badges.Add(state); badges.Add(connection); card.Add(badges);
            var endpoint = XYUIToolkit.Text("");
            var instance = XYUIToolkit.Text("");
            var script = XYUIToolkit.Text("");
            var client = XYUIToolkit.Text("");
            var check = XYUIToolkit.Text("");
            var warning = XYUIToolkit.HelpBox("", HelpBoxMessageType.Warning);
            var agent = XYUIToolkit.Text("");
            var pipeline = XYUIToolkit.Text("");
            foreach (var item in new VisualElement[] { endpoint, instance, script, client, check, warning, agent })
                card.Add(item);
            card.Add(XYUIToolkit.Text("运行版本：Editor TCP " + BridgeServer.BridgeVersion + "。通过客户端 unity_status 核对运行中的 MCP、包版本和脚本来源。"));
            var pipelineRow = Row();
            pipelineRow.Add(pipeline);
            pipelineRow.Add(XYUIToolkit.MiniButton("检查 / 重试", XY.PipelineBootstrap.PipelineInstaller.Retry));
            card.Add(pipelineRow);
            card.Add(XYUIToolkit.Text("Hub 脚本自动发现所有 Unity 实例，MCP 配置只需写一次；多开时用 unity_use_project 切换。", "xy-description"));
            var controls = Row();
            var start = XYUIToolkit.PrimaryButton("启动", () => { YZJBridge.Start(); AddLog("Bridge 已启动"); });
            var stop = XYUIToolkit.SecondaryButton("停止", () => { YZJBridge.Stop(); AddLog("Bridge 已停止"); });
            controls.Add(start); controls.Add(stop);
            controls.Add(XYUIToolkit.SecondaryButton("重启", () => { YZJBridge.Stop(); YZJBridge.Start(); AddLog("Bridge 已重启"); }));
            var values = new[] { "all", "poi", "core,scene", "shader" };
            var labels = new List<string> { "全量 (40)", "点位精简 (18)", "核心+场景", "Shader 专项" };
            var profile = new DropdownField(labels, Math.Max(0, Array.IndexOf(values, BridgeSetup.ToolProfile)));
            profile.tooltip = "MCP 工具范围";
            profile.AddToClassList("xy-input");
            profile.RegisterValueChangedCallback(e => BridgeSetup.ToolProfile = values[profile.index]);
            controls.Add(profile);
            controls.Add(XYUIToolkit.SecondaryButton("安装 / 更新 MCP", () => {
                BridgeSetup.SetupAll();
                AddLog("MCP 脚本检查：" + BridgeSetup.ScriptStatus);
                AddLog("Hub 脚本: " + BridgeSetup.StableScript);
            }));
            card.Add(controls);
            void Sync()
            {
                bool running = YZJBridge.IsServerRunning;
                state.text = running ? "本机服务运行中" : "本机服务已停止";
                state.EnableInClassList("xy-success", running);
                state.EnableInClassList("xy-warning", !running);
                connection.text = YZJBridge.IsConnected ? "请求处理中" : "空闲";
                start.SetEnabled(!running); stop.SetEnabled(running);
                endpoint.text = "监听地址：" + (string.IsNullOrEmpty(YZJBridge.Endpoint) ? "—" : YZJBridge.Endpoint);
                instance.text = "实例文件：" + (string.IsNullOrEmpty(YZJBridge.InstanceFile) ? "（未写入，MCP 将无法发现本工程）" : YZJBridge.InstanceFile);
                script.text = "Hub 脚本：" + (System.IO.File.Exists(BridgeSetup.StableScript) ? "" : "（未安装）") + BridgeSetup.StableScript;
                client.text = "最近状态查询：" + (BridgeServer.LastMcpClient ?? "尚无配套 MCP 状态查询");
                check.text = "脚本检查：" + BridgeSetup.ScriptStatus;
                warning.text = BridgeSetup.ScriptWarning ?? "";
                warning.style.display = string.IsNullOrEmpty(BridgeSetup.ScriptWarning) ? DisplayStyle.None : DisplayStyle.Flex;
                agent.text = "工程技能：" + BridgeSetup.AgentStatus;
                pipeline.text = "Pipeline：" + XY.PipelineBootstrap.PipelineInstaller.Status;
            }
            Sync();
            card.schedule.Execute(Sync).Every(750);
            return card;
        }

        private VisualElement CreateMediaObserver()
        {
            var card = XYUIToolkit.Card("运行时媒体观察");
            var observer = new Toggle("观察 PoiMgr 与音视频") { value = XYTraceMedia.ObserverEnabled };
            observer.AddToClassList("xy-input");
            observer.tooltip = "仅在 Play Mode 观察活动 PoiMgr 及其音视频组件；不会修改场景。";
            var status = XYUIToolkit.StatusBadge("");
            card.Add(observer);
            card.Add(status);
            card.Add(XYUIToolkit.Text("开启后可通过 unity_trace 读取观察事件。关闭会停止自动发现并解除被动观察；显式探针不受影响。此开关仅保存在当前编辑器会话。", "xy-description"));
            void Sync()
            {
                bool enabled = XYTraceMedia.ObserverEnabled;
                observer.SetValueWithoutNotify(enabled);
                status.text = enabled ? (EditorApplication.isPlaying ? "已开启 · Play Mode 观察中" : "已开启 · 等待 Play Mode") : "已关闭";
                status.EnableInClassList("xy-success", enabled && EditorApplication.isPlaying);
            }
            observer.RegisterValueChangedCallback(e =>
            {
                XYTraceMedia.SetObserverEnabled(e.newValue);
                AddLog(e.newValue ? "PoiMgr 与音视频观察已开启" : "PoiMgr 与音视频观察已关闭");
                Sync();
            });
            Sync();
            card.schedule.Execute(Sync).Every(500);
            return card;
        }

        private VisualElement CreateTests()
        {
            var card = XYUIToolkit.Card();
            _testFold = new Foldout { value = _showTests };
            _testFold.RegisterValueChangedCallback(e =>
            {
                if (e.target != _testFold) return;
                _showTests = e.newValue;
                SessionState.SetBool(SessionKeyShowTests, _showTests);
                RefreshTests();
            });
            card.Add(_testFold);
            _testControls = Row();
            _testControls.Add(XYUIToolkit.PrimaryButton("运行全部", RunAllTests));
            _testControls.Add(XYUIToolkit.SecondaryButton("清空结果", () => { _testResults.Clear(); SaveTestResults(); RefreshTests(); }));
            var include = new Toggle("含破坏性用例") { value = _includeDestructive };
            include.tooltip = "破坏性用例可能重新导入资源或刷新工程，触发域重载。";
            include.RegisterValueChangedCallback(e => {
                _includeDestructive = e.newValue; SessionState.SetBool(SessionKeyIncludeDestructive, _includeDestructive);
            });
            _testControls.Add(include);
            _testControls.Add(XYUIToolkit.Text(BridgeSelfTest.AllCases.Count(c => c.Destructive) + " 个破坏性用例默认跳过", "xy-description"));
            _testFold.Add(_testControls);
            var groups = new[] { "all", "core", "assets", "scene", "events", "shader", "inspect", "pipeline" };
            _testFold.Add(XYUIToolkit.TabBar(new[] { "全部组", "core", "assets", "scene", "events", "shader", "inspect", "Pipeline" },
                Array.IndexOf(groups, _testFilter), i => { _testFilter = groups[i]; RefreshTests(); }));
            var statuses = new[] { "all", "ok", "fail" };
            _testFold.Add(XYUIToolkit.TabBar(new[] { "所有状态", "成功", "失败" },
                Array.IndexOf(statuses, _testFilterStatus), i => { _testFilterStatus = statuses[i]; RefreshTests(); }));
            _progress = XYUIToolkit.Text("正在自检，请稍候…", "xy-description");
            _testFold.Add(_progress);
            var viewport = new ScrollView();
            viewport.style.height = 320;
            _testRows = new VisualElement();
            viewport.Add(_testRows);
            _testFold.Add(viewport);
            RefreshTests();
            return card;
        }

        private void RefreshTests()
        {
            if (_testFold == null || _testRows == null) return;
            _testFold.text = $"工具自检（{_testResults.Count(r => r.Ok)}/{_testResults.Count} 通过）";
            _testControls.SetEnabled(!_testsRunning);
            _progress.style.display = _testsRunning ? DisplayStyle.Flex : DisplayStyle.None;
            _testRows.Clear();
            if (!_showTests) return;
            foreach (var c in BridgeSelfTest.AllCases)
            {
                if (_testFilter != "all" && c.Group != _testFilter) continue;
                var result = _testResults.Find(r => r.Idx == c.Idx);
                if (_testFilterStatus == "ok" && (result == null || !result.Ok)) continue;
                if (_testFilterStatus == "fail" && (result == null || result.Ok)) continue;
                var row = Row();
                row.Add(XYUIToolkit.StatusBadge(result == null ? c.Group : result.Ok ? "通过" : "失败",
                    result == null ? null : result.Ok ? "success" : "error"));
                var name = XYUIToolkit.Text($"[{c.Idx:00}] {c.Name}");
                name.style.flexGrow = 1;
                row.Add(name);
                if (c.Destructive) row.Add(XYUIToolkit.StatusBadge("破坏性", "warning"));
                if (result != null) row.Add(XYUIToolkit.Text($"{result.ElapsedMs:0} ms"));
                var run = XYUIToolkit.MiniButton(result == null ? "运行" : "重跑", () => RunSingleTest(c.Idx));
                run.SetEnabled(!_testsRunning); row.Add(run);
                _testRows.Add(row);
                var detail = result == null ? c.Hint : result.Detail;
                if (!string.IsNullOrEmpty(detail)) _testRows.Add(XYUIToolkit.Text(detail, "xy-description"));
                _testRows.Add(XYUIToolkit.Divider());
            }
            if (_testRows.childCount == 0) _testRows.Add(XYUIToolkit.Text("当前筛选下没有用例。"));
        }

        private bool _testsRunning;

        private async void RunAllTests()
        {
            if (_testsRunning) return;
            _testsRunning = true;
            RefreshTests();
            try
            {
                _testResults.Clear();
                SaveTestResults();

                int skipped = 0;
                foreach (var c in BridgeSelfTest.AllCases)
                {
                    // 破坏性用例默认跳过：它们会重新导入资源 / 刷新 AssetDatabase，
                    // 可能触发域重载打断本轮自检，反而看不到结果
                    if (c.Destructive && !_includeDestructive)
                    {
                        skipped++;
                        continue;
                    }
                    _testResults.Add(await BridgeSelfTest.RunOneAsync(c));
                    // 每个用例后立即落盘，万一中途域重载也能保住已完成的部分
                    SaveTestResults();
                    RefreshTests();
                }

                int passed = 0;
                foreach (var r in _testResults)
                    if (r.Ok)
                        passed++;
                string msg = $"[Run All] {passed}/{_testResults.Count} passed";
                if (skipped > 0)
                    msg += $"，跳过 {skipped} 个破坏性用例";
                AddLog(msg);
                UnityEngine.Debug.Log("[BridgeSelfTest] " + msg);
                _showTests = true;
                SessionState.SetBool(SessionKeyShowTests, true);
                _testFold?.SetValueWithoutNotify(true);
                RefreshTests();
            }
            catch (System.Exception ex)
            {
                AddLog("[Run All] 异常: " + ex.Message);
                UnityEngine.Debug.LogException(ex);
            }
            finally
            {
                // 无论成功失败都要释放运行标志，否则按钮会永久失效
                _testsRunning = false;
                RefreshTests();
            }
        }

        private async void RunSingleTest(int idx)
        {
            var c = BridgeSelfTest.AllCases.Find(x => x.Idx == idx);
            if (c == null)
            {
                AddLog("test idx not found: " + idx);
                return;
            }

            if (_testsRunning) return;
            _testsRunning = true;
            RefreshTests();
            try
            {
                var result = await BridgeSelfTest.RunOneAsync(c);
                bool replaced = false;
                for (int i = 0; i < _testResults.Count; i++)
                {
                    if (_testResults[i].Idx == idx)
                    {
                        _testResults[i] = result;
                        replaced = true;
                        break;
                    }
                }
                if (!replaced)
                    _testResults.Add(result);

                SaveTestResults();

                string msg =
                    $"[#{idx:00} {c.Name}] {(result.Ok ? "OK" : "FAIL")} {result.Detail} ({result.ElapsedMs:0}ms)";
                AddLog(msg);
                UnityEngine.Debug.Log("[BridgeSelfTest] " + msg);
                RefreshTests();
            }
            catch (System.Exception ex)
            {
                AddLog($"[#{idx:00} {c.Name}] 异常: " + ex.Message);
                UnityEngine.Debug.LogException(ex);
            }
            finally
            {
                _testsRunning = false;
                RefreshTests();
            }
        }

        private VisualElement CreateLog()
        {
            var card = XYUIToolkit.Card();
            _logFold = new Foldout { value = _showLog };
            _logFold.RegisterValueChangedCallback(e => {
                if (e.target != _logFold) return;
                _showLog = e.newValue; SessionState.SetBool(SessionKeyShowLog, _showLog);
            });
            _logs = new VisualElement();
            _logFold.Add(_logs);
            _logFold.Add(XYUIToolkit.MiniButton("清空日志", () => { _statusLog.Clear(); RefreshLog(); }));
            card.Add(_logFold);
            RefreshLog();
            return card;
        }

        private void RefreshLog()
        {
            if (_logFold == null) return;
            _logFold.text = $"操作日志（{_statusLog.Count}）";
            _logs.Clear();
            if (_statusLog.Count == 0) _logs.Add(XYUIToolkit.EmptyState("暂无日志"));
            else
                for (int i = Math.Max(0, _statusLog.Count - 20); i < _statusLog.Count; ++i)
                    _logs.Add(XYUIToolkit.Text(_statusLog[i]));
        }

        private void AddLog(string msg)
        {
            _statusLog.Add("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg);
            if (_statusLog.Count > 100) _statusLog.RemoveAt(0);
            RefreshLog();
        }
    }
}
