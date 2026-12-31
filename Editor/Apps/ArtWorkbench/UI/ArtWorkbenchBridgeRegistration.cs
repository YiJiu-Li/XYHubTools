using System;
using System.Collections.Generic;
using System.Linq;
using Framework.XYEditor.Bridge;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using UnityEngine.Timeline;

namespace Framework.XYEditor.ArtWorkbench
{
    /// <summary>
    /// 在编辑器加载时向 XY MCP Bridge 注册 Timeline 与素材目录扫描处理器，
    /// 使外部 AI Agent（Codex / Claude / WorkBuddy）可通过 unity_art_workbench 协同操作。
    /// </summary>
    [InitializeOnLoad]
    internal static class ArtWorkbenchBridgeRegistration
    {
        static ArtWorkbenchBridgeRegistration()
        {
            ArtWorkbenchBridgeService.ExtendedHandler = Handle;
        }

        static string Handle(string op, Dictionary<string, object> args)
        {
            switch (op)
            {
                case "timeline_inspect": return TimelineInspect();
                case "timeline_add_clip": return TimelineAddClip(args);
                case "timeline_set_clip": return TimelineSetClip(args);
                case "catalog_scan": return CatalogScan(args);
                default: return "{\"ok\":false,\"error\":\"不支持的扩展 op: " + ArtJson.Escape(op) + "\"}";
            }
        }

        static PlayableDirector ActiveDirector()
        {
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded)
                throw new InvalidOperationException("当前无活动场景。");
            return scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<PlayableDirector>(true))
                .FirstOrDefault(d => d.playableAsset is TimelineAsset);
        }

        static string TimelineInspect()
        {
            var dir = ActiveDirector();
            var board = TimelineBoard.Read(dir);
            var rows = new List<object>();
            for (int i = 0; i < board.rows.Count; i++)
            {
                var r = board.rows[i];
                rows.Add(new Dictionary<string, object>
                {
                    ["row"] = i + 1,
                    ["track"] = r.trackName,
                    ["label"] = r.Title,
                    ["kind"] = r.Caption,
                    ["target"] = r.target ? r.target.name : "",
                    ["start"] = r.start,
                    ["duration"] = r.duration,
                    ["locked"] = r.locked,
                    ["protected"] = r.protectedTrack
                });
            }
            return ArtJson.Stringify(new Dictionary<string, object>
            {
                ["ok"] = true,
                ["director"] = dir ? dir.name : "",
                ["timeline"] = board.asset ? AssetDatabase.GetAssetPath(board.asset) : "",
                ["length"] = board.length,
                ["fps"] = board.fps,
                ["clips"] = rows
            });
        }

        static string TimelineAddClip(Dictionary<string, object> args)
        {
            var dir = ActiveDirector();
            var board = TimelineBoard.Read(dir);
            string kindStr = ArtJson.GetString(args, "kind", "animation").Trim().ToLowerInvariant();
            string targetName = ArtJson.GetString(args, "target", "").Trim();
            string assetPath = ArtJson.GetString(args, "path", "").Trim();
            double start = ArtJson.TryGetDouble(args, "start", out double s) ? s : 0;
            double duration = ArtJson.TryGetDouble(args, "duration", out double d) ? d : 2;

            Transform target = null;
            if (!string.IsNullOrEmpty(targetName))
            {
                var scene = SceneManager.GetActiveScene();
                target = scene.GetRootGameObjects()
                    .SelectMany(r => r.GetComponentsInChildren<Transform>(true))
                    .FirstOrDefault(t => t.name == targetName);
            }
            else if (Selection.activeTransform)
            {
                target = Selection.activeTransform;
            }

            Kind kind = Kind.Animation;
            MotionChannelMode mode = MotionChannelMode.Transform;
            AnimationClip animClip = null;
            AudioClip audioClip = null;

            if (kindStr == "visibility" || kindStr == "activation") kind = Kind.Visibility;
            else if (kindStr == "audio")
            {
                kind = Kind.Audio;
                audioClip = AssetDatabase.LoadAssetAtPath<AudioClip>(assetPath);
            }
            else if (kindStr == "ui_fade") mode = MotionChannelMode.CanvasGroupAlpha;
            else if (kindStr == "material_fade") mode = MotionChannelMode.MaterialFloat;
            else if (!string.IsNullOrEmpty(assetPath))
                animClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(assetPath);

            var shot = board.Add(target, kind, animClip, audioClip, mode);
            shot.start = Math.Max(0, start);
            shot.duration = Math.Max(0.1, duration);
            if (shot.start + shot.duration > board.length) board.length = shot.start + shot.duration;
            if (mode == MotionChannelMode.MaterialFloat && !string.IsNullOrEmpty(ArtJson.GetString(args, "property")))
                shot.motion.materialProperty = ArtJson.GetString(args, "property");

            string summary = TimelineVersionBuilder.ApplyDirect(board);
            return ArtJson.Stringify(new Dictionary<string, object>
            {
                ["ok"] = true,
                ["summary"] = summary,
                ["clip"] = shot.Title,
                ["start"] = shot.start,
                ["duration"] = shot.duration
            });
        }

        static string TimelineSetClip(Dictionary<string, object> args)
        {
            var dir = ActiveDirector();
            var board = TimelineBoard.Read(dir);
            int row = ArtJson.GetInt(args, "row", 1) - 1;
            if (row < 0 || row >= board.rows.Count)
                throw new InvalidOperationException($"片段行号超出范围（共 {board.rows.Count} 个片段）。");
            var shot = board.rows[row];
            if (!shot.Timed) throw new InvalidOperationException("该片段已锁定或受保护。");
            if (ArtJson.TryGetDouble(args, "start", out double s)) shot.start = Math.Max(0, s);
            if (ArtJson.TryGetDouble(args, "duration", out double d)) shot.duration = Math.Max(0.05, d);
            if (shot.End > board.length) board.length = shot.End;
            string summary = TimelineVersionBuilder.ApplyDirect(board);
            return ArtJson.Stringify(new Dictionary<string, object>
            {
                ["ok"] = true,
                ["summary"] = summary,
                ["row"] = row + 1,
                ["start"] = shot.start,
                ["duration"] = shot.duration
            });
        }

        static string CatalogScan(Dictionary<string, object> args)
        {
            string folder = ArtJson.GetString(args, "path", "Assets");
            var cat = ArtCatalog.Scan(folder);
            var items = cat.items.Take(60).Select((a, idx) => (object)new Dictionary<string, object>
            {
                ["id"] = idx + 1,
                ["name"] = a.name,
                ["kind"] = a.kind,
                ["path"] = a.assetPath,
                ["fx"] = a.fx,
                ["hints"] = a.hints
            }).ToList();
            return ArtJson.Stringify(new Dictionary<string, object>
            {
                ["ok"] = true,
                ["folder"] = cat.folderPath,
                ["summary"] = cat.summary,
                ["placeableCount"] = cat.items.Count,
                ["extraCount"] = cat.extraAssets.Count,
                ["items"] = items
            });
        }
    }
}
