using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using UnityEngine.Timeline;

namespace Framework.XYEditor.ArtWorkbench
{
    [Serializable] public sealed class FlowStageItem
    {
        public string name = "Step-01", kind = "Timeline";
        public float durationSec = 5;
        public string npcFramingNote = "", animCueNote = "", fxNote = "", uiNote = "", audioNote = "", interactionDetail = "";
        public bool defaultInactive;
    }

    [Serializable] public sealed class FlowBlueprint
    {
        public string rootName = "PB-zh", outputFolder = "Assets/XYArtWorkbench/Templates";
        public List<FlowStageItem> stages = new List<FlowStageItem>();
        public bool saveAsPrefab = true, includeGlobalVolume = true, separateTimelinePerStage = true;
    }

    internal static class WorkbenchTable
    {
        internal static IEnumerable<(int line, List<string> cells)> Read(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new FormatException("请先粘贴表格。");
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim('\uFEFF');
                if (string.IsNullOrWhiteSpace(line)) continue;
                char sep = line.Contains("\t") ? '\t' : line.Contains("|") && !line.Contains(",") ? '|' : ',';
                var cells = new List<string>(); var cell = new StringBuilder(); bool quoted = false;
                for (int j = 0; j < line.Length; j++)
                {
                    char ch = line[j];
                    if (ch == '"')
                    {
                        if (quoted && j + 1 < line.Length && line[j + 1] == '"') { cell.Append('"'); j++; }
                        else quoted = !quoted;
                    }
                    else if (ch == sep && !quoted) { cells.Add(cell.ToString().Trim()); cell.Clear(); }
                    else cell.Append(ch);
                }
                if (quoted) throw new FormatException($"第 {i+1} 行：引号未闭合。");
                cells.Add(cell.ToString().Trim());
                if (sep == '|' && line.TrimStart().StartsWith("|")) cells.RemoveAt(0);
                if (sep == '|' && cells.Count > 0 && line.TrimEnd().EndsWith("|")) cells.RemoveAt(cells.Count-1);
                if (cells.Count == 0 || cells.All(c => c.Length == 0 || c.Trim('-',':',' ').Length == 0)) continue;
                yield return (i+1, cells);
            }
        }

        internal static bool Number(string s, out float val) => float.TryParse(s, NumberStyles.Float,
            CultureInfo.InvariantCulture, out val) && !float.IsNaN(val) && !float.IsInfinity(val);
        internal static bool Bool(string value)
        {
            switch ((value ?? "").Trim().ToLowerInvariant())
            {
                case "1": case "true": case "yes": case "是": case "开": case "√": return true;
                case "0": case "false": case "no": case "否": case "关": case "": return false;
                default: throw new FormatException("开关应填 true/false、1/0 或 是/否：" + value);
            }
        }
        internal static bool Header(string s) => new[]{"name","名称","名字","阶段","阶段名","阶段名称","片段","片段名","片段名称","动作","动作名","动作名称"}.Contains(s, StringComparer.OrdinalIgnoreCase);
    }

    public static class FlowchartTemplateService
    {
        public static readonly string[] GroupNames = { "角色动画", "粒子特效", "UI", "音频" };

        public static List<FlowStageItem> ParseStageTable(string text)
        {
            var stages = new List<FlowStageItem>();
            foreach (var (line, cells) in WorkbenchTable.Read(text))
            {
                if (stages.Count == 0 && WorkbenchTable.Header(cells[0])) continue;
                if (cells.Count < 3 || cells.Count > 10 || !WorkbenchTable.Number(cells[2], out float seconds))
                    throw new FormatException($"第 {line} 行：请填 名称、类型、秒数（其后可填备注）。");
                string k = Kind(cells[1]);
                var s = new FlowStageItem { name=cells[0], kind=k, durationSec=seconds, defaultInactive=k!="Timeline" };
                string Get(int n) => n < cells.Count ? cells[n] : "";
                if (cells.Count == 4) { if (k=="Interaction") s.interactionDetail=Get(3); else s.animCueNote=Get(3); }
                else { s.npcFramingNote=Get(3); s.animCueNote=Get(4); s.fxNote=Get(5); s.uiNote=Get(6); s.audioNote=Get(7); s.interactionDetail=Get(8); }
                if (cells.Count>9) s.defaultInactive=WorkbenchTable.Bool(Get(9));
                stages.Add(s);
            }
            Validate(new FlowBlueprint { stages=stages });
            return stages;
        }

        static string Kind(string raw)
        {
            switch ((raw ?? "").Trim().ToLowerInvariant())
            {
                case "timeline": case "动画": case "时间线": return "Timeline";
                case "interaction": case "交互": return "Interaction";
                case "ending": case "end": case "结束": return "Ending";
                default: throw new FormatException("未知阶段类型：" + raw + "。请选择 Timeline / Interaction / Ending。");
            }
        }

        static void Validate(FlowBlueprint bp)
        {
            if (bp == null || bp.stages == null || bp.stages.Count == 0 || bp.stages.Count > 128)
                throw new ArgumentException("请提供 1 至 128 个阶段。");
            WorkbenchAssetTransaction.Name(bp.rootName);
            WorkbenchAssetTransaction.Folder(bp.outputFolder);
            var names = new HashSet<string>(new[]{"Ani","Audio","Model","Effect","UI","Directional Light"}, StringComparer.OrdinalIgnoreCase);
            foreach (var s in bp.stages)
            {
                if (s == null) throw new FormatException("存在空白阶段。");
                WorkbenchAssetTransaction.Name(s.name);
                string k=Kind(s.kind), node=k=="Ending" ? "END" : s.name;
                if (string.Equals(node, "END", StringComparison.OrdinalIgnoreCase) && k!="Ending")
                    throw new FormatException("END 是结束节点的保留名。");
                if (!names.Add(node)) throw new FormatException("阶段名称重复或与标准节点冲突：" + node);
                if (float.IsNaN(s.durationSec) || float.IsInfinity(s.durationSec) || s.durationSec < 0 || (k=="Timeline" && s.durationSec<=0))
                    throw new FormatException(s.name + "：时长无效（Timeline 必须大于 0 秒）。");
            }
        }

        public static GameObject GenerateTemplate(FlowBlueprint bp, Scene scene)
        {
            Validate(bp);
            if (EditorApplication.isPlayingOrWillChangePlaymode || !scene.IsValid() || !scene.isLoaded)
                throw new InvalidOperationException("请在已加载的编辑模式场景中生成模板。");
            if (scene.GetRootGameObjects().Any(r=>string.Equals(r.name,bp.rootName,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("场景已有同名根节点，请先更改模板名称。");
            var tx = new WorkbenchAssetTransaction();
            string folder=WorkbenchAssetTransaction.Folder(bp.outputFolder);
            string prefabPath=folder+"/"+bp.rootName+".prefab", commonPath=folder+"/"+bp.rootName+"_Timeline.playable";
            string PathFor(FlowStageItem s) => bp.separateTimelinePerStage ? folder+"/"+bp.rootName+"_"+s.name+".playable" : commonPath;
            var timelineStages=bp.stages.Where(s=>Kind(s.kind)=="Timeline").ToList();
            string[] paths=timelineStages.Select(PathFor).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach(var path in paths) tx.Reserve(path);
            if(bp.saveAsPrefab) tx.Reserve(prefabPath);
            const string label="创建流程模板";
            Undo.IncrementCurrentGroup(); int group=Undo.GetCurrentGroup(); Undo.SetCurrentGroupName(label);
            GameObject root=null; bool registered=false;
            try
            {
                if(paths.Length!=0 || bp.saveAsPrefab) tx.EnsureFolder(folder);
                root=new GameObject(bp.rootName); SceneManager.MoveGameObjectToScene(root,scene);
                GameObject Child(GameObject p, string name)
                { var g=new GameObject(name); g.transform.SetParent(p.transform,false); return g; }
                PlayableDirector Director(GameObject obj)
                { var d=obj.AddComponent<PlayableDirector>(); d.playOnAwake=false; return d; }
                void Speaker(GameObject obj) { var a=obj.AddComponent<AudioSource>(); a.playOnAwake=false; a.spatialBlend=0; }
                var ani=Child(root,"Ani"); var master=Director(ani); Speaker(ani);
                foreach(var n in new[]{"Model","Effect","UI","Audio"}) Child(ani,n);
                var timelines=new Dictionary<string,TimelineAsset>();
                foreach(var s in bp.stages)
                {
                    string k=Kind(s.kind); var node=Child(ani, k=="Ending"?"END":s.name);
                    if(k=="Timeline")
                    {
                        var path=PathFor(s);
                        if(!timelines.TryGetValue(path,out var tl))
                        {
                            tl=ScriptableObject.CreateInstance<TimelineAsset>(); tl.name=Path.GetFileNameWithoutExtension(path);
                            AssetDatabase.CreateAsset(tl,path); tx.Created(path);
                            foreach(var name in GroupNames) tl.CreateTrack<GroupTrack>(null,name);
                            tl.durationMode=TimelineAsset.DurationMode.FixedLength;
                            tl.fixedDuration=bp.separateTimelinePerStage ? s.durationSec : timelineStages.Sum(x=>(double)x.durationSec);
                            EditorUtility.SetDirty(tl); AssetDatabase.SaveAssetIfDirty(tl);
                            timelines.Add(path,tl);
                        }
                        if(!master.playableAsset) master.playableAsset=tl;
                        // Separate directors are inert until explicitly played. Shared mode has exactly one director.
                        if(bp.separateTimelinePerStage) Director(node).playableAsset=tl;
                    }
                    else if(k=="Interaction")
                    { Child(node,"Bth"); Child(node,"Mod"); Child(node,"Scene"); Speaker(node); }
                    else Child(node,"ui-next");
                    node.SetActive(!s.defaultInactive);
                }
                if(!bp.stages.Any(s=>Kind(s.kind)=="Ending")) { var end=Child(ani,"END"); Child(end,"ui-next"); end.SetActive(false); }
                var light=Child(ani,"Directional Light").AddComponent<Light>(); light.type=LightType.Directional;
                light.transform.localRotation=Quaternion.Euler(50,-30,0);
                if(bp.includeGlobalVolume) Child(root,"Global Volume");
                if(bp.saveAsPrefab)
                {
                    var prefab=PrefabUtility.SaveAsPrefabAssetAndConnect(root,prefabPath,InteractionMode.AutomatedAction,out bool ok);
                    if(!ok || !prefab) throw new IOException("创建 Prefab 失败。");
                    tx.Created(prefabPath);
                }
                tx.Commit(label);
                Undo.RegisterCreatedObjectUndo(root,label); registered=true;
                Undo.CollapseUndoOperations(group); EditorSceneManager.MarkSceneDirty(scene);
                NativeTimelineCopilotService.RefreshNativeTimeline(); return root;
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                if(!registered && root) UnityEngine.Object.DestroyImmediate(root);
                tx.Rollback(); throw;
            }
        }
    }

    // Unity does not undo CreateAsset/CreateFolder. Keep exact bytes + GUIDs in editor-session memory.
    // Never delete or overwrite a moved/edited asset, and never remove folders containing other work.
    internal sealed class WorkbenchAssetUndoFlag : ScriptableObject { public bool applied; }

    [InitializeOnLoad]
    internal sealed class WorkbenchAssetTransaction
    {
        sealed class Entry
        {
            public string path, guid; public bool folder;
            public byte[] data, meta, previousMeta;
        }
        readonly List<Entry> entries = new List<Entry>();
        readonly HashSet<string> reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        WorkbenchAssetUndoFlag flag; bool applied;
        static readonly List<WorkbenchAssetTransaction> history = new List<WorkbenchAssetTransaction>();
        static WorkbenchAssetTransaction() { Undo.undoRedoPerformed += Sync; AssemblyReloadEvents.beforeAssemblyReload += Release; }
        static void Release() { foreach(var x in history) if(x.flag) UnityEngine.Object.DestroyImmediate(x.flag); history.Clear(); }

        internal static void Name(string name)
        {
            if(string.IsNullOrWhiteSpace(name) || name.Length>100 || name!=name.Trim() || name.EndsWith(".") ||
               name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || name.IndexOfAny(new[]{'<','>',':','"','/','\\','|','?','*'})>=0 ||
               name.Any(char.IsControl) || name.StartsWith(".") || name.EndsWith("~") || name.EndsWith(".meta",StringComparison.OrdinalIgnoreCase) ||
               System.Text.RegularExpressions.Regex.IsMatch(name,@"^(CON|AUX|PRN|NUL|COM[1-9]|LPT[1-9])(\.|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new ArgumentException("名称无效或含路径保留字符：" + name);
        }
        internal static string Folder(string raw)
        {
            var path=(raw??"").Replace('\\','/').TrimEnd('/');
            var parts=path.Split('/');
            if(parts.Length==0 || parts[0]!="Assets") throw new ArgumentException("输出目录须位于当前工程 Assets 下。");
            string cur="Assets";
            foreach(var part in parts.Skip(1)) { Name(part); cur+="/"+part; if(Directory.Exists(cur) && (File.GetAttributes(cur)&FileAttributes.ReparsePoint)!=0) throw new IOException("不写入链接目录："+cur); }
            return path;
        }
        internal void Reserve(string path)
        {
            Folder(Path.GetDirectoryName(path)); Name(Path.GetFileName(path));
            if(!reserved.Add(path) || File.Exists(path) || Directory.Exists(path) || File.Exists(path+".meta") || AssetDatabase.LoadMainAssetAtPath(path))
                throw new IOException("不会覆盖现有资产，请更名或换目录："+path);
        }
        internal void EnsureFolder(string path)
        {
            path=Folder(path); if(AssetDatabase.IsValidFolder(path)) return;
            var parent=Path.GetDirectoryName(path).Replace('\\','/'); EnsureFolder(parent);
            if(Directory.Exists(path) || File.Exists(path) || File.Exists(path+".meta")) throw new IOException("目录位置已占用："+path);
            string guid=AssetDatabase.CreateFolder(parent,Path.GetFileName(path));
            if(string.IsNullOrEmpty(guid) || AssetDatabase.GUIDToAssetPath(guid)!=path) throw new IOException("无法创建目录："+path);
            entries.Add(new Entry { path=path, guid=guid, folder=true, meta=File.ReadAllBytes(path+".meta") });
        }
        internal void Created(string path)
        {
            string guid=AssetDatabase.AssetPathToGUID(path);
            if(string.IsNullOrEmpty(guid) || !File.Exists(path)) throw new IOException("资产写入未完成："+path);
            entries.Add(new Entry { path=path, guid=guid });
        }
        internal void ImporterChange(string path,byte[] before,byte[] after)
        {
            if(!before.SequenceEqual(after)) entries.Add(new Entry { path=path,guid=AssetDatabase.AssetPathToGUID(path),meta=after,previousMeta=before });
        }
        internal void Commit(string label)
        {
            if(entries.Count==0)return;
            foreach(var e in entries.Where(e=>!e.folder && e.previousMeta==null))
            { e.data=File.ReadAllBytes(e.path); e.meta=File.ReadAllBytes(e.path+".meta"); }
            flag=ScriptableObject.CreateInstance<WorkbenchAssetUndoFlag>(); flag.hideFlags=HideFlags.HideAndDontSave;
            flag.name=label; Undo.RegisterCompleteObjectUndo(flag,label); applied=flag.applied=true; history.Add(this);
        }
        internal void Rollback()
        {
            foreach(var e in entries.AsEnumerable().Reverse()) if(e.previousMeta==null && e.guid==AssetDatabase.AssetPathToGUID(e.path) &&
                (!e.folder || Directory.Exists(e.path) && !Directory.EnumerateFileSystemEntries(e.path).Any())) AssetDatabase.DeleteAsset(e.path);
            if(flag) UnityEngine.Object.DestroyImmediate(flag); history.Remove(this);
        }
        static void Sync()
        {
            // Reverse undo order matters if later actions created files inside an earlier action's folder.
            foreach(var x in history.AsEnumerable().Reverse().Where(x=>x.flag && x.applied && !x.flag.applied).ToArray()) x.Restore(false);
            foreach(var x in history.Where(x=>x.flag && !x.applied && x.flag.applied).ToArray()) x.Restore(true);
        }
        static bool Same(string file,byte[] bytes) => File.Exists(file) && bytes!=null && new FileInfo(file).Length==bytes.Length && File.ReadAllBytes(file).SequenceEqual(bytes);
        void Restore(bool redo)
        {
            applied=redo;
            try
            {
                foreach(var e in redo ? entries.AsEnumerable() : entries.AsEnumerable().Reverse())
                {
                    string p=e.path;
                    if(e.previousMeta!=null)
                    {
                        if(AssetDatabase.AssetPathToGUID(p)==e.guid && Same(p+".meta",redo?e.previousMeta:e.meta))
                        { File.WriteAllBytes(p+".meta", redo?e.meta:e.previousMeta); AssetDatabase.ImportAsset(p,ImportAssetOptions.ForceUpdate|ImportAssetOptions.ForceSynchronousImport); }
                        else Debug.LogWarning("未覆盖已变更的导入设置："+p);
                    }
                    else if(!redo)
                    {
                        if(AssetDatabase.AssetPathToGUID(p)==e.guid && Same(p+".meta",e.meta) &&
                            (e.folder ? Directory.Exists(p)&&!Directory.EnumerateFileSystemEntries(p).Any() : Same(p,e.data))) AssetDatabase.DeleteAsset(p);
                    }
                    else if(!Directory.Exists(p)&&!File.Exists(p)&&!File.Exists(p+".meta")&&
                        Directory.Exists(Path.GetDirectoryName(p))&&(string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(e.guid)) || AssetDatabase.GUIDToAssetPath(e.guid)==p))
                    {
                        if(e.folder) Directory.CreateDirectory(p); else File.WriteAllBytes(p,e.data);
                        File.WriteAllBytes(p+".meta",e.meta); AssetDatabase.ImportAsset(p,ImportAssetOptions.ForceSynchronousImport);
                    }
                }
                NativeTimelineCopilotService.RefreshNativeTimeline();
            }
            catch(Exception ex) { Debug.LogWarning("未完成资产撤销/重做："+ex.Message); }
        }
    }
}
