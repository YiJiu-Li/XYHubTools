// ═══════════════════════════════════════════════════════════════
//  SnippetCompiler — 代码片段 Roslyn 编译流水线
// ═══════════════════════════════════════════════════════════════

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Assembly = System.Reflection.Assembly;

namespace Framework.XYEditor.Bridge
{
    internal static class SnippetCompiler
    {
        // ───────────────── 编译选项 ─────────────────
        // ParseOptions 刻意不做静态字段：预处理器符号每次编译现取，
        // 否则改了 Scripting Define Symbols / 切了构建目标都不会刷新，
        // 而且静态初始化可能落在非主线程上（Editor API 只能在主线程读）。
        internal static CSharpParseOptions ParseOptions => CompilationService.ProjectParseOptions();

        internal static readonly CSharpCompilationOptions CompilationOptions =
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Release,
                allowUnsafe: false,
                assemblyIdentityComparer: DesktopAssemblyIdentityComparer.Default
            );

        private static int _assemblyCounter;
        internal static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private const int SnippetCacheCapacity = 64;
        private static readonly object SnippetCacheLock = new object();
        private static readonly Dictionary<string, CompiledAsyncSnippet> SnippetCache =
            new Dictionary<string, CompiledAsyncSnippet>(StringComparer.Ordinal);
        private static readonly LinkedList<string> SnippetCacheLru = new LinkedList<string>();

        private static string ComputeSnippetCacheKey(string code, CSharpParseOptions parseOptions)
        {
            string defines = parseOptions != null
                ? string.Join(",", parseOptions.PreprocessorSymbolNames)
                : "";
            using (var sha = SHA256.Create())
            {
                byte[] bytes = Utf8NoBom.GetBytes((code ?? "") + "\0" + defines);
                byte[] hash = sha.ComputeHash(bytes);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        // ═══════════════════════════════════════════════════════════════
        //  公开编译入口
        // ═══════════════════════════════════════════════════════════════

        internal static CompiledAsyncSnippet Compile(string code)
        {
            CSharpParseOptions parseOptions = ParseOptions;
            string cacheKey = ComputeSnippetCacheKey(code, parseOptions);
            lock (SnippetCacheLock)
            {
                if (SnippetCache.TryGetValue(cacheKey, out var cached))
                {
                    SnippetCacheLru.Remove(cacheKey);
                    SnippetCacheLru.AddLast(cacheKey);
                    return cached;
                }
            }

            string usings,
                body;
            CompilationService.SplitUsings(code, out usings, out body);

            CompiledAsyncSnippet snippet;
            string primaryError;
            if (TryCompile(body, usings, false, parseOptions, out snippet, out primaryError))
            {
                CacheSnippet(cacheKey, snippet);
                return snippet;
            }

            string fallbackError = null;
            if (LooksLikeExpression(body, parseOptions)
                && TryCompile(body, usings, true, parseOptions, out snippet, out fallbackError))
            {
                CacheSnippet(cacheKey, snippet);
                return snippet;
            }

            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(primaryError))
                sb.Append(primaryError);
            if (
                !string.IsNullOrEmpty(fallbackError)
                && !string.Equals(primaryError, fallbackError, StringComparison.Ordinal)
            )
            {
                if (sb.Length > 0)
                    sb.Append("\n\nexpression fallback:\n");
                sb.Append(fallbackError);
            }
            throw new Exception(
                sb.Length > 0 ? sb.ToString() : "unknown async compilation failure"
            );
        }

        private static bool LooksLikeExpression(string body, CSharpParseOptions parseOptions)
        {
            if (string.IsNullOrWhiteSpace(body))
                return false;
            try
            {
                var expr = SyntaxFactory.ParseExpression(body, options: parseOptions);
                return !expr.ContainsDiagnostics;
            }
            catch
            {
                return false;
            }
        }

        private static void CacheSnippet(string key, CompiledAsyncSnippet snippet)
        {
            if (snippet == null) return;
            lock (SnippetCacheLock)
            {
                if (SnippetCache.ContainsKey(key))
                {
                    SnippetCacheLru.Remove(key);
                    SnippetCacheLru.AddLast(key);
                    SnippetCache[key] = snippet;
                    return;
                }
                while (SnippetCache.Count >= SnippetCacheCapacity && SnippetCacheLru.First != null)
                {
                    string oldest = SnippetCacheLru.First.Value;
                    SnippetCacheLru.RemoveFirst();
                    SnippetCache.Remove(oldest);
                }
                SnippetCache[key] = snippet;
                SnippetCacheLru.AddLast(key);
            }
        }

        internal static bool TryCompile(
            string bodyCode,
            string leadingUsings,
            bool expressionMode,
            CSharpParseOptions parseOptions,
            out CompiledAsyncSnippet snippet,
            out string error
        )
        {
            snippet = null;
            error = null;
            const string hostTypeName = "__YZJAsyncSnippetHost";
            const string fullTypeName =
                "Framework.XYEditor.Bridge.RuntimeSnippets.__YZJAsyncSnippetHost";

            string source = BuildSource(hostTypeName, leadingUsings, bodyCode, expressionMode);
            SyntaxTree syntaxTree;
            try
            {
                syntaxTree = CSharpSyntaxTree.ParseText(
                    source,
                    parseOptions ?? ParseOptions,
                    path: "YZJRuntimeAsyncSnippet.cs",
                    encoding: Utf8NoBom
                );
            }
            catch (Exception ex)
            {
                error = "parse failed: " + ex;
                return false;
            }

            string assemblyName =
                "__YZJRuntimeAsync_" + Interlocked.Increment(ref _assemblyCounter).ToString("X8");
            var compilation = CSharpCompilation.Create(
                assemblyName,
                syntaxTrees: new[] { syntaxTree },
                references: CompilationService.EnsureReferences(),
                options: CompilationOptions
            );

            using (var peStream = new MemoryStream(16 * 1024))
            {
                EmitResult emitResult;
                try
                {
                    emitResult = compilation.Emit(peStream);
                }
                catch (Exception ex)
                {
                    error = "emit failed: " + ex;
                    return false;
                }

                if (!emitResult.Success)
                {
                    error = CompilationService.FormatErrors(emitResult.Diagnostics);
                    return false;
                }

                try
                {
                    byte[] bytes = peStream.ToArray();
                    Assembly assembly = Assembly.Load(bytes);
                    Type hostType = assembly.GetType(fullTypeName, true);
                    MethodInfo m = hostType.GetMethod(
                        "ExecuteAsync",
                        BindingFlags.Public | BindingFlags.Static
                    );
                    if (m == null)
                    {
                        error = "missing ExecuteAsync method";
                        return false;
                    }
                    var executor =
                        (Func<ScriptGlobals, ExecuteCodeContext, CancellationToken, Task<object>>)
                            Delegate.CreateDelegate(
                                typeof(Func<
                                    ScriptGlobals,
                                    ExecuteCodeContext,
                                    CancellationToken,
                                    Task<object>
                                >),
                                m
                            );
                    snippet = new CompiledAsyncSnippet(executor);
                    return true;
                }
                catch (Exception ex)
                {
                    error = "assembly load failed: " + ex;
                    return false;
                }
            }
        }

        // ═══════════════════════════════════════════════════════════════
        //  代码片段宿主源码生成
        // ═══════════════════════════════════════════════════════════════

        internal static string BuildSource(
            string hostTypeName,
            string leadingUsings,
            string bodyCode,
            bool expressionMode
        )
        {
            var sb = new StringBuilder(4096);
            sb.AppendLine("using System;");
            sb.AppendLine("using System.IO;");
            sb.AppendLine("using System.Text;");
            sb.AppendLine("using System.Linq;");
            sb.AppendLine("using System.Reflection;");
            sb.AppendLine("using System.Threading;");
            sb.AppendLine("using System.Threading.Tasks;");
            sb.AppendLine("using System.Collections;");
            sb.AppendLine("using System.Collections.Generic;");
            sb.AppendLine("using UnityEngine;");
            sb.AppendLine("using UnityEngine.SceneManagement;");
            sb.AppendLine("using UnityEngine.UI;");
            sb.AppendLine("using UnityEditor;");
            sb.AppendLine("using UnityEditor.SceneManagement;");
            sb.AppendLine("using UnityEditor.Animations;");
            sb.AppendLine("using static UnityEngine.Object;");
            sb.AppendLine("using Object = UnityEngine.Object;");
            if (!string.IsNullOrWhiteSpace(leadingUsings))
                sb.AppendLine(leadingUsings);

            sb.AppendLine("namespace Framework.XYEditor.Bridge.RuntimeSnippets");
            sb.AppendLine("{");
            sb.Append("    public static class ").AppendLine(hostTypeName);
            sb.AppendLine("    {");
            sb.AppendLine(
                "        public static async global::System.Threading.Tasks.Task<object> ExecuteAsync("
                    + "global::Framework.XYEditor.Bridge.ScriptGlobals globals, "
                    + "global::Framework.XYEditor.Bridge.ExecuteCodeContext ctx, "
                    + "global::System.Threading.CancellationToken cancellationToken)"
            );
            sb.AppendLine("        {");
            sb.AppendLine(
                "            var print = new global::System.Action<object>(globals.print);"
            );
            sb.AppendLine(
                "            var printJson = new global::System.Action<object>(globals.printJson);"
            );
            sb.AppendLine("            var clear = new global::System.Action(globals.clear);");
            sb.AppendLine("            var ct = cancellationToken;");
            sb.AppendLine("            ctx.ThrowIfCancellationRequested();");
            sb.AppendLine("            #line 1");

            if (expressionMode)
            {
                if (string.IsNullOrWhiteSpace(bodyCode))
                    sb.AppendLine("            return null;");
                else
                {
                    sb.Append("            return (object)(");
                    sb.Append(bodyCode);
                    sb.AppendLine(");");
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(bodyCode))
                    sb.AppendLine(bodyCode);
                sb.AppendLine("            return null;");
            }
            sb.AppendLine("            #line default");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}
