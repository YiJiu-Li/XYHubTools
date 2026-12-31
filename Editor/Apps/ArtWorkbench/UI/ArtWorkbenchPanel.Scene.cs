using UnityEditor.UIElements;
using UnityEngine.UIElements;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Framework.XYEditor.ArtWorkbench
{
    public sealed partial class ArtWorkbenchPanel
    {
        DefaultAsset _artFolder;
        ArtCatalog _catalog;
        readonly List<string> _excludedGuids = new List<string>();
        readonly Dictionary<string, Texture2D> _cards = new Dictionary<string, Texture2D>();
        readonly Dictionary<string, string> _unreadable = new Dictionary<string, string>();
        int _processedCards;
        bool _forceCapture;

        bool _visionMode = true;
        bool _showInventory = true;
        bool _showMarkers = true;
        bool _rebuildLayout;
        int _maxPlacementCount = 6;
        int _chosenPlacement;
        Transform _layoutFocus;
        string _sceneBrief = "";
        string _catalogSearch = "";
        ArtAssetCategory _catalogFilter = ArtAssetCategory.All;

        ArtCatalog _submittedCatalog;
        LayoutFrame _submittedFrame;
        TimelineBoard _submittedBoard;
        int _submittedLimit;
        bool _submittedVisual;

        string FolderPrefKey => "XYArtWorkbench.ArtFolder." + Hash128.Compute(Application.dataPath);
        static string CardKey(ArtItem a) => a.guid + "_" + a.hash;
        Texture2D CardOf(ArtItem a) => _cards.TryGetValue(CardKey(a), out var c) ? c : null;
        bool MakingCards => _catalog != null && _processedCards < _catalog.items.Count;
        bool UsableForLayout(ArtItem a) => a.placeable && !_excludedGuids.Contains(a.guid) && (!_visionMode || CardOf(a));
        Placement SelectedPlacement => _board?.layout != null && _chosenPlacement >= 0 && _chosenPlacement < _board.layout.placements.Count
            ? _board.layout.placements[_chosenPlacement] : null;

        void RestoreSavedArtFolder()
        {
            string guid = EditorPrefs.GetString(FolderPrefKey, "");
            if (string.IsNullOrEmpty(guid)) return;
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!string.IsNullOrEmpty(path) && AssetDatabase.IsValidFolder(path))
                Try(() => ScanArtFolder(AssetDatabase.LoadAssetAtPath<DefaultAsset>(path)));
        }

        void ClearCards(bool force = false)
        {
            foreach (var tex in _cards.Values) if (tex) Object.DestroyImmediate(tex);
            _cards.Clear();
            _unreadable.Clear();
            _processedCards = 0;
            _forceCapture = force;
        }

        void TickCards()
        {
            if (!MakingCards || _playing || Busy || EditorApplication.isCompiling || EditorApplication.isUpdating
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var item = _catalog.items[_processedCards++];
            if (!item.placeable) { UpdateCard(item); return; }
            string key = CardKey(item);
            try { _cards[key] = VisionCapture.Load(item, _catalog.folderGuid, _forceCapture); }
            catch (Exception ex) { _unreadable[key] = ex.GetBaseException().Message; }
            if (!MakingCards) _forceCapture = false;
            UpdateCard(item);
            _repaint();
        }

        void ScanArtFolder(DefaultAsset folder)
        {
            if (!folder) throw new InvalidOperationException("请先选择 Assets 下的素材文件夹。");
            string path = AssetDatabase.GetAssetPath(folder);
            var lib = ArtCatalog.Scan(path);
            ClearCards();
            _artFolder = folder;
            _catalog = lib;
            _showInventory = true;
            EditorPrefs.SetString(FolderPrefKey, lib.folderGuid);
            Say($"已扫描 {lib.total} 个文件（可摆放 {lib.items.Count} 项，材质/动画/音频 {lib.extraAssets.Count} 项）。");
        }

        void PickArtFolder()
        {
            string start = _artFolder ? Path.GetFullPath(AssetDatabase.GetAssetPath(_artFolder)) : Application.dataPath;
            string path = EditorUtility.OpenFolderPanel("选择美术素材目录（Assets 下）", start, "").Replace('\\', '/');
            if (string.IsNullOrEmpty(path)) return;
            string root = Application.dataPath.TrimEnd('/');
            if (!path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请选择当前工程 Assets 下的目录。");
            ScanArtFolder(AssetDatabase.LoadAssetAtPath<DefaultAsset>("Assets" + path.Substring(root.Length)));
        }

        void StartLayoutAi()
        {
            if (_catalog == null || !_artFolder) throw new InvalidOperationException("请先选择素材文件夹并扫描。");
            if (string.IsNullOrWhiteSpace(_sceneBrief)) throw new InvalidOperationException("请描述想要的场景构图、数量和位置。");
            var scene = SceneManager.GetActiveScene();
            var clean = _board.Clone();
            clean.layout = null;
            clean.Check(allowEmpty: true, requireSavedScene: false);
            _submittedBoard = clean;

            var cam = LayoutFrame.FindCamera(scene);
            var target = _layoutFocus ? _layoutFocus : (_ctx.ActiveObject ? _ctx.ActiveObject.transform : null);
            if (!_layoutFocus && cam && target && cam.WorldToViewportPoint(target.position).z <= cam.nearClipPlane * 1.6f) target = null;
            _submittedFrame = !_rebuildLayout && _board.layout != null && _board.framing != null
                ? _board.framing : LayoutFrame.Capture(cam, target);

            bool useVision = _visionMode && (_provider != AiService.OpenAiCompat || _httpConfig.supportsVision);
            if (useVision && MakingCards) throw new InvalidOperationException("请等待缩略图拍图完成。");
            _submittedVisual = useVision;
            _submittedCatalog = new ArtCatalog
            {
                folderGuid = _catalog.folderGuid,
                items = _catalog.items.Where(UsableForLayout).ToList()
            };
            if (_submittedCatalog.items.Count == 0)
                throw new InvalidOperationException("请至少勾选一项可摆放的模型或特效素材。");

            _submittedLimit = _maxPlacementCount;
            byte[] sceneImg = useVision ? TryCaptureCurrentSceneImage() : null;
            byte[][] images = null;
            if (useVision)
            {
                var selectedCards = _submittedCatalog.items.Select(CardOf).Where(t => t != null).ToList();
                images = VisionSheets.Build(selectedCards, sceneImg);
            }

            string context = _ctx.BuildSceneBrief() + "\n现有画幅为 16:9，保留原有主体，布置新增物件。";
            string prompt = LayoutPlan.Prompt(_submittedCatalog, _sceneBrief.Trim(), context, _maxPlacementCount,
                useVision, sceneImg != null, _rebuildLayout ? null : _board.layout, _chatHistory.RecentContext("Layout"));
            DispatchAi(AiJobKind.Layout, prompt, LayoutPlan.Schema, images);
        }

        void OnLayoutAiReply(string json)
        {
            var result = LayoutPlan.Parse(_submittedCatalog, json, _submittedLimit);
            result.byVision = _submittedVisual;
            var draft = _submittedBoard.Clone();
            draft.layout = result;
            draft.framing = _submittedFrame;
            draft.Check(allowEmpty: true, requireSavedScene: false);

            RecordHistory();
            _board = draft;
            _showInventory = false;
            _chosenPlacement = 0;
            _rebuildLayout = false;
            _chatHistory.Add("Layout", NameOf(_provider), _sceneBrief.Trim(), result.summary,
                $"已规划 {result.placements.Count} 个布景物件：\n" + string.Join("\n", result.placements.Select((p, idx) => $"{idx + 1}. {p.item.name} — {p.reason}")), true);
            _sceneBrief = "";

            var scene = SceneManager.GetActiveScene();
            if (!scene.isDirty && !string.IsNullOrEmpty(scene.path))
            {
                try { RefreshPreview(); } catch { }
            }
            Say($"AI 已生成 {result.placements.Count} 个布景方案，可在画面微调后「直接应用到当前场景」或「另存新版本」。");
        }

        VisualElement _grid;
        readonly Dictionary<string,Image> _thumbs = new Dictionary<string,Image>();
        readonly Dictionary<string,Label> _thumbStates = new Dictionary<string,Label>();
        Label _scanProgress;
        void UpdateCard(ArtItem item)
        {
            if(_grid==null)return;
            if(_thumbs.TryGetValue(item.guid,out var img)) img.image=CardOf(item);
            if(_thumbStates.TryGetValue(item.guid,out var status)){
                status.text=CardOf(item) ? "" : _unreadable.ContainsKey(CardKey(item))?"无缩略图":"拍图中…";
                status.style.display=string.IsNullOrEmpty(status.text)?DisplayStyle.None:DisplayStyle.Flex;
            }
            if(_scanProgress!=null)_scanProgress.text=$"缩略图 {_processedCards}/{_catalog.items.Count}";
        }
        static DefaultAsset DroppedFolder(Object[] refs)=>refs.OfType<DefaultAsset>().FirstOrDefault(o=>AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(o)));
        void BuildScene(VisualElement host)
        {
            var card=Card(host,"场景素材");var row=Row(card);
            int count=_board?.layout?.placements.Count??0;
            if(count==0)_showInventory=true;
            var mode = XYUIToolkit.TabBar(new[] { "素材库", $"AI 布景 ({count})" }, _showInventory ? 0 : 1,
                i => { _showInventory = i == 0; RequestBuild(); });
            mode[1].SetEnabled(count > 0);
            row.Add(mode);
            if(!_showInventory){
                Toggle(card,"画面标号",_showMarkers,v=>{_showMarkers=v;RequestBuild();});
                int i=0;foreach(var p in _board.layout.placements){
                    int index=i++;var r=Row(card);
                    var choice=Btn(r,(index+1).ToString("D2")+" · "+p.item.name,()=>_chosenPlacement=index);
                    choice.AddToClassList("xy-tab");choice.EnableInClassList("xy-selected",_chosenPlacement==index);
                    Btn(r,"定位",()=>PingAsset(p.item.guid),rebuild:false);Note(card,p.reason);
                }return;
            }
            XYUIToolkit.BindDragDrop(card,refs=>!Busy && DroppedFolder(refs)!=null,refs=>{Try(()=>ScanArtFolder(DroppedFolder(refs)));RequestBuild();});
            if(_catalog==null){
                var empty = Add(card, new VisualElement()); empty.AddToClassList("aw-empty-state");
                Note(empty,"选择或拖入 Assets 下的美术素材文件夹，自动扫描模型、特效与材质。");
                Btn(empty,"选择素材文件夹",PickArtFolder,true,!Busy);
                return;
            }
            var search=Add(card,XYUIToolkit.CreateSearchField(_catalogSearch,s=>{_catalogSearch=s;PopulateGrid();}));
            var filters=Row(card); filters.AddToClassList("aw-catalog-filters");
            var category=Choice(filters,"分类",new[]{"全部","预制体","模型","特效","UI","材质","动画","音频"},(int)_catalogFilter,i=>{_catalogFilter=(ArtAssetCategory)i;PopulateGrid();});
            category.AddToClassList("aw-filter-category");
            Btn(filters,"全选",()=>{_excludedGuids.Clear();PopulateGrid();},rebuild:false);
            Btn(filters,"全不选",()=>{_excludedGuids.Clear();_excludedGuids.AddRange(_catalog.items.Select(x=>x.guid));PopulateGrid();},rebuild:false);
            _grid=Row(card);_grid.AddToClassList("aw-grid");
            _grid.RegisterCallback<GeometryChangedEvent>(e => ResizeTiles(e.newRect.width));
            PopulateGrid();
        }
        void PopulateGrid()
        {
            if(_grid==null||_catalog==null)return;
            _grid.Clear();_thumbs.Clear();_thumbStates.Clear();
            var extras=_catalogFilter==ArtAssetCategory.Material||_catalogFilter==ArtAssetCategory.Animation||_catalogFilter==ArtAssetCategory.Audio;
            var source=extras?_catalog.extraAssets:_catalog.items;
            var kw=(_catalogSearch??"").Trim();
            var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in source)
            {
                string n = it.name ?? "";
                nameCounts[n] = nameCounts.TryGetValue(n, out int cnt) ? cnt + 1 : 1;
            }
            foreach(var item in source){
                if(_catalogFilter!=ArtAssetCategory.All && item.category!=_catalogFilter)continue;
                if(kw.Length>0 && (item.name??"").IndexOf(kw,StringComparison.OrdinalIgnoreCase)<0 && (item.hints??"").IndexOf(kw,StringComparison.OrdinalIgnoreCase)<0 && (item.assetPath??"").IndexOf(kw,StringComparison.OrdinalIgnoreCase)<0)continue;
                var c=Card(_grid,null); c.AddToClassList("aw-tile"); c.tooltip=string.IsNullOrEmpty(item.assetPath)?item.name:item.assetPath;
                bool dupName = nameCounts.TryGetValue(item.name ?? "", out int dupCnt) && dupCnt > 1;
                string parentHint = "";
                if (dupName && !string.IsNullOrEmpty(item.assetPath))
                {
                    string dir = Path.GetDirectoryName(item.assetPath)?.Replace('\\', '/');
                    if (!string.IsNullOrEmpty(dir))
                    {
                        var segs = dir.Split('/');
                        parentHint = segs.Length >= 2 ? segs[segs.Length - 2] + "/" + segs[segs.Length - 1] : segs[segs.Length - 1];
                    }
                }
                var thumb=Add(c,new VisualElement()); thumb.AddToClassList("aw-thumb-frame");
                var image=Add(thumb,new Image{image=item.placeable?CardOf(item):AssetPreview.GetMiniTypeThumbnail(typeof(Object)),scaleMode=ScaleMode.ScaleToFit});
                image.AddToClassList("aw-thumb"); image.StretchToParentSize(); image.pickingMode=PickingMode.Ignore;
                var badge=Add(thumb,XYUIToolkit.StatusBadge(item.fx?"FX":item.category==ArtAssetCategory.Ui?"UI":item.placeable?"3D":item.kind));
                badge.AddToClassList("aw-category"); badge.EnableInClassList("aw-category-fx",item.fx);
                if(item.placeable){
                    _thumbs[item.guid]=image;
                    _thumbStates[item.guid]=Add(thumb,new Label(){enableRichText=false});
                    _thumbStates[item.guid].AddToClassList("aw-thumb-state");UpdateCard(item);
                    var include=!_excludedGuids.Contains(item.guid);
                    c.EnableInClassList("aw-tile-excluded",!include);
                    var choose=Toggle(c,item.name,include,v=>{if(v)_excludedGuids.Remove(item.guid);else if(!_excludedGuids.Contains(item.guid))_excludedGuids.Add(item.guid);c.EnableInClassList("aw-tile-excluded",!v);});
                    choose.AddToClassList("aw-asset-name"); choose.tooltip=(string.IsNullOrEmpty(item.assetPath)?item.name:item.assetPath)+" · 加入 AI 素材范围";
                }else {var title=Note(c,item.name);title.AddToClassList("aw-asset-name");}
                if (!string.IsNullOrEmpty(parentHint)) Note(c, parentHint).AddToClassList("xy-description");
                var r=Row(c);r.AddToClassList("aw-tile-actions");Btn(r,"定位",()=>PingAsset(item.guid),rebuild:false);
                if(item.placeable||item.category==ArtAssetCategory.Ui)Btn(r,"放入场景",()=>Say("已放入："+LayoutStage.PlaceSingleDirect(item,_catalog.folderGuid).name));
                else if(item.category==ArtAssetCategory.Material)Btn(r,"调材质",()=>{var m=AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(item.guid));if(m){_ctx.PinnedMaterial=m;_domain=WorkbenchDomain.Material;}});
                else if(item.category==ArtAssetCategory.Animation)Btn(r,"加动画轨",()=>{
                    var clip=AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(item.guid));
                    var target=_ctx.ActiveObject?_ctx.ActiveObject.transform:Selection.activeTransform;
                    if(!target){Say("请先在 Hierarchy 选中要绑定动画的角色或物体。",true);return;}
                    if(clip && _board!=null){RecordHistory();FinishAdd(_board.Add(target,Kind.Animation,clip:clip));}
                });
                else if(item.category==ArtAssetCategory.Audio)Btn(r,"添加音轨",()=>{
                    var clip=AssetDatabase.LoadAssetAtPath<AudioClip>(AssetDatabase.GUIDToAssetPath(item.guid));
                    if(clip && _board!=null){RecordHistory();FinishAdd(_board.Add(null,Kind.Audio,audio:clip));}
                });
            }
            ResizeTiles(_grid.layout.width);
        }
        // Cards are columns sized from the real viewport. No overflow at small Hub widths,
        // and no ragged one-card-per-row waste when the workspace becomes wider.
        void ResizeTiles(float width)
        {
            if(_grid==null||float.IsNaN(width)||width<=0)return;
            const float margins=8f;
            int columns=Mathf.Max(1,Mathf.FloorToInt(width/158f));
            float tileWidth=Mathf.Max(0,Mathf.Floor(width/columns)-margins);
            foreach(var card in _grid.Children())card.style.width=tileWidth;
        }
        void BuildSceneInspector(VisualElement host)
        {
            var c=Card(host,"素材目录与看图");
            var source=Obj(c,"素材目录",_artFolder,(DefaultAsset x)=>{if(x){Try(()=>ScanArtFolder(x));RequestBuild();}});source.SetEnabled(!Busy);
            var r=Row(c);Btn(r,"选目录",PickArtFolder,enabled:!Busy);Btn(r,"重扫",()=>ScanArtFolder(_artFolder),enabled:_artFolder&&!Busy);
            if(_catalog!=null){
                Note(c,_catalog.summary);_scanProgress=Note(c,$"缩略图 {_processedCards}/{_catalog.items.Count}");
                Toggle(c,"看图选材 + 实景反馈",_visionMode,v=>_visionMode=v);
                Btn(c,"重拍缩略图",()=>ClearCards(true),enabled:!Busy);
            }
            c=Card(host,"构图约束");
            if(_board?.layout!=null)Toggle(c,"重新搭景（关闭则继续微调）",_rebuildLayout,v=>_rebuildLayout=v);
            Obj(c,"构图参考",_layoutFocus,(Transform v)=>_layoutFocus=v,true);
            Range(c,"摆放上限",_maxPlacementCount,1,24,v=>_maxPlacementCount=v);c.SetEnabled(!Busy);
            Prompt(host,"AI 视觉搭景",_sceneBrief,s=>_sceneBrief=s,new[]{"示例"},new[]{"保留画面中间主体和清晰留白，在左右两侧放置装饰，远景底部加一层氛围特效。"},"生成 / 继续微调布景",StartLayoutAi);
            var p=SelectedPlacement;
            if(p!=null){
                c=Card(host,$"布景 #{_chosenPlacement+1:D2} · {p.item.name}");Note(c,p.reason);
                Slide(c,"左右位置",p.x,.02f,.98f,v=>Draft(()=>p.x=v));
                Slide(c,"上下位置",p.y,.02f,.98f,v=>Draft(()=>p.y=v));
                Slide(c,"景深倍率",p.depth,.65f,1.6f,v=>Draft(()=>p.depth=v));
                Slide(c,"大小倍率",p.size,.15f,3f,v=>Draft(()=>p.size=v));
                if(p.item.fx)Slide(c,"特效透明",p.opacity,.05f,1f,v=>Draft(()=>p.opacity=v));
                Slide(c,"水平旋转",p.yaw,-180,180,v=>Draft(()=>p.yaw=v));
                Btn(c,"移除此项",()=>Draft(()=>{_board.layout.placements.RemoveAt(_chosenPlacement);if(_board.layout.placements.Count==0){_board.layout=null;_board.framing=null;_showInventory=true;}_chosenPlacement=0;}));
                Outputs(c);
            }
            var activeGo = _ctx.ActiveObject;
            var scene=SceneManager.GetActiveScene();var cam=LayoutFrame.FindCamera(scene);
            if (activeGo && activeGo.scene == scene && !(activeGo.transform is RectTransform))
            {
                var tr = activeGo.transform;
                c = Card(host, "选中物体 · Transform 快调 (Undo)");
                Bind(c, new Vector3Field("位置"), tr.position, (Vector3 v) => Change(tr, "调整位置", () => tr.position = v));
                Bind(c, new Vector3Field("旋转 (°)"), tr.eulerAngles, (Vector3 v) => Change(tr, "调整旋转", () => tr.eulerAngles = v));
                Bind(c, new Vector3Field("缩放"), tr.localScale, (Vector3 v) => Change(tr, "调整缩放", () => tr.localScale = v));
                var qr = Row(c);
                Btn(qr, "接地 (Y=0)", () => Change(tr, "物体接地", () => LayoutStage.GroundToY(activeGo, 0f)));
                if (cam) Btn(qr, "面向相机", () => Change(tr, "面向相机", () =>
                {
                    var d = cam.transform.position - tr.position; d.y = 0f;
                    if (d.sqrMagnitude > 0.001f) tr.rotation = Quaternion.LookRotation(d.normalized, Vector3.up);
                }));
                Btn(qr, "重置旋转", () => Change(tr, "重置旋转", () => tr.rotation = Quaternion.identity));
            }
            c=Card(host,"灯光与相机 · 实时 Undo");
            if(cam)
            {
                Slide(c,"主相机 FOV",cam.fieldOfView,15,90,v=>Change(cam,"调整相机 FOV",()=>cam.fieldOfView=v));
                Add(c,XYUIToolkit.CreateColorField("相机背景色",cam.backgroundColor,v=>Change(cam,"调整背景色",()=>{cam.clearFlags=CameraClearFlags.SolidColor;cam.backgroundColor=v;})));
            }
            var lights=scene.IsValid()&&scene.isLoaded?scene.GetRootGameObjects().SelectMany(x=>x.GetComponentsInChildren<Light>(true)).ToArray():Array.Empty<Light>();
            if(lights.Length>0){
                var mainLight=lights.FirstOrDefault(x=>x.type==LightType.Directional) ?? lights[0];
                Add(c,XYUIToolkit.CreateColorField("主光颜色",mainLight.color,v=>Change(mainLight,"调整主光",()=>mainLight.color=v)));
                Slide(c,"主光强度",mainLight.intensity,0,5,v=>Change(mainLight,"调整主光",()=>mainLight.intensity=v));
                if (lights.Length > 1)
                {
                    var fold = new Foldout { text = $"场景全部光源 ({lights.Length})", value = false };
                    Add(c, fold);
                    for (int li = 0; li < Math.Min(lights.Length, 10); li++)
                    {
                        var l = lights[li];
                        var lr = Row(fold);
                        Toggle(lr, l.gameObject.name, l.enabled && l.gameObject.activeSelf, v => Change(l, "开关光源", () => l.enabled = v));
                        Btn(lr, "定位", () => EditorGUIUtility.PingObject(l.gameObject), rebuild: false);
                        Slide(fold, l.name + " 强度", l.intensity, 0, 5, v => Change(l, "调整光源强度", () => l.intensity = v));
                    }
                }
            }else Note(c,"未检测到光源。");
        }
        static void PingAsset(string guid){var obj=AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(guid));if(obj)EditorGUIUtility.PingObject(obj);}

    }
}
