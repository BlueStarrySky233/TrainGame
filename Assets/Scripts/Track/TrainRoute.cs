using System.Collections.Generic;

namespace BrokenTracks
{
    /// <summary>
    /// 列车走过的路线。
    ///
    /// Distance 仍然是唯一的位置标量，由 Route 把它映射成 (分支, 该分支上的弧长)。
    /// 只在末尾追加，从不修改历史段——所以车列跨骑道岔时，
    /// 每节车厢各自查到自己的段，不需要任何"转辙器状态"。
    /// </summary>
    public class TrainRoute
    {
        struct Segment
        {
            public int BranchId;
            public double EntryDistance;   // 进入这一段的路线里程
            public double EntryArc;        // 进入时分支上的弧长
        }

        readonly List<Segment> segments = new List<Segment>();

        public int Count => segments.Count;

        public void Clear()
        {
            segments.Clear();
        }

        /// <summary>起始段，通常是主线。</summary>
        public void Start(int branchId, double entryArc)
        {
            segments.Clear();
            segments.Add(new Segment
            {
                BranchId = branchId,
                EntryDistance = 0.0,
                EntryArc = entryArc,
            });
        }

        /// <summary>
        /// 追加一段。atDistance 是锁存那一刻列车的路线里程，
        /// branchArc 是分支上对应的弧长（道岔点一般是 0）。
        /// </summary>
        public void Append(int branchId, double atDistance, double branchArc)
        {
            if (segments.Count == 0)
            {
                Start(branchId, branchArc);
                return;
            }

            segments.Add(new Segment
            {
                BranchId = branchId,
                EntryDistance = atDistance,
                EntryArc = branchArc,
            });
        }

        public int LastBranchId =>
            segments.Count > 0 ? segments[segments.Count - 1].BranchId : 0;

        /// <summary>
        /// 把路线里程解析成 (分支, 分支内弧长)。
        /// 找最后一个 EntryDistance 不超过它的段，再做线性偏移。
        /// </summary>
        public bool Resolve(double distance, out int branchId, out double arc)
        {
            branchId = 0;
            arc = 0.0;

            if (segments.Count == 0) return false;

            int idx = 0;

            for (int i = segments.Count - 1; i >= 0; i--)
            {
                if (segments[i].EntryDistance <= distance)
                {
                    idx = i;
                    break;
                }
            }

            var s = segments[idx];

            branchId = s.BranchId;
            arc = s.EntryArc + (distance - s.EntryDistance);

            return true;
        }

        /// <summary>
        /// 这一段还有多长才到下一次分叉。用于判断何时锁存选择。
        /// </summary>
        public bool TryGetNextEntry(double distance, out int branchId, out double arc, out double inDistance)
        {
            branchId = 0;
            arc = 0.0;
            inDistance = double.MaxValue;

            if (segments.Count == 0) return false;

            for (int i = 0; i < segments.Count; i++)
            {
                if (segments[i].EntryDistance > distance)
                {
                    branchId = segments[i].BranchId;
                    arc = segments[i].EntryArc;
                    inDistance = segments[i].EntryDistance - distance;
                    return true;
                }
            }

            return false;
        }
    }
}
