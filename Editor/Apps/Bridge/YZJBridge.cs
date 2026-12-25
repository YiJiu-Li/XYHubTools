// ═══════════════════════════════════════════════════════════════════════
//  YZJBridge — Unity Editor 本机桥接（顶层协调器）
//  ══════════════════════════════════════════════════════════════════════
//  功能说明：
//    1. 本机 TCP 服务 — 委托给 BridgeServer（2.0 起取代 Named Pipe，跨平台）
//    2. execute_code      — 委托给 CodeExecutionService + SnippetCompiler
//    3. 消息路由          — 委托给 MessageDispatcher
//    4. 主线程队列        — PostToMainThread / PumpMainThreadQueue
//
//  启动方式：Unity Editor 加载时自动启动（[InitializeOnLoad]）
//  监听地址：127.0.0.1:<系统分配端口>，写入 ~/.xybridge/instances/ 供 MCP 发现
// ═══════════════════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Framework.XYEditor.Bridge
{
    [InitializeOnLoad]
    public static class YZJBridge
    {
        // ───────────────── 常量 ─────────────────
        private const int MaxMainThreadActionsPerUpdate = 32;

        /// <summary>自动启动是否已尝试过（每次域重载重置；用户手动停止后不会被拉起）。</summary>
        private static bool _autoStartAttempted;
        private static bool _quitting;

        // ───────────────── 主线程队列 ─────────────────
        private static readonly object _mainThreadQueueLock = new object();
        private static readonly Queue<Action> _mainThreadQueue = new Queue<Action>(64);

        // ───────────────── 编辑器状态（供 MessageDispatcher 读取）─────────────────
        internal static volatile bool IsPlaying;
        internal static volatile bool IsPaused;
        internal static volatile string ActiveScenePath = "";

        // ───────────────── 线程归属 ─────────────────
        // 在静态构造（InitializeOnLoad，主线程）时记录；供事件挂接处判断是否可直接调 Unity API
        private static readonly int _mainThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;

        internal static bool IsMainThread =>
            System.Threading.Thread.CurrentThread.ManagedThreadId == _mainThreadId;

        // ═══════════════════════════════════════════════════════════════
        //  生命周期
        // ═══════════════════════════════════════════════════════════════

        static YZJBridge()
        {
            // 主线程预热工程 define 快照：后台编译若先跑，读到的会是空集，
            // #if UNITY_EDITOR / ENABLE_INPUT_SYSTEM 等区域会解析到错误分支。
            CompilationService.SnapshotProjectDefines();
            ConsoleService.EnsureHooked();
            EditorApplication.update += PumpMainThreadQueue;
            EditorApplication.delayCall += Start;
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += OnQuitting;
        }

        public static void Start()
        {
            if (_quitting) return;
            BridgeServer.Start();
            CompilationService.WarmupInBackground(PostToMainThread);
        }

        private static void OnQuitting()
        {
            _quitting = true;
            EditorApplication.update -= PumpMainThreadQueue;
            EditorApplication.delayCall -= Start;
            Stop();
        }

        public static void Stop()
        {
            CodeExecutionService.CancelActive("bridge stopped");
            BridgeServer.Stop();
            ClearMainThreadQueue();
        }

        // ═══════════════════════════════════════════════════════════════
        //  公开状态（供 BridgeStatusTool 面板读取）
        // ═══════════════════════════════════════════════════════════════

        public static bool IsServerRunning => BridgeServer.IsRunning;

        public static bool IsConnected => BridgeServer.IsConnected;

        /// <summary>监听地址，形如 127.0.0.1:52341。</summary>
        public static string Endpoint => BridgeServer.Endpoint;

        /// <summary>实例文件路径（MCP 侧靠它发现本工程）。</summary>
        public static string InstanceFile => BridgeServer.InstanceFile;

        // ═══════════════════════════════════════════════════════════════
        //  主线程泵
        // ═══════════════════════════════════════════════════════════════

        private static void PumpMainThreadQueue()
        {
            // 自动启动兜底：原来只靠 EditorApplication.delayCall 启动，
            // 但它是「一次性 + 只在编辑器正常 tick 时触发」——编辑器失焦被节流、
            // 或某些域重载时序下会直接不触发，Bridge 就静悄悄地不起来了
            // （官方 CLI 用 set_autotick 解决的是同一类节流问题）。
            // 这里挂在 update 上：编辑器真的在 tick 时才启动，语义正好。
            // 只尝试一次，用户手动「停止」后不会被反复拉起。
            if (!_autoStartAttempted)
            {
                _autoStartAttempted = true;
                if (!BridgeServer.IsRunning)
                    Start();
            }

            RefreshCachedEditorState();
            if (CodeExecutionService.ActiveAsyncCount > 0)
                CodeExecutionService.PumpRuntime();

            for (int i = 0; i < MaxMainThreadActionsPerUpdate; i++)
            {
                Action action = null;
                lock (_mainThreadQueueLock)
                {
                    if (_mainThreadQueue.Count > 0)
                        action = _mainThreadQueue.Dequeue();
                }
                if (action == null)
                    break;
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Debug.LogError("[XY Bridge] Main-thread action failed: " + ex);
                }
            }
        }

        internal static void PostToMainThread(Action action)
        {
            if (action == null)
                return;
            lock (_mainThreadQueueLock)
            {
                _mainThreadQueue.Enqueue(BridgeSessionFence.Guard(action));
            }
        }

        internal static void ClearMainThreadQueue()
        {
            lock (_mainThreadQueueLock)
            {
                _mainThreadQueue.Clear();
            }
        }

        private static void RefreshCachedEditorState()
        {
            IsPlaying = EditorApplication.isPlaying;
            IsPaused = EditorApplication.isPaused;
            ActiveScenePath = EditorSceneManager.GetActiveScene().path ?? "";
        }

        // ═══════════════════════════════════════════════════════════════
        //  响应构造器（供 CodeExecutionService / MessageDispatcher 调用）
        // ═══════════════════════════════════════════════════════════════

        internal static BridgeEnvelope Ok(string replyTo, string message) =>
            new BridgeEnvelope
            {
                type = "response",
                reply_to = replyTo,
                ok = true,
                message = message,
            };

        internal static BridgeEnvelope Err(string replyTo, string error) =>
            new BridgeEnvelope
            {
                type = "response",
                reply_to = replyTo,
                ok = false,
                error = error,
            };
    }
}
