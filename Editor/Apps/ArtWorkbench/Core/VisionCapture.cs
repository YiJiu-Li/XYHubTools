using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Framework.XYEditor.ArtWorkbench
{
    /// <summary>
    /// 素材双视角缩略图渲染 + 实时场景相机截屏（供 AI 看懂当前画面）。
    /// </summary>
    public static class VisionCapture
    {
        const int Side = 256;
        static float Largest(Vector3 v) => Mathf.Max(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

        static Bounds Extent(GameObject root)
        {
            bool any = false;
            Bounds all = default;
            void Add(Bounds box)
            {
                if (!any) { all = box; any = true; }
                else all.Encapsulate(box);
            }
            foreach (var r in root.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled) continue;
                if (!(r is ParticleSystemRenderer))
                {
                    Add(r.bounds);
                    continue;
                }
                var ps = r.GetComponent<ParticleSystem>();
                if (!ps) continue;
                var m = ps.main;
                var space = m.simulationSpace == ParticleSystemSimulationSpace.World ? null :
                    m.simulationSpace == ParticleSystemSimulationSpace.Custom ? m.customSimulationSpace : ps.transform;
                float unit = m.scalingMode == ParticleSystemScalingMode.Hierarchy ? Largest(ps.transform.lossyScale) :
                    m.scalingMode == ParticleSystemScalingMode.Local ? Largest(ps.transform.localScale) : 1f;
                var data = new ParticleSystem.Particle[ps.particleCount];
                int n = ps.GetParticles(data);
                for (int k = 0; k < n; k++)
                {
                    var point = data[k].position;
                    if (space) point = space.TransformPoint(point);
                    Add(new Bounds(point, Vector3.one * unit * Largest(data[k].GetCurrentSize3D(ps))));
                }
            }
            if (!any || !(Largest(all.size) > .00001f) || Largest(all.size) > 1e6f) return default;
            return all;
        }

        static void Aim(Camera camera, Bounds b, int index)
        {
            var s = b.size;
            Vector3 offset;
            if (index >= 2) offset = index == 2 ? new Vector3(-.36f, -.52f, 1) : new Vector3(.06f, .11f, -1);
            else if (s.z < s.y * .55f && s.z < s.x * .55f)
                offset = index == 0 ? new Vector3(.16f, .12f, -1) : new Vector3(-.44f, .24f, 1);
            else if (s.z > s.x * 1.25f)
                offset = index == 0 ? new Vector3(1, .62f, -.27f) : new Vector3(-.25f, 1, .06f);
            else
                offset = index == 0 ? new Vector3(.36f, .56f, -1) : new Vector3(-.08f, 1, -.19f);
            var tr = camera.transform;
            float radius = Largest(s);
            tr.SetPositionAndRotation(b.center + offset.normalized * (radius * 2.8f), Quaternion.LookRotation(-offset, Vector3.up));
            if (s.z > s.x * 1.25f && s.z > s.y * 1.25f && index == 1)
                tr.Rotate(0, 0, Mathf.Atan2(tr.up.z, tr.right.z) * Mathf.Rad2Deg, Space.Self);
            float Fit(Vector3 a) => Mathf.Abs(a.x) * s.x + Mathf.Abs(a.y) * s.y + Mathf.Abs(a.z) * s.z;
            camera.orthographicSize = Mathf.Max(Fit(tr.right), Fit(tr.up)) * .56f;
            camera.nearClipPlane = Mathf.Max(.00001f, radius * .02f);
            camera.farClipPlane = radius * 6;
        }

        // Particle seeds alone cannot freeze scrolling Shader Graph UVs. Override shader time on
        // preview-clone renderers only; other views, source materials and global shader state are untouched.
        static void FreezePreviewShaderTime(GameObject preview)
        {
            const float t = 1f;
            var block = new MaterialPropertyBlock();
            void SetClock()
            {
                block.SetVector("_Time", new Vector4(t / 20f, t, 2f * t, 3f * t));
                block.SetVector("_TimeParameters", new Vector4(t, Mathf.Sin(t), Mathf.Cos(t), 0f));
                block.SetVector("_SinTime", new Vector4(Mathf.Sin(t / 8f), Mathf.Sin(t / 4f), Mathf.Sin(t / 2f), Mathf.Sin(t)));
                block.SetVector("_CosTime", new Vector4(Mathf.Cos(t / 8f), Mathf.Cos(t / 4f), Mathf.Cos(t / 2f), Mathf.Cos(t)));
                block.SetVector("unity_DeltaTime", new Vector4(1f / 60f, 60f, 1f / 60f, 60f));
            }
            foreach (var r in preview.GetComponentsInChildren<Renderer>(true))
            {
                // Per-slot overrides take precedence over a renderer-wide block. Preserve artist
                // properties; never create a per-slot block where none existed.
                if (r.HasPropertyBlock())
                    for (int slot = 0, count = r.sharedMaterials.Length; slot < count; slot++)
                    {
                        r.GetPropertyBlock(block, slot);
                        if (block.isEmpty) continue;
                        SetClock();
                        r.SetPropertyBlock(block, slot);
                    }
                r.GetPropertyBlock(block);
                SetClock();
                r.SetPropertyBlock(block);
            }
        }

        public static Texture2D Render(GameObject asset)
        {
            var old = RenderTexture.active;
            var studio = new PreviewRenderUtility();
            RenderTexture target = null;
            Texture2D card = null;
            try
            {
                var cam = studio.camera;
                var scene = cam.gameObject.scene;
                if (!EditorSceneManager.IsPreviewScene(scene))
                    throw new InvalidOperationException("缩略图预览场景不可用。");
                var go = studio.InstantiatePrefabInScene(asset);
                if (!go || go.scene != scene || EditorUtility.IsPersistent(go))
                    throw new InvalidOperationException("无法隔离素材。");
                go.transform.position = Vector3.zero;
                foreach (var anim in go.GetComponentsInChildren<Animator>(true)) anim.enabled = false;
                foreach (var lod in go.GetComponentsInChildren<LODGroup>(true)) lod.ForceLOD(0);
                foreach (var mesh in go.GetComponentsInChildren<SkinnedMeshRenderer>(true)) mesh.updateWhenOffscreen = true;
                go.SetActive(true);
                FreezePreviewShaderTime(go);

                var systems = go.GetComponentsInChildren<ParticleSystem>();
                uint seed = 7241;
                foreach (var ps in systems)
                {
                    ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                    var main = ps.main;
                    main.stopAction = ParticleSystemStopAction.None;
                    ps.useAutoRandomSeed = false;
                    ps.randomSeed = ++seed;
                }

                cam.scene = scene;
                cam.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(scene);
                cam.cullingMask = -1;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color32(37, 44, 56, 255);
                cam.orthographic = true;
                cam.aspect = 1;
                cam.allowHDR = false;
                cam.useOcclusionCulling = false;
                var lights = studio.lights;
                for (int i = 0; i < lights.Length; i++)
                {
                    var l = lights[i];
                    l.enabled = true;
                    l.type = LightType.Directional;
                    l.color = Color.white;
                    l.intensity = i == 0 ? 1.16f : .68f;
                    l.transform.rotation = i == 0 ? Quaternion.Euler(48, -36, 0) : Quaternion.Euler(28, 124, 0);
                }

                target = RenderTexture.GetTemporary(Side, Side, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                cam.targetTexture = target;
                card = new Texture2D(Side * 2, Side, TextureFormat.RGB24, false, false) { hideFlags = HideFlags.HideAndDontSave };
                var times = new[] { .46f, 1.32f, 1.61f, 2.45f, 3.1f, .14f };
                var retryViews = new[] { 0, 1, 0, 2, 3, 1 };
                int filled = 0;
                for (int i = 0; i < (systems.Length > 0 ? times.Length : 4) && filled < 2; i++)
                {
                    foreach (var p in systems) p.Simulate(times[i], false, true, true);
                    var box = Extent(go);
                    if (box.size == Vector3.zero) continue;
                    int view = systems.Length > 0 ? retryViews[i] : i;
                    Aim(cam, box, view);
                    cam.Render();
                    RenderTexture.active = target;
                    card.ReadPixels(new Rect(0, 0, Side, Side), filled * Side, 0, false);
                    if (HasDetail(card, filled)) filled++;
                }
                if (filled == 0) throw new InvalidOperationException("原材质没有可见画面，已从看图候选中排除。");
                if (filled == 1)
                {
                    var pixels = card.GetPixels32();
                    for (int y = 0; y < Side; y++)
                        Array.Copy(pixels, y * Side * 2, pixels, y * Side * 2 + Side, Side);
                    card.SetPixels32(pixels);
                }
                card.Apply(false, false);
                return card;
            }
            catch
            {
                if (card) Object.DestroyImmediate(card);
                throw;
            }
            finally
            {
                RenderTexture.active = old;
                studio.camera.targetTexture = null;
                if (target) RenderTexture.ReleaseTemporary(target);
                studio.Cleanup();
            }
        }

        /// <summary>将当前预览 RenderTexture 或活动主相机渲染为 PNG 字节，供多模态 AI 观察当前场景实景。</summary>
        public static byte[] CaptureViewportPng(RenderTexture existingRt, Camera fallbackCamera, int width = 768, int height = 432)
        {
            var prevActive = RenderTexture.active;
            RenderTexture tempRt = null;
            Texture2D tex = null;
            RenderTexture prevCamTarget = null;
            try
            {
                RenderTexture src = existingRt;
                if (!src)
                {
                    if (!fallbackCamera) return null;
                    tempRt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    prevCamTarget = fallbackCamera.targetTexture;
                    fallbackCamera.targetTexture = tempRt;
                    fallbackCamera.Render();
                    fallbackCamera.targetTexture = prevCamTarget;
                    src = tempRt;
                }
                int w = Math.Min(src.width, width);
                int h = Math.Min(src.height, height);
                RenderTexture blitRt = src;
                if (src.width != w || src.height != h)
                {
                    var scaled = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    Graphics.Blit(src, scaled);
                    blitRt = scaled;
                    if (tempRt && tempRt != src) RenderTexture.ReleaseTemporary(tempRt);
                    tempRt = scaled;
                }
                RenderTexture.active = blitRt;
                tex = new Texture2D(w, h, TextureFormat.RGB24, false, false) { hideFlags = HideFlags.HideAndDontSave };
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                tex.Apply(false, false);
                return tex.EncodeToPNG();
            }
            catch
            {
                return null;
            }
            finally
            {
                if (fallbackCamera && prevCamTarget != null && fallbackCamera.targetTexture == tempRt)
                    fallbackCamera.targetTexture = prevCamTarget;
                RenderTexture.active = prevActive;
                if (tempRt) RenderTexture.ReleaseTemporary(tempRt);
                if (tex) Object.DestroyImmediate(tex);
            }
        }

        static bool HasDetail(Texture2D card, int panel)
        {
            var data = card.GetPixels32();
            var bg = data[panel * Side];
            int count = 0;
            for (int y = 0; y < Side; y++)
                for (int x = panel * Side; x < (panel + 1) * Side; x++)
                {
                    var c = data[y * 2 * Side + x];
                    if (Math.Abs(c.r - bg.r) + Math.Abs(c.g - bg.g) + Math.Abs(c.b - bg.b) > 20 && ++count >= 120)
                        return true;
                }
            return false;
        }

        public static Texture2D Load(ArtItem item, string folderGuid, bool force)
            => Load(item, folderGuid, force, true);

        /// <summary>Set useDiskCache=false for an isolated fresh preview that never touches the project cache.</summary>
        public static Texture2D Load(ArtItem item, string folderGuid, bool force, bool useDiskCache)
        {
            var asset = item.LoadChecked(folderGuid);
            if (!useDiskCache) return Render(asset);
            string folder = Path.Combine(Application.dataPath, "..", "Library", "XYArtWorkbench", "Cards");
            var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            string path = pipeline ? AssetDatabase.GetAssetPath(pipeline) : "";
            string settings = string.IsNullOrEmpty(path) ? "Default" : AssetDatabase.GetAssetDependencyHash(path).ToString();
            string key = "v4_" + item.guid + "_" + item.hash + "_" + QualitySettings.activeColorSpace + "_" + settings;
            string file = Path.Combine(folder, key + ".png");
            if (force && File.Exists(file)) File.Delete(file);
            if (!force && File.Exists(file))
            {
                Texture2D cached = null;
                try
                {
                    if (new FileInfo(file).Length > 2097152) throw new InvalidDataException();
                    var bytes = File.ReadAllBytes(file);
                    if (bytes.Length > 32 && bytes.Length < 2097152 &&
                        bytes[16] == 0 && bytes[17] == 0 && bytes[18] == 2 && bytes[19] == 0 &&
                        bytes[20] == 0 && bytes[21] == 0 && bytes[22] == 1 && bytes[23] == 0)
                    {
                        cached = new Texture2D(2, 2, TextureFormat.RGB24, false, false) { hideFlags = HideFlags.HideAndDontSave };
                        if (cached.LoadImage(bytes, false) && cached.width == 512 && cached.height == 256 && HasDetail(cached, 0) && HasDetail(cached, 1))
                            return cached;
                    }
                }
                catch { }
                if (cached) Object.DestroyImmediate(cached);
            }
            var result = Render(asset);
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(file, result.EncodeToPNG());
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return result;
        }
    }
}
