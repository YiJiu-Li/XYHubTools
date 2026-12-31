using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using UnityEngine.UIElements;

namespace Framework.XYEditor.ArtWorkbench
{
    public sealed partial class ArtWorkbenchPanel
    {
        readonly List<ScheduleRow> _v2Rows = new List<ScheduleRow>();
        Transform _v2Actor;
        AnimationClip _v2Add, _v2Filler;
        AudioClip _v2Voice, _v2Audio;
        GameObject _v2Fx;
        double _v2Blend=.2, _v2Pivot, _v2Delta=1, _v2FxLength=2, _v2Time;
        bool _v2Replace;
        PlayableDirector _v2ReadDirector;
        Transform _v2ReadActor;
        string _v2ReadSignature;
        List<TimelineAuditIssue> _v2Issues;
        PlayableDirector _v2Audited;
        void AppendV2ScheduleClips(IList<AnimationClip> clips)
        {
            double end=_v2Rows.Select(r=>r.start+r.duration).DefaultIfEmpty(0).Max();
            foreach(var c in clips.Where(c=>c))
            {
                var r=new ScheduleRow {clip=c,start=end,duration=Math.Max(1.0/60,c.length)};
                _v2Rows.Add(r); end+=r.duration;
            }
        }
        static void V2Seconds(VisualElement p,string title,double v,Action<double> cb)
            => Bind(p,new DoubleField(title){isDelayed=true},v,cb);

        void V2ReadRows(PlayableDirector dir)
        {
            var read=NativeTimelineCopilotService.ReadCharacterSchedule(dir,_v2Actor);
            _v2Rows.Clear(); _v2Rows.AddRange(read);
            _v2ReadDirector=dir; _v2ReadActor=_v2Actor; _v2ReadSignature=V2Signature(read);
            _v2Replace=true; Say("已从原生轨道读取 "+read.Count+" 行。");
        }
        static string V2Signature(List<ScheduleRow> rows)
        {
            // Avoid writing stale fields over a concurrent native edit. Include every authored playable field.
            var tracks=rows.Select(r=>r.original.GetParentTrack()).Distinct();
            return string.Join("\n",tracks.Select(t=>EditorJsonUtility.ToJson(t)))+"\n"+string.Join("\n",rows.Select(r => {
                return r.clip.GetInstanceID()+"|"+r.original.asset.GetInstanceID()+"|"+
                    EditorJsonUtility.ToJson(r.original.asset);
            }).Distinct());
        }
        void V2RequireCurrent(PlayableDirector shown, bool writing=false)
        {
            if (!shown || shown!=V2Director()) throw new InvalidOperationException("导演上下文已切换，请重新确认后操作。");
            if (!writing) return;
            int others=Resources.FindObjectsOfTypeAll<PlayableDirector>().Count(d=>d && d!=shown &&
                !EditorUtility.IsPersistent(d) && d.gameObject.scene.isLoaded && d.playableAsset==shown.playableAsset);
            if (others>0 && EditorUtility.DisplayDialog("多个导演共用时间轴",
                "还有 "+others+" 个已加载场景导演引用 "+shown.playableAsset.name+"。编辑片段会同时影响它们；如需隔离请先复制时间轴。",
                "取消","明确写入共享时间轴")) throw new InvalidOperationException("已取消，未写入。");
        }
        VisualElement BuildV2Timeline()
        {
            var host=new VisualElement();
            var dir=V2Director(); bool ready=dir && dir.playableAsset is TimelineAsset;
            var edit=Card(host,"动作秒级排期");
            Note(edit,ready ? "目标："+dir.name+" / "+dir.playableAsset.name+"。仅点击写入时更改真实轨道，可 Ctrl+Z。"
                : "先选择场景中绑定 Timeline 的导演，再读取或写入排期。");
            Obj<Transform>(edit,"角色根节点",_v2Actor,v=>{_v2Actor=v;RequestBuild();},true);
            var actions=Row(edit);
            Btn(actions,"使用选中角色",()=>{if (Selection.activeTransform) _v2Actor=Selection.activeTransform;},
                enabled:Selection.activeTransform);
            Btn(actions,"读取角色排期",()=>{V2RequireCurrent(dir);V2ReadRows(dir);},enabled:ready && _v2Actor);
            Obj<AnimationClip>(edit,"添加动作",_v2Add,v=>{_v2Add=v;RequestBuild();});
            Btn(edit,"添加一行",()=>AppendV2ScheduleClips(new[]{_v2Add}),enabled:_v2Add);
            Note(edit,_v2Rows.Count==0 ? "尚无动作行。可直接读取角色现有动作，或从 FBX 拆动画页发送提取结果。" :
                "共 "+_v2Rows.Count+" 行；开始、时长与融合均以秒为单位。");
            for(int i=0;i<_v2Rows.Count;i++)
            {
                var r=_v2Rows[i]; var row=Card(edit,"动作 "+(i+1));
                Obj<AnimationClip>(row,"片段",r.clip,c=>r.clip=c);
                V2Seconds(row,"开始",r.start,v=>r.start=v);
                V2Seconds(row,"时长",r.duration,v=>r.duration=v);
                V2Seconds(row,"淡入 / 融合",r.blendIn,v=>r.blendIn=v);
                Toggle(row,"拉伸至排期时长",r.stretch,v=>r.stretch=v);
                Btn(row,"移除本行",()=>_v2Rows.Remove(r));
            }
            var arrange=Card(host,"排期工具");
            V2Seconds(arrange,"顺排交叠秒数",_v2Blend,v=>_v2Blend=v);
            Btn(arrange,"首尾顺排",()=>NativeTimelineCopilotService.AutoChainRows(_v2Rows,_v2Blend),enabled:_v2Rows.Count>0);
            Obj<AudioClip>(arrange,"配音",_v2Voice,v=>{_v2Voice=v;RequestBuild();});
            Obj<AnimationClip>(arrange,"补齐动作",_v2Filler,v=>_v2Filler=v);
            Btn(arrange,"按配音时长对齐",()=>NativeTimelineCopilotService.FillToAudioDuration(_v2Rows,_v2Voice,_v2Filler),enabled:_v2Voice);
            Toggle(arrange,"替换原轨排期",_v2Replace,v=>_v2Replace=v);
            Note(arrange,"替换会从该角色轨移除表格未保留的片段；不勾选则保留。写入前会检查原轨是否已变化。");
            Btn(arrange,"检查并写入角色轨",()=>
            {
                V2RequireCurrent(dir,true);
                if (_v2ReadSignature!=null && (_v2Actor!=_v2ReadActor || dir!=_v2ReadDirector ||
                    V2Signature(NativeTimelineCopilotService.ReadCharacterSchedule(dir,_v2Actor))!=_v2ReadSignature))
                    throw new InvalidOperationException("导演、角色或原轨已变化。请重新读取以免覆盖他人编辑。");
                var warnings=NativeTimelineCopilotService.ScheduleWarnings(_v2Rows);
                if (warnings.Count>0 && !EditorUtility.DisplayDialog("缩放曲线交叠风险",string.Join("\n",warnings),"仍然写入","取消")) return;
                var existing=NativeTimelineCopilotService.ReadCharacterSchedule(dir,_v2Actor);
                int drop=existing.Count(x=>!_v2Rows.Any(r=>r.original==x.original));
                if (_v2Replace && drop>0 && !EditorUtility.DisplayDialog("替换原轨排期",
                    "将从 "+dir.playableAsset.name+" 中该角色轨移除 "+drop+" 个片段。可 Ctrl+Z，不会自动保存。","替换并写入","取消")) return;
                NativeTimelineCopilotService.ApplyCharacterSchedule(dir,_v2Actor,_v2Rows,_v2Replace);
                V2ReadRows(dir); Say("已写入同一角色轨并刷新原生 Timeline。");
            },true,ready && _v2Actor && _v2Rows.Count>0);

            var transport=Card(_right,"原生播放头与整体平移");
            Note(transport,"按片段开始时间筛选，跨越起点的长片段不移动。");
            V2Seconds(transport,"主播放头（秒）",_v2Time,v=>_v2Time=v);
            var head=Row(transport);
            Btn(head,"读取播放头",()=>
            {
                V2RequireCurrent(dir);
                if (NativeTimelineCopilotService.GetInspectedDirector()!=dir) throw new InvalidOperationException("请先打开该导演的原生 Timeline。");
                _v2Time=NativeTimelineCopilotService.GetMasterTime(); _v2Pivot=NativeTimelineCopilotService.GetInspectedTime();
            },enabled:ready);
            Btn(head,"设置播放头",()=>
            {
                V2RequireCurrent(dir);
                if (NativeTimelineCopilotService.GetInspectedDirector()!=dir) throw new InvalidOperationException("请先打开该导演的原生 Timeline。");
                NativeTimelineCopilotService.SetMasterTime(_v2Time);
            },enabled:ready);
            V2Seconds(transport,"起点（本轨秒数）",_v2Pivot,v=>_v2Pivot=v);
            V2Seconds(transport,"平移量（±秒）",_v2Delta,v=>_v2Delta=v);
            Btn(transport,"平移起点后片段",()=>{V2RequireCurrent(dir,true);
                int n=NativeTimelineCopilotService.ShiftClipsAfter(dir,_v2Pivot,_v2Delta); Say("已平移 "+n+" 个片段。");},enabled:ready);

            var media=Card(_right,"批量特效与音频");
            Note(media,"使用上方起点。在 Hierarchy 多选粒子，或 Project 多选音频；未多选时可指定单项。");
            Obj<GameObject>(media,"场景粒子",_v2Fx,v=>_v2Fx=v,true);
            V2Seconds(media,"特效时长",_v2FxLength,v=>_v2FxLength=v);
            Btn(media,"添加粒子控制轨",()=>
            {
                V2RequireCurrent(dir,true);
                var fx=Selection.gameObjects.Where(g=>g && g.scene==dir.gameObject.scene && g.GetComponentInChildren<ParticleSystem>(true)).ToList();
                if (_v2Fx && !fx.Contains(_v2Fx)) fx.Add(_v2Fx);
                int n=NativeTimelineCopilotService.AddParticleControlTracks(dir,fx,_v2Pivot,_v2FxLength);
                Say("已添加 "+n+" 条粒子控制轨。");
            },enabled:ready);
            Obj<AudioClip>(media,"音频素材",_v2Audio,v=>_v2Audio=v);
            Btn(media,"添加独立音轨",()=>
            {
                V2RequireCurrent(dir,true);
                var sounds=Selection.objects.OfType<AudioClip>().ToList(); if (_v2Audio && !sounds.Contains(_v2Audio)) sounds.Add(_v2Audio);
                int n=NativeTimelineCopilotService.AddAudioTracksSmart(dir,sounds,_v2Pivot);
                Say("已添加 "+n+" 条独立 2D 音轨。");
            },enabled:ready);

            var audit=Card(_right,"Timeline 体检");
            var auditRow=Row(audit);
            Btn(auditRow,"查看问题",()=>{V2RequireCurrent(dir);_v2Issues=NativeTimelineCopilotService.AuditTimeline(dir);_v2Audited=dir;},enabled:ready);
            if(_v2Issues!=null && _v2Audited==dir)
            {
                if(_v2Issues.Count==0) Note(audit,"未发现问题。");
                foreach(var x in _v2Issues) Note(audit,(x.severity=="Error"?"错误":"提醒")+" · "+x.description+
                    (x.canAutoFix?"（可修复）":""));
                Btn(auditRow,"修复安全项",()=>{V2RequireCurrent(dir,true);
                    int n=NativeTimelineCopilotService.AutoFixAuditIssues(dir);
                    _v2Issues=NativeTimelineCopilotService.AuditTimeline(dir); Say("已安全修复 "+n+" 项。");},
                    enabled:ready && _v2Issues.Any(i=>i.canAutoFix));
            }
            return host;
        }
    }
}
