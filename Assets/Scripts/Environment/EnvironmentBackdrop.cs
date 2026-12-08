using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 环形远景山脊，遮住地面与天空之间的硬边。
    ///
    /// 每层是一个闭合的圆柱带状网格，顶点高度用 Perlin 噪声位移。
    /// 只跟随相机的水平位置、不跟随旋转，所以转身能看到不同方向的山，
    /// 走远时山也不会跟着平移（保持无限远的观感）。
    ///
    /// 纯视觉，无碰撞体，不参与任何逻辑。
    /// </summary>
    public class EnvironmentBackdrop : MonoBehaviour
    {
        [SerializeField] EnvironmentSettings settings;

        [Tooltip("可选。指定后缺口会缓慢转向铁路方向，行进方向始终开阔")]
        [SerializeField] TrackStream stream;

        [Header("调试")]
        [SerializeField] bool verbose;

        Transform[] ringRoots;
        Mesh[] meshes;
        Material[] mats;
        Camera cam;
        float currentYaw;
        float yawVelocity;

        void Start()
        {
            if (settings == null)
            {
                Debug.LogWarning("[EnvironmentBackdrop] 没有指定 EnvironmentSettings");
                enabled = false;
                return;
            }

            if (!settings.enableBackdrop)
            {
                enabled = false;
                return;
            }

            Build();

            if (verbose)
                Debug.Log($"[EnvironmentBackdrop] 生成 {ringRoots.Length} 层山脊，" +
                          $"半径 {settings.backdropNearRadius} ~ " +
                          $"{settings.backdropNearRadius + settings.backdropRadiusStep * (ringRoots.Length - 1)}m");
        }

        void Build()
        {
            int rings = Mathf.Clamp(settings.backdropRings, 1, 5);
            int segs = Mathf.Clamp(settings.backdropSegments, 16, 256);

            ringRoots = new Transform[rings];
            meshes = new Mesh[rings];
            mats = new Material[rings];

            // 材质来源：优先用你指定的材质；否则逐个尝试可能有用的 shader。
            // Sprites/Default 这类 2D shader 不能用来画 3D 网格，所以不再作为兜底。
            Shader baseShader = null;

            if (settings.backdropMaterial != null)
            {
                baseShader = settings.backdropMaterial.shader;
            }
            else
            {
                baseShader = Shader.Find("Universal Render Pipeline/Unlit");
                if (baseShader == null) baseShader = Shader.Find("Universal Render Pipeline/Lit");
                if (baseShader == null) baseShader = Shader.Find("Universal Render Pipeline/Simple Lit");
                if (baseShader == null) baseShader = Shader.Find("Unlit/Color");
                if (baseShader == null) baseShader = Shader.Find("Standard");
            }

            if (baseShader == null)
            {
                Debug.LogError("[EnvironmentBackdrop] 找不到可用的 shader，山脊无法生成。" +
                               "请给 EnvironmentSettings.backdropMaterial 指定一个 URP Unlit 材质");
                enabled = false;
                return;
            }

            if (verbose)
                Debug.Log($"[EnvironmentBackdrop] 使用 shader: {baseShader.name}");

            for (int i = 0; i < rings; i++)
            {
                float radius = settings.backdropNearRadius + settings.backdropRadiusStep * i;
                float height = settings.backdropHeight + settings.backdropHeightStep * i;

                var go = new GameObject($"BackdropRing_{i}");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one;

                var mesh = BuildRingMesh(i, radius, height, segs, rings);
                meshes[i] = mesh;

                go.AddComponent<MeshFilter>().sharedMesh = mesh;

                Material mat;

                if (settings.backdropMaterial != null)
                {
                    mat = new Material(settings.backdropMaterial) { name = $"M_Backdrop_{i}" };
                }
                else
                {
                    mat = new Material(baseShader) { name = $"M_Backdrop_{i}" };
                }

                SetMatColor(mat, settings.backdropColor);

                // 双面渲染做兜底：万一绕序在某个 shader 下判反，也不会整片消失
                if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", 0f);

                mats[i] = mat;

                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                mr.allowOcclusionWhenDynamic = false;

                ringRoots[i] = go.transform;
            }
        }

        Mesh BuildRingMesh(int ringIndex, float radius, float height, int segs, int totalRings)
        {
            var verts = new Vector3[segs * 2];
            var uvs = new Vector2[segs * 2];
            var tris = new int[segs * 6];

            float baseY = settings.backdropBaseY;
            float seed = settings.propSeed * 0.01f + ringIndex * 17.3f;

            for (int i = 0; i < segs; i++)
            {
                float a = (float)i / segs * Mathf.PI * 2f;
                float cos = Mathf.Cos(a);
                float sin = Mathf.Sin(a);

                // 低频起伏叠高频细节，做出连绵的山脊线
                float low = Mathf.PerlinNoise(i * 0.11f + seed, ringIndex * 0.7f);
                float high = Mathf.PerlinNoise(i * 0.34f + seed * 2f, 0.5f);

                float h = Mathf.Clamp01(low * 0.72f + high * 0.28f);
                float peak = 0.32f + h * 0.68f;

                // 缺口高度用另一组噪声在 min ~ max 之间起伏，
                // 这样垭口里也有连绵的小丘，不是一片平地
                float gapNoise = Mathf.PerlinNoise(i * 0.21f + seed * 3.1f, ringIndex * 1.3f + 0.7f);
                float gapBase = Mathf.Lerp(Mathf.Clamp01(settings.backdropGapHeightMin),
                                           Mathf.Clamp01(settings.backdropGapHeightMax),
                                           gapNoise);

                // 在 ±Z（旋转后会转到铁路正前和正后）各留一个缺口，
                // 避免整个世界像被山围住
                float deg = a * Mathf.Rad2Deg;

                float gapA = Mathf.Min(Mathf.Abs(Mathf.DeltaAngle(deg, 90f)),
                                       Mathf.Abs(Mathf.DeltaAngle(deg, 270f)));

                float gapHalf = Mathf.Max(0f, settings.backdropGapHalfAngle);
                float blend = Mathf.Max(1f, settings.backdropGapBlend);

                float gapFactor;

                if (gapA < gapHalf)
                {
                    gapFactor = gapBase;
                }
                else if (gapA < gapHalf + blend)
                {
                    gapFactor = Mathf.Lerp(gapBase, 1f, (gapA - gapHalf) / blend);
                }
                else
                {
                    gapFactor = 1f;
                }

                float topY = baseY + height * peak * gapFactor;

                verts[i * 2] = new Vector3(cos * radius, baseY, sin * radius);
                verts[i * 2 + 1] = new Vector3(cos * radius, topY, sin * radius);

                uvs[i * 2] = new Vector2((float)i / segs, 0f);
                uvs[i * 2 + 1] = new Vector2((float)i / segs, 1f);
            }

            for (int i = 0; i < segs; i++)
            {
                int cur = i * 2;
                int next = ((i + 1) % segs) * 2;
                int t = i * 6;

                // 面必须朝圆心（相机在环内）。
                // 顺序「底i → 底i+1 → 顶i+1」算出的法线指向圆心，
                // 反过来写会朝外，从里面看全是背面、被剔除。
                tris[t] = cur;
                tris[t + 1] = next;
                tris[t + 2] = next + 1;

                tris[t + 3] = cur;
                tris[t + 4] = next + 1;
                tris[t + 5] = cur + 1;
            }

            var mesh = new Mesh { name = $"BackdropRing_{ringIndex}" };
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            return mesh;
        }

        void LateUpdate()
        {
            if (ringRoots == null) return;

            if (cam == null) cam = Camera.main;
            if (stream == null) stream = FindFirstObjectByType<TrackStream>(FindObjectsInactive.Include);

            Vector3 c = cam != null ? cam.transform.position : transform.position;

            // 目标朝向：把网格的 ±Z 缺口转到铁路方向。
            // 用 SmoothDampAngle 而不是 LerpAngle：后者在弯道上跟得太紧，
            // 山会跟着车头左右甩，看起来非常怪
            float targetYaw = 0f;

            if (stream != null && settings.backdropYawFollow > 0f)
            {
                Vector3 f = stream.HeadForward;
                f.y = 0f;

                if (f.sqrMagnitude > 1e-4f)
                    targetYaw = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
            }

            if (settings.backdropYawFollow > 0f)
            {
                float smoothTime = 1f / Mathf.Max(0.02f, settings.backdropYawFollow);
                currentYaw = Mathf.SmoothDampAngle(currentYaw, targetYaw, ref yawVelocity, smoothTime);
            }

            Quaternion rot = Quaternion.Euler(0f, currentYaw, 0f);

            for (int i = 0; i < ringRoots.Length; i++)
            {
                if (ringRoots[i] == null) continue;

                // 只跟随水平位置，旋转只用来对准缺口，不跟着相机转身
                ringRoots[i].position = new Vector3(c.x, 0f, c.z);
                ringRoots[i].rotation = rot;
            }

            UpdateColor();
        }

        /// <summary>
        /// 颜色跟着雾和环境光走：远处的层逐渐融进天空，
        /// 夜里整体压暗，这样山脊不会在夜景里亮得像块板。
        /// </summary>
        void UpdateColor()
        {
            Color ambient = RenderSettings.ambientLight;
            float lum = Mathf.Clamp01(0.28f + (ambient.r + ambient.g + ambient.b) / 3f * 0.95f);

            // 亮度下限，避免夜里山脊完全黑掉融进夜色
            lum = Mathf.Max(0.55f, lum);

            Color fog = RenderSettings.fogColor;

            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] == null) continue;

                float t = mats.Length > 1 ? (float)i / (mats.Length - 1) : 0f;

                // 近层压暗、远层提亮，靠对比度拉开层次。
                // 之前只做了混雾，三层颜色几乎一样，看不出远近
                float k = 1f + Mathf.Clamp01(settings.backdropContrast) * (t * 2f - 1f);

                Color target = settings.backdropColor * (k * lum);

                // 雾只混一小部分，混多了会整片融进天空
                if (settings.backdropFollowFog)
                    target = Color.Lerp(target, fog, 0.1f + t * 0.3f);

                target.a = 1f;

                SetMatColor(mats[i], target);
            }
        }

        static void SetMatColor(Material m, Color c)
        {
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            else m.color = c;
        }

        void OnDestroy()
        {
            if (meshes != null)
            {
                for (int i = 0; i < meshes.Length; i++)
                    if (meshes[i] != null) Destroy(meshes[i]);
            }

            if (mats != null)
            {
                for (int i = 0; i < mats.Length; i++)
                    if (mats[i] != null) Destroy(mats[i]);
            }
        }
    }
}
