using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Bridge
{
    internal static class AssetSearch
    {
        [Serializable] class Request { public string filter, folder, cursor; public int pageSize; }
        [Serializable] class Entry { public string guid, path; }
        [Serializable] class Page
        {
            public int count, returned;
            public bool truncated;
            public string nextCursor = "";
            public List<Entry> results = new List<Entry>();
        }

        // Main thread, bounded immutable lists. Reimports also invalidate pending pages.
        class Search
        {
            public string Filter, Folder;
            public string[] Ids;
            public double Created;
            public int Offset;
        }
        static readonly Dictionary<string,Search> Pending = new Dictionary<string,Search>();
        internal static void Invalidate() => Pending.Clear();

        internal static string Read(string text, bool legacy)
        {
            var q = legacy ? new Request {filter=text} : JsonUtility.FromJson<Request>(text);
            if (q == null || q.filter == null) return XyJ.Fail("Expected filter");
            string dir = q.folder ?? "";
            if (dir != "" && !AssetPreviewService.AssetPath(dir, true)) return XyJ.Fail("Invalid Assets folder");
            int limit = q.pageSize == 0 ? 100 : q.pageSize;
            if (limit < 1 || limit > 500) return XyJ.Fail("pageSize must be 1..500");
            var now = EditorApplication.timeSinceStartup;
            Search s;
            if (!string.IsNullOrEmpty(q.cursor))
            {
                if (!Pending.TryGetValue(q.cursor,out s) || s.Filter!=q.filter || s.Folder!=dir || now-s.Created>300)
                    return XyJ.Fail("Expired or mismatched cursor. Restart search.");
            }
            else
            {
                var ids = dir=="" ? AssetDatabase.FindAssets(q.filter) : AssetDatabase.FindAssets(q.filter,new[]{dir});
                s = new Search {Ids=ids,Filter=q.filter,Folder=dir,Created=now};
            }
            var page = new Page { count=s.Ids.Length };
            int end = Math.Min(page.count,s.Offset+limit);
            for (int i=s.Offset;i<end;i++)
                page.results.Add(new Entry {guid=s.Ids[i],path=AssetDatabase.GUIDToAssetPath(s.Ids[i])});
            page.returned=page.results.Count;
            page.truncated=end<page.count;
            if (page.truncated)
            {
                if (Pending.Count>=32) Pending.Remove(Pending.OrderBy(kv=>kv.Value.Created).First().Key);
                page.nextCursor=Guid.NewGuid().ToString("N");
                Pending[page.nextCursor]=new Search {Ids=s.Ids,Filter=s.Filter,Folder=dir,Offset=end,Created=now};
            }
            return JsonUtility.ToJson(page);
        }
    }

    internal sealed class BridgeSearchInvalidator : AssetPostprocessor
    {
        static void OnPostprocessAllAssets(string[] imported,string[] deleted,string[] moved,string[] movedFrom)
            => AssetSearch.Invalidate();
    }
}
