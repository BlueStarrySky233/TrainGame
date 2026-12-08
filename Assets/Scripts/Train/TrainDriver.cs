using System.Collections.Generic;
using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 驱动场景里已经摆好的列车编组。
    ///
    /// 执行顺序 -200：必须在 TrainRider(-100) 之前把车厢移到本帧位置，
    /// 否则携带逻辑读到的永远是上一帧的车厢姿态，玩家会恒定落后一帧。
    /// </summary>
    [DefaultExecutionOrder(-200)]
    public class TrainDriver : MonoBehaviour
    {
        [Header("车体（留空则按名字在场景根物体里自动找）")]
        [SerializeField] List<Transform> carTransforms = new List<Transform>();

        [Header("朝向")]
        [Tooltip("自动推断的行进方向反了，勾上这个")]
        [SerializeField] bool reverseForward = false;

        [Header("牵引")]
        [SerializeField] float maxSpeed = 22f;       // m/s，约 79 km/h
        [SerializeField] float acceleration = 3.2f;
        [SerializeField] float brakeDecel = 5.0f;
        [SerializeField] float coastFriction = 0.6f;
        [SerializeField] float emergencyMultiplier = 2.4f;
        [Tooltip("列车整体垂直微调（米）。火车还悬空就继续往下填负数，陷进轨道就填正数")]
        [SerializeField] float verticalOffset = 0f;

        [Header("无人驾驶")]
        [Tooltip("玩家站起后列车自动制动。关掉则只靠惰行慢慢减速。" +
                 "这个开关只影响「站起之后车怎么动」，绝不影响能不能站起")]
        [SerializeField] bool autoBrakeOnLeaveSeat = true;

        [Header("场景")]
        [SerializeField] TrackStream track;

        /// <summary>主线流。失步检测要拿它算世界哈希。</summary>
        public TrackStream Track => track;

        [Tooltip("留空会自动找。没有它列车只能在主线上跑")]
        [SerializeField] BranchManager branchManager;

        /// <summary>分支管理器。失步检测要拿它比对道岔。</summary>
        public BranchManager Branches => branchManager;

        [Tooltip("留空会自动找。没有驾驶舱时列车可以直接开（编辑器调试用）")]
        [SerializeField] TrainCab cab;

        [Header("道岔选择")]
        [Tooltip("离道岔多远以内可以按住键选择走分支")]
        [SerializeField] float switchSelectDistance = 200f;

        [SerializeField] KeyCode branchLeftKey = KeyCode.A;
        [SerializeField] KeyCode branchRightKey = KeyCode.D;

        [Tooltip("勾上后按 A 或 D 任意一个都能选分支，不看分支在哪一侧。" +
                 "这只是调试开关，正式规则是本侧键选分支、其余走主线")]
        [SerializeField] bool anyKeySelects = false;

        readonly TrainRoute route = new TrainRoute();

        class Car
        {
            public Transform transform;
            public double offset;          // 相对机车中心的沿轨偏移
            public Quaternion baseRotation;
            public float bottomOffset;     // 模型最低点相对原点的高度
        }

        readonly List<Car> cars = new List<Car>();

        Junction pendingJunction;
        bool pendingChoice;

        // 上一帧在父分支上的弧长。用来判断「跨过了道岔点」，
        // 高速时一帧能跨过整个锁存窗口
        double prevArc = double.NaN;
        int diagSelect;

        /// <summary>前方待定的道岔，给 HUD 用。没有就是 null。</summary>
        public Junction PendingJunction => pendingJunction;

        /// <summary>当前按住的选择：true 表示会走分支。</summary>
        public bool PendingChoice => pendingChoice;

        Quaternion alignFrom = Quaternion.identity;
        Vector3 forward = Vector3.forward;
        double distance;
        float speed;

        /// <summary>
        /// 渲染用的里程。
        /// 服务器就是 distance 本身；客户端是 TrainNet 里延迟插值过的值。
        /// 车厢放置统一用它，所以客户端永远落在服务器后面一点点。
        /// </summary>
        double renderDistance;
        bool built;

        public float Speed => speed;
        /// <summary>机车中心所在的全局弧长。联机时只需要同步这一个值。</summary>
        public double Distance => distance;
        public Vector3 Forward => forward;
        /// <summary>机车当前的实际朝向（世界水平方向）。转弯后会更新，相机用它当基准。</summary>
        public Vector3 Heading { get; private set; } = Vector3.forward;
        public Transform Locomotive => cars.Count > 0 ? cars[0].transform : null;

        public IReadOnlyList<Transform> Cars
        {
            get
            {
                var list = new List<Transform>(cars.Count);
                for (int i = 0; i < cars.Count; i++) list.Add(cars[i].transform);
                return list;
            }
        }

        /// <summary>装配入口。</summary>
        public void Configure(TrackStream stream, TrainCab trainCab, List<Transform> explicitCars = null)
        {
            if (stream != null) track = stream;
            if (trainCab != null) cab = trainCab;
            if (explicitCars != null && explicitCars.Count > 0) carTransforms = explicitCars;

            // 反向登记，座位那边要靠它拿车头朝向
            if (cab != null) cab.SetDriver(this);
        }

        void Start()
        {
            if (track == null) track = FindFirstObjectByType<TrackStream>();
            if (cab == null) cab = FindFirstObjectByType<TrainCab>();

            if (branchManager == null)
                branchManager = FindFirstObjectByType<BranchManager>(FindObjectsInactive.Include);

            if (track == null)
            {
                Debug.LogError("[TrainDriver] 找不到 TrackStream，列车无法运行");
                enabled = false;
                return;
            }

            // 路线从主线开始。之后每次选了分支就往后追加一段
            route.Start(0, 0.0);

            CollectCars();
            if (cars.Count == 0)
            {
                Debug.LogError("[TrainDriver] 场景里没找到 SteamLocomotive / Tender / Coach，" +
                               "或者 carTransforms 没填");
                enabled = false;
                return;
            }

            forward = InferForward();
            alignFrom = Quaternion.LookRotation(forward, Vector3.up);
            ComputeOffsets();

            // 轨道起点退到编组尾部之后，保证所有车的 s 都 >= 0，起步不跳位
            double maxOffset = 0;
            for (int i = 0; i < cars.Count; i++)
                if (cars[i].offset > maxOffset) maxOffset = cars[i].offset;

            // 起点固定按火车当前位置反推，绝不挪动场景里的火车。
            // 车站范围内不铺轨道由 TrackStream 的禁铺区负责。
            Vector3 origin = cars[0].transform.position - forward * (float)maxOffset;

            track.SetOrigin(origin, forward);
            track.Init();

            distance = maxOffset;
            speed = 0f;
            Heading = forward;
            built = true;

            var names = new List<string>();
            for (int i = 0; i < cars.Count; i++)
                names.Add($"{cars[i].transform.name}(偏移 {cars[i].offset:F1}m，底部 {cars[i].bottomOffset:F2}m)");

            Debug.Log($"[TrainDriver] 编组 {cars.Count} 节：{string.Join(", ", names)}；" +
                      $"行进方向 {forward}，垂直微调 {verticalOffset:F2}m。" +
                      (cab == null ? " 未配置驾驶舱，可直接驾驶。" : " 需要玩家入座并启动引擎后才能开动。"));
        }

        void CollectCars()
        {
            cars.Clear();
            var found = new List<Transform>();

            if (carTransforms != null && carTransforms.Count > 0)
            {
                foreach (var t in carTransforms)
                    if (t != null) found.Add(t);
            }
            else
            {
                foreach (var root in gameObject.scene.GetRootGameObjects())
                {
                    var t = root.transform;
                    string n = t.name;
                    if (n.Contains("SteamLocomotive") || n.Contains("Tender") || n.Contains("Coach"))
                        found.Add(t);
                }
            }

            if (found.Count == 0) return;

            // 机车固定排第一
            int locoIndex = found.FindIndex(t => t.name.Contains("SteamLocomotive"));
            if (locoIndex < 0) locoIndex = 0;

            var loco = found[locoIndex];
            found.RemoveAt(locoIndex);

            Vector3 locoPos = loco.position;
            found.Sort((a, b) =>
                Vector3.Distance(a.position, locoPos).CompareTo(Vector3.Distance(b.position, locoPos)));

            found.Insert(0, loco);

            foreach (var t in found)
            {
                cars.Add(new Car
                {
                    transform = t,
                    baseRotation = t.rotation,
                    bottomOffset = MeasureBottom(t)
                });
            }
        }

        /// <summary>
        /// 模型最低点相对原点的竖向偏移。车体是 Z-up 导入并带 -90° 修正的，
        /// 直接读世界包围盒的最低点最不容易出错。
        /// 必须排除粒子、拖尾、线段这类特效：它们常常铺在车体下方，
        /// 会把 min.y 拉低，算出来的偏移会让整列车浮起来。
        /// </summary>
        static float MeasureBottom(Transform t)
        {
            bool any = false;
            Bounds b = default;

            foreach (var r in t.GetComponentsInChildren<Renderer>(true))
            {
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

            if (!any) return 0f;
            return b.min.y - t.position.y;
        }

        Vector3 InferForward()
        {
            var loco = cars[0].transform;

            if (cars.Count < 2)
            {
                // 只有一节车时没法靠编组推断，退化为「最水平的本地轴」，
                // 方向不确定，靠 reverseForward 翻
                Vector3 r = Vector3.ProjectOnPlane(loco.right, Vector3.up);
                Vector3 u = Vector3.ProjectOnPlane(loco.up, Vector3.up);
                Vector3 cand = r.sqrMagnitude >= u.sqrMagnitude ? r : u;
                if (cand.sqrMagnitude < 1e-4f) cand = Vector3.forward;
                cand.Normalize();
                return reverseForward ? -cand : cand;
            }

            // 各车相对机车的方向和指向车尾，取反就是车头
            Vector3 sum = Vector3.zero;
            for (int i = 1; i < cars.Count; i++)
                sum += cars[i].transform.position - loco.position;

            sum.y = 0f;
            if (sum.sqrMagnitude < 1e-4f)
            {
                Debug.LogWarning("[TrainDriver] 车体位置重合，无法推断朝向，默认 +Z");
                return reverseForward ? -Vector3.forward : Vector3.forward;
            }

            Vector3 f = -sum.normalized;
            return reverseForward ? -f : f;
        }

        void ComputeOffsets()
        {
            Vector3 locoPos = cars[0].transform.position;
            cars[0].offset = 0;

            for (int i = 1; i < cars.Count; i++)
            {
                Vector3 toCar = cars[i].transform.position - locoPos;
                toCar.y = 0f;

                double off = -Vector3.Dot(toCar, forward);
                if (off < 0)
                {
                    Debug.LogWarning($"[TrainDriver] {cars[i].transform.name} 落在机车前方，偏移夹到 0");
                    off = 0;
                }
                cars[i].offset = off;
            }
        }

        void Update()
        {
            if (!built) return;

            var net = BrokenTracks.Net.TrainNet.Instance;

            bool networked = net != null && net.IsActive;
            bool isServer = !networked || net.IsServer;

            if (isServer) SimulateServer(net);
            else SimulateClient(net);

            // 流式生成用「最新已知里程」，保证车厢下面一定有轨道。
            // 渲染可以滞后，但轨道不能少铺——否则客户端会看见车悬空
            double streamAt = isServer
                ? distance
                : System.Math.Max(net.ServerDistance, renderDistance);

            UpdateStreaming(streamAt);

            Drive(renderDistance);
        }

        /// <summary>
        /// 服务器：唯一真实的模拟。油门、速度、里程、道岔锁存都在这里。
        /// </summary>
        void SimulateServer(BrokenTracks.Net.TrainNet net)
        {
            // 没有驾驶舱时视为自由驾驶，方便单独调轨道
            bool authorized = cab == null || cab.CanDrive;

            if (authorized)
            {
                ReadThrottle();
            }
            else
            {
                // 无人驾驶。油门不再被读取，所以即使玩家站起时按着 W，
                // 列车也不会继续加速。
                // 之后是主动制动还是只惰行，由 autoBrakeOnLeaveSeat 决定。
                float decel = autoBrakeOnLeaveSeat ? brakeDecel : coastFriction;

                speed = Mathf.MoveTowards(speed, 0f, decel * Time.deltaTime);
            }

            distance += speed * Time.deltaTime;

            renderDistance = distance;

            UpdateJunctionSelection();

            if (net != null && net.IsActive && net.IsServer)
                net.PushServerState(distance, speed);
        }

        /// <summary>
        /// 客户端：不模拟。速度和里程全部来自服务器，车厢只做表现。
        /// 道岔锁存不在客户端跑——服务器已经决定好了。
        /// </summary>
        void SimulateClient(BrokenTracks.Net.TrainNet net)
        {
            speed = net.ServerSpeed;

            // ClientDistance 已经落后服务器一个插值延迟
            renderDistance = net.ClientDistance;

            // 让 Distance 也返回渲染值，避免其他系统读到未平滑的数
            distance = renderDistance;

            // 渲染里程走到哪，就把服务器在那之前锁存的段落接进来
            while (net.TryDequeueRouteSegment(renderDistance, out var seg))
            {
                route.Append(seg.branchId, seg.entryDistance, seg.entryArc);

                Debug.Log($"[TrainDriver] 客户端重放路线段 {seg}" +
                          $"（渲染里程 {renderDistance:F1}m）");
            }

            // 已经越过某个段落但还没应用：消息迟到了。
            // 不猜，直接报出来——猜错会让列车走错线，报错至少能定位
            if (net.HasLateRouteSegment(renderDistance))
            {
                Debug.LogError($"[TrainDriver] 路线段迟到：渲染里程 {renderDistance:F1}m " +
                               $"已越过待应用段（服务器 {net.ServerDistance:F1}m）。" +
                               "检查 interpolationDelay 是否够大");
            }

            // 本机是驾驶员就把这一帧的输入发给服务器。
            // 服务器那边会按 driverClientId 过滤，别人发的不采信
            if (net.IsLocalDriver)
            {
                net.SendDriverInput(
                    Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow),
                    Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow),
                    Input.GetKey(KeyCode.Space));
            }
        }

        /// <summary>
        /// 按给定里程推进轨道生成。
        ///
        /// 主线必须用它自己的弧长：distance 是沿整条路线的里程，
        /// 开上分支之后它还在涨，但主线在道岔点就结束了——
        /// 用 distance 喂主线会把主线拖着往前铺。
        /// </summary>
        void UpdateStreaming(double at)
        {
            if (route.Resolve(at, out int curBranch, out double curArc))
            {
                if (curBranch == 0)
                    track.UpdateStream(curArc);

                // 分支跟着列车走，否则开到 400 米就到头了
                if (branchManager != null)
                    branchManager.SetActiveFocus(curBranch, curArc);
            }
            else
            {
                track.UpdateStream(at);
            }
        }

        /// <summary>
        /// 按住侧键选择下一个道岔走哪条。
        ///
        /// 只读机车当前位置往前的一段，选择在到达尖轨那一刻锁存，
        /// 之后对这道岔不再读取按键。车列跨骑时前后车各自查 Route，
        /// 所以不需要每节车的转辙器状态。
        /// </summary>
        void UpdateJunctionSelection()
        {
            pendingJunction = null;
            pendingChoice = false;

            if (branchManager == null || !branchManager.Enabled) return;

            if (!route.Resolve(distance, out _, out double curArc)) return;

            // 必须在这里就更新上一帧弧长。放到方法末尾的话，
            // 下面任何一个 return 都会跳过它，prevArc 永远是 NaN，
            // crossed 判断就永远不成立
            double prev = prevArc;
            prevArc = curArc;

            int curBranch = route.LastBranchId;

            Junction next = null;
            double bestGap = double.MaxValue;
            bool nextCrossedNow = false;

            var list = branchManager.Junctions;

            bool hasPrev = !double.IsNaN(prev);

            for (int i = 0; i < list.Count; i++)
            {
                var j = list[i];
                if (j == null || j.ParentBranchId != curBranch) continue;

                double gap = j.S - curArc;

                // 还要看更远的道岔吗
                if (gap > switchSelectDistance) continue;

                // 这一帧是不是刚跨过它。跨过的那一帧必须保留候选，
                // 否则 speed*dt > 1.1m 时（高速或低帧率）整帧跨过，
                // 道岔被丢弃，锁存代码根本不会执行
                bool crossedNow = hasPrev && prev < j.S && curArc >= j.S;

                // 过去了但没跨过（更早的帧就该处理完），丢弃
                if (gap < -0.6 && !crossedNow) continue;

                if (gap < bestGap)
                {
                    bestGap = gap;
                    next = j;
                    nextCrossedNow = crossedNow;
                }
            }

            if (next == null) return;

            pendingJunction = next;

            // A/D 只在坐着开车时才有意义。
            // 站着走路时按 A/D 是在平移，不该顺手把道岔锁了
            bool canSelect = cab == null || cab.CanDrive;

            bool keyLeft = canSelect && Input.GetKey(branchLeftKey);
            bool keyRight = canSelect && Input.GetKey(branchRightKey);

            bool wantBranch;

            if (anyKeySelects)
            {
                // 调试用的宽松模式：任意一个键都选分支。
                // 不是默认值——正式规则是「按本侧键选分支，其余一律走主线」
                wantBranch = keyLeft || keyRight;
            }
            else
            {
                // 严格规则：只有按住「本侧」那个键、并且没有按另一个键，才走分支。
                // 两个都按、按反侧、什么都不按，一律走主线
                bool sideKey = next.Side > 0 ? keyRight : keyLeft;
                bool otherKey = next.Side > 0 ? keyLeft : keyRight;

                wantBranch = sideKey && !otherKey;
            }

            pendingChoice = wantBranch;

            bool atGate = bestGap <= 0.5;
            bool crossed = nextCrossedNow || atGate;

            if (diagSelect < 12)
            {
                diagSelect++;

                Debug.Log($"[SelectDiag] 道岔 {next.Id} 侧={(next.Side > 0 ? "右" : "左")} " +
                          $"需按={(next.Side > 0 ? branchRightKey.ToString() : branchLeftKey.ToString())} " +
                          $"gap={bestGap:F1}m cur={curArc:F1} prev={prev:F1} " +
                          $"按D={keyRight} 按A={keyLeft} 可操作={canSelect} " +
                          $"want={wantBranch} crossed={crossed} atGate={atGate}");
            }

            if (wantBranch && crossed)
            {
                var b = branchManager.FindBranch(next.ChildBranchId);

                if (b != null && !b.Dead && b.Stream != null)
                {
                    // 锁存这一刻列车的弧长可能已经越过道岔点 overshoot 米。
                    // 分支的 0 点就是道岔点，所以 EntryDistance 要相应回退，
                    // 否则列车会被瞬移回道岔处——高速时 overshoot 有好几米，
                    // 玩家和相机会跟着跳
                    double overshoot = curArc - next.S;
                    double entryDistance = distance - overshoot;

                    route.Append(next.ChildBranchId, entryDistance, 0.0);

                    // 把这一段也记进网络日志。客户端会在自己的渲染里程
                    // 走到 entryDistance 时重放同一个 Append，绝不自行判断走哪边
                    var net = BrokenTracks.Net.TrainNet.Instance;

                    if (net != null && net.IsActive && net.IsServer)
                        net.PublishRouteSegment(next.ChildBranchId, entryDistance, 0.0);

                    Debug.Log($"[TrainDriver] 已选择分支 {next.ChildBranchId}" +
                              $"（里程 {distance:F0}m，侧={(next.Side > 0 ? "右" : "左")}，" +
                              $"已越过道岔点 {overshoot:F2}m）");
                }
            }
            else if (!wantBranch && crossed && Mathf.Abs(speed) > 0.01f)
            {
                // 跨过了道岔但没锁存。正常选择主线时会走到这里，
                // 但如果玩家按了键却没生效，这条能立刻暴露
                if (diagSelect < 24)
                {
                    diagSelect++;

                    Debug.Log($"[SelectDiag] 跨过道岔 {next.Id} 但未锁存：" +
                              $"want={wantBranch} 侧={(next.Side > 0 ? "右" : "左")} " +
                              $"speed={speed:F1} dt={Time.deltaTime:F3} " +
                              $"步长={Mathf.Abs(speed) * Time.deltaTime:F2}m " +
                              $"prev={prev:F2} cur={curArc:F2} 道岔S={next.S:F2}");
                }
            }
        }

        /// <summary>
        /// 读油门。只在服务器（或单人）调用。
        ///
        /// 网络模式下分两种：
        ///   本机在开  → 直接读键盘
        ///   别人在开  → 用服务器收到的那个客户端发来的输入
        /// 服务器永远只采信当前驾驶员的输入，别人按 W 不会让车动。
        /// </summary>
        void ReadThrottle()
        {
            var net = BrokenTracks.Net.TrainNet.Instance;

            bool networked = net != null && net.IsActive;

            bool fwd, back, emergency;

            if (networked && !net.IsLocalDriver)
            {
                // 驾驶员在别的机器上，用他发来的输入
                fwd = net.RemoteForward;
                back = net.RemoteBack;
                emergency = net.RemoteEmergency;
            }
            else
            {
                // 单人，或者本机就是驾驶员
                fwd = Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow);
                back = Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow);
                emergency = Input.GetKey(KeyCode.Space);
            }

            ApplyThrottle(fwd, back, emergency);
        }

        void ApplyThrottle(bool fwd, bool back, bool emergency)
        {
            float decel = brakeDecel * (emergency ? emergencyMultiplier : 1f);

            if (emergency || back)
                speed = Mathf.MoveTowards(speed, 0f, decel * Time.deltaTime);
            else if (fwd)
                speed = Mathf.MoveTowards(speed, maxSpeed, acceleration * Time.deltaTime);
            else
                speed = Mathf.MoveTowards(speed, 0f, coastFriction * Time.deltaTime);
        }

        void Drive(double at)
        {
            for (int i = 0; i < cars.Count; i++)
            {
                var car = cars[i];
                double s = at - car.offset;

                if (s < 0 || !TrySampleRoute(s, out var pos, out var fwd))
                {
                    if (car.transform.gameObject.activeSelf)
                        car.transform.gameObject.SetActive(false);
                    continue;
                }

                if (!car.transform.gameObject.activeSelf)
                    car.transform.gameObject.SetActive(true);

                // 让模型底部（车轮）落在轨道线上，而不是让原点贴上去，
                // 否则车体整体悬空一截
                car.transform.position = new Vector3(pos.x,
                                                     pos.y - car.bottomOffset + verticalOffset,
                                                     pos.z);

                // 机车朝向是相机和玩家朝向的基准，每帧更新
                if (i == 0)
                {
                    MeasLocoJump(car.transform.position, car.transform.rotation);

                    Heading = fwd;
                }

                // 只把「编组方向」从初始方向转到轨道切线，
                // 保留模型自己的导入修正，所以车不会躺倒也不会倒着跑
                Quaternion alignTo = Quaternion.LookRotation(fwd, Vector3.up);
                Quaternion delta = alignTo * Quaternion.Inverse(alignFrom);
                car.transform.rotation = delta * car.baseRotation;
            }
        }

        /// <summary>
        /// 把路线里程解析成世界位置和切线。
        ///
        /// 每节车厢各自调一次，所以车列跨骑道岔时前后车会落在不同分支上，
        /// 不需要任何"转辙器在车底下被切换"的处理。
        /// </summary>
        bool TrySampleRoute(double routeDistance, out Vector3 pos, out Vector3 fwd)
        {
            pos = Vector3.zero;
            fwd = Vector3.forward;

            if (!route.Resolve(routeDistance, out int branchId, out double arc))
                return false;

            TrackStream stream = branchId == 0
                ? track
                : branchManager != null ? branchManager.GetStream(branchId) : null;

            if (stream == null) return false;

            return stream.TrySample(arc, out pos, out fwd);
        }

        int measFrames;
        Vector3 prevLocoPos;
        Quaternion prevLocoRot;
        bool hasPrevLoco;

        /// <summary>
        /// 机车跳变监视。只报「超出当帧正常位移」的部分——
        /// 全速时每帧本来就走 speed*dt 米，那不是跳变。
        /// </summary>
        void MeasLocoJump(Vector3 pos, Quaternion rot)
        {
            if (!hasPrevLoco)
            {
                prevLocoPos = pos;
                prevLocoRot = rot;
                hasPrevLoco = true;
                return;
            }

            float moved = Vector3.Distance(prevLocoPos, pos);
            float expected = Mathf.Abs(speed) * Time.deltaTime;
            float excess = moved - expected;

            float rotJump = Quaternion.Angle(prevLocoRot, rot);

            if (measFrames < 400 && (excess > 0.05f || rotJump > 0.5f))
            {
                measFrames++;

                Debug.Log($"[MeasJump] f={Time.frameCount} " +
                          $"位移={moved:F3}m 预期={expected:F3}m 超出={excess:F3}m " +
                          $"旋转跳变={rotJump:F2}° speed={speed:F1}m/s " +
                          $"branch={route.LastBranchId}");
            }

            prevLocoPos = pos;
            prevLocoRot = rot;
        }

        /// <summary>联机用：直接设定列车里程。</summary>
        public void SetDistance(double d)
        {
            distance = d;
        }
    }
}
