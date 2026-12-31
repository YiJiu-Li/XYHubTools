using UnityEngine.UIElements;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace Framework.XYEditor.ArtWorkbench
{
    public enum WorkbenchDomain { Scene, Material, Ui, Timeline }

    internal enum AiJobKind { None, Layout, Timeline, Material, Ui, Flow }

    public sealed partial class ArtWorkbenchPanel : IXYUIToolkitPanel
    {
        readonly Action _repaint;

        WorkbenchDomain _domain = WorkbenchDomain.Scene;
        bool _showSettings;
        bool _showHistory;
        bool _showGuide;

        // 核心状态
        TimelineBoard _board;
        TimelineVersionBuilder _stage;
        int _selection;
        double _cursor;
        bool _playing, _stale, _noteIsError;
        double _lastTick;
        string _note = "本地编辑直接作用于当前场景；可用 Ctrl+Z 撤销。";
        string _lastOutput = "";
        readonly List<TimelineBoard> _history = new List<TimelineBoard>();
        readonly WorkbenchContext _ctx = new WorkbenchContext();
        readonly AiSessionHistory _chatHistory = new AiSessionHistory();

        // AI 连接与任务状态
        const string ChoicePrefKey = "XYArtWorkbench.AiService";
        const string CodexPrefKey = "XYArtWorkbench.CodexExe";
        const string BuddyPrefKey = "XYArtWorkbench.CodeBuddyExe";
        const string CodexModelPrefKey = "XYArtWorkbench.CodexModel";
        const string BuddyModelPrefKey = "XYArtWorkbench.CodeBuddyModel";
        AiService _provider = AiService.Codex;
        string _codexModel = "";
        string _workBuddyModel = "";
        OpenAiCompatConfig _httpConfig;
        AiProbe[] _probes;
        bool _checking, _waitingLogin;
        double _lastProbe;

        AiRequest _pending;
        AiJobKind _jobKind;
        double _sentAt, _nextRepaint;
        string _activeJobPrompt = "";
        string _submittedKey = "";
        int _submittedRow;
        bool _submittedAll;
        bool _sendSceneImage = true;

        // 状态辅助
        int _seenSceneHandle;
        string _seenScenePath;
        bool _autoPreview;
        string _previewIssue = "";

        bool Busy => _pending != null;
        bool SameScene => _board != null && _board.sceneHandle == SceneManager.GetActiveScene().handle;
        Shot CurrentShot => _board != null && _selection >= 0 && _selection < _board.rows.Count && !_board.rows[_selection].removed
            ? _board.rows[_selection] : null;
        string BoardKey() => _board == null ? "" : JsonUtility.ToJson(_board);

        public ArtWorkbenchPanel(Action repaint, bool isStandalone = false)
        {
            _repaint = repaint ?? (() => { });
        }

        public void Init()
        {
            _httpConfig = OpenAiCompatConfig.Load();
            _provider = (AiService)Mathf.Clamp(EditorPrefs.GetInt(ChoicePrefKey, 0), 0, 2);
            _codexModel = EditorPrefs.GetString(CodexModelPrefKey, "");
            _workBuddyModel = EditorPrefs.GetString(BuddyModelPrefKey, "");
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorApplication.update += OnEditorTick;
            Selection.selectionChanged += OnSelectionChanged;
            Undo.undoRedoPerformed += OnUndo;
            EditorApplication.hierarchyChanged += OnHierarchy;
            ReadLocalEndpoints();
            RefreshMaterialSlotsIfNeeded(true);
        }

        public void Cleanup()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.update -= OnEditorTick;
            Selection.selectionChanged -= OnSelectionChanged;
            _view = null;
            Undo.undoRedoPerformed -= OnUndo;
            EditorApplication.hierarchyChanged -= OnHierarchy;
            CancelAi(false);
            StopConnections();

        }

        public void OnHostFocus()
        {
            if (_waitingLogin && !Busy && !_checking) DetectConnections();
        }

        void OnSelectionChanged()
        {
            RefreshMaterialSlotsIfNeeded();
            RequestBuild();
            _repaint();
        }

        void OnPlayModeChanged(PlayModeStateChange state)
        {
            RequestBuild();
            if (state == PlayModeStateChange.ExitingEditMode) CancelAi(false);
        }

        void Say(string msg, bool isError = false)
        {
            _note = msg ?? "";
            _noteIsError = isError;
            UpdateFooter();
            _repaint();
        }

        void Try(Action fn)
        {
            try { fn(); }
            catch (ExitGUIException) { throw; }
            catch (Exception ex) { _playing = false; Say(ex.GetBaseException().Message, true); }
        }

        void CloseStage()
        {
            _playing = false;
            var old = _stage;
            _stage = null;
            old?.Dispose();
        }

        // Kept only for the disconnected v1 partials; v2 never reads or previews a draft board.
        void ReadActiveScene(PlayableDirector explicitDirector = null)
        {
            Try(() =>
            {
                var scene = SceneManager.GetActiveScene();
                if (!scene.IsValid() || !scene.isLoaded) return;
                var dir = explicitDirector ? explicitDirector
                    : scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<PlayableDirector>(true))
                        .FirstOrDefault(d => d.playableAsset is TimelineAsset);
                CloseStage();
                _board = TimelineBoard.Read(dir);
                _seenSceneHandle = scene.handle;
                _seenScenePath = scene.path;
                _selection = _board.rows.Count > 0 ? 0 : -1;
                _cursor = Math.Min(_board.length * 0.5, _board.length);
                _stale = false;
                _history.Clear();
                _previewIssue = "";
                _autoPreview = !scene.isDirty && !string.IsNullOrEmpty(scene.path);
                RefreshMaterialSlotsIfNeeded(force: true);
                RequestBuild();
                Say($"已读取活动场景「{scene.name}」（{_board.rows.Count} 个 Timeline 片段）。");
            });
        }

        void RecordHistory()
        {
            if (_board == null) return;
            if (_history.Count >= 40) _history.RemoveAt(0);
            _history.Add(_board.Clone());
        }

        void UndoDraft()
        {
            if (_history.Count == 0 || Busy) return;
            _board = _history[_history.Count - 1];
            _history.RemoveAt(_history.Count - 1);
            _selection = Mathf.Clamp(_selection, -1, _board.rows.Count - 1);
            MarkDraftDirty("已撤回上一步草稿修改。");
        }

        void MarkDraftDirty(string message = "草稿已更新，可点击「更新预览」或「直接应用到当前场景」。")
        {
            _playing = false;
            _stale = true;
            Say(message);
        }

        void OnEditorTick()
        {
            TickConnections();
            TickAi();
            if (_view == null || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            double now = EditorApplication.timeSinceStartup;
            if (now < _nextContextCheck) return;
            _nextContextCheck = now + .35;
            var scene = SceneManager.GetActiveScene();
            var director = V2Director();
            if (_seenSceneHandle != scene.handle || _seenScenePath != scene.path || director != _seenV2Director || _seenDirty != scene.isDirty)
            {
                _seenSceneHandle = scene.handle; _seenScenePath = scene.path; _seenV2Director = director;
                _seenDirty = scene.isDirty; _auditCount = -1; RequestBuild();
            }
            RefreshMeasurementLabel();
        }

        double _nextContextCheck;
        bool _seenDirty;
        PlayableDirector _seenV2Director, _fallbackDirector;
        int _fallbackScene = -1, _auditCount = -1;
        PlayableDirector V2Director()
        {
            var scene = SceneManager.GetActiveScene();
            bool Valid(PlayableDirector d) => d && d.gameObject.scene == scene && d.playableAsset is TimelineAsset;
            var native = NativeTimelineCopilotService.GetInspectedDirector();
            if (Valid(native)) return native;
            var chosen = Selection.activeGameObject;
            var selected = chosen ? chosen.GetComponentInParent<PlayableDirector>(true) : null;
            if (Valid(selected)) return selected;
            if (_fallbackScene != scene.handle || (_fallbackDirector && !Valid(_fallbackDirector)))
            {
                _fallbackScene = scene.handle;
                _fallbackDirector = scene.IsValid() && scene.isLoaded ? scene.GetRootGameObjects()
                    .SelectMany(r => r.GetComponentsInChildren<PlayableDirector>(true)).FirstOrDefault(Valid) : null;
            }
            return _fallbackDirector;
        }

        void DispatchAi(AiJobKind kind, string prompt, string schema, byte[][] images = null)
        {
            if (Busy) throw new InvalidOperationException("请等待当前 AI 请求结束或先取消。");
            var endpoint = RequireProvider();
            if (kind == AiJobKind.Layout || kind == AiJobKind.Timeline) _submittedKey = BoardKey();
            _activeJobPrompt = prompt;
            _jobKind = kind;
            _playing = false;
            _sentAt = EditorApplication.timeSinceStartup;
            _nextRepaint = 0;
            string modelId = ActiveModelId(_provider);
            _pending = new AiRequest(endpoint, prompt, schema, images, modelId);
            RequestBuild();
            Say($"{endpoint.Name}{(string.IsNullOrEmpty(modelId) ? "" : " · " + modelId)} 正在规划方案…");
        }

        void CancelAi(bool announce)
        {
            var job = _pending;
            _pending = null;
            _jobKind = AiJobKind.None;
            if (job == null) return;
            job.Dispose();
            if (announce) Say("已取消本次 AI 请求。");
        }

        void TickAi()
        {
            if (!Busy) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode) { CancelAi(true); return; }
            double now = EditorApplication.timeSinceStartup;
            if (now >= _nextRepaint) { _nextRepaint = now + 0.3; _repaint(); }
            if (!_pending.Result.IsCompleted) return;

            var job = _pending;
            var kind = _jobKind;
            _pending = null;
            _jobKind = AiJobKind.None;

            try
            {
                string json = job.Result.GetAwaiter().GetResult();
                MarkProvider(SignIn.Ready);
                switch (kind)
                {
                    case AiJobKind.Flow:
                        AcceptV2FlowJson(json);
                        _chatHistory.Add("Flow", NameOf(_provider), _activeJobPrompt, "流程已解析，请审校阶段列表。", "", true);
                        break;
                    case AiJobKind.Layout: OnLayoutAiReply(json); break;
                    case AiJobKind.Timeline: OnTimelineAiReply(json); break;
                    case AiJobKind.Material: OnMaterialAiReply(json); break;
                    case AiJobKind.Ui: OnUiAiReply(json); break;
                }
            }
            catch (Exception ex)
            {
                string err = ex.GetBaseException().Message;
                if (err.Contains("登录") || err.Contains("401")) MarkProvider(SignIn.SignedOut);
                _chatHistory.Add(kind.ToString(), NameOf(_provider), _activeJobPrompt, err, "", false);
                Say(err, true);
            }
            finally
            {
                job.Dispose();
                RequestBuild();
                _repaint();
            }
        }

        byte[] TryCaptureCurrentSceneImage()
        {
            if (!_sendSceneImage) return null;
            if (_provider == AiService.OpenAiCompat && !_httpConfig.supportsVision) return null;
            var cam = LayoutFrame.FindCamera(SceneManager.GetActiveScene());
            return VisionCapture.CaptureViewportPng(null, cam);
        }
    }
}
