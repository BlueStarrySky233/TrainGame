using System.Collections.Generic;
using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 一条分支。它是主线的完整副本：自己的样条、查找表、区块和车站。
    /// 局部弧长坐标从道岔点开始重新计数。主线是 Id = 0。
    /// </summary>
    public class TrackBranch
    {
        public int Id;
        public int ParentId;
        public double JunctionArc;
        public int Side;                // -1 左，+1 右
        public TrackStream Stream;

        public bool Chosen;             // 玩家选了这条分支
        public bool Dead;               // 没被选中，已经作废
        public bool Passed;             // 列车已经开过去了，不再需要
        public bool Released;           // 已经释放，不要在列表里再用
        public int Depth;

        /// <summary>这条分支上下一个道岔的弧长。由分支自己的种子决定。</summary>
        public double NextJunctionArc;

        public double Length => Stream != null ? Stream.HeadDistance : 0.0;
    }

    /// <summary>一个道岔点。父分支上的一条分支出口。</summary>
    public class Junction
    {
        public int Id;
        public int ParentBranchId;
        public double S;                // 父分支上的弧长
        public int ChildBranchId;
        public int Side;                // 最终侧向。-1 左，+1 右
    }

    /// <summary>
    /// 分支管理器。负责按需创建分支、驱动它们的流式更新、以及释放没用的。
    ///
    /// 分支不是「另一种轨道」：它就是同一个 TrackStream 类的另一个实例，
    /// 用 SetOrigin 从道岔点和父分支的切线起步。所以轨道视觉、栅栏、车站、
    /// 环境在分支内部的行为和主线完全一样，不需要各写一套。
    /// </summary>
    public class BranchManager : MonoBehaviour
    {
        [Header("引用")]
        [SerializeField] TrackStream mainStream;

        [Header("道岔")]
        [Tooltip("总开关。关掉时行为和加分支之前完全一致")]
        [SerializeField] bool enableBranches = false;

        [Tooltip("离机车多远以内可以开始按住选路")]
        [SerializeField] float switchSelectDistance = 200f;

        [Tooltip("同一分支上两个道岔之间的最小间隔")]
        [SerializeField] float junctionMinSpacing = 300f;

        [SerializeField] float junctionMaxSpacing = 900f;

        [Header("生命周期")]
        [Tooltip("Dead/Passed 的分支离列车超过这个距离（世界空间）就释放")]
        [SerializeField] float releaseDistance = 500f;

        [Tooltip("安全清扫阈值。超过这个距离且不在活动路线上的东西一律释放，并记一条警告")]
        [SerializeField] float hardReleaseDistance = 1000f;

        [Tooltip("安全清扫的间隔（秒）。0 = 关掉")]
        [SerializeField] float sweepInterval = 1f;

        [Range(0f, 1f)]
        [SerializeField] float junctionProbability = 0.5f;

        [Tooltip("道岔偏出角（度）。太小会让分支前几十米被主线条带整块盖住；" +
                 "太大会让换轨瞬间的位置误差变大")]
        [SerializeField] float turnoutAngle = 20f;

        [Tooltip("道岔段长度（米）。必须远大于单段轨道长度，否则第一段就吃掉大半偏转角")]
        [SerializeField] float turnoutLength = 100f;

        [Tooltip("道岔之后再持续向外偏出多远（米）")]
        [SerializeField] float outwardHoldDistance = 200f;

        [Tooltip("分支和任何其它活动轨道的横向净距")]
        [SerializeField] float minBranchClearance = 40f;

        [Tooltip("判断主线弯道方向时，从道岔点往前看多远。用割线反映整体趋势")]
        [SerializeField] float curveLookahead = 120f;

        [Tooltip("割线偏角超过这个值才认为主线在弯")]
        [SerializeField] float curveDetectThreshold = 1.5f;

        [Tooltip("同时存在（仍可选中）的分支上限")]
        [SerializeField] int maxActiveBranches = 4;

        [Tooltip("嵌套层数上限。主线是 0，主线直接分出的分支是 1")]
        [SerializeField] int maxJunctionDepth = 2;

        /// <summary>
        /// 一条分支允许累积的最大转角（度）。超过就不再往同侧弯，
        /// 只允许走直线或回拐——避免分支最终掉头绕回来横穿主线。
        /// 必须小于 180。
        /// </summary>
        [SerializeField] float branchMaxAccumulatedTurn = 120f;

        [Tooltip("分支是否也铺双轨。默认关闭")]
        [SerializeField] bool branchDoubleTrack = false;

        [Tooltip("道岔和车站之间的最小净距")]
        [SerializeField] float junctionStationMargin = 60f;

        [Header("调试")]
        [Tooltip("在机车前方强制生成一个道岔，用来单独验证")]
        [SerializeField] bool debugForceJunction;

        [SerializeField] float debugJunctionAhead = 150f;

        [Header("其他")]
        [SerializeField] int seed = 12345;

        readonly List<TrackBranch> branches = new List<TrackBranch>();
        readonly List<Junction> junctions = new List<Junction>();

        int nextBranchId = 1;
        int nextJunctionId = 1;
        bool debugSpawned;

        double mainNextJunctionArc;

        int activeBranchId = -1;
        double activeBranchArc;

        // 分支在非活跃状态下用来推进 UpdateStream 的 focus。
        // 必须等于 TrackStream 的 behindDistance（500），
        // 这样 ReclaimBehind(focus - 500) = ReclaimBehind(0)，不会回收道岔点
        const double behindDistanceReserve = 500.0;

        float sweepTimer;

        int diagFocus;
        int diagJunction;

        public bool Enabled => enableBranches;
        public TrackStream MainStream => mainStream;
        public IReadOnlyList<TrackBranch> Branches => branches;
        public IReadOnlyList<Junction> Junctions => junctions;
        public float SwitchSelectDistance => switchSelectDistance;
        public int ActiveBranchId => activeBranchId;

        /// <summary>
        /// 道岔排除半径。道岔周围这一圈里两条轨道是并在一起岔开的，
        /// 中间那块楔形区域离两边都远，任何「离轨道多远」的判据都拦不住，
        /// 所以需要单独一个圆形的禁区。
        /// </summary>
        public float TurnoutClearRadius => turnoutLength + junctionPropMargin;

        [Tooltip("道岔排除区在 turnoutLength 之外额外多留的半径（米）。" +
                 "要盖住两条轨道勾出来的楔形区")]
        [SerializeField] float junctionPropMargin = 60f;

        /// <summary>
        /// 某个世界位置是否落在任何道岔的排除区内。
        /// 纯几何判断，不依赖 TryGetTrackArc。
        /// </summary>
        public bool IsInAnyTurnoutZone(Vector3 world, out Vector3 junctionPos, out float radius)
        {
            junctionPos = Vector3.zero;
            radius = TurnoutClearRadius;

            float r2 = radius * radius;

            for (int i = 0; i < junctions.Count; i++)
            {
                var j = junctions[i];
                if (j == null) continue;

                var parent = GetStream(j.ParentBranchId);
                if (parent == null) continue;

                if (!parent.TrySample(j.S, out var jp, out _)) continue;

                // 只比较水平距离：竖直方向差几米不该影响判定
                float dx = world.x - jp.x;
                float dz = world.z - jp.z;

                if (dx * dx + dz * dz > r2) continue;

                junctionPos = jp;
                return true;
            }

            return false;
        }

        /// <summary>只统计还能被选中的分支。曾经创建过的不算。</summary>
        public int ActiveBranchCount
        {
            get
            {
                int n = 0;

                for (int i = 0; i < branches.Count; i++)
                {
                    var b = branches[i];
                    if (b == null || b.Released || b.Dead || b.Passed) continue;
                    n++;
                }

                return n;
            }
        }

        /// <summary>
        /// 把 Inspector 里的旧配置强制刷成当前代码的默认值。
        /// [SerializeField] 的值序列化在场景里，改代码默认值不会生效，
        /// 组件右键 Reset 才能恢复。
        /// </summary>
        void Reset()
        {
            mainStream = FindFirstObjectByType<TrackStream>(FindObjectsInactive.Include);

            enableBranches = false;
            switchSelectDistance = 200f;
            junctionMinSpacing = 300f;
            junctionMaxSpacing = 900f;
            releaseDistance = 500f;
            hardReleaseDistance = 1000f;
            sweepInterval = 1f;
            junctionProbability = 0.5f;
            turnoutAngle = 20f;
            turnoutLength = 100f;
            outwardHoldDistance = 200f;
            minBranchClearance = 40f;
            curveLookahead = 120f;
            curveDetectThreshold = 1.5f;
            maxActiveBranches = 4;
            maxJunctionDepth = 2;
            branchDoubleTrack = false;
            junctionStationMargin = 60f;
            debugForceJunction = false;
            debugJunctionAhead = 150f;
            seed = 12345;
        }

        void Start()
        {
            // 多人：主机下发的世界种子优先，保证每台机器生成同一套道岔。
            // 必须在任何 NextJunctionGap / JunctionHash 之前覆盖
            int worldSeed = BrokenTracks.Net.LobbyState.WorldSeed;

            if (worldSeed != 0)
            {
                if (worldSeed != seed)
                {
                    Debug.Log($"[BranchManager] 使用主机下发的世界种子 {worldSeed}（原 {seed}）");
                    seed = worldSeed;
                }
            }
            else if (seed == 0)
            {
                // 场景里没配种子也不用 0：和 TrackStream 用同一个固定回退值，
                // 保持两边一致，也让行为可复现
                const int FallbackSeed = 12345;

                Debug.Log($"[BranchManager] 没有下发种子也没有配置种子，用固定值 {FallbackSeed}");

                seed = FallbackSeed;
            }

            if (mainStream == null)
                mainStream = FindFirstObjectByType<TrackStream>(FindObjectsInactive.Include);

            if (mainStream == null)
            {
                Debug.LogWarning("[BranchManager] 场景里找不到 TrackStream，分支系统停用");
                enabled = false;
                return;
            }

            if (!enableBranches)
            {
                Debug.Log("[BranchManager] 分支未启用（enableBranches = false），行为与主线版本一致");
                return;
            }

            Debug.Log($"[BranchManager] 已启用：偏出角={turnoutAngle:F1}° " +
                      $"道岔长={turnoutLength:F0}m 净距={minBranchClearance:F0}m " +
                      $"分支上限={maxActiveBranches} 嵌套上限={maxJunctionDepth} " +
                      $"道岔间隔={junctionMinSpacing:F0}~{junctionMaxSpacing:F0}m " +
                      $"概率={junctionProbability:F2} 释放距离={releaseDistance:F0}m");

            // 调试模式不启用程序化道岔，否则两个来源会叠在一起
            if (!debugForceJunction)
            {
                mainNextJunctionArc = NextJunctionGap(0, 0);

                Debug.Log($"[BranchManager] 主线第一个道岔在 {mainNextJunctionArc:F0}m 处" +
                          $"（间隔设定 {junctionMinSpacing:F0}~{junctionMaxSpacing:F0}m）");
            }
        }

        void Update()
        {
            if (!enableBranches) return;

            if (debugForceJunction && !debugSpawned && mainStream != null)
            {
                double arc = mainStream.HeadDistance - debugJunctionAhead;

                if (arc > 50.0)
                {
                    var b = SpawnBranch(0, arc, 1);

                    if (b != null)
                    {
                        debugSpawned = true;
                        Debug.Log($"[BranchManager] 调试道岔已生成：分支 {b.Id}");
                    }
                }
            }

            // 分支也要无限生成。列车所在的那条跟随列车推进，
            // Dead/Passed 的也要推进，否则 ReclaimBehind 永远不跑
            for (int i = 0; i < branches.Count; i++)
            {
                var b = branches[i];
                if (b?.Stream == null || b.Released) continue;

                double focus;

                if (b.Id == activeBranchId) focus = activeBranchArc;
                else if (b.Dead || b.Passed) focus = activeBranchArc;
                else focus = behindDistanceReserve;

                b.Stream.UpdateStream(focus);
            }

            UpdateLifecycle();

            TrySpawnJunctions();
        }

        /// <summary>
        /// 释放已经没用的分支。
        ///
        /// 判据用**世界**距离而不是路线里程：没被选中的分支不在列车的路线上，
        /// 拿里程去比较永远不成立。
        /// </summary>
        void UpdateLifecycle()
        {
            if (mainStream == null) return;

            Vector3 trainPos = ResolveTrainPosition();

            sweepTimer += Time.deltaTime;

            bool doSweep = sweepInterval > 0f && sweepTimer >= sweepInterval;

            if (doSweep) sweepTimer = 0f;

            for (int i = branches.Count - 1; i >= 0; i--)
            {
                var b = branches[i];
                if (b == null || b.Released) continue;

                bool expendable = b.Dead || b.Passed;
                if (!expendable) continue;

                Vector3 pos = b.Stream != null
                    ? b.Stream.transform.position
                    : transform.position;

                float dist = Vector3.Distance(pos, trainPos);

                bool due = dist > releaseDistance;
                bool force = doSweep && dist > hardReleaseDistance;

                if (!due && !force) continue;

                if (force)
                {
                    Debug.LogWarning($"[BranchManager] 安全清扫释放分支 {b.Id}：" +
                                     $"距离 {dist:F0}m 超过硬阈值 {hardReleaseDistance:F0}m，" +
                                     $"Dead={b.Dead} Passed={b.Passed}。正常规则没有触发它");
                }

                ReleaseBranch(b, i);
            }
        }

        /// <summary>
        /// 释放一条分支的全部东西：区块、车站、散布物、栅栏、水、以及它的道岔条目。
        /// 每一步单独兜住异常，一个失败不影响其余。
        /// </summary>
        void ReleaseBranch(TrackBranch b, int index)
        {
            if (b == null) return;

            b.Released = true;

            try
            {
                for (int j = junctions.Count - 1; j >= 0; j--)
                {
                    var jc = junctions[j];
                    if (jc == null) continue;

                    if (jc.ChildBranchId == b.Id || jc.ParentBranchId == b.Id)
                        junctions.RemoveAt(j);
                }
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[BranchManager] 释放分支 {b.Id} 移除道岔失败：{e}");
            }

            try
            {
                if (b.Stream != null)
                    Destroy(b.Stream.gameObject);
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[BranchManager] 释放分支 {b.Id} 销毁流失败：{e}");
            }

            try
            {
                if (index >= 0 && index < branches.Count) branches.RemoveAt(index);
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[BranchManager] 释放分支 {b.Id} 移出列表失败：{e}");
            }

            if (b.Id == activeBranchId)
            {
                activeBranchId = -1;
                activeBranchArc = 0.0;
            }

            Debug.Log($"[BranchManager] 已释放分支 {b.Id}（剩余 {branches.Count} 条）");
        }

        /// <summary>列车大致在哪。主线在跑时用主线焦点，在分支上时用分支焦点。</summary>
        Vector3 ResolveTrainPosition()
        {
            if (mainStream == null) return transform.position;

            if (activeBranchId == 0 &&
                mainStream.TrySample(activeBranchArc, out var p, out _))
            {
                return p;
            }

            for (int i = 0; i < branches.Count; i++)
            {
                var b = branches[i];
                if (b == null || b.Released) continue;
                if (b.Id != activeBranchId) continue;
                if (b.Stream == null) break;

                if (b.Stream.TrySample(activeBranchArc, out var bp, out _)) return bp;
            }

            return mainStream.transform.position;
        }

        /// <summary>
        /// 分支上也要能继续分叉。
        /// 用 (总种子, 分支 id, 道岔序号) 派生确定性随机，不依赖生成顺序。
        /// </summary>
        void TrySpawnJunctions()
        {
            TrySpawnOnMain();

            for (int i = 0; i < branches.Count; i++)
            {
                var b = branches[i];
                if (b?.Stream == null || b.Released) continue;
                if (b.Dead || b.Passed) continue;

                if (b.Depth >= maxJunctionDepth) continue;

                if (ActiveBranchCount >= maxActiveBranches)
                {
                    if (diagJunction < 10)
                    {
                        diagJunction++;
                        Debug.Log($"[BranchDiag] 活动分支 {ActiveBranchCount} 已达上限 " +
                                  $"{maxActiveBranches}，跳过分支 {b.Id} 的道岔");
                    }
                    continue;
                }

                if (b.NextJunctionArc <= 0.0)
                {
                    b.NextJunctionArc = NextJunctionGap(b.Id, 0);
                    continue;
                }

                // 道岔位置必须在已经铺出来的范围内，否则 TrySample 取不到点
                if (b.Stream.HeadDistance < b.NextJunctionArc) continue;

                double junctionS = b.NextJunctionArc;

                uint h = JunctionHash(seed, b.Id, (int)System.Math.Round(junctionS));
                float roll = (h & 0xFFFFFF) / (float)0xFFFFFF;

                if (roll < junctionProbability)
                {
                    int side = ((h >> 24) & 1) == 0 ? -1 : 1;

                    SpawnBranch(b.Id, junctionS, side);
                }

                b.NextJunctionArc = junctionS +
                    NextJunctionGap(b.Id, (int)System.Math.Round(junctionS));
            }
        }

        /// <summary>
        /// 主线自己的道岔。主线不是 TrackBranch，不进 branches 列表，
        /// 所以需要单独一条推进路径。
        /// </summary>
        void TrySpawnOnMain()
        {
            if (mainStream == null) return;

            if (ActiveBranchCount >= maxActiveBranches) return;

            if (mainNextJunctionArc <= 0.0) return;

            // 道岔位置必须在已经铺出来的范围内。
            // 不能用「提前量」放宽：TrySample 要的是真实存在的点
            if (mainStream.HeadDistance < mainNextJunctionArc)
            {
                if (diagJunction < 12)
                {
                    diagJunction++;

                    Debug.Log($"[BranchDiag] 主线等待：已铺={mainStream.HeadDistance:F0}m " +
                              $"< 目标道岔 {mainNextJunctionArc:F0}m");
                }

                return;
            }

            double junctionS = mainNextJunctionArc;

            uint h = JunctionHash(seed, 0, (int)System.Math.Round(junctionS));
            float roll = (h & 0xFFFFFF) / (float)0xFFFFFF;

            if (roll < junctionProbability)
            {
                int side = ((h >> 24) & 1) == 0 ? -1 : 1;

                SpawnBranch(0, junctionS, side);
            }
            else if (diagJunction < 12)
            {
                diagJunction++;
                Debug.Log($"[BranchDiag] 主线弧长 {junctionS:F0}m 处掷骰子未中（{roll:F2}），" +
                          "这个道岔被跳过");
            }

            mainNextJunctionArc = junctionS +
                NextJunctionGap(0, (int)System.Math.Round(junctionS));
        }

        /// <summary>创建一条分支。返回 null 表示这次没有创建（并且会记录原因）。</summary>
        public TrackBranch SpawnBranch(int parentId, double arc, int side)
        {
            if (!enableBranches) return null;

            if (ActiveBranchCount >= maxActiveBranches)
            {
                Debug.Log($"[BranchManager] 活动分支已达上限 {maxActiveBranches}，跳过道岔" +
                          $"（父 {parentId} 弧长 {arc:F0}m）");
                return null;
            }

            var parent = GetStream(parentId);

            if (parent == null)
            {
                Debug.LogWarning($"[BranchManager] 找不到父分支 {parentId}，道岔取消");
                return null;
            }

            if (DepthOf(parentId) >= maxJunctionDepth)
            {
                Debug.Log($"[BranchManager] 父分支 {parentId} 深度 {DepthOf(parentId)} " +
                          $"已达上限 {maxJunctionDepth}，道岔取消");
                return null;
            }

            if (!parent.TrySample(arc, out var pos, out var fwd))
            {
                Debug.LogWarning($"[BranchManager] 父分支 {parentId} 在弧长 {arc:F0}m 处采不到点" +
                                 $"（已铺到 {parent.HeadDistance:F0}m），道岔取消");
                return null;
            }

            Vector3 flatFwd = fwd;
            flatFwd.y = 0f;

            if (flatFwd.sqrMagnitude < 1e-4f) flatFwd = Vector3.forward;
            flatFwd.Normalize();

            // 分支要往主线弯道的「外侧」偏。
            //
            // 判据用割线而不是切线：从道岔点连到前方 curveLookahead 处的点，
            // 这条弦反映整段路的走向，不会被单个区块的局部折角带偏。
            if (parent.TrySample(arc + curveLookahead, out var chordEnd, out _))
            {
                Vector3 chord = chordEnd - pos;
                chord.y = 0f;

                if (chord.sqrMagnitude > 0.01f)
                {
                    chord.Normalize();

                    float bend = Vector3.SignedAngle(flatFwd, chord, Vector3.up);

                    if (Mathf.Abs(bend) > curveDetectThreshold)
                    {
                        // SignedAngle 正值是逆时针（俯视）= 左弯。
                        // 主线左弯时分支必须走右，即 outward = +1
                        int outward = bend > 0f ? 1 : -1;

                        if (outward != side)
                        {
                            Debug.Log($"[BranchManager] 主线在此处{(bend > 0f ? "左" : "右")}弯 " +
                                      $"{bend:F1}°（割线 {curveLookahead:F0}m），" +
                                      $"分支改走{(outward > 0 ? "右" : "左")}侧，避免钻进弯道内侧");

                            side = outward;
                        }
                    }
                }
            }

            int id = nextBranchId++;

            var go = new GameObject($"Branch_{id}");
            go.transform.SetParent(transform, false);

            var stream = go.AddComponent<TrackStream>();

            // 每条分支的随机种子来自 (总种子, 父分支, 新分支, 侧)，
            // 和生成顺序无关，重载后结果一致
            stream.CopyConfigFrom(mainStream, BranchSeed(seed, parentId, id, side), branchDoubleTrack);

            // 分支的高度由道岔点决定，不能像主线那样重算
            stream.PreserveOriginHeight();

            // Unity 绕 Y 轴的正角度是顺时针（俯视）= 向右。
            // Quaternion.Euler(0,+90,0) * forward == Vector3.right，
            // Cross(up, forward) == +X == 右，两边一致。
            stream.ConfigureTurnout(
                side > 0 ? turnoutAngle : -turnoutAngle,
                turnoutLength,
                outwardHoldDistance);

            stream.SetOrigin(pos, flatFwd);
            stream.Init();

            // 转角预算：分支必须在几何上不可能掉头。
            //
            // 分支的曲率是随机游走，累积转角没有天然上限，一直朝同侧弯下去
            // 早晚会绕回来，横穿主线或兄弟分支。给一个总预算之后，
            // 超出就只允许往回拐或走直线。
            //
            // 120° 而不是 180°：掉头需要 180°，但接近 180° 时分支已经
            // 明显在往回走了，终点朝向只剩很小的正向分量。120° 留出余量，
            // 保证分支终点相对起点始终朝前。
            stream.SetTurnBudget(branchMaxAccumulatedTurn);

            var branch = new TrackBranch
            {
                Id = id,
                ParentId = parentId,
                JunctionArc = arc,
                Side = side,
                Stream = stream,
                Depth = DepthOf(parentId) + 1,
            };

            branches.Add(branch);

            // 父轨道在道岔两侧也要断护栏，否则两边护栏在岔口交错。
            // 主线的 chunk 早就铺完了，所以必须立刻重建那一段的视觉
            double fenceFrom = arc - turnoutLength;
            double fenceTo = arc + turnoutLength * 1.6;

            parent.SuppressFenceRange(fenceFrom, fenceTo);
            parent.RebuildVisualInRange(fenceFrom, fenceTo);

            // 道岔两侧还要留出车站净距
            parent.SuppressStationRange(arc - junctionStationMargin,
                                        arc + junctionStationMargin);

            junctions.Add(new Junction
            {
                Id = nextJunctionId++,
                ParentBranchId = parentId,
                S = arc,
                ChildBranchId = id,
                Side = side,
            });

            Debug.Log($"[BranchManager] 分支 {id} 已创建：父分支 {parentId} " +
                      $"弧长={arc:F0}m 侧={(side > 0 ? "右" : "左")} 深度={branch.Depth}");

            LogBranchGeometry(id, side, pos, flatFwd, stream, arc);

            return branch;
        }

        /// <summary>
        /// 实测侧向。不用 signedTurn 的符号——它和生成侧共享同一套角度约定，
        /// 符号错了会两边一起错。改用几何点积：分支上某处相对道岔点，
        /// 在主线右方向上的投影。这是纯位置量，和旋转约定无关。
        /// </summary>
        void LogBranchGeometry(int id, int side, Vector3 pos, Vector3 flatFwd,
                               TrackStream stream, double junctionArc)
        {
            float probeArc = Mathf.Min(60f, Mathf.Max(10f, (float)stream.HeadDistance * 0.8f));

            if (!stream.TrySample(probeArc, out var endPos, out _))
            {
                Debug.LogWarning($"[BranchDiag] 分支 {id} 无法采样 s={probeArc:F0}m");
                return;
            }

            Vector3 rightOfMain = Vector3.Cross(Vector3.up, flatFwd).normalized;
            float lateralDot = Vector3.Dot(endPos - pos, rightOfMain);

            int measuredSide = lateralDot > 0f ? 1 : -1;
            string verdict = measuredSide == side ? "一致" : "反了";

            Debug.Log($"[BranchDiag] 分支 {id} 实测侧向：s={probeArc:F0}m 处相对道岔点" +
                      $"在主线{(measuredSide > 0 ? "右" : "左")}侧 " +
                      $"（横向点积={lateralDot:F1}m），" +
                      $"期望={(side > 0 ? "右" : "左")}，{verdict}");
        }

        /// <summary>
        /// 下一个道岔离当前道岔多远。用 (种子, 分支, 序号) 派生，
        /// 不依赖生成顺序。
        /// </summary>
        double NextJunctionGap(int branchId, int index)
        {
            uint h = JunctionHash(seed, branchId + 7, index);

            float t = (h & 0xFFFF) / (float)0xFFFF;

            return Mathf.Lerp(junctionMinSpacing,
                              Mathf.Max(junctionMinSpacing, junctionMaxSpacing), t);
        }

        static uint JunctionHash(int globalSeed, int branchId, int index)
        {
            unchecked
            {
                uint h = (uint)globalSeed * 0x9E3779B1u;
                h ^= (uint)branchId * 0x85EBCA6Bu;
                h ^= (uint)index * 0xC2B2AE35u;

                h ^= h >> 15;
                h *= 0x2545F491u;
                h ^= h >> 13;

                return h;
            }
        }

        static int BranchSeed(int globalSeed, int parentId, int branchId, int side)
        {
            unchecked
            {
                uint h = (uint)globalSeed * 0x9E3779B1u;
                h ^= (uint)parentId * 0x85EBCA6Bu;
                h ^= (uint)branchId * 0xC2B2AE35u;
                h ^= (uint)(side > 0 ? 0x27D4EB2Fu : 0x165667B1u);

                h ^= h >> 15;
                h *= 0x2545F491u;
                h ^= h >> 13;

                return (int)(h & 0x7FFFFFFF);
            }
        }

        public void SetActiveFocus(int branchId, double arc)
        {
            activeBranchId = branchId;
            activeBranchArc = arc;
        }

        public TrackBranch FindBranch(int id)
        {
            for (int i = 0; i < branches.Count; i++)
            {
                var b = branches[i];
                if (b != null && b.Id == id && !b.Released) return b;
            }

            return null;
        }

        public TrackStream GetStream(int branchId)
        {
            if (branchId == 0) return mainStream;

            var b = FindBranch(branchId);

            return b != null ? b.Stream : null;
        }

        public int DepthOf(int branchId)
        {
            if (branchId == 0) return 0;

            var b = FindBranch(branchId);

            return b != null ? b.Depth : 0;
        }

        static string Fmt(Vector3 v) => $"({v.x:F2}, {v.y:F2}, {v.z:F2})";

        void OnDrawGizmosSelected()
        {
            if (mainStream == null) return;

            DrawStreamPath(mainStream, Color.white);

            for (int i = 0; i < branches.Count; i++)
            {
                var b = branches[i];
                if (b?.Stream == null || b.Released) continue;

                Color c = b.Dead || b.Passed ? Color.gray : Color.green;

                DrawStreamPath(b.Stream, c);

                Gizmos.color = Color.yellow;
                Gizmos.DrawSphere(b.Stream.transform.position, 3f);
            }
        }

        static void DrawStreamPath(TrackStream s, Color c)
        {
            Gizmos.color = c;

            var chunks = s.Chunks;
            if (chunks == null) return;

            const int Steps = 4;

            for (int i = 0; i < chunks.Count; i++)
            {
                var ch = chunks[i];
                if (ch == null) continue;

                Vector3 prev = default;
                bool has = false;

                for (int k = 0; k <= Steps; k++)
                {
                    ch.SampleWorld(ch.Length * k / Steps, out var p, out _);
                    p.y += 0.5f;

                    if (has) Gizmos.DrawLine(prev, p);

                    prev = p;
                    has = true;
                }
            }
        }
    }
}
