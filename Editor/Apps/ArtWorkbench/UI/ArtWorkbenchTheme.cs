using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Framework.XYEditor.ArtWorkbench
{
    // Both hosts mount the same retained tree. Helpers route all colors, cards and controls through the Hub theme.
    public sealed partial class ArtWorkbenchPanel
    {
        VisualElement _view, _top, _chips, _body, _left, _right, _footer;
        ScrollView _leftScroll, _rightScroll, _stackScroll;
        bool _narrow;
        const float NarrowWidth = 860f;
        Label _message;
        bool _showV2Audit;
        
        Label _providerStatus;
        bool _queued;
        static readonly string[] Domains = { "① 流程与模板", "② FBX 拆动画", "③ 机位与材质UI", "④ Timeline 副驾" };
        static readonly string[] Services = { "Codex", "WorkBuddy", "HTTP API" };
        public VisualElement CreateGUI()
        {
            _queued = false;
            _view = XYUIToolkit.CreateRoot();
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(AssetDatabase.GUIDToAssetPath("68fc9e8dc9cb4a3f8909c7963eb7b656"));
            if (sheet) _view.styleSheets.Add(sheet);
            _view.AddToClassList("aw-root");
            _view.AddToClassList("xy-fullbleed");
            _top = Add(_view, new VisualElement()); _top.AddToClassList("aw-top");
            _chips = Row(_view); _chips.AddToClassList("aw-context");
            _body = Add(_view, new VisualElement()); _body.AddToClassList("aw-body");
            _leftScroll = WorkspaceScroll("aw-left");
            _rightScroll = WorkspaceScroll("aw-right");
            _stackScroll = WorkspaceScroll("aw-stack");
            _stackScroll.style.display = DisplayStyle.None;
            _left = Add(_leftScroll, new VisualElement()); _left.AddToClassList("aw-pane");
            _right = Add(_rightScroll, new VisualElement()); _right.AddToClassList("aw-pane");
            _narrow = false;
            _footer = Row(_view); _footer.AddToClassList("xy-footer"); _footer.AddToClassList("aw-footer");
            _message = Add(_footer, XYUIToolkit.Text("")); _message.AddToClassList("aw-footer-message");

            var owner = _view;
            owner.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (_view == owner && evt.newRect.width > 0f) SwitchLayout(evt.newRect.width < NarrowWidth);
            });
            owner.schedule.Execute(() => { if (_view == owner && Busy) UpdateFooter(); }).Every(350);
            Build();
            return _view;
        }
        ScrollView WorkspaceScroll(string className)
        {
            var sc = Add(_body, new ScrollView(ScrollViewMode.Vertical));
            sc.AddToClassList("aw-pane-scroll");
            sc.AddToClassList(className);
            sc.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            sc.verticalScrollerVisibility = ScrollerVisibility.Auto;
            return sc;
        }
        // Narrow Hub: a single vertical scroller (no two squeezed viewports or nested vertical scrolling).
        // Wide Hub/float: independent work area and inspector scrolling.
        void SwitchLayout(bool narrow)
        {
            if (_narrow == narrow) return;
            float anchor = (_narrow ? _stackScroll : _leftScroll).scrollOffset.y;
            _narrow = narrow;
            _view.EnableInClassList("aw-narrow", narrow);
            _left.RemoveFromHierarchy(); _right.RemoveFromHierarchy();
            if (narrow) { _stackScroll.Add(_left); _stackScroll.Add(_right); }
            else { _leftScroll.Add(_left); _rightScroll.Add(_right); }
            _leftScroll.style.display = narrow ? DisplayStyle.None : DisplayStyle.Flex;
            _rightScroll.style.display = narrow ? DisplayStyle.None : DisplayStyle.Flex;
            _stackScroll.style.display = narrow ? DisplayStyle.Flex : DisplayStyle.None;
            var sc = narrow ? _stackScroll : _leftScroll;
            // After Yoga computes the new content extent, restore the closest valid vertical offset.
            sc.schedule.Execute(() =>
            {
                if (_view != null && _narrow == narrow)
                    sc.scrollOffset = new Vector2(0, Mathf.Clamp(anchor, 0, Mathf.Max(0, sc.verticalScroller.highValue)));
            });
        }
        void ResetWorkspaceScroll()
        {
            _leftScroll.scrollOffset = Vector2.zero;
            _rightScroll.scrollOffset = Vector2.zero;
            _stackScroll.scrollOffset = Vector2.zero;
        }
        void OnUndo() { _auditCount = -1; RefreshMaterialSlotsIfNeeded(true); RequestBuild(); }
        void OnHierarchy() { _fallbackScene = -1; _auditCount = -1; OnUndo(); }
        void RequestBuild()
        {
            if (_queued || _view == null) return;
            _queued = true; var owner = _view;
            owner.schedule.Execute(() => { if (_view != owner) return; _queued = false; Try(Build); });
        }
        void Build()
        {
            if (_view == null) return;
            _top.Clear(); _chips.Clear(); _left.Clear(); _right.Clear(); _measureLabel = null;
            _body.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            var tabs = Add(_top, XYUIToolkit.TabBar(Domains, (int)_domain, i => {
                _domain = (WorkbenchDomain)i; _showHistory = _showSettings = _showGuide = _showV2Audit = false;
                ResetWorkspaceScroll(); RequestBuild();
            })); tabs.AddToClassList("aw-domain-tabs"); tabs.SetEnabled(!Busy);
            Add(_top, new VisualElement()).AddToClassList("aw-spacer");
            var aiBar = Row(_top); aiBar.AddToClassList("aw-ai-bar");
            Btn(aiBar,"使用指南",()=>{_showGuide=!_showGuide;_showSettings=_showHistory=_showV2Audit=false;},_showGuide);
            var aiPicker = Choice(aiBar, "", Services, (int)_provider, i=>{ChooseProvider((AiService)i);RequestBuild();});
            aiPicker.AddToClassList("aw-provider"); aiPicker.SetEnabled(!Busy);
            var modelBtn = Btn(aiBar, ActiveModelDisplay(_provider), () => { _showSettings = true; _showHistory = _showGuide = _showV2Audit = false; }, false, !Busy);
            modelBtn.AddToClassList("aw-chip");
            modelBtn.tooltip = "当前使用模型，点击打开 AI 设置切换指定模型";
            _providerStatus = Add(aiBar, XYUIToolkit.StatusBadge(StateLabel(Status(_provider))));
            Btn(aiBar,"AI 设置",()=>{_showSettings=!_showSettings;_showHistory=_showGuide=_showV2Audit=false;},_showSettings,!Busy);
            Btn(aiBar,"记录 ("+_chatHistory.Entries.Count+")",()=>{_showHistory=!_showHistory;_showSettings=_showGuide=_showV2Audit=false;},_showHistory);
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var sceneName = (string.IsNullOrEmpty(scene.name) ? "未命名场景" : scene.name) + (scene.isDirty ? " *" : "");
            var sceneTag = Add(_chips,XYUIToolkit.StatusBadge(sceneName,scene.isDirty?"warning":null));
            sceneTag.AddToClassList("aw-scene-chip"); sceneTag.tooltip = sceneName;
            var director = V2Director();
            var dirTag = Add(_chips,XYUIToolkit.StatusBadge("导演：" + (director ? director.name : "未选择")));
            dirTag.AddToClassList("aw-scene-chip");
            var go = Selection.activeGameObject;
            Add(_chips,XYUIToolkit.StatusBadge("@ " + (go ? go.name : "未选中"))).AddToClassList("aw-scene-chip");
            Add(_chips, new VisualElement()).AddToClassList("aw-spacer");
            Btn(_chips, "打开原生 Timeline", () => {
                if (!NativeTimelineCopilotService.OpenNativeTimelineWindow(director)) Say("无法打开 Timeline，请检查包及当前导演。", true);
            }, enabled:director);
            Btn(_chips, "定位导演", () => { Selection.activeGameObject=director.gameObject; EditorGUIUtility.PingObject(director); }, enabled:director);
            if (director && _auditCount < 0) _auditCount = NativeTimelineCopilotService.AuditTimeline(director).Count;
            Btn(_chips, "体检 (" + (director ? _auditCount : 0) + ")", () => {
                _showGuide = _showHistory = _showSettings = false; _showV2Audit = !_showV2Audit; _auditCount=-1;
                ResetWorkspaceScroll();
            }, _showV2Audit, director);
            if(EditorApplication.isPlayingOrWillChangePlaymode) { Note(_left,"退出播放模式后可继续编辑。"); _chips.SetEnabled(false); return; }
            _chips.SetEnabled(true);
            if (_showGuide) BuildQuickGuide(_left);
            else if (_showSettings) BuildSettings(_left);
            else if (_showHistory) BuildHistory(_left);
            else if (_showV2Audit)
            {
                var c = Card(_left, "导演体检"); Btn(c, "返回工作台", () => _showV2Audit=false);
                if (!director) Note(c,"请选择有 Timeline 的导演。");
                else {
                    var issues = NativeTimelineCopilotService.AuditTimeline(director);
                    if (issues.Count == 0) Note(c,"未发现轨道绑定、场景声音、灯光或字体问题。");
                    foreach (var issue in issues) Note(c, issue.severity + " · " + issue.description);
                    Btn(c,"前往 Timeline 副驾", OpenV2Timeline);
                }
            }
            else
            {
                VisualElement page = (int)_domain == 0 ? BuildV2Flow() : (int)_domain == 1 ? BuildV2Fbx() :
                                     (int)_domain == 2 ? BuildV2Framing() : BuildV2Timeline();
                if (page != null) _left.Add(page);
            }
            if (_right.childCount == 0)
            {
                var detail = Card(_right, _showSettings ? "关于连接" : "当前工作流");
                Note(detail, _showSettings ? "只有主动检测、登录或发送需求时才连接通道。未配置 AI 也可以完成全部四步。"
                    : _showGuide ? "先建流程模板，再拆分角色动作。在原生 Timeline 微调并播放最终结果。"
                    : _showV2Audit ? "体检为只读检查。需要修复时，先核对清单，再到 Timeline 副驾执行。"
                    : "当前场景与原生 Timeline 为唯一编辑目标。可随时使用 Ctrl+Z 撤销本地写入操作。");
            }
            if(Busy) Btn(_right,"取消当前 AI 请求",()=>CancelAi(true));
            UpdateFooter();
        }

        void OpenV2Timeline()
        {
            _domain = WorkbenchDomain.Timeline;
            _showGuide = _showHistory = _showSettings = _showV2Audit = false;
            ResetWorkspaceScroll(); RequestBuild();
        }

        void BuildQuickGuide(VisualElement host)
        {
            var c = Card(host, "原生 Timeline 伴生工作台 · 四步指南");
            string[] details = {
                "粘贴 CSV 或 TSV，校对阶段类型、时长和备注。生成场景实例、可选 Prefab 及分段 Timeline。策划图片或文案也可主动请求一次 AI 解析。",
                "指定 FBX，按帧或秒粘贴区间，检查后一次写入。建议先复制生产 FBX；可提取独立 .anim 并送入排期。",
                "指定角色和场景相机，测量包围盒占屏后选择缩放或距离，支持接地和本机机位书签。先克隆公用材质，再编辑属性；UI 模板使用项目中文 TMP。",
                "打开原生 Timeline，读取并编辑角色排期、添加特效和音轨。轨道更新实时生效，播放与精细调整留在 Unity 原生 Timeline。"
            };
            for (int i = 0; i < Domains.Length; i++) {
                int n=i; var box=Add(c,new VisualElement()); box.AddToClassList("aw-guide-step");
                Add(box, XYUIToolkit.Text(Domains[n], "aw-guide-step-title")); Note(box, details[n]);
                Btn(box, "前往" + Domains[n], () => { _domain=(WorkbenchDomain)n; _showGuide=false; ResetWorkspaceScroll(); });
            }
            Btn(c, "返回工作台", () => _showGuide=false);
        }

        void UpdateFooter()
        {
            if (_view==null || _message==null) return;
            _message.text=Busy ? NameOf(_provider)+" 处理中 ("+(int)(EditorApplication.timeSinceStartup-_sentAt)+"s)…" : _note;
            _message.tooltip = _message.text;
            _message.EnableInClassList("aw-error",_noteIsError);

            if(_providerStatus!=null)_providerStatus.text=StateLabel(Status(_provider));

        }
        Button PinChip(VisualElement parent, string sign, string name, bool pinned, Action toggle)
        {
            var b = Btn(parent, sign + " " + name + (pinned ? " · Pin" : ""), toggle);
            b.AddToClassList("aw-chip");
            b.EnableInClassList("aw-pinned", pinned);
            b.tooltip = (pinned ? "取消固定：" : "固定：") + name;
            return b;
        }
        static T Add<T>(VisualElement parent,T child) where T:VisualElement { parent.Add(child); return child; }
        static VisualElement Row(VisualElement parent){var r=Add(parent,XYUIToolkit.Row());r.AddToClassList("aw-row");return r;}
        static VisualElement Card(VisualElement parent,string title)=>Add(parent,XYUIToolkit.Card(title));
        static Label Note(VisualElement parent,string text)=>Add(parent,XYUIToolkit.Text(text,"xy-description"));
        Button Btn(VisualElement p,string text,Action action,bool primary=false,bool enabled=true,bool rebuild=true)
        {
            void Invoke(){Try(action);if(rebuild)RequestBuild();}
            var b=Add(p,primary?XYUIToolkit.PrimaryButton(text,Invoke):XYUIToolkit.SecondaryButton(text,Invoke));
            b.SetEnabled(enabled);return b;
        }
        static T Bind<T,V>(VisualElement p,T field,V value,Action<V> changed) where T:BaseField<V>
        {
            Add(p,field);field.AddToClassList("xy-input");field.SetValueWithoutNotify(value);
            field.RegisterValueChangedCallback(e=>changed(e.newValue));return field;
        }
        static TextField Text(VisualElement p,string title,string v,Action<string> cb,bool multi=false)
        { var f=Bind(p,new TextField(title){multiline=multi},v??"",cb);if(multi){f.AddToClassList("aw-prompt");f.AddToClassList("xy-multiline");}return f; }
        static Toggle Toggle(VisualElement p,string title,bool v,Action<bool> cb)=>Bind(p,new Toggle(title),v,cb);
        static Slider Slide(VisualElement p,string title,float v,float lo,float hi,Action<float> cb)=>Bind(p,new Slider(title,lo,hi){showInputField=true},v,cb);
        static SliderInt Range(VisualElement p,string title,int v,int lo,int hi,Action<int> cb)=>Bind(p,new SliderInt(title,lo,hi){showInputField=true},v,cb);
        static DropdownField Choice(VisualElement p,string title,string[] choices,int i,Action<int> cb)
        { var f=new DropdownField(title,new List<string>(choices),Mathf.Clamp(i,0,choices.Length-1));Add(p,f);f.RegisterValueChangedCallback(e=>cb(Array.IndexOf(choices,e.newValue)));return f; }
        static ObjectField Obj<T>(VisualElement p,string title,T value,Action<T> cb,bool scene=false) where T:Object
            =>Add(p,XYUIToolkit.CreateObjectField(title,value,cb,scene));
        static void Change(Object target,string label,Action edit){Undo.RecordObject(target,label);edit();EditorUtility.SetDirty(target);NativeTimelineCopilotService.RefreshNativeTimeline();}
        void Draft(Action edit){RecordHistory();edit();MarkDraftDirty();}
        void Prompt(VisualElement p,string title,string v,Action<string> cb,string[] labels,string[] examples,string send,Action run,bool enabled=true)
        {
            var c=Card(p,title);var f=Text(c,"",v,cb,true);
            var r=Row(c); r.AddToClassList("aw-prompt-actions");
            var exRow=Row(r);
            for(int i=0;i<labels.Length;i++){int n=i;Btn(exRow,labels[i],()=>f.value=examples[n],rebuild:false);}
            Btn(r,send,run,true,enabled);c.SetEnabled(!Busy);
        }
    }
}
