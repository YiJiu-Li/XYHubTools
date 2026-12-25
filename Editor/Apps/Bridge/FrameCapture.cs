using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Framework.XYEditor.Bridge
{
    internal static class FrameCapture
    {
        [Serializable] internal class Query
        {
            public string quality="standard",target;
            public bool asyncReadback=true,annotate,baseline;
            public string compareTo;
            public int threshold=12;
        }

        internal static string Hierarchy(Transform t) =>
            t.parent ? Hierarchy(t.parent)+"/"+t.name : t.name;

        internal static Rect Project(Transform t)
        {
            Camera camera=Camera.main;
            Vector3[] points;
            if (t is RectTransform ui && ui.GetComponentInParent<Canvas>())
            {
                var canvas=ui.GetComponentInParent<Canvas>().rootCanvas;
                camera=canvas.renderMode==RenderMode.ScreenSpaceOverlay ? null :
                    (canvas.worldCamera ? canvas.worldCamera : camera);
                if (!camera && canvas.renderMode==RenderMode.WorldSpace) throw new ArgumentException("Missing camera");
                points=new Vector3[4];
                ui.GetWorldCorners(points);
            }
            else
            {
                var renderers=t.GetComponentsInChildren<Renderer>().Where(r=>r.enabled).ToArray();
                if (!camera || renderers.Length==0) throw new ArgumentException("Missing renderer or Main Camera");
                var b=renderers[0].bounds;
                foreach (var r in renderers) b.Encapsulate(r.bounds);
                points=Enumerable.Range(0,8).Select(i=>new Vector3((i&1)==0?b.min.x:b.max.x,
                    (i&2)==0?b.min.y:b.max.y,(i&4)==0?b.min.z:b.max.z)).ToArray();
            }
            if (camera && points.Any(p=>camera.WorldToScreenPoint(p).z<=0))
                throw new ArgumentException("Target behind or crossing camera");
            var xy=points.Select(p=>RectTransformUtility.WorldToScreenPoint(camera,p)).ToArray();
            var rect=Rect.MinMaxRect(Mathf.Clamp01(xy.Min(p=>p.x)/Screen.width),Mathf.Clamp01(xy.Min(p=>p.y)/Screen.height),
                Mathf.Clamp01(xy.Max(p=>p.x)/Screen.width),Mathf.Clamp01(xy.Max(p=>p.y)/Screen.height));
            if (!(rect.width>0 && rect.height>0)) throw new ArgumentException("Outside GameView");
            return rect;
        }

        internal static Task<string> Read(string json)
        {
            var done=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            YZJBridge.PostToMainThread(()=>{
                try { Begin(json,done); }
                catch(Exception ex) { done.TrySetResult(XyJ.Fail(ex.Message)); }
            });
            return done.Task;
        }

        static void Begin(string json,TaskCompletionSource<string> done)
        {
            var clock=System.Diagnostics.Stopwatch.StartNew();
            var q=new Query();
            JsonUtility.FromJsonOverwrite(json,q);
            var src=VisualReview.GameTarget();
            if (!src) throw new ArgumentException("Show GameView first");
            Rect area=new Rect(0,0,1,1);
            if (!string.IsNullOrEmpty(q.target))
            {
                var matches=SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<Transform>())
                    .Where(t=>t.gameObject.activeInHierarchy && Hierarchy(t)==q.target).Take(2).ToArray();
                if (matches.Length!=1) throw new ArgumentException("Missing or ambiguous active target");
                area=Project(matches[0]);
            }
            float width=src.width*area.width,height=src.height*area.height;
            int limit=q.quality=="quick" ? 640 : q.quality=="full" ? 16384 : 960;
            float scale=Mathf.Min(1,limit/Mathf.Max(width,height));
            int w=Math.Max(1,Mathf.RoundToInt(width*scale)),h=Math.Max(1,Mathf.RoundToInt(height*scale));
            string dir=Path.Combine(BridgeServer.ProjectRoot,"TempScreenshots");
            Directory.CreateDirectory(dir);
            if ((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0) throw new IOException("Linked screenshot directory");
            string path=Path.Combine(dir,"frame_"+Guid.NewGuid().ToString("N")+".png");
            bool useGpu=q.asyncReadback && SystemInfo.supportsAsyncGPUReadback;
            string info="{\"ok\":true,\"path\":"+XyJ.Q(path)+",\"width\":"+w+",\"height\":"+h+
                ",\"sourceWidth\":"+src.width+",\"sourceHeight\":"+src.height+",\"frame\":"+Time.frameCount+
                ",\"scene\":"+XyJ.Q(SceneManager.GetActiveScene().path)+",\"target\":"+XyJ.Q(q.target)+
                ",\"asyncReadback\":"+XyJ.B(useGpu)+",\"source\":\"lastGameView\"";
            if (q.threshold<0 || q.threshold>255 || (q.quality!="standard" && q.quality!="full" && q.quality!="quick"))
                throw new ArgumentException("Invalid quality/threshold");
            if (q.annotate && !string.IsNullOrEmpty(q.target)) throw new ArgumentException("Annotate the whole view first");
            var boxes=q.annotate ? ReviewImages.Collect(w,h) : null;
            string scope=SceneManager.GetActiveScene().handle+"|"+w+"x"+h+"|"+src.width+"x"+src.height+"|"+q.target;
            var rt=RenderTexture.GetTemporary(w,h,0,RenderTextureFormat.ARGB32);
            var previous=RenderTexture.active;
            bool submitted=false;
            double main=0;
            void Encode(byte[] pixels)
            {
                Task.Run(()=>{
                    try
                    {
                        if (q.baseline || !string.IsNullOrEmpty(q.compareTo))
                            info+=ReviewImages.Compare(dir,pixels,w,h,scope,q.compareTo,q.threshold);
                        if (boxes!=null) info+=ReviewImages.Annotate(dir,pixels,w,h,boxes);
                        var png=ReviewImages.GamePng(pixels,w,h);
                        using (var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write)) f.Write(png,0,png.Length);
                        done.TrySetResult(info+",\"mainMs\":"+XyJ.D(main)+",\"bytes\":"+png.Length+"}");
                    }
                    catch(Exception ex) { done.TrySetResult(XyJ.Fail(ex.Message)); }
                });
            }
            try
            {
                bool flip=SystemInfo.graphicsUVStartsAtTop;
                Graphics.Blit(src,rt,new Vector2(area.width,flip?-area.height:area.height),
                    new Vector2(area.x,flip?1-area.y:area.y));
                if (useGpu)
                {
                    AsyncGPUReadback.Request(rt,0,TextureFormat.RGBA32,request=>{
                        try
                        {
                            if (request.hasError) throw new IOException("Readback failed. Retry with asyncReadback=false.");
                            var copy=System.Diagnostics.Stopwatch.StartNew();
                            var bytes=request.GetData<byte>().ToArray();
                            main+=copy.Elapsed.TotalMilliseconds;
                            Encode(bytes);
                        }
                        catch(Exception ex) { done.TrySetResult(XyJ.Fail(ex.Message)); }
                        finally { RenderTexture.ReleaseTemporary(rt); }
                    });
                    submitted=true;
                    main=clock.Elapsed.TotalMilliseconds;
                }
                else
                {
                    RenderTexture.active=rt;
                    var tex=new Texture2D(w,h,TextureFormat.RGBA32,false);
                    try
                    {
                        tex.ReadPixels(new Rect(0,0,w,h),0,0,false);
                        var pixels=tex.GetRawTextureData();
                        main=clock.Elapsed.TotalMilliseconds;
                        Encode(pixels);
                    }
                    finally { UnityEngine.Object.DestroyImmediate(tex); }
                }
            }
            finally
            {
                RenderTexture.active=previous;
                if (!submitted) RenderTexture.ReleaseTemporary(rt);
            }
        }
    }
}
