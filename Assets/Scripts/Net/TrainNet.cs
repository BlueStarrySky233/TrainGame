using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace BrokenTracks.Net
{
    /// <summary>
    /// 路线里的一段。和 TrainRoute.Segment 一一对应。
    ///
    /// entryDistance 是锁存那一刻的路线里程，客户端等渲染里程走到这里
    /// 才把这—段接进自己的 route，所以客户端永远不会「提前」换线。
    /// </summary>
    public struct RouteSegment : INetworkSerializable, System.IEquatable<RouteSegment>
    {
        public int branchId;
        public double entryDistance;
        public double entryArc;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref branchId);
            serializer.SerializeValue(ref entryDistance);
            serializer.SerializeValue(ref entryArc);
        }

        public bool Equals(RouteSegment other) =>
            branchId == other.branchId &&
            entryDistance.Equals(other.entryDistance) &&
            entryArc.Equals(other.entryArc);

        public override string ToString() =>
            $"branch={branchId} @{entryDistance:F1} arc={entryArc:F1}";
    }

    /// <summary>
    /// 列车的网络状态。服务器写，客户端读。
    ///
    /// 只同步里程、速度、和路线追加这三样。车厢位置每台机器自己用
    /// (Distance + Route + 每节车偏移) 算出来，永不同步 transform。
    ///
    /// 客户端不是直接跟随最新值，而是落后 interpolationDelay 再渲染——
    /// 这样服务器在道岔处做的锁存一定能先到客户端，
    /// 客户端不会因为「列车已经开过道岔但选择还没收到」而走错线。
    /// </summary>
    public class TrainNet : NetworkBehaviour
    {
        public static TrainNet Instance { get; private set; }

        [SerializeField] TrainDriver driver;

        readonly NetworkVariable<double> netDistance = new NetworkVariable<double>(
            0.0,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        readonly NetworkVariable<float> netSpeed = new NetworkVariable<float>(
            0f,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        /// <summary>
        /// 路线追加日志。服务器每锁存一个道岔就 Add 一段。
        /// NetworkList 会自动把完整历史发给后连上的客户端，
        /// 也会在追加时推增量，不需要额外写同步逻辑。
        /// </summary>
        readonly NetworkList<RouteSegment> netRoute = new NetworkList<RouteSegment>(
            null,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        // ── 驾驶权 ──

        /// <summary>
        /// 现在谁在开这列车（clientId，-1 表示驾驶座空着）。
        /// 服务器写。只有这个 clientId 发来的油门输入才会被采用。
        /// </summary>
        readonly NetworkVariable<int> netDriverClient = new NetworkVariable<int>(
            -1,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        /// <summary>引擎状态，对应 TrainCab.EngineState 的整数值。</summary>
        readonly NetworkVariable<int> netEngineState = new NetworkVariable<int>(
            0,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        /// <summary>
        /// 暂停位掩码：每个 clientId 占一位，置位表示这个人已经暂停。
        /// 所有人都置位时世界才停。
        /// </summary>
        readonly NetworkVariable<int> netPausedMask = new NetworkVariable<int>(
            0,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        public bool IsPaused { get; private set; }
        public bool IsLocalPaused { get; private set; }

        /// <summary>暂停位掩码的原始值，调试用。</summary>
        public int PausedMask => netPausedMask.Value;

        /// <summary>服务器收到的、来自客户端驾驶员的输入。</summary>
        float remoteFwd;
        float remoteBack;
        float remoteEmergency;
        bool remoteHasInput;

        public int DriverClientId => netDriverClient.Value;

        /// <summary>本机是不是这台车的驾驶员。</summary>
        public bool IsLocalDriver
        {
            get
            {
                if (!IsSpawned) return false;

                var nm = NetworkManager;
                if (nm == null) return false;

                int d = netDriverClient.Value;

                return d >= 0 && (ulong)d == nm.LocalClientId;
            }
        }

        /// <summary>有没有驾驶座占用者（不管是不是本机）。</summary>
        public bool HasDriver => netDriverClient.Value >= 0;

        public int EngineStateClient => netEngineState.Value;

        public bool RemoteForward => remoteFwd > 0.5f;
        public bool RemoteBack => remoteBack > 0.5f;
        public bool RemoteEmergency => remoteEmergency > 0.5f;
        public bool RemoteHasInput => remoteHasInput;

        struct Sample
        {
            public float time;
            public double distance;
        }

        readonly List<Sample> history = new List<Sample>(32);

        /// <summary>客户端收到但还没到里程的路线段。</summary>
        readonly List<RouteSegment> pendingRoute = new List<RouteSegment>(8);

        // ── 失步检测 ──

        const string HashRequestMessage = "bt.hash.req";
        const string HashReplyMessage = "bt.hash.reply";

        /// <summary>客户端驾驶员 → 服务器：这一帧的油门输入。</summary>
        const string DriverInputMessage = "bt.input";

        /// <summary>客户端 → 服务器：我坐上/离开了驾驶座。</summary>
        const string SeatClaimMessage = "bt.seat";

        /// <summary>客户端 → 服务器：我按了一扇门。</summary>
        const string DoorRequestMessage = "bt.door.req";

        /// <summary>服务器 → 全部：某扇门现在是什么状态、开向哪边。</summary>
        const string DoorStateMessage = "bt.door.state";

        /// <summary>客户端 → 服务器：我暂停/取消暂停了。</summary>
        const string PauseMessage = "bt.pause";

        struct HashCheckpoint
        {
            public double distance;
            public uint hash;
        }

        /// <summary>服务器算过的里程碑哈希，等客户端回答时拿来比。</summary>
        readonly List<HashCheckpoint> serverCheckpoints = new List<HashCheckpoint>(16);

        /// <summary>客户端收到、但还没走到那个里程的里程碑。</summary>
        readonly List<double> clientMilestones = new List<double>(8);

        double nextHashMilestone;
        float checkInterval = 200f;
        int chunkWindow = 8;

        float interpolationDelay = 0.12f;

        /// <summary>这条会话有没有网络在跑。没有就是单人，一切照旧。</summary>
        public bool IsActive => IsSpawned;

        /// <summary>服务器最新的里程。客户端用它来决定往前铺多远。</summary>
        public double ServerDistance => netDistance.Value;

        /// <summary>服务器最新的速度。</summary>
        public float ServerSpeed => netSpeed.Value;

        /// <summary>客户端渲染用的里程：落后于服务器一个 interpolationDelay。</summary>
        public double ClientDistance { get; private set; }

        public float InterpolationDelay => interpolationDelay;

        /// <summary>还没应用的路线段数量。</summary>
        public int PendingRouteCount => pendingRoute.Count;

        public override void OnNetworkSpawn()
        {
            Instance = this;

            if (driver == null)
                driver = FindFirstObjectByType<TrainDriver>();

            var s = NetSettings.Load();
            interpolationDelay = s != null ? Mathf.Max(0f, s.interpolationDelay) : 0.12f;

            checkInterval = s != null ? Mathf.Max(20f, s.desyncCheckInterval) : 200f;
            chunkWindow = s != null ? Mathf.Max(1, s.desyncChunkWindow) : 8;

            nextHashMilestone = checkInterval;
            serverCheckpoints.Clear();
            clientMilestones.Clear();

            history.Clear();
            history.Add(new Sample { time = Time.time, distance = netDistance.Value });

            ClientDistance = netDistance.Value;

            netDistance.OnValueChanged += OnDistanceChanged;

            pendingRoute.Clear();
            netRoute.OnListChanged += OnRouteChanged;

            netPausedMask.OnValueChanged += OnPausedMaskChanged;
            RefreshPaused(true);

            var cm = NetworkManager != null ? NetworkManager.CustomMessagingManager : null;

            if (cm != null)
            {
                cm.UnregisterNamedMessageHandler(HashRequestMessage);
                cm.RegisterNamedMessageHandler(HashRequestMessage, OnHashRequest);

                cm.UnregisterNamedMessageHandler(HashReplyMessage);
                cm.RegisterNamedMessageHandler(HashReplyMessage, OnHashReply);

                cm.UnregisterNamedMessageHandler(DriverInputMessage);
                cm.RegisterNamedMessageHandler(DriverInputMessage, OnDriverInput);

                cm.UnregisterNamedMessageHandler(SeatClaimMessage);
                cm.RegisterNamedMessageHandler(SeatClaimMessage, OnSeatClaim);

                cm.UnregisterNamedMessageHandler(DoorRequestMessage);
                cm.RegisterNamedMessageHandler(DoorRequestMessage, OnDoorRequest);

                cm.UnregisterNamedMessageHandler(DoorStateMessage);
                cm.RegisterNamedMessageHandler(DoorStateMessage, OnDoorState);

                cm.UnregisterNamedMessageHandler(PauseMessage);
                cm.RegisterNamedMessageHandler(PauseMessage, OnPauseRequest);
            }

            Debug.Log($"[TrainNet] 已生成：server={IsServer} 插值延迟={interpolationDelay * 1000f:F0}ms " +
                      $"路线段={netRoute.Count} 失步检测间隔={checkInterval:F0}m");
        }

        public override void OnNetworkDespawn()
        {
            netDistance.OnValueChanged -= OnDistanceChanged;
            netRoute.OnListChanged -= OnRouteChanged;
            netPausedMask.OnValueChanged -= OnPausedMaskChanged;

            var cm = NetworkManager != null ? NetworkManager.CustomMessagingManager : null;

            if (cm != null)
            {
                cm.UnregisterNamedMessageHandler(HashRequestMessage);
                cm.UnregisterNamedMessageHandler(HashReplyMessage);
                cm.UnregisterNamedMessageHandler(DriverInputMessage);
                cm.UnregisterNamedMessageHandler(SeatClaimMessage);
                cm.UnregisterNamedMessageHandler(DoorRequestMessage);
                cm.UnregisterNamedMessageHandler(DoorStateMessage);
                cm.UnregisterNamedMessageHandler(PauseMessage);
            }

            // 退出会话时一定要把时间放回去，
            // 否则下次进游戏整个场景是冻住的
            Time.timeScale = 1f;

            serverCheckpoints.Clear();
            clientMilestones.Clear();

            if (Instance == this) Instance = null;
        }

        void OnDistanceChanged(double previous, double current)
        {
            history.Add(new Sample { time = Time.time, distance = current });

            // 缓冲太长说明对端停了，清掉旧的避免越积越多
            if (history.Count > 120) history.RemoveRange(0, history.Count - 60);
        }

        void OnRouteChanged(NetworkListEvent<RouteSegment> ev)
        {
            if (IsServer) return;

            switch (ev.Type)
            {
                case NetworkListEvent<RouteSegment>.EventType.Add:
                case NetworkListEvent<RouteSegment>.EventType.Insert:
                    pendingRoute.Add(ev.Value);
                    break;

                case NetworkListEvent<RouteSegment>.EventType.Clear:
                    pendingRoute.Clear();
                    break;
            }
        }

        /// <summary>
        /// 取一个「渲染里程已经走到」的路线段。
        /// 队列里最早的段如果还没到位置就返回 false，保持顺序。
        /// </summary>
        public bool TryDequeueRouteSegment(double renderDistance, out RouteSegment segment)
        {
            segment = default;

            if (pendingRoute.Count == 0) return false;

            var head = pendingRoute[0];

            if (head.entryDistance > renderDistance) return false;

            segment = head;
            pendingRoute.RemoveAt(0);

            return true;
        }

        /// <summary>
        /// 客户端已经越过某个路线段、但那段还没被应用。
        /// 正常情况不该发生；发生说明消息迟到，调用方应该报出来而不是猜。
        /// </summary>
        public bool HasLateRouteSegment(double renderDistance) =>
            pendingRoute.Count > 0 && pendingRoute[0].entryDistance <= renderDistance;

        void Update()
        {
            if (!IsSpawned) return;

            if (IsServer) TickServerHash();
            else
            {
                TickClientInterpolation();
                TickClientHash();
            }
        }

        // ── 失步检测：服务器 ──

        /// <summary>
        /// 每走过一个里程碑，服务器算一次自己的哈希并请客户端在同一个里程上算一次。
        /// 用「限定里程」的哈希，双方算的都是同一个共同区间。
        /// </summary>
        void TickServerHash()
        {
            if (driver == null) return;

            var track = driver.Track;
            var branches = driver.Branches;

            if (track == null) return;

            double now = netDistance.Value;

            while (now >= nextHashMilestone)
            {
                double milestone = nextHashMilestone;

                uint hash = WorldHash.ComputeAt(track, branches, chunkWindow, milestone);

                serverCheckpoints.Add(new HashCheckpoint { distance = milestone, hash = hash });

                // 只留最近 32 个，防止长跑时无限增长
                if (serverCheckpoints.Count > 32)
                    serverCheckpoints.RemoveRange(0, serverCheckpoints.Count - 32);

                BroadcastHashRequest(milestone);

                Debug.Log($"[WorldHash] 里程碑 {milestone:F0}m 本机哈希 {WorldHash.ToHex(hash)}，" +
                          "已请客户端比对");

                nextHashMilestone += checkInterval;
            }
        }

        void BroadcastHashRequest(double milestone)
        {
            var cm = NetworkManager != null ? NetworkManager.CustomMessagingManager : null;
            if (cm == null) return;

            var ids = NetworkManager.ConnectedClientsIds;

            for (int i = 0; i < ids.Count; i++)
            {
                ulong target = ids[i];
                if (target == NetworkManager.LocalClientId) continue;

                using (var w = new FastBufferWriter(16, Unity.Collections.Allocator.Temp))
                {
                    w.WriteValueSafe(milestone);

                    cm.SendNamedMessage(HashRequestMessage, target, w,
                                        NetworkDelivery.ReliableSequenced);
                }
            }
        }

        void OnHashReply(ulong senderClientId, FastBufferReader reader)
        {
            reader.ReadValueSafe(out double milestone);
            reader.ReadValueSafe(out uint clientHash);

            if (!IsServer) return;

            for (int i = 0; i < serverCheckpoints.Count; i++)
            {
                var cp = serverCheckpoints[i];

                if (!Mathf.Approximately((float)cp.distance, (float)milestone)) continue;

                if (cp.hash == clientHash)
                {
                    Debug.Log($"[WorldHash] ✓ client {senderClientId} 在 {milestone:F0}m 一致 " +
                              $"({WorldHash.ToHex(clientHash)})");
                }
                else
                {
                    Debug.LogError($"[WorldHash] ✗ 失步！client {senderClientId} 在 {milestone:F0}m " +
                                   $"主机 {WorldHash.ToHex(cp.hash)} / 客户端 {WorldHash.ToHex(clientHash)}");
                }

                return;
            }

            Debug.LogWarning($"[WorldHash] client {senderClientId} 回了一个没记录的里程碑 " +
                             $"{milestone:F0}m，主机已经清掉那条缓存");
        }

        // ── 失步检测：客户端 ──

        void OnHashRequest(ulong senderClientId, FastBufferReader reader)
        {
            reader.ReadValueSafe(out double milestone);

            if (IsServer) return;

            clientMilestones.Add(milestone);
        }

        /// <summary>渲染里程走到里程碑就把哈希算出来回给主机。</summary>
        void TickClientHash()
        {
            if (driver == null || clientMilestones.Count == 0) return;

            var track = driver.Track;
            var branches = driver.Branches;

            if (track == null) return;

            for (int i = clientMilestones.Count - 1; i >= 0; i--)
            {
                double milestone = clientMilestones[i];

                if (milestone > ClientDistance) continue;

                clientMilestones.RemoveAt(i);

                uint hash = WorldHash.ComputeAt(track, branches, chunkWindow, milestone);

                SendHashReply(milestone, hash);
            }
        }

        void SendHashReply(double milestone, uint hash)
        {
            var cm = NetworkManager != null ? NetworkManager.CustomMessagingManager : null;
            if (cm == null) return;

            using (var w = new FastBufferWriter(24, Unity.Collections.Allocator.Temp))
            {
                w.WriteValueSafe(milestone);
                w.WriteValueSafe(hash);

                cm.SendNamedMessage(HashReplyMessage, NetworkManager.ServerClientId, w,
                                    NetworkDelivery.ReliableSequenced);
            }

            Debug.Log($"[WorldHash] 本机在 {milestone:F0}m 的哈希 {WorldHash.ToHex(hash)} 已上报");
        }

        /// <summary>
        /// 取「当前时间减去延迟」那一刻的里程。
        /// 两个采样之间线性插值，远端离得远就直接用最新值。
        /// </summary>
        void TickClientInterpolation()
        {
            if (history.Count == 0)
            {
                ClientDistance = netDistance.Value;
                return;
            }

            float target = Time.time - interpolationDelay;

            // 丢掉已经过期的采样，但至少留两个用于插值
            while (history.Count > 2 && history[1].time <= target)
                history.RemoveAt(0);

            if (history.Count >= 2 && target >= history[0].time && target <= history[1].time)
            {
                var a = history[0];
                var b = history[1];

                double span = b.time - a.time;

                if (span > 0.0001)
                {
                    double t = (target - a.time) / span;

                    ClientDistance = a.distance + (b.distance - a.distance) * Mathf.Clamp01((float)t);
                    return;
                }
            }

            // 还没凑够两个采样，或者目标时间已经超过最后一个采样
            ClientDistance = history[history.Count - 1].distance;
        }

        /// <summary>服务器每帧把模拟结果推上来。</summary>
        public void PushServerState(double distance, float speed)
        {
            if (!IsServer) return;

            netDistance.Value = distance;
            netSpeed.Value = speed;
        }

        /// <summary>
        /// 服务器锁存了一个道岔，把这一段记进路线日志。
        /// 客户端会在渲染里程到达 entryDistance 时重放同一个 Append。
        /// </summary>
        public void PublishRouteSegment(int branchId, double atDistance, double branchArc)
        {
            if (!IsServer) return;
            if (!IsSpawned) return;

            netRoute.Add(new RouteSegment
            {
                branchId = branchId,
                entryDistance = atDistance,
                entryArc = branchArc,
            });

            Debug.Log($"[TrainNet] 路线追加 branch={branchId} @{atDistance:F1}m arc={branchArc:F1}" +
                      $"（共 {netRoute.Count} 段）");
        }

        // ── 驾驶权 ──

        /// <summary>
        /// 服务器设定现在谁在开。传 -1 表示驾驶座空了。
        /// 换人的时候把旧的输入清掉，否则新驾驶员下车后车还会按旧油门跑。
        /// </summary>
        public void SetDriverClient(int clientId)
        {
            if (!IsServer) return;
            if (netDriverClient.Value == clientId) return;

            int previous = netDriverClient.Value;

            netDriverClient.Value = clientId;

            remoteHasInput = false;
            remoteFwd = 0f;
            remoteBack = 0f;
            remoteEmergency = 0f;

            Debug.Log($"[TrainNet] 驾驶员 {(previous >= 0 ? previous.ToString() : "无")} → " +
                      $"{(clientId >= 0 ? clientId.ToString() : "无")}");
        }

        /// <summary>服务器写引擎状态。</summary>
        public void PublishEngineState(int state)
        {
            if (!IsServer) return;
            if (netEngineState.Value == state) return;

            netEngineState.Value = state;
        }

        // ── 暂停 ──

        void OnPausedMaskChanged(int previous, int current) => RefreshPaused();

        /// <summary>
        /// 重算「是不是所有人都暂停了」，并按结果停/放本地时间。
        ///
        /// 用 Time.timeScale 停：所有用 deltaTime 的东西（列车推进、动画、粒子）
        /// 跟着一起停，不需要给每个系统都加暂停判断。
        /// 网络消息不依赖 timeScale，所以暂停期间仍能收到别人的取消暂停。
        /// </summary>
        void RefreshPaused(bool force = false)
        {
            var nm = NetworkManager;
            if (nm == null) return;

            var ids = nm.ConnectedClientsIds;
            int mask = netPausedMask.Value;

            bool allPaused = ids.Count > 0;

            for (int i = 0; i < ids.Count; i++)
            {
                int bit = 1 << (int)ids[i];

                if ((mask & bit) == 0) { allPaused = false; break; }
            }

            bool localPaused = (mask & (1 << (int)nm.LocalClientId)) != 0;

            if (!force && localPaused == IsLocalPaused && allPaused == IsPaused) return;

            IsLocalPaused = localPaused;
            IsPaused = allPaused;

            Time.timeScale = allPaused ? 0f : 1f;

            Debug.Log($"[TrainNet] 暂停状态：本机={localPaused} 全员={allPaused} " +
                      $"掩码={mask:X} 时间缩放={Time.timeScale}");
        }

        /// <summary>本机暂停/取消暂停。</summary>
        public void ToggleLocalPause()
        {
            if (!IsSpawned) return;

            var nm = NetworkManager;
            if (nm == null) return;

            int bit = 1 << (int)nm.LocalClientId;

            if (IsServer)
            {
                netPausedMask.Value ^= bit;
                return;
            }

            var cm = nm.CustomMessagingManager;
            if (cm == null) return;

            using (var w = new FastBufferWriter(8, Unity.Collections.Allocator.Temp))
            {
                cm.SendNamedMessage(PauseMessage, NetworkManager.ServerClientId, w,
                                    NetworkDelivery.ReliableSequenced);
            }
        }

        /// <summary>客户端请求切换自己的暂停位，服务器翻转对应那一位。</summary>
        void OnPauseRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (!IsServer) return;

            netPausedMask.Value ^= 1 << (int)senderClientId;
        }

        /// <summary>有玩家离开时，把他的暂停位清掉，否则世界会永远停在暂停状态。</summary>
        public void ClearPauseBit(int clientId)
        {
            if (!IsServer) return;

            int bit = 1 << clientId;

            if ((netPausedMask.Value & bit) == 0) return;

            netPausedMask.Value &= ~bit;
        }

        /// <summary>
        /// 客户端驾驶员把这一帧的油门输入发给服务器。
        /// 不是驾驶员的话发出去也会被服务器丢掉。
        /// </summary>
        public void SendDriverInput(bool forward, bool back, bool emergency)
        {
            if (!IsSpawned || IsServer) return;

            var cm = NetworkManager.CustomMessagingManager;
            if (cm == null) return;

            using (var w = new FastBufferWriter(16, Unity.Collections.Allocator.Temp))
            {
                w.WriteValueSafe(forward);
                w.WriteValueSafe(back);
                w.WriteValueSafe(emergency);

                // 输入是每帧都在变的连续量，丢了就等下一帧，
                // 用不可靠反而更合适——迟到的一帧输入比丢包更糟
                cm.SendNamedMessage(DriverInputMessage, NetworkManager.ServerClientId, w,
                                    NetworkDelivery.UnreliableSequenced);
            }
        }

        void OnDriverInput(ulong senderClientId, FastBufferReader reader)
        {
            reader.ReadValueSafe(out bool forward);
            reader.ReadValueSafe(out bool back);
            reader.ReadValueSafe(out bool emergency);

            if (!IsServer) return;

            // 只有当前驾驶员发来的输入才作数。
            // 别人按 W 不应该让车动起来
            if ((int)senderClientId != netDriverClient.Value) return;

            remoteFwd = forward ? 1f : 0f;
            remoteBack = back ? 1f : 0f;
            remoteEmergency = emergency ? 1f : 0f;
            remoteHasInput = true;
        }

        /// <summary>
        /// 本机坐上了驾驶座 / 离开了驾驶座。
        /// 服务器直接改，客户端发消息请服务器改。
        ///
        /// 服务器是唯一仲裁者：谁先占上算谁的，
        /// 已经在开车的人不会因为别人也坐下就被顶掉。
        /// </summary>
        public void ClaimDriverSeat(bool occupied)
        {
            if (!IsSpawned) return;

            if (IsServer)
            {
                var nm = NetworkManager;
                if (nm == null) return;

                if (occupied) SetDriverClient((int)nm.LocalClientId);
                else if (netDriverClient.Value == (int)nm.LocalClientId) SetDriverClient(-1);

                return;
            }

            var cm = NetworkManager != null ? NetworkManager.CustomMessagingManager : null;
            if (cm == null) return;

            using (var w = new FastBufferWriter(8, Unity.Collections.Allocator.Temp))
            {
                w.WriteValueSafe(occupied);

                cm.SendNamedMessage(SeatClaimMessage, NetworkManager.ServerClientId, w,
                                    NetworkDelivery.ReliableSequenced);
            }
        }

        void OnSeatClaim(ulong senderClientId, FastBufferReader reader)
        {
            reader.ReadValueSafe(out bool occupied);

            if (!IsServer) return;

            if (occupied)
            {
                // 已经有人在开了就让先来的继续，后来的这次不算
                if (netDriverClient.Value >= 0 && netDriverClient.Value != (int)senderClientId)
                {
                    Debug.Log($"[TrainNet] client {senderClientId} 想坐驾驶座，但 " +
                              $"client {netDriverClient.Value} 已经在开，忽略");

                    return;
                }

                SetDriverClient((int)senderClientId);
            }
            else if (netDriverClient.Value == (int)senderClientId)
            {
                // 站起时按单人规则处理：油门归零、按设置决定是否自动制动。
                // 断开连接走的也是这条路径
                SetDriverClient(-1);
            }
        }

        // ── 门 ──

        /// <summary>
        /// 按了一扇门。
        ///
        /// 主机自己按：直接执行并广播。
        /// 客户端按：发请求给服务器，由它执行并广播。
        ///
        /// 两边都必须走服务器执行，否则 autoDoorDirection 会让
        /// 不同机器算出相反的开门方向。
        /// </summary>
        public void RequestDoorToggle(int doorId)
        {
            if (!IsSpawned) return;

            if (IsServer)
            {
                var pc = FindFirstObjectByType<PlayerController>(FindObjectsInactive.Include);

                // 主机自己按的，没有发送者，日志里用 MaxValue 表示本机
                ServerToggleDoor(doorId, pc != null ? pc.transform.position : (Vector3?)null,
                                 ulong.MaxValue);
                return;
            }

            var cm = NetworkManager != null ? NetworkManager.CustomMessagingManager : null;
            if (cm == null) return;

            // 把自己站在哪也带上：开门方向取决于按门的人在哪一侧，
            // 服务器没有这个位置就只能瞎猜
            Vector3 pos = GetLocalPlayerPosition();

            using (var w = new FastBufferWriter(24, Unity.Collections.Allocator.Temp))
            {
                w.WriteValueSafe(doorId);
                w.WriteValueSafe(pos);

                cm.SendNamedMessage(DoorRequestMessage, NetworkManager.ServerClientId, w,
                                    NetworkDelivery.ReliableSequenced);
            }
        }

        Vector3 GetLocalPlayerPosition()
        {
            var pc = FindFirstObjectByType<PlayerController>(FindObjectsInactive.Include);

            return pc != null ? pc.transform.position : Vector3.zero;
        }

        /// <summary>服务器执行一次开关并广播。requesterPos 为空时用固定方向。</summary>
        void ServerToggleDoor(int doorId, Vector3? requesterPos, ulong senderClientId)
        {
            if (!IsServer) return;

            var door = DoorInteraction.FindById(doorId);

            if (door == null)
            {
                Debug.LogWarning($"[TrainNet] 门 {doorId} 在本机不存在" +
                                 $"（请求者 {senderClientId}）");
                return;
            }

            float sign = requesterPos.HasValue
                ? door.ComputeSignFor(requesterPos.Value)
                : 1f;

            door.ApplyToggle(sign);

            BroadcastDoorState(doorId, door.IsOpen, sign);
        }

        void OnDoorRequest(ulong senderClientId, FastBufferReader reader)
        {
            reader.ReadValueSafe(out int doorId);
            reader.ReadValueSafe(out Vector3 requesterPos);

            if (!IsServer) return;

            ServerToggleDoor(doorId, requesterPos, senderClientId);
        }

        /// <summary>服务器把门的新状态发给所有人，包括发起请求的那个人。</summary>
        void BroadcastDoorState(int doorId, bool open, float sign)
        {
            if (!IsServer) return;

            var cm = NetworkManager != null ? NetworkManager.CustomMessagingManager : null;
            if (cm == null) return;

            var ids = NetworkManager.ConnectedClientsIds;

            for (int i = 0; i < ids.Count; i++)
            {
                ulong target = ids[i];

                if (target == NetworkManager.LocalClientId) continue;

                using (var w = new FastBufferWriter(16, Unity.Collections.Allocator.Temp))
                {
                    w.WriteValueSafe(doorId);
                    w.WriteValueSafe(open);
                    w.WriteValueSafe(sign);

                    // 门状态必须可靠：丢了之后门会永远停在错误状态
                    cm.SendNamedMessage(DoorStateMessage, target, w,
                                        NetworkDelivery.ReliableSequenced);
                }
            }

            Debug.Log($"[TrainNet] 门 {doorId} → {(open ? "开" : "关")}");
        }

        void OnDoorState(ulong senderClientId, FastBufferReader reader)
        {
            reader.ReadValueSafe(out int doorId);
            reader.ReadValueSafe(out bool open);
            reader.ReadValueSafe(out float sign);

            if (IsServer) return;

            var door = DoorInteraction.FindById(doorId);

            if (door == null)
            {
                Debug.LogWarning($"[TrainNet] 收到门 {doorId} 的状态，但本机找不到这扇门。" +
                                 "检查两台机器的车厢结构是否一致");
                return;
            }

            // 已经在这个状态上就别重复播动画
            if (door.IsOpen == open) return;

            door.ApplyToggle(sign);
        }
    }
}
