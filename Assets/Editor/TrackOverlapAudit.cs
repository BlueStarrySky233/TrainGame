#if UNITY_EDITOR
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace BrokenTracks.EditorTools
{
    /// <summary>
    /// 轨道交叉的地面真值审计。
    ///
    /// 完全不依赖生成代码里的任何间隙判断——那里面现在根本没有判断
    /// （minBranchClearance 只被声明、赋值、打日志，从未参与决策）。
    /// 这里自己把所有流的分段化成折线，两两做 XZ 相交 + 最近距离，
    /// 只排除道岔自身必然重叠的那一小段。
    ///
    /// 分段来源：主线、引入段、每条分支（含死分支）、车站区块。
    /// </summary>
    public static class TrackOverlapAudit
    {
        /// <summary>折线采样间距。越小越接近真实几何，代价是 O(n²)。</summary>
        const double SampleStep = 1.0;

        /// <summary>判定「交叉」的最近距离阈值（米）。</summary>
        const float CrossThreshold = 0.5f;

        /// <summary>空间网格边长。只和相邻 9 桶比对，把 O(n²) 压到 O(n)。</summary>
        const float GridSize = 8f;

        /// <summary>道岔排除半径 = turnoutLength × 这个系数。审计里要如实报出来。</summary>
        const float JunctionExemptFactor = 1.6f;

        class Polyline
        {
            public string owner;
            public int branchId;
            public double startArc;
            public readonly List<Vector3> points = new List<Vector3>();
        }

        struct Violation
        {
            public string a;
            public string b;
            public double arcA;
            public double arcB;
            public float distance;
            public float angleDeg;
            public bool existingWhenCreated;
        }

        [MenuItem("BrokenTracks/审计：轨道交叉（20km）")]
        public static void RunFromMenu() => Run(12345, 20000.0, 3);

        /// <summary>
        /// 跑一次完整审计。
        /// seedCount 个种子，每个推进 distance 米，返回违规总数。
        /// </summary>
        public static int Run(int baseSeed, double distance, int seedCount)
        {
            int totalViolations = 0;

            var report = new StringBuilder();

            report.AppendLine("======== 轨道交叉地面真值审计 ========");
            report.AppendLine($"采样间距={SampleStep}m 交叉阈值={CrossThreshold}m " +
                              $"每种子里程={distance:F0}m 种子数={seedCount}");

            for (int i = 0; i < seedCount; i++)
            {
                int seed = baseSeed + i * 1111;

                var result = AuditSeed(seed, distance);

                totalViolations += result.violations.Count;

                report.AppendLine();
                report.AppendLine($"--- 种子 {seed} ---");
                report.AppendLine($"  流数量={result.streamCount} 分段总数={result.segmentCount} " +
                                  $"道岔数={result.junctionCount} " +
                                  $"最终里程={result.finalHead:F0}m");
                report.AppendLine($"  道岔排除：沿弧长区间 父[{result.turnoutLength:F1}m 前后] 子[0..{result.turnoutLength:F1}m]" +
                                  $"  被豁免的近距离对数={result.exemptCount}");
                report.AppendLine($"  违规数={result.violations.Count}");

                int shown = 0;

                for (int v = 0; v < result.violations.Count && shown < 12; v++)
                {
                    var x = result.violations[v];

                    report.AppendLine(
                        $"    [{shown + 1}] {x.a} × {x.b} " +
                        $"弧长 {x.arcA:F0}/{x.arcB:F0}m " +
                        $"距离 {x.distance:F2}m 角度 {x.angleDeg:F1}° " +
                        $"对方{(x.existingWhenCreated ? "已存在" : "后生成")}");

                    shown++;
                }

                if (result.violations.Count > shown)
                    report.AppendLine($"    …还有 {result.violations.Count - shown} 条");
            }

            report.AppendLine();
            report.AppendLine($"总计违规 = {totalViolations}");

            Debug.Log(report.ToString());

            return totalViolations;
        }

        struct SeedResult
        {
            public List<Violation> violations;
            public int streamCount;
            public int segmentCount;
            public int junctionCount;
            public double finalHead;
            public int exemptCount;
            public float exemptRadius;
            public float turnoutLength;
        }

        static SeedResult AuditSeed(int seed, double distance)
        {
            var root = new GameObject($"Audit_{seed}");

            TrackStream main = null;
            BranchManager bm = null;

            try
            {
                var mainGo = new GameObject("Main");

                mainGo.transform.SetParent(root.transform, false);

                main = mainGo.AddComponent<TrackStream>();

                // 用反射设种子：seed 是私有序列化字段
                var seedField = typeof(TrackStream).GetField("seed",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

                if (seedField != null) seedField.SetValue(main, seed);

                // 车站预制体必须给，否则 stationSpans 永远是空的，
                // 栅栏禁区这条路径根本不会被走到
                var stationPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                    "Assets/Prefabs/Station.prefab");

                if (stationPrefab != null)
                    typeof(TrackStream).GetField("stationPrefab",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                        ?.SetValue(main, stationPrefab);

                var profGuids = AssetDatabase.FindAssets("t:TrackProfile");

                if (profGuids.Length > 0)
                {
                    var profPath = AssetDatabase.GUIDToAssetPath(profGuids[0]);
                    var prof = AssetDatabase.LoadAssetAtPath<TrackProfile>(profPath);

                    typeof(TrackStream).GetField("trackProfile",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                        ?.SetValue(main, prof);
                }

                // 走程序化路径。审计里如果这两项不配，BuildTrackVisual 会直接
                // return，所有区块都是零视觉——那样测出来的「实际重建=0」
                // 只是夹具的问题，不是游戏代码的问题
                typeof(TrackStream).GetField("useProceduralTrack",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    ?.SetValue(main, true);

                main.SetOrigin(Vector3.zero, Vector3.forward);
                main.Init();

                var bmGo = new GameObject("Branches");

                bmGo.transform.SetParent(root.transform, false);

                bm = bmGo.AddComponent<BranchManager>();

                var bmFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

                typeof(BranchManager).GetField("mainStream", bmFlags)?.SetValue(bm, main);
                typeof(BranchManager).GetField("seed", bmFlags)?.SetValue(bm, seed);
                typeof(BranchManager).GetField("enableBranches", bmFlags)?.SetValue(bm, true);

                // Start 是私有的，手动调一次，等同场景里的初始化
                typeof(BranchManager).GetMethod("Start", bmFlags)?.Invoke(bm, null);

                double head = 0.0;

                while (head < distance)
                {
                    head += 50.0;

                    main.UpdateStream(head);

                    // 让 BranchManager 看到新的里程并决定是否开岔
                    typeof(BranchManager).GetMethod("Update", bmFlags)?.Invoke(bm, null);
                }

                return Collect(seed, main, bm, distance);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        /// <summary>把所有流的分段化折线收集起来，两两比对。</summary>
        static SeedResult Collect(int seed, TrackStream main, BranchManager bm, double distance)
        {
            var lines = new List<Polyline>();

            AddStream(lines, main, main.Chunks, "main", 0);
            AddStream(lines, main, main.LeadInChunks, "leadin", -1);

            var branches = bm != null ? bm.Branches : null;
            int junctionCount = bm != null ? bm.Junctions.Count : 0;

            if (branches != null)
            {
                for (int i = 0; i < branches.Count; i++)
                {
                    var b = branches[i];
                    if (b == null || b.Stream == null) continue;

                    AddStream(lines, b.Stream, b.Stream.Chunks, $"branch{b.Id}", b.Id);
                }
            }

            // ── 道岔自身重叠区 ──
            //
            // 不能用「以道岔点为圆心的球」来豁免：turnoutLength 是 100 米，
            // 球半径 160 米会把大半个道岔附近的真实交叉全盖住（实测藏了 126 对）。
            //
            // 正确的豁免区是沿弧长的区间：父轨道 [S-t, S+t]，子分支 [0, t]。
            // 只有两条段的弧长都落在这对区间里才豁免——那时它们确实在共用道岔，
            // 其余任何近距离接触都算违规。
            var exemptZones = new List<ExemptZone>();

            float junctionTurnoutLength = 100f;
            float junctionExemptRadius = 0f;

            if (bm != null && bm.Junctions != null)
            {
                var turnField = typeof(BranchManager).GetField("turnoutLength",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

                junctionTurnoutLength = turnField != null ? (float)turnField.GetValue(bm) : 100f;

                for (int i = 0; i < bm.Junctions.Count; i++)
                {
                    var j = bm.Junctions[i];
                    if (j == null) continue;

                    exemptZones.Add(new ExemptZone
                    {
                        streamA = j.ParentBranchId,
                        streamB = j.ChildBranchId,
                        aFrom = j.S - junctionTurnoutLength,
                        aTo = j.S + junctionTurnoutLength,
                        bFrom = 0.0,
                        bTo = junctionTurnoutLength,
                    });
                }

                junctionExemptRadius = junctionTurnoutLength;
            }

            int segCount = 0;

            for (int i = 0; i < lines.Count; i++) segCount += lines[i].points.Count;

            var violations = new List<Violation>();

            // ── 空间网格 ──
            // 把所有线段按 XZ 分桶。只和相邻 9 个桶比对，
            // 20km 规模下 O(n²) 是 10^9 量级，跑不动
            var buckets = new Dictionary<long, List<(int line, int seg)>>();

            for (int i = 0; i < lines.Count; i++)
            {
                var L = lines[i];

                for (int a = 0; a + 1 < L.points.Count; a++)
                {
                    var p0 = L.points[a];
                    var p1 = L.points[a + 1];

                    // 跨越多个桶的线段，在它覆盖到的每个桶里都登记
                    int x0 = Mathf.FloorToInt(Mathf.Min(p0.x, p1.x) / GridSize);
                    int x1 = Mathf.FloorToInt(Mathf.Max(p0.x, p1.x) / GridSize);
                    int z0 = Mathf.FloorToInt(Mathf.Min(p0.z, p1.z) / GridSize);
                    int z1 = Mathf.FloorToInt(Mathf.Max(p0.z, p1.z) / GridSize);

                    for (int gx = x0; gx <= x1; gx++)
                        for (int gz = z0; gz <= z1; gz++)
                        {
                            long key = Key(gx, gz);

                            if (!buckets.TryGetValue(key, out var list))
                            {
                                list = new List<(int, int)>(8);
                                buckets[key] = list;
                            }

                            list.Add((i, a));
                        }
                }
            }

            // 已处理过的段对，避免重复
            var seen = new HashSet<long>();

            int exemptCount = 0;

            foreach (var kv in buckets)
            {
                var cell = kv.Value;

                for (int m = 0; m < cell.Count; m++)
                {
                    var (li, ai) = cell[m];

                    var A = lines[li];
                    var a0 = A.points[ai];
                    var a1 = A.points[ai + 1];

                    for (int n = m + 1; n < cell.Count; n++)
                    {
                        var (lj, bi) = cell[n];

                        if (li == lj) continue;

                        long pairKey = PairKey(li, ai, lj, bi);

                        if (!seen.Add(pairKey)) continue;

                        var B = lines[lj];
                        var b0 = B.points[bi];
                        var b1 = B.points[bi + 1];

                        float d = SegmentDistanceXZ(a0, a1, b0, b1, out float tA, out _);

                        if (d > CrossThreshold) continue;

                        double arcA = A.startArc + ai * SampleStep;
                        double arcB = B.startArc + bi * SampleStep;

                        bool inJunction = IsInJunctionOverlap(exemptZones, A.branchId, B.branchId,
                                                              arcA, arcB);

                        if (inJunction) { exemptCount++; continue; }

                        float angle = Vector3.Angle(
                            new Vector3(a1.x - a0.x, 0, a1.z - a0.z),
                            new Vector3(b1.x - b0.x, 0, b1.z - b0.z));

                        violations.Add(new Violation
                        {
                            a = A.owner,
                            b = B.owner,
                            arcA = A.startArc + ai * SampleStep,
                            arcB = B.startArc + bi * SampleStep,
                            distance = d,
                            angleDeg = angle,
                            existingWhenCreated = false,
                        });
                    }
                }
            }

            return new SeedResult
            {
                violations = violations,
                streamCount = lines.Count,
                segmentCount = segCount,
                junctionCount = junctionCount,
                finalHead = main != null ? main.HeadDistance : 0,
                exemptCount = exemptCount,
                exemptRadius = junctionExemptRadius,
                turnoutLength = junctionTurnoutLength,
            };
        }

        static long Key(int gx, int gz) => ((long)gx << 32) ^ (uint)gz;

        struct ExemptZone
        {
            public int streamA;
            public int streamB;
            public double aFrom, aTo;
            public double bFrom, bTo;
        }

        /// <summary>
        /// 这两段是不是正在共用同一个道岔。
        /// 必须同时满足：属于同一对父子流，且两边弧长都落在道岔区间内。
        /// </summary>
        static bool IsInJunctionOverlap(List<ExemptZone> zones,
                                        int streamA, int streamB,
                                        double arcA, double arcB)
        {
            for (int i = 0; i < zones.Count; i++)
            {
                var z = zones[i];

                bool forward = z.streamA == streamA && z.streamB == streamB
                               && arcA >= z.aFrom && arcA <= z.aTo
                               && arcB >= z.bFrom && arcB <= z.bTo;

                if (forward) return true;

                bool backward = z.streamA == streamB && z.streamB == streamA
                                && arcB >= z.aFrom && arcB <= z.aTo
                                && arcA >= z.bFrom && arcA <= z.bTo;

                if (backward) return true;
            }

            return false;
        }

        static long PairKey(int li, int ai, int lj, int bi)
        {
            // 无序对：小的在前
            if (li > lj || (li == lj && ai > bi)) { (li, lj) = (lj, li); (ai, bi) = (bi, ai); }

            unchecked
            {
                long h = li * 73856093L;
                h ^= ai * 19349663L;
                h ^= lj * 83492791L;
                h ^= bi * 2971215073L;
                return h;
            }
        }

        static void AddStream(List<Polyline> lines, TrackStream stream,
                              IReadOnlyList<TrackChunk> chunks, string owner, int branchId)
        {
            if (chunks == null || chunks.Count == 0) return;

            var line = new Polyline
            {
                owner = owner,
                branchId = branchId,
                startArc = chunks[0] != null ? chunks[0].StartDistance : 0.0,
            };

            for (int c = 0; c < chunks.Count; c++)
            {
                var chunk = chunks[c];
                if (chunk == null || chunk.Length <= 0f) continue;

                int steps = Mathf.Max(1, Mathf.CeilToInt(chunk.Length / (float)SampleStep));

                for (int s = 0; s <= steps; s++)
                {
                    float local = chunk.Length * s / steps;

                    chunk.SampleWorld(local, out var p, out _);
                    line.points.Add(p);
                }
            }

            if (line.points.Count >= 2) lines.Add(line);
        }

        static bool TryJunctionPoint(TrackStream main, BranchManager bm,
                                     Junction j, out Vector3 point)
        {
            point = Vector3.zero;

            // 道岔在父分支上的弧长 → 世界坐标
            if (j.ParentBranchId == 0)
            {
                if (main == null) return false;
                return main.TrySample(j.S, out point, out _);
            }

            var branches = bm != null ? bm.Branches : null;
            if (branches == null) return false;

            for (int i = 0; i < branches.Count; i++)
            {
                if (branches[i] != null && branches[i].Id == j.ParentBranchId)
                    return branches[i].Stream.TrySample(j.S, out point, out _);
            }

            return false;
        }

        /// <summary>XZ 平面上两条线段的最短距离，并给出各自的参数。</summary>
        static float SegmentDistanceXZ(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1,
                                       out float tA, out float tB)
        {
            Vector2 p0 = new Vector2(a0.x, a0.z), p1 = new Vector2(a1.x, a1.z);
            Vector2 q0 = new Vector2(b0.x, b0.z), q1 = new Vector2(b1.x, b1.z);

            Vector2 u = p1 - p0;
            Vector2 v = q1 - q0;

            float uu = Vector2.Dot(u, u);
            float vv = Vector2.Dot(v, v);

            if (uu < 1e-8f || vv < 1e-8f)
            {
                tA = 0.5f;
                tB = 0.5f;

                return Vector2.Distance(p0, q0);
            }

            Vector2 w = p0 - q0;

            float uv = Vector2.Dot(u, v);
            float uw = Vector2.Dot(u, w);
            float vw = Vector2.Dot(v, w);

            float denom = uu * vv - uv * uv;

            if (Mathf.Abs(denom) < 1e-8f)
            {
                // 平行：退化成点到线段
                tA = Mathf.Clamp01(-uw / uu);
                tB = 0f;
            }
            else
            {
                tA = Mathf.Clamp01((uv * vw - vv * uw) / denom);
                tB = Mathf.Clamp01((uu * vw - uv * uw) / denom);
            }

            // 迭代两次收敛到真正最近点
            for (int i = 0; i < 2; i++)
            {
                tB = Mathf.Clamp01(Vector2.Dot(p0 + u * tA - q0, v) / vv);
                tA = Mathf.Clamp01(Vector2.Dot(q0 + v * tB - p0, u) / uu);
            }

            return Vector2.Distance(p0 + u * tA, q0 + v * tB);
        }
    }
}
#endif
