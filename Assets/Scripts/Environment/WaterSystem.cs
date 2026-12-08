using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace BrokenTracks
{
    /// <summary>
    /// 程序化远景湖泊。纯视觉，没有碰撞体，列车/相机/玩家都不从这里读取任何东西。
    ///
    /// 这一版只做两件事：
    /// 1. 提供 <see cref="SampleBasinHeightOffset"/> —— 地形在湖的位置该下沉多少。
    ///    近处条带和远处地面都调用同一个函数，所以它们是同一块地，不存在两块地形
    ///    需要互相匹配的问题，也就没有 z-fighting。
    /// 2. 生成一块水面网格，尺寸比水盆大一圈，多出来的部分由地形遮挡。
    ///
    /// 没有独立的湖床/岸线/盆地网格：湖床就是被挖出来的地面，
    /// 岸线外观靠水着色器的深度淡出实现。
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class WaterSystem : MonoBehaviour
    {
        [SerializeField] TrackStream stream;
        [SerializeField] EnvironmentSettings settings;

        [Header("调试")]
        [SerializeField] bool verbose;

        [Tooltip("忽略哈希与避让，强制生成水面，用来确认渲染链路是通的")]
        [SerializeField] bool forceTestWater;

        [Tooltip("可选。指定后湖泊会避开所有分支轨道")]
        [SerializeField] BranchManager branchManager;

        [Tooltip("勾上后水面显示成品红色")]
        [SerializeField] bool debugSolidColor;

        [SerializeField] Color debugColor = new Color(1f, 0.2f, 0.6f, 0.8f);

        // 单元索引 -> 水面对象
        readonly Dictionary<int, GameObject> cells = new Dictionary<int, GameObject>();

        // 已判定完（确定无水）的单元。判定失败的不进这里，下次还会重试
        readonly HashSet<int> resolved = new HashSet<int>();

        // 每个湖的生成参数，高度函数必须和生成时用同一套
        readonly Dictionary<int, float> cellRadius = new Dictionary<int, float>();
        readonly Dictionary<int, float> cellAspect = new Dictionary<int, float>();
        readonly Dictionary<int, uint> cellHash = new Dictionary<int, uint>();

        Transform waterRoot;
        Material sharedMaterial;
        Material shoreMaterial;
        Texture2D waterNormalMap;

        TrackEnvironment environment;
        int diagCount;

        /// <summary>地形挖盆的版本号。增删湖泊时自增，供地面判断是否需要重建。</summary>
        public int BasinVersion { get; private set; }

        void Reset()
        {
            stream = FindFirstObjectByType<TrackStream>(FindObjectsInactive.Include);
        }

        void Start()
        {
            if (stream == null) stream = FindFirstObjectByType<TrackStream>(FindObjectsInactive.Include);

            if (settings == null)
            {
                Debug.LogWarning("[WaterSystem] 没有指定 EnvironmentSettings，水体不工作");
                enabled = false;
                return;
            }

            if (!settings.enableWater)
            {
                enabled = false;
                return;
            }

            sharedMaterial = ResolveMaterial();
            shoreMaterial = ResolveShoreMaterial();

            // 岸线网格要贴到真实地形上，所以需要地面系统的高度采样
            environment = FindFirstObjectByType<TrackEnvironment>(FindObjectsInactive.Include);

            // 没手动指定也自动找：湖必须避开分支轨道，否则会横穿岔路
            if (branchManager == null)
                branchManager = FindFirstObjectByType<BranchManager>(FindObjectsInactive.Include);

            if (environment == null)
            {
                Debug.LogWarning("[WaterSystem] 场景里没有 TrackEnvironment，" +
                                 "岸线网格会贴着水面高度生成，可能悬空");
            }

            var root = new GameObject("WaterBodies");
            root.transform.SetParent(transform, false);
            waterRoot = root.transform;

            Debug.Log($"[WaterSystem] 已启用：单元={settings.waterCellLength:F0}m " +
                      $"概率={settings.waterChance:F2} " +
                      $"半径={settings.waterRadiusMin:F0}~{settings.waterRadiusMax:F0}m " +
                      $"盆深={settings.waterBasinDepth:F1}m 水位={settings.waterSurfaceDepth:F1}m " +
                      $"过扫={settings.waterSurfaceOverscan:F2} 种子={settings.waterSeed}");
        }

        void LateUpdate()
        {
            if (settings == null || !settings.enableWater) return;
            if (stream == null) return;

            // 岸线要贴到真实地形上，所以等地面完成第一次吸附再生成，
            // 否则会拿到 NaN 中心、算出错误高度
            if (environment != null && !environment.IsReady) return;

            var chunks = stream.Chunks;
            if (chunks == null || chunks.Count == 0) return;

            double lo = double.MaxValue;
            double hi = double.MinValue;

            for (int i = 0; i < chunks.Count; i++)
            {
                var c = chunks[i];
                if (c == null) continue;

                if (c.StartDistance < lo) lo = c.StartDistance;

                double end = c.StartDistance + c.Length;
                if (end > hi) hi = end;
            }

            if (hi <= lo) return;

            float cellLen = Mathf.Max(60f, settings.waterCellLength);

            int i0 = Mathf.FloorToInt((float)((lo - cellLen * 2f) / cellLen));
            int i1 = Mathf.FloorToInt((float)((hi + cellLen * 2f) / cellLen));

            for (int i = i0; i <= i1; i++)
            {
                if (resolved.Contains(i)) continue;
                BuildCell(i, cellLen);
            }

            PruneCells(lo, hi, cellLen);
        }

        // ────────────────────────────────────────────────────────
        // 共享高度函数：地形挖盆的唯一事实来源
        // ────────────────────────────────────────────────────────

        /// <summary>
        /// 这个位置的地面应该下沉多少（米，负值）。
        /// 世界坐标的纯函数，近处条带、远处地面、道具摆放全部调用它，
        /// 所以它们在所有重叠处严格一致。
        /// </summary>
        public float SampleBasinHeightOffset(float worldX, float worldZ)
        {
            if (settings == null || !settings.enableWater) return 0f;
            if (cells.Count == 0) return 0f;

            float depth = settings.waterBasinDepth;
            if (depth <= 0.01f) return 0f;

            float best = 0f;

            foreach (var kv in cells)
            {
                var go = kv.Value;
                if (go == null) continue;
                if (!cellRadius.TryGetValue(kv.Key, out float r)) continue;
                if (!cellAspect.TryGetValue(kv.Key, out float asp)) continue;
                if (!cellHash.TryGetValue(kv.Key, out uint h)) continue;

                Vector3 c = go.transform.position;

                float norm = NormDist(r, asp, h, worldX - c.x, worldZ - c.z);

                // 湖岸之外不下沉，保证盆地在边界处精确归零
                if (norm >= 1f) continue;

                // smoothstep：中心最深处 1，湖岸 0。
                // 用平滑曲线而不是线性，岸边不会出现折线
                float t = 1f - Mathf.Clamp01(norm);
                float k = t * t * (3f - 2f * t);

                float offset = -depth * k;

                if (offset < best) best = offset;
            }

            return best;
        }

        /// <summary>
        /// 归一化椭圆距离：1.0 正好落在湖岸轮廓上。
        /// 和水面网格生成时用同一个轮廓噪声和同一个种子，
        /// 所以地形挖的坑和水面轮廓是同一形状。
        /// </summary>
        float NormDist(float r, float aspect, uint h, float dx, float dz)
        {
            float ex = dx / Mathf.Max(0.01f, r * Mathf.Max(1f, aspect));
            float ez = dz / Mathf.Max(0.01f, r);

            float angle = Mathf.Atan2(ez, ex);

            float noiseAmt = Mathf.Clamp01(settings.waterNoiseAmount);
            float noiseFreq = Mathf.Max(0.1f, settings.waterNoiseFrequency);
            float seedOff = (h & 0xFFFF) * 0.0137f;

            float n = Mathf.PerlinNoise(
                Mathf.Cos(angle) * noiseFreq + seedOff,
                Mathf.Sin(angle) * noiseFreq + seedOff * 1.7f);

            float contour = 1f + (n - 0.5f) * 2f * noiseAmt;

            return Mathf.Sqrt(ex * ex + ez * ez) / Mathf.Max(0.01f, contour);
        }

        // ────────────────────────────────────────────────────────
        // 生成
        // ────────────────────────────────────────────────────────

        void PruneCells(double lo, double hi, float cellLen)
        {
            if (cells.Count == 0 && resolved.Count == 0) return;

            double rangeStart = lo - cellLen * 2.5;
            double rangeEnd = hi + cellLen * 2.5;

            List<int> deadCells = null;

            foreach (var kv in cells)
            {
                double start = kv.Key * (double)cellLen;
                double end = start + cellLen;

                if (end < rangeStart || start > rangeEnd)
                {
                    if (deadCells == null) deadCells = new List<int>();
                    deadCells.Add(kv.Key);
                }
            }

            if (deadCells != null)
            {
                for (int i = 0; i < deadCells.Count; i++)
                {
                    int key = deadCells[i];

                    if (cells.TryGetValue(key, out var go) && go != null)
                        Destroy(go);

                    cells.Remove(key);
                    cellRadius.Remove(key);
                    cellAspect.Remove(key);
                    cellHash.Remove(key);
                }

                // 地形也要重新填平
                BasinVersion++;
            }

            List<int> deadResolved = null;

            foreach (int key in resolved)
            {
                double start = key * (double)cellLen;
                double end = start + cellLen;

                if (end < rangeStart || start > rangeEnd)
                {
                    if (deadResolved == null) deadResolved = new List<int>();
                    deadResolved.Add(key);
                }
            }

            if (deadResolved != null)
            {
                for (int i = 0; i < deadResolved.Count; i++)
                    resolved.Remove(deadResolved[i]);
            }
        }

        void BuildCell(int index, float cellLen)
        {
            double cellStart = index * (double)cellLen;

            uint h = Mix((uint)(index + 7919), (uint)settings.waterSeed);

            if (!forceTestWater && Rand01(h) >= settings.waterChance)
            {
                resolved.Add(index);
                return;
            }

            float rAlong = Rand01(Hash(h + 1));
            float rLat = Rand01(Hash(h + 2));
            float rRadius = Rand01(Hash(h + 3));
            float rAspect = Rand01(Hash(h + 4));
            float rYaw = Rand01(Hash(h + 5));
            int side = Rand01(Hash(h + 6)) > 0.5f ? 1 : -1;

            double centerArc = cellStart + cellLen * (0.3f + rAlong * 0.4f);

            if (!FindChunkAt(centerArc, out var chunk, out float localD))
                return;

            float radius = Mathf.Lerp(settings.waterRadiusMin, settings.waterRadiusMax, rRadius);

            if (radius < 3f)
            {
                resolved.Add(index);
                return;
            }

            float corridorEdge = Mathf.Max(settings.stripHalfWidth, settings.corridorHalfWidth)
                               + Mathf.Clamp(settings.waterClearance, 0f, 60f);

            float minLat = Mathf.Max(
                Mathf.Max(Mathf.Min(settings.waterMinLateral, settings.waterMaxLateral), corridorEdge),
                Mathf.Min(settings.propStartLateral, settings.waterMaxLateral * 0.35f));

            float maxLat = Mathf.Max(settings.waterMinLateral, settings.waterMaxLateral);

            if (maxLat <= minLat + 2f)
            {
                Debug.LogWarning($"[WaterSystem] 单元 {index} 没有横向空间：" +
                                 $"走廊外沿={corridorEdge:F0}m 上限={maxLat:F0}m");
                resolved.Add(index);
                return;
            }

            float span = maxLat - minLat;
            radius = Mathf.Min(radius, span * 0.45f);

            if (radius < 3f)
            {
                resolved.Add(index);
                return;
            }

            float centerMin = minLat + radius;
            float centerMax = maxLat - radius;

            float lateral = side * Mathf.Lerp(centerMin, Mathf.Max(centerMin, centerMax), rLat);
            float aspect = Mathf.Lerp(settings.waterAspectMin, settings.waterAspectMax, rAspect);

            chunk.SampleWorld(localD, out var pos, out var fwd);

            Vector3 f = fwd.sqrMagnitude > 1e-8f ? fwd.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, f).normalized;

            Vector3 world = pos + right * lateral;

            if (!forceTestWater && stream.IsNearStation(world, centerArc, settings.waterClearance + radius))
            {
                resolved.Add(index);
                return;
            }

            // 湖不能压在任何分支轨道上。
            // 分支很长，会偏到 waterMinLateral 之外，和湖的重叠是真实存在的
            if (!forceTestWater && OverlapsAnyBranch(world, radius * (1f + settings.waterSurfaceOverscan)))
            {
                resolved.Add(index);
                return;
            }

            // 水面比周围地面下沉 waterSurfaceDepth，是一条绝对水平的面
            world.y = pos.y - settings.farGroundDrop - settings.waterSurfaceDepth;

            cells[index] = CreateWater(world, radius, aspect, rYaw, h);
            cellRadius[index] = radius;
            cellAspect[index] = aspect;
            cellHash[index] = h;

            resolved.Add(index);
            BasinVersion++;

            Debug.Log($"[WaterSystem] 单元 {index} 生成湖泊：弧长={centerArc:F0}m " +
                      $"半径={radius:F0}m 长宽比={aspect:F2} 横向={lateral:F0}m " +
                      $"水面高度={world.y:F1}");
        }

        /// <summary>
        /// 这个湖会不会压到某条分支的轨道上。
        /// 用分支自己的弧长采样求横向距离，湖的半径加上水面过扫和岸线余量。
        /// </summary>
        bool OverlapsAnyBranch(Vector3 center, float radius)
        {
            if (branchManager == null) return false;

            var list = branchManager.Branches;
            if (list == null) return false;

            float maxDist = radius + Mathf.Max(1f, settings.waterClearance);
            float maxSq = maxDist * maxDist;

            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                if (b == null || b.Dead || b.Stream == null) continue;

                if (!b.Stream.TryGetTrackArc(center, out _, out float lateral)) continue;

                if (lateral * lateral <= maxSq) return true;
            }

            return false;
        }

        bool FindChunkAt(double arc, out TrackChunk chunk, out float localD)
        {
            chunk = null;
            localD = 0f;

            if (TryFindIn(stream.Chunks, arc, ref chunk, ref localD)) return true;

            return TryFindIn(stream.LeadInChunks, arc, ref chunk, ref localD);
        }

        static bool TryFindIn(System.Collections.Generic.IReadOnlyList<TrackChunk> chunks,
                              double arc, ref TrackChunk chunk, ref float localD)
        {
            if (chunks == null) return false;

            for (int i = 0; i < chunks.Count; i++)
            {
                var c = chunks[i];
                if (c == null) continue;

                double start = c.StartDistance;
                double end = start + c.Length;

                if (arc >= start && arc <= end)
                {
                    chunk = c;
                    localD = (float)(arc - start);
                    return true;
                }
            }

            return false;
        }

        GameObject CreateWater(Vector3 world, float radius, float aspect, float yaw, uint h)
        {
            var go = new GameObject($"Water_{cells.Count}");

            if (waterRoot != null) go.transform.SetParent(waterRoot, false);
            else go.transform.SetParent(transform, false);

            go.transform.position = world;
            go.transform.rotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            // 过扫：网格比水盆大一圈，边缘被地形盖住，
            // 这样保证不会露出没被水覆盖的盆壁
            float meshRadius = radius * (1f + Mathf.Max(0f, settings.waterSurfaceOverscan));

            var mesh = new Mesh { name = go.name + "_Mesh" };
            BuildWaterMesh(mesh, meshRadius, aspect, yaw, h);

            go.AddComponent<MeshFilter>().sharedMesh = mesh;

            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = sharedMaterial;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;

            var holder = go.AddComponent<ProceduralTrackMeshHolder>();
            holder.mesh = mesh;

            if (diagCount < 3)
            {
                diagCount++;

                float br = Mathf.Max(mesh.bounds.extents.x, mesh.bounds.extents.z);

                Debug.Log($"[WaterDiag] 水面网格半径={br:F1}m " +
                          $"水盆半径={radius:F1}m（含过扫 {meshRadius:F1}m）" +
                          $"岸线材质={(shoreMaterial != null ? shoreMaterial.shader.name : "null")} " +
                          $"地形采样={(environment != null ? "有" : "无")}");
            }

            return go;
        }

        /// <summary>极坐标平面网格。水面本身是平的，不做地形贴合。</summary>
        void BuildWaterMesh(Mesh mesh, float radius, float aspect, float yaw, uint h)
        {
            int segs = Mathf.Clamp(settings.waterSegments, 8, 128);
            int rings = Mathf.Clamp(settings.waterRings, 1, 16);

            int vertCount = 1 + rings * segs;

            var verts = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];

            verts[0] = Vector3.zero;
            uvs[0] = new Vector2(0.5f, 0.5f);

            Quaternion rot = Quaternion.Euler(0f, yaw, 0f);
            float seedOff = (h & 0xFFFF) * 0.0137f;
            float noiseAmt = Mathf.Clamp01(settings.waterNoiseAmount);
            float noiseFreq = Mathf.Max(0.1f, settings.waterNoiseFrequency);

            for (int r = 0; r < rings; r++)
            {
                float ringT = (r + 1f) / rings;

                for (int i = 0; i < segs; i++)
                {
                    float a = (float)i / segs * Mathf.PI * 2f;

                    float n = Mathf.PerlinNoise(
                        Mathf.Cos(a) * noiseFreq + seedOff,
                        Mathf.Sin(a) * noiseFreq + seedOff * 1.7f);

                    float contour = 1f + (n - 0.5f) * 2f * noiseAmt;

                    Vector3 local = new Vector3(
                        Mathf.Cos(a) * radius * contour * aspect * ringT,
                        0f,
                        Mathf.Sin(a) * radius * contour * ringT);

                    int idx = 1 + r * segs + i;

                    verts[idx] = rot * local;
                    uvs[idx] = new Vector2(local.x, local.z) / (radius * 2f) + new Vector2(0.5f, 0.5f);
                }
            }

            int t = 0;
            var tris = new int[segs * 3 + (rings - 1) * segs * 6];

            for (int i = 0; i < segs; i++)
            {
                int cur = 1 + i;
                int next = 1 + (i + 1) % segs;

                tris[t++] = 0; tris[t++] = next; tris[t++] = cur;
            }

            for (int r = 0; r < rings - 1; r++)
            {
                int inner = 1 + r * segs;
                int outer = 1 + (r + 1) * segs;

                for (int i = 0; i < segs; i++)
                {
                    int i0 = inner + i;
                    int i1 = inner + (i + 1) % segs;
                    int o0 = outer + i;
                    int o1 = outer + (i + 1) % segs;

                    tris[t++] = i0; tris[t++] = i1; tris[t++] = o1;
                    tris[t++] = i0; tris[t++] = o1; tris[t++] = o0;
                }
            }

            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
        }

        Material ResolveMaterial()
        {
            if (settings.waterMaterial != null) return settings.waterMaterial;

            var shader = Shader.Find("BrokenTracks/WaterSurface");

            if (shader == null)
            {
                Debug.LogWarning("[WaterSystem] 找不到 BrokenTracks/WaterSurface，退回 URP Lit");
                return ResolveFallbackMaterial();
            }

            var m = new Material(shader) { name = "M_Water_Runtime" };

            if (debugSolidColor)
            {
                m.SetColor("_ShallowColor", debugColor);
                m.SetColor("_DeepColor", debugColor);
                m.SetFloat("_Opacity", Mathf.Clamp01(debugColor.a));
                m.SetFloat("_WaveStrength", 0f);
                m.SetFloat("_ReflectionStrength", 0f);
                return m;
            }

            m.SetColor("_ShallowColor", settings.waterShallowColor);
            m.SetColor("_DeepColor", settings.waterDeepColor);
            m.SetFloat("_Opacity", Mathf.Clamp01(settings.waterOpacity));
            m.SetFloat("_DepthRange", Mathf.Max(0.1f, settings.waterDepthRange));
            m.SetFloat("_ShoreWidth", Mathf.Max(0.01f, settings.waterShoreWidth));
            m.SetFloat("_NormalTiling", settings.waterNormalTiling);
            m.SetFloat("_FlowSpeed", settings.waterFlowSpeed);
            m.SetFloat("_WaveStrength", Mathf.Clamp01(settings.waterWaveStrength));
            m.SetFloat("_WaveHeight", settings.waterWaveHeight);
            m.SetFloat("_WaveFrequency", Mathf.Max(0.001f, settings.waterWaveFrequency));
            m.SetFloat("_FresnelPower", Mathf.Max(0.5f, settings.waterFresnelPower));
            m.SetFloat("_ReflectionStrength", settings.waterReflectionStrength);
            m.SetFloat("_SpecPower", Mathf.Max(8f, settings.waterSpecularPower));
            m.SetFloat("_SpecStrength", settings.waterSpecularStrength);

            waterNormalMap = GenerateNormalMap(256);
            m.SetTexture("_NormalMap", waterNormalMap);
            m.SetTextureScale("_NormalMap", Vector2.one);

            return m;
        }

        /// <summary>
        /// 岸线环带。独立网格、独立材质，贴在真实地形上。
        /// 高度直接向 TrackEnvironment 采样，和水面/地形用的是同一个水盆函数，
        /// 所以它永远落在挖出来的盆坡上。
        /// </summary>
        void CreateShore(Transform parent, Vector3 center, float radius, float aspect, float yaw, uint h)
        {
            if (shoreMaterial == null) return;

            // 径向要够密。环带每圈的跨度乘以半径，必须明显小于地形
            // 在一个格子里的高差，否则直线插值会穿进或浮出盆坡
            const int Segs = 96;
            const int Rings = 48;

            // 只铺水位附近这一段：水下一点到岸上一点。
            // normOuter 必须大于水面网格的过扫边界（1 + waterSurfaceOverscan），
            // 否则整条岸线都被水面盖住，透过半透明的水看过去就是一片平面
            float overscanEdge = 1f + Mathf.Max(0f, settings.waterSurfaceOverscan);

            float normInner = 0.52f;
            float normOuter = Mathf.Max(overscanEdge + 0.15f, 1.25f);

            int vertCount = (Rings + 1) * Segs;

            var verts = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            var colors = new Color[vertCount];

            Quaternion rot = Quaternion.Euler(0f, yaw, 0f);
            float noiseAmt = Mathf.Clamp01(settings.waterNoiseAmount);
            float noiseFreq = Mathf.Max(0.1f, settings.waterNoiseFrequency);
            float seedOff = (h & 0xFFFF) * 0.0137f;

            for (int r = 0; r <= Rings; r++)
            {
                float norm = Mathf.Lerp(normInner, normOuter, (float)r / Rings);

                for (int i = 0; i < Segs; i++)
                {
                    float a = (float)i / Segs * Mathf.PI * 2f;

                    float n = Mathf.PerlinNoise(
                        Mathf.Cos(a) * noiseFreq + seedOff,
                        Mathf.Sin(a) * noiseFreq + seedOff * 1.7f);

                    float contour = 1f + (n - 0.5f) * 2f * noiseAmt;

                    Vector3 local = new Vector3(
                        Mathf.Cos(a) * radius * contour * aspect * norm,
                        0f,
                        Mathf.Sin(a) * radius * contour * norm);

                    Vector3 rotLocal = rot * local;

                    float wx = center.x + rotLocal.x;
                    float wz = center.z + rotLocal.z;

                    // 贴到真实地表，再抬 12cm。
                    // 岸线在几百米外，6cm 已经低于深度缓冲精度，会被地形吃掉
                    float wy = environment != null
                        ? environment.SampleGroundHeightWorld(wx, wz) + 0.12f
                        : center.y + 0.12f;

                    int idx = r * Segs + i;

                    verts[idx] = new Vector3(rotLocal.x, wy - center.y, rotLocal.z);
                    uvs[idx] = new Vector2(local.x, local.z) / (radius * 2f) + new Vector2(0.5f, 0.5f);

                    // 顶点色 alpha = 岸边程度。水面以下 1，往上 groundShoreHeight 米内渐变到 0。
                    // ShoreOverlay 用它做透明混合，边界因此是平滑的而不是环带硬边
                    float shoreHeight = Mathf.Max(0.1f, settings.groundShoreHeight);
                    colors[idx] = new Color(1f, 1f, 1f,
                        1f - Mathf.Clamp01((wy - center.y) / shoreHeight));
                }
            }

            var tris = new int[Rings * Segs * 6];
            int t = 0;

            for (int r = 0; r < Rings; r++)
            {
                int inner = r * Segs;
                int outer = (r + 1) * Segs;

                for (int i = 0; i < Segs; i++)
                {
                    int i0 = inner + i;
                    int i1 = inner + (i + 1) % Segs;
                    int o0 = outer + i;
                    int o1 = outer + (i + 1) % Segs;

                    tris[t++] = i0; tris[t++] = i1; tris[t++] = o1;
                    tris[t++] = i0; tris[t++] = o1; tris[t++] = o0;
                }
            }

            var mesh = new Mesh { name = "Shore_Mesh" };

            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            var go = new GameObject("Shore");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            go.AddComponent<MeshFilter>().sharedMesh = mesh;

            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = shoreMaterial;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = true;

            var holder = go.AddComponent<ProceduralTrackMeshHolder>();
            holder.mesh = mesh;

            Debug.Log($"[WaterDiag] 岸线网格：顶点={vertCount} " +
                      $"归一化范围={normInner:F2}~{normOuter:F2} " +
                      $"中心=({center.x:F0}, {center.y:F1}, {center.z:F0}) " +
                      $"材质={(shoreMaterial != null ? shoreMaterial.shader.name : "null")}" +
                      $"\n  网格 Y 跨度={mesh.bounds.size.y:F3}m " +
                      $"Y 范围={mesh.bounds.min.y:F2}~{mesh.bounds.max.y:F2}（局部，相对水面）" +
                      $"\n  世界 Y 范围={(center.y + mesh.bounds.min.y):F2}~{(center.y + mesh.bounds.max.y):F2}" +
                      $"\n  水面世界 Y={center.y:F2}");

            // 沿 +X 方向采样几个点，把地形高度和岸线高度并列打印。
            // 两者应该同步变化；任何一个恒定就说明那一侧没生效
            if (diagCount < 3 && environment == null)
            {
                Debug.LogWarning("[WaterDiag] 没有 TrackEnvironment，岸线全部落在 center.y，必然是平面");
            }

            if (diagCount < 3 && environment != null)
            {
                var sb = new System.Text.StringBuilder();
                sb.Append($"[WaterDiag] 岸线采样（沿 +X，baseY 应等于地形基准）：\n");

                for (int k = 0; k < 4; k++)
                {
                    float nrm = Mathf.Lerp(normInner, normOuter, k / 3f);
                    float px = radius * Mathf.Max(1f, aspect) * nrm;

                    float wx = center.x + px;
                    float wz = center.z;

                    float terrain = environment.SampleGroundHeightWorld(wx, wz);
                    float basin = SampleBasinHeightOffset(wx, wz);

                    sb.Append($"  norm={nrm:F2} 偏移={px:F0}m " +
                              $"地形={terrain:F2} 盆地偏移={basin:F2} " +
                              $"岸线={terrain + 0.06f:F2}\n");
                }

                Debug.Log(sb.ToString());
            }
        }

        Material ResolveShoreMaterial()
        {
            if (shoreMaterial != null) return shoreMaterial;

            // 用 ShoreOverlay 而不是 URP Lit：它吃顶点色 alpha，
            // 边缘能平滑淡出，不会因为环带比地形粗而露出硬边
            var shader = Shader.Find("BrokenTracks/ShoreOverlay");

            if (shader == null)
            {
                Debug.LogWarning("[WaterSystem] 找不到 BrokenTracks/ShoreOverlay，" +
                                 "岸线退回 URP Lit，边缘会是硬的");
                shader = Shader.Find("Universal Render Pipeline/Lit");
            }

            if (shader == null) return null;

            var m = new Material(shader) { name = "M_WaterShore_Runtime" };

            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", settings.groundShoreColor);
            else m.color = settings.groundShoreColor;

            if (settings.groundShoreMap != null && m.HasProperty("_BaseMap"))
                m.SetTexture("_BaseMap", settings.groundShoreMap);

            return m;
        }

        Material ResolveFallbackMaterial()
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");

            if (shader == null)
            {
                Debug.LogError("[WaterSystem] 找不到可用的 shader，水面无法生成");
                enabled = false;
                return null;
            }

            var m = new Material(shader) { name = "M_Water_Fallback" };

            Color c = debugSolidColor ? debugColor : settings.waterColor;

            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            else m.color = c;

            if (m.HasProperty("_Surface"))
            {
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", 0f);
                m.SetOverrideTag("RenderType", "Transparent");
                m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                m.SetInt("_ZWrite", 0);
                m.renderQueue = (int)RenderQueue.Transparent;
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.DisableKeyword("_ALPHATEST_ON");
            }

            return m;
        }

        Texture2D GenerateNormalMap(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
            {
                name = "T_WaterNormal_Runtime",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                anisoLevel = 4
            };

            var pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float h = WaveHeight(x, y, size);
                    float hx = WaveHeight((x + 1) % size, y, size);
                    float hy = WaveHeight(x, (y + 1) % size, size);

                    float dx = (hx - h) * size * 0.08f;
                    float dy = (hy - h) * size * 0.08f;

                    Vector3 n = new Vector3(-dx, -dy, 1f).normalized;

                    pixels[y * size + x] = new Color32(
                        (byte)(Mathf.Clamp01(n.x * 0.5f + 0.5f) * 255f),
                        (byte)(Mathf.Clamp01(n.y * 0.5f + 0.5f) * 255f),
                        (byte)(Mathf.Clamp01(n.z * 0.5f + 0.5f) * 255f),
                        255);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, false);

            return tex;
        }

        static float WaveHeight(int x, int y, int size)
        {
            float u = (float)x / size;
            float v = (float)y / size;

            float h = 0f;
            h += Mathf.Sin((u * 3f + v * 2f) * Mathf.PI * 2f) * 0.50f;
            h += Mathf.Sin((u * 5f - v * 4f) * Mathf.PI * 2f) * 0.28f;
            h += Mathf.Sin((u * 7f + v * 9f) * Mathf.PI * 2f) * 0.16f;
            h += Mathf.Sin((u * 11f - v * 13f) * Mathf.PI * 2f) * 0.09f;

            return h;
        }

        void OnDestroy()
        {
            if (sharedMaterial != null && settings != null && settings.waterMaterial == null)
                Destroy(sharedMaterial);

            if (waterNormalMap != null) Destroy(waterNormalMap);
            if (shoreMaterial != null) Destroy(shoreMaterial);
        }

        // ── 调试可视化 ──

        /// <summary>湖岸轮廓（地形与水位相交的归一化位置）。</summary>
        public float NormAtWaterLevel()
        {
            float k = Mathf.Clamp01(settings.waterSurfaceDepth /
                                    Mathf.Max(0.1f, settings.waterBasinDepth));

            // 解 smoothstep(t) = k，二分足够
            float lo = 0f;
            float hi = 1f;
            float t = 0f;

            for (int i = 0; i < 16; i++)
            {
                t = (lo + hi) * 0.5f;
                float s = t * t * (3f - 2f * t);

                if (s < k) lo = t;
                else hi = t;
            }

            return 1f - t;
        }

        void OnDrawGizmosSelected()
        {
            if (settings == null || cells.Count == 0) return;

            int count = 0;

            foreach (var kv in cells)
            {
                if (count++ >= 8) break;

                var go = kv.Value;
                if (go == null) continue;
                if (!cellRadius.TryGetValue(kv.Key, out float r)) continue;
                if (!cellAspect.TryGetValue(kv.Key, out float asp)) continue;
                if (!cellHash.TryGetValue(kv.Key, out uint h)) continue;

                Vector3 c = go.transform.position;

                // 水盆边缘（下沉范围到此为止）
                Gizmos.color = new Color(1f, 0.85f, 0.2f, 0.9f);
                DrawContour(c, r, asp, h, 1f);

                // 水位线：地形正好等于水面的地方
                Gizmos.color = new Color(0.3f, 1f, 0.4f, 0.9f);
                DrawContour(c, r, asp, h, NormAtWaterLevel());

                // 水面网格（含过扫），应该完全包住上面两条
                Gizmos.color = new Color(0.3f, 0.75f, 1f, 0.9f);
                DrawContour(c, r, asp, h, 1f + Mathf.Max(0f, settings.waterSurfaceOverscan));
            }
        }

        void DrawContour(Vector3 center, float r, float aspect, uint h, float normScale)
        {
            const int Steps = 64;

            float noiseAmt = Mathf.Clamp01(settings.waterNoiseAmount);
            float noiseFreq = Mathf.Max(0.1f, settings.waterNoiseFrequency);
            float seedOff = (h & 0xFFFF) * 0.0137f;

            Vector3 prev = Vector3.zero;

            for (int i = 0; i <= Steps; i++)
            {
                float a = (float)i / Steps * Mathf.PI * 2f;

                float n = Mathf.PerlinNoise(
                    Mathf.Cos(a) * noiseFreq + seedOff,
                    Mathf.Sin(a) * noiseFreq + seedOff * 1.7f);

                float contour = 1f + (n - 0.5f) * 2f * noiseAmt;
                float rr = r * contour * normScale;

                Vector3 p = center + new Vector3(
                    Mathf.Cos(a) * rr * Mathf.Max(1f, aspect),
                    0f,
                    Mathf.Sin(a) * rr);

                if (i > 0) Gizmos.DrawLine(prev, p);

                prev = p;
            }
        }

        // ── 确定性哈希 ──

        static uint Hash(uint x)
        {
            x ^= x >> 16;
            x *= 0x7feb352d;
            x ^= x >> 15;
            x *= 0x846ca68b;
            x ^= x >> 16;
            return x;
        }

        static uint Mix(uint a, uint b) => Hash(a * 0x9E3779B1u ^ b);

        static float Rand01(uint h) => (h & 0x00FFFFFF) / 16777215f;
    }
}
