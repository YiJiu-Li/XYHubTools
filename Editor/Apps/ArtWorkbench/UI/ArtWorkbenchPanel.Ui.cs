using UnityEditor.UIElements;
using UnityEngine.UIElements;
using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Graphic = UnityEngine.UI.Graphic;

namespace Framework.XYEditor.ArtWorkbench
{
    public sealed partial class ArtWorkbenchPanel
    {
        Canvas _activeCanvas;
        string _uiPrompt = "";
        string _uiLastDiff = "";
        string _quickUiName = "UI_Panel";
        string _quickUiText = "标题文本";

        Canvas ResolveCanvas()
        {
            if (_activeCanvas && _activeCanvas.gameObject.scene == SceneManager.GetActiveScene()) return _activeCanvas;
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded) return null;
            _activeCanvas = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Canvas>(true)).FirstOrDefault();
            return _activeCanvas;
        }

        void StartUiAi()
        {
            if (string.IsNullOrWhiteSpace(_uiPrompt))
                throw new InvalidOperationException("请先描述想要生成的 UI 布局、样式和文字内容。");
            var canvas = ResolveCanvas();
            byte[] sceneImg = TryCaptureCurrentSceneImage();
            string prompt = UiBuilderService.BuildAiPrompt(canvas, _uiPrompt.Trim(), _ctx.BuildSceneBrief(),
                _chatHistory.RecentContext("Ui"), sceneImg != null);
            DispatchAi(AiJobKind.Ui, prompt, UiBuilderService.Schema, sceneImg != null ? new[] { sceneImg } : null);
        }

        void OnUiAiReply(string json)
        {
            var created = UiBuilderService.ApplyAiPlan(ResolveCanvas(), json, out string summary, out string diff);
            _activeCanvas = created ? created.GetComponentInParent<Canvas>() : ResolveCanvas();
            _uiLastDiff = diff;
            _chatHistory.Add("Ui", NameOf(_provider), _uiPrompt.Trim(), summary, diff, true);
            _uiPrompt = "";
            Say("AI 已生成 UI 结构（可 Ctrl+Z 一键撤销）：" + summary);
        }

        void BuildCanvas(VisualElement host)
        {
            var c=Card(host,"画布与快速搭建");var canvas=ResolveCanvas();
            if(!canvas)Btn(c,"创建标准 1080p Canvas",()=>{_activeCanvas=UiBuilderService.EnsureCanvas(SceneManager.GetActiveScene());Say("已创建 UI_Canvas 与 EventSystem。");},true);
            else Btn(c,"选中 Canvas · "+canvas.name,()=>Selection.activeGameObject=canvas.gameObject);
            Text(c,"对象名称",_quickUiName,v=>_quickUiName=v);Text(c,"显示文字",_quickUiText,v=>_quickUiText=v);
            var row=Row(c);string[] kinds={"Panel","Image","Text","Button","HorizontalGroup","VerticalGroup"};string[] names={"面板","图片","文本","按钮","横排组","竖排组"};
            for(int i=0;i<kinds.Length;i++){
                var k=kinds[i];Btn(row,"+ "+names[i],()=>{
                    Transform parent=Selection.activeTransform is RectTransform r?r:(canvas?canvas.transform:null);
                    var go=UiBuilderService.CreateNode(parent,_quickUiName,k,"center",0,0,k=="Button"?220:420,k=="Button"?64:120,k=="Button"?"#1E6F5CE6":"#141C24CC",_quickUiText,"#F4F7FAFF",28);
                    Selection.activeGameObject=go;_activeCanvas=go.GetComponentInParent<Canvas>();Say("已创建："+go.name);
                });
            }
            if(Selection.activeTransform is RectTransform rt){
                c=Card(host,"选中 UI · "+rt.name);
                var actRow=Row(c);
                Btn(actRow,"添加 Timeline 淡入淡出轨",()=>{if(_board==null)ReadActiveScene();RecordHistory();
                    if(!rt.GetComponent<CanvasGroup>())Undo.AddComponent<CanvasGroup>(rt.gameObject);
                    FinishAdd(_board.Add(rt,Kind.Animation,motionMode:MotionChannelMode.CanvasGroupAlpha));});
                if(rt.GetComponent<Canvas>()==null)
                    Btn(actRow,"删除节点",()=>{var parent=rt.parent;Undo.DestroyObjectImmediate(rt.gameObject);if(parent)Selection.activeTransform=parent;Say("已删除 UI 节点（可 Ctrl+Z 撤销）。");});
                row=Row(c);
                string[] anchors={"top-left","top","top-right","center","bottom-left","bottom","bottom-right","stretch"};
                string[] labels={"左上","顶部","右上","居中","左下","底部","右下","铺满"};
                for(int i=0;i<anchors.Length;i++){var a=anchors[i];Btn(row,labels[i],()=>Change(rt,"修改 UI 锚点",()=>UiBuilderService.ApplyAnchor(rt,a)));}
                Bind(c,new Vector2Field("偏移坐标"),rt.anchoredPosition,(Vector2 v)=>Change(rt,"调整 UI 坐标",()=>rt.anchoredPosition=v));
                Bind(c,new Vector2Field("宽高尺寸"),rt.sizeDelta,(Vector2 v)=>Change(rt,"调整 UI 尺寸",()=>rt.sizeDelta=v));
                var textComp=UiBuilderService.FindTextComponent(rt.gameObject);
                if(textComp){
                    Text(c,"文本内容",UiBuilderService.GetTextContent(textComp),v=>Change(textComp,"修改 UI 文本",()=>UiBuilderService.SetTextContent(textComp,v)));
                    Slide(c,"字号",UiBuilderService.GetTextFontSize(textComp),10,120,v=>Change(textComp,"修改字号",()=>UiBuilderService.SetTextFontSize(textComp,v)));
                    if(UiBuilderService.TmpFontAssetType!=null && !(textComp is UnityEngine.UI.Text)){
                        var ff=new ObjectField("TMP 字体"){objectType=UiBuilderService.TmpFontAssetType,allowSceneObjects=false,value=UiBuilderService.GetTmpFont(textComp)};
                        ff.RegisterValueChangedCallback(e=>Change(textComp,"替换 TMP 字体",()=>UiBuilderService.SetTmpFont(textComp,e.newValue)));
                        Add(c,ff);
                    }
                }
                var imgComp=rt.GetComponent<UnityEngine.UI.Image>();
                if(imgComp)Obj(c,"图片 Sprite",imgComp.sprite,(Sprite v)=>Change(imgComp,"替换 UI 贴图",()=>imgComp.sprite=v));
                var graphic=rt.GetComponent<Graphic>();if(graphic)Add(c,XYUIToolkit.CreateColorField("图形颜色",graphic.color,v=>Change(graphic,"调整 UI 颜色",()=>graphic.color=v)));
                var group=rt.GetComponent<CanvasGroup>();if(group)Slide(c,"整体透明",group.alpha,0,1,v=>Change(group,"调整 CanvasGroup 透明",()=>group.alpha=v));
            }
            c=Card(host,canvas?"画布层级 · "+canvas.name:"当前场景暂无 Canvas");
            if(canvas)BuildTree(c,canvas.transform,0);else Note(c,"可手动创建 Canvas 或在右侧用自然语言生成布局。");
        }
        readonly System.Collections.Generic.HashSet<int> _foldedNodes=new System.Collections.Generic.HashSet<int>();
        void BuildTree(VisualElement p,Transform node,int level)
        {
            var r=Row(p);r.style.marginLeft=Mathf.Min(level,16)*9;
            int id=node.GetInstanceID();bool collapsed=_foldedNodes.Contains(id);
            if(node.childCount>0)Btn(r,collapsed?"▸":"▾",()=>{if(collapsed)_foldedNodes.Remove(id);else _foldedNodes.Add(id);});
            Btn(r,node.name,()=>{Selection.activeGameObject=node.gameObject;EditorGUIUtility.PingObject(node.gameObject);},Selection.activeTransform==node);
            if(node is RectTransform rt)Note(r,$"{rt.rect.width:0}×{rt.rect.height:0}");
            if(!collapsed)for(int i=0;i<node.childCount;i++)BuildTree(p,node.GetChild(i),level+1);
        }
        void BuildUiInspector(VisualElement host)
        {
            Prompt(host,"AI 搭建 UI 界面",_uiPrompt,v=>_uiPrompt=v,new[]{"字幕栏","标题卡"},new[]{"底部居中深蓝半透明字幕栏，宽1100高110，距底40，内含白色32号字幕与跳过按钮。","居中竖排标题组：金色56号主标题「山水清音」，浅灰26号副标题「数字艺术展演」。"},"生成 UI 并选中",StartUiAi);
            if(!string.IsNullOrEmpty(_uiLastDiff))Note(Card(host,"最近一次生成明细"),_uiLastDiff);
        }

    }
}
