#if UNITY_EDITOR
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace BrokenTracks.EditorTools
{
    /// <summary>
    /// 分支形状审计。
    ///
    /// 专门验证「分支一直分、一直弯，最后绕回主线」这个怀疑。
    /// 对每条分支累计它的转向角（带符号、按弧长加权），
    /// 并比较终点到道岔点的直线距离与它实际走过的弧长：
    ///
    ///   转角接近 0    → 基本直
    ///   转角 90~180   → 大弯，还算合理
    ///   转角 > 180    → 已经掉头，会绕回来
    ///   绕回比 < 0.4  → 走了很远但离起点很近，就是绕圈
    /// </summary>
    public static class BranchShapeAudit
    {
        static readonly BindingFlags Flags =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        const float SampleStep = 5f;

        [MenuItem("BrokenTracks/审计：分支形状与绕圈")]
        public static void RunFromMenu() => Run(12345, 20000.0, 3);

        public static int Run(int baseSeed, double distance, int seedCount)
        {
            var report = new StringBuilder();

            report.AppendLine("======== 分支形状审计 ========");
            report.AppendLine($"采样间距={SampleStep}m 每种子里程={distance:F0}m 种子数={seedCount}");

            int totalTurning = 0;
            int totalLoops = 0;

            for (int i = 0; i < seedCount; i++)
            {
                int seed = baseSeed + i * 1111;

                AuditSeed(seed, distance, report, ref totalTurning, ref totalLoops);
            }

            report.AppendLine();
            report.AppendLine($"累计转角超过 180° 的分支 = {totalTurning}");
            report.AppendLine($"判定为绕圈（绕回比 < 0.4）的分支 = {totalLoops}");

            // ── 预算有效性验证 ──
            //
            // 真实分支只有 900~1000m 长，转角都碰不到预算上限，
            // 拿它们证明不了预算有没有生效。这里直接构造一条
            // 跑满 20km 的流，分别在没有预算/有预算两种情况下测转角。
            report.AppendLine();
            report.AppendLine("--- 转角预算有效性（单条流跑满 20km，测裁剪触发次数）---");

            // 直接读 TrackStream 内部的累积转角和裁剪计数，
            // 比从采样反推可靠：随机游走的累积是正负抵消的，
            // 采样出来的绝对值不代表预算有没有被触到
            for (int seedOffset = 0; seedOffset < 6; seedOffset++)
            {
                var (turnFree, clampFree, lenFree) = MeasureLongStream(baseSeed + seedOffset, distance, 0f);
                var (turnCap, clampCap, lenCap) = MeasureLongStream(baseSeed + seedOffset, distance, 120f);

                bool withinBudget = Mathf.Abs(turnCap) <= 120.5f;

                report.AppendLine(
                    $"  种子+{seedOffset}: 无预算 转角={turnFree:F0}° 裁剪={clampFree} 长={lenFree:F0}m | " +
                    $"预算120 转角={turnCap:F0}° 裁剪={clampCap} 长={lenCap:F0}m " +
                    $"{(withinBudget ? "✓ 未超预算" : "✗ 超了")}");
            }

            Debug.Log(report.ToString());

            return totalTurning + totalLoops;
        }

        /// <summary>
        /// 建一条从原点出发的流，跑满 distance，返回它的累积转角。
        /// budget 为 0 表示不限制。
        /// </summary>
        static (float turn, int clamps, float length) MeasureLongStream(
            int seed, double distance, float budget)
        {
            var root = new GameObject("LongStream");

            try
            {
                var go = new GameObject("S");
                go.transform.SetParent(root.transform, false);

                var st = go.AddComponent<TrackStream>();

                typeof(TrackStream).GetField("seed", Flags)?.SetValue(st, seed + 999);

                var profGuids = AssetDatabase.FindAssets("t:TrackProfile");

                if (profGuids.Length > 0)
                {
                    var prof = AssetDatabase.LoadAssetAtPath<TrackProfile>(
                        AssetDatabase.GUIDToAssetPath(profGuids[0]));

                    typeof(TrackStream).GetField("trackProfile", Flags)?.SetValue(st, prof);
                }

                typeof(TrackStream).GetField("useProceduralTrack", Flags)?.SetValue(st, true);

                st.SetOrigin(Vector3.zero, Vector3.forward);

                if (budget > 0f) st.SetTurnBudget(budget);

                st.Init();

                double head = 0.0;

                while (head < distance)
                {
                    head += 100.0;
                    st.UpdateStream(head);
                }

                // 直接读内部状态：累加的采样值会被正负抵消，
                // 看不出预算到底有没有被触发过
                return (st.AccumulatedTurn, st.TurnClampCount, (float)st.HeadDistance);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        static void AuditSeed(int seed, double distance, StringBuilder report,
                              ref int totalTurning, ref int totalLoops)
        {
            var root = new GameObject($"ShapeAudit_{seed}");

            try
            {
                var mainGo = new GameObject("Main");
                mainGo.transform.SetParent(root.transform, false);

                var main = mainGo.AddComponent<TrackStream>();

                typeof(TrackStream).GetField("seed", Flags)?.SetValue(main, seed);

                var stationPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                    "Assets/Prefabs/Station.prefab");

                if (stationPrefab != null)
                    typeof(TrackStream).GetField("stationPrefab", Flags)?.SetValue(main, stationPrefab);

                var profGuids = AssetDatabase.FindAssets("t:TrackProfile");

                if (profGuids.Length > 0)
                {
                    var prof = AssetDatabase.LoadAssetAtPath<TrackProfile>(
                        AssetDatabase.GUIDToAssetPath(profGuids[0]));

                    typeof(TrackStream).GetField("trackProfile", Flags)?.SetValue(main, prof);
                }

                typeof(TrackStream).GetField("useProceduralTrack", Flags)?.SetValue(main, true);

                main.SetOrigin(Vector3.zero, Vector3.forward);
                main.Init();

                var bmGo = new GameObject("Branches");
                bmGo.transform.SetParent(root.transform, false);

                var bm = bmGo.AddComponent<BranchManager>();

                typeof(BranchManager).GetField("mainStream", Flags)?.SetValue(bm, main);
                typeof(BranchManager).GetField("seed", Flags)?.SetValue(bm, seed);
                typeof(BranchManager).GetField("enableBranches", Flags)?.SetValue(bm, true);

                typeof(BranchManager).GetMethod("Start", Flags)?.Invoke(bm, null);

                double head = 0.0;

                while (head < distance)
                {
                    head += 50.0;
                    main.UpdateStream(head);
                    typeof(BranchManager).GetMethod("Update", Flags)?.Invoke(bm, null);
                }

                report.AppendLine();
                report.AppendLine($"--- 种子 {seed} ---");
                report.AppendLine($"  主线里程={main.HeadDistance:F0}m " +
                                  $"分支数={bm.Branches.Count} 道岔数={bm.Junctions.Count}");

                for (int b = 0; b < bm.Branches.Count; b++)
                {
                    var br = bm.Branches[b];

                    if (br == null || br.Stream == null) continue;

                    var st = br.Stream;

                    double len = st.HeadDistance;

                    if (len < SampleStep * 2) continue;

                    float turning = 0f;
                    Vector3 first = Vector3.zero;
                    Vector3 last = Vector3.zero;
                    bool hasFirst = false;

                    Vector3 prevDir = Vector3.zero;
                    bool hasPrev = false;

                    for (float s = 0f; s <= len; s += SampleStep)
                    {
                        if (!st.TrySample(s, out var p, out var f)) continue;

                        if (!hasFirst) { first = p; hasFirst = true; }

                        last = p;

                        f.y = 0f;

                        if (f.sqrMagnitude < 1e-6f) continue;

                        f.Normalize();

                        if (hasPrev)
                            turning += Vector3.SignedAngle(prevDir, f, Vector3.up);

                        prevDir = f;
                        hasPrev = true;
                    }

                    if (!hasFirst) continue;

                    float straight = Vector3.Distance(first, last);
                    float absTurn = Mathf.Abs(turning);
                    float loopRatio = len > 1f ? straight / (float)len : 1f;

                    bool turning180 = absTurn > 180f;
                    bool looped = loopRatio < 0.4f;

                    if (turning180) totalTurning++;
                    if (looped) totalLoops++;

                    string flag = looped ? "  ← 绕圈" : (turning180 ? "  ← 已掉头" : "");

                    report.AppendLine(
                        $"  分支{br.Id} 深度={br.Depth} 侧={(br.Side > 0 ? "右" : "左")} " +
                        $"长={len:F0}m 转角={turning:F0}° 直线={straight:F0}m " +
                        $"绕回比={loopRatio:F2}{flag}");
                }

                // 道岔之间是否挨太近（可能导致分支互相干扰）
                if (bm.Junctions.Count > 1)
                {
                    float minGap = float.MaxValue;

                    var js = bm.Junctions;

                    for (int a = 0; a < js.Count; a++)
                        for (int c = a + 1; c < js.Count; c++)
                        {
                            if (js[a].ParentBranchId != js[c].ParentBranchId) continue;

                            float gap = (float)System.Math.Abs(js[a].S - js[c].S);

                            if (gap < minGap) minGap = gap;
                        }

                    if (minGap < float.MaxValue)
                        report.AppendLine($"  同一轨道的相邻道岔最小间距={minGap:F0}m");
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }
}
#endif
