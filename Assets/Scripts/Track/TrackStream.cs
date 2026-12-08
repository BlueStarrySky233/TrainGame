using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Profiling;

namespace BrokenTracks
{
    public enum TrackHeightMode
    {
        Train,          // 跟随火车当前高度
        SceneStation,   // 取场景里那个车站控制点的高度
        Fixed           // 用固定的世界高度
    }

    /// <summary>一个已生成的车站。</summary>
    public class StationInfo
    {
        public string name;
        public double distance;          // 站台中心在全局轨道上的弧长
        public TrackChunk chunk;
        public GameObject instance;
    }

    /// <summary>
    /// 无限轨道流。沿轨距离单向增长时不断在头部追加 chunk，同时回收尾部。
    /// 对外只暴露「按弧长取点」，外部不需要知道 chunk 的划分。
    /// </summary>
    public class TrackStream : MonoBehaviour
    {
        [Header("段生成")]
        [SerializeField] float minSegLength = 28f;
        [SerializeField] float maxSegLength = 55f;
        [Tooltip("单段最大转角（度）。转角/段长决定最小转弯半径，别调太大否则会打结")]
        [SerializeField] float maxTurnDeg = 22f;

        /// <summary>
        /// 累积转角预算（度）。0 表示不限制——主线用 0，行为不变。
        /// 分支设成小于 180 的值就保证它永远不会掉头。
        /// </summary>
        [SerializeField] float maxAccumulatedTurn = 0f;

        /// <summary>已经用掉的转角预算（带符号）。</summary>
        float accumulatedTurn;

        /// <summary>
        /// 设置累积转角上限（度）。小于 180 就保证这条流永远不会掉头。
        /// 主线不调用，保持 0 = 不限制。
        /// </summary>
        public void SetTurnBudget(float maxDegrees)
        {
            maxAccumulatedTurn = Mathf.Clamp(maxDegrees, 0f, 179f);
            accumulatedTurn = 0f;
        }

        /// <summary>已经累积的转角，调试用。</summary>
        public float AccumulatedTurn => accumulatedTurn;

        /// <summary>转角预算裁剪被触发的次数。0 表示从没超预算。</summary>
        public int TurnClampCount => turnClampCount;

        int turnClampCount;
        [SerializeField] float maxRise = 1.6f;
        [Tooltip("高度回归强度，越大越贴地")]
        [SerializeField] float heightSpring = 0.03f;
        [Tooltip("起步阶段强制直行，方便和场景里手摆的直轨对齐")]
        [SerializeField] float straightStartDistance = 140f;

        [Header("轨道高度")]
        [Tooltip("Train：跟随火车位置；SceneStation：取场景里车站控制点的高度；Fixed：用下面的固定值")]
        [SerializeField] TrackHeightMode heightMode = TrackHeightMode.SceneStation;
        [Tooltip("heightMode = Fixed 时生效：轨道面的世界高度")]
        [SerializeField] float fixedHeight = 0f;

        [Header("起点延伸")]
        [Tooltip("起点后方额外生成的距离（米）。列车起步时身后不该是空的，" +
                 "否则站在尾车里回头会穿帮。0 表示不生成")]
        [SerializeField] float startBehindDistance = 400f;

        [Header("流式窗口")]
        [Tooltip("列车前方保持已生成的距离")]
        [SerializeField] float aheadDistance = 400f;
        [Tooltip("列车后方保留的距离，超出即回收。这个值要盖住站在尾车往后看的视线距离，" +
                 "否则轨道会在视野里凭空消失")]
        [SerializeField] float behindDistance = 500f;

        [Header("视觉（可留空，留空则只有逻辑轨道）")]
        [SerializeField] GameObject trackSegmentPrefab;
        [SerializeField] GameObject stationPrefab;
        [Tooltip("轨道段整体上下微调（米）。轨道比火车低就填正数抬高，比火车高就填负数")]
        [SerializeField] float trackSegVerticalOffset = 0f;
        [Tooltip("按模型顶面对齐轨道线。关掉则用 prefab 原点直接落在轨道线上")]
        [SerializeField] bool alignByModelTop = true;

        [Header("程序化轨道")]
        [Tooltip("勾选后用程序化网格替代直件拼接，消除弯道扭结。" +
                 "关掉则沿用旧的 trackSegmentPrefab 放置，方便 A/B 对比")]
        [SerializeField] bool useProceduralTrack = false;
        [Tooltip("程序化轨道的截面与采样设置")]
        [SerializeField] TrackProfile trackProfile;
        [Tooltip("站台沿轨道右方向的偏移。对不齐时调这个")]
        [SerializeField] float stationSideOffset = 0f;
        [SerializeField] bool mirrorStation = false;

        [Header("站点")]
        [SerializeField] float stationIntervalMin = 450f;
        [SerializeField] float stationIntervalMax = 900f;
        [Tooltip("双线站台有左右两条股道（LeftTrackIn/Out 与 RightTrackIn/Out），主线走哪条")]
        [SerializeField] bool useRightTrack = false;

        // 道岔偏转。分支实例用它在起点沿固定方向偏出一段，
        // 之后回落到正常随机游走。主线这两个值保持 0。
        float turnoutAngle;
        float turnoutLength;
        float outwardHoldDistance;

        // 这段弧长内不铺护栏。分支用它把道岔段空出来，
        // 否则护栏会从主线上直接插过去
        float fenceSuppressUntil;

        // 父分支上的道岔禁区（全局弧长区间）。
        // 主线在分出分支的地方也要断护栏，否则两边的护栏会在岔口交错
        readonly List<Vector2> fenceSuppressRanges = new List<Vector2>();

        // 道岔附近的禁站区。站台会和分叉的轨道撞上
        readonly List<Vector2> stationSuppressRanges = new List<Vector2>();

        /// <summary>
        /// 道岔段结束的弧长。这段之内分支和父轨道几乎重合，
        /// 地面和护栏都不能再铺一遍，否则两层同高共面会打架。
        /// </summary>
        public double FenceSuppressUntil => fenceSuppressUntil;

        /// <summary>
        /// 车站覆盖的弧长区间（已含 stationMargin）。
        ///
        /// 这是动态数据：车站生成时加入、区块回收时清除。
        /// 碰撞体构建器必须跟着它变，否则会拿「车站还不存在」时的快照
        /// 建出一批站内栅栏碰撞体，而视觉那边却已经按新区间隐藏了。
        /// </summary>
        public IReadOnlyList<(double start, double end)> StationSpans => stationSpans;

        /// <summary>道岔两侧不铺护栏的弧长区间。同样是动态的。</summary>
        public IReadOnlyList<Vector2> FenceSuppressRanges => fenceSuppressRanges;

        /// <summary>道岔偏出角（度）。地面接缝位置要用它反推。</summary>
        public float TurnoutAngle => turnoutAngle;

        /// <summary>在某段弧长范围内不铺护栏。道岔两侧都要断。</summary>
        public void SuppressFenceRange(double fromS, double toS)
        {
            if (toS <= fromS) return;
            fenceSuppressRanges.Add(new Vector2((float)fromS, (float)toS));
        }

        /// <summary>
        /// 在某段弧长范围内不放车站。道岔两侧都要留净距，
        /// 否则站台会和分叉出去的轨道撞在一起。
        /// </summary>
        public void SuppressStationRange(double fromS, double toS)
        {
            if (toS <= fromS) return;
            stationSuppressRanges.Add(new Vector2((float)fromS, (float)toS));
        }

        bool InStationSuppress(double s)
        {
            for (int i = 0; i < stationSuppressRanges.Count; i++)
            {
                var r = stationSuppressRanges[i];
                if (s >= r.x && s <= r.y) return true;
            }

            return false;
        }

        /// <summary>
        /// 重建指定弧长区间内的轨道视觉。
        ///
        /// 护栏禁区只影响之后生成的 chunk，而道岔是在父轨道已经铺完之后
        /// 才创建的——不重建的话，岔口那几段已经做好的护栏会一直留着。
        /// </summary>
        public void RebuildVisualInRange(double fromS, double toS)
        {
            if (rebuildDiagCalls < 8)
            {
                rebuildDiagCalls++;

                Debug.Log($"[RebuildCall] 请求重建 {fromS:F0}..{toS:F0}m，" +
                          $"当前 chunks={chunks.Count}");
            }

            for (int i = 0; i < chunks.Count; i++)
            {
                var c = chunks[i];
                if (c == null) continue;

                double end = c.StartDistance + c.Length;
                if (end < fromS || c.StartDistance > toS) continue;

                skipDiagInRange++;

                // 这段本来就不该有轨道视觉（站内由站台模型提供）。
                // 清掉之后 BuildTrackVisual 会直接 return，不会再建回来，
                // 结果就是主线在道岔处断一截——看起来像分叉没连上
                if (c.SkipTrackVisual) { skipDiagSkipVisual++; continue; }

                int before = c.GetComponentsInChildren<MeshRenderer>(true).Length;

                // 本来就没有视觉的区块不要碰。
                // 无条件重建会把一个本来就是 0 的区块清成 0，
                // 日志里刷出一堆「重建前=0 重建后=0 视觉丢失」，
                // 反而掩盖了真正需要重建的那些
                if (before == 0)
                {
                    if (skipDiagNoVisual < 3)
                    {
                        var mesh = c.transform.Find("TrackMesh");

                        Debug.LogWarning($"[NoVisual] chunk {c.name} 弧长{c.StartDistance:F0}..{end:F0}m " +
                                         $"子物体={c.transform.childCount} " +
                                         $"TrackMesh={(mesh != null ? "存在" : "没有")} " +
                                         $"useProcedural={useProceduralTrack} " +
                                         $"segPrefab={(trackSegmentPrefab != null ? trackSegmentPrefab.name : "null")}");
                    }

                    skipDiagNoVisual++;
                    continue;
                }

                ClearTrackVisual(c);
                BuildTrackVisual(c);
                int after = c.GetComponentsInChildren<MeshRenderer>(true).Length;

                Debug.Log($"[RebuildDiag] chunk 弧长{c.StartDistance:F0}m " +
                          $"重建前={before} 重建后={after} " +
                          $"{(after == 0 ? "视觉丢失！" : "正常")}");
            }

            if (rebuildDiagCalls <= 8)
            {
                Debug.Log($"[RebuildStat] 区间内 {skipDiagInRange} 个区块：" +
                          $"跳过(站内)={skipDiagSkipVisual} " +
                          $"跳过(无视觉)={skipDiagNoVisual} " +
                          $"实际重建={skipDiagInRange - skipDiagSkipVisual - skipDiagNoVisual}");
            }

            skipDiagInRange = 0;
            skipDiagSkipVisual = 0;
            skipDiagNoVisual = 0;
        }

        void ClearTrackVisual(TrackChunk chunk)
        {
            var kids = chunk.GetComponentsInChildren<Transform>(true);

            for (int i = kids.Length - 1; i >= 0; i--)
            {
                var t = kids[i];
                if (t == null || t == chunk.transform) continue;

                string n = t.name;

                // 只清轨道视觉，不动 chunk 自己的样条容器。
                // 先禁用再销毁：Destroy 是延迟到帧末的，
                // 不先隐藏的话这一帧里新旧两份会同时存在
                if (n.StartsWith("TrackMesh") || n.StartsWith("TrackSeg"))
                {
                    t.gameObject.SetActive(false);
                    Destroy(t.gameObject);
                }
            }
        }

        /// <summary>
        /// 配置起点处的强制偏转。分支从父轨道的道岔点以相同切线出发，
        /// 在前 lengthOfTurnout 米内均匀偏出 angleDeg 度。
        /// 角度为正右偏、为负左偏。
        ///
        /// holdDistance 让分支在道岔段之后继续按同向缓慢偏出一段距离，
        /// 否则它一出道岔就回到 ±maxTurnDeg 的随机游走，
        /// 完全可能几段之内拐回主线，看起来就是穿过主路。
        /// </summary>
        public void ConfigureTurnout(float angleDeg, float lengthOfTurnout,
                                     float holdDistance = 0f)
        {
            turnoutAngle = angleDeg;
            turnoutLength = Mathf.Max(1f, lengthOfTurnout);
            outwardHoldDistance = Mathf.Max(0f, holdDistance);

            // 道岔段不铺护栏：那里分支紧贴主线，护栏会插进主线的道砟和轨道。
            // 留一点余量，等分支真正拉开之后再开始铺
            fenceSuppressUntil = turnoutLength * 1.6f;
        }

        /// <summary>
        /// 从另一条流复制全部生成参数。分支实例靠它继承主线的配置，
        /// 不用再把一堆字段在 Inspector 里重填一遍。
        /// 弧长、区块、样条这些状态不复制——分支有自己的。
        /// </summary>
        public void CopyConfigFrom(TrackStream src, int branchSeed, bool doubleTrack = false)
        {
            if (src == null) return;

            minSegLength = src.minSegLength;
            maxSegLength = src.maxSegLength;
            maxTurnDeg = src.maxTurnDeg;
            maxRise = src.maxRise;
            heightSpring = src.heightSpring;
            straightStartDistance = src.straightStartDistance;

            // 转角预算不继承：主线是 0（不限制），每条分支由
            // BranchManager 单独设一个上限，保证它不会掉头绕回来
            maxAccumulatedTurn = 0f;

            heightMode = src.heightMode;
            fixedHeight = src.fixedHeight;

            // 分支不要后方延伸。BuildLeadInChunks 会从起点沿切线向后铺
            // startBehindDistance 米，对主线是「起点后方别是一片空白」，
            // 对分支则是沿着父轨道倒着铺 400 米——和主线完全重叠，
            // 看起来就是一条穿过主路的轨道
            startBehindDistance = 0f;
            aheadDistance = src.aheadDistance;
            behindDistance = src.behindDistance;

            trackSegmentPrefab = src.trackSegmentPrefab;
            stationPrefab = src.stationPrefab;
            trackSegVerticalOffset = src.trackSegVerticalOffset;
            alignByModelTop = src.alignByModelTop;

            useProceduralTrack = src.useProceduralTrack;
            trackProfile = src.trackProfile;

            stationSideOffset = src.stationSideOffset;
            mirrorStation = src.mirrorStation;
            stationIntervalMin = src.stationIntervalMin;
            stationIntervalMax = src.stationIntervalMax;
            stationMargin = src.stationMargin;
            stationNoTrackRadius = src.stationNoTrackRadius;

            // 分支默认单线：双轨会让分支离开父轨道时穿过另一条股道。
            // 确实需要双线时由 BranchManager 的 branchDoubleTrack 打开，
            // 那时它会和主线一样是双线
            useRightTrack = doubleTrack && src.useRightTrack;

            seed = branchSeed;
        }
        [Tooltip("自有站台前后额外不铺主线的距离（米）。默认 0，调大才能在站台两端留缓冲")]
        [SerializeField] float stationMargin = 0f;
        [Tooltip("场景车站沿线路两侧的禁铺半径（米）。主线穿过场景里已有的站台时，这个范围内的轨道段不铺")]
        [SerializeField] float stationNoTrackRadius = 14f;

        [Header("随机")]
        [SerializeField] int seed = 0;

        readonly List<TrackChunk> chunks = new List<TrackChunk>();

        // 起点后方延伸出来的段。它们不参与主链的回收，固定保留。
        readonly List<TrackChunk> leadInChunks = new List<TrackChunk>();
        readonly List<StationInfo> stations = new List<StationInfo>();

        // 站台模型实际覆盖的弧长区间。站台建筑比两个控制点更宽，
        // 落在这个区间里的主线轨道段一律不铺。
        readonly List<(double start, double end)> stationSpans = new List<(double start, double end)>();

        // 场景里手工摆放的车站。这些站不是本系统生成的，没有弧长信息，
        // 所以用世界空间的禁铺区挡住穿站台而过的主线轨道段。
        readonly List<(Vector3 a, Vector3 b, float radius, float margin)> noTrackZones
            = new List<(Vector3 a, Vector3 b, float radius, float margin)>();

        System.Random rng;
        double headDistance;          // 已生成到哪
        Vector3 headPos;
        Vector3 headForward = Vector3.forward;
        float headHeight;
        double nextStationAt;

        float trackSegLength;         // 轨道段模型的实测长度，0 表示未知
        Vector3 trackSegLocalCenter;  // 几何中心相对 prefab 原点的偏移，放置时要补偿
        float trackSegRestTopY;       // 静态姿态下模型顶部的高度，用来把轨面对齐轨道线
        Material restRailMat;         // prefab 实例化后覆盖生效的材质（不是 fbx 原始材质）
        Material restBallastMat;
        Material restSleeperMat;
        TimetableBehavior timetable;  // 场景 WorldUI 上的时刻表，负责刷新站名显示
        bool ready;

        public double HeadDistance => headDistance;
        public IReadOnlyList<TrackChunk> Chunks => chunks;
        public IReadOnlyList<StationInfo> Stations => stations;
        public TrackChunk NewestChunk => chunks.Count > 0 ? chunks[chunks.Count - 1] : null;

        /// <summary>当前使用的随机种子。失步检测要把这个也纳入哈希。</summary>
        public int Seed => seed;

        /// <summary>
        /// 轨道起点的额外偏移，在高度基准确定之后叠加。
        /// 由 Bootstrap 写入，用来微调整条线路相对火车的位置。
        /// </summary>
        public Vector3 StreamOffset { get; set; }

        /// <summary>
        /// 设定轨道起点。必须早于 Init 调用，否则不生效。
        /// TrainDriver 用它把轨道对齐到场景里火车的位置。
        /// </summary>
        public void SetOrigin(Vector3 worldPos, Vector3 forward)
        {
            forward.y = 0f;
            if (forward.sqrMagnitude < 1e-4f) forward = Vector3.forward;
            transform.SetPositionAndRotation(worldPos, Quaternion.LookRotation(forward.normalized, Vector3.up));
            ready = false;
        }

        /// <summary>
        /// 程序化轨道配置。由 Bootstrap 转发，因为 TrackStream 是运行时创建的，
        /// Inspector 里拖不到它的字段。
        /// </summary>
        public void ConfigureProcedural(bool enabled, TrackProfile profile)
        {
            useProceduralTrack = enabled;
            if (profile != null) trackProfile = profile;
        }

        /// <summary>站台沿轨道右方向的偏移（正值偏右）。</summary>
        public float StationSideOffset
        {
            get => stationSideOffset;
            set => stationSideOffset = value;
        }

        /// <summary>把站台摆到轨道左侧。</summary>
        public bool MirrorStation
        {
            get => mirrorStation;
            set => mirrorStation = value;
        }

        /// <summary>两站之间的最小间隔（米）。运行时改也生效，下一站会按新值算。</summary>
        public float StationIntervalMin
        {
            get => stationIntervalMin;
            set => stationIntervalMin = Mathf.Max(50f, value);
        }

        /// <summary>两站之间的最大间隔（米）。</summary>
        public float StationIntervalMax
        {
            get => stationIntervalMax;
            set => stationIntervalMax = Mathf.Max(50f, value);
        }

        /// <summary>装配入口。必须在 Init 之前调用，否则视觉部分会缺失。</summary>
        public void Configure(GameObject trackSegment, GameObject stationPrefab, int randomSeed = 0)
        {
            trackSegmentPrefab = trackSegment;
            this.stationPrefab = stationPrefab;
            if (randomSeed != 0) seed = randomSeed;
            ready = false;
        }

        /// <summary>由 Bootstrap 或 TrainDriver 显式调用，保证 prefab 已注入。</summary>
        public void Init()
        {
            if (ready) return;

            // 允许重建：清掉上一次生成的 chunk
            for (int i = 0; i < chunks.Count; i++)
                if (chunks[i] != null) Destroy(chunks[i].gameObject);

            // 种子为 0 也必须落到一个固定值上。
            // new System.Random() 会拿时钟做种子，两台机器会长出不同的轨道，
            // 多人模式下整个世界就对不上了
            const int FallbackSeed = 12345;

            rng = new System.Random(seed == 0 ? FallbackSeed : seed);
            chunks.Clear();
            stations.Clear();
            stationSpans.Clear();

            headDistance = 0;

            // 先定高度基准，再从头开始铺，否则轨道和车站会有高差。
            // 分支跳过这一步：它的高度必须由道岔点决定，不能重算
            if (!preserveOriginHeight) ResolveTrackHeight();


            headPos = transform.position;
            headForward = transform.forward;
            if (headForward.sqrMagnitude < 0.5f) headForward = Vector3.forward;
            headForward.y = 0f;
            headForward.Normalize();
            headHeight = 0f;

            MeasureTrackSegment();
            CollectSceneStationZones();
            BuildLeadInChunks();

            if (timetable == null) timetable = FindFirstObjectByType<TimetableBehavior>(FindObjectsInactive.Include);

            nextStationAt = NextStationGap();

            // 起跑线附近先铺够，避免列车一开始就开到世界尽头
            while (headDistance < aheadDistance)
                AppendChunk();

            // 版本标记：Console 里看不到这行，说明脚本没被编译，看到的全是旧行为
            Debug.Log($"[TrackStream][v23] 初始化完成：" +
                      $"轨道高度 {transform.position.y:F2}m（{heightMode}），起点偏移 {StreamOffset}，" +
                      $"首站 {nextStationAt:F0}m，场景车站禁铺区 {noTrackZones.Count} 个，" +
                      $"轨道视觉 {(useProceduralTrack && trackProfile != null ? "程序化网格（工字钢）" : $"直件拼接（段长 {trackSegLength:F2}m）")}");

            ready = true;
        }

        void MeasureTrackSegment()
        {
            trackSegLength = 0f;
            if (trackSegmentPrefab == null) return;

            // 保持 prefab 自身的 rotation，否则 -90° 修正被抹掉，量出来的是躺倒的尺寸
            var probe = Instantiate(trackSegmentPrefab, transform);
            probe.name = "__probe_track";
            probe.transform.position = Vector3.zero;
            probe.transform.rotation = trackSegmentPrefab.transform.rotation;
            var b = MeasureBounds(probe, out _);

            // 水平面里较长的那个轴就是轨道的顺延方向
            trackSegLength = Mathf.Max(b.size.x, b.size.z);

            // 轴心未必在几何中心。这里记下「静态姿态下，几何中心相对原点的世界偏移」：
            // 放置时先用增量旋转把它转到目标朝向，再从段中点反推轴心位置。
            // 注意不能直接存本地中心，那样会漏掉 prefab 自身的导入旋转。
            trackSegLocalCenter = probe.transform.TransformPoint(b.center);

            // 模型顶面在静态姿态下的世界高度。放置时让顶面对齐轨道线，
            // 轨面才会正好压在 spline 上，火车不会陷进轨道里。同样只统计实际网格。
            bool anyTop = false;
            Bounds wb = default;

            foreach (var r in probe.GetComponentsInChildren<Renderer>(true))
            {
                if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;

                if (!anyTop)
                {
                    wb = r.bounds;
                    anyTop = true;
                }
                else
                {
                    wb.Encapsulate(r.bounds);
                }
            }

            if (anyTop) trackSegRestTopY = wb.max.y;

            // 同时采集材质。必须在实例上读：prefab 是嵌套 fbx 的 PrefabInstance，
            // 材质覆盖是实例级的，直接读 prefab asset 会拿到 fbx 的原始材质。
            restRailMat = null;
            restBallastMat = null;
            restSleeperMat = null;

            foreach (var r in probe.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.sharedMaterial == null) continue;
                string n = r.name.ToLowerInvariant();

                if (restRailMat == null && n.Contains("rail")) restRailMat = r.sharedMaterial;
                if (restBallastMat == null && n.Contains("ballast")) restBallastMat = r.sharedMaterial;
                if (restSleeperMat == null && n.Contains("sleeper")) restSleeperMat = r.sharedMaterial;
            }
            Destroy(probe);

            if (trackSegLength < 0.5f)
            {
                Debug.LogWarning($"[TrackStream] 轨道段模型实测长度只有 {trackSegLength:F2}m，视觉拼接会不正常");
                trackSegLength = 0f;
            }
        }

        /// <summary>列车每帧回报自己跑到哪，本系统据此补段与回收。</summary>
        public void UpdateStream(double focusDistance)
        {
            if (!ready) return;

            int guard = 0;
            while (headDistance < focusDistance + aheadDistance && guard++ < 64)
                AppendChunk();

            ReclaimBehind(focusDistance - behindDistance);
        }

        /// <summary>
        /// 这个位置是否落在车站范围内。
        /// 自有站台按弧长判断（站台横跨两侧，所以整段都算）；
        /// 场景里预放置的车站按世界空间轴线判断。
        /// 环境散布用它避开车站，免得树长在站台上。
        /// </summary>
        public bool IsNearStation(Vector3 worldPos, double arcDistance, float margin)
        {
            for (int i = 0; i < stationSpans.Count; i++)
            {
                var s = stationSpans[i];
                if (arcDistance >= s.start - margin && arcDistance <= s.end + margin)
                    return true;
            }

            for (int i = 0; i < noTrackZones.Count; i++)
            {
                var z = noTrackZones[i];

                Vector3 ab = z.b - z.a;
                float len = ab.magnitude;
                if (len < 0.01f) continue;

                Vector3 dir = ab / len;
                float t = Vector3.Dot(worldPos - z.a, dir);

                if (t < -margin || t > len + margin) continue;

                Vector3 closest = z.a + dir * Mathf.Clamp(t, 0f, len);
                if (Vector3.Distance(worldPos, closest) < z.radius + margin) return true;
            }

            return false;
        }

        /// <summary>
        /// 轨道当前延伸方向（世界水平）。
        /// 环境系统用它把远景山脊的开口对齐到铁路方向。
        /// </summary>
        public Vector3 HeadForward => headForward;

        /// <summary>
        /// 起点后方延伸出来的段。它们不进主链、不参与回收，
        /// 环境系统需要单独遍历，否则那段只有轨道没有地面。
        /// </summary>
        public IReadOnlyList<TrackChunk> LeadInChunks => leadInChunks;

        /// <summary>已生成轨道的弧长下限（最旧的一段）。</summary>
        public double StreamedArcMin
        {
            get
            {
                if (chunks.Count == 0) return 0.0;

                double lo = double.MaxValue;

                for (int i = 0; i < chunks.Count; i++)
                {
                    var c = chunks[i];
                    if (c != null && c.StartDistance < lo) lo = c.StartDistance;
                }

                if (leadInChunks != null)
                {
                    for (int i = 0; i < leadInChunks.Count; i++)
                    {
                        var c = leadInChunks[i];
                        if (c != null && c.StartDistance < lo) lo = c.StartDistance;
                    }
                }

                return lo;
            }
        }

        /// <summary>已生成轨道的弧长上限（最新的一段末端）。</summary>
        public double StreamedArcMax
        {
            get
            {
                double hi = double.MinValue;

                for (int i = 0; i < chunks.Count; i++)
                {
                    var c = chunks[i];
                    if (c == null) continue;

                    double end = c.StartDistance + c.Length;
                    if (end > hi) hi = end;
                }

                return hi == double.MinValue ? 0.0 : hi;
            }
        }

        /// <summary>
        /// 把世界位置换算成「最近轨道点的弧长 + 横向距离」。
        /// 沿轨道向前走到尽头时弧长会逼近 StreamedArcMax，
        /// 这才是判断「有没有走出已生成范围」的正确判据。
        /// 只测离轨道多远是不够的——沿轨道走时那个值恒为零。
        /// </summary>
        public bool TryGetTrackArc(Vector3 worldPos, out double arc, out float lateral)
        {
            arc = 0.0;
            lateral = float.MaxValue;

            bool found = ScanArcs(chunks, worldPos, ref arc, ref lateral);
            bool foundLead = ScanArcs(leadInChunks, worldPos, ref arc, ref lateral);

            return found || foundLead;
        }

        bool ScanArcs(IReadOnlyList<TrackChunk> list, Vector3 worldPos,
                      ref double arc, ref float lateral)
        {
            if (list == null) return false;

            bool any = false;

            for (int i = 0; i < list.Count; i++)
            {
                var c = list[i];
                if (c == null) continue;

                float len = c.Length;
                if (len <= 0.01f) continue;

                int steps = Mathf.Max(2, Mathf.CeilToInt(len / 12f));

                for (int s = 0; s <= steps; s++)
                {
                    float along = len * s / steps;

                    c.SampleWorld(along, out var p, out _);

                    float dx = p.x - worldPos.x;
                    float dz = p.z - worldPos.z;
                    float d = Mathf.Sqrt(dx * dx + dz * dz);

                    // 越靠两端，采样点之外的空间越难覆盖。
                    // 这里只用最近点，端点之外会被自然判成「更远」
                    if (d < lateral)
                    {
                        lateral = d;
                        arc = c.StartDistance + along;
                        any = true;
                    }
                }
            }

            return any;
        }

        /// <summary>
        /// 从起点向后铺一段轨道，免得列车起步时身后一片空白。
        /// 这些段不进主链、也不参与 ReclaimBehind 的回收，固定保留。
        /// 站台禁铺区依然生效，所以穿站的部分不会被铺出来。
        /// </summary>
        void BuildLeadInChunks()
        {
            for (int i = leadInChunks.Count - 1; i >= 0; i--)
                if (leadInChunks[i] != null) Destroy(leadInChunks[i].gameObject);

            leadInChunks.Clear();

            if (startBehindDistance <= 1f) return;

            Vector3 fwd = transform.forward;
            fwd.y = 0f;

            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();

            // 从最远端朝起点方向铺
            Vector3 cursor = transform.position - fwd * startBehindDistance;
            float produced = 0f;
            int guard = 0;

            while (produced < startBehindDistance - 0.01f && guard++ < 200)
            {
                float len = Mathf.Min(RandomRange(minSegLength, maxSegLength),
                                      startBehindDistance - produced);

                if (len < 0.5f) break;

                var go = new GameObject($"LeadIn_{leadInChunks.Count}");
                go.transform.SetParent(transform, false);

                var chunk = go.AddComponent<TrackChunk>();
                chunk.StartDistance = -(startBehindDistance - produced);
                chunk.Build(cursor, fwd, len, 0f, 0f);

                leadInChunks.Add(chunk);
                BuildTrackVisual(chunk);

                cursor = chunk.EndWorld;
                fwd = chunk.EndForward;
                produced += len;
            }

            Debug.Log($"[TrackStream] 起点后方延伸 {produced:F0}m，共 {leadInChunks.Count} 段");
        }

        void AppendChunk()
        {
            // 到站点了就先尝试用站台自带的控制点接一段直线
            if (stationPrefab != null && headDistance >= nextStationAt)
            {
                if (TryAppendStation())
                {
                    nextStationAt = headDistance + NextStationGap();
                    return;
                }

                // 找不到控制点就这次不摆站，退回普通段，避免卡在同一位置反复重试
                nextStationAt = headDistance + NextStationGap();
            }

            float segLen = RandomRange(minSegLength, maxSegLength);

            float turn;

            if (turnoutLength > 0.01f && headDistance < turnoutLength)
            {
                // 道岔段必须拆成足够多的短段。
                // 单段长度是 28~55m，如果道岔段只有 70m，第一段就会用掉
                // 大半偏转角（55/70 → 吃掉 79%），整条分支变成两根折线，
                // 在道岔处形成一个二十多度的可见折角
                float remain = turnoutLength - (float)headDistance;
                float maxPiece = Mathf.Max(6f, turnoutLength * 0.25f);

                segLen = Mathf.Min(segLen, Mathf.Min(remain, maxPiece));

                float used = segLen;

                turn = turnoutAngle * (used / turnoutLength);
            }
            else if (outwardHoldDistance > 0.01f &&
                     headDistance < turnoutLength + outwardHoldDistance)
            {
                // 道岔之后的持续外偏段。角度只有道岔段的一成，
                // 目的是顶住随机游走，不让分支在几段之内拐回主线，
                // 但不能大到把分叉角继续撑开
                turn = turnoutAngle * 0.1f * (segLen / turnoutLength);
            }
            else
            {
                turn = headDistance < straightStartDistance
                    ? 0f
                    : RandomRange(-maxTurnDeg, maxTurnDeg);
            }

            // ── 转角预算 ──
            //
            // 分支的曲率是随机游走，累积转角没有任何上限：
            // 一直朝同一侧弯下去早晚会掉头，掉头之后就会绕回来
            // 和主线或别的分支交叉。
            //
            // 这里给它一个总预算。超出之后：
            //   朝同侧继续弯 → 拒绝（最多给到预算剩余量）
            //   朝另一侧弯   → 放行（回拐本身是安全的，还该鼓励）
            // 主线不设预算（maxAccumulatedTurn = 0），行为完全不变。
            if (maxAccumulatedTurn > 0.01f)
                turn = ClampTurnToBudget(turn);

            // 无条件累加：这是「这条流总共拐了多少度」的观测值。
            // 之前放在 if 里面，导致不设预算的流永远报 0°，
            // 没法拿它和设了预算的流做对比
            accumulatedTurn += turn;

            // 高度用弹簧拉回 0，避免一路爬升
            // 线路保持绝对水平：不做起伏，所有轨道同高
            float rise = 0f;

            var go = new GameObject($"TrackChunk_{chunks.Count}");
            go.transform.SetParent(transform, false);

            var chunk = go.AddComponent<TrackChunk>();
            chunk.StartDistance = headDistance;
            chunk.Build(headPos, headForward, segLen, turn, rise);

            chunks.Add(chunk);

            // 记录新的头部状态
            headDistance = chunk.EndDistance;
            headPos = chunk.EndWorld;
            headForward = chunk.EndForward;
            headHeight += rise;

            BuildTrackVisual(chunk);
        }

        void BuildTrackVisual(TrackChunk chunk)
        {
            // 允许直穿车站时，站台段也要铺轨道
            bool throughStation = useProceduralTrack && trackProfile != null
                                  && trackProfile.allowTrackThroughStation;

            // 站内不铺，轨道由站台模型提供。允许直穿时放开这个限制
            if (chunk.SkipTrackVisual && !throughStation) return;

            // 主轨道：样条就是它的中心线
            BuildTrackVisualLane(chunk, throughStation, 0f);

            // 第二条平行轨道。纯视觉，列车/相机/玩家仍由真实样条驱动
            if (trackProfile != null && trackProfile.enableSecondTrack
                && Mathf.Abs(trackProfile.trackSpacing) > 0.01f)
            {
                BuildTrackVisualLane(chunk, throughStation, trackProfile.trackSpacing);
            }
        }

        /// <summary>
        /// 按车道铺视觉。lateralOffset = 0 是主轨道，非 0 是偏移出来的第二条。
        /// 程序化路径和旧的直件路径共用这一个入口。
        /// </summary>
        void BuildTrackVisualLane(TrackChunk chunk, bool throughStation, float lateralOffset)
        {
            // 程序化路径：沿样条挤出连续网格，弯道上没有扭结
            if (useProceduralTrack && trackProfile != null)
            {
                BuildProceduralVisual(chunk, throughStation, lateralOffset);
                return;
            }

            if (trackSegmentPrefab == null || trackSegLength <= 0f) return;

            // 上限保护：轨道段模型过小时不要铺爆实例数
            int count = Mathf.Clamp(Mathf.CeilToInt(chunk.Length / trackSegLength), 1, 64);

            // 最后一段要贴着 chunk 末端收，不能把起点夹到末端：
            // 起点夹到末端后模型仍有长度，会伸出去压进下一段，
            // 在车站入口就会看到主线轨道插到站台里。
            float maxStart = Mathf.Max(0f, chunk.Length - trackSegLength);

            for (int i = 0; i < count; i++)
            {
                float d = Mathf.Min(i * trackSegLength, maxStart);

                float dCenter = d + trackSegLength * 0.5f;
                chunk.SampleWorld(dCenter, out var origin, out var fwd);
                if (fwd.sqrMagnitude < 1e-6f) continue;

                // 只有整段都落在站台范围内才跳过。
                // 跨在边界上的段必须保留，否则出站口外会凭空缺一段轨道。
                Vector3 halfSeg = fwd.normalized * (trackSegLength * 0.5f);

                bool insideOwnStation = FullyInsideStation(chunk.StartDistance + d,
                                                           chunk.StartDistance + d + trackSegLength);
                bool insideSceneStation = InNoTrackZone(origin - halfSeg) && InNoTrackZone(origin + halfSeg);

                if (insideOwnStation || insideSceneStation) continue;

                Quaternion rot = AlignToTrack(trackSegmentPrefab.transform.rotation, fwd);

                // 水平：几何中心对准段中点。
                // 垂直：把模型顶面（轨面）压到轨道线上，而不是让轴心贴上去，
                // 否则轴心在地面、轨面在顶部，整段轨道会低一截。
                Vector3 worldOffset = rot * trackSegLocalCenter;
                worldOffset.y = 0f;

                float placeY = (alignByModelTop ? origin.y - trackSegRestTopY : origin.y)
                             + trackSegVerticalOffset;

                // 第二条轨道沿 right 平移，其余定位逻辑完全复用。
                // 注意不要在这里再加 StreamOffset：chunk 的 position 已经含它，
                // origin 来自 SampleWorld，再加一次就偏移两倍。
                Vector3 lateral = Vector3.Cross(Vector3.up, fwd.normalized).normalized * lateralOffset;

                var seg = Instantiate(trackSegmentPrefab, chunk.transform);
                seg.transform.rotation = rot;
                seg.transform.position = new Vector3(origin.x - worldOffset.x,
                                                     placeY,
                                                     origin.z - worldOffset.z) + lateral;
                seg.name = lateralOffset == 0f ? $"TrackSeg_{i}" : $"TrackSeg_R_{i}";

                // prefab 自带栅栏，无法裁剪，只能整组关掉。
                // 判定用段中心的弧长（自有站台）或世界位置（场景车站）
                if (trackProfile != null && trackProfile.hideFencesInStations)
                {
                    double centerS = chunk.StartDistance + dCenter;

                    if (InStationFenceSpan(centerS) || InNoTrackZone(seg.transform.position))
                        DisableFenceChildren(seg);
                }
            }
        }

        // ────────────────────────────────────────────────────────
        // 程序化轨道
        // ────────────────────────────────────────────────────────

        Material[] proceduralMats;

        void BuildProceduralVisual(TrackChunk chunk, bool throughStation, float lateralOffset)
        {
            string suffix = lateralOffset == 0f ? "" : "_R";

            var go = new GameObject("TrackMesh" + suffix);
            go.transform.SetParent(chunk.transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            var mesh = new Mesh { name = $"TrackMesh_{chunk.StartDistance:F0}{suffix}" };
            mesh.MarkDynamic();

            // 顶点在生成器里已转成相对 chunk 的局部坐标，所以这里保持 localPosition = 0。
            // 允许直穿车站时不传禁铺判定，轨道会连续铺过站台
            System.Func<Vector3, bool> isBlocked =
                throughStation ? null : (System.Func<Vector3, bool>)InNoTrackZone;

            // 栅栏禁区：自有站台的弧长区间转成本 chunk 的局部距离，
            // 预放置的场景车站用世界空间判定
            Vector2 fenceSkip = Vector2.zero;
            System.Func<Vector3, bool> fenceBlockedWorld = null;

            if (trackProfile.hideFencesInStations)
            {
                fenceSkip = ResolveFenceSkipRange(chunk);
                fenceBlockedWorld = InNoTrackZone;
            }
            else if (fenceBranchDiag < 4)
            {
                fenceBranchDiag++;

                Debug.LogWarning($"[FenceBranch] chunk {chunk.StartDistance:F0}m " +
                                 $"hideFencesInStations=false，栅栏禁区这条路被跳过。" +
                                 $"profile={(trackProfile != null ? trackProfile.name : "null")}");
            }

            Profiler.BeginSample("BrokenTracks.BuildTrackMesh");
            ProceduralTrackBuilder.Build(chunk, trackProfile, trackSegVerticalOffset, mesh,
                                         isBlocked, lateralOffset, fenceSkip, fenceBlockedWorld);
            Profiler.EndSample();
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = ResolveProceduralMaterials();
            mr.shadowCastingMode = trackProfile.castShadows
                ? UnityEngine.Rendering.ShadowCastingMode.On
                : UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = trackProfile.receiveShadows;

            // 网格是运行时资产，销毁 chunk 不会连带释放，交给持有者回收
            var holder = go.AddComponent<ProceduralTrackMeshHolder>();
            holder.mesh = mesh;
        }

        Material[] ResolveProceduralMaterials()
        {
            if (proceduralMats != null) return proceduralMats;

            proceduralMats = new Material[ProceduralTrackBuilder.SubCount];

            // 优先级：TrackProfile 显式指定 > prefab 实例上覆盖生效的材质 > 兜底。
            // restXxxMat 是在 MeasureTrackSegment 里从实例化的 probe 上取的，
            // 所以拿到的是你在 prefab 里覆盖后的材质，而不是 fbx 自带的原始材质。
            proceduralMats[ProceduralTrackBuilder.SubRail] =
                trackProfile.railMaterial != null ? trackProfile.railMaterial : restRailMat;

            proceduralMats[ProceduralTrackBuilder.SubBallast] =
                trackProfile.ballastMaterial != null ? trackProfile.ballastMaterial : restBallastMat;

            proceduralMats[ProceduralTrackBuilder.SubSleeper] =
                trackProfile.sleeperMaterial != null ? trackProfile.sleeperMaterial : restSleeperMat;

            Material fallback = proceduralMats[ProceduralTrackBuilder.SubRail]
                             ?? proceduralMats[ProceduralTrackBuilder.SubBallast]
                             ?? proceduralMats[ProceduralTrackBuilder.SubSleeper];

            for (int i = 0; i < proceduralMats.Length; i++)
                if (proceduralMats[i] == null) proceduralMats[i] = fallback;

            if (fallback == null)
                Debug.LogWarning("[TrackStream] 程序化轨道没有可用材质，检查 TrackProfile 与 trackSegmentPrefab");

            Debug.Log($"[TrackStream] 程序化材质：钢轨={(proceduralMats[ProceduralTrackBuilder.SubRail] != null ? proceduralMats[ProceduralTrackBuilder.SubRail].name : "空")} · " +
                      $"道砟={(proceduralMats[ProceduralTrackBuilder.SubBallast] != null ? proceduralMats[ProceduralTrackBuilder.SubBallast].name : "空")} · " +
                      $"枕木={(proceduralMats[ProceduralTrackBuilder.SubSleeper] != null ? proceduralMats[ProceduralTrackBuilder.SubSleeper].name : "空")}");

            return proceduralMats;
        }

        /// <summary>
        /// 把这一段的转角裁到预算之内。
        ///
        /// 规则：朝同一侧继续弯的，最多给到预算剩余量；用完就强制走直线。
        /// 朝反方向的弯不受限制——回拐会消耗预算的反向额度，
        /// 自然受另一侧的上限约束。
        /// </summary>
        float ClampTurnToBudget(float turn)
        {
            if (turn == 0f) return 0f;

            float next = accumulatedTurn + turn;

            // 没超预算，原样放行
            if (Mathf.Abs(next) <= maxAccumulatedTurn) return turn;

            float sign = Mathf.Sign(turn);

            // 这一弯和已累积的方向相反：永远放行
            if (accumulatedTurn != 0f && sign != Mathf.Sign(accumulatedTurn))
                return turn;

            // 同向且会超出：只给到剩余额度
            float room = maxAccumulatedTurn - Mathf.Abs(accumulatedTurn);

            turnClampCount++;

            return room > 0.01f ? sign * room : 0f;
        }

        /// <summary>
        /// 求出落在这个 chunk 内的栅栏禁区，返回 chunk 局部弧长区间。
        /// y &lt;= x 表示没有禁区。
        /// </summary>
        Vector2 ResolveFenceSkipRange(TrackChunk chunk)
        {
            float margin = trackProfile != null ? trackProfile.stationFenceMargin : 0f;

            double chunkStart = chunk.StartDistance;
            double chunkEnd = chunk.StartDistance + chunk.Length;

            if (fenceDiag < 6)
            {
                fenceDiag++;

                Debug.Log($"[FenceEnter] chunk {chunkStart:F0}..{chunkEnd:F0}m " +
                          $"stationSpans={stationSpans.Count} " +
                          $"suppressRanges={fenceSuppressRanges.Count} " +
                          $"suppressUntil={fenceSuppressUntil:F1} margin={margin:F1}");

                if (stationSpans.Count > 0)
                {
                    var s0 = stationSpans[0];

                    Debug.Log($"[FenceEnter]   车站[0]={s0.start:F0}..{s0.end:F0}m");
                }
            }

            // 分支的道岔段不铺护栏：那里紧贴主线，护栏会插进主线的轨道
            if (fenceSuppressUntil > 0.01f)
            {
                double a0 = System.Math.Max(0.0, chunkStart);
                double b0 = System.Math.Min((double)fenceSuppressUntil, chunkEnd);

                if (b0 > a0) return new Vector2((float)(a0 - chunkStart), (float)(b0 - chunkStart));
            }

            // 父轨道在道岔处的禁区
            for (int i = 0; i < fenceSuppressRanges.Count; i++)
            {
                var r = fenceSuppressRanges[i];

                double a1 = System.Math.Max(r.x, chunkStart);
                double b1 = System.Math.Min(r.y, chunkEnd);

                if (b1 > a1) return new Vector2((float)(a1 - chunkStart), (float)(b1 - chunkStart));
            }

            for (int i = 0; i < stationSpans.Count; i++)
            {
                var span = stationSpans[i];

                double a = System.Math.Max(span.start - margin, chunkStart);
                double b = System.Math.Min(span.end + margin, chunkEnd);

                if (b > a)
                {
                    if (fenceDiag < 12)
                    {
                        fenceDiag++;

                        Debug.Log($"[FenceDiag] chunk {chunkStart:F0}..{chunkEnd:F0}m " +
                                  $"命中车站 {span.start:F0}..{span.end:F0}m " +
                                  $"→ 局部禁区 {(a - chunkStart):F0}..{(b - chunkStart):F0}");
                    }

                    return new Vector2((float)(a - chunkStart), (float)(b - chunkStart));
                }
            }

            // 走到这里说明这个 chunk 没有车站禁区。
            // 如果它和车站有交集却没命中，说明被前面的道岔判定提前吃掉了
            if (stationSpans.Count > 0 && fenceDiag < 12)
            {
                for (int i = 0; i < stationSpans.Count; i++)
                {
                    var span = stationSpans[i];

                    if (chunkEnd < span.start || chunkStart > span.end) continue;

                    fenceDiag++;

                    Debug.LogWarning($"[FenceDiag] chunk {chunkStart:F0}..{chunkEnd:F0}m " +
                                     $"与车站 {span.start:F0}..{span.end:F0}m 有交集，" +
                                     $"但没有命中禁区——被道岔判定提前返回了");

                    break;
                }
            }

            return Vector2.zero;
        }

        int fenceDiag;

        int rebuildDiagCalls;

        int fenceBranchDiag;

        int skipDiagInRange;
        int skipDiagSkipVisual;
        int skipDiagNoVisual;

        /// <summary>这个全局弧长是否落在某个车站的栅栏禁区内。</summary>
        bool InStationFenceSpan(double s)
        {
            float margin = trackProfile != null ? trackProfile.stationFenceMargin : 0f;

            // 分支的道岔段同样算禁区，给 prefab 路径用
            if (fenceSuppressUntil > 0.01f && s <= fenceSuppressUntil) return true;

            for (int i = 0; i < fenceSuppressRanges.Count; i++)
            {
                var r = fenceSuppressRanges[i];
                if (s >= r.x && s <= r.y) return true;
            }

            for (int i = 0; i < stationSpans.Count; i++)
            {
                var span = stationSpans[i];
                if (s >= span.start - margin && s <= span.end + margin) return true;
            }

            return false;
        }

        /// <summary>关掉 prefab 自带的栅栏子物体。轨道段本身保留。</summary>
        static void DisableFenceChildren(GameObject go)
        {
            foreach (var t in go.GetComponentsInChildren<Transform>(true))
            {
                if (t == go.transform) continue;
                if (t.name.IndexOf("fence", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                t.gameObject.SetActive(false);
            }
        }

        /// <summary>这段弧长是否完整落在某个站台的覆盖范围内。跨界段不算。</summary>
        bool FullyInsideStation(double segStart, double segEnd)
        {
            for (int i = 0; i < stationSpans.Count; i++)
            {
                var s = stationSpans[i];
                if (segStart >= s.start && segEnd <= s.end) return true;
            }
            return false;
        }

        /// <summary>
        /// 决定轨道的世界高度。轨道段和火车都按这个高度走，
        /// 否则一个按火车、一个按站台，接缝处就会有高差。
        /// </summary>
        /// <summary>
        /// 分支不能重算高度：ResolveTrackHeight 会把 y 改成场景车站的出口高度，
        /// 而分支必须和父轨道同高，否则地面条带会浮起来或者陷下去。
        /// </summary>
        public void PreserveOriginHeight()
        {
            preserveOriginHeight = true;
        }

        bool preserveOriginHeight;

        void ResolveTrackHeight()
        {
            var p = transform.position;

            switch (heightMode)
            {
                case TrackHeightMode.Fixed:
                    transform.position = new Vector3(p.x, fixedHeight, p.z);
                    Debug.Log($"[TrackStream] 轨道高度固定为 {fixedHeight:F2}m（原 {p.y:F2}m）");
                    break;

                case TrackHeightMode.SceneStation:
                    if (TryFindSceneStationStart(out var exitPos, out _))
                    {
                        transform.position = new Vector3(p.x, exitPos.y, p.z);
                        Debug.Log($"[TrackStream] 轨道高度取场景车站 {exitPos.y:F2}m（原 {p.y:F2}m）");
                    }
                    else
                    {
                        Debug.Log($"[TrackStream] 场景里没有可用的车站，轨道高度沿用 {p.y:F2}m");
                    }
                    break;
            }
        }

        /// <summary>
        /// 扫描场景里已经摆好的车站，把它们的站台线记成禁铺区。
        /// 这些站不是本系统生成的，没有弧长信息，所以要按世界坐标判断。
        /// </summary>
        void CollectSceneStationZones()
        {
            noTrackZones.Clear();

            var scene = gameObject.scene;
            if (!scene.IsValid()) return;

            foreach (var root in scene.GetRootGameObjects())
            {
                if (root == gameObject) continue;
                if (root.name.IndexOf("Station", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (!TryGetStationPorts(root, out var entry, out var exit)) continue;

                // 两端都不外扩：轨道必须从出站控制点立刻接上，
                // 只要多加余量，出口之后就会出现一段没有轨道的空白
                noTrackZones.Add((entry, exit, stationNoTrackRadius, 0f));
                Debug.Log($"[TrackStream] 场景车站 {root.name} 纳入禁铺区：{entry} → {exit}");
            }
        }

        /// <summary>这个位置是否落在某个场景车站的禁铺范围内。</summary>
        bool InNoTrackZone(Vector3 p)
        {
            for (int i = 0; i < noTrackZones.Count; i++)
            {
                var z = noTrackZones[i];

                Vector3 ab = z.b - z.a;
                float len = ab.magnitude;
                if (len < 0.01f) continue;

                Vector3 dir = ab / len;
                float t = Vector3.Dot(p - z.a, dir);

                if (t < -z.margin || t > len + z.margin) continue;

                Vector3 closest = z.a + dir * Mathf.Clamp(t, 0f, len);
                if (Vector3.Distance(p, closest) < z.radius) return true;
            }
            return false;
        }

        /// <summary>
        /// 用站台自己的 ControlPoints 接一段直线路径。
        /// TrackIn / TrackOut 就是主线进出站的两个点；站内不铺主线轨道段，
        /// 因为站台模型自带轨道，只需要在两端把线路连起来。
        /// </summary>
        bool TryAppendStation()
        {
            // 道岔附近不放车站：站台会和分叉的轨道、道砟撞在一起
            if (InStationSuppress(headDistance))
            {
                Debug.Log($"[TrackStream] 弧长 {headDistance:F0}m 在道岔净距内，跳过本站");
                return false;
            }

            Profiler.BeginSample("BrokenTracks.InstantiateStation");
            var go = Instantiate(stationPrefab, transform);
            Profiler.EndSample();
            go.transform.position = Vector3.zero;
            go.transform.rotation = stationPrefab.transform.rotation;

            if (!TryGetStationPorts(go, out Vector3 entry0, out Vector3 exit0))
            {
                Destroy(go);
                Debug.LogWarning("[TrackStream] 站台里找不到可用的 ControlPoints（需要 TrackIn / TrackOut），本次跳过该站");
                return false;
            }

            Vector3 axis = exit0 - entry0;
            axis.y = 0f;
            if (axis.sqrMagnitude < 1e-4f)
            {
                Destroy(go);
                Debug.LogWarning("[TrackStream] 站台两个控制点重合，本次跳过该站");
                return false;
            }

            // 1. 绕世界 Y 转到与主线一致
            float angle = Vector3.SignedAngle(axis, headForward, Vector3.up);
            Quaternion rot = Quaternion.AngleAxis(angle, Vector3.up);
            go.transform.rotation = rot * go.transform.rotation;

            // 2. 平移使入口控制点落在主线当前末端
            Vector3 entryWorld = headPos;
            Vector3 exitWorld = entryWorld + rot * (exit0 - entry0);
            go.transform.position = entryWorld - rot * entry0;

            // 3. 生成站内直线段，且不铺主线轨道
            var chunkGo = new GameObject($"StationChunk_{chunks.Count}");
            chunkGo.transform.SetParent(transform, false);

            var chunk = chunkGo.AddComponent<TrackChunk>();
            chunk.StartDistance = headDistance;
            chunk.SkipTrackVisual = true;
            chunk.BuildStraightBetween(entryWorld, headForward, exitWorld);

            chunks.Add(chunk);

            // 先登记站台覆盖的弧长区间，再生成轨道视觉。
            // BuildTrackVisual 里的栅栏逻辑要靠 stationSpans 判断该在哪停下，
            // 顺序反了的话当前这段站台的栅栏会被完整画出来。
            // 不依赖渲染包围盒：站台是同一帧刚实例化并换父级的，
            // 这个时机量 bounds 不可靠，一旦量到 0 就永远拦截不住。
            // 控制点给出线路接入范围，两侧各留一段可调余量覆盖建筑本体。
            stationSpans.Add((chunk.StartDistance - stationMargin,
                              chunk.StartDistance + chunk.Length + stationMargin));

            // 车站跨度是决定栅栏该不该画的判据，它刚刚变了。
            //
            // 站台段自己会走下面的 BuildTrackVisual，但**前方已建好的区块**
            // 的栅栏可能一直延伸进车站范围，它们是在车站还不存在时画的。
            // 栅栏和轨道在 ProceduralTrackBuilder 里合并成同一个 mesh，
            // 没法只删栅栏那部分，只能整块重建。
            //
            // 往前多扩一个区块长度：栅栏分段跟着区块走，区块是最小失效单位
            double rebuildFrom = chunk.StartDistance - stationMargin - chunk.Length;
            double rebuildTo = chunk.StartDistance + chunk.Length + stationMargin + chunk.Length;

            RebuildVisualInRange(rebuildFrom, rebuildTo);

            // 允许直穿车站时站台段也要铺轨道。平时 SkipTrackVisual 会让它直接返回，
            // 而且 AppendChunk 走站点分支时是提前 return 的，不会走到主链那行调用。
            BuildTrackVisual(chunk);

            // 站台挂在这一段上，随回收一起销毁
            go.transform.SetParent(chunkGo.transform, true);

            // 车站名必须由 (世界种子, 车站序号) 决定。
            // 用全局顺序随机数的话，两台机器铺到同一个位置时会得到不同的名字
            int nameSeed = unchecked(seed * 73856093 ^ stations.Count * 19349663);

            string stationName;
            try { stationName = TimetableBehavior.GenerateUnique(1, nameSeed)[0]; }
            catch { stationName = "Nameless Halt"; }
            go.name = "Station_" + stationName;

            ApplyStationName(go, stationName);

            stations.Add(new StationInfo
            {
                name = stationName,
                distance = chunk.StartDistance,
                chunk = chunk,
                instance = go
            });

            // 4. 从出口控制点继续往后生成
            headDistance = chunk.EndDistance;
            headPos = chunk.EndWorld;

            Vector3 newFwd = exitWorld - entryWorld;
            newFwd.y = 0f;
            if (newFwd.sqrMagnitude > 1e-4f) headForward = newFwd.normalized;

            headHeight += exitWorld.y - entryWorld.y;

            Debug.Log($"[TrackStream] 车站 {stationName}：站内直线 {Vector3.Distance(entryWorld, exitWorld):F1}m，" +
                      $"入口 {entryWorld}，出口 {exitWorld}");
            return true;
        }

        /// <summary>
        /// 把站名写到站台的牌匾上（TextMeshPro）。
        /// 只改名字里含 StationName 的文本，避免动到时刻表之类的固定文字。
        /// </summary>
        void ApplyStationName(GameObject station, string name)
        {
            // 1) 站台模型自带的牌匾
            int plaqueChanged = 0;

            foreach (var tmp in station.GetComponentsInChildren<TMP_Text>(true))
            {
                if (tmp.gameObject.name.IndexOf("StationName", System.StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                tmp.text = name;
                plaqueChanged++;
            }

            // 2) 站台自己的 TimetableBehavior。它在 Station.prefab 内部（WorldUI 上），
            //    每个站台实例各带一份，所以必须在实例里找，不能全局搜。
            var tt = station.GetComponentInChildren<TimetableBehavior>(true);

            if (tt == null) tt = timetable;
            if (tt == null) tt = FindFirstObjectByType<TimetableBehavior>(FindObjectsInactive.Include);
            if (tt != null) timetable = tt;

            if (tt != null)
            {
                tt.currentStation = name;

                if (tt.stationNames != null)
                {
                    tt.UpdateStationName();
                }
                else
                {
                    Debug.Log($"[TrackStream] {name}：TimetableBehavior 的 stationNames 没绑定，跳过了刷新");
                }
            }
            else if (plaqueChanged == 0)
            {
                Debug.Log($"[TrackStream] 既没有站台牌匾也没有 TimetableBehavior，站名 {name} 只写在物体名上");
            }
        }

        /// <summary>
        /// 从站台的 ControlPoints 里取主线进出站的两个点。
        /// 命名是 LeftTrackIn / LeftTrackOut / RightTrackIn / RightTrackOut，
        /// 双线站台有两条股道，用 useRightTrack 选择走哪条。
        /// </summary>
        bool TryGetStationPorts(GameObject station, out Vector3 entry, out Vector3 exit)
        {
            entry = exit = Vector3.zero;

            Transform group = null;
            foreach (var t in station.GetComponentsInChildren<Transform>(true))
            {
                if (t.name.IndexOf("ControlPoint", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    group = t;
                    break;
                }
            }

            if (group == null || group.childCount < 2) return false;

            Transform inT = null, outT = null;

            // 第一遍按指定股道找
            for (int i = 0; i < group.childCount; i++)
            {
                var c = group.GetChild(i);
                if (!MatchTrackSide(c.name)) continue;
                ClassifyPort(c, ref inT, ref outT);
            }

            // 指定股道没有就放宽到任意股道
            if (inT == null || outT == null)
            {
                inT = null;
                outT = null;
                for (int i = 0; i < group.childCount; i++)
                    ClassifyPort(group.GetChild(i), ref inT, ref outT);
            }

            if (inT == null || outT == null) return false;

            entry = inT.position;
            exit = outT.position;
            return true;
        }

        static void ClassifyPort(Transform t, ref Transform inT, ref Transform outT)
        {
            string n = t.name;
            bool isOut = n.IndexOf("out", System.StringComparison.OrdinalIgnoreCase) >= 0;

            if (isOut)
            {
                if (outT == null) outT = t;
            }
            else if (n.IndexOf("in", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (inT == null) inT = t;
            }
        }

        bool MatchTrackSide(string name)
        {
            string want = useRightTrack ? "right" : "left";
            return name.IndexOf(want, System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// 如果场景里已经摆了一个车站（带 ControlPoints），返回它的出站控制点。
        /// 轨道应该从这里接出去，而不是从火车位置硬铺，否则主线会直接穿过站台。
        /// </summary>
        public bool TryFindSceneStationStart(out Vector3 pos, out Vector3 forward)
        {
            pos = Vector3.zero;
            forward = Vector3.forward;

            var scene = gameObject.scene;
            if (!scene.IsValid()) return false;

            foreach (var root in scene.GetRootGameObjects())
            {
                if (root == gameObject) continue;
                if (root.name.IndexOf("Station", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (!TryGetStationPorts(root, out var entry, out var exit)) continue;

                Vector3 dir = exit - entry;
                dir.y = 0f;
                if (dir.sqrMagnitude < 1e-4f) continue;

                pos = exit;
                forward = dir.normalized;
                return true;
            }

            return false;
        }

        double NextStationGap()
        {
            // 顺序填反了也不至于出问题：小的当 lo，大的当 hi
            float a = Mathf.Max(50f, stationIntervalMin);
            float b = Mathf.Max(50f, stationIntervalMax);

            float lo = Mathf.Min(a, b);
            float hi = Mathf.Max(a, b);

            return RandomRange(lo, hi);
        }

        void ReclaimBehind(double cutoff)
        {
            while (chunks.Count > 1 && chunks[0].EndDistance < cutoff)
            {
                var dead = chunks[0];
                chunks.RemoveAt(0);

                for (int i = stations.Count - 1; i >= 0; i--)
                {
                    if (stations[i].distance < cutoff)
                    {
                        stations.RemoveAt(i);
                    }
                }

                for (int i = stationSpans.Count - 1; i >= 0; i--)
                {
                    if (stationSpans[i].end < cutoff) stationSpans.RemoveAt(i);
                }

                if (dead != null) Destroy(dead.gameObject);
            }
        }

        /// <summary>按全局弧长取世界点。返回 false 表示该处还没生成或已被回收。</summary>
        public bool TrySample(double s, out Vector3 worldPos, out Vector3 forward)
        {
            worldPos = Vector3.zero;
            forward = Vector3.forward;

            if (chunks.Count == 0) return false;

            // 二分找所属 chunk
            int lo = 0, hi = chunks.Count - 1;
            if (s < chunks[lo].StartDistance || s > chunks[hi].EndDistance) return false;

            while (lo < hi)
            {
                int mid = (lo + hi + 1) >> 1;
                if (chunks[mid].StartDistance <= s) lo = mid;
                else hi = mid - 1;
            }

            var c = chunks[lo];
            float local = (float)(s - c.StartDistance);
            c.SampleWorld(local, out worldPos, out forward);
            return true;
        }

        float RandomRange(float min, float max) => (float)(rng.NextDouble() * (max - min) + min);

        /// <summary>
        /// 把 prefab 的静止姿态当作「本来就顺延 +Z」，只叠加转到新切线所需的增量。
        /// 这套模型是 Z-up 导入的，根物体带 -90° X 修正；
        /// 直接传 Quaternion.LookRotation(fwd) 会把修正抹掉，轨道段会躺倒或立起来。
        /// </summary>
        static Quaternion AlignToTrack(Quaternion restRotation, Vector3 forward)
        {
            if (forward.sqrMagnitude < 1e-6f) return restRotation;

            Quaternion from = Quaternion.LookRotation(Vector3.forward, Vector3.up);
            Quaternion to = Quaternion.LookRotation(forward, Vector3.up);
            return (to * Quaternion.Inverse(from)) * restRotation;
        }

        /// <summary>合并子物体 Renderer 求包围盒，轴心与根物体一致。</summary>
        public static Bounds MeasureBounds(GameObject go, out bool hasRenderer)
        {
            bool any = false;
            Bounds b = default;

            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                // 粒子、拖尾、线段会污染包围盒，只统计实际网格
                if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;

                if (!any)
                {
                    b = r.bounds;
                    any = true;
                }
                else
                {
                    b.Encapsulate(r.bounds);
                }
            }

            hasRenderer = any;
            if (!any) return new Bounds(go.transform.position, Vector3.one);

            // 转回 go 本地空间，便于外部按模型自身尺寸思考
            Vector3 ls = go.transform.lossyScale;
            ls.x = Mathf.Abs(ls.x); ls.y = Mathf.Abs(ls.y); ls.z = Mathf.Abs(ls.z);
            Vector3 size = new Vector3(
                ls.x > 1e-5f ? b.size.x / ls.x : b.size.x,
                ls.y > 1e-5f ? b.size.y / ls.y : b.size.y,
                ls.z > 1e-5f ? b.size.z / ls.z : b.size.z);

            return new Bounds(go.transform.InverseTransformPoint(b.center), size);
        }
    }
}
