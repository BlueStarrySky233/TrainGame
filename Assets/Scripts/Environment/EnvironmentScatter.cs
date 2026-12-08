using System.Collections.Generic;
using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 在轨道两侧确定性散布植被与岩石。
    ///
    /// 确定性：所有随机值都由「全局弧长格子索引 + 种子」哈希得到，
    /// 所以同一段路永远长同样的东西。将来联机客户端只要拿同样的种子和样条，
    /// 就能重建出一模一样的景物。
    ///
    /// 纯视觉：实例化时会移除所有碰撞体，列车/相机/玩家都不从这里读取任何东西。
    /// </summary>
    public class EnvironmentScatter : MonoBehaviour
    {
        [SerializeField] TrackStream stream;
        [SerializeField] EnvironmentSettings settings;

        [Tooltip("用来把地面高度居中到两条轨道之间。必须与 TrackEnvironment 用同一份")]
        [SerializeField] TrackProfile trackProfile;

        [Tooltip("可选。指定后道具会避开水域，并按挖出的盆底高度摆放")]
        [SerializeField] WaterSystem waterSystem;

        [Tooltip("可选。指定后道具会避开所有分支轨道")]
        [SerializeField] BranchManager branchManager;

        [Header("调试")]
        [SerializeField] bool verbose;

        readonly HashSet<TrackChunk> builtChunks = new HashSet<TrackChunk>();

        // 已经检查过的分支 chunk。分支是后来才出现的，
        // 它铺过的地方如果已经长好了树，那些树不会自己让开
        readonly HashSet<TrackChunk> purgedBranchChunks = new HashSet<TrackChunk>();

        // 诊断计数器
        static int diagTrackDist;
        static readonly System.Predicate<TrackChunk> NullPredicate = c => c == null;

        // Standard 材质的 URP 替身缓存，避免每棵树都新建一份
        static readonly Dictionary<Material, Material> urpVariants = new Dictionary<Material, Material>();

        void Reset()
        {
            stream = FindFirstObjectByType<TrackStream>(FindObjectsInactive.Include);
        }

        void Start()
        {
            if (stream == null) stream = FindFirstObjectByType<TrackStream>(FindObjectsInactive.Include);

            // 没手动指定也自动找，否则道具会长到分支轨道上
            if (branchManager == null)
                branchManager = FindFirstObjectByType<BranchManager>(FindObjectsInactive.Include);

            if (settings == null)
            {
                Debug.LogWarning("[EnvironmentScatter] 没有指定 EnvironmentSettings，散布系统不工作");
                enabled = false;
                return;
            }

            if (settings.treePrefabs == null || settings.treePrefabs.Length == 0)
                Debug.LogWarning("[EnvironmentScatter] treePrefabs 是空的，路边不会有树");
        }

        void LateUpdate()
        {
            if (settings == null || !settings.enableProps) return;
            if (stream == null) return;

            var chunks = stream.Chunks;
            if (chunks == null) return;

            for (int i = 0; i < chunks.Count; i++)
                TryBuild(chunks[i]);

            var leadIn = stream.LeadInChunks;
            if (leadIn != null)
            {
                for (int i = 0; i < leadIn.Count; i++)
                    TryBuild(leadIn[i]);
            }

            // 分支也是正常铁路，两侧也要长树长草。
            // 之前只遍历主线，分支铺出去之后两边一直是空的
            if (branchManager != null)
            {
                var list = branchManager.Branches;

                if (list != null)
                {
                    for (int b = 0; b < list.Count; b++)
                    {
                        var branch = list[b];

                        // 不看 Dead / Passed / Released 之外的任何状态：
                        // 只要它还有区块摆在那里，轨道几何就在，两边就该长东西，
                        // 而且它铺过的地方必须先清出来。之前这里 skip 了 Dead，
                        // 死分支的轨道旁边就永远长不出植物，也不会清掉旧的
                        if (branch == null || branch.Released) continue;
                        if (branch.Stream == null) continue;

                        var bChunks = branch.Stream.Chunks;
                        if (bChunks == null) continue;

                        for (int i = 0; i < bChunks.Count; i++)
                        {
                            var bc = bChunks[i];
                            if (bc == null) continue;

                            // 分支是新来的：它铺到的地方如果早就长好了树，
                            // 那些树必须先让开，然后再给分支两侧补种。
                            // 不看 Dead——死分支的轨道还在那里
                            if (!purgedBranchChunks.Contains(bc))
                            {
                                purgedBranchChunks.Add(bc);
                                PurgeOverlappingChunks(bc);
                            }

                            TryBuild(bc);
                        }
                    }
                }
            }

            if (builtChunks.Count > chunks.Count * 2 + 8)
                builtChunks.RemoveWhere(NullPredicate);

            if (purgedBranchChunks.Count > 512)
                purgedBranchChunks.RemoveWhere(NullPredicate);
        }

        /// <summary>
        /// 分支 chunk 刚刚出现。找出空间上和它重叠的**所有**已构建区块——
        /// 主线、主线引出段、以及每一条兄弟分支——把它们的散布物清掉，
        /// 让它们下一帧重新构建，那时候 IsNearAnyTrack 就能看到这条新分支。
        ///
        /// 影响半径用 propEndLateral 而不是 corridorHalfWidth：
        /// 道具最远能散到 propEndLateral 那么远，只按走廊宽度判断会漏掉一片。
        /// </summary>
        void PurgeOverlappingChunks(TrackChunk branchChunk)
        {
            branchChunk.SampleWorld(branchChunk.Length * 0.5f, out var bp, out _);

            float bRadius = branchChunk.Length * 0.5f;
            float reach = bRadius + Mathf.Max(settings.propEndLateral, settings.corridorHalfWidth);

            int purged = 0;

            purged += PurgeList(stream != null ? stream.Chunks : null, bp, reach);
            if (stream != null) purged += PurgeList(stream.LeadInChunks, bp, reach);

            if (branchManager != null && branchManager.Branches != null)
            {
                for (int i = 0; i < branchManager.Branches.Count; i++)
                {
                    var b = branchManager.Branches[i];
                    if (b == null || b.Stream == null) continue;

                    purged += PurgeList(b.Stream.Chunks, bp, reach);
                }
            }

            // 无论清没清到，都记一行——上一版挂在 verbose 后面，
            // 结果"修了但看不见"，等于没修
            Debug.Log($"[EnvironmentScatter] 分支区块 弧长{branchChunk.StartDistance:F0}m " +
                      $"影响半径{reach:F0}m，清除了 {purged} 个相邻区块的散布物");
        }

        int PurgeList(System.Collections.Generic.IReadOnlyList<TrackChunk> list, Vector3 bp, float reach)
        {
            if (list == null) return 0;

            int purged = 0;

            for (int i = 0; i < list.Count; i++)
            {
                var mc = list[i];
                if (mc == null) continue;
                if (!builtChunks.Contains(mc)) continue;

                mc.SampleWorld(mc.Length * 0.5f, out var mp, out _);

                float need = reach + mc.Length * 0.5f;

                if ((mp - bp).sqrMagnitude > need * need) continue;

                var scatter = mc.transform.Find("Scatter");

                if (scatter != null)
                {
                    Destroy(scatter.gameObject);
                    purged++;
                }

                builtChunks.Remove(mc);
            }

            return purged;
        }

        void TryBuild(TrackChunk chunk)
        {
            if (chunk == null) return;
            if (builtChunks.Contains(chunk)) return;

            BuildForChunk(chunk);
            builtChunks.Add(chunk);
        }

        void BuildForChunk(TrackChunk chunk)
        {
            float len = chunk.Length;
            if (len < 1f) return;

            var root = new GameObject("Scatter");
            root.transform.SetParent(chunk.transform, false);
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;

            float cellLen = Mathf.Max(2f, settings.cellLength);
            float cellLat = Mathf.Max(2f, settings.cellLateral);

            // 地面居中在两条轨道之间，起伏衰减和高度都要按「离地面中心多远」算
            float groundCenter = 0f;

            if (settings.autoCenterOnBothTracks && trackProfile != null && trackProfile.enableSecondTrack)
                groundCenter = trackProfile.trackSpacing * 0.5f;

            float startLat = Mathf.Max(0f, settings.propStartLateral);
            float endLat = Mathf.Max(startLat + cellLat, settings.propEndLateral);

            int alongCells = Mathf.Max(1, Mathf.CeilToInt(len / cellLen));
            int lateralCells = Mathf.Max(1, Mathf.CeilToInt((endLat - startLat) / cellLat));

            int placed = 0;

            for (int ai = 0; ai < alongCells; ai++)
            {
                for (int li = 0; li < lateralCells; li++)
                {
                    for (int side = -1; side <= 1; side += 2)
                    {
                        // 用全局弧长算格子索引，保证跨 chunk 一致
                        double globalS = chunk.StartDistance + (ai + 0.5) * cellLen;
                        int gCell = Mathf.FloorToInt((float)(globalS / cellLen));

                        uint h = Mix((uint)(gCell + 9176), (uint)(li * 131 + (side > 0 ? 977 : 0) + settings.propSeed));

                        float rType = Rand01(h);
                        float rPick = Rand01(Hash(h + 1));
                        float rScale = Rand01(Hash(h + 2));
                        float rYaw = Rand01(Hash(h + 3));
                        float rJitD = Rand01(Hash(h + 4));
                        float rJitL = Rand01(Hash(h + 5));

                        GameObject prefab = PickPrefab(rType, rPick);
                        if (prefab == null) continue;

                        float d = (ai + 0.5f + (rJitD - 0.5f) * 0.8f) * cellLen;
                        d = Mathf.Clamp(d, 0.5f, len - 0.5f);

                        float lateral = side * (startLat + (li + 0.5f + (rJitL - 0.5f) * 0.8f) * cellLat);
                        lateral = side * Mathf.Clamp(Mathf.Abs(lateral), startLat, endLat);

                        chunk.SampleWorld(d, out var pos, out var fwd);

                        Vector3 f = fwd.sqrMagnitude > 1e-8f ? fwd.normalized : Vector3.forward;
                        Vector3 right = Vector3.Cross(Vector3.up, f).normalized;

                        Vector3 world = pos + right * lateral;

                        // 水盆范围内不种东西。用同一个函数判定，
                        // 和地面挖坑的范围严格一致
                        if (waterSystem != null &&
                            waterSystem.SampleBasinHeightOffset(world.x, world.z) < -0.02f)
                        {
                            continue;
                        }

                        world.y = GroundY(world, Mathf.Abs(lateral - groundCenter), pos.y);

                        // 车站范围内不种东西，否则树会长到站台上
                        double globalArc = chunk.StartDistance + d;

                        if (stream != null &&
                            stream.IsNearStation(world, globalArc, settings.stationClearance))
                        {
                            continue;
                        }

                        // 分支也是正常铁路：轨道、道砟占的地方不能长树长草。
                        // 道具是按主线弧长散布的，横向能散到一百多米，
                        // 分支刚好就在那个范围里
                        // 道岔排除区。道岔周围那一圈里主线和新分支是并在一起
                        // 岔开的，中间那块楔形区域离两条轨道都远，
                        // 任何「离轨道多远」的判据都拦不住它——单独一个圆形禁区
                        if (branchManager != null &&
                            branchManager.IsInAnyTurnoutZone(world, out _, out _))
                        {
                            continue;
                        }

                        if (IsNearAnyTrack(world))
                        {
                            continue;
                        }

                        var go = Instantiate(prefab, root.transform);
                        go.name = $"{prefab.name}_{ai}_{li}_{(side > 0 ? "R" : "L")}";
                        go.transform.position = world;
                        go.transform.rotation = Quaternion.Euler(0f, rYaw * 360f, 0f);

                        float sc = Mathf.Lerp(settings.propScaleRange.x, settings.propScaleRange.y, rScale);
                        go.transform.localScale = prefab.transform.localScale * sc;

                        Prepare(go);

                        placed++;
                    }
                }
            }

            if (verbose)
                Debug.Log($"[EnvironmentScatter] chunk@{chunk.StartDistance:F0} 放下了 {placed} 个道具");
        }

        GameObject PickPrefab(float rType, float rPick)
        {
            float t = settings.treeChance;
            float b = t + settings.bushChance;
            float r = b + settings.rockChance;
            float g = r + settings.grassChance;

            if (rType < t) return Pick(settings.treePrefabs, rPick);
            if (rType < b) return Pick(settings.bushPrefabs, rPick);
            if (rType < r) return Pick(settings.rockPrefabs, rPick);
            if (rType < g) return Pick(settings.grassPrefabs, rPick);

            return null;
        }

        static GameObject Pick(GameObject[] list, float r)
        {
            if (list == null || list.Length == 0) return null;

            int i = Mathf.Clamp((int)(r * list.Length), 0, list.Length - 1);
            return list[i];
        }

        /// <summary>按地面剖面 + 起伏求某个位置的地表高度。</summary>
        /// <summary>
        /// 离任何分支轨道太近就不种东西。
        /// 分支和主线一样有轨道、道砟和枕木，树长在那上面会穿模。
        ///
        /// 判定用分支自己的弧长采样：TryGetTrackArc 返回最近的横向距离，
        /// 分支末端之外的位置会得到很大的距离，不会误判。
        /// </summary>
        /// <summary>
        /// 地面真值审计。完全不碰 TryGetTrackArc 和 IsNearAnyTrack——
        /// 那套谓词就是嫌疑对象，用它来查等于自己证明自己没错。
        ///
        /// 做法：把每一条轨道的中心线按 2 米采样成点云，按 20 米格子分桶；
        /// 然后逐个道具查它所在格子及周围 3×3，找最近的中心线样本。
        /// 距离小于 corridorHalfWidth + extraMargin 就算压线。
        ///
        /// 采样覆盖：主线、LeadInChunks、每一条分支（含 Dead 和未释放的），
        /// 因为死分支的轨道几何仍然摆在那里，树长上去一样穿模。
        /// </summary>
        public int AuditGroundTruth(float extraMargin, int maxReport)
        {
            const float StepAlong = 2f;
            const float CellSize = 20f;

            var grid = new Dictionary<long, List<Vector3>>(2048);

            int totalSamples = 0;
            int trackCount = 0;

            totalSamples += BakeChunks(stream != null ? stream.Chunks : null,
                                       "主线", grid, StepAlong, CellSize, ref trackCount);

            if (stream != null)
                totalSamples += BakeChunks(stream.LeadInChunks, "主线引出段", grid, StepAlong, CellSize, ref trackCount);

            int branchCount = 0;

            if (branchManager != null && branchManager.Branches != null)
            {
                for (int i = 0; i < branchManager.Branches.Count; i++)
                {
                    var b = branchManager.Branches[i];
                    if (b == null || b.Stream == null) continue;

                    branchCount++;

                    string tag = $"分支{b.Id}{(b.Dead ? "(死)" : "")}";
                    totalSamples += BakeChunks(b.Stream.Chunks, tag, grid, StepAlong, CellSize, ref trackCount);
                }
            }

            float limit = Mathf.Max(1f, settings.corridorHalfWidth + extraMargin);
            float limitSq = limit * limit;

            int bad = 0;
            int reported = 0;

            if (stream != null)
                AuditChunks(stream.Chunks, "主线", grid, CellSize, limitSq, ref bad, ref reported, maxReport);

            if (branchManager != null && branchManager.Branches != null)
            {
                for (int i = 0; i < branchManager.Branches.Count; i++)
                {
                    var b = branchManager.Branches[i];
                    if (b == null || b.Stream == null) continue;

                    AuditChunks(b.Stream.Chunks, $"分支{b.Id}", grid, CellSize, limitSq,
                                ref bad, ref reported, maxReport);
                }
            }

            Debug.Log($"[GT] 采样点数={totalSamples} 区块数={trackCount} 分支数={branchCount} " +
                      $"判定半径={limit:F1}m 压线道具={bad}");

            return bad;
        }

        int BakeChunks(System.Collections.Generic.IReadOnlyList<TrackChunk> chunks, string tag,
                       Dictionary<long, List<Vector3>> grid,
                       float step, float cell, ref int trackCount)
        {
            if (chunks == null) return 0;

            int n = 0;

            for (int i = 0; i < chunks.Count; i++)
            {
                var c = chunks[i];
                if (c == null) continue;

                trackCount++;

                int steps = Mathf.Max(1, Mathf.CeilToInt(c.Length / step));

                for (int k = 0; k <= steps; k++)
                {
                    float d = c.Length * k / steps;

                    c.SampleWorld(d, out var p, out _);

                    long key = CellKey(p, cell);

                    if (!grid.TryGetValue(key, out var bucket))
                    {
                        bucket = new List<Vector3>(8);
                        grid[key] = bucket;
                    }

                    bucket.Add(p);
                    n++;
                }
            }

            return n;
        }

        void AuditChunks(System.Collections.Generic.IReadOnlyList<TrackChunk> chunks, string source,
                         Dictionary<long, List<Vector3>> grid,
                         float cell, float limitSq,
                         ref int bad, ref int reported, int maxReport)
        {
            if (chunks == null) return;

            for (int i = 0; i < chunks.Count; i++)
            {
                var c = chunks[i];
                if (c == null) continue;

                var root = c.transform.Find("Scatter");
                if (root == null) continue;

                for (int k = 0; k < root.childCount; k++)
                {
                    var child = root.GetChild(k);
                    if (child == null) continue;

                    Vector3 p = child.position;

                    if (!NearestSq(p, grid, cell, out float bestSq)) continue;
                    if (bestSq > limitSq) continue;

                    bad++;

                    if (reported >= maxReport) continue;

                    reported++;

                    Debug.LogWarning($"[GT] 压线：{child.name} " +
                                     $"位置=({p.x:F1},{p.y:F1},{p.z:F1}) " +
                                     $"距离={Mathf.Sqrt(bestSq):F2}m " +
                                     $"道具所属={source}");
                }
            }
        }

        static long CellKey(Vector3 p, float cell)
        {
            int cx = Mathf.FloorToInt(p.x / cell);
            int cz = Mathf.FloorToInt(p.z / cell);

            return ((long)cx << 32) ^ (uint)cz;
        }

        static bool NearestSq(Vector3 p, Dictionary<long, List<Vector3>> grid, float cell,
                              out float bestSq)
        {
            bestSq = float.MaxValue;

            int cx = Mathf.FloorToInt(p.x / cell);
            int cz = Mathf.FloorToInt(p.z / cell);

            bool found = false;

            for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
            {
                long key = ((long)(cx + dx) << 32) ^ (uint)(cz + dz);

                if (!grid.TryGetValue(key, out var bucket)) continue;

                for (int i = 0; i < bucket.Count; i++)
                {
                    float d = (bucket[i] - p).sqrMagnitude;

                    if (d < bestSq)
                    {
                        bestSq = d;
                        found = true;
                    }
                }
            }

            return found;
        }

        /// <summary>
        /// 旧版审计：和放置用同一个谓词，只能证明「谓词和它自己一致」，
        /// 证明不了谓词对不对。留着只是为了让 LeakProbe 的旧调用还能编译。
        /// </summary>
        public int AuditPropsOnTracks(float reportRadius)
        {
            int bad = 0;
            int reported = 0;

            float limit = Mathf.Max(1f, reportRadius);

            for (int pass = 0; pass < 2; pass++)
            {
                System.Collections.Generic.IReadOnlyList<TrackChunk> list;

                if (pass == 0)
                {
                    if (stream == null || stream.Chunks == null) continue;
                    list = stream.Chunks;
                }
                else
                {
                    if (branchManager == null || branchManager.Branches == null) continue;

                    var tmp = new List<TrackChunk>();

                    for (int b = 0; b < branchManager.Branches.Count; b++)
                    {
                        var br = branchManager.Branches[b];
                        if (br == null || br.Stream == null || br.Stream.Chunks == null) continue;
                        tmp.AddRange(br.Stream.Chunks);
                    }

                    list = tmp;
                }

                for (int i = 0; i < list.Count; i++)
                {
                    var c = list[i];
                    if (c == null) continue;

                    var root = c.transform.Find("Scatter");
                    if (root == null) continue;

                    for (int k = 0; k < root.childCount; k++)
                    {
                        var child = root.GetChild(k);
                        if (child == null) continue;

                        Vector3 p = child.position;

                        if (!IsNearAnyTrack(p, limit)) continue;

                        bad++;

                        if (reported < 20)
                        {
                            reported++;

                            float dMain = -1f;
                            if (stream != null && stream.TryGetTrackArc(p, out _, out float ml))
                                dMain = ml;

                            Debug.LogWarning($"[ScatterAudit] 道具压在轨道上：{child.name} " +
                                             $"位置=({p.x:F1},{p.y:F1},{p.z:F1}) " +
                                             $"离主线={dMain:F1}m " +
                                             $"来源={(pass == 0 ? "主线" : "分支")} " +
                                             $"chunk弧长={c.StartDistance:F0}m");
                        }
                    }
                }
            }

            Debug.Log($"[ScatterAudit] 完成：共 {bad} 个道具落在 {limit:F0}m 走廊内");
            return bad;
        }

        /// <summary>
        /// 离任何一条轨道太近就不种东西——主线也算。
        ///
        /// 之前只查分支，所以分支上散布的道具如果落到主线轨道附近不会被排除；
        /// 反过来分支绕回来贴近主线时，主线上散布的道具也可能压到分支上。
        /// 两边都查才是完整判据。
        /// </summary>
        bool IsNearAnyTrack(Vector3 world)
        {
            return IsNearAnyTrack(world, settings.corridorHalfWidth);
        }

        bool IsNearAnyTrack(Vector3 world, float clearRadius)
        {
            float clear = Mathf.Max(2f, clearRadius);
            float maxSq = clear * clear;

            bool mainHit = false;
            float mainLat = -1f;

            if (stream != null && stream.TryGetTrackArc(world, out _, out float ml))
            {
                mainLat = ml;
                if (ml * ml <= maxSq) mainHit = true;
            }

            if (diagTrackDist < 40 && mainLat >= 0f && mainLat < 40f)
            {
                diagTrackDist++;

                Debug.Log($"[TrackDist] world=({world.x:F1},{world.y:F1},{world.z:F1}) " +
                          $"stream={(stream != null ? "ok" : "NULL")} " +
                          $"主线lat={mainLat:F2}m 阈值={clear:F1}m 主线判近={mainHit} " +
                          $"判定结果={(mainHit ? "排除" : "放行")}");
            }

            if (mainHit) return true;

            if (branchManager == null)
            {
                if (diagTrackDist < 40 && mainLat >= 0f && mainLat < 40f)
                {
                    diagTrackDist++;
                    Debug.Log("[TrackDist] branchManager 是 NULL，分支判定被跳过");
                }
                return false;
            }

            var list = branchManager.Branches;

            if (list == null)
            {
                if (diagTrackDist < 40 && mainLat >= 0f && mainLat < 40f)
                {
                    diagTrackDist++;
                    Debug.Log("[TrackDist] Branches 列表是 NULL");
                }
                return false;
            }

            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                if (b == null || b.Stream == null) continue;

                // 不看 Dead：只要分支的区块还摆在那里，它的轨道几何就在，
                // 树长上去照样穿模。Dead 只表示「不再延伸」，不是「已经拆掉」
                if (b.Stream.Chunks == null) continue;

                if (!b.Stream.TryGetTrackArc(world, out _, out float lateral)) continue;

                if (lateral * lateral <= maxSq) return true;
            }

            return false;
        }

        float GroundY(Vector3 world, float lateralAbs, float railY)
        {
            float flat = Mathf.Max(3f, settings.flatHalfWidth);
            float shoulder = Mathf.Max(flat + 0.5f, settings.shoulderHalfWidth);
            float outer = Mathf.Max(shoulder + 1f, settings.stripHalfWidth);

            float yFlat = railY - settings.flatDrop + settings.groundHeightOffset;
            float yShoulder = railY - settings.shoulderDrop + settings.groundHeightOffset;
            float yOuter = railY - settings.outerDrop + settings.groundHeightOffset;

            float baseY;

            if (lateralAbs <= flat)
            {
                baseY = yFlat;
            }
            else if (lateralAbs <= shoulder)
            {
                baseY = Mathf.Lerp(yFlat, yShoulder, (lateralAbs - flat) / (shoulder - flat));
            }
            else if (lateralAbs <= outer)
            {
                baseY = Mathf.Lerp(yShoulder, yOuter, (lateralAbs - shoulder) / (outer - shoulder));
            }
            else
            {
                baseY = yOuter;
            }

            // 与显示的地面用同一个起伏函数，树才不会浮空或陷进去
            float y = baseY + settings.SampleGroundUndulation(world.x, world.z, lateralAbs);

            // 水盆也是地面的一部分，位置同样要跟着下沉，
            // 否则岸边的道具会悬在半空
            if (waterSystem != null)
                y += waterSystem.SampleBasinHeightOffset(world.x, world.z);

            return y;
        }

        /// <summary>去掉碰撞体，必要时把 Standard 材质换成 URP 替身。</summary>
        static void Prepare(GameObject go)
        {
            foreach (var c in go.GetComponentsInChildren<Collider>(true))
                Destroy(c);

            foreach (var r in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

                var src = r.sharedMaterial;
                if (src == null) continue;

                if (src.shader != null &&
                    src.shader.name.IndexOf("Universal", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    src.enableInstancing = true;
                    continue;
                }

                r.sharedMaterial = GetUrpVariant(src);
            }
        }

        /// <summary>Standard 材质在 URP 下渲染不出来，转一份 Lit 替身。</summary>
        static Material GetUrpVariant(Material src)
        {
            if (urpVariants.TryGetValue(src, out var cached) && cached != null)
                return cached;

            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) return src;

            var m = new Material(shader) { name = src.name + " (URP)" };

            if (src.HasProperty("_MainTex") && m.HasProperty("_BaseMap"))
                m.SetTexture("_BaseMap", src.GetTexture("_MainTex"));

            if (src.HasProperty("_Color") && m.HasProperty("_BaseColor"))
                m.SetColor("_BaseColor", src.GetColor("_Color"));

            if (src.HasProperty("_BumpMap") && m.HasProperty("_BumpMap"))
            {
                var normal = src.GetTexture("_BumpMap");
                if (normal != null)
                {
                    m.SetTexture("_BumpMap", normal);
                    m.EnableKeyword("_NORMALMAP");
                }
            }

            m.enableInstancing = true;

            urpVariants[src] = m;
            return m;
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

        static uint Mix(uint a, uint b)
        {
            return Hash(a * 0x9E3779B1u ^ b);
        }

        static float Rand01(uint h)
        {
            return (h & 0x00FFFFFF) / 16777215f;
        }
    }
}
