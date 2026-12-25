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
        public void InvalidPathsAndCursor()
        {
            Assert.IsFalse(AssetPreviewService.AssetPath("Assets/../Secret.png"));
            Assert.IsFalse(AssetPreviewService.AssetPath("Packages/Others"));
            Assert.IsTrue(AssetPreviewService.AssetPath("Assets/UI/bar.png"));
            StringAssert.Contains("mismatched",AssetSearch.Read("{\"filter\":\"t:Mesh\",\"cursor\":\"unknown\"}",false));
        }

        [Test]
        public void PartialPreviewFailure()
        {
            var result=AssetPreviewService.Execute("{\"op\":\"batch\",\"paths\":\"../a.png,../b.png\",\"maxResults\":1}");
            StringAssert.Contains("\"failed\":1",result);
            StringAssert.Contains("\"truncated\":true",result);
            StringAssert.Contains("\"status\":\"failed\"",result);
        }

        [Test]
        public void DifferenceRespectsScopeAndThreshold()
        {
            var dir=System.IO.Path.Combine(System.IO.Path.GetTempPath(),System.Guid.NewGuid().ToString("N"));
            try
            {
                var data=new byte[16];
                var first=ReviewImages.Compare(dir,data,2,2,"a",null,12);
                var id=first.Split('"')[3];
                Assert.Throws<System.ArgumentException>(()=>ReviewImages.Compare(dir,data,2,2,"b",id,12));
                var next=(byte[])data.Clone();
                next[0]=13; next[4]=12;
                var result=ReviewImages.Compare(dir,next,2,2,"a",id,12);
                StringAssert.Contains("\"changedPixels\":1",result);
                StringAssert.Contains("[0,1,0,1]",result);
            }
            finally { if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir,true); }
        }

        [Test]
        public void GamePngKeepsRgbAndDropsAlpha()
        {
            var png=ReviewImages.GamePng(new byte[]{10,20,30,0,100,150,200,127},2,1);
            Assert.AreEqual(2,png[25]); // PNG IHDR truecolour
            var t=new UnityEngine.Texture2D(2,1);
            try
            {
                Assert.IsTrue(UnityEngine.ImageConversion.LoadImage(t,png));
                var row=t.GetPixels32();
                Assert.AreEqual(new UnityEngine.Color32(10,20,30,255),row[0]);
                Assert.AreEqual(new UnityEngine.Color32(100,150,200,255),row[1]);
            }
            finally { UnityEngine.Object.DestroyImmediate(t); }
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
