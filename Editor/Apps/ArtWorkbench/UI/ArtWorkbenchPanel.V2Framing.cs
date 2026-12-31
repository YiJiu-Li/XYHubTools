using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Framework.XYEditor.ArtWorkbench
{
    public sealed partial class ArtWorkbenchPanel
    {
        GameObject _framingOverride;
        Camera _frameCamera;
        Canvas _pointCanvas;
        float _targetRatio=.6f, _depth=3, _frameX, _frameY;
        bool _scaleInstead=true, _onGround=true, _turnTowards;
        Label _measureLabel;
        GameObject FramingNpc()
        {
            var active = SceneManager.GetActiveScene();
            if (_framingOverride && _framingOverride.scene == active) return _framingOverride;
            var selected = Selection.activeGameObject;
            return selected && selected.scene == active ? selected : null;
        }
        Camera FramingCamera()
        {
            var s = SceneManager.GetActiveScene();
            return _frameCamera && _frameCamera.gameObject.scene == s ? _frameCamera : LayoutFrame.FindCamera(s);
        }
        void RefreshMeasurementLabel()
        {
            if (_measureLabel == null) return;
            var cam=FramingCamera(); var npc=FramingNpc();
            if(!cam || !npc) { _measureLabel.text="选择一个角色实例和场景相机后即可测量。"; return; }
            try {
                var m=NpcCameraFramingService.MeasureNpc(cam,npc);
                _measureLabel.text=$"占屏高度 {m.screenHeightRatio:P1}   ·   水平 {m.horizontalNormalized:+0.00;-0.00;0}\n" +
                    $"高度 {m.worldHeight:0.###} m   ·   底面 Y {m.minY:0.###} m   ·   视深 {m.distance:0.##} m\n世界中心 {m.center:F2}";
            } catch (Exception ex) { _measureLabel.text=ex.GetBaseException().Message; }
        }

        VisualElement BuildV2Framing()
        {
            var p = new VisualElement(); var c = Card(p,"角色机位 · 16:9 参考画面");
            var npc=FramingNpc(); var cam=FramingCamera();
            Obj(c,"场景相机",cam,(Camera v)=>{_frameCamera=v;RequestBuild();},true);
            Obj(c,"角色根节点",npc,(GameObject v)=>{_framingOverride=v;RefreshMaterialSlotsIfNeeded(true);RequestBuild();},true);
            Btn(c,"跟随当前选择",()=>{_framingOverride=null;RefreshMaterialSlotsIfNeeded(true);},enabled:_framingOverride);
            _measureLabel=Note(c,""); RefreshMeasurementLabel();
            var tune=Card(p,"构图与校准");
            var ratio=Slide(tune,"目标占屏",_targetRatio,.12f,.98f,v=>_targetRatio=v);
            var pre=Row(tune);
            void Preset(string name,float v)=>Btn(pre,name,()=>{_targetRatio=v;ratio.SetValueWithoutNotify(v);}, rebuild:false);
            Preset("特写 80%",.8f); Preset("半身 68%",.68f); Preset("全身 58%",.58f); Preset("远景 40%",.4f);
            Bind(tune,new FloatField("参考距离 (m)"){isDelayed=true},_depth,(float v)=>_depth=v);
            Slide(tune,"水平偏移",_frameX,-1,1,v=>_frameX=v); Slide(tune,"垂直偏移",_frameY,-1,1,v=>_frameY=v);
            Choice(tune,"标定方式",new[]{"固定距离，调整角色缩放","固定缩放，反算角色距离"},_scaleInstead?0:1,i=>_scaleInstead=i==0);
            Toggle(tune,"底面接地 (Y=0)",_onGround,v=>_onGround=v);
            Toggle(tune,"角色朝向相机",_turnTowards,v=>_turnTowards=v);
            Note(tune,"接地优先于垂直偏移；反算距离只移动角色，不会改变其他对象的机位。");
            var run=Row(tune);
            Btn(run,"应用角色构图",()=>{
                var m=NpcCameraFramingService.ApplyFraming(cam,npc,_depth,_frameX,_frameY,_targetRatio,_scaleInstead,_onGround,_turnTowards);
                Say($"已校准为 {m.screenHeightRatio:P2}，可 Ctrl+Z 撤销。");
            },true,cam&&npc);
            Btn(run,"Rokid 参考 · FOV 40°",()=>{
                if(cam.orthographic)throw new InvalidOperationException("请先将相机切换为透视投影。");
                Undo.IncrementCurrentGroup();int g=Undo.GetCurrentGroup();Undo.SetCurrentGroupName("Rokid 相机 FOV");
                Undo.RecordObject(cam,"Rokid 相机 FOV");cam.fieldOfView=40;PrefabUtility.RecordPrefabInstancePropertyModifications(cam);
                Undo.CollapseUndoOperations(g);SceneView.RepaintAll();NativeTimelineCopilotService.RefreshNativeTimeline();Say("当前相机垂直 FOV 已设为 40°。");
            },enabled:cam);
            var b=Row(tune);
            Btn(b,"保存本机书签",()=>{NpcCameraFramingService.SaveBookmark(cam,npc);Say("已保存此相机与角色的机位书签。");},enabled:cam&&npc);
            Btn(b,"恢复书签",()=>{NpcCameraFramingService.RestoreBookmark(cam,npc);Say("已恢复机位与角色构图。");},enabled:NpcCameraFramingService.HasBookmark(cam,npc));

            var mats=Card(_right,"材质副本");
            Note(mats,"一次替换此角色所有渲染槽。同一源材质在模型内部复用一个副本，不改变其他模型。");
            Btn(mats,"克隆整模型材质",()=>{
                var clones=MaterialStudioService.CloneAllMaterialsOnObject(npc);_ctx.PinnedMaterial=null;
                RefreshMaterialSlotsIfNeeded(true);Say($"已克隆 {clones.Length} 个独立材质，可 Ctrl+Z 撤销。");
            },true,npc);
            var templates=Card(_right,"点位 UI 模板");
            if(_pointCanvas && _pointCanvas.gameObject.scene!=SceneManager.GetActiveScene())_pointCanvas=null;
            Obj(templates,"父 Canvas",_pointCanvas,(Canvas v)=>{_pointCanvas=v;RequestBuild();},true);
            Note(templates,"未指定时使用当前场景的 Canvas；没有则新建。不会改写 Prefab 源文件。");
            var choices=Row(templates);
            void Make(string name,Func<Transform, GameObject> create)=>Btn(choices,name,()=>{
                if(_pointCanvas && _pointCanvas.gameObject.scene!=SceneManager.GetActiveScene())throw new InvalidOperationException("请选择活动场景中的 Canvas。");
                var child=create(_pointCanvas ? _pointCanvas.transform : null);
                EditorGUIUtility.PingObject(child);Say("已创建："+child.name);
            });
            Make("标题卡",UiBuilderService.CreateTitleCardTemplate); Make("字幕条",UiBuilderService.CreateSubtitleBarTemplate); Make("下一步",UiBuilderService.CreateNextPromptTemplate);
            BuildMaterials(p);
            return p;
        }
    }
}
