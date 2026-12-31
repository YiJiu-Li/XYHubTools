using UnityEditor.UIElements;
using UnityEngine.UIElements;
using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace Framework.XYEditor.ArtWorkbench
{
    public sealed partial class ArtWorkbenchPanel
    {
        bool _addClipMode;
        int _addClipType; // 0:Transform关键帧 1:已有动画 2:UI淡入淡出 3:材质浮点动画 4:显隐 5:音频
        Transform _addTarget;
        AnimationClip _addAnimClip;
        AudioClip _addAudioClip;

        bool _timelineAllClips;
        string _timelinePrompt = "";
        string _timelineDiff = "";

        void StartTimelineAi()
        {
            if (_board == null || _board.rows.Count == 0)
                throw new InvalidOperationException("当前时间轴没有片段，请先添加片段。");
            if (string.IsNullOrWhiteSpace(_timelinePrompt))
                throw new InvalidOperationException("请描述要调整的时间、位移、镜头推进、缓动或淡入淡出效果。");
            if (!_timelineAllClips && (CurrentShot == null || !CurrentShot.Timed))
                throw new InvalidOperationException("请先在左侧时间轴选中一个未锁定的片段，或切换到「多片段」模式。");

            _board.Check(allowEmpty: false, requireSavedScene: false);
            _submittedRow = _selection;
            _submittedAll = _timelineAllClips;
            string prompt = TimelineAiPlanner.Prompt(_board, _selection, _timelineAllClips, _timelinePrompt.Trim(),
                _chatHistory.RecentContext("Timeline"));
            DispatchAi(AiJobKind.Timeline, prompt, TimelineAiPlanner.Schema);
        }

        void OnTimelineAiReply(string json)
        {
            var draft = TimelineAiPlanner.Apply(_board, _submittedRow, _submittedAll, json, out string message, out string diff, out int first);
            RecordHistory();
            _board = draft;
            _selection = first;
            _showMotionPoints = false;
            _addClipMode = false;
            _timelineDiff = message + "\n" + diff;
            _chatHistory.Add("Timeline", NameOf(_provider), _timelinePrompt.Trim(), message, diff, true);
            _timelinePrompt = "";
            MarkDraftDirty("AI 已更新 Timeline 草稿参数，可「更新预览」或「直接应用到当前场景」。");
            if (CurrentShot != null) _cursor = Snap(CurrentShot.start + CurrentShot.duration * 0.35);
            try { RefreshPreview(); } catch { }
        }

        float _zoom=1;
        VisualElement _ruler, _laneStack;
        ScrollView _sequenceScroll;
        float _sequenceOffset;
        void RememberSequenceScroll()
        {
            if (_sequenceScroll != null) _sequenceOffset = Mathf.Max(0f, _sequenceScroll.scrollOffset.x);
            _sequenceScroll = null;
        }
        readonly System.Collections.Generic.List<VisualElement> _playheads=new System.Collections.Generic.List<VisualElement>();
        readonly System.Collections.Generic.Dictionary<Shot,VisualElement> _blocks=new System.Collections.Generic.Dictionary<Shot,VisualElement>();
        void BuildSequencer(VisualElement host)
        {
            var c=Card(host,"多轨时间轴");if(_board==null)return;
            var tools=Row(c); tools.AddToClassList("aw-sequence-tools");
            Btn(tools,"+ 添加片段",()=>{_addClipMode=!_addClipMode;_addTarget=_ctx.ActiveObject?_ctx.ActiveObject.transform:Selection.activeTransform;},_addClipMode);
            var count=Add(tools,XYUIToolkit.StatusBadge(_board.rows.Count(x=>!x.removed)+" 个片段"));

            // Zoom the time portion rather than scaling the track-name column with it.
            // Put the controls before the time axis in the retained tree.
            var sc = new ScrollView(ScrollViewMode.Horizontal);
            _sequenceScroll = sc;
            sc.AddToClassList("aw-sequence");
            sc.horizontalScrollerVisibility = ScrollerVisibility.Auto;
            sc.verticalScrollerVisibility = ScrollerVisibility.Hidden;
            _laneStack=Add(sc,new VisualElement()); _laneStack.AddToClassList("aw-track-stack");
            var stack=_laneStack;
            const float trackWidth = 142f;
            void SizeLane()
            {
                float w = sc.contentViewport.layout.width;
                if (!float.IsNaN(w) && w > 0)
                    stack.style.width = trackWidth + Mathf.Max(280f, w - trackWidth) * _zoom;
            }
            var zoom = Slide(tools,"缩放",_zoom,1,6,v=>{_zoom=v;SizeLane();}); zoom.AddToClassList("aw-zoom");
            Note(c,"拖动片段平移 · 右边缘裁切 · Shift+滚轮横移").AddToClassList("aw-sequence-tip");
            Add(c,sc);
            sc.contentViewport.RegisterCallback<GeometryChangedEvent>(e=>SizeLane());
            var restoreOffset = _sequenceOffset;
            bool restorePending = true;
            stack.RegisterCallback<GeometryChangedEvent>(e =>
            {
                if (!restorePending || e.newRect.width <= 0f) return;
                restorePending = false;
                sc.schedule.Execute(() =>
                {
                    if (_sequenceScroll != sc) return;
                    float limit = Mathf.Max(0f, sc.horizontalScroller.highValue);
                    sc.scrollOffset = new Vector2(Mathf.Clamp(restoreOffset, 0f, limit), 0);
                });
            });
            sc.RegisterCallback<WheelEvent>(e =>
            {
                // Scroll a horizontal axis only deliberately; normal wheel still scrolls
                // the vertical work area when the pointer is above the Timeline.
                if (Mathf.Abs(e.delta.x) > Mathf.Abs(e.delta.y) || e.shiftKey)
                {
                    float delta = Mathf.Abs(e.delta.x) > Mathf.Abs(e.delta.y) ? e.delta.x : e.delta.y;
                    sc.horizontalScroller.value = Mathf.Clamp(sc.horizontalScroller.value + delta * 18f,
                        sc.horizontalScroller.lowValue, sc.horizontalScroller.highValue);
                }
                else
                {
                    var parentScroller = (_narrow ? _stackScroll : _leftScroll).verticalScroller;
                    parentScroller.value = Mathf.Clamp(parentScroller.value + e.delta.y * 18f,
                        parentScroller.lowValue, parentScroller.highValue);
                }
                e.StopImmediatePropagation(); e.PreventDefault();
            }, TrickleDown.TrickleDown);
            var rulerRow=LaneRow("时间 / s",null); rulerRow.AddToClassList("aw-ruler-row"); _ruler=Lane(rulerRow);_ruler.AddToClassList("aw-ruler");
            var ruler=_ruler;
            void PaintTicks(MeshGenerationContext ctx){
                var rect=ruler.contentRect;var pen=ctx.painter2D;pen.strokeColor=new Color(.49f,.58f,.70f);pen.lineWidth=1;
                for(int i=0;i<=20;i++){float x=rect.width*i/20;pen.BeginPath();pen.MoveTo(new Vector2(x,rect.height));pen.LineTo(new Vector2(x,rect.height-(i%4==0?9:4)));pen.Stroke();}
            }
            _ruler.generateVisualContent+=PaintTicks;
            for(int i=0;i<=5;i++){
                var l=Add(_ruler,new Label((_board.length*i/5).ToString("0.#")){enableRichText=false});
                l.AddToClassList("aw-time-tick");
                if(i==5)l.style.right=4;else l.style.left=Length.Percent(i*20);
                l.pickingMode=PickingMode.Ignore;
            }
            Scrub(_ruler);
            _blocks.Clear();_playheads.Clear();Head(_ruler);
            var trackGroups = new System.Collections.Generic.List<System.Collections.Generic.List<int>>();
            var trackMap = new System.Collections.Generic.Dictionary<int, System.Collections.Generic.List<int>>();
            for (int i = 0; i < _board.rows.Count; i++)
            {
                var shot = _board.rows[i];
                if (shot.removed) continue;
                if (!trackMap.TryGetValue(shot.track, out var group))
                {
                    group = new System.Collections.Generic.List<int>();
                    trackMap[shot.track] = group;
                    trackGroups.Add(group);
                }
                group.Add(i);
            }
            int visibleRow = 0;
            foreach (var group in trackGroups)
            {
                int firstIdx = group[0];
                var rep = _board.rows[firstIdx];
                bool groupSelected = !_addClipMode && group.Contains(_selection);
                string rowTitle = rep.target ? rep.target.name : rep.trackName;
                if (group.Count > 1) rowTitle += $" ({group.Count})";
                var rr = LaneRow(rowTitle, () => SelectShot(groupSelected ? _selection : firstIdx));
                var name = rr[0];
                rr.EnableInClassList("aw-stripe", (visibleRow++ & 1) != 0);
                rr.EnableInClassList("aw-current", groupSelected);
                if (rep.protectedTrack) Note(name, "只读").AddToClassList("aw-track-readonly");
                else Btn(name, rep.locked ? "解锁" : "锁定", () => Draft(() => _board.Lock(rep, !rep.locked))).AddToClassList("aw-track-lock");
                var lane = Lane(rr);
                foreach (int idx in group)
                {
                    var shot = _board.rows[idx];
                    int clipIdx = idx;
                    var b = Add(lane, new Label(shot.Title) { tooltip = $"{shot.Title}\n起点 {shot.start:0.##}s · 时长 {shot.duration:0.##}s", enableRichText = false });
                    b.AddToClassList("aw-block");
                    b.AddToClassList(shot.kind == Kind.Audio ? "aw-audio" : shot.kind == Kind.Visibility ? "aw-visibility" :
                        shot.kind == Kind.Effect ? "aw-fx-control" :
                        shot.motion?.mode == MotionChannelMode.CanvasGroupAlpha ? "aw-ui-fade" :
                        shot.motion?.mode == MotionChannelMode.MaterialFloat ? "aw-material-fade" : "aw-motion");
                    b.EnableInClassList("aw-selected", _selection == clipIdx && !_addClipMode);
                    b.EnableInClassList("aw-locked", !shot.Timed);
                    _blocks[shot] = b;
                    PlaceBlock(shot, b);
                    if (shot.Timed)
                    {
                        var handle = Add(b, new VisualElement()); handle.AddToClassList("aw-edge"); handle.pickingMode = PickingMode.Ignore;
                        var notch = Add(handle, new VisualElement()); notch.AddToClassList("aw-edge-notch"); notch.pickingMode = PickingMode.Ignore;
                    }
                    bool resize = false, changed = false; float anchor = 0; double initial = 0;
                    b.RegisterCallback<PointerDownEvent>(e =>
                    {
                        if (e.button != 0) return;
                        _showMotionPoints = _selection == clipIdx && _showMotionPoints;
                        _selection = clipIdx; _addClipMode = false;
                        if (!shot.Timed) { RequestBuild(); return; }
                        resize = e.localPosition.x >= b.layout.width - Mathf.Min(9f, b.layout.width / 3f);
                        anchor = e.position.x; initial = resize ? shot.duration : shot.start; changed = false;
                        b.CapturePointer(e.pointerId); e.StopPropagation();
                    });
                    b.RegisterCallback<PointerMoveEvent>(e =>
                    {
                        if (!b.HasPointerCapture(e.pointerId) || Mathf.Abs(e.position.x - anchor) < 1 && !changed) return;
                        if (!changed) { RecordHistory(); changed = true; }
                        double value = Snap(initial + (e.position.x - anchor) * _board.length / Mathf.Max(1, lane.layout.width));
                        if (resize) shot.duration = Math.Max(1 / _board.fps, Math.Min(_board.length - shot.start, value));
                        else shot.start = Math.Max(0, Math.Min(_board.length - shot.duration, value));
                        PlaceBlock(shot, b); MarkDraftDirty(); e.StopPropagation();
                    });
                    b.RegisterCallback<PointerUpEvent>(e => { if (!b.HasPointerCapture(e.pointerId)) return; b.ReleasePointer(e.pointerId); RequestBuild(); e.StopPropagation(); });
                }
                Head(lane);
            }
            VisualElement LaneRow(string title,Action select){
                var row=Add(stack,new VisualElement());row.AddToClassList("aw-track");
                var label=Add(row,new VisualElement());label.AddToClassList("aw-track-name");
                if(select==null)Note(label,title);else{var button=Btn(label,title,select,rebuild:false);button.tooltip=title;button.AddToClassList("aw-track-title");}return row;
            }
            VisualElement Lane(VisualElement row){var v=Add(row,new VisualElement());v.AddToClassList("aw-lane");return v;}
            void Head(VisualElement lane){var h=Add(lane,new VisualElement());h.AddToClassList("aw-head");h.pickingMode=PickingMode.Ignore;_playheads.Add(h);}
        }
        void Scrub(VisualElement ruler)
        {
            void Move(float localX)=>Jump(Snap(Mathf.Clamp01(localX/Mathf.Max(1,ruler.layout.width))*_board.length));
            ruler.RegisterCallback<PointerDownEvent>(e=>{if(e.button!=0)return;ruler.CapturePointer(e.pointerId);Move(e.localPosition.x);e.StopPropagation();});
            ruler.RegisterCallback<PointerMoveEvent>(e=>{if(ruler.HasPointerCapture(e.pointerId))Move(e.localPosition.x);});
            ruler.RegisterCallback<PointerUpEvent>(e=>{if(ruler.HasPointerCapture(e.pointerId))ruler.ReleasePointer(e.pointerId);});
        }
        void PlaceBlock(Shot s,VisualElement b)
        {
            double len=Math.Max(.01,_board.length),left=Math.Min(99.5,Math.Max(0,s.start*100/len));
            b.style.left=Length.Percent((float)left);b.style.width=Length.Percent((float)Math.Min(100-left,Math.Max(.5,s.duration*100/len)));
        }
        void SelectShot(int i){if(i!=_selection)_showMotionPoints=false;_selection=i;_addClipMode=false;RequestBuild();}
        void FinishAdd(Shot s)
        {
            s.start=Math.Max(0,Math.Min(_board.length-s.duration,Snap(_cursor)));_selection=_board.rows.Count-1;
            _domain=WorkbenchDomain.Timeline;_addClipMode=false;MarkDraftDirty("已添加片段："+s.Title);
        }
        void Outputs(VisualElement p)
        {
            var r=Row(p);Btn(r,"直接应用到场景 (Undo)",()=>{var msg=TimelineVersionBuilder.ApplyDirect(_board);ReadActiveScene(_board.source);Say(msg);},true,!Busy);
            Btn(r,"另存新版本",()=>{CloseStage();_lastOutput=TimelineVersionBuilder.Export(_board);_autoPreview=true;Say("已另存："+_lastOutput);EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<SceneAsset>(_lastOutput));},enabled:!Busy);
        }
        void BuildTimelineInspector(VisualElement host)
        {
            if(_board==null)return;var c=Card(host,"导演与输出");
            Obj(c,"导演",_board.source,(PlayableDirector v)=>{ReadActiveScene(v);RequestBuild();},true);
            Bind(c,new DoubleField("总时长 (秒)"){isDelayed=true},_board.length,(double v)=>{if(v>0&&v<=3600){Draft(()=>{_board.length=v;_cursor=Math.Min(_cursor,v);});}RequestBuild();});
            Outputs(c);
            Choice(host,"AI 作用范围",new[]{"当前片段","全部可编辑片段"},_timelineAllClips?1:0,i=>_timelineAllClips=i==1).SetEnabled(!Busy);
            Prompt(host,"AI 调整动画与时间轴",_timelinePrompt,v=>_timelinePrompt=v,new[]{"示例"},new[]{"起点延后 0.5 秒，时长不变，缓入缓出，左右轻摆 2 次幅度 0.05。"},"AI 填参并预览",StartTimelineAi);
            if(!string.IsNullOrEmpty(_timelineDiff))Note(host,_timelineDiff);
            if(_addClipMode||CurrentShot==null){BuildAdd(host);return;}
            var row=CurrentShot;c=Card(host,row.Caption+" · "+row.trackName);
            Obj(c,"绑定对象",row.target,(Transform v)=>{},true).SetEnabled(false);
            if(row.protectedTrack||row.locked){Note(c,row.protectedTrack?"源轨道受保护、静音或不支持编辑。":"先在左侧解锁再编辑。");return;}
            Btn(c,"对齐播放头",()=>Draft(()=>row.start=Math.Max(0,Math.Min(_board.length-row.duration,Snap(_cursor)))),enabled:row.Timed);
            void Edit(Action set){Draft(set);if(_blocks.TryGetValue(row,out var b))PlaceBlock(row,b);}
            Bind(c,new DoubleField("起点 (秒)"){isDelayed=true},row.start,(double v)=>Edit(()=>row.start=Snap(v)));
            Bind(c,new DoubleField("时长 (秒)"){isDelayed=true},row.duration,(double v)=>Edit(()=>row.duration=Snap(v)));
            if(row.kind==Kind.Audio)
            {
                Obj(c,"音频文件",row.audioClip,(AudioClip v)=>Edit(()=>row.audioClip=v));
                Slide(c,"轨道音量",row.volume,0,1,v=>Edit(()=>row.volume=v));
            }
            else if(row.kind==Kind.Animation){
                if(row.motion==null){
                    Obj(c,"动画文件",row.replacement?row.replacement:row.original,(AnimationClip v)=>Edit(()=>row.replacement=v==row.original?null:v));
                    Toggle(c,"适配时长",row.stretch,v=>Edit(()=>row.stretch=v));Btn(c,"转为参数化关键帧",()=>Edit(()=>row.UseKeys()));
                }else BuildMotion(c,row);
            }
            var r=Row(c);Btn(r,"复制片段",()=>Draft(()=>{_board.Duplicate(row);_selection=_board.rows.Count-1;}));
            Btn(r,row.IsNew?"删除片段":"还原 / 移除",()=>Draft(()=>{_showMotionPoints=false;
                if(row.IsNew){_board.rows.Remove(row);_selection=Math.Max(0,_selection-1);}
                else if(row.Changed)row.Reset();else{row.removed=true;_selection=Math.Max(0,_selection-1);}
            }));
        }
        void BuildAdd(VisualElement host)
        {
            var c=Card(host,"添加 Timeline 片段");
            Choice(c,"轨道类型",new[]{"位移 / 旋转","已有动画","UI 淡入淡出","材质浮点","显隐控制","音频轨道","特效粒子控制"},_addClipType,i=>{_addClipType=i;RequestBuild();});
            Obj(c,_addClipType==5?"音源对象（留空自动绑定）":"场景目标",_addTarget,(Transform v)=>{_addTarget=v;RequestBuild();},true);
            if(_addClipType==1)Obj(c,"动画文件",_addAnimClip,(AnimationClip v)=>{_addAnimClip=v;RequestBuild();});
            if(_addClipType==5)Obj(c,"音频文件",_addAudioClip,(AudioClip v)=>{_addAudioClip=v;RequestBuild();});
            Btn(c,"在播放头位置添加",()=>{RecordHistory();
                var k=_addClipType==4?Kind.Visibility:_addClipType==5?Kind.Audio:_addClipType==6?Kind.Effect:Kind.Animation;
                var m=_addClipType==2?MotionChannelMode.CanvasGroupAlpha:_addClipType==3?MotionChannelMode.MaterialFloat:MotionChannelMode.Transform;
                FinishAdd(_board.Add(_addTarget,k,_addClipType==1?_addAnimClip:null,_addClipType==5?_addAudioClip:null,m));},true,
                _addClipType==5?_addAudioClip!=null:_addTarget!=null&&(_addClipType!=1||_addAnimClip!=null));
            if(CurrentShot!=null)Btn(c,"返回片段检视",()=>_addClipMode=false);
        }
        void BuildMotion(VisualElement p,Shot row)
        {
            var m=row.motion;
            if(m.mode==MotionChannelMode.CanvasGroupAlpha||m.mode==MotionChannelMode.MaterialFloat){
                if(m.mode==MotionChannelMode.MaterialFloat)Text(p,"Shader 属性",m.materialProperty,v=>Draft(()=>m.materialProperty=v)).isDelayed=true;
                Slide(p,"起始值",m.fromAlpha,0,1,v=>Draft(()=>m.fromAlpha=v));Slide(p,"结束值",m.toAlpha,0,1,v=>Draft(()=>m.toAlpha=v));
            }else{
                var r=Row(p);Btn(r,"采样起点",()=>Draft(()=>m.Capture(row.Animated,false)));Btn(r,"采样终点",()=>Draft(()=>m.Capture(row.Animated,true)));
                Channel("位移",m.move,x=>m.move=x,m.fromPosition,x=>m.fromPosition=x,m.toPosition,x=>m.toPosition=x);
                Channel("旋转 (°)",m.rotate,x=>m.rotate=x,m.fromEuler,x=>m.fromEuler=x,m.toEuler,x=>m.toEuler=x);
                Channel("缩放",m.scale,x=>m.scale=x,m.fromScale,x=>m.fromScale=x,m.toScale,x=>m.toScale=x);
                if(m.move){
                    Bind(p,new FloatField("横摆幅度"){isDelayed=true},m.sway,(float v)=>{Draft(()=>m.sway=v);RequestBuild();});
                    if(m.sway!=0)Range(p,"摆动次数",m.cycles,1,16,v=>Draft(()=>m.cycles=v));
                    Btn(p,_showMotionPoints?"收起起终点手柄":"在预览中拖动起终点",()=>{if(!_showMotionPoints&&(_stage==null||_stale))RefreshPreview();_playing=false;_showMotionPoints=!_showMotionPoints;});
                }
            }
            Choice(p,"缓动曲线",new[]{"缓入缓出","匀速","加速","减速"},(int)m.easing,i=>Draft(()=>m.easing=(EaseKind)i));
            void Channel(string title,bool on,Action<bool> set,Vector3 a,Action<Vector3> setA,Vector3 b,Action<Vector3> setB)
            {
                Toggle(p,title,on,v=>{Draft(()=>set(v));RequestBuild();});if(!on)return;
                Bind(p,new Vector3Field("起点"),a,(Vector3 v)=>Draft(()=>setA(v)));Bind(p,new Vector3Field("终点"),b,(Vector3 v)=>Draft(()=>setB(v)));
            }
        }

    }
}
