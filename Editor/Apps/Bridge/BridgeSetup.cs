// ═══════════════════════════════════════════════════════════════
//  BridgeSetup — MCP Bridge 安装配置（由 XYHub 面板调用）
//
//  Hub 模式：把 xy_mcp_server.py 安装到与工程无关的固定位置
//      ~/.xybridge/xy_mcp_server.py
//  该脚本会自动发现所有存活的 Unity 实例（见其头部说明），因此：
//    · MCP 配置只需写一次，之后导入任何新工程都不用再改
//    · 同时开着多个 Unity 时，用 unity_list_projects / unity_use_project 切换目标
//
//  写入的配置：
//    · Codex    ~/.codex/config.toml        （单条 [mcp_servers.xybridge]）
//    · VS Code  <工程>/.vscode/mcp.json     （单条，指向固定脚本）
//    · WorkBuddy ~/.workbuddy-ai/mcp.json   （单条，交由 python --install-config 合并）
//
//  脚本只用 Python 标准库（2.0 起不再需要 pywin32），
//  但解释器命令名按平台解析：Windows 是 python，macOS / Linux 通常是 python3。
// ═══════════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using Framework.XYEditor.Agent;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Framework.XYEditor.Bridge
{
    public static class BridgeSetup
    {
        /// <summary>固定的 MCP server 名（不再按工程名区分，避免配置随工程增长）。</summary>
        public const string StableServerName = "xybridge";

        /// <summary>
        /// 只检查当前 Editor 实际加载的包。UPM 安装源缺文件时不混用 Assets 下的副本。
        /// </summary>
        internal static string PackageRoot
        {
            get
            {
                // 找自己所在的包用 FindForAssembly：Unity 2021.3 没有
                // PackageInfo.FindForPackageName（2022.2 才加），会 CS0117。
                // 包嵌在 Assets 下时返回 null，由调用方回退到 dataPath。
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(
                    typeof(BridgeSetup).Assembly
                );
                return info != null && info.name == "com.yzj.xyhubtools" && !string.IsNullOrEmpty(info.resolvedPath)
                    ? info.resolvedPath : Path.Combine(Application.dataPath, "XYHubTools");
            }
        }

        private static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);

        private static string McpSourceDir => Path.Combine(PackageRoot, "MCP~");
        private static string RulesSourceDir => Path.Combine(PackageRoot, "Agent~", "rules");
        private static string SourceScript => Path.Combine(McpSourceDir, "xy_mcp_server.py");
        internal const string McpUpdateEntry = "XY Tools/编辑器工具集 → MCP Bridge → 安装 / 更新 MCP";

        private static string DescribeScript(string text) => ScriptVersion(text) + "（" + ToolCount(text) + " 个工具）";
        internal static string SourceDescription() => DescribeScript(File.ReadAllText(SourceScript));

        private static string UserProfile =>
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        /// <summary>Hub 脚本的固定安装目录（与任何工程无关）。</summary>
        internal static string StableDir => Path.Combine(UserProfile, ".xybridge");

        /// <summary>Hub 脚本的固定安装路径。</summary>
        internal static string StableScript => Path.Combine(StableDir, "xy_mcp_server.py");

        private static double _nextScriptCheck;
        private static string _scriptStatus;
        internal static string AgentStatus { get; private set; }
        internal static string ScriptWarning { get; private set; }

        internal static string ScriptStatus
        {
            get
            {
                if (_scriptStatus != null && EditorApplication.timeSinceStartup < _nextScriptCheck)
                    return _scriptStatus;
                _nextScriptCheck = EditorApplication.timeSinceStartup + 2;
                ScriptWarning = null;
                AgentStatus = AgentVersionStatus();
                try
                {
                    string path = SourceScript;
                    string sourceText = File.ReadAllText(path);
                    string source = "包内 " + DescribeScript(sourceText);
                    if (!File.Exists(StableScript))
                    {
                        ScriptWarning = "用户级 MCP 尚未安装。请使用下方「安装 / 更新 MCP」，再重连客户端。";
                        return _scriptStatus = source + " / 用户级未安装";
                    }
                    string installedText = File.ReadAllText(StableScript);
                    string installed = DescribeScript(installedText);
                    if (ScriptHash(path) != ScriptHash(StableScript))
                        ScriptWarning = WouldDowngrade(sourceText, installedText)
                            ? "用户级 MCP 版本或工具数量更高。请先核对本工程插件，避免降级。"
                            : "共享脚本与包内版本不同。使用工程独立 MCP 时以最近状态查询为准，无需覆盖共享脚本。";
                    return _scriptStatus = source + " / 用户级 " + installed + (ScriptWarning == null ? " / 哈希一致" : "");
                }
                catch (Exception ex)
                {
                    ScriptWarning = ex.Message;
                    return _scriptStatus = "无法核对安装源或用户脚本";
                }
            }
        }

        private static string AgentVersionStatus()
        {
            const string entry = "请在「XY Unity 智能体」核对并更新当前工程技能包";
            try
            {
                var source = JsonUtility.FromJson<AgentManifest>(File.ReadAllText(Path.Combine(PackageRoot, "Agent~", "agent.json")));
                if (source == null || source.id != XYUnityAgentService.SkillId || !Version.TryParse(source.version, out var target))
                    return "包内技能版本无法识别";
                string label = "包内 " + source.version + " / ";
                var root = XYUnityAgentService.InstallPath;
                if (!Directory.Exists(root)) return label + "本工程未安装。" + entry;
                var receiptPath = Path.Combine(root, ".xy-agent-install.json");
                if (!File.Exists(receiptPath)) return label + "缺少安装记录，请核对本地技能，避免覆盖";
                var receipt = JsonUtility.FromJson<AgentInstallReceipt>(File.ReadAllText(receiptPath));
                if (receipt == null || receipt.owner != "com.yzj.xyhubtools/" + source.id ||
                    !Version.TryParse(receipt.version, out var installed) || !File.Exists(Path.Combine(root, "SKILL.md")))
                    return label + "安装记录或技能文件异常，请核对本地技能，避免覆盖";
                return label + "本工程记录 " + receipt.version +
                    (installed < target ? "。" + entry : installed > target ? "。请核对工程插件，避免降级" : "");
            }
            catch (Exception ex) { return "无法核对技能版本：" + ex.Message; }
        }

        private static bool WouldDowngrade(string source, string installed) =>
            (Version.TryParse(ScriptVersion(source), out var fromPackage)
                && Version.TryParse(ScriptVersion(installed), out var fromUser)
                && fromPackage < fromUser) || ToolCount(source) < ToolCount(installed);

        private static string ScriptVersion(string text)
        {
            var match = Regex.Match(text, "(?m)^SERVER_VERSION\\s*=\\s*\"([^\"]+)\"");
            return match.Success ? match.Groups[1].Value : "0.0.0";
        }

        private static int ToolCount(string text) => Regex.Matches(text, "\"name\"\\s*:\\s*\"unity_[^\"]+\"").Count;

        private static string ScriptHash(string path)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "");
        }

        /// <summary>
        /// project 体检不连 Unity，规则包只能从固定位置取，所以安装时把 Agent~/rules 复制过去。
        /// 用哈希比对，内容没变就不写盘。
        /// </summary>
        private static void InstallRulePacks()
        {
            string source = RulesSourceDir;
            if (!Directory.Exists(source))
                return;
            string target = Path.Combine(StableDir, "rules");
            foreach (string packDir in Directory.GetDirectories(source))
            {
                string file = Path.Combine(packDir, "rules.json");
                if (!File.Exists(file))
                    continue;
                string destination = Path.Combine(
                    target,
                    Path.GetFileName(packDir),
                    "rules.json"
                );
                try
                {
                    if (File.Exists(destination) && ScriptHash(file) == ScriptHash(destination))
                        continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    File.Copy(file, destination, true);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[XY Bridge] 规则包安装失败 " + file + ": " + ex.Message);
                }
            }
        }

        private static void InstallScript(string source, string destination)
        {
            if (File.Exists(destination) && ScriptHash(source) == ScriptHash(destination)) return;
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(source, temporary);
                if (File.Exists(destination))
                {
                    try
                    {
                        // 优先原子替换：中途失败不会留下半个脚本
                        File.Replace(temporary, destination, destination + ".previous");
                    }
                    catch (Exception ex)
                        when (ex is PlatformNotSupportedException
                            || ex is NotSupportedException
                            || ex is IOException
                            || ex is UnauthorizedAccessException)
                    {
                        // Mono 在 macOS / Linux 上对 File.Replace 支持不一致，
                        // 退回到「先备份再覆盖」：不是原子操作，但一定能装完
                        Debug.LogWarning(
                            "[XY Bridge] 原子替换不可用（" + ex.GetType().Name + "），改用备份+覆盖"
                        );
                        try
                        {
                            File.Copy(destination, destination + ".previous", true);
                        }
                        catch { }
                        File.Copy(temporary, destination, true);
                    }
                }
                else File.Move(temporary, destination);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        // ═══════════════════════════════════════════════════════════
        //  XYHub 面板入口
        // ═══════════════════════════════════════════════════════════

        public static void SetupAll()
        {
            if (!Directory.Exists(McpSourceDir))
            {
                var errorMsg =
                    "找不到 MCP~ 目录，请确认 XYHubTools 插件已正确放置。"
                    + "\n预期路径: "
                    + McpSourceDir;
                EditorUtility.DisplayDialog("XY Bridge", errorMsg, "确定");
                return;
            }

            bool pyOk = CopyPythonServer();
            bool vscOk = CreateVscodeConfig();
            bool codexOk = CreateCodexConfig();
            bool wbOk = EnsureWorkbuddyConfig();

            var msg = new StringBuilder();
            if (pyOk)
            {
                msg.AppendLine("✅ Hub 脚本已安装（配置只写一次，以后换工程无需再改）");
                msg.AppendLine("   " + StableScript);
            }
            else
                msg.AppendLine("⚠ Hub 脚本安装失败，请查看 Console");

            msg.AppendLine(vscOk ? "✅ VS Code 项目级配置已写入" : "⚠ VS Code 配置写入失败");
            msg.AppendLine(codexOk ? "✅ Codex 用户级配置已写入" : "⚠ Codex 配置写入失败");
            msg.AppendLine(
                wbOk
                    ? "✅ WorkBuddy 配置已写入（如未生效，去连接器管理页「信任」xybridge）"
                    : "⚠ WorkBuddy 配置未写入（需 python 在 PATH 中，或设置 XYBRIDGE_PYTHON）"
            );

            msg.AppendLine();
            msg.AppendLine("下一步:");
            msg.AppendLine("1. 无需额外 Python 依赖（2.0 起脚本只用标准库，不再需要 pywin32）");
            msg.AppendLine("2. Codex / VS Code 均使用 stdio，重启客户端或新开会话后生效");
            msg.AppendLine("3. 多开 Unity 时用 unity_list_projects 查看、unity_use_project 切换");
            msg.AppendLine("4. Pipeline 命令已改为 HTTP 直连，无需安装 Unity CLI");
            msg.AppendLine("   " + XY.PipelineBootstrap.PipelineInstaller.Status);

            EditorUtility.DisplayDialog("XY Bridge — 安装完成", msg.ToString(), "确定");
        }

        public static void CopyPythonServerOnly()
        {
            CopyPythonServer();
        }

        public static void CreateCodexConfigOnly()
        {
            CreateCodexConfig();
        }

        public static void CreateVscodeConfigOnly()
        {
            CreateVscodeConfig();
        }

        public static void EnsureWorkbuddyConfigOnly()
        {
            EnsureWorkbuddyConfig();
        }

        // ═══════════════════════════════════════════════════════════
        //  实现
        // ═══════════════════════════════════════════════════════════

        private static string _pythonCommand;

        /// <summary>
        /// 解析可用的 Python 解释器命令名。
        /// macOS / Linux 上 `python` 经常不存在或指向 Python 2，必须优先试 python3；
        /// Windows 上 `python` 可能是 Microsoft Store 的占位程序（运行会弹商店），
        /// 所以不能只看 PATH，要真的执行一次并确认能打印版本号。
        /// </summary>
        internal static string ResolvePythonCommand()
        {
            if (!string.IsNullOrEmpty(_pythonCommand))
                return _pythonCommand;

            string overrideValue = Environment.GetEnvironmentVariable("XYBRIDGE_PYTHON");
            if (!string.IsNullOrEmpty(overrideValue))
                return _pythonCommand = overrideValue;

            bool windows = Application.platform == RuntimePlatform.WindowsEditor;
            string[] candidates = windows
                ? new[] { "python", "python3" }
                : new[] { "python3", "python" };

            foreach (string candidate in candidates)
            {
                if (ProbePython(candidate, out string version))
                {
                    Debug.Log("[XY Bridge] 使用 Python 解释器: " + candidate + " (" + version + ")");
                    return _pythonCommand = candidate;
                }
            }

            // 都探测不到时退回平台默认值：让用户看到明确失败，而不是悄悄写一条跑不起来的配置
            Debug.LogWarning("[XY Bridge] 未探测到可用的 Python，配置将写入平台默认命令名。");
            return _pythonCommand = windows ? "python" : "python3";
        }

        private static bool ProbePython(string exe, out string version)
        {
            version = null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "-c \"import sys;print(sys.version.split()[0])\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null)
                        return false;
                    string stdout = p.StandardOutput.ReadToEnd().Trim();
                    p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(5000))
                    {
                        try
                        {
                            p.Kill();
                        }
                        catch { }
                        return false;
                    }
                    // 版本号形如 3.11.4；解析不出来就当作不可用（挡住 Store 占位程序）
                    if (p.ExitCode != 0 || stdout.Length == 0)
                        return false;
                    if (stdout.Split('.')[0] != "3")
                        return false;
                    version = stdout;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool CopyPythonServer()
        {
            try
            {
                string src = SourceScript;
                if (!File.Exists(src))
                {
                    Debug.LogError("[XY Bridge] 源文件不存在: " + src);
                    return false;
                }

                string sourceText = File.ReadAllText(src);
                if (ToolCount(sourceText) == 0) throw new InvalidDataException("安装源未定义 MCP 工具");
                if (File.Exists(StableScript))
                {
                    string installedText = File.ReadAllText(StableScript);
                    if (WouldDowngrade(sourceText, installedText))
                        throw new InvalidDataException("安装源版本或工具数量低于已安装脚本，已阻止覆盖。请更新当前工程的 MCP~ 安装源。");
                }

                // 1) 固定位置：Hub 模式的主副本，与工程无关，所有配置都指向它
                Directory.CreateDirectory(StableDir);
                InstallScript(src, StableScript);
                Debug.Log("[XY Bridge] 已安装 Hub 脚本: " + StableScript);

                // 1b) 规则包：project 体检不连 Unity，规则只能从固定位置取
                InstallRulePacks();

                // 2) 工程根目录：保留给旧的「一工程一脚本」配置，新配置不再引用
                InstallScript(src, Path.Combine(ProjectRoot, "xy_mcp_server.py"));
                _nextScriptCheck = 0;

                AssetDatabase.Refresh();
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError("[XY Bridge] 复制失败: " + ex.Message);
                return false;
            }
        }

        private static bool CreateCodexConfig()
        {
            try
            {
                if (string.IsNullOrEmpty(UserProfile))
                    return false;

                string codexDir = Path.Combine(UserProfile, ".codex");
                Directory.CreateDirectory(codexDir);

                string configPath = Path.Combine(codexDir, "config.toml");
                string config = File.Exists(configPath)
                    ? File.ReadAllText(configPath, Encoding.UTF8)
                    : "";

                // 清掉此前按工程生成的 [mcp_servers.xybridge_*]，只留一条固定条目
                config = RemoveManagedCodexServers(config);
                if (!config.EndsWith(Environment.NewLine) && config.Length > 0)
                    config += Environment.NewLine;
                config += Environment.NewLine + BuildCodexServerBlock(StableServerName);

                File.WriteAllText(configPath, config, new UTF8Encoding(false));
                Debug.Log(
                    "[XY Bridge] Codex MCP 配置已更新: "
                        + StableServerName
                        + " -> "
                        + StableScript
                );
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError("[XY Bridge] Codex 配置写入失败: " + ex.Message);
                return false;
            }
        }

        private static bool CreateVscodeConfig()
        {
            try
            {
                string vscodeDir = Path.Combine(ProjectRoot, ".vscode");
                Directory.CreateDirectory(vscodeDir);

                string configPath = Path.Combine(vscodeDir, "mcp.json");
                string existing = File.Exists(configPath)
                    ? File.ReadAllText(configPath, Encoding.UTF8)
                    : "";

                string merged;
                if (string.IsNullOrWhiteSpace(existing))
                {
                    merged = BuildVscodeMcpJson(StableServerName);
                }
                else
                {
                    // 合并而不是覆盖：保留用户已有的其它 MCP server 与顶层键（如 inputs），
                    // 只替换本工具自己的条目。旧实现整文件覆盖会丢掉用户配置。
                    try
                    {
                        merged = BuildMergedVscodeMcpJson(existing, StableServerName);
                    }
                    catch (Exception ex)
                    {
                        // 解析不了（例如语法错误）时不动用户的文件，避免误删配置
                        Debug.LogWarning(
                            "[XY Bridge] 现有 .vscode/mcp.json 无法解析，已保留原文件未修改。"
                                + "请手动合并 "
                                + StableServerName
                                + " 条目。原因: "
                                + ex.Message
                        );
                        return false;
                    }

                    string backupPath = configPath + ".bak";
                    if (!File.Exists(backupPath))
                        File.WriteAllText(backupPath, existing, new UTF8Encoding(false));
                }

                File.WriteAllText(configPath, merged, new UTF8Encoding(false));
                Debug.Log("[XY Bridge] VS Code MCP 配置已更新: " + configPath);
                AssetDatabase.Refresh();
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError("[XY Bridge] VS Code 配置写入失败: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 写 WorkBuddy 的 ~/.workbuddy-ai/mcp.json。
        /// JSON 合并交给 Hub 脚本自己完成（python 有 json 模块，比在 C# 里手搓合并可靠）：
        ///     python &lt;StableScript&gt; --install-config
        /// 该调用是幂等的：会清掉旧的 xybridge_&lt;工程名&gt; 条目，只保留一条 xybridge。
        /// </summary>
        private const string PrefToolProfile = "XYBridge_ToolProfile";

        internal static string ToolProfile
        {
            get => EditorPrefs.GetString(PrefToolProfile, "all");
            set => EditorPrefs.SetString(PrefToolProfile, string.IsNullOrEmpty(value) ? "all" : value);
        }

        private static string GroupsArgSuffix =>
            string.IsNullOrEmpty(ToolProfile) || ToolProfile == "all"
                ? ""
                : " --groups=" + ToolProfile;

        private static string BuildInstallConfigArgs()
        {
            return "\"" + StableScript + "\" --install-config" + GroupsArgSuffix;
        }

        private static string BuildCodexArgsArray(string script)
        {
            return string.IsNullOrEmpty(ToolProfile) || ToolProfile == "all"
                ? "[\"" + script + "\", \"--transport=stdio\"]"
                : "[\"" + script + "\", \"--transport=stdio\", \"--groups=" + EscapeTomlString(ToolProfile) + "\"]";
        }

        private static string BuildJsonArgsArray(string script)
        {
            return string.IsNullOrEmpty(ToolProfile) || ToolProfile == "all"
                ? "[\"" + script + "\", \"--transport=stdio\"]"
                : "[\"" + script + "\", \"--transport=stdio\", \"--groups=" + EscapeJsonString(ToolProfile) + "\"]";
        }

        private static bool EnsureWorkbuddyConfig()
        {
            try
            {
                if (!File.Exists(StableScript))
                {
                    Debug.LogWarning("[XY Bridge] Hub 脚本尚未安装，跳过 WorkBuddy 配置");
                    return false;
                }

                string python = ResolvePythonCommand();

                var psi = new ProcessStartInfo
                {
                    FileName = python,
                    Arguments = BuildInstallConfigArgs(),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };

                using (var p = Process.Start(psi))
                {
                    string stdout = p.StandardOutput.ReadToEnd();
                    string stderr = p.StandardError.ReadToEnd();
                    p.WaitForExit(15000);

                    if (p.ExitCode == 0 && !string.IsNullOrWhiteSpace(stdout))
                    {
                        Debug.Log("[XY Bridge] WorkBuddy 配置:\n" + stdout.Trim());
                        return true;
                    }

                    Debug.LogWarning(
                        "[XY Bridge] WorkBuddy 配置写入失败（exit="
                            + p.ExitCode
                            + "）: "
                            + (stderr.Trim() + stdout.Trim())
                    );
                    return false;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning(
                    "[XY Bridge] 未能调用 python 写 WorkBuddy 配置: "
                        + ex.Message
                        + "\n可设置环境变量 XYBRIDGE_PYTHON 指定解释器，或手动执行：\n"
                        + "python \""
                        + StableScript
                        + "\" --install-config"
                );
                return false;
            }
        }

        /// <summary>固定的 MCP server 名。</summary>
        internal static string GetCodexServerName()
        {
            return StableServerName;
        }

        private static string BuildCodexServerBlock(string serverName)
        {
            // 脚本用绝对路径，不再依赖 cwd —— 这样它和工程解耦，一份脚本服务所有工程
            string script = EscapeTomlString(StableScript);
            string python = EscapeTomlString(ResolvePythonCommand());
            return
                "[mcp_servers."
                + serverName
                + "]"
                + Environment.NewLine
                + "command = \""
                + python
                + "\""
                + Environment.NewLine
                + "args = "
                + BuildCodexArgsArray(script)
                + Environment.NewLine
                + "startup_timeout_sec = 30"
                + Environment.NewLine
                + "[mcp_servers."
                + serverName
                + ".env]"
                + Environment.NewLine
                + "PYTHONIOENCODING = \"utf-8\""
                + Environment.NewLine
                + "PYTHONUTF8 = \"1\""
                + Environment.NewLine;
        }

        private static string BuildVscodeMcpJson(string serverName)
        {
            return
                "{"
                + Environment.NewLine
                + "  \"servers\": {"
                + Environment.NewLine
                + "    \""
                + EscapeJsonString(serverName)
                + "\": "
                + BuildVscodeServerEntry(4)
                + Environment.NewLine
                + "  }"
                + Environment.NewLine
                + "}"
                + Environment.NewLine;
        }

        /// <summary>本工具的 VS Code server 条目（{type, command, args, env}），按给定缩进输出。</summary>
        private static string BuildVscodeServerEntry(int indent)
        {
            string p0 = new string(' ', indent);
            string p1 = new string(' ', indent + 2);
            string p2 = new string(' ', indent + 4);
            string script = EscapeJsonString(StableScript);
            string python = EscapeJsonString(ResolvePythonCommand());
            return
                "{"
                + Environment.NewLine
                + p1 + "\"type\": \"stdio\"," + Environment.NewLine
                + p1 + "\"command\": \"" + python + "\"," + Environment.NewLine
                + p1 + "\"args\": " + BuildJsonArgsArray(script) + "," + Environment.NewLine
                + p1 + "\"env\": {" + Environment.NewLine
                + p2 + "\"PYTHONIOENCODING\": \"utf-8\"," + Environment.NewLine
                + p2 + "\"PYTHONUTF8\": \"1\"" + Environment.NewLine
                + p1 + "}" + Environment.NewLine
                + p0 + "}";
        }

        /// <summary>
        /// 把本工具的条目合并进已有的 .vscode/mcp.json：
        ///   · 保留顶层除 servers 外的其它键（如 inputs）
        ///   · 保留 servers 下用户自己的其它 server（原文保留）
        ///   · 删除旧的 xybridge / xybridge_* 条目，再写入一条 xybridge
        /// 解析失败（非对象 / 结构异常）时抛异常，由调用方保留原文件。
        /// </summary>
        private static string BuildMergedVscodeMcpJson(string existingJson, string serverName)
        {
            var root = FlatJson.Parse(StripJsonComments(existingJson ?? ""));

            string serversRaw = "{}";
            if (root.TryGetValue("servers", out object serversVal))
            {
                if (!(serversVal is string s) || !s.TrimStart().StartsWith("{"))
                    throw new FormatException("\"servers\" 不是 JSON 对象");
                serversRaw = s;
            }
            var servers = FlatJson.Parse(serversRaw);

            var sb = new StringBuilder(1024);
            sb.Append('{').Append(Environment.NewLine);

            bool first = true;
            foreach (var kv in root)
            {
                if (string.Equals(kv.Key, "servers", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!first)
                    sb.Append(',').Append(Environment.NewLine);
                first = false;
                sb.Append("  ").Append(QuoteJson(kv.Key)).Append(": ").Append(JsonValueText(kv.Value));
            }
            if (!first)
                sb.Append(',').Append(Environment.NewLine);

            sb.Append("  \"servers\": {").Append(Environment.NewLine);
            bool firstServer = true;
            foreach (var kv in servers)
            {
                if (IsManagedServerName(kv.Key, serverName))
                    continue;
                if (!firstServer)
                    sb.Append(',').Append(Environment.NewLine);
                firstServer = false;
                sb.Append("    ").Append(QuoteJson(kv.Key)).Append(": ").Append(JsonValueText(kv.Value));
            }
            if (!firstServer)
                sb.Append(',').Append(Environment.NewLine);

            sb.Append("    ")
                .Append(QuoteJson(serverName))
                .Append(": ")
                .Append(BuildVscodeServerEntry(4))
                .Append(Environment.NewLine)
                .Append("  }")
                .Append(Environment.NewLine)
                .Append("}")
                .Append(Environment.NewLine);
            return sb.ToString();
        }

        private static bool IsManagedServerName(string name, string serverName)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            return string.Equals(name, serverName, StringComparison.OrdinalIgnoreCase)
                || name.StartsWith(serverName + "_", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// FlatJson 对嵌套值保留原文、对字符串给出去转义后的文本。
        /// 嵌套值（以 { 或 [ 开头）直接回写原文，其余按 JSON 字面量重新输出。
        /// </summary>
        private static string JsonValueText(object value)
        {
            if (value == null)
                return "null";
            if (value is bool b)
                return b ? "true" : "false";
            if (value is double d)
                return d.ToString("R", CultureInfo.InvariantCulture);
            string s = value as string ?? value.ToString();
            string trimmed = s.Trim();
            if (trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '['))
                return trimmed;
            return QuoteJson(s);
        }

        /// <summary>去掉 JSONC 的 // 与 /* */ 注释（字符串内部不动），便于解析带注释的 mcp.json。</summary>
        private static string StripJsonComments(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            var sb = new StringBuilder(text.Length);
            bool inStr = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inStr)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < text.Length)
                        sb.Append(text[++i]);
                    else if (c == '"')
                        inStr = false;
                    continue;
                }
                if (c == '"')
                {
                    inStr = true;
                    sb.Append(c);
                    continue;
                }
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    while (i < text.Length && text[i] != '\n')
                        i++;
                    if (i < text.Length)
                        sb.Append('\n');
                    continue;
                }
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/'))
                        i++;
                    i++; // 停在 '/' 上，交给 for 的 i++ 跳过
                    continue;
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>JSON 字符串字面量转义（含控制字符）。</summary>
        private static string QuoteJson(string value)
        {
            string s = value ?? "";
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        /// <summary>
        /// 删除本工具此前写过的所有 [mcp_servers.xybridge*] 表（含 .env 子表）。
        /// 只匹配本工具的命名空间，不碰用户其它 mcp_servers。
        /// </summary>
        private static string RemoveManagedCodexServers(string config)
        {
            if (string.IsNullOrEmpty(config))
                return "";

            string[] lines = config.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var sb = new StringBuilder();
            bool skipping = false;
            var managed = new Regex(
                @"^\[mcp_servers\.xybridge(_[A-Za-z0-9_-]+)?(\.env)?\]$",
                RegexOptions.Compiled
            );

            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                bool isTable = trimmed.StartsWith("[") && trimmed.EndsWith("]");
                if (isTable)
                    skipping = managed.IsMatch(trimmed);

                if (!skipping)
                    sb.AppendLine(line);
            }

            return Regex
                .Replace(
                    sb.ToString(),
                    @"(\r?\n){3,}",
                    Environment.NewLine + Environment.NewLine
                )
                .TrimEnd();
        }

        private static string EscapeTomlString(string value)
        {
            return (value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string EscapeJsonString(string value)
        {
            return (value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
    }
}
