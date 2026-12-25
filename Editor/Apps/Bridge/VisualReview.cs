using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Framework.XYEditor.Bridge
{
    internal static class VisualReview
    {
        [Serializable] internal class Query { public string view, target; }
        [Serializable] internal class Finding { public string path, problem, other; }
        [Serializable] internal class Result
        {
            public bool ok = true, uniformSample;
            public string path, view, gameOrientation;
            public int width, height, graphics, matched, renderers, selectables;
            public List<Finding> findings = new List<Finding>();
            public List<string> limits = new List<string>();
        }

        static string Hierarchy(Transform t)
        {
            var names = new Stack<string>();
            for (; t != null; t=t.parent) names.Push(t.name);
            return string.Join("/",names);
        }

        internal static string BoundsIssue(Rect rect, Rect viewport)
        {
            if (rect.width < 1 || rect.height < 1) return "zero_size";
            if (!viewport.Overlaps(rect)) return "outside_view";
            if (rect.xMin < viewport.xMin || rect.yMin < viewport.yMin ||
                rect.xMax > viewport.xMax || rect.yMax > viewport.yMax) return "partially_clipped";
            return null;
        }

        internal static void Inspect(Result report, string target)
        {
            var viewport = new Rect(0,0,Screen.width,Screen.height);
            var graphics = Resources.FindObjectsOfTypeAll<Graphic>()
                .Where(g=>g && g.gameObject.scene.isLoaded && !EditorUtility.IsPersistent(g))
                .OrderByDescending(g=>g.depth).Take(1501).ToArray();
            if (graphics.Length>1500) report.limits.Add("graphic budget exceeded");
            report.graphics = graphics.Length;
            var corners = new Vector3[4];
            foreach (var g in graphics)
            {
                var path = Hierarchy(g.transform);
                if (!string.IsNullOrEmpty(target) && path != target) continue;
                report.matched++;
                if (report.findings.Count>=80) { report.limits.Add("finding budget exceeded"); break; }
                void Warn(string problem,string other="") => report.findings.Add(new Finding {path=path,problem=problem,other=other});
                if (!g.isActiveAndEnabled)
                {
                    if (!string.IsNullOrEmpty(target)) Warn("inactive");
                    continue;
                }
                var canvas = g.canvas?.rootCanvas;
                if (!canvas) { Warn("no_canvas"); continue; }
                Camera camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
                if (canvas.renderMode == RenderMode.WorldSpace && !camera) camera = Camera.main;
                if (canvas.renderMode == RenderMode.WorldSpace && !camera) { Warn("missing_camera"); continue; }
                if (g.color.a*g.canvasRenderer.GetInheritedAlpha() <= 0.01f) Warn("transparent");
                if (g.canvasRenderer.cull) Warn("culled_candidate");
                g.rectTransform.GetWorldCorners(corners);
                if (camera && corners.All(p=>camera.WorldToScreenPoint(p).z<=0)) { Warn("behind_camera"); continue; }
                var points = corners.Select(p=>RectTransformUtility.WorldToScreenPoint(camera,p)).ToArray();
                var rect = Rect.MinMaxRect(points.Min(p=>p.x),points.Min(p=>p.y),points.Max(p=>p.x),points.Max(p=>p.y));
                string issue = BoundsIssue(rect,viewport);
                if (issue != null) Warn(issue);
                if (g is Text text && text.verticalOverflow == VerticalWrapMode.Truncate &&
                    text.preferredHeight > text.rectTransform.rect.height+1) Warn("text_overflow_candidate");
                var button = g.GetComponent<Selectable>();
                if (!button) continue;
                report.selectables++;
                if (!button.IsInteractable()) Warn("not_interactable");
                var blocker = graphics.FirstOrDefault(other=>other.isActiveAndEnabled && other.raycastTarget &&
                    other.canvas == g.canvas && other.depth>g.depth && !other.transform.IsChildOf(g.transform) &&
                    RectTransformUtility.RectangleContainsScreenPoint(other.rectTransform,rect.center,camera));
                if (blocker) Warn("raycast_overlap_candidate",Hierarchy(blocker.transform));
            }
            if (!string.IsNullOrEmpty(target) && report.matched==0)
                report.findings.Add(new Finding {path=target,problem="graphic_not_found"});
        }

        // Read the existing GameView buffer without resizing, focusing or opening a window.
        internal static RenderTexture GameTarget()
        {
            var type = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView");
            var view = type == null ? null : Resources.FindObjectsOfTypeAll(type).FirstOrDefault();
            if (!view) return null;
            RenderTexture rt = null;
            for (var current=type; current!=null && !rt; current=current.BaseType)
            {
                var field = current.GetField("m_TargetTexture",BindingFlags.Instance|BindingFlags.NonPublic);
                rt = field?.GetValue(view) as RenderTexture;
            }
            if (!rt || !rt.IsCreated() || rt.width*(long)rt.height>16777216) return null;
            return rt;
        }

        static Texture2D GameFrame()
        {
            var rt=GameTarget();
            if (!rt) return null;
            var previous = RenderTexture.active;
            RenderTexture upright = null;
            var tex = new Texture2D(rt.width,rt.height,TextureFormat.RGB24,false);
            try
            {
                // The GameView target is in GPU UV coordinates. Only normalize this
                // buffer, never the independently rendered SceneView/camera fallback.
                if (SystemInfo.graphicsUVStartsAtTop)
                {
                    upright = RenderTexture.GetTemporary(rt.width,rt.height,0,RenderTextureFormat.ARGB32);
                    Graphics.Blit(rt,upright,new Vector2(1,-1),Vector2.up);
                }
                RenderTexture.active = upright ? upright : rt;
                tex.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0);
                tex.Apply();
                return tex;
            }
            catch { UnityEngine.Object.DestroyImmediate(tex); throw; }
            finally
            {
                RenderTexture.active=previous;
                if (upright) RenderTexture.ReleaseTemporary(upright);
            }
        }

        internal static string Capture(string json)
        {
            var q = JsonUtility.FromJson<Query>(json);
            var report = new Result {view=q.view};
            Texture2D frame = null;
            try
            {
                if (q.view=="game")
                {
                    Inspect(report,q.target);
                    frame = GameFrame();
                    if (frame) report.gameOrientation = "upright";
                    if (!frame && Camera.main)
                    {
                        frame = ScreenshotService.CaptureCamera(Camera.main,1280,720);
                        report.view = "camera";
                        report.limits.Add("GameView unavailable; camera excludes overlay UI");
                    }
                    else report.limits.Add("last rendered GameView; overlap candidates require confirmation");
                }
                else if (q.view=="scene")
                {
                    frame = ScreenshotService.CaptureSceneView(1280,720);
                    report.renderers = UnityEngine.Object.FindObjectsOfType<Renderer>().Count(r=>r.enabled);
                    report.limits.Add("Scene camera only, no GameView UI assertions");
                }
                else return XyJ.Fail("Unknown view");
                if (!frame)
                {
                    report.limits.Add("capture unavailable; show and repaint requested view");
                    return JsonUtility.ToJson(report);
                }
                report.width=frame.width;
                report.height=frame.height;
                var first = frame.GetPixel(0,0);
                report.uniformSample = true;
                for (int x=0;x<32 && report.uniformSample;x++)
                    for (int y=0;y<24;y++)
                        if (frame.GetPixel(x*frame.width/32,y*frame.height/24)!=first)
                        { report.uniformSample=false; break; }
                string dir = Path.Combine(BridgeServer.ProjectRoot,"TempScreenshots");
                Directory.CreateDirectory(dir);
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint)!=0) return XyJ.Fail("Linked screenshot folder");
                report.path=Path.Combine(dir,"qa_"+Guid.NewGuid().ToString("N")+".png");
                using (var stream = new FileStream(report.path,FileMode.CreateNew,FileAccess.Write))
                {
                    var png = frame.EncodeToPNG();
                    stream.Write(png,0,png.Length);
                }
                return JsonUtility.ToJson(report);
            }
            finally { if (frame) UnityEngine.Object.DestroyImmediate(frame); }
        }
    }
}
