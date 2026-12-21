using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Framework.XYEditor.Bridge.VerifyTests
{
    public class XYLifecycleEditTests
    {
        // Keep all fixture objects in a private preview scene. Never switch the active scene.
        sealed class EditorSkySlot : XYLifecycleCase.ISkySlot, IDisposable
        {
            readonly Scene scene;
            Material baseline, shared;
            MeshRenderer sky;
            const string ManagerPrefix = "XYVerify.ManagerProxy.";
            public EditorSkySlot(Shader shader)
            {
                scene = EditorSceneManager.NewPreviewScene();
                try {
                    if (!scene.IsValid() || !EditorSceneManager.IsPreviewScene(scene))
                        throw new InvalidOperationException("Fixture preview scene unavailable");
                    baseline = new Material(shader) {hideFlags = HideFlags.HideAndDontSave};
                    shared = new Material(shader) {hideFlags = HideFlags.HideAndDontSave};
                    sky = CreateRoot("XYVerify.SkyTarget", typeof(MeshRenderer)).GetComponent<MeshRenderer>();
                    sky.sharedMaterial = baseline;
                } catch { Dispose(); throw; }
            }
            public object Material { get => sky.sharedMaterial; set => sky.sharedMaterial = (Material)value; }
            public object Baseline => baseline;
            public object Shared => shared;
            public string Identity(object v) => ((Material)v).GetInstanceID().ToString();
            GameObject CreateRoot(string name, params Type[] components)
            {
                // On Unity 2022.3 ObjectFactory can route preview targets back to the active stage.
                var go = EditorUtility.CreateGameObjectWithHideFlags(name, HideFlags.HideAndDontSave, components);
                try {
                    SceneManager.MoveGameObjectToScene(go, scene);
                    if (go.scene != scene || !go.activeInHierarchy || go.transform.parent != null)
                        throw new InvalidOperationException("Invalid preview scene root " + name);
                    return go;
                } catch {
                    UnityEngine.Object.DestroyImmediate(go);
                    throw;
                }
            }
            // Include disabled leftovers that should have been destroyed on exit.
            public int ManagerCount => scene.GetRootGameObjects().Count(x => x.name.StartsWith(ManagerPrefix,StringComparison.Ordinal));
            public void RegisterManager(string id) => CreateRoot(ManagerPrefix + id);
            public void RemoveManager(string id) {
                foreach (var go in scene.GetRootGameObjects())
                    if (go.name == ManagerPrefix + id) UnityEngine.Object.DestroyImmediate(go);
            }
            public void Dispose() {
                if (scene.IsValid() && EditorSceneManager.IsPreviewScene(scene)) EditorSceneManager.ClosePreviewScene(scene);
                if (shared) UnityEngine.Object.DestroyImmediate(shared);
                if (baseline) UnityEngine.Object.DestroyImmediate(baseline);
            }
        }
        static void Check(string mode)
        {
            var shader = Shader.Find("Hidden/InternalErrorShader");
            if (!shader) Assert.Inconclusive("Fixture shader unavailable");
            var active = SceneManager.GetActiveScene();
            var wasDirty = active.isDirty;
            var roots = active.rootCount;
            string json; string status;
            using (var slot = new EditorSkySlot(shader))
            {
                var report = XYLifecycleCase.Run(mode,slot); status = report.status;
                string tag = "[" + report.module + "] " + mode + " " + status;
                Application.LogCallback observe = (text, stack, type) => {
                    if (text == tag) report.fixtureConsoleLog = text;
                };
                Application.logMessageReceived += observe;
                try { Debug.Log(tag); }
                finally { Application.logMessageReceived -= observe; }
                json = JsonUtility.ToJson(report);
            }
            Assert.AreEqual(active, SceneManager.GetActiveScene(), "Active scene changed");
            Assert.AreEqual(roots, active.rootCount, "Fixture left objects in the active scene");
            Assert.AreEqual(wasDirty, active.isDirty, "Active scene dirtiness changed");
            if (status != "passed") Assert.Fail("XYVERIFY1:" + json);
            Assert.Pass("XYVERIFY1:" + json);
        }
        [Test] public void NormalEntryExit() => Check("normal");
        [Test] public void FastExitBeforeLoad() => Check("fast");
        [Test] public void GuardedDelayedA() => Check("guarded");
        [Test] public void StaleWriteNegativeControl() => Check("stale");
    }
}
