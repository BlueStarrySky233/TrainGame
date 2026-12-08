using UnityEngine;

namespace BrokenTracks.Net
{
    /// <summary>
    /// 世界哈希。每台机器按同样的规则算一个值，主机比较，不同就说明失步了。
    ///
    /// 覆盖的东西必须满足一个条件：**在同一个里程上，两台机器应该有完全相同的结果**。
    /// 所以只取「已经生成出来」的部分，不取未来的部分——否则一边铺得快一边铺得慢，
    /// 哈希天然不同，报出来的全是假警报。
    ///
    /// 具体包括：
    ///   - 主线种子
    ///   - 前 N 个区块的起止位置和朝向（位置量化到厘米）
    ///   - 已生成车站的名字和里程
    ///   - 每个道岔：父分支、弧长、侧向、子分支
    ///
    /// 不包含：玩家位置、相机、天气、雨雪粒子——那些是表现，不影响世界几何。
    /// </summary>
    public static class WorldHash
    {
        const uint FnvOffset = 2166136261u;
        const uint FnvPrime = 16777619u;

        /// <summary>
        /// 算一个哈希，只统计里程小于 upToDistance 的部分。
        ///
        /// 必须限定范围：两台机器的生成进度不同（客户端永远落后一点），
        /// 不限定的话「铺到多远」本身就会让哈希不同，报出来的全是假警报。
        /// 只算一个双方都已经走过的共同区间，才比得出真正的失步。
        ///
        /// upToDistance 传 double.MaxValue 表示不限制。
        /// </summary>
        public static uint Compute(BrokenTracks.TrackStream main,
                                   BrokenTracks.BranchManager branches,
                                   int chunkWindow,
                                   double upToDistance = double.MaxValue)
        {
            unchecked
            {
                uint h = FnvOffset;

                if (main != null)
                {
                    h = Mix(h, main.Seed);

                    var chunks = main.Chunks;
                    if (chunks != null)
                    {
                        // 只取起点在范围内的区块。窗口从最早的开始数——
                        // 最早的那几个在任何机器上都一定存在且不会再变
                        int counted = 0;

                        for (int i = 0; i < chunks.Count && counted < chunkWindow; i++)
                        {
                            var c = chunks[i];

                            if (c == null) { h = Mix(h, -1); counted++; continue; }

                            if (c.StartDistance >= upToDistance) continue;

                            c.SampleWorld(0f, out var p0, out var f0);
                            c.SampleWorld(c.Length, out var p1, out _);

                            h = Mix(h, p0);
                            h = Mix(h, p1);
                            h = Mix(h, f0);
                            h = Mix(h, c.Length);

                            counted++;
                        }

                        h = Mix(h, counted);
                    }

                    var stations = main.Stations;
                    if (stations != null)
                    {
                        for (int i = 0; i < stations.Count; i++)
                        {
                            var s = stations[i];

                            if (s.distance >= upToDistance) continue;

                            h = Mix(h, HashString(s.name));
                            h = Mix(h, s.distance);
                        }
                    }
                }

                if (branches != null)
                {
                    var js = branches.Junctions;

                    if (js != null)
                    {
                        for (int i = 0; i < js.Count; i++)
                        {
                            var j = js[i];
                            if (j == null) continue;

                            // 道岔的弧长是在父分支上的局部弧长，
                            // 没法直接和路线里程比，所以只要存在就算进去
                            h = Mix(h, j.ParentBranchId);
                            h = Mix(h, j.S);
                            h = Mix(h, j.Side);
                            h = Mix(h, j.ChildBranchId);
                        }
                    }
                }

                return h;
            }
        }

        /// <summary>
        /// 只比「前 chunkWindow 个区块 + 这条里程之前的车站」的轻量版本。
        /// 用于里程碑比对：双方都走到 M 之后各算一次，结果必须相同。
        /// </summary>
        public static uint ComputeAt(BrokenTracks.TrackStream main,
                                     BrokenTracks.BranchManager branches,
                                     int chunkWindow,
                                     double atDistance)
        {
            return Compute(main, branches, chunkWindow, atDistance);
        }

        static uint Mix(uint h, int v)
        {
            unchecked
            {
                h ^= (uint)v;
                h *= FnvPrime;
                return h;
            }
        }

        static uint Mix(uint h, double v) => Mix(h, (float)v);

        /// <summary>浮点先量化到厘米，避免两台机器末位差异导致假警报。</summary>
        static uint Mix(uint h, float v) => Mix(h, Mathf.RoundToInt(v * 100f));

        static uint Mix(uint h, Vector3 v)
        {
            h = Mix(h, v.x);
            h = Mix(h, v.y);
            h = Mix(h, v.z);

            return h;
        }

        static uint Mix(uint h, string s) => Mix(h, HashString(s));

        /// <summary>
        /// 字符串哈希。不用 string.GetHashCode——它在不同 .NET 版本、
        /// 不同进程里可能加盐，导致两台机器算出不同的值。
        /// </summary>
        static int HashString(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;

            unchecked
            {
                uint h = FnvOffset;

                for (int i = 0; i < s.Length; i++)
                {
                    h ^= s[i];
                    h *= FnvPrime;
                }

                return (int)(h & 0x7FFFFFFF);
            }
        }

        /// <summary>给人看的十六进制形式。</summary>
        public static string ToHex(uint h) => h.ToString("X8");
    }
}
