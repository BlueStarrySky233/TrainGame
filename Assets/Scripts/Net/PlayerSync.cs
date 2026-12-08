using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace BrokenTracks.Net
{
    /// <summary>
    /// 玩家同步。
    ///
    /// 本地玩家继续照常跑它自己的 CharacterController、TrainRider、动画——
    /// 这个脚本只是把「我在哪、我在干什么」发布出去，不改任何本地行为。
    ///
    /// 远程玩家由一个本地实例化的头像表示：没有 CharacterController、没有相机、
    /// 没有输入、没有碰撞体，位置完全由收到的车厢局部姿态决定。
    ///
    /// 头像不进 NetworkPrefabs：姿态是每帧一条的小消息，
    /// 用 NetworkObject 反而要养一个完整的同步实体，不划算。
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class PlayerSync : MonoBehaviour
    {
        [Header("本地玩家（留空自动找）")]
        [SerializeField] Transform localPlayerRoot;
        [SerializeField] TrainRider rider;
        [SerializeField] PlayerLocomotionState locomotion;
        [SerializeField] Animator localAnimator;
        [SerializeField] CameraController localCamera;

        [Header("远程头像")]
        [Tooltip("由 PlayerAvatarBuilder 生成的预制体")]
        [SerializeField] GameObject avatarPrefab;

        [Header("同步频率")]
        [Tooltip("每秒发多少条姿态。25 够用，再高只是浪费带宽")]
        [SerializeField] float sendRate = 25f;

        [Header("平滑")]
        [Tooltip("远程头像位置/朝向的跟随速度。越大越硬")]
        [SerializeField] float followSharpness = 18f;

        [Tooltip("动画参数向目标值靠拢的速度")]
        [SerializeField] float animSharpness = 14f;

        const string Message = "bt.player";

        class RemoteAvatar
        {
            public GameObject go;
            public Animator animator;
            public Transform t;

            // ── 姿态：只存局部量，世界位置每帧现算 ──
            //
            // 不能存算好的世界坐标：消息 25Hz 才来一次，
            // 两次消息之间车厢一直在前进，存下来的世界位置会立刻变旧，
            // 头像被拉向一个越来越落后的点。必须每帧用它当下所在的
            // 车厢变换重新换算。

            public int carId = -1;
            public Vector3 localPos;
            public float localYaw;
            public Vector3 worldPos;      // 只在不在车上时使用
            public bool hasValidPose;     // 有没有拿到过任何有效姿态

            public bool initialized;
            public float yaw;

            public float moveX, moveZ, speed, pitch, velocityY;
            public bool seated, grounded;

            public int lastEventCounter;
            public ulong lastSeenTime;

            /// <summary>车厢解析不出来时保持最后姿态，但不静默——计数后报一次。</summary>
            public int unresolvedCarFrames;
        }

        readonly Dictionary<ulong, RemoteAvatar> remotes = new Dictionary<ulong, RemoteAvatar>();

        // 复用的哈希，避免每次 SetFloat 拼字符串
        static readonly int HashSpeed = Animator.StringToHash("Speed");
        static readonly int HashVelocityX = Animator.StringToHash("VelocityX");
        static readonly int HashVelocityY = Animator.StringToHash("VelocityY");
        static readonly int HashVelocityZ = Animator.StringToHash("VelocityZ");
        static readonly int HashGrounded = Animator.StringToHash("IsGrounded");
        static readonly int HashSitting = Animator.StringToHash("Sitting");
        static readonly int HashJump = Animator.StringToHash("Jump");

        bool networked;
        bool isClientOnly;
        ulong localClientId;

        float sendTimer;
        int eventCounter;
        byte pendingEvent;
        Vector3 lastWorldPos;
        bool hasLastWorld;

        void Awake() => ResolveRefs();

        void Start()
        {
            var nm = NetworkManager.Singleton;

            networked = nm != null && nm.IsListening;
            isClientOnly = networked && nm.IsClient && !nm.IsServer;

            if (networked)
            {
                localClientId = nm.LocalClientId;
                Register();
            }

            if (localPlayerRoot != null) lastWorldPos = localPlayerRoot.position;
        }

        void OnDestroy() => Unregister();

        void ResolveRefs()
        {
            if (rider == null) rider = FindFirstObjectByType<TrainRider>(FindObjectsInactive.Include);

            if (locomotion == null)
                locomotion = FindFirstObjectByType<PlayerLocomotionState>(FindObjectsInactive.Include);

            if (localPlayerRoot == null && locomotion != null)
                localPlayerRoot = locomotion.transform;

            if (localPlayerRoot == null)
            {
                var pc = FindFirstObjectByType<PlayerController>(FindObjectsInactive.Include);
                if (pc != null) localPlayerRoot = pc.transform;
            }

            if (localAnimator == null && localPlayerRoot != null)
                localAnimator = localPlayerRoot.GetComponentInChildren<Animator>(true);

            if (localController == null && localPlayerRoot != null)
                localController = localPlayerRoot.GetComponentInChildren<PlayerController>(true);

            if (localCamera == null && localPlayerRoot != null)
                localCamera = localPlayerRoot.GetComponentInChildren<CameraController>(true);
        }

        void Register()
        {
            var cm = NetworkManager.Singleton != null
                ? NetworkManager.Singleton.CustomMessagingManager
                : null;

            if (cm == null) return;

            cm.UnregisterNamedMessageHandler(Message);
            cm.RegisterNamedMessageHandler(Message, OnPlayerMessage);
        }

        void Unregister()
        {
            var cm = NetworkManager.Singleton != null
                ? NetworkManager.Singleton.CustomMessagingManager
                : null;

            if (cm != null) cm.UnregisterNamedMessageHandler(Message);

            foreach (var kv in remotes)
            {
                if (kv.Value?.go != null) Destroy(kv.Value.go);
            }

            remotes.Clear();
        }

        // ── 发布本地状态 ──

        void Update()
        {
            if (!networked) return;

            sendTimer -= Time.deltaTime;

            if (sendTimer <= 0f)
            {
                sendTimer = 1f / Mathf.Max(1f, sendRate);
                SendState();
            }

            CullStaleAvatars();
        }

        /// <summary>
        /// 远程头像的定位放在 LateUpdate：这一帧列车已经把车厢摆到位了，
        /// 用它当下的变换换算头像位置才不会差一帧。放在 Update 里
        /// 会用到上一帧的车厢姿态，高速时就是可见的落后。
        /// </summary>
        void LateUpdate()
        {
            if (!networked) return;

            TickRemoteAvatars();
        }

        /// <summary>把本地玩家的状态打包成一条消息发出去。</summary>
        void SendState()
        {
            if (localPlayerRoot == null) return;

            var cm = NetworkManager.Singleton != null
                ? NetworkManager.Singleton.CustomMessagingManager
                : null;

            if (cm == null) return;

            var msg = new PlayerNetMessage
            {
                state = BuildState(),
                eventCounter = eventCounter,
                eventKind = pendingEvent,
            };

            pendingEvent = 0;

            var ids = NetworkManager.Singleton.ConnectedClientsIds;

            for (int i = 0; i < ids.Count; i++)
            {
                ulong target = ids[i];

                // 自己不用发给自己：本机的身体就是你自己
                if (target == localClientId) continue;

                using (var w = new FastBufferWriter(64, Unity.Collections.Allocator.Temp))
                {
                    WriteMessage(w, msg);

                    cm.SendNamedMessage(Message, target, w, NetworkDelivery.UnreliableSequenced);
                }
            }
        }

        /// <summary>
        /// 手写序列化。NGO 的 BufferSerializer 包装类不对外暴露，
        /// 而且这条消息的字段是固定的，手写比引一层包装更直接。
        /// </summary>
        static void WriteMessage(FastBufferWriter w, PlayerNetMessage msg)
        {
            var s = msg.state;

            w.WriteValueSafe(s.carId);
            w.WriteValueSafe(s.localPos);
            w.WriteValueSafe(s.localYaw);
            w.WriteValueSafe(s.worldPos);
            w.WriteValueSafe(s.flags);
            w.WriteValueSafe(s.moveX);
            w.WriteValueSafe(s.moveZ);
            w.WriteValueSafe(s.speed);
            w.WriteValueSafe(s.lookPitch);
            w.WriteValueSafe(s.velocityY);

            w.WriteValueSafe(msg.eventCounter);
            w.WriteValueSafe(msg.eventKind);
        }

        static PlayerNetMessage ReadMessage(FastBufferReader r)
        {
            r.ReadValueSafe(out int carId);
            r.ReadValueSafe(out Vector3 localPos);
            r.ReadValueSafe(out float localYaw);
            r.ReadValueSafe(out Vector3 worldPos);
            r.ReadValueSafe(out byte flags);
            r.ReadValueSafe(out sbyte moveX);
            r.ReadValueSafe(out sbyte moveZ);
            r.ReadValueSafe(out byte speed);
            r.ReadValueSafe(out sbyte lookPitch);
            r.ReadValueSafe(out sbyte velocityY);

            r.ReadValueSafe(out int eventCounter);
            r.ReadValueSafe(out byte eventKind);

            var msg = new PlayerNetMessage
            {
                eventCounter = eventCounter,
                eventKind = eventKind,
            };

            msg.state.carId = carId;
            msg.state.localPos = localPos;
            msg.state.localYaw = localYaw;
            msg.state.worldPos = worldPos;
            msg.state.flags = flags;
            msg.state.moveX = moveX;
            msg.state.moveZ = moveZ;
            msg.state.speed = speed;
            msg.state.lookPitch = lookPitch;
            msg.state.velocityY = velocityY;

            return msg;
        }

        PlayerCarrierState BuildState()
        {
            var s = new PlayerCarrierState();

            bool riding = rider != null && rider.IsRiding;

            if (riding)
            {
                s.flags |= PlayerCarrierState.FlagRiding;
                s.carId = rider.CarriedCarId;
                s.localPos = rider.LocalPosition;
                s.localYaw = rider.LocalYaw;
            }
            else
            {
                s.carId = -1;
                s.worldPos = localPlayerRoot.position;
                s.localYaw = localPlayerRoot.eulerAngles.y;

                if (localPlayerRoot.position != lastWorldPos)
                {
                    lastWorldPos = localPlayerRoot.position;
                    hasLastWorld = true;
                }
            }

            if (locomotion != null && locomotion.IsSeated)
                s.flags |= PlayerCarrierState.FlagSeated;

            if (localAnimator != null && localAnimator.GetBool(HashGrounded))
                s.flags |= PlayerCarrierState.FlagGrounded;

            // 移动方向用「玩家相对所在参考系的朝向」算，不用世界坐标差分。
            // 这样列车前进不会让站立的人看起来在走
            Vector3 moveDir = Vector3.zero;
            float speedParam = 0f;

            if (localAnimator != null)
            {
                moveDir.x = localAnimator.GetFloat(HashVelocityX);
                moveDir.z = localAnimator.GetFloat(HashVelocityZ) != 0f
                    ? Mathf.Sign(localAnimator.GetFloat(HashVelocityZ))
                    : 0f;

                speedParam = Mathf.Max(0f, localAnimator.GetFloat(HashSpeed));
            }

            s.moveX = PlayerCarrierState.QuantizeUnit(moveDir.x);
            s.moveZ = PlayerCarrierState.QuantizeUnit(moveDir.z);
            s.speed = PlayerCarrierState.QuantizeSpeed(speedParam);

            // 垂直速度必须发：远端的动画状态机靠它退出跳跃/下落。
            // 恒定给 0 的话，跳一次之后远端会永远停在跳跃姿势
            if (localController != null)
                s.velocityY = PlayerCarrierState.QuantizeVelocityY(localController.VerticalVelocity);

            if (localCamera != null)
                s.lookPitch = PlayerCarrierState.QuantizePitch(localCamera.Pitch);

            return s;
        }

        PlayerController localController;

        /// <summary>本地发生了一次性动作（跳跃、交互），记下来随下条消息送出。</summary>
        public void RaiseEvent(byte kind)
        {
            eventCounter++;
            pendingEvent = kind;
        }

        // ── 接收远程状态 ──

        void OnPlayerMessage(ulong senderClientId, FastBufferReader reader)
        {
            if (!networked) return;
            if (senderClientId == localClientId) return;

            var msg = ReadMessage(reader);

            var avatar = EnsureAvatar(senderClientId);

            if (avatar == null) return;

            ApplyState(avatar, msg);
        }

        /// <summary>
        /// 只把**局部**姿态存下来。世界位置不在这里算——
        /// 消息 25Hz 才来一次，算好的世界坐标在两次消息之间会立刻变旧，
        /// 头像就会被拉向一个越来越落后的点。世界位置交给
        /// TickRemoteAvatars 每帧用当下的车厢变换现算。
        /// </summary>
        void ApplyState(RemoteAvatar a, PlayerNetMessage msg)
        {
            var s = msg.state;

            a.carId = s.IsRiding ? s.carId : -1;
            a.localPos = s.localPos;
            a.localYaw = s.localYaw;
            a.worldPos = s.worldPos;
            a.hasValidPose = true;
            a.unresolvedCarFrames = 0;

            a.moveX = s.MoveX;
            a.moveZ = s.MoveZ;
            a.speed = s.SpeedParam;
            a.pitch = s.LookPitch;
            a.velocityY = s.VelocityY;
            a.seated = s.IsSeated;
            a.grounded = s.IsGrounded;

            a.lastSeenTime = (ulong)Time.time;

            // 一次性事件：只在计数器变大时播一次。
            // 后来加入的人不会重放历史事件
            if (msg.eventKind != 0 && msg.eventCounter > a.lastEventCounter)
            {
                a.lastEventCounter = msg.eventCounter;
                PlayEvent(a, msg.eventKind);
            }
            else if (msg.eventCounter > a.lastEventCounter)
            {
                a.lastEventCounter = msg.eventCounter;
            }
        }

        /// <summary>
        /// 每帧把局部姿态解析成世界姿态。车上时必须用**本机渲染的**车厢，
        /// 这样头像和车厢用的是同一份位置——车厢走多远，头像就走多远，
        /// 两者之间永远是常量偏移。
        /// </summary>
        bool TryResolveWorldPose(RemoteAvatar a, out Vector3 world, out float yaw)
        {
            world = a.worldPos;
            yaw = a.localYaw;

            if (a.carId < 0) return true;   // 不在车上，世界坐标直接可用

            var car = GetCarTransform(a.carId);

            if (car == null) return false;  // 车厢还没生成出来

            world = car.TransformPoint(a.localPos);
            yaw = car.eulerAngles.y + a.localYaw;

            return true;
        }

        /// <summary>
        /// 取第 carId 节车厢的 Transform。返回值是**本机渲染的**车厢——
        /// TrainDriver 已经按 renderDistance 把它摆到位了，所以头像和车厢
        /// 用的是同一份位置，两者之间的偏移永远是常量。
        ///
        /// driver 结果缓存：这条路径每帧每个头像都要走，
        /// 不能在里面做全场景搜索。
        /// </summary>
        Transform GetCarTransform(int carId)
        {
            if (cachedDriver == null)
                cachedDriver = FindFirstObjectByType<BrokenTracks.TrainDriver>(FindObjectsInactive.Include);

            if (cachedDriver == null) return null;

            var cars = cachedDriver.Cars;

            if (cars == null || carId < 0 || carId >= cars.Count) return null;

            return cars[carId];
        }

        TrainDriver cachedDriver;

        void PlayEvent(RemoteAvatar a, byte kind)
        {
            if (a.animator == null) return;

            switch (kind)
            {
                case 1: a.animator.SetTrigger(HashJump); break;
            }
        }

        // ── 头像管理 ──

        RemoteAvatar EnsureAvatar(ulong clientId)
        {
            if (remotes.TryGetValue(clientId, out var existing))
            {
                if (existing.go != null) return existing;
                remotes.Remove(clientId);
            }

            if (avatarPrefab == null)
            {
                if (warnedNoPrefab) return null;

                warnedNoPrefab = true;
                Debug.LogWarning("[PlayerSync] 没有指定头像预制体，远程玩家不会显示");

                return null;
            }

            var go = Instantiate(avatarPrefab);
            go.name = $"RemotePlayer_{clientId}";
            go.SetActive(true);

            var a = new RemoteAvatar
            {
                go = go,
                t = go.transform,
                animator = go.GetComponentInChildren<Animator>(true),
                lastEventCounter = 0,
            };

            remotes[clientId] = a;

            Debug.Log($"[PlayerSync] 生成远程头像 client {clientId}");

            return a;
        }

        bool warnedNoPrefab;

        /// <summary>每帧把头像推向目标位置，平滑但不拖影。</summary>
        void TickRemoteAvatars()
        {
            if (remotes.Count == 0) return;

            float posT = 1f - Mathf.Exp(-followSharpness * Time.deltaTime);
            float animT = 1f - Mathf.Exp(-animSharpness * Time.deltaTime);

            foreach (var kv in remotes)
            {
                var a = kv.Value;
                if (a.go == null) continue;
                if (!a.hasValidPose) continue;

                // 每帧用当下的车厢变换重算世界位置。
                // 解析不出来（车厢还没生成）就保持最后姿态，不猜——
                // 猜成世界原点会让头像瞬移到地图中心
                bool resolved = TryResolveWorldPose(a, out var world, out var yaw);

                if (!resolved)
                {
                    a.unresolvedCarFrames++;

                    if (a.unresolvedCarFrames == 30)
                    {
                        Debug.LogError($"[PlayerSync] client {kv.Key} 在车厢 {a.carId} 上，" +
                                       $"但本机找不到这节车厢，已保持最后姿态。" +
                                       $"本机车厢数={(GetCarTransform(0) != null ? "有" : "无")}");
                    }
                }
                else
                {
                    a.unresolvedCarFrames = 0;

                    if (!a.initialized)
                    {
                        // 第一次定位：直接落位，不要从原点飞过去
                        a.t.position = world;
                        a.yaw = yaw;
                        a.initialized = true;
                    }
                    else
                    {
                        a.t.position = Vector3.Lerp(a.t.position, world, posT);
                        a.yaw = yaw;
                    }

                    var targetRot = Quaternion.Euler(0f, a.yaw, 0f);
                    a.t.rotation = Quaternion.Slerp(a.t.rotation, targetRot, posT);
                }

                if (a.animator == null) continue;

                a.animator.SetFloat(HashVelocityX, Mathf.Lerp(a.animator.GetFloat(HashVelocityX), a.moveX, animT));
                a.animator.SetFloat(HashVelocityZ, Mathf.Lerp(a.animator.GetFloat(HashVelocityZ), a.moveZ, animT));
                a.animator.SetFloat(HashSpeed, Mathf.Lerp(a.animator.GetFloat(HashSpeed), a.speed, animT));

                // 垂直速度不插值：落地那一帧必须立刻从负值切到 0，
                // 插值会让状态机多挂几帧在半空/跳跃状态
                a.animator.SetFloat(HashVelocityY, a.velocityY);

                a.animator.SetBool(HashGrounded, a.grounded);
                a.animator.SetBool(HashSitting, a.seated);

                LOD(a);
            }
        }

        /// <summary>离得远的头像降低更新率，节省蒙皮开销。</summary>
        void LOD(RemoteAvatar a)
        {
            if (a.animator == null || localCamera == null) return;

            float d = Vector3.Distance(a.t.position, localCamera.transform.position);

            var s = NetSettings.Load();

            float cull = s != null ? s.avatarCullDistance : 150f;
            float lod = s != null ? s.avatarLodDistance : 60f;

            a.animator.cullingMode = d > cull
                ? AnimatorCullingMode.CullCompletely
                : d > lod
                    ? AnimatorCullingMode.CullUpdateTransforms
                    : AnimatorCullingMode.AlwaysAnimate;
        }

        /// <summary>玩家离开之后把头像清掉。</summary>
        void CullStaleAvatars()
        {
            if (remotes.Count == 0) return;

            ulong now = (ulong)Time.time;
            var stale = listScratch;

            stale.Clear();

            foreach (var kv in remotes)
            {
                if (now - kv.Value.lastSeenTime < 5) continue;

                var players = LobbyState.Players;
                bool stillHere = false;

                for (int i = 0; i < players.Count; i++)
                {
                    if ((int)players[i].ClientId == (int)kv.Key) { stillHere = true; break; }
                }

                if (!stillHere || now - kv.Value.lastSeenTime > 10) stale.Add(kv.Key);
            }

            for (int i = 0; i < stale.Count; i++)
            {
                if (remotes.TryGetValue(stale[i], out var a))
                {
                    if (a.go != null) Destroy(a.go);
                    remotes.Remove(stale[i]);

                    Debug.Log($"[PlayerSync] 移除远程头像 client {stale[i]}");
                }
            }
        }

        readonly List<ulong> listScratch = new List<ulong>(8);

        /// <summary>调试用：当前有几个远程头像。</summary>
        public int RemoteCount => remotes.Count;
    }
}
