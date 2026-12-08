using System.Collections.Generic;
using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 环境系统：给轨道铺上近处地面、远处地面，并接管雾。
    /// 纯视觉，没有任何碰撞体，列车/相机/玩家都不从这里读取任何东西。
    ///
    /// 它不修改 TrackStream：只是每帧扫一遍流式窗口里已经存在的 chunk，
    /// 给还没有地面的补上，挂在那个 chunk 下面随回收一起销毁。
    /// </summary>
    public class TrackEnvironment : MonoBehaviour
    {
        [SerializeField] TrackStream stream;
        [SerializeField] EnvironmentSettings settings;

        [Tooltip("可选。指定后地面会自动居中到两条轨道之间（取 trackSpacing 的一半）")]
        [SerializeField] TrackProfile trackProfile;

        [Tooltip("可选。指定后地面会在湖的位置下沉，与水面共用同一个高度函数")]
        [SerializeField] WaterSystem waterSystem;

        [Tooltip("可选。指定后每个分支也会铺地面条带，分支不会悬空")]
        [SerializeField] BranchManager branchManager;

        [Header("调试")]
        [SerializeField] bool verbose;

        readonly HashSet<TrackChunk> builtChunks = new HashSet<TrackChunk>();

        static readonly System.Predicate<TrackChunk> NullPredicate = c => c == null;

        Transform farGroundRoot;
        Mesh farGroundMesh;
        Camera cam;

        Material runtimeGroundMat;
        Material runtimeFarMat;
        Material runtimeShoreMat;
        static int diagCount;
        static int groundDiagCount;
        bool loggedBaseY;

        void Reset()
        {
            stream = FindFirstObjectByType<TrackStream>(FindObjectsInactive.Include);
        }

        void Start()
        {
            if (stream == null) stream = FindFirstObjectByType<TrackStream>(FindObjectsInactive.Include);

            if (settings == null)
            {
                Debug.LogWarning("[TrackEnvironment] 没有指定 EnvironmentSettings，环境系统不工作");
                enabled = false;
                return;
            }

            // 没手动指定也自动找一下。缺了它地面就不会挖水盆，
            // 岸边顶点色也永远是 0，看起来就是「没有岸线」
            if (waterSystem == null)
                waterSystem = FindFirstObjectByType<WaterSystem>(FindObjectsInactive.Include);

            if (waterSystem == null)
            {
                Debug.LogWarning("[TrackEnvironment] 场景里没有 WaterSystem，" +
                                 "湖泊不会挖盆，岸边过渡也不会出现");
            }

            // 指定了自定义地面材质也不会丢外观：
            // GetOrCreateMaterial 会把它的贴图和基础色迁到 GroundSurface 上
            if (settings.farGroundMaterial != null || settings.groundMaterial != null)
            {
                Debug.Log("[TrackEnvironment] 检测到自定义地面材质，" +
                          "会保留其贴图与颜色并改用 GroundSurface，以便显示岸边过渡");
            }

            // 没手动指定也自动找。缺了它分支就不会铺地面，轨道会悬空
            if (branchManager == null)
                branchManager = FindFirstObjectByType<BranchManager>(FindObjectsInactive.Include);

            ApplyFog();
            EnsureFarGround();

            Debug.Log($"[TrackEnvironment] 地面参数：起伏={settings.groundUndulation:F2}m " +
                      $"频率={settings.groundUndulationScale:F1}m 种子={settings.groundUndulationSeed}，" +
                      $"平坦半宽={settings.flatHalfWidth:F2}m 平坦下沉={settings.flatDrop:F2}m " +
                      $"整体偏移={settings.groundHeightOffset:F2}m，" +
                      $"条带半宽={settings.stripHalfWidth:F1}m");
        }

        void LateUpdate()
        {
            if (settings == null) return;

            if (settings.enableGround) SyncGroundStrips();
            if (settings.enableFarGround) UpdateFarGround();
        }

        // ────────────────────────────────────────────────────────
        // 雾
        // ────────────────────────────────────────────────────────

        void ApplyFog()
        {
            if (!settings.enableFog) return;

            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = Mathf.Max(0.0001f, settings.fogDensity);

            // 天气系统会持续写 fogColor（Weather_Controller.UpdateAllWeather），
            // 默认让它接管，只有在关掉跟随的时候才用兜底色
            if (!settings.followWeatherFogColor)
                RenderSettings.fogColor = settings.fogColorFallback;
        }

        // ────────────────────────────────────────────────────────
        // 远处地面：比雾距离更大的一个平面，跟随相机并吸附到网格
        // ────────────────────────────────────────────────────────

        Vector3[] farVerts;
        Vector2[] farUvs;
        Color[] farColors;
        int[] farTris;
        int[] farShoreTris;
        int farTriCount;
        int farShoreTriCount;
        float lastSnapX = float.NaN;
        float lastSnapZ = float.NaN;
        int lastBasinVersion = -1;

        // 轨道走廊采样点，用来把远处地面的起伏压平，免得铁路撞进山体
        readonly List<Vector3> corridorPoints = new List<Vector3>(128);

        void EnsureFarGround()
        {
            if (!settings.enableFarGround) return;
            if (farGroundRoot != null) return;

            var go = new GameObject("FarGround");
            go.transform.SetParent(transform, false);

            farGroundRoot = go.transform;

            int segs = Mathf.Clamp(settings.farGroundSegments, 1, 256);
            int n = segs + 1;

            Debug.Log($"[TrackEnvironment] 远地面参数：起伏={settings.farGroundUndulation:F1}m " +
                      $"频率={settings.farGroundUndulationScale:F0}m " +
                      $"起始距离={settings.farGroundUndulationStart:F0}m " +
                      $"过渡={settings.farGroundUndulationFade:F0}m " +
                      $"基准高={settings.farGroundY:F2}m 分段={segs}");

            farVerts = new Vector3[n * n];
            farUvs = new Vector2[n * n];
            farColors = new Color[n * n];

            // 索引每次重建都会重新分类，这里只是预留最大容量
            farTris = new int[segs * segs * 6];
            farShoreTris = new int[segs * segs * 6];
            farGroundMesh = new Mesh { name = "FarGroundMesh" };
            farGroundMesh.MarkDynamic();

            float cell = Mathf.Max(1f, settings.farGroundSize) / segs;
            RebuildFarGround(0f, 0f, segs, cell);

            // 必须先上传顶点再设三角形。反过来的话顶点数是 0，
            // 所有索引越界，SetTriangles 失败，mesh 直接不可渲染。
            farGroundMesh.SetVertices(farVerts);
            farGroundMesh.SetUVs(0, farUvs);
            farGroundMesh.SetColors(farColors);

            // 单一 submesh，和改造之前完全一样。farTris 会被填满，
            // 长度正好等于 segs*segs*6
            farGroundMesh.SetTriangles(farTris, 0);
            farGroundMesh.RecalculateNormals();
            farGroundMesh.RecalculateBounds();

            go.AddComponent<MeshFilter>().sharedMesh = farGroundMesh;

            var mr = go.AddComponent<MeshRenderer>();

            // 回到单材质。岸边改由 WaterSystem 的独立网格负责，
            // 这里不做任何分流，保证远处地面行为与改造前一致
            mr.sharedMaterial = settings.farGroundMaterial != null
                ? settings.farGroundMaterial
                : GetOrCreateMaterial(settings.farGroundColor, ref runtimeFarMat, "M_FarGround");

            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        void UpdateFarGround()
        {
            if (farGroundRoot == null) return;

            if (cam == null) cam = Camera.main;
            if (cam == null) return;

            int segs = Mathf.Clamp(settings.farGroundSegments, 1, 256);
            float cell = Mathf.Max(1f, settings.farGroundSize) / segs;

            Vector3 p = cam.transform.position;

            // 必须吸附到格子尺寸而不是任意值：这样顶点始终落在世界网格线上，
            // 相机移动后同一个世界位置的地形高度才不会跳变
            float sx = Mathf.Round(p.x / cell) * cell;
            float sz = Mathf.Round(p.z / cell) * cell;

            // 湖泊增删也要触发重挖。地形原本只在相机移动 62.5m 时才重建，
            // 新生成的湖不会挖坑，湖床和岸线就会浮在没下沉的地面上
            int basinVersion = waterSystem != null ? waterSystem.BasinVersion : 0;
            bool basinChanged = basinVersion != lastBasinVersion;

            if (!basinChanged &&
                Mathf.Approximately(sx, lastSnapX) &&
                Mathf.Approximately(sz, lastSnapZ))
                return;

            lastBasinVersion = basinVersion;
            lastSnapX = sx;
            lastSnapZ = sz;

            // 远处地面必须跟着轨面走。用绝对世界高度的话，
            // 轨道被 heightMode 或 StreamOffset 抬到几十米时，
            // 地面就会永远留在地下形成一个大坑
            float baseY = stream != null
                ? stream.transform.position.y - settings.farGroundDrop
                : settings.farGroundY;

            farGroundRoot.position = new Vector3(sx, baseY, sz);

            if (!loggedBaseY)
            {
                loggedBaseY = true;

                Debug.Log(stream != null
                    ? $"[TrackEnvironment] 远处地面基准 Y = {baseY:F2}" +
                      $"（轨面 {stream.transform.position.y:F2} − 下沉 {settings.farGroundDrop:F2}）"
                    : $"[TrackEnvironment] 远处地面基准 Y = {baseY:F2}，" +
                      "**找不到 TrackStream，用的是兜底 farGroundY**");
            }

            CollectCorridorPoints();
            RebuildFarGround(sx, sz, segs, cell);
            farGroundMesh.SetVertices(farVerts);
            farGroundMesh.SetUVs(0, farUvs);
            farGroundMesh.SetColors(farColors);
            farGroundMesh.SetTriangles(farTris, 0);
            farGroundMesh.RecalculateNormals();
            farGroundMesh.RecalculateBounds();
        }

        /// <summary>
        /// 收集轨道走廊的采样点。远处地面的起伏是 360 度全向的，
        /// 不按走廊压平的话，轨道往前延伸时会直接撞进已经隆起的山体。
        /// </summary>
        void CollectCorridorPoints()
        {
            corridorPoints.Clear();

            if (stream == null) return;

            CollectFromChunks(stream.Chunks);
            CollectFromChunks(stream.LeadInChunks);

            // 分支也是走廊。不收集的话远处地面的丘陵会压在分支轨道上，
            // 分支要从列车开近才会被压平
            if (branchManager != null)
            {
                var list = branchManager.Branches;

                if (list != null)
                {
                    for (int b = 0; b < list.Count; b++)
                    {
                        var branch = list[b];
                        if (branch == null || branch.Dead || branch.Stream == null) continue;

                        CollectFromChunks(branch.Stream.Chunks);
                    }
                }
            }
        }

        void CollectFromChunks(System.Collections.Generic.IReadOnlyList<TrackChunk> chunks)
        {
            if (chunks == null) return;

            for (int i = 0; i < chunks.Count; i++)
            {
                var c = chunks[i];
                if (c == null) continue;

                float len = c.Length;
                if (len < 0.5f) continue;

                int n = Mathf.Clamp(Mathf.CeilToInt(len / 30f), 1, 16);

                for (int k = 0; k <= n; k++)
                {
                    c.SampleWorld(len * k / n, out var p, out _);
                    corridorPoints.Add(p);
                }
            }
        }

        /// <summary>重建远处地面的顶点。只有吸附位置变了才会调用。</summary>
        void RebuildFarGround(float cx, float cz, int segs, float cell)
        {
            int n = segs + 1;
            float half = segs * cell * 0.5f;

            for (int iz = 0; iz < n; iz++)
            {
                for (int ix = 0; ix < n; ix++)
                {
                    int i = iz * n + ix;

                    float lx = -half + ix * cell;
                    float lz = -half + iz * cell;

                    float wx = cx + lx;
                    float wz = cz + lz;

                    float h = FarHeight(lx, lz, wx, wz);

                    farVerts[i] = new Vector3(lx, h, lz);

                    // 顶点色的 alpha 是「岸边程度」，由地面 shader 混到湿沙色。
                    // 直接用它比再开一层网格省事，也不会有任何 z-fighting
                    farColors[i] = new Color(1f, 1f, 1f, ShoreT(wx, wz, h));

                    // 远处地面用独立的 UV 尺度。沿用近处那个 0.08/m 会让 4000m
                    // 上平铺三百多次，贴图糊成一片纯色
                    float uvScale = settings.farGroundUvPerMeter;
                    farUvs[i] = new Vector2(wx * uvScale, wz * uvScale);
                }
            }

            // 顶点算完才能分三角形：分类依赖顶点高度
            ClassifyTriangles(segs, n, cx, cz);
        }

        /// <summary>
        /// 把远处地面的三角形分成「普通」和「岸边」两组。
        /// 顶点是同一批、索引指向同一批顶点，只是用两套材质渲染，
        /// 所以岸边和地形是同一块面，绝对贴合，没有采样误差。
        /// </summary>
        void ClassifyTriangles(int segs, int n, float cx, float cz)
        {
            farTriCount = 0;
            farShoreTriCount = 0;

            for (int iz = 0; iz < segs; iz++)
            {
                for (int ix = 0; ix < segs; ix++)
                {
                    int i0 = iz * n + ix;
                    int i1 = i0 + 1;
                    int i2 = i0 + n;
                    int i3 = i2 + 1;

                    float hAvg = (farVerts[i0].y + farVerts[i1].y +
                                  farVerts[i2].y + farVerts[i3].y) * 0.25f;

                    float wx = (farVerts[i0].x + farVerts[i1].x +
                                farVerts[i2].x + farVerts[i3].x) * 0.25f + cx;

                    float wz = (farVerts[i0].z + farVerts[i1].z +
                                farVerts[i2].z + farVerts[i3].z) * 0.25f + cz;

                    // 整块地面统一进 submesh 0。
                    // 岸边改由水面模块的独立网格负责，这里不再分流，
                    // 避免任何一块地面因为分类逻辑出错而消失
                    farTris[farTriCount++] = i0;
                    farTris[farTriCount++] = i2;
                    farTris[farTriCount++] = i1;
                    farTris[farTriCount++] = i1;
                    farTris[farTriCount++] = i2;
                    farTris[farTriCount++] = i3;

                    if (ShoreT(wx, wz, hAvg) > 0.02f)
                        farShoreTriCount++;
                }
            }
        }

        /// <summary>
        /// 远处地面是否已经完成第一次吸附。岸线网格依赖它，
        /// 否则会拿到 NaN 中心、采样出错误高度。
        /// </summary>
        public bool IsReady => !float.IsNaN(lastSnapX) && !float.IsNaN(lastSnapZ);

        /// <summary>
        /// 某个世界坐标处的实际地表高度，含起伏、走廊压平和水盆下沉。
        /// 岸线网格用它贴地，保证和远处地面是同一块地形。
        /// </summary>
        public float SampleGroundHeightWorld(float worldX, float worldZ)
        {
            if (settings == null) return 0f;

            float baseY = stream != null
                ? stream.transform.position.y - settings.farGroundDrop
                : settings.farGroundY;

            // 还没吸附过时没有可靠的中心，直接返回基准面
            if (float.IsNaN(lastSnapX) || float.IsNaN(lastSnapZ)) return baseY;

            float lx = worldX - lastSnapX;
            float lz = worldZ - lastSnapZ;

            return baseY + FarHeight(lx, lz, worldX, worldZ);
        }

        /// <summary>
        /// 岸边程度：0 是普通草地，1 是完全湿透的岸/湖底。
        /// 用水盆函数判定「这里是否被挖过」，再按相对水位的高度平滑过渡，
        /// 所以起伏地形上不会凭空出现一片湿沙。
        /// </summary>
        float ShoreT(float wx, float wz, float heightRelBase)
        {
            if (waterSystem == null) return 0f;

            float basin = waterSystem.SampleBasinHeightOffset(wx, wz);

            // 没被挖过的地方不是岸
            if (basin > -0.001f) return 0f;

            float shoreHeight = Mathf.Max(0.1f, settings.groundShoreHeight);

            // 相对水位的高度：负值在水下，正值在岸上
            float above = heightRelBase + settings.waterSurfaceDepth;

            return 1f - Mathf.Clamp01(above / shoreHeight);
        }

        /// <summary>
        /// 远处地形高度。大尺度丘陵，靠近相机的一段保持水平，
        /// 免得起伏穿出覆盖在上面的近处地面条带。
        /// </summary>
        float FarHeight(float lx, float lz, float wx, float wz)
        {
            float amp = settings.farGroundUndulation;

            // 水盆必须最先算。放在函数末尾的话，
            // 下面那个 amp 提前返回会把整个下沉跳过，
            // 地面保持水平、岸线也就成了平面
            float basin = waterSystem != null
                ? waterSystem.SampleBasinHeightOffset(wx, wz)
                : 0f;

            if (amp <= 0.01f) return basin;

            float scale = Mathf.Max(1f, settings.farGroundUndulationScale);

            float n1 = Mathf.PerlinNoise(wx / scale, wz / scale) - 0.5f;
            float n2 = Mathf.PerlinNoise(wx / (scale * 0.31f), wz / (scale * 0.31f)) - 0.5f;
            float noise = n1 * 0.75f + n2 * 0.25f;

            float dist = Mathf.Sqrt(lx * lx + lz * lz);

            // 起始距离强制不低于近处地面条带的宽度：
            // 否则远处的丘陵会从条带下方穿出来，看起来就是轨道旁边的地面在起伏
            float safeStart = Mathf.Max(settings.stripHalfWidth + 20f,
                                        Mathf.Max(0f, settings.farGroundUndulationStart));

            float fade = Mathf.Max(1f, settings.farGroundUndulationFade);

            float radial = Mathf.Clamp01((dist - safeStart) / fade);

            float h = noise * amp * radial;

            // 向下部分单独限幅。26m 的双向起伏意味着基准以下还会再低 26m，
            // 从近处地面边缘看过去就是一个大坑
            float minH = -amp * Mathf.Clamp01(settings.farGroundUndulationDown);

            h = Mathf.Max(h, minH);

            // 走廊压平：轨道经过的地方不允许有丘陵。
            // 起伏是全向噪声，不压的话铁路往前铺的时候会一头扎进已经隆起的山体
            if (corridorPoints.Count > 0)
            {
                float clearance = Mathf.Max(1f, settings.farGroundCorridorClearance);
                float blend = Mathf.Max(1f, settings.farGroundCorridorBlend);

                float bestSq = float.MaxValue;

                for (int i = 0; i < corridorPoints.Count; i++)
                {
                    Vector3 cp = corridorPoints[i];
                    float dx = cp.x - wx;
                    float dz = cp.z - wz;
                    float d2 = dx * dx + dz * dz;

                    if (d2 < bestSq) bestSq = d2;
                }

                // 只开一次方，比较时用平方距离
                float minDist = Mathf.Sqrt(bestSq);
                h *= Mathf.Clamp01((minDist - clearance) / blend);
            }

            // 水盆在函数开头就算好了，这里只是叠上去。
            // 不再单独调用一次，避免重复计算
            return h + basin;
        }

        // ────────────────────────────────────────────────────────
        // 近处地面条带
        // ────────────────────────────────────────────────────────

        void SyncGroundStrips()
        {
            if (stream == null) return;

            var chunks = stream.Chunks;
            if (chunks == null) return;

            for (int i = 0; i < chunks.Count; i++)
                TryBuildStrip(chunks[i]);

            // 起点后方的延伸段不在主链里，也要铺地面，否则那段轨道悬空
            var leadIn = stream.LeadInChunks;
            if (leadIn != null)
            {
                for (int i = 0; i < leadIn.Count; i++)
                    TryBuildStrip(leadIn[i]);
            }

            // 分支也是正常铁路：它有轨道、有栅栏，就不能没有地面。
            // 每条分支的 chunk 结构和主线一样，直接复用同一个铺地函数
            SyncBranchStrips();

            // 已销毁的 chunk 会留在 HashSet 里，攒多了清一次，避免无限增长
            if (builtChunks.Count > chunks.Count * 2 + 8)
                builtChunks.RemoveWhere(NullPredicate);
        }

        void SyncBranchStrips()
        {
            if (branchManager == null) return;

            var list = branchManager.Branches;
            if (list == null) return;

            for (int b = 0; b < list.Count; b++)
            {
                var branch = list[b];
                if (branch == null || branch.Dead || branch.Stream == null) continue;

                var bChunks = branch.Stream.Chunks;
                if (bChunks == null) continue;

                // 分支和主线一视同仁：每一段都铺地面，不做任何跳过。
                //
                // 之前为了躲开道岔区的共面重叠，我跳过了重叠那段，
                // 结果主线条带够不到的地方留下了空洞，分支开头一段悬空。
                // 宁可让两条条带在道岔点重叠一小段，也不能缺地面。
                for (int i = 0; i < bChunks.Count; i++)
                {
                    var bc = bChunks[i];
                    if (bc == null) continue;

                    TryBuildStrip(bc);
                }

                // 数值诊断：把分支的 stream 原点和首段轨面高度打印出来。
                // 两者和主线在道岔点的 y 应该完全相等
                if (groundDiagCount < 6 && bChunks.Count > 0)
                {
                    groundDiagCount++;

                    var first = bChunks[0];
                    first.SampleWorld(0f, out var startPos, out _);

                    Vector3 origin = branch.Stream.transform.position;

                    Debug.Log($"[GroundDiag] 分支 {branch.Id}：" +
                              $"stream 原点 y={origin.y:F3} " +
                              $"首段轨面 y={startPos.y:F3} " +
                              $"段数={bChunks.Count}");
                }
            }
        }

        void TryBuildStrip(TrackChunk chunk)
        {
            if (chunk == null) return;
            if (builtChunks.Contains(chunk)) return;

            BuildGroundStrip(chunk);
            builtChunks.Add(chunk);
        }

        void BuildGroundStrip(TrackChunk chunk)
        {
            float len = chunk.Length;
            if (len < 1f) return;

            var go = new GameObject("GroundStrip");
            go.transform.SetParent(chunk.transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            int steps = Mathf.Clamp(Mathf.CeilToInt(len / Mathf.Max(1f, settings.sampleStep)), 2, 400);

            // 每步 6 个顶点：左内、左肩、左外、右内、右肩、右外
            const int PerRow = 6;

            var verts = new Vector3[(steps + 1) * PerRow];
            var norms = new Vector3[verts.Length];
            var uvs = new Vector2[verts.Length];

            Vector3 origin = chunk.transform.position;

            float flat = Mathf.Max(3f, settings.flatHalfWidth);
            float shoulder = Mathf.Max(flat + 0.5f, settings.shoulderHalfWidth);
            float outer = Mathf.Max(shoulder + 1f, settings.stripHalfWidth);

            // 下沉量必须单调递增：外侧永远不能比内侧高。
            // 如果 shoulderDrop 填得比 flatDrop 小，剖面会从平坦区往外"拱起"
            // 再落下去，看起来就是条带边缘翘了一圈
            float dropFlat = Mathf.Max(0f, settings.flatDrop);
            float dropShoulder = Mathf.Max(dropFlat, settings.shoulderDrop);
            float dropOuter = Mathf.Max(dropShoulder, settings.outerDrop);

            // 横向中心。双线时两条轨道分别位于 0 和 trackSpacing，
            // 地面要居中在两者之间，而不是以主线为轴（那样会整体偏左）
            float center = settings.groundCenterOffset;

            if (settings.autoCenterOnBothTracks && trackProfile != null && trackProfile.enableSecondTrack)
                center = trackProfile.trackSpacing * 0.5f;

            float hOff = settings.groundHeightOffset;

            for (int i = 0; i <= steps; i++)
            {
                float d = len * i / steps;
                chunk.SampleWorld(d, out var pos, out var fwd);

                Vector3 f = fwd.sqrMagnitude > 1e-8f ? fwd.normalized : Vector3.forward;
                Vector3 right = Vector3.Cross(Vector3.up, f).normalized;

                float railY = pos.y + hOff;
                int b = i * PerRow;

                // 连续剖面：外缘 → 肩部 → 平坦 → 平坦 → 肩部 → 外缘。
                // 中间两点同高，形成覆盖整条铁路的水平面，中间不留空；
                // 平坦高度低于道砟底，地面不会插进道砟。
                // 横向值传「相对地面中心的偏移」，位置由 PutRow 加上 center 得到
                PutRow(verts, uvs, b + 0, pos, right, center, -outer, railY - dropOuter, d);
                PutRow(verts, uvs, b + 1, pos, right, center, -shoulder, railY - dropShoulder, d);
                PutRow(verts, uvs, b + 2, pos, right, center, -flat, railY - dropFlat, d);
                PutRow(verts, uvs, b + 3, pos, right, center, flat, railY - dropFlat, d);
                PutRow(verts, uvs, b + 4, pos, right, center, shoulder, railY - dropShoulder, d);
                PutRow(verts, uvs, b + 5, pos, right, center, outer, railY - dropOuter, d);
            }

            for (int i = 0; i < norms.Length; i++) norms[i] = Vector3.up;

            var tris = new List<int>(steps * (PerRow - 1) * 6);

            for (int i = 0; i < steps; i++)
            {
                int a = i * PerRow;
                int b = (i + 1) * PerRow;

                // 剖面上从 -outer 一路排到 +outer，统一绕序就能保证法线朝上，
                // 不需要区分左右两侧
                for (int k = 0; k < PerRow - 1; k++)
                    AddQuad(tris, a + k, b + k, b + k + 1, a + k + 1);
            }

            for (int i = 0; i < verts.Length; i++) verts[i] -= origin;

            // 诊断：把每个 chunk 的轨道采样高度和地面实际高度打出来。
            // 地面平坦区的高度直接来自 pos.y，pos.y 一变地面就跟着起伏。
            if (diagCount < 16)
            {
                diagCount++;

                chunk.SampleWorld(0f, out var p0, out _);
                chunk.SampleWorld(len * 0.5f, out var pm, out _);
                chunk.SampleWorld(len, out var p1, out _);

                Debug.Log($"[GroundDiag] chunk@{chunk.StartDistance:F0} len={len:F1} " +
                          $"posY 起/中/止 = {p0.y:F3} / {pm.y:F3} / {p1.y:F3}  " +
                          $"地面平坦Y = {p0.y + hOff - settings.flatDrop:F3}");
            }

            var mesh = new Mesh { name = $"Ground_{chunk.StartDistance:F0}" };
            mesh.MarkDynamic();
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();

            go.AddComponent<MeshFilter>().sharedMesh = mesh;

            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = settings.groundMaterial != null
                ? settings.groundMaterial
                : GetOrCreateMaterial(settings.groundColor, ref runtimeGroundMat, "M_Ground");

            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = true;

            // 网格是运行时资产，交给持有者随 chunk 一起回收
            var holder = go.AddComponent<ProceduralTrackMeshHolder>();
            holder.mesh = mesh;
        }

        void PutRow(Vector3[] verts, Vector2[] uvs, int idx,
                    Vector3 center, Vector3 right, float groundCenter,
                    float lateralFromCenter, float y, float d)
        {
            Vector3 p = center + right * (groundCenter + lateralFromCenter);

            // 起伏衰减按「离地面中心多远」算，不能用绝对横向坐标：
            // 地面居中在 groundCenter，用绝对值会让右侧平坦区被误判成外侧
            float und = settings.SampleGroundUndulation(p.x, p.z, Mathf.Abs(lateralFromCenter));

            // 和远处地面共用同一个水盆函数。
            // 近处条带离走廊很近，正常情况下这里是 0，
            // 但调用它能保证两块地形在重叠区完全一致
            if (waterSystem != null)
                und += waterSystem.SampleBasinHeightOffset(p.x, p.z);

            verts[idx] = new Vector3(p.x, y + und, p.z);
            uvs[idx] = new Vector2(lateralFromCenter * settings.groundUvPerMeter,
                                   d * settings.groundUvPerMeter);
        }

        static void AddQuad(List<int> tris, int i0, int i1, int i2, int i3)
        {
            tris.Add(i0); tris.Add(i1); tris.Add(i2);
            tris.Add(i0); tris.Add(i2); tris.Add(i3);
        }

        /// <summary>
        /// 岸边专用材质。用 ShoreOverlay 做 alpha 渐变，
        /// 边界由逐顶点色决定，所以是平滑曲线而不是格子台阶。
        /// </summary>
        Material GetOrCreateShoreMaterial()
        {
            if (runtimeShoreMat != null) return runtimeShoreMat;

            var shader = Shader.Find("BrokenTracks/ShoreOverlay");

            if (shader == null)
            {
                Debug.LogWarning("[TrackEnvironment] 找不到 BrokenTracks/ShoreOverlay，" +
                                 "岸边会退化成硬边");

                return GetOrCreateMaterial(settings.groundShoreColor,
                                           ref runtimeShoreMat, "M_FarGroundShore");
            }

            runtimeShoreMat = new Material(shader) { name = "M_FarGroundShore" };

            if (runtimeShoreMat.HasProperty("_BaseColor"))
                runtimeShoreMat.SetColor("_BaseColor", settings.groundShoreColor);

            if (settings.groundShoreMap != null && runtimeShoreMat.HasProperty("_BaseMap"))
                runtimeShoreMat.SetTexture("_BaseMap", settings.groundShoreMap);

            return runtimeShoreMat;
        }

        /// <summary>地面材质。远处地面保持 URP Lit 不变，
        /// 岸线由 WaterSystem 生成独立网格，不在这里参与。</summary>
        Material GetOrCreateMaterial(Color c, ref Material cache, string name)
        {
            if (cache != null) return cache;

            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");

            cache = new Material(shader) { name = name };

            if (cache.HasProperty("_BaseColor")) cache.SetColor("_BaseColor", c);
            else cache.color = c;

            return cache;
        }

        void OnDestroy()
        {
            if (farGroundMesh != null) Destroy(farGroundMesh);
            if (runtimeGroundMat != null) Destroy(runtimeGroundMat);
            if (runtimeFarMat != null) Destroy(runtimeFarMat);
            if (runtimeShoreMat != null) Destroy(runtimeShoreMat);
        }
    }
}
