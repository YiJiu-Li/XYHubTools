using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Bridge
{
    public static class AssetPreviewService
    {
        internal static bool AssetPath(string path, bool folder=false)
        {
            return !string.IsNullOrEmpty(path) && (path.StartsWith("Assets/",StringComparison.Ordinal) || (folder && path=="Assets"))
                && !path.Contains("\\") && !path.Contains(":") && !path.Split('/').Any(x=>x=="" || x=="." || x=="..")
                && (!folder || AssetDatabase.IsValidFolder(path));
        }

        public static string Execute(string json)
        {
            try
            {
                var a=FlatJson.Parse(json);
                switch (XyJ.Str(a,"op"))
                {
                    case "get": case "": return Get(a,XyJ.Str(a,"path"));
                    case "batch": return Batch(a,false);
                    case "sheet": return Batch(a,true);
                    case "model": return ModelPreview.Render(XyJ.Str(a,"path"),Mathf.Clamp(XyJ.Int(a,"width",512),64,1024));
                    default: return XyJ.Fail("expected get/batch/sheet/model");
                }
            }
            catch(Exception e) { return XyJ.Fail(e.Message); }
        }

        static readonly Dictionary<string,(string reply,long size,long ticks)> Cache =
            new Dictionary<string,(string,long,long)>();

        static string Get(Dictionary<string,object> a,string input)
        {
            var path=input.Trim().Replace('\\','/');
            if (!AssetPath(path)) return XyJ.Fail("Expected Assets/ path");
            int w=Mathf.Clamp(XyJ.Int(a,"width",256),32,1024);
            int h=Mathf.Clamp(XyJ.Int(a,"height",w),32,1024);
            bool transparent=XyJ.Bool(a,"transparent",false);
            string dir=Path.Combine(BridgeServer.ProjectRoot,"Library","XYPreviews");
            Directory.CreateDirectory(dir);
            if ((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0) return XyJ.Fail("Linked preview folder");
            string id=AssetDatabase.AssetPathToGUID(path,AssetPathToGUIDOptions.OnlyExistingAssets);
            if (string.IsNullOrEmpty(id)) return XyJ.Fail("Missing asset: "+path);
            var stamp=AssetDatabase.GetAssetDependencyHash(path);
            string key=Hash128.Compute("v2/"+path+"/"+id+"/"+stamp+"/"+w+"/"+h+"/"+transparent+"/"+QualitySettings.activeColorSpace).ToString();
            string file=Path.Combine(dir,"preview_"+key+".png");
            var info=new FileInfo(file);
            if (info.Exists && (info.Attributes&FileAttributes.ReparsePoint)!=0) return XyJ.Fail("Linked file");
            if (stamp.isValid && Cache.TryGetValue(key,out var hit) && info.Exists &&
                info.Length==hit.size && info.LastWriteTimeUtc.Ticks==hit.ticks)
                return hit.reply;
            var asset=AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);
            if (!asset) return XyJ.Fail("Asset unavailable: "+path);
            Texture source;
            string kind;
            if (asset is Texture2D texture) { source=texture; kind="texture"; }
            else if (asset is Sprite sprite) { source=sprite.texture; kind="sprite"; }
            else if (asset is Material || asset is GameObject)
            {
                source=AssetPreview.GetAssetPreview(asset);
                kind=asset is Material ? "material" : "prefab";
            }
            else { source=AssetPreview.GetMiniThumbnail(asset); kind="icon"; }
            string prefix="{\"ok\":true,\"assetPath\":"+XyJ.Q(path)+",\"kind\":"+XyJ.Q(kind);
            if (!source) return prefix+",\"pending\":true}";
            var tex=Scale(source,w,h,transparent,out int cw,out int ch);
            byte[] png;
            try { png=tex.EncodeToPNG(); }
            finally { UnityEngine.Object.DestroyImmediate(tex); }
            string temp=file+"."+Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temp,png);
                if (File.Exists(file)) File.Replace(temp,file,null);
                else File.Move(temp,file);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            string result=prefix+",\"pending\":false,\"path\":"+XyJ.Q(file)+",\"width\":"+w+",\"height\":"+h+
                ",\"contentWidth\":"+cw+",\"contentHeight\":"+ch+",\"sourceSize\":\""+source.width+"x"+source.height+
                "\",\"bytes\":"+png.Length+"}";
            info.Refresh();
            if (Cache.Count>=512) Cache.Remove(Cache.Keys.First());
            Cache[key]=("{\"cached\":true,"+result.Substring(1),info.Length,info.LastWriteTimeUtc.Ticks);
            return "{\"cached\":false,"+result.Substring(1);
        }

        static string Batch(Dictionary<string,object> a,bool sheet)
        {
            var inputs=XyJ.Str(a,"paths").Split(',','\n',';').Select(p=>p.Trim()).Where(p=>p.Length!=0).ToArray();
            if (inputs.Length==0) return XyJ.Fail("paths required");
            int max=Mathf.Clamp(XyJ.Int(a,"maxResults",20),1,100);
            int tile=Mathf.Clamp(XyJ.Int(a,"width",128),64,256);
            int cols=Math.Min(4,Math.Min(inputs.Length,max));
            int width=cols*tile,height=0;
            byte[] pixels=null;
            if (sheet)
            {
                max=Math.Min(max,32);
                height=((Math.Min(inputs.Length,max)+cols-1)/cols)*(tile+18);
                pixels=new byte[width*height*4];
                a["width"]=a["height"]=tile;
            }
            var items=new List<string>();
            int pending=0, failed=0;
            foreach (string path in inputs.Take(max))
            {
                string value;
                try { value=Get(a,path); }
                catch(Exception ex) { value=XyJ.Fail(ex.Message); }
                var item=FlatJson.Parse(value);
                string status="ready";
                if (!XyJ.Bool(item,"ok",false))
                {
                    status="failed";
                    failed++;
                    value="{\"assetPath\":"+XyJ.Q(path)+","+value.Substring(1);
                }
                else if (XyJ.Bool(item,"pending",false)) { status="pending"; pending++; }
                int id=items.Count+1;
                if (sheet)
                {
                    int x=items.Count%cols*tile,y=height-(items.Count/cols+1)*(tile+18);
                    if (status=="ready")
                    {
                        var image=new Texture2D(2,2,TextureFormat.RGBA32,false);
                        try
                        {
                            if (!image.LoadImage(File.ReadAllBytes(XyJ.Str(item,"path"))) || image.width!=tile || image.height!=tile)
                                throw new IOException("Invalid preview");
                            // LoadImage chooses its own native pixel format. Normalize channels and
                            // composite transparent sprites on a neutral background for the contact sheet.
                            var data=image.GetPixels32();
                            for (int row=0;row<tile;row++)
                            for (int col=0;col<tile;col++)
                            {
                                var c=data[row*tile+col];
                                int index=((row+y)*width+x+col)*4;
                                int bg=(255-c.a)*41;
                                pixels[index]=(byte)((c.r*c.a+bg)/255);
                                pixels[index+1]=(byte)((c.g*c.a+bg)/255);
                                pixels[index+2]=(byte)((c.b*c.a+bg)/255);
                                pixels[index+3]=255;
                            }
                            value="{\"assetPath\":"+XyJ.Q(path)+"}";
                        }
                        finally { UnityEngine.Object.DestroyImmediate(image); }
                    }
                    ReviewImages.Label(pixels,width,x,y+tile+16,id);
                }
                items.Add("{\"id\":"+id+",\"status\":"+XyJ.Q(status)+","+value.Substring(1));
            }
            string extra=sheet ? ",\"path\":"+XyJ.Q(ReviewImages.Write(Path.Combine(BridgeServer.ProjectRoot,
                "Library","XYPreviews"),"sheet",ReviewImages.Png(pixels,width,height))) : "";
            return "{\"ok\":"+XyJ.B(failed==0)+extra+",\"items\":["+string.Join(",",items)+
                "],\"count\":"+(items.Count-pending-failed)+",\"pending\":"+pending+
                ",\"failed\":"+failed+",\"requested\":"+inputs.Length+",\"truncated\":"+XyJ.B(items.Count<inputs.Length)+"}";
        }

        static Texture2D Scale(Texture src,int w,int h,bool transparent,out int cw,out int ch)
        {
            float factor=Mathf.Min((float)w/src.width,(float)h/src.height);
            cw=Mathf.Clamp(Mathf.RoundToInt(src.width*factor),1,w);
            ch=Mathf.Clamp(Mathf.RoundToInt(src.height*factor),1,h);
            var rt=RenderTexture.GetTemporary(cw,ch,0,RenderTextureFormat.ARGB32);
            var previous=RenderTexture.active;
            Texture2D tex=null;
            try
            {
                Graphics.Blit(src,rt);
                RenderTexture.active=rt;
                tex=new Texture2D(w,h,TextureFormat.RGBA32,false);
                var bg=transparent ? Color.clear : new Color(.16f,.16f,.16f,1f);
                if (cw!=w || ch!=h) tex.SetPixels32(Enumerable.Repeat((Color32)bg,w*h).ToArray());
                tex.ReadPixels(new Rect(0,0,cw,ch),(w-cw)/2,(h-ch)/2,false);
                return tex;
            }
            catch { if (tex) UnityEngine.Object.DestroyImmediate(tex); throw; }
            finally { RenderTexture.active=previous; RenderTexture.ReleaseTemporary(rt); }
        }
    }
}
