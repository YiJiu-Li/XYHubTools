using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Framework.XYEditor.Bridge
{
    internal static class ModelPreview
    {
        // Draw shared meshes into Unity's isolated preview scene. No prefab callbacks or
        // MonoBehaviours are instantiated. Particle/UI-only assets need a separate review.
        internal static string Render(string path,int size)
        {
            if (!AssetPreviewService.AssetPath(path) || !path.EndsWith(".prefab",StringComparison.Ordinal))
                return XyJ.Fail("Expected exact Assets/... prefab");
            var asset=AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!asset || AssetDatabase.GetAssetPath(asset)!=path) return XyJ.Fail("Prefab not found");
            var renderers=asset.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length>1500) return XyJ.Fail("Too many renderers; use a smaller model");
            var preview=new PreviewRenderUtility();
            try
            {
                int draws=0;
                Bounds bounds=default;
                foreach (var r in renderers)
                {
                    Mesh mesh=r is SkinnedMeshRenderer skin ? skin.sharedMesh :
                        r is MeshRenderer ? r.GetComponent<MeshFilter>()?.sharedMesh : null;
                    if (!mesh || !r.enabled) continue;
                    var materials=r.sharedMaterials;
                    for (int i=0;i<Math.Min(materials.Length,mesh.subMeshCount);i++)
                    {
                        if (!materials[i]) continue;
                        if (draws++==0) bounds=r.bounds;
                        else bounds.Encapsulate(r.bounds);
                        preview.DrawMesh(mesh,r.localToWorldMatrix,materials[i],i);
                    }
                }
                if (draws==0) return XyJ.Fail("No previewable meshes; use UI or runtime capture");
                var camera=preview.camera;
                float radius=Mathf.Max(.01f,bounds.extents.magnitude);
                camera.transform.rotation=Quaternion.Euler(17,-32,0);
                camera.transform.position=bounds.center-camera.transform.forward*(radius*3.1f);
                camera.fieldOfView=42;
                camera.aspect=1;
                camera.nearClipPlane=radius*.05f;
                camera.farClipPlane=radius*6;
                camera.clearFlags=CameraClearFlags.SolidColor;
                camera.backgroundColor=new Color(.18f,.2f,.23f);
                preview.lights[0].intensity=1.3f;
                preview.lights[0].transform.rotation=Quaternion.Euler(40,20,0);
                preview.lights[1].intensity=.6f;
                preview.ambientColor=Color.gray;
                preview.BeginStaticPreview(new Rect(0,0,size,size));
                preview.Render(true);
                var image=preview.EndStaticPreview();
                try
                {
                    if (!image) return XyJ.Fail("Preview unavailable");
                    var png=image.EncodeToPNG();
                    var file=ReviewImages.Write(Path.Combine(BridgeServer.ProjectRoot,"Library","XYPreviews"),"model",png);
                    return "{\"ok\":true,\"path\":"+XyJ.Q(file)+",\"draws\":"+draws+
                        ",\"scope\":\"isolated shared meshes including inactive nodes, no scripts, animation, UI or particles\"}";
                }
                finally { if (image) UnityEngine.Object.DestroyImmediate(image); }
            }
            finally { preview.Cleanup(); }
        }
    }
}