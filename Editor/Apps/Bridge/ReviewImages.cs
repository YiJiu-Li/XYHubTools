using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Framework.XYEditor.Bridge
{
    internal static class ReviewImages
    {
        // All CPU buffers use RGBA, bottom row first. Labels never modify the source.
        internal static byte[] Png(byte[] rgba,int width,int height) =>
            ImageConversion.EncodeArrayToPNG(rgba,GraphicsFormat.R8G8B8A8_UNorm,(uint)width,(uint)height);

        // The final GameView is opaque. Drop alpha before PNG compression, on the worker.
        internal static byte[] GamePng(byte[] rgba,int width,int height)
        {
            if (rgba.Length!=4*width*height) throw new ArgumentException("Mismatched readback size");
            var rgb=new byte[3*width*height];
            for (int i=0,j=0;i<rgba.Length;i+=4)
            {
                rgb[j++]=rgba[i];
                rgb[j++]=rgba[i+1];
                rgb[j++]=rgba[i+2];
            }
            return ImageConversion.EncodeArrayToPNG(rgb,GraphicsFormat.R8G8B8_UNorm,(uint)width,(uint)height);
        }

        internal static string Write(string dir,string prefix,byte[] png)
        {
            Directory.CreateDirectory(dir);
            if ((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0) throw new IOException("Linked image directory");
            var path=Path.Combine(dir,prefix+"_"+Guid.NewGuid().ToString("N")+".png");
            using (var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write)) f.Write(png,0,png.Length);
            return path;
        }

        static readonly string[] Digits={"75557","26227","71747","71717","55711","74717","74757","71111","75757","75717"};

        static void Dot(byte[] data,int w,int x,int y,bool lit)
        {
            if (x<0 || x>=w || y<0 || y>=data.Length/4/w) return;
            int p=4*(y*w+x);
            data[p]=(byte)(lit?255:15);
            data[p+1]=(byte)(lit?204:20);
            data[p+2]=(byte)(lit?20:28);
            data[p+3]=255;
        }

        internal static void Label(byte[] data,int w,int x,int top,int id)
        {
            string number=id.ToString();
            x=Math.Max(0,Math.Min(x,w-6-number.Length*8));
            top=Math.Min(data.Length/4/w-1,Math.Max(14,top));
            for (int i=0;i<6+8*number.Length;i++)
                for (int j=0;j<15;j++) Dot(data,w,x+i,top-j,false);
            foreach (char c in number)
            {
                string mask=Digits[c-'0'];
                for (int i=0;i<6;i++)
                    for (int j=0;j<10;j++)
                        if (((mask[j/2]-'0') & (4>>(i/2)))!=0) Dot(data,w,x+3+i,top-2-j,true);
                x+=8;
            }
        }

        public struct Box
        {
            public int x,y,right,top;
            public string path;
        }

        internal static List<Box> Collect(int w,int h)
        {
            var boxes=new List<Box>();
            foreach (var g in SceneManager.GetActiveScene().GetRootGameObjects()
                .SelectMany(r=>r.GetComponentsInChildren<Graphic>()).Where(g=>g.isActiveAndEnabled && g.canvas &&
                    g.color.a*g.canvasRenderer.GetInheritedAlpha()>.01f).OrderByDescending(g=>g.depth))
            {
                try
                {
                    var r=FrameCapture.Project(g.transform);
                    boxes.Add(new Box {path=FrameCapture.Hierarchy(g.transform),x=(int)(r.x*w),y=(int)(r.y*h),
                        right=Mathf.Min(w-1,(int)(r.xMax*w)),top=Mathf.Min(h-1,(int)(r.yMax*h))});
                    if (boxes.Count==64) break;
                }
                catch(ArgumentException) { }
            }
            return boxes;
        }

        internal static string Annotate(string dir,byte[] src,int w,int h,List<Box> boxes)
        {
            var rgb=(byte[])src.Clone();
            var map=new List<string>();
            var occupied=new List<RectInt>();
            foreach (var b in boxes)
            {
                for (int i=b.x;i<=b.right;i++) { Dot(rgb,w,i,b.y,true); Dot(rgb,w,i,b.top,true); }
                for (int i=b.y;i<=b.top;i++) { Dot(rgb,w,b.x,i,true); Dot(rgb,w,b.right,i,true); }
                int id=map.Count+1;
                int left=Math.Max(0,Math.Min(w-22,b.x));
                int top=Math.Min(h-1,b.top+15);
                var label=new RectInt(left,top-14,22,15);
                while (occupied.Exists(r=>r.Overlaps(label)) && label.x+44<=w) label.x+=22;
                occupied.Add(label);
                Label(rgb,w,label.x,top,id);
                map.Add("{\"id\":"+id+",\"path\":"+XyJ.Q(b.path)+",\"xyxy\":["+
                    b.x+","+(h-1-b.top)+","+b.right+","+(h-1-b.y)+"]}");
            }
            var file=Write(dir,"annotated",GamePng(rgb,w,h));
            return ",\"annotatedPath\":"+XyJ.Q(file)+",\"origin\":\"topLeft\",\"boxLimit\":64,\"boxes\":["+string.Join(",",map)+"]";
        }

        sealed class Baseline { public string id,scope; public byte[] data; }
        static readonly List<Baseline> Frames=new List<Baseline>();

        internal static string Compare(string dir,byte[] src,int w,int h,string scope,string since,int threshold)
        {
            byte[] before=null;
            string id=Guid.NewGuid().ToString("N");
            lock(Frames)
            {
                if (!string.IsNullOrEmpty(since))
                    before=Frames.Find(f=>f.id==since && f.scope==scope)?.data ??
                        throw new ArgumentException("Expired or incompatible baseline");
                while (Frames.Count>=4 || Frames.Sum(f=>f.data.Length)+src.Length>64*1024*1024) Frames.RemoveAt(0);
                Frames.Add(new Baseline {id=id,scope=scope,data=src});
            }
            string info=",\"baseline\":"+XyJ.Q(id);
            if (before==null) return info;
            var diff=new byte[src.Length];
            int count=0,x0=w,y0=h,x1=-1,y1=-1;
            for (int i=0;i<src.Length;i+=4)
            {
                diff[i+3]=255;
                if (Math.Abs(src[i]-before[i])<=threshold && Math.Abs(src[i+1]-before[i+1])<=threshold &&
                    Math.Abs(src[i+2]-before[i+2])<=threshold) continue;
                count++;
                int x=i/4%w,y=h-1-i/4/w;
                x0=Math.Min(x0,x); y0=Math.Min(y0,y); x1=Math.Max(x1,x); y1=Math.Max(y1,y);
                diff[i]=255; diff[i+1]=75;
            }
            var path=Write(dir,"diff",Png(diff,w,h));
            return info+",\"diffPath\":"+XyJ.Q(path)+",\"changedPixels\":"+count+
                ",\"fraction\":"+XyJ.D((double)count/(w*h))+",\"boundsTopLeft\":"+
                (count==0?"null":"["+x0+","+y0+","+x1+","+y1+"]");
        }
    }
}