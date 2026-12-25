using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using UnityEditor.Compilation;
using UnityEngine;

namespace Framework.XYEditor.Bridge
{
    internal static class SymbolReview
    {
        [Serializable] internal class Query { public string path, symbol; public int line; }
        [Serializable] internal class Edge { public string path, kind, from, to; public int line; }
        [Serializable] internal class Report
        {
            public bool ok = true;
            public int files, unresolved;
            public List<string> symbols = new List<string>();
            public List<string> limits = new List<string>();
            public List<Edge> edges = new List<Edge>();
        }

        // Only snapshot Unity API data on the main thread. No snippets or project code are executed.
        static int busy;
        internal static async Task<string> Run(string json)
        {
            if (Interlocked.Exchange(ref busy, 1) != 0) return XyJ.Fail("Semantic scan busy");
            try
            {
                var ready = new TaskCompletionSource<UnityEditor.Compilation.Assembly[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                YZJBridge.PostToMainThread(() =>
                {
                    try { ready.SetResult(CompilationPipeline.GetAssemblies(AssembliesType.Editor)); }
                    catch (Exception ex) { ready.SetException(ex); }
                });
                var assemblies = await ready.Task.ConfigureAwait(false);
                var q = JsonUtility.FromJson<Query>(json);
                return await Task.Run(() =>
                {
                    var owner = assemblies.FirstOrDefault(a => a.sourceFiles.Any(s => Rel(s) == q.path));
                    if (owner == null || !q.path.StartsWith("Assets/", StringComparison.Ordinal))
                        return XyJ.Fail("File not in active Assets compilation");
                    var report = new Report();
                    long remaining = 24000000;
                    foreach (var asm in assemblies.Where(a => a == owner || a.assemblyReferences.Any(r => r.name == owner.name))
                                                  .OrderByDescending(a => a == owner))
                    {
                        var opts = new CSharpParseOptions(LanguageVersion.CSharp9, preprocessorSymbols: asm.defines);
                        var trees = new List<SyntaxTree>();
                        foreach (var path in asm.sourceFiles.Select(Rel).OrderByDescending(s => s == q.path))
                        {
                            if (!path.StartsWith("Assets/", StringComparison.Ordinal)) continue;
                            if (report.files >= 900 || (remaining -= new FileInfo(path).Length) < 0)
                            {
                                report.limits.Add("source budget reached");
                                break;
                            }
                            trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(path), opts, path));
                            report.files++;
                        }
                        if (trees.Count == 0) continue;
                        var references = asm.allReferences.Distinct().Select(p => ReferenceBuilder.GetCachedReference(Path.GetFullPath(p)))
                            .Where(r => r != null).ToList();
                        var compilation = CSharpCompilation.Create(asm.name, trees, references,
                            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe:true));
                        Analyze(compilation, q, report);
                        if (report.symbols.Count == 0) return XyJ.Fail("No matching active declaration");
                    }
                    if (report.symbols.Count == 0) return XyJ.Fail("Declaration unavailable within scan budget");
                    return JsonUtility.ToJson(report);
                });
            }
            finally { Interlocked.Exchange(ref busy, 0); }
        }

        static string Rel(string path)
        {
            path = path.Replace('\\','/');
            string root = BridgeServer.ProjectRoot.Replace('\\','/').TrimEnd('/') + "/";
            return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path.Substring(root.Length) : path;
        }

        static ISymbol Caller(SemanticModel model, int position)
        {
            var symbol = model.GetEnclosingSymbol(position);
            while (symbol is IMethodSymbol m && m.MethodKind == MethodKind.AnonymousFunction)
                symbol = m.ContainingSymbol;
            return symbol;
        }

        static string Id(ISymbol symbol)
        {
            if (symbol is IMethodSymbol method && method.ReducedFrom != null) symbol = method.ReducedFrom;
            if (symbol == null) return "";
            return symbol.ContainingAssembly?.Name + "/" +
                (symbol.OriginalDefinition.GetDocumentationCommentId() ?? symbol.ToDisplayString());
        }

        static void Analyze(CSharpCompilation compilation, Query query, Report report)
        {
            var target = compilation.SyntaxTrees.FirstOrDefault(t => t.FilePath == query.path);
            if (target != null)
            {
                var model = compilation.GetSemanticModel(target);
                foreach (var node in target.GetRoot().DescendantNodes().OfType<MemberDeclarationSyntax>())
                {
                    var declared = model.GetDeclaredSymbol(node);
                    if (declared == null || declared.Name != query.symbol) continue;
                    var span = node.GetLocation().GetLineSpan();
                    if (query.line > 0 && (query.line <= span.StartLinePosition.Line || query.line > span.EndLinePosition.Line + 1)) continue;
                    report.symbols.Add(Id(declared));
                }
            }
            if (report.symbols.Count == 0) return;
            var wanted = new HashSet<string>(report.symbols);
            bool Hit(ISymbol s) => s != null && (wanted.Contains(Id(s)) || wanted.Contains(Id(s.ContainingType)));
            foreach (var tree in compilation.SyntaxTrees)
            {
                if (tree != target && !tree.GetText().ToString().Contains(query.symbol)) continue;
                var model = compilation.GetSemanticModel(tree);
                foreach (var node in tree.GetRoot().DescendantNodes())
                {
                    if (report.edges.Count >= 256) { report.limits.Add("edge budget reached"); return; }
                    void Link(string kind, ISymbol from, ISymbol to)
                    {
                        if (!Hit(from) && !Hit(to)) return;
                        if (to == null) { report.unresolved++; return; }
                        report.edges.Add(new Edge { path=tree.FilePath, line=node.GetLocation().GetLineSpan().StartLinePosition.Line+1,
                            from=Id(from), to=Id(to), kind=kind });
                    }
                    if (node is MethodDeclarationSyntax method)
                    {
                        var m = model.GetDeclaredSymbol(method);
                        if (m?.OverriddenMethod != null) Link("override", m, m.OverriddenMethod);
                        if (m != null && (Hit(m) || m.Name == query.symbol))
                            foreach (var iface in m.ContainingType.AllInterfaces)
                                foreach (var member in iface.GetMembers(m.Name))
                                    if (SymbolEqualityComparer.Default.Equals(m.ContainingType.FindImplementationForInterfaceMember(member),m))
                                        Link("implements",m,member);
                    }
                    else if (node is BaseTypeSyntax parent)
                        Link("inherits",model.GetDeclaredSymbol(parent.Parent.Parent),model.GetTypeInfo(parent.Type).Type);
                    else if (node is InvocationExpressionSyntax call)
                    {
                        var from = Caller(model,call.SpanStart);
                        var called = model.GetSymbolInfo(call).Symbol;
                        Link(call.Ancestors().OfType<AwaitExpressionSyntax>().Any() ? "await" : "call",from,called);
                        if (called?.Name == "AddListener" || called?.Name == "RemoveListener")
                            foreach (var arg in call.ArgumentList.Arguments)
                                Link(called.Name,from,model.GetSymbolInfo(arg.Expression).Symbol);
                    }
                    else if (node is AssignmentExpressionSyntax assign &&
                        (assign.IsKind(SyntaxKind.AddAssignmentExpression) || assign.IsKind(SyntaxKind.SubtractAssignmentExpression)))
                    {
                        var lhs = model.GetSymbolInfo(assign.Left).Symbol;
                        if (lhs is IEventSymbol || model.GetTypeInfo(assign.Left).Type?.TypeKind == TypeKind.Delegate)
                        {
                            var from = Caller(model,assign.SpanStart);
                            Link("event",from,lhs);
                            Link(assign.OperatorToken.Text,from,model.GetSymbolInfo(assign.Right).Symbol);
                        }
                    }
                }
            }
        }

        internal static Report Fixture(string source, string symbol, int line)
        {
            var tree = CSharpSyntaxTree.ParseText(source, path:"Test.cs");
            var report = new Report();
            Analyze(CSharpCompilation.Create("Tests",new[]{tree},CompilationService.EnsureReferences()),
                new Query {path="Test.cs", symbol=symbol,line=line},report);
            return report;
        }
    }
}
