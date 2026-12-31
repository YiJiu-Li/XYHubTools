using UnityEditor.UIElements;
using UnityEngine.UIElements;
using System;
using System.Collections.Generic;
using Framework.XYEditor.Tools;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Framework.XYEditor.ArtWorkbench
{
    public sealed partial class ArtWorkbenchPanel
    {
        List<MaterialSlotRef> _materialSlots = new List<MaterialSlotRef>();
        int _selectedSlotIdx;
        GameObject _lastInspectedGo;
        string _materialPrompt = "";
        MaterialPatchPlan _pendingMatPlan;
        Material _requestedMaterial;
        string _materialLastDiff = "";

        void RefreshMaterialSlotsIfNeeded(bool force = false)
        {
            var go = FramingNpc();
            if (!force && go == _lastInspectedGo) return;
            _lastInspectedGo = go;
            _materialSlots = MaterialStudioService.CollectMaterials(go);
            _selectedSlotIdx = Mathf.Clamp(_selectedSlotIdx, 0, Math.Max(0, _materialSlots.Count - 1));
        }

        Material CurrentEditMaterial
        {
            get
            {
                if (_ctx.PinnedMaterial) return _ctx.PinnedMaterial;
                if (_materialSlots.Count > 0 && _selectedSlotIdx >= 0 && _selectedSlotIdx < _materialSlots.Count)
                    return _materialSlots[_selectedSlotIdx].material;
                return _ctx.ActiveMaterial;
            }
        }

        MaterialSlotRef CurrentSlot =>
            _materialSlots.Count > 0 && _selectedSlotIdx >= 0 && _selectedSlotIdx < _materialSlots.Count
                ? _materialSlots[_selectedSlotIdx] : null;

        void StartMaterialAi()
        {
            var mat = CurrentEditMaterial;
            if (!mat) throw new InvalidOperationException("请先在 Hierarchy 选择模型或在 Project 选择材质。");
            if (string.IsNullOrWhiteSpace(_materialPrompt))
                throw new InvalidOperationException("请描述希望调整的颜色、金属度、粗糙/光滑度、自发光或透明效果。");
            byte[] sceneImg = TryCaptureCurrentSceneImage();
            string prompt = MaterialStudioService.BuildAiPrompt(mat, _materialPrompt.Trim(),
                _ctx.BuildSceneBrief(), _chatHistory.RecentContext("Material"), sceneImg != null);
            _requestedMaterial = mat;
            DispatchAi(AiJobKind.Material, prompt, MaterialStudioService.Schema, sceneImg != null ? new[] { sceneImg } : null);
        }

        void OnMaterialAiReply(string json)
        {
            var mat = _requestedMaterial;
            if (!mat) throw new InvalidOperationException("发起请求时的目标材质已不存在，未应用任何变更。");
            var plan = MaterialStudioService.ParseAiPlan(mat, json);
            _pendingMatPlan = plan;
            string diff = plan.BuildDiffText();
            _chatHistory.Add("Material", NameOf(_provider), _materialPrompt.Trim(), plan.summary, diff, true);
            _materialPrompt = "";
            Say($"AI 已生成 {plan.changes.Count} 项材质参数变更，请在右侧核对新旧值后点击「应用到材质 (Undo)」。");
        }

        void BuildMaterials(VisualElement host)
        {
            RefreshMaterialSlotsIfNeeded();var c=Card(host,"模型与材质工作室");
            Btn(c,"刷新选中模型",()=>RefreshMaterialSlotsIfNeeded(true));var r=Row(c);
            Btn(r,"模型材质导入",()=>XY_EditorHub.OpenAndSelectTool<ModelMaterialImporterTool>(),rebuild:false);
            Btn(r,"透明 / 溶解动画",()=>XY_EditorHub.OpenAndSelectTool<MaterialTransparencyAnimationTool>(),rebuild:false);
            Btn(r,"资源 / Shader 库",()=>XY_EditorHub.OpenAndSelectTool<ShaderLibraryTool>(),rebuild:false);
            Btn(r,"贴图压缩",()=>XY_EditorHub.OpenAndSelectTool<TextureCompressorTool>(),rebuild:false);
            if(_materialSlots.Count>0){
                c=Card(host,"模型材质槽");
                for(int i=0;i<_materialSlots.Count;i++){var n=i;var slot=_materialSlots[i];r=Row(c);
                    Btn(r,slot.displayName,()=>{_ctx.PinnedMaterial=null;_selectedSlotIdx=n;},!_ctx.PinnedMaterial&&n==_selectedSlotIdx);
                    Btn(r,"定位",()=>EditorGUIUtility.PingObject(slot.material),rebuild:false);
                }
            }
            var mat=CurrentEditMaterial;
            if(!mat){Add(host,XYUIToolkit.HelpBox("在 Hierarchy 选中带 Renderer 的模型，或在 Project 中选中材质。"));return;}
            c=Card(host,"编辑材质 · "+mat.name);Note(c,"Shader: "+(mat.shader?mat.shader.name:"无")+"  ·  Render Queue: "+mat.renderQueue);
            Btn(c,"克隆为独立材质",()=>{var slot=CurrentSlot;if(slot?.material!=mat)slot=null;var clone=MaterialStudioService.CloneAsIndependent(slot?.renderer,slot?.slotIndex??-1,mat);
                if(slot==null||_ctx.PinnedMaterial)_ctx.PinnedMaterial=clone;RefreshMaterialSlotsIfNeeded(true);Say("已创建独立材质副本："+clone.name);});
            string cp=MaterialStudioService.FindColorProperty(mat);
            if(cp!=null)Add(c,XYUIToolkit.CreateColorField("主颜色 · "+cp,mat.GetColor(cp),v=>Change(mat,"修改材质主颜色",()=>mat.SetColor(cp,v))));
            void Float(string prop,string title,float max=1){
                if(prop!=null&&mat.HasProperty(prop))Slide(c,title+" · "+prop,mat.GetFloat(prop),0,max,v=>Change(mat,"调整材质属性 "+prop,()=>mat.SetFloat(prop,v)));
            }
            Float("_Metallic","金属度");Float(MaterialStudioService.FindSmoothnessProperty(mat),"光滑度");Float("_Cutoff","透明裁剪");
            if(mat.HasProperty("_EmissionColor")){
                Toggle(c,"启用自发光",mat.IsKeywordEnabled("_EMISSION"),v=>Change(mat,"修改材质自发光",()=>{
                    if(v){mat.EnableKeyword("_EMISSION");mat.globalIlluminationFlags&=~MaterialGlobalIlluminationFlags.EmissiveIsBlack;}
                    else mat.DisableKeyword("_EMISSION");
                }));
                var e=Add(c,XYUIToolkit.CreateColorField("自发光颜色 · HDR",mat.GetColor("_EmissionColor"),v=>Change(mat,"修改材质自发光",()=>mat.SetColor("_EmissionColor",v))));e.hdr=true;e.showAlpha=false;
            }
            var tex=MaterialStudioService.FindMainTexProperty(mat);
            if(tex!=null){
                Bind(c,new Vector2Field("贴图平铺"),mat.GetTextureScale(tex),(Vector2 v)=>Change(mat,"修改贴图平铺",()=>mat.SetTextureScale(tex,v)));
                Bind(c,new Vector2Field("贴图偏移"),mat.GetTextureOffset(tex),(Vector2 v)=>Change(mat,"修改贴图偏移",()=>mat.SetTextureOffset(tex,v)));
            }
            foreach(var prop in new[]{"_Transparency","_OverRall","_DissolveThreshold","_NoiseScale","_NoiseIntensity"})Float(prop,"自定义属性",prop.Contains("Scale")?20:1);
            // 关键修复(D5)：动态枚举当前 Shader 全部可见属性，原生兼容任意 Shader Graph / 特效材质
            if (mat.shader)
            {
                var sh = mat.shader;
                int propCount = sh.GetPropertyCount();
                var dynamicIndices = new List<int>();
                for (int pi = 0; pi < propCount; pi++)
                {
                    var flags = sh.GetPropertyFlags(pi);
                    if ((flags & ShaderPropertyFlags.HideInInspector) != 0 || (flags & ShaderPropertyFlags.PerRendererData) != 0) continue;
                    string pn = sh.GetPropertyName(pi);
                    if (pn.StartsWith("unity_", StringComparison.Ordinal)) continue;
                    dynamicIndices.Add(pi);
                }
                if (dynamicIndices.Count > 0)
                {
                    var allFold = new Foldout { text = $"全部 Shader 属性 ({dynamicIndices.Count})", value = cp == null };
                    Add(c, allFold);

                    foreach (int pi in dynamicIndices)
                    {

                        string pn = sh.GetPropertyName(pi);
                        string desc = sh.GetPropertyDescription(pi);
                        string title = string.IsNullOrWhiteSpace(desc) ? pn : $"{desc} ({pn})";
                        var pt = sh.GetPropertyType(pi);
                        var pflags = sh.GetPropertyFlags(pi);
                        switch (pt)
                        {
                            case ShaderPropertyType.Color:
                                var cf = Add(allFold, XYUIToolkit.CreateColorField(title, mat.GetColor(pn), v => Change(mat, "修改颜色 " + pn, () => mat.SetColor(pn, v))));
                                cf.hdr = (pflags & ShaderPropertyFlags.HDR) != 0;
                                break;
                            case ShaderPropertyType.Range:
                                var limits = sh.GetPropertyRangeLimits(pi);
                                Slide(allFold, title, mat.GetFloat(pn), limits.x, limits.y, v => Change(mat, "调整参数 " + pn, () => mat.SetFloat(pn, v)));
                                break;
                            case ShaderPropertyType.Float:
                                Bind(allFold, new FloatField(title) { isDelayed = true }, mat.GetFloat(pn), (float v) => Change(mat, "调整浮点 " + pn, () => mat.SetFloat(pn, v)));
                                break;
                            case ShaderPropertyType.Vector:
                                Bind(allFold, new Vector4Field(title), mat.GetVector(pn), (Vector4 v) => Change(mat, "调整向量 " + pn, () => mat.SetVector(pn, v)));
                                break;
                            case ShaderPropertyType.Texture:
                                Obj(allFold, title, mat.GetTexture(pn), (Texture v) => Change(mat, "替换贴图 " + pn, () => mat.SetTexture(pn, v)));
                                break;
                        }
                    }
                }
            }

        }
        void BuildMaterialInspector(VisualElement host)
        {
            Prompt(host,"AI 材质调参",_materialPrompt,v=>_materialPrompt=v,new[]{"暗金发光","青玉通透","哑光陶瓷"},
                new[]{"低饱和暗金色，金属度 0.85，光滑度 0.72，微弱暖金 HDR 自发光。","清雅青玉色，光滑度 0.88，低金属度，淡青色自发光。","米白哑光陶瓷，金属度 0，光滑度 0.35，关闭自发光。"},"生成材质调参方案",StartMaterialAi,CurrentEditMaterial);
            if(_pendingMatPlan!=null){
                var c=Card(host,"待审阅 · 旧值 → 新值");Note(c,"目标材质："+(_pendingMatPlan.target?_pendingMatPlan.target.name:"已删除"));Note(c,_pendingMatPlan.BuildDiffText());
                Btn(c,"应用到材质 (Undo)",()=>{_materialLastDiff=MaterialStudioService.ApplyPlanWithUndo(_pendingMatPlan);_pendingMatPlan=null;Say("材质方案已应用，可 Ctrl+Z 撤销。");},true);
                Btn(c,"放弃方案",()=>_pendingMatPlan=null);
            }else if(!string.IsNullOrEmpty(_materialLastDiff))Note(Card(host,"最近已应用变更"),_materialLastDiff);
        }

    }
}
