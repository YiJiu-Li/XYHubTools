using UnityEngine;

namespace Framework.GPUNoise
{
    /// <summary>
    /// GPU噪声渲染器 - 运行时实时生成和显示噪声
    /// </summary>
    [RequireComponent(typeof(Renderer))]
    public class GPUNoiseRenderer : MonoBehaviour
    {
        [Header("噪声生成器")]
        [SerializeField]
        private GPUNoiseGenerator noiseGenerator;

        [SerializeField]
        private ComputeShader noiseComputeShader;

        [Header("噪声设置")]
        [SerializeField]
        private NoiseType noiseType = NoiseType.Perlin;

        [SerializeField, Range(64, 2048)]
        private int resolution = 512;

        [SerializeField, Range(0.1f, 100f)]
        private float scale = 10f;

        [SerializeField]
        private Vector2 offset = Vector2.zero;

        [SerializeField]
        private float seed = 0f;

        [Header("FBM 设置")]
        [SerializeField, Range(1, 8)]
        private int octaves = 4;

        [SerializeField, Range(0f, 1f)]
        private float persistence = 0.5f;

        [SerializeField, Range(1f, 4f)]
        private float lacunarity = 2f;

        [Header("动画设置")]
        [SerializeField]
        private bool animate = false;

        [SerializeField]
        private Vector2 animationSpeed = new Vector2(0.1f, 0.1f);

        [Header("输出设置")]
        [SerializeField]
        private bool invert = false;

        [SerializeField]
        private Color tintColor = Color.white;

        [SerializeField]
        private string texturePropertyName = "_MainTex";

        private Renderer targetRenderer;
        private MaterialPropertyBlock propertyBlock;
        private RenderTexture currentTexture;
        private GPUNoiseGenerator runtimeGenerator;

        private void Awake()
        {
            targetRenderer = GetComponent<Renderer>();
            propertyBlock = new MaterialPropertyBlock();

            CreateRuntimeGenerator();
        }

        private void Start()
        {
            GenerateAndApply();
        }

        private void Update()
        {
            if (animate)
            {
                offset += animationSpeed * Time.deltaTime;
                GenerateAndApply();
            }
        }

        private void OnDestroy()
        {
            if (currentTexture != null)
            {
                currentTexture.Release();
                if (Application.isPlaying)
                    Destroy(currentTexture);
                else
                    DestroyImmediate(currentTexture);
                currentTexture = null;
            }

            if (runtimeGenerator != null)
            {
                if (Application.isPlaying)
                    Destroy(runtimeGenerator);
                else
                    DestroyImmediate(runtimeGenerator);
                runtimeGenerator = null;
            }
        }

        private void CreateRuntimeGenerator()
        {
            if (noiseGenerator != null)
            {
                runtimeGenerator = Instantiate(noiseGenerator);
            }
            else if (noiseComputeShader != null)
            {
                runtimeGenerator = ScriptableObject.CreateInstance<GPUNoiseGenerator>();
                runtimeGenerator.NoiseComputeShader = noiseComputeShader;
            }
        }

        /// <summary>
        /// 生成噪声并应用到材质
        /// </summary>
        public void GenerateAndApply()
        {
            if (runtimeGenerator == null)
            {
                CreateRuntimeGenerator();
                if (runtimeGenerator == null)
                {
                    Debug.LogError("GPUNoiseRenderer: 没有可用的噪声生成器!");
                    return;
                }
            }

            // 更新生成器参数
            UpdateGeneratorSettings();

            if (targetRenderer == null)
                targetRenderer = GetComponent<Renderer>();
            if (targetRenderer == null)
                return;

            // 复用 RenderTexture（动画模式每帧只重新计算，不重建 RT）
            RenderTexture target = EnsureTexture();
            RenderTexture result = runtimeGenerator.GenerateNoiseInto(target);
            if (result == null)
                return;

            if (result != target)
            {
                // 后处理链路返回了新 RT，旧目标已被生成器释放
                currentTexture = result;
            }
            else
            {
                currentTexture = target;
            }

            // 应用到材质
            targetRenderer.GetPropertyBlock(propertyBlock);
            propertyBlock.SetTexture(texturePropertyName, currentTexture);
            targetRenderer.SetPropertyBlock(propertyBlock);
        }

        /// <summary>确保 currentTexture 存在且分辨率与设置一致。</summary>
        private RenderTexture EnsureTexture()
        {
            if (
                currentTexture != null
                && currentTexture.width == resolution
                && currentTexture.height == resolution
            )
                return currentTexture;

            if (currentTexture != null)
            {
                currentTexture.Release();
                if (Application.isPlaying)
                    Destroy(currentTexture);
                else
                    DestroyImmediate(currentTexture);
                currentTexture = null;
            }

            currentTexture = new RenderTexture(
                resolution,
                resolution,
                0,
                RenderTextureFormat.ARGB32
            )
            {
                enableRandomWrite = true,
                name = "GPUNoise_Runtime",
            };
            currentTexture.Create();
            return currentTexture;
        }

        private void UpdateGeneratorSettings()
        {
            runtimeGenerator.NoiseType = noiseType;
            runtimeGenerator.Resolution = resolution;
            runtimeGenerator.Scale = scale;
            runtimeGenerator.Offset = offset;
            runtimeGenerator.Seed = seed;
            runtimeGenerator.Octaves = octaves;
            runtimeGenerator.Persistence = persistence;
            runtimeGenerator.Lacunarity = lacunarity;
            runtimeGenerator.Invert = invert;
            runtimeGenerator.TintColor = tintColor;
        }

        /// <summary>
        /// 随机化种子
        /// </summary>
        public void RandomizeSeed()
        {
            seed = Random.Range(-10000f, 10000f);
            GenerateAndApply();
        }

        /// <summary>
        /// 设置动画开关
        /// </summary>
        public void SetAnimate(bool value)
        {
            animate = value;
        }

        /// <summary>
        /// 获取当前生成的纹理
        /// </summary>
        public RenderTexture GetCurrentTexture()
        {
            return currentTexture;
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (Application.isPlaying && runtimeGenerator != null && targetRenderer != null)
            {
                GenerateAndApply();
            }
        }
#endif
    }
}
