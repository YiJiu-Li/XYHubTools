using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.ArtWorkbench
{
    [Serializable] public sealed class FbxClipSlice
    {
        public string name = "动作", takeName = "";
        public float startFrame, endFrame;
        public bool loop, lockRootY, selected = true;
    }

    public sealed class FbxInspection
    {
        public string path;
        public ModelImporter importer;
        public ModelImporterClipAnimation[] clips, defaultClips;
        public TakeInfo[] takes;
        public float firstFrame, lastFrame, totalFrames, fps;
        public string defaultTake;
    }

    public static class FbxClipSplitterService
    {
        static ModelImporter Importer(string path)
        {
            if(string.IsNullOrEmpty(path) || !path.EndsWith(".fbx",StringComparison.OrdinalIgnoreCase) ||
                !(AssetImporter.GetAtPath(path) is ModelImporter importer))
                throw new ArgumentException("请选择 Project 面板中的 FBX 模型资产（不是场景实例）。");
            return importer;
        }
        public static FbxInspection InspectFbx(GameObject fbxAsset)
        {
            if(!fbxAsset || !EditorUtility.IsPersistent(fbxAsset)) throw new ArgumentException("请指定 FBX 资产。");
            string path=AssetDatabase.GetAssetPath(fbxAsset); var importer=Importer(path);
            var defs=importer.defaultClipAnimations; var takes=importer.importedTakeInfos; var clips=importer.clipAnimations;
            if(!importer.importAnimation || defs.Length==0 || takes.Length==0)
                throw new InvalidOperationException("FBX 没有可导入的动画 Take，或其 Import Animation 未启用。");
            var source=defs[0]; var take=takes.FirstOrDefault(t=>t.name==source.takeName);
            if(take.sampleRate<=0) throw new InvalidOperationException("无法读取该 Take 的源帧率。");
            return new FbxInspection { path=path,importer=importer,clips=clips,defaultClips=defs,takes=takes,
                firstFrame=source.firstFrame,lastFrame=source.lastFrame,totalFrames=source.lastFrame-source.firstFrame,
                fps=take.sampleRate,defaultTake=source.takeName };
        }

        public static List<FbxClipSlice> ParseSliceTable(string text,float fps,bool inputInSeconds)
        {
            if(!Finite(fps)||fps<=0) throw new ArgumentException("源帧率必须大于 0。");
            var rows=new List<FbxClipSlice>(); var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var (line,cells) in WorkbenchTable.Read(text))
            {
                if(rows.Count==0 && WorkbenchTable.Header(cells[0])) continue;
                if(cells.Count<3 || cells.Count>6 || !WorkbenchTable.Number(cells[1],out var start) || !WorkbenchTable.Number(cells[2],out var end))
                    throw new FormatException($"第 {line} 行：请填 名称、开始、结束，可选 循环、锁定根 Y、Take 名。");
                var r=new FbxClipSlice { name=cells[0],startFrame=inputInSeconds?Mathf.Round(start*fps):start,
                    endFrame=inputInSeconds?Mathf.Round(end*fps):end,loop=cells.Count>3&&WorkbenchTable.Bool(cells[3]),
                    lockRootY=cells.Count>4&&WorkbenchTable.Bool(cells[4]),takeName=cells.Count>5?cells[5]:"" };
                try { Check(r,names); } catch(Exception ex) { throw new FormatException($"第 {line} 行：{ex.Message}",ex); }
                rows.Add(r);
            }
            if(rows.Count==0)throw new FormatException("没有可用的片段行。");
            return rows;
        }
        static bool Finite(float f)=>!float.IsNaN(f)&&!float.IsInfinity(f);
        static void Check(FbxClipSlice r,HashSet<string> names)
        {
            WorkbenchAssetTransaction.Name(r.name);
            if(!names.Add(r.name)) throw new ArgumentException("片段重名："+r.name);
            if(!Finite(r.startFrame)||!Finite(r.endFrame)||r.endFrame<=r.startFrame||r.startFrame<0)
                throw new ArgumentException(r.name+" 的区间无效：开始必须 ≥ 0，结束必须大于开始。");
        }
        public static void ApplySplitsToFbx(string fbxPath,IList<FbxClipSlice> slices)
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("请退出播放模式后再写入 FBX 导入设置。");
            var importer=Importer(fbxPath); WorkbenchAssetTransaction.Folder(Path.GetDirectoryName(fbxPath));
            if(!importer.importAnimation || !AssetDatabase.IsOpenForEdit(fbxPath,StatusQueryOptions.UseCachedIfPossible) ||
                EditorUtility.IsDirty(importer))
                throw new InvalidOperationException("请先在 Inspector 应用或撤销待保存的设置，并确认模型可编辑且已启用动画。");
            var selected=slices?.Where(s=>s!=null && s.selected).ToArray();
            if(selected==null||selected.Length==0) throw new ArgumentException("请至少勾选一行。");
            var defaults=importer.defaultClipAnimations;
            var existing=importer.clipAnimations;
            var result=(existing.Length>0 ? existing : defaults).ToList();
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var r in selected)
            {
                Check(r,names);
                var old=result.FirstOrDefault(x=>string.Equals(x.name,r.name,StringComparison.OrdinalIgnoreCase));
                string take=string.IsNullOrWhiteSpace(r.takeName) ? old?.takeName : r.takeName;
                if(string.IsNullOrEmpty(take) && defaults.Length==1) take=defaults[0].takeName;
                var bounds=defaults.FirstOrDefault(d=>d.takeName==take);
                if(bounds==null)throw new ArgumentException(r.name+"：多 Take FBX 必须指定有效的源 Take。");
                if(r.startFrame<bounds.firstFrame-.001f||r.endFrame>bounds.lastFrame+.001f)
                    throw new ArgumentException($"{r.name} 超出源 Take 帧范围 {bounds.firstFrame:0.##}–{bounds.lastFrame:0.##}。");
                if(old!=null&&old.takeName!=take) throw new ArgumentException(r.name+"：名称已被另一个 Take 使用。");
                // Get a fresh native descriptor for every new slice; do not alias the template or lose mask/root-motion settings.
                var target=old??importer.defaultClipAnimations.First(d=>d.takeName==take);
                target.name=r.name; target.takeName=take; target.firstFrame=r.startFrame; target.lastFrame=r.endFrame;
                target.loopTime=r.loop; target.lockRootHeightY=r.lockRootY;
                if(old==null) result.Add(target);
            }
            if((File.GetAttributes(fbxPath+".meta")&FileAttributes.ReadOnly)!=0) throw new IOException("模型导入设置只读。");
            var before=File.ReadAllBytes(fbxPath+".meta"); const string label="批量拆分 FBX 动画";
            Undo.IncrementCurrentGroup(); int group=Undo.GetCurrentGroup(); Undo.SetCurrentGroupName(label);
            try
            {
                importer.clipAnimations=result.ToArray();
                importer.SaveAndReimport(); // The entire table is submitted in this single import.
                var tx=new WorkbenchAssetTransaction(); tx.ImporterChange(fbxPath,before,File.ReadAllBytes(fbxPath+".meta")); tx.Commit(label);
                Undo.CollapseUndoOperations(group); NativeTimelineCopilotService.RefreshNativeTimeline();
            }
            catch
            {
                File.WriteAllBytes(fbxPath+".meta",before);
                AssetDatabase.ImportAsset(fbxPath,ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
                Undo.RevertAllDownToGroup(group); throw;
            }
        }

        public static List<AnimationClip> ExtractStandaloneClips(string fbxPath,string outputFolder=null,IList<string> filterNames=null)
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("请退出播放模式后再提取动画。");
            Importer(fbxPath);
            var folder=WorkbenchAssetTransaction.Folder(string.IsNullOrWhiteSpace(outputFolder)?
                Path.GetDirectoryName(fbxPath).Replace('\\','/')+"/Animation":outputFolder);
            var all=AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<AnimationClip>()
                .Where(c=>!c.name.StartsWith("__preview__",StringComparison.OrdinalIgnoreCase)).ToArray();
            var clips=filterNames==null ? all : filterNames.Distinct(StringComparer.Ordinal)
                .Select(n=>all.FirstOrDefault(c=>c.name==n)??throw new ArgumentException("尚未导入片段："+n)).ToArray();
            if(clips.Length==0)throw new InvalidOperationException("没有可提取的动画片段。");
            var tx=new WorkbenchAssetTransaction();
            string PathFor(AnimationClip c) { WorkbenchAssetTransaction.Name(c.name); return folder+"/"+c.name+".anim"; }
            foreach(var c in clips) { if(c.empty || c.length<=0)throw new InvalidOperationException("片段没有有效动画："+c.name); tx.Reserve(PathFor(c)); }
            const string label="提取独立动画"; Undo.IncrementCurrentGroup(); int group=Undo.GetCurrentGroup(); Undo.SetCurrentGroupName(label);
            try
            {
                tx.EnsureFolder(folder);
                var result=new List<AnimationClip>();
                foreach(var src in clips)
                {
                    var copy=UnityEngine.Object.Instantiate(src); copy.name=src.name; copy.hideFlags=HideFlags.None;
                    string path=PathFor(src); AssetDatabase.CreateAsset(copy,path); tx.Created(path);
                    AssetDatabase.SaveAssetIfDirty(copy); result.Add(copy);
                }
                tx.Commit(label); Undo.CollapseUndoOperations(group); NativeTimelineCopilotService.RefreshNativeTimeline(); return result;
            }
            catch { tx.Rollback(); Undo.RevertAllDownToGroup(group); throw; }
        }
    }
}
