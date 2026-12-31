using UnityEditor.UIElements;
using UnityEngine.UIElements;
using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Framework.XYEditor.ArtWorkbench
{
    public sealed partial class ArtWorkbenchPanel
    {
        bool _showMotionPoints;

        void RefreshPreview()
        {
            if (_board == null) return;
            _autoPreview = false;
            _previewIssue = "";
            CloseStage();
            _stage = TimelineVersionBuilder.Preview(_board);
            _cursor = Math.Max(0, Math.Min(_cursor, _board.length));
            _stage.Sample(_cursor);
            _stale = false;
            RequestBuild();
            Say("隔离预览已就绪，可播放、拖动进度条或在画面中拖动标号微调。");
        }

        void Jump(double seconds)
        {
            _playing = false;
            _stage?.StopPreviewAudio();
            if (_board == null) return;
            _cursor = Math.Max(0, Math.Min(_board.length, seconds));
            if (_stage != null && !_stale) Try(() => _stage.Sample(_cursor));
            _repaint();
        }

        double Snap(double time) => _board == null || _board.fps <= 0 ? time : Math.Round(time * _board.fps) / _board.fps;

        Image _viewport;
        VisualElement _overlay;
        Slider _transport;
        DoubleField _seconds;
        Button _play;
        Label _previewState;
        readonly System.Collections.Generic.List<(Label element,Func<Vector3> position)> _handles = new System.Collections.Generic.List<(Label,Func<Vector3>)>();
        Rect FrameRect()
        {
            if(_overlay==null||_stage?.image==null)return Rect.zero;
            var a=_overlay.contentRect;float ratio=(float)_stage.image.width/Mathf.Max(1,_stage.image.height);
            float w=Mathf.Min(a.width,a.height*ratio),h=w/ratio;return new Rect(a.center.x-w*.5f,a.center.y-h*.5f,w,h);
        }
        void BuildPreview(VisualElement host)
        {
            var c = Card(host, null); c.AddToClassList("aw-preview-card");
            var header = Row(c); header.AddToClassList("aw-card-header");
            Add(header, XYUIToolkit.SectionHeader("隔离相机预览"));
            var actions = Row(header);
            var scene = SceneManager.GetActiveScene();
            if(scene.isDirty||string.IsNullOrEmpty(scene.path)){
                Add(actions, XYUIToolkit.StatusBadge("待保存", "warning"));
                Btn(actions,"保存场景并启动预览",()=>{if(EditorSceneManager.SaveScene(scene)){ReadActiveScene(_board?.source);RefreshPreview();}},enabled:!Busy);
            }else Btn(actions,_stage==null?"启动隔离预览":"更新预览",RefreshPreview,true,!Busy);

            var frame = Add(c, new VisualElement()); frame.AddToClassList("aw-viewport");
            frame.RegisterCallback<GeometryChangedEvent>(e =>
            {
                if (e.newRect.width <= 0) return;
                float desired = Mathf.Clamp(e.newRect.width * (9f / 16f), 160f, 340f);
                if (Mathf.Abs(e.newRect.height - desired) > 1f) frame.style.height = desired;
            });
            _viewport=Add(frame,new Image{image=_stage?.image,scaleMode=ScaleMode.ScaleToFit});_viewport.StretchToParentSize();_viewport.pickingMode=PickingMode.Ignore;
            _overlay=Add(frame,new VisualElement());_overlay.StretchToParentSize();_overlay.pickingMode=PickingMode.Ignore;_handles.Clear();
            _previewState=Add(frame,new Label());_previewState.AddToClassList("aw-preview-state");_previewState.pickingMode=PickingMode.Ignore;
            if(_board==null)return;
            var row=Row(c); row.AddToClassList("aw-transport");
            _play=Btn(row,_playing?"暂停":"播放",()=>{if(_playing){_playing=false;_stage?.StopPreviewAudio();}else {
                if(_stage==null||_stale)RefreshPreview();if(_cursor>=_board.length-.001)Jump(0);
                _lastTick=EditorApplication.timeSinceStartup;_playing=true;
                _stage?.SyncPreviewAudio(_cursor, true, seeked: true);
            }},enabled:!Busy);
            _play.AddToClassList("aw-transport-btn");
            var reset=Btn(row,"归零",()=>Jump(0),rebuild:false); reset.AddToClassList("aw-transport-btn");
            _transport=Bind(row,new Slider(0,(float)_board.length),(float)_cursor,(float v)=>Jump(Snap(v)));
            _transport.AddToClassList("aw-scrubber"); _transport.tooltip = "拖动播放进度";
            _seconds=Bind(row,new DoubleField(){isDelayed=true},_cursor,(double v)=>{if(!double.IsNaN(v))Jump(Snap(v));});_seconds.AddToClassList("aw-seconds");
            _seconds.tooltip = "当前时间（秒）";
            var duration=Note(row,$"/ {_board.length:0.##}s · {_board.fps:0}fps"); duration.AddToClassList("aw-time-readout");
            if(_stage!=null&&_stage.camera){
                if(_domain==WorkbenchDomain.Scene)AddPlacementHandles();else AddMotionHandles();
            }
            SyncTransport();
        }
        void SyncTransport()
        {
            if(_transport==null||_board==null||_viewport==null)return;
            if(_viewport.image!=_stage?.image){_viewport.image=_stage?.image;RequestBuild();}
            _transport.SetValueWithoutNotify((float)_cursor);
            if(_seconds.focusController?.focusedElement is VisualElement focused && _seconds.Contains(focused)){}else _seconds.SetValueWithoutNotify(Math.Round(_cursor,3));
            _play.text=_playing?"暂停":"播放";
            string state=_stage!=null?(_stale?"草稿已改 · 待更新":""):_previewIssue;
            if(_stage==null&&string.IsNullOrEmpty(state))state=SceneManager.GetActiveScene().isDirty?"场景有未保存改动；保存后可隔离预览。":"尚未启动隔离预览";
            _previewState.text=state;_previewState.style.display=string.IsNullOrEmpty(state)?DisplayStyle.None:DisplayStyle.Flex;
            _previewState.EnableInClassList("aw-preview-warning", _stale || !string.IsNullOrEmpty(_previewIssue));
            if(_ruler!=null){float t=Mathf.Clamp01((float)(_cursor/Math.Max(.01,_board.length)));foreach(var h in _playheads)h.style.left=Length.Percent(t*100);}
        }
        void SyncOverlay()
        {
            if(_overlay==null||_stage==null||!_stage.camera)return;
            var r=FrameRect();if(r.width<=0||r.height<=0)return;
            foreach(var h in _handles){Vector3 uv=h.position();bool visible=!_playing&&!Busy&&uv.z>0&&uv.x>=0&&uv.x<=1&&uv.y>=0&&uv.y<=1;
                h.element.style.display=visible?DisplayStyle.Flex:DisplayStyle.None;
                if(visible){h.element.style.left=Mathf.Clamp(r.x+uv.x*r.width-14,r.x,r.xMax-28);h.element.style.top=Mathf.Clamp(r.yMax-uv.y*r.height-10,r.y,r.yMax-20);}
            }
            if(_showMotionPoints && _domain==WorkbenchDomain.Timeline)_overlay.MarkDirtyRepaint();
        }
        void Marker(string title,Func<Vector3> position,Action selected,Action<Vector2,Vector2> drag,Action finish)
        {
            var marker=Add(_overlay,new Label(title));marker.AddToClassList("aw-marker");_handles.Add((marker,position));
            Vector2 previous=default;bool changed=false;
            marker.RegisterCallback<PointerDownEvent>(e=>{
                if(e.button!=0)return;previous=e.position;changed=false;selected?.Invoke();marker.CapturePointer(e.pointerId);e.StopPropagation();
            });
            marker.RegisterCallback<PointerMoveEvent>(e=>{
                if(!marker.HasPointerCapture(e.pointerId))return;var now=(Vector2)e.position;var delta=now-previous;if(delta.sqrMagnitude<.1f)return;
                if(!changed){RecordHistory();changed=true;}previous=now;var r=FrameRect();
                if(r.width<=0||r.height<=0)return;
                var local=_overlay.WorldToLocal(now);
                var uv=new Vector2(Mathf.Clamp01((local.x-r.x)/r.width),Mathf.Clamp01((r.yMax-local.y)/r.height));
                Try(()=>drag(uv,new Vector2(delta.x/r.width,-delta.y/r.height)));SyncOverlay();e.StopPropagation();
            });
            marker.RegisterCallback<PointerUpEvent>(e=>{if(!marker.HasPointerCapture(e.pointerId))return;marker.ReleasePointer(e.pointerId);if(changed)Try(()=>finish?.Invoke());RequestBuild();e.StopPropagation();});
        }
        void AddPlacementHandles()
        {
            if(!_showMarkers||_board?.layout==null||_board.framing==null)return;
            for(int i=0;i<_board.layout.placements.Count;i++){int n=i;var p=_board.layout.placements[i];
                Vector3 Pos()=>_stage.camera.WorldToViewportPoint(_board.framing.Point(p));
                Marker((i+1).ToString("D2"),Pos,()=>{_chosenPlacement=n;_showInventory=false;},(uv,delta)=>{
                    var old=Pos();if(_board.framing.Drag(_stage.camera,p,old.x+delta.x,old.y+delta.y))MarkDraftDirty("布景位置已更改，松开更新预览。");
                },RefreshPreview);
            }
        }
        void AddMotionHandles()
        {
            var row=CurrentShot;if(!_showMotionPoints||row==null||!row.Timed||row.motion==null||row.motion.mode!=MotionChannelMode.Transform||!row.motion.move||!row.Animated)return;
            Transform item;try{item=_stage.CopyOf(row.Animated);}catch{return;}
            var cam=_stage.camera;if(!item||cam.transform.IsChildOf(item))return;
            Matrix4x4 Matrix()=>item.parent?item.parent.localToWorldMatrix:Matrix4x4.identity;
            Vector3 Offset()=>item.childCount==1&&!item.GetComponent<Renderer>()&&item.GetChild(0).GetComponent<Renderer>()?item.GetChild(0).position-item.position:Vector3.zero;
            var m=row.motion;
            Vector3 Pos(bool end)=>cam.WorldToViewportPoint(Matrix().MultiplyPoint3x4(end?m.toPosition:m.fromPosition)+Offset());
            foreach(bool end in new[]{false,true})Marker(end?"终点":"起点",()=>Pos(end),null,(uv,delta)=>{
                var w=cam.ViewportToWorldPoint(new Vector3(uv.x,uv.y,Pos(end).z));var v=Matrix().inverse.MultiplyPoint3x4(w-Offset());
                if(end)m.toPosition=v;else m.fromPosition=v;MarkDraftDirty("动画端点已更改，更新预览查看效果。");
            },null);
            _overlay.generateVisualContent+=ctx=>{
                if(!cam||!item||_playing||_stage==null)return;var a=Pos(false);var b=Pos(true);if(a.z<=0||b.z<=0)return;
                var r=FrameRect();var pen=ctx.painter2D;pen.lineWidth=1;pen.strokeColor=new Color(.4f,.83f,1);
                pen.BeginPath();pen.MoveTo(new Vector2(r.x+a.x*r.width,r.yMax-a.y*r.height));pen.LineTo(new Vector2(r.x+b.x*r.width,r.yMax-b.y*r.height));pen.Stroke();
            };
        }

    }
}
