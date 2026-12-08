#if UNITY_EDITOR
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace BrokenTracks.EditorTools
{
    /// <summary>
    /// 车站 / 道岔区域内的栅栏碰撞体扫描。
    ///
    /// 症状是「栅栏视觉在站内消失了，碰撞体还留着」。
    /// 视觉和碰撞体用的是同一个 stationSpans 判据，但构建时机不同：
    /// 视觉每次区块重建都重读，碰撞体记在 builtChunks 里只建一次。
    /// 这个工具就是把「站内到底还残留多少个碰撞体」量出来。
    /// </summary>
    public static class StationColliderAudit
    {
        const float StepAlongTrack = 0.5f;
        static readonly float[] Heights = { 0.3f, 1.5f, 3.0f };

        static readonly BindingFlags Flags =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        [MenuItem("BrokenTracks/审计：车站内栅栏碰撞体")]
        public static void RunFromMenu() => Run(12345, 3000.0);

        public static int Run(int seed, double distance)
        {
            var root = new GameObject("ColliderAudit");

            int totalFence = 0;

            var report = new StringBuilder();

            report.AppendLine("======== 车站栅栏碰撞体扫描 ========");
            report.AppendLine($"步长={StepAlongTrack}m 采样高度={string.Join("/", Heights)}m");

            try
            {
                var mainGo = new GameObject("Main");
                mainGo.transform.SetParent(root.transform, false);

                var stream = mainGo.AddComponent<TrackStream>();

                typeof(TrackStream).GetField("seed", Flags)?.SetValue(stream, seed);

                // 用资产里的 TrackProfile，和场景一致
                var guids = AssetDatabase.FindAssets("t:TrackProfile");

                if (guids.Length > 0)
                {
                    var path = AssetDatabase.GUIDToAssetPath(guids[0]);
                    var prof = AssetDatabase.LoadAssetAtPath<TrackProfile>(path);

                    typeof(TrackStream).GetField("trackProfile", Flags)?.SetValue(stream, prof);
                }

                // 车站预制体必须给，否则 InstantiateStation 直接返回，
                // stationSpans 永远是空的，整个审计没有对象可扫
                var stationPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                    "Assets/Prefabs/Station.prefab");

                if (stationPrefab == null)
                {
                    Debug.LogError("[STAUDIT] 找不到 Assets/Prefabs/Station.prefab");
                    return 0;
                }

                typeof(TrackStream).GetField("stationPrefab", Flags)
                    ?.SetValue(stream, stationPrefab);

                report.AppendLine($"车站预制体 = {stationPrefab.name}");

                stream.SetOrigin(Vector3.zero, Vector3.forward);
                stream.Init();

                var colGo = new GameObject("Colliders");
                colGo.transform.SetParent(root.transform, false);

                var builder = colGo.AddComponent<TrackColliderBuilder>();

                typeof(TrackColliderBuilder).GetField("stream", Flags)?.SetValue(builder, stream);
                typeof(TrackColliderBuilder).GetField("enableFenceCollider", Flags)?.SetValue(builder, true);
                typeof(TrackColliderBuilder).GetField("enableTrackCollider", Flags)?.SetValue(builder, false);
                typeof(TrackColliderBuilder).GetField("enableGroundCollider", Flags)?.SetValue(builder, false);

                var lateUpdate = typeof(TrackColliderBuilder).GetMethod("LateUpdate", Flags);

                // stationSpans 是动态的：区块回收会把车站跨度也清掉。
                // 所以不能等跑完再扫，必须在「车站还在」的那一帧当场扫。
                var spansField = typeof(TrackStream).GetField("stationSpans", Flags);

                var scannedSpans = new HashSet<(double, double)>();
                var residualFence = new HashSet<Collider>();
                var residualNames = new Dictionary<string, int>();

                double head = 0.0;

                int stationCount = 0;

                while (head < distance)
                {
                    head += 50.0;
                    stream.UpdateStream(head);

                    // 模拟每帧的碰撞体构建
                    lateUpdate?.Invoke(builder, null);

                    var spansNow = spansField?.GetValue(stream) as System.Collections.IList;

                    if (spansNow == null || spansNow.Count == 0) continue;

                    for (int i = 0; i < spansNow.Count; i++)
                    {
                        var sp = spansNow[i];
                        var spType = sp.GetType();

                        double s0 = (double)(spType.GetField("Item1")?.GetValue(sp) ?? 0.0);
                        double s1 = (double)(spType.GetField("Item2")?.GetValue(sp) ?? 0.0);

                        // 同一个车站会被逐帧重复看到，只扫一次
                        if (!scannedSpans.Add((System.Math.Round(s0), System.Math.Round(s1)))) continue;

                        stationCount++;

                        report.AppendLine();
                        report.AppendLine($"  车站 #{stationCount} 弧长 {s0:F0}..{s1:F0}m " +
                                          $"（在里程 {head:F0}m 处扫描）");

                        Physics.SyncTransforms();

                        ScanStation(stream, s0, s1, report, residualFence, residualNames);
                    }
                }

                totalFence = residualFence.Count;

                report.AppendLine();
                report.AppendLine($"最终里程={stream.HeadDistance:F0}m 区块={stream.Chunks.Count} " +
                                  $"扫描过的车站={scannedSpans.Count}");
                report.AppendLine($"站内残留栅栏碰撞体（去重后总个数）= {totalFence}");

                if (residualFence.Count > 0)
                {
                    int shown = 0;

                    foreach (var c in residualFence)
                    {
                        if (shown++ >= 12) { report.AppendLine("  …"); break; }

                        var box = c as BoxCollider;

                        report.AppendLine($"  {c.gameObject.name} " +
                                          $"层={LayerMask.LayerToName(c.gameObject.layer)} " +
                                          $"位置={c.transform.position} " +
                                          $"尺寸={(box != null ? box.size.ToString("F2") : "非Box")}");
                    }
                }

                if (residualNames.Count > 0)
                {
                    report.AppendLine("站内其他碰撞体（非栅栏，供对照）：");

                    foreach (var kv in residualNames)
                        report.AppendLine($"  {kv.Key} × {kv.Value}");
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
            }

            Debug.Log(report.ToString());

            return totalFence;
        }

        /// <summary>
        /// 沿车站走廊统计栅栏碰撞体。
        ///
        /// 不用 Physics.OverlapSphere：失效重建期间会留下同帧销毁的对象，
        /// 物理查询把它们回传回来会触发 MissingReferenceException。
        /// 直接遍历场景里的 Colliders 层级，按世界坐标判距离，更稳也更准。
        /// </summary>
        static void ScanStation(TrackStream stream, double from, double to, StringBuilder report,
                                HashSet<Collider> fenceBoxes, Dictionary<string, int> others)
        {
            // 场景里所有还活着的碰撞体
            var all = Object.FindObjectsByType<Collider>(FindObjectsSortMode.None);

            for (double s = from; s <= to; s += StepAlongTrack)
            {
                if (!stream.TrySample(s, out var center, out _)) continue;

                for (int h = 0; h < Heights.Length; h++)
                {
                    Vector3 probe = center + Vector3.up * Heights[h];

                    for (int i = 0; i < all.Length; i++)
                    {
                        var c = all[i];

                        if (!c) continue;

                        // 粗略的球形判定，和 OverlapSphere 半径一致
                        if ((c.bounds.center - probe).sqrMagnitude
                            > (c.bounds.extents.magnitude + 3f) * (c.bounds.extents.magnitude + 3f))
                            continue;

                        string n = c.gameObject.name;

                        if (n.StartsWith("Fence_"))
                        {
                            fenceBoxes.Add(c);
                            continue;
                        }

                        others.TryGetValue(n, out int cnt);
                        others[n] = cnt + 1;
                    }
                }
            }
        }
    }
}
#endif
