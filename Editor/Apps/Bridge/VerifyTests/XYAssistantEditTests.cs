using System.Linq;
using NUnit.Framework;

namespace Framework.XYEditor.Bridge.VerifyTests
{
    public class XYAssistantEditTests
    {
        [Test]
        public void InactiveUiEvidence()
        {
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            try
            {
                var go = UnityEditor.EditorUtility.CreateGameObjectWithHideFlags("XYVerify.HiddenUI",
                    UnityEngine.HideFlags.HideAndDontSave, typeof(UnityEngine.RectTransform), typeof(UnityEngine.UI.Image));
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go,scene);
                go.SetActive(false);
                var report = new VisualReview.Result();
                VisualReview.Inspect(report, go.name);
                Assert.AreEqual("inactive",report.findings.Single().problem);
            }
            finally { UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene); }
        }

        [Test]
        public void LayoutBounds()
        {
            var screen = new UnityEngine.Rect(0,0,100,100);
            Assert.IsNull(VisualReview.BoundsIssue(screen,screen));
            Assert.AreEqual("zero_size",VisualReview.BoundsIssue(new UnityEngine.Rect(),screen));
            Assert.AreEqual("outside_view",VisualReview.BoundsIssue(new UnityEngine.Rect(200,10,20,20),screen));
            Assert.AreEqual("partially_clipped",VisualReview.BoundsIssue(new UnityEngine.Rect(-5,10,20,20),screen));
        }

        [Test]
        public void SemanticLinks()
        {
            const string source = @"using System; using System.Threading.Tasks;
class Base { public virtual Task Load(int a) => Task.CompletedTask; }
class Child : Base {
    public override Task Load(int a) => Task.CompletedTask;
    public void Load(string a) {}
    event Action Done;
    void Finish(){}
    async void Run(){ await Load(1); Load(""x""); Done += Finish; }
}";
            var load = SymbolReview.Fixture(source, "Load", 4);
            Assert.AreEqual(1,load.symbols.Count);
            CollectionAssert.AreEquivalent(new[]{"override","await"},load.edges.Select(e=>e.kind));
            Assert.IsTrue(SymbolReview.Fixture(source,"Base",0).edges.Any(e=>e.kind=="inherits"));
            Assert.IsTrue(SymbolReview.Fixture(source,"Finish",0).edges.Any(e=>e.kind=="+="));
        }
    }
}
