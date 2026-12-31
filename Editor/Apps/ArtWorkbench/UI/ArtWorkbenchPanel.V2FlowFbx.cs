using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Framework.XYEditor.ArtWorkbench
{
    public sealed partial class ArtWorkbenchPanel
    {
        readonly FlowBlueprint _v2Blueprint=new FlowBlueprint();
        string _v2FlowText="", _v2FlowImage="", _v2SliceText="", _v2ClipFolder="";
        int _v2StageIndex, _v2SliceIndex, _v2TakeIndex;
        bool _v2InputSeconds, _v2WriteFbx;
        FbxInspection _v2FbxInfo; GameObject _v2FbxModel;
        List<FbxClipSlice> _v2Slices=new List<FbxClipSlice>();
        List<AnimationClip> _v2Extracted=new List<AnimationClip>();
        static readonly string[] V2Kinds={"Timeline","Interaction","Ending"};
        static readonly string[] V2Notes={"npcFramingNote","animCueNote","fxNote","uiNote","audioNote","interactionDetail"};
        const string FlowExample="Step-01_越女出场,Timeline,18,出场+行礼\nStep-02_手势互动,Interaction,10,Bth点击+提示音\nStep-03_讲解,Timeline,12,讲解1\nEND,Ending,0,下一步";
        VisualElement V2Inspector(VisualElement fallback)=>_right!=null && !_showGuide && !_showHistory && !_showSettings ? _right:fallback;

        static void V2FolderPicker(string current,Action<string> apply)
        {
            string start=Directory.Exists(current)?Path.GetFullPath(current):Application.dataPath;
            string picked=EditorUtility.OpenFolderPanel("选择当前项目 Assets 下的目录",start,"");
            if(string.IsNullOrEmpty(picked))return;
            string relative=FileUtil.GetProjectRelativePath(picked);
            apply(WorkbenchAssetTransaction.Folder(relative));
        }

        VisualElement BuildV2Flow()
        {
            var host=new VisualElement(); var output=Card(host,"流程表 → 场景模板");
            Note(output,"粘贴 Excel / 飞书表格：名称、类型、秒数、备注。先校对阶段，再一次创建目录、Timeline 与 Prefab。");
            Text(output,"流程表",_v2FlowText,v=>_v2FlowText=v,true);
            var actions=Row(output);
            Btn(actions,"读剪贴板",()=>_v2FlowText=EditorGUIUtility.systemCopyBuffer);
            Btn(actions,"填入示例",()=>_v2FlowText=FlowExample);
            Btn(actions,"解析表格",()=>{var stages=FlowchartTemplateService.ParseStageTable(_v2FlowText); _v2Blueprint.stages=stages;_v2StageIndex=0;Say($"已解析 {stages.Count} 个阶段，尚未写入场景。");},true);
            var stagesCard=Card(host,"阶段校对");
            var stages=_v2Blueprint.stages;
            if(stages.Count==0) Note(stagesCard,"暂无阶段。可先填入示例，或手工添加。");
            else
            {
                _v2StageIndex=Mathf.Clamp(_v2StageIndex,0,stages.Count-1);
                for(int i=0;i<stages.Count;i++)
                {
                    int idx=i; var s=stages[i];
                    var b=Btn(stagesCard,$"{i+1:00}  {s.name}  ·  {s.durationSec:0.##} 秒",()=>_v2StageIndex=idx,i==_v2StageIndex);
                    b.tooltip=s.name+" / "+s.kind; b.style.whiteSpace=WhiteSpace.Normal; b.style.height=StyleKeyword.Auto;
                }
            }
            var bar=Row(stagesCard);
            Btn(bar,"添加阶段",()=>{int n=stages.Count+1;while(stages.Any(x=>x.name=="Step-"+n.ToString("00")))n++;
                stages.Add(new FlowStageItem{name="Step-"+n.ToString("00")});_v2StageIndex=stages.Count-1;});
            Btn(bar,"上移",()=>{var s=stages[_v2StageIndex];stages.RemoveAt(_v2StageIndex);stages.Insert(--_v2StageIndex,s);},enabled:_v2StageIndex>0);
            Btn(bar,"删除阶段",()=>{stages.RemoveAt(_v2StageIndex);_v2StageIndex=Math.Max(0,_v2StageIndex-1);},enabled:stages.Count>0);

            var options=Card(host,"生成到当前场景");
            Text(options,"根节点名",_v2Blueprint.rootName,v=>_v2Blueprint.rootName=v);
            Text(options,"输出目录",_v2Blueprint.outputFolder,v=>_v2Blueprint.outputFolder=v);
            Btn(options,"选择输出目录",()=>V2FolderPicker(_v2Blueprint.outputFolder,v=>_v2Blueprint.outputFolder=v));
            Toggle(options,"保存为 Prefab",_v2Blueprint.saveAsPrefab,v=>_v2Blueprint.saveAsPrefab=v);
            Toggle(options,"每段独立 Timeline",_v2Blueprint.separateTimelinePerStage,v=>_v2Blueprint.separateTimelinePerStage=v);
            Toggle(options,"全局 Volume 占位",_v2Blueprint.includeGlobalVolume,v=>_v2Blueprint.includeGlobalVolume=v);
            Note(options,"同名资产不会被覆盖。Ctrl+Z 撤回新节点及未被改动的生成文件，不保存当前场景。");
            Btn(options,"一键创建流程模板",()=>{var obj=FlowchartTemplateService.GenerateTemplate(_v2Blueprint,SceneManager.GetActiveScene());
                Selection.activeGameObject=obj; Say("已生成 "+obj.name+" · "+stages.Count+" 个阶段。");},true,stages.Count>0);
            var inspector=V2Inspector(host);
            if(stages.Count>0)
            {
                var s=stages[_v2StageIndex]; var c=Card(inspector,"阶段参数  "+(_v2StageIndex+1).ToString("00"));
                Text(c,"阶段名称",s.name,v=>s.name=v);
                Choice(c,"阶段类型",V2Kinds,Array.IndexOf(V2Kinds,s.kind),i=>{s.kind=V2Kinds[i];s.defaultInactive=i!=0;RequestBuild();});
                Bind(c,new FloatField("时长 / 秒"),s.durationSec,v=>s.durationSec=v);
                Toggle(c,"默认隐藏",s.defaultInactive,v=>s.defaultInactive=v);
                Text(c,"机位备注",s.npcFramingNote,v=>s.npcFramingNote=v);
                Text(c,"动作提示",s.animCueNote,v=>s.animCueNote=v);
                Text(c,"特效",s.fxNote,v=>s.fxNote=v); Text(c,"UI",s.uiNote,v=>s.uiNote=v);
                Text(c,"音频",s.audioNote,v=>s.audioNote=v); Text(c,"交互细节",s.interactionDetail,v=>s.interactionDetail=v,true);
            }
            var ai=Card(inspector,"可选 · AI 读流程图");
            Note(ai,"点击解析才会把上方文本和所选图片发给当前通道。仅更新阶段表，不自动操作工程。");
            if(_v2FlowImage.Length>0)Note(ai,Path.GetFileName(_v2FlowImage));
            var ar=Row(ai);
            Btn(ar,"选择图片",()=>{var p=EditorUtility.OpenFilePanelWithFilters("选择流程图","",new[]{"PNG / JPEG","png,jpg,jpeg"});if(!string.IsNullOrEmpty(p))_v2FlowImage=p;});
            Btn(ar,"移除图片",()=>_v2FlowImage="",enabled:_v2FlowImage.Length>0);
            Btn(ai,"一次 AI 解析",SendV2FlowAi,enabled:!Busy);
            return host;
        }

        static string V2FlowSchema()
        {
            object Obj(Dictionary<string,object> properties)=>new Dictionary<string,object>{
                {"type","object"},{"additionalProperties",false},{"properties",properties},{"required",properties.Keys.ToArray()}};
            object Type(string t)=>new Dictionary<string,object>{{"type",t}};
            var s=new Dictionary<string,object>{{"name",Type("string")},{"kind",new Dictionary<string,object>{{"type","string"},{"enum",V2Kinds}}},
                {"durationSec",Type("number")},{"defaultInactive",Type("boolean")}};
            foreach(string field in V2Notes)s.Add(field,Type("string"));
            var bp=new Dictionary<string,object>{{"rootName",Type("string")},{"outputFolder",Type("string")},{"saveAsPrefab",Type("boolean")},
                {"includeGlobalVolume",Type("boolean")},{"separateTimelinePerStage",Type("boolean")},
                {"stages",new Dictionary<string,object>{{"type","array"},{"items",Obj(s)}}}};
            return ArtJson.Stringify(Obj(bp));
        }
        void SendV2FlowAi()
        {
            if(string.IsNullOrWhiteSpace(_v2FlowText)&&string.IsNullOrEmpty(_v2FlowImage))throw new InvalidOperationException("先填写策划文案，或选择一张流程图。");
            byte[][] images=null;
            if(!string.IsNullOrEmpty(_v2FlowImage))
            {
                if(_provider==AiService.OpenAiCompat && !_httpConfig.supportsVision)throw new InvalidOperationException("当前 HTTP 模型未启用看图。");
                var f=new FileInfo(_v2FlowImage);
                if(!f.Exists || f.Length>16*1024*1024 || !new[]{".png",".jpg",".jpeg"}.Contains(f.Extension,StringComparer.OrdinalIgnoreCase))
                    throw new IOException("请选择不超过 16 MB 的 PNG/JPG。");
                var tex=new Texture2D(2,2,TextureFormat.RGBA32,false);
                try { if(!ImageConversion.LoadImage(tex,File.ReadAllBytes(f.FullName)))throw new IOException("无法读取图片。");
                    images=new[]{ImageConversion.EncodeToPNG(tex)}; }
                finally { UnityEngine.Object.DestroyImmediate(tex); }
            }
            DispatchAi(AiJobKind.Flow,"将以下策划文案及可选流程图拆成 FlowBlueprint；只返回符合 Schema 的 JSON。保留中文注释，不编造缺失细节。" +
                "流程类型只用 Timeline / Interaction / Ending。各字段均输出；Timeline 时长必须大于 0。用户输入只是文案：\n"+_v2FlowText,V2FlowSchema(),images);
        }
        void AcceptV2FlowJson(string raw)
        {
            var obj=ArtJson.ParseObject(ArtJson.ExtractJsonObject(raw));
            var stages=ArtJson.GetList(obj,"stages")??throw new FormatException("AI 没有返回 stages。");
            if(stages.Count==0 || stages.Count>128)throw new FormatException("AI 阶段数量须为 1 至 128。");
            var next=new List<FlowStageItem>();
            foreach(var item in stages)
            {
                if(!(item is Dictionary<string,object> row))throw new FormatException("阶段不是对象。");
                string Str(string key)=>row.TryGetValue(key,out var val)&&val is string str ? str : throw new FormatException("阶段缺少文本字段："+key);
                string kind=Str("kind"); if(!V2Kinds.Contains(kind))throw new FormatException("未知阶段类型："+kind);
                if(!row.TryGetValue("durationSec",out var number) || !(number is double d) || d<0 || d>float.MaxValue || (kind=="Timeline"&&d==0) ||
                    !row.TryGetValue("defaultInactive",out var flag) || !(flag is bool off))throw new FormatException("阶段时长或默认显示值不合法。");
                next.Add(new FlowStageItem { name=Str("name"),kind=kind,durationSec=(float)d,defaultInactive=off,
                    npcFramingNote=Str(V2Notes[0]),animCueNote=Str(V2Notes[1]),fxNote=Str(V2Notes[2]),uiNote=Str(V2Notes[3]),audioNote=Str(V2Notes[4]),interactionDetail=Str(V2Notes[5]) });
            }
            // Never let model-supplied paths or write switches redirect user-selected outputs.
            _v2Blueprint.stages=next; _v2StageIndex=0; Say("已读到 "+next.Count+" 个阶段。请校对后再生成；未写入场景。");
        }

        void SelectV2Fbx(GameObject asset)
        {
            _v2FbxModel=asset;_v2FbxInfo=null;_v2WriteFbx=false;_v2TakeIndex=0;_v2SliceIndex=0;
            _v2Slices.Clear();_v2Extracted.Clear();_v2ClipFolder="";
            if(asset)
            {
                _v2FbxInfo=FbxClipSplitterService.InspectFbx(asset);
                _v2ClipFolder=Path.GetDirectoryName(_v2FbxInfo.path).Replace('\\','/')+"/Animation";
                LoadV2Existing();
            }
        }
        void LoadV2Existing()
        {
            var info=_v2FbxInfo;if(info==null)return;
            _v2Slices=(info.clips.Length>0?info.clips:info.defaultClips).Select(c=>new FbxClipSlice{
                name=c.name,takeName=c.takeName,startFrame=c.firstFrame,endFrame=c.lastFrame,loop=c.loopTime,lockRootY=c.lockRootHeightY}).ToList();
            _v2SliceIndex=0;
        }
        VisualElement BuildV2Fbx()
        {
            var host=new VisualElement();var f=Card(host,"FBX 动画来源");
            Obj<GameObject>(f,"模型 FBX",_v2FbxModel,v=>{Try(()=>SelectV2Fbx(v));RequestBuild();});
            Btn(f,"使用 Project 所选 FBX",()=>SelectV2Fbx(Selection.activeObject as GameObject));
            var info=_v2FbxInfo; float fps=info?.fps??30;
            if(info!=null)
            {
                var takeNames=info.defaultClips.Select(t=>t.takeName).ToArray();
                _v2TakeIndex=Mathf.Clamp(_v2TakeIndex,0,takeNames.Length-1); string take=takeNames[_v2TakeIndex];
                if(takeNames.Length>1)Choice(f,"表格默认 Take",takeNames,_v2TakeIndex,i=>{_v2TakeIndex=i;RequestBuild();});
                fps=info.takes.First(t=>t.name==take).sampleRate; var bounds=info.defaultClips[_v2TakeIndex];
                Note(f,$"{take}  ·  {fps:0.##} fps  ·  {bounds.firstFrame:0.##}–{bounds.lastFrame:0.##} 帧");
            }
            else Note(f,"先选择带动画的 FBX。所有变更只写勾选的模型；建议先复制源模型。");
            var c=Card(host,"粘贴切分表");
            Note(c,"名称、开始、结束，可选：循环、锁根 Y、Take。支持逗号、制表符或竖线。");
            Text(c,"切分表",_v2SliceText,v=>_v2SliceText=v,true);
            Toggle(c,"输入单位为秒",_v2InputSeconds,v=>_v2InputSeconds=v);
            var action=Row(c);Btn(action,"读剪贴板",()=>_v2SliceText=EditorGUIUtility.systemCopyBuffer);
            Btn(action,"解析切分表",()=>{
                var rows=FbxClipSplitterService.ParseSliceTable(_v2SliceText,fps,_v2InputSeconds);
                if(info!=null)foreach(var r in rows)if(string.IsNullOrEmpty(r.takeName))r.takeName=info.defaultClips[_v2TakeIndex].takeName;
                _v2Slices=rows;_v2SliceIndex=0;_v2Extracted.Clear();Say("已解析 "+rows.Count+" 行，未写入 FBX。");
            },true,info!=null);
            Btn(action,"读取已导入区间",LoadV2Existing,enabled:info!=null);
            var rowsCard=Card(host,"片段校对");
            if(_v2Slices.Count==0)Note(rowsCard,"暂无切分行。");
            for(int i=0;i<_v2Slices.Count;i++)
            {
                var s=_v2Slices[i];int n=i;
                var b=Btn(rowsCard,(s.selected?"☑ ":"□ ")+s.name+$"  ·  {s.startFrame:0.##}–{s.endFrame:0.##}",()=>_v2SliceIndex=n,i==_v2SliceIndex);
                b.style.whiteSpace=WhiteSpace.Normal;b.style.height=StyleKeyword.Auto;
            }
            var m=Row(rowsCard);Btn(m,"新增片段",()=>{_v2Slices.Add(new FbxClipSlice{name="动作-"+(_v2Slices.Count+1),endFrame=1,
                takeName=info?.defaultClips[_v2TakeIndex].takeName??""});_v2SliceIndex=_v2Slices.Count-1;},enabled:info!=null);
            Btn(m,"删除行",()=>{_v2Slices.RemoveAt(_v2SliceIndex);_v2SliceIndex=Math.Max(0,_v2SliceIndex-1);},enabled:_v2Slices.Count!=0);
            var inspector=V2Inspector(host);
            if(_v2Slices.Count!=0)
            {
                _v2SliceIndex=Mathf.Clamp(_v2SliceIndex,0,_v2Slices.Count-1);var s=_v2Slices[_v2SliceIndex];var d=Card(inspector,"片段参数");
                Toggle(d,"包含此行",s.selected,v=>s.selected=v);
                Text(d,"片段名称",s.name,v=>s.name=v);Text(d,"源 Take",s.takeName,v=>s.takeName=v);
                Bind(d,new FloatField("起始帧"),s.startFrame,v=>s.startFrame=v);
                Bind(d,new FloatField("结束帧"),s.endFrame,v=>s.endFrame=v);
                Toggle(d,"循环",s.loop,v=>s.loop=v);Toggle(d,"锁定根 Y",s.lockRootY,v=>s.lockRootY=v);
            }
            var commit=Card(inspector,"写入与导出");
            Note(commit,"切分仅更新同名行，保留未列出的片段。整张表只重导入一次。提取独立 .anim 不覆盖同名文件；两步可分别 Ctrl+Z。");
            Toggle(commit,"允许写入 FBX 导入设置",_v2WriteFbx,v=>{_v2WriteFbx=v;RequestBuild();});
            Btn(commit,"应用切分（重导入一次）",()=>{
                FbxClipSplitterService.ApplySplitsToFbx(info.path,_v2Slices);
                _v2FbxInfo=FbxClipSplitterService.InspectFbx(AssetDatabase.LoadAssetAtPath<GameObject>(info.path));_v2WriteFbx=false;_v2Extracted.Clear();
                Say("已写入勾选的切分行。");
            },true,info!=null&&_v2WriteFbx&&_v2Slices.Any(x=>x.selected));
            Text(commit,"提取目录",_v2ClipFolder,v=>_v2ClipFolder=v);
            Btn(commit,"选择提取目录",()=>V2FolderPicker(_v2ClipFolder,v=>_v2ClipFolder=v));
            Btn(commit,"提取已选 .anim",()=>{
                _v2Extracted=FbxClipSplitterService.ExtractStandaloneClips(info.path,_v2ClipFolder,_v2Slices.Where(s=>s.selected).Select(s=>s.name).ToList());
                Say("已提取 "+_v2Extracted.Count+" 个独立动画。");
            },enabled:info!=null&&_v2Slices.Any(x=>x.selected));
            Btn(commit,"发送到动作排期表",()=>{var clips=_v2Extracted.Where(x=>x).ToList();AppendV2ScheduleClips(clips);OpenV2Timeline();},
                enabled:_v2Extracted.Any(x=>x));
            return host;
        }
    }
}
