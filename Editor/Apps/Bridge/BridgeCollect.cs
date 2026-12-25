using System;
using System.Collections.Generic;
using UnityEngine;

namespace Framework.XYEditor.Bridge
{
    internal static class BridgeCollect
    {
        [Serializable] class Query { public string projectPath; public Item[] items; }
        [Serializable] class Item
        {
            public string kind,path,target,component_type,prefabRoot,prefabComponent;
            public string[] properties;
            public int width,prefabPageSize;
        }

        internal static string Read(string json)
        {
            var q=JsonUtility.FromJson<Query>(json);
            if (q.items==null || q.items.Length<1 || q.items.Length>16) return XyJ.Fail("Expected 1..16 items");
            var rows=new List<string>();
            int budget=512*1024;
            foreach (var item in q.items)
            {
                string result;
                try
                {
                    if (budget<=0) throw new ArgumentException("Response budget reached; retry smaller batch");
                    switch (item.kind)
                    {
                        case "component":
                            if (string.IsNullOrWhiteSpace(item.target)) throw new ArgumentException("target required");
                            result=ComponentService.GetComponent(JsonUtility.ToJson(item));
                            break;
                        case "preview":
                            if (item.width==0) item.width=128;
                            result=AssetPreviewService.Execute(JsonUtility.ToJson(item));
                            break;
                        case "prefab":
                            result=ComponentService.ModuleContextPrefab("{\"projectPath\":"+XyJ.Q(q.projectPath)+
                                ",\"assetPath\":"+XyJ.Q(item.path)+",\"prefabRoot\":"+XyJ.Q(item.prefabRoot)+
                                ",\"prefabComponent\":"+XyJ.Q(item.prefabComponent)+",\"prefabPageSize\":"+
                                (item.prefabPageSize==0?16:item.prefabPageSize)+"}");
                            break;
                        default: throw new ArgumentException("Unsupported read");
                    }
                    if ((budget-=result.Length)<0) result=XyJ.Fail("Retry as smaller batch");
                }
                catch(Exception ex) { result=XyJ.Fail(ex.Message); }
                rows.Add(result);
            }
            return "{\"items\":["+string.Join(",",rows)+"]}";
        }
    }
}