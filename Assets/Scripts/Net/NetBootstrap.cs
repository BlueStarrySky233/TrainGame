using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BrokenTracks.Net
{
    /// <summary>
    /// 网络宿主。场景里唯一一个常驻对象，跨场景存活。
    ///
    /// 三种启动方式都走同一条路径：
    ///   单人  = StartHost，但拒绝一切外部连接，等价于离线
    ///   主机  = StartHost，监听 0.0.0.0
    ///   客户端 = StartClient，连指定 IP
    ///
    /// 这样只有一套联网逻辑，单人模式不存在「另一条代码路径」的分叉。
    /// </summary>
    [DefaultExecutionOrder(-500)]
    public class NetBootstrap : MonoBehaviour
    {
        public static NetBootstrap Instance { get; private set; }

        public enum Mode { None, SinglePlayer, Host, Client }

        [SerializeField] NetSettings settings;

        NetworkManager manager;
        UnityTransport transport;
        LanDiscovery discovery;

        public Mode CurrentMode { get; private set; } = Mode.None;
        public NetSettings Settings => settings;
        public NetworkManager Manager => manager;
        public LanDiscovery Discovery => discovery;
        public string LastError { get; private set; }

        /// <summary>游戏场景名。主机的 Start 按钮调 StartGame 时用它。</summary>
        public string GameSceneName { get; set; } = "SampleScene";

        /// <summary>大厅里玩家名。选单会写它。</summary>
        public string PlayerName { get; set; } = "Player";

        void Awake()
        {
            if (Instance != null && Instance != this)
            {
                // 回菜单再进游戏时可能又建了一个，直接销毁重复的
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);

            settings = NetSettings.Load();

            EnsureManager();
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        /// <summary>NetworkManager + Transport。已经有了就复用，不会重复建。</summary>
        void EnsureManager()
        {
            manager = NetworkManager.Singleton;

            if (manager == null)
            {
                var go = new GameObject("NetworkManager");

                // NetworkManager 必须是根对象，不能挂在 NetBootstrap 下面，
                // NGO 会直接报 NotifyUserOfNestedNetworkManager 并拒绝工作
                DontDestroyOnLoad(go);

                manager = go.AddComponent<NetworkManager>();
            }

            manager.NetworkConfig = manager.NetworkConfig ?? new NetworkConfig();

            transport = manager.GetComponent<UnityTransport>();

            if (transport == null)
                transport = manager.gameObject.AddComponent<UnityTransport>();

            manager.NetworkConfig.NetworkTransport = transport;
            manager.NetworkConfig.TickRate = (uint)Mathf.Max(1, settings.tickRate);

            manager.ConnectionApprovalCallback = Approval;

            // 这两个是 event，只能 += / -=。
            // 先减再加，保证重复进 Awake 时不会重复订阅
            manager.OnClientConnectedCallback -= OnClientConnected;
            manager.OnClientConnectedCallback += OnClientConnected;

            manager.OnClientDisconnectCallback -= OnClientDisconnected;
            manager.OnClientDisconnectCallback += OnClientDisconnected;

            discovery = GetComponent<LanDiscovery>();

            if (discovery == null)
                discovery = gameObject.AddComponent<LanDiscovery>();
        }

        // ── 启动 ──

        /// <summary>
        /// 单人。走 Host 的完整路径，但不监听外部连接——
        /// 只有本地回环那一个客户端。
        /// </summary>
        /// <summary>
        /// 启动任何模式之前先把还在跑的连接关掉。
        ///
        /// NGO 在已经监听时调 StartHost/StartClient 会直接拒绝
        /// （"Can't start while listening"），界面上看到的就是点了没反应。
        /// 典型场景：主机已经起来了但面板没切过去，用户又点了一次。
        /// </summary>
        bool EnsureStopped(string caller)
        {
            if (manager == null) return true;

            if (!manager.IsListening && !manager.IsServer && !manager.IsClient) return true;

            Debug.Log($"[NetBootstrap] {caller}：检测到已有连接在运行，先关闭再重新启动");

            try { manager.Shutdown(); }
            catch (System.Exception e)
            {
                Debug.LogError($"[NetBootstrap] {caller}：关闭旧连接失败 {e.Message}");
                LastError = "关闭旧连接失败";
                return false;
            }

            if (manager.IsListening)
            {
                Debug.LogWarning($"[NetBootstrap] {caller}：关闭之后仍在监听，放弃启动");
                LastError = "上一局还没完全关闭，稍后再试";
                return false;
            }

            if (discovery != null) discovery.StopAll();

            // 旧的一局留下的状态全部清掉
            LobbyState.Reset();
            CurrentMode = Mode.None;

            return true;
        }

        /// <summary>
        /// 确认 NetworkManager 和 Transport 都已经就位。
        /// Awake 里跑过一次，但那次如果因为重复实例被跳过了，
        /// 这里会补上，而不是让调用方撞空引用。
        /// </summary>
        bool EnsureManagerReady()
        {
            if (manager == null || transport == null)
                EnsureManager();

            if (manager == null)
            {
                LastError = "NetworkManager 未初始化";
                Debug.LogError("[NetBootstrap] NetworkManager 为 null，无法启动");
                return false;
            }

            if (transport == null)
            {
                LastError = "Transport 未初始化";
                Debug.LogError("[NetBootstrap] UnityTransport 为 null，无法启动");
                return false;
            }

            return true;
        }

        public bool StartSinglePlayer()
        {
            LastError = null;

            if (!EnsureStopped("单人")) return false;
            if (!EnsureManagerReady()) return false;

            CurrentMode = Mode.SinglePlayer;

            LobbyState.Reset();
            LobbyState.IsHost = true;
            LobbyState.LocalPlayerName = PlayerName;
            LobbyState.WorldSeed = MakeSeed();

            transport.SetConnectionData("127.0.0.1", settings.port, "127.0.0.1");

            // 只有回环能连进来，局域网里看不到也连不上
            manager.NetworkConfig.ConnectionApproval = false;

            if (!manager.StartHost())
            {
                LastError = "单人启动失败";
                CurrentMode = Mode.None;
                return false;
            }

            RegisterLobbyMessages();

            Debug.Log("[NetBootstrap] 单人模式（回环 Host）已启动，" +
                      $"种子 {LobbyState.WorldSeed}");

            return true;
        }

        /// <summary>主机。监听 0.0.0.0，同时在局域网里公告自己。</summary>
        public bool StartHost()
        {
            LastError = null;

            if (!EnsureStopped("主机")) return false;
            if (!EnsureManagerReady()) return false;

            CurrentMode = Mode.Host;

            LobbyState.Reset();
            LobbyState.IsHost = true;
            LobbyState.LocalPlayerName = PlayerName;
            LobbyState.WorldSeed = MakeSeed();

            transport.SetConnectionData("0.0.0.0", settings.port, "0.0.0.0");

            manager.NetworkConfig.ConnectionApproval = true;

            if (!manager.StartHost())
            {
                LastError = $"主机启动失败，端口 {settings.port} 可能被占用";
                CurrentMode = Mode.None;
                return false;
            }

            RegisterLobbyMessages();

            if (discovery != null) discovery.StartAnnouncing(PlayerName, 1);

            Debug.Log($"[NetBootstrap] 主机已启动：端口 {settings.port}，" +
                      $"本机 IP {discovery?.LocalIp}，种子 {LobbyState.WorldSeed}");

            return true;
        }

        /// <summary>客户端。address 留空则用本机回环。</summary>
        public bool StartClient(string address)
        {
            LastError = null;

            if (!EnsureStopped("客户端")) return false;
            if (!EnsureManagerReady()) return false;

            CurrentMode = Mode.Client;

            if (string.IsNullOrWhiteSpace(address)) address = "127.0.0.1";

            LobbyState.Reset();
            LobbyState.IsHost = false;
            LobbyState.LocalPlayerName = PlayerName;

            transport.SetConnectionData(address, settings.port, "0.0.0.0");

            manager.NetworkConfig.ConnectionApproval = true;

            if (!manager.StartClient())
            {
                LastError = "客户端启动失败";
                CurrentMode = Mode.None;
                return false;
            }

            RegisterLobbyMessages();

            Debug.Log($"[NetBootstrap] 正在连接 {address}:{settings.port}");

            return true;
        }

        /// <summary>主机按下开始。所有客户端一起切场景。</summary>
        public void StartGame()
        {
            if (!manager.IsServer)
            {
                Debug.LogWarning("[NetBootstrap] 只有主机能开始游戏");
                return;
            }

            LobbyState.GameStarted = true;

            if (discovery != null) discovery.StopAnnouncing();

            manager.SceneManager.LoadScene(GameSceneName, LoadSceneMode.Single);
        }

        /// <summary>回到选单，彻底关掉网络。</summary>
        public void Shutdown()
        {
            if (discovery != null) discovery.StopAll();

            if (manager != null && manager.IsListening)
                manager.Shutdown();

            CurrentMode = Mode.None;
            LobbyState.Reset();

            Debug.Log("[NetBootstrap] 网络已关闭");
        }

        void Update()
        {
            if (discovery != null && CurrentMode == Mode.Host && LobbyState.PlayerCount > 1)
                discovery.StartAnnouncing(PlayerName, LobbyState.PlayerCount);
        }

        // ── 回调 ──

        void Approval(NetworkManager.ConnectionApprovalRequest request,
                      NetworkManager.ConnectionApprovalResponse response)
        {
            response.CreatePlayerObject = false;

            if (LobbyState.GameStarted && !settings.allowLateJoin)
            {
                response.Approved = false;
                response.Reason = "游戏已经开始";
                LastError = "游戏已开始，无法加入";
                return;
            }

            if (LobbyState.PlayerCount >= settings.maxPlayers)
            {
                response.Approved = false;
                response.Reason = "大厅已满";
                LastError = "大厅已满";
                return;
            }

            response.Approved = true;
        }

        void OnClientConnected(ulong clientId)
        {
            if (manager == null) return;

            bool isLocal = clientId == manager.LocalClientId;

            // 纯客户端：本地先占个位，再把自己的真名告诉主机。
            // 之后列表以主机广播的为准
            if (manager.IsClient && !manager.IsServer && isLocal)
            {
                LobbyState.Add(clientId, PlayerName, false);

                Debug.Log($"[NetBootstrap] 已连接主机，client {clientId}，上报名字 \"{PlayerName}\"");

                SendHelloToServer();
                return;
            }

            // 服务器：为每个连入的客户端登记一行
            bool isHost = isLocal && manager.IsHost;

            string name = isHost ? PlayerName : $"Player {clientId}";

            LobbyState.Add(clientId, name, isHost);

            if (discovery != null && CurrentMode == Mode.Host)
                discovery.StartAnnouncing(PlayerName, LobbyState.PlayerCount);

            Debug.Log($"[NetBootstrap] 大厅登记 client {clientId}（{name}），" +
                      $"现在 {LobbyState.PlayerCount} 人");

            // 玩家列表变了就重新广播。客户端靠这条消息知道大厅里有谁
            BroadcastLobby();
        }

        void OnClientDisconnected(ulong clientId)
        {
            LobbyState.Remove(clientId);

            if (manager == null) return;

            if (manager.IsServer)
            {
                // 断开的如果是驾驶员，把驾驶权收回。
                // TrainDriver 会看到 CanDrive 变成 false，
                // 从而按单人规则减速——效果等于他站起身离开座位
                var train = TrainNet.Instance;

                if (train != null && train.DriverClientId == (int)clientId)
                {
                    Debug.Log($"[NetBootstrap] 驾驶员 client {clientId} 断开，释放驾驶权");

                    train.SetDriverClient(-1);
                }

                // 离开的人如果还按着暂停，世界会永远停在暂停状态
                if (train != null) train.ClearPauseBit((int)clientId);

                BroadcastLobby();
            }
            else if (CurrentMode == Mode.Client)
            {
                // 主机掉线：客户端回菜单并提示
                LastError = "与主机断开连接";
                ReturnToMenu();
            }
        }

        // ── 大厅同步 ──
        //
        // LobbyState 是本地静态类，不联网。主机每次玩家列表变化就序列化一份
        // 发给所有客户端，客户端收到后整体替换本地列表。
        //
        // 用 CustomMessagingManager 而不是 NetworkObject：大厅阶段还没有任何
        // NetworkObject，为了一条字符串列表去建一个不划算。

        public const string LobbyMessage = "bt.lobby";

        /// <summary>客户端 → 主机：我准备好了 / 取消了。</summary>
        public const string ReadyMessage = "bt.ready";

        /// <summary>客户端 → 主机：我叫什么。</summary>
        public const string HelloMessage = "bt.hello";

        void RegisterLobbyMessages()
        {
            var cm = manager != null ? manager.CustomMessagingManager : null;
            if (cm == null) return;

            cm.UnregisterNamedMessageHandler(LobbyMessage);
            cm.RegisterNamedMessageHandler(LobbyMessage, OnLobbyMessage);

            cm.UnregisterNamedMessageHandler(ReadyMessage);
            cm.RegisterNamedMessageHandler(ReadyMessage, OnReadyMessage);

            cm.UnregisterNamedMessageHandler(HelloMessage);
            cm.RegisterNamedMessageHandler(HelloMessage, OnHelloMessage);
        }

        // ── 上行：客户端告诉主机 ──

        /// <summary>把自己的准备状态告诉主机。主机上调用是空操作。</summary>
        public void SendReadyToServer(bool ready)
        {
            if (manager == null || manager.IsServer) return;
            if (!manager.IsClient) return;

            var cm = manager.CustomMessagingManager;
            if (cm == null) return;

            using (var w = new FastBufferWriter(8, Unity.Collections.Allocator.Temp))
            {
                w.WriteValueSafe(ready);

                cm.SendNamedMessage(ReadyMessage, NetworkManager.ServerClientId, w,
                                    NetworkDelivery.ReliableSequenced);
            }

            Debug.Log($"[NetBootstrap] 已告诉主机：准备={ready}");
        }

        /// <summary>
        /// 给 FastBufferWriter 算一个装得下这个字符串的容量。
        ///
        /// NGO 的 WriteValueSafe(string) 是 UTF-16 序列化——每个字符 2 字节
        /// 外加长度前缀，不是 UTF-8。按 UTF8.GetByteCount 算一定会溢出。
        /// 这里按字符数乘 5 再加固定头，留足余量。
        /// </summary>
        static int StringBufferSize(string s)
        {
            int len = string.IsNullOrEmpty(s) ? 0 : s.Length;

            return 64 + len * 5;
        }

        /// <summary>把自己的名字告诉主机。主机上调用是空操作。</summary>
        public void SendHelloToServer()
        {
            if (manager == null || manager.IsServer) return;
            if (!manager.IsClient) return;

            var cm = manager.CustomMessagingManager;
            if (cm == null) return;

            string name = string.IsNullOrWhiteSpace(PlayerName) ? "Player" : PlayerName;

            try
            {
                using (var w = new FastBufferWriter(StringBufferSize(name),
                                                    Unity.Collections.Allocator.Temp))
                {
                    w.WriteValueSafe(name);

                    cm.SendNamedMessage(HelloMessage, NetworkManager.ServerClientId, w,
                                        NetworkDelivery.ReliableSequenced);
                }

                Debug.Log($"[NetBootstrap] 已上报名字 \"{name}\"");
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[NetBootstrap] 上报名字失败：{e.Message}");
            }
        }

        // ── 主机收上行 ──

        void OnReadyMessage(ulong senderClientId, FastBufferReader reader)
        {
            reader.ReadValueSafe(out bool ready);

            if (manager == null || !manager.IsServer) return;

            LobbyState.SetReady(senderClientId, ready);

            Debug.Log($"[NetBootstrap] 收到 client {senderClientId} 准备={ready}，" +
                      "重新广播列表");

            BroadcastLobby();
        }

        void OnHelloMessage(ulong senderClientId, FastBufferReader reader)
        {
            reader.ReadValueSafe(out string name);

            if (manager == null || !manager.IsServer) return;
            if (string.IsNullOrWhiteSpace(name)) return;

            var p = LobbyState.Find(senderClientId);

            if (p != null)
            {
                p.Name = name;
            }
            else
            {
                LobbyState.Add(senderClientId, name, false);
            }

            Debug.Log($"[NetBootstrap] client {senderClientId} 改名 \"{name}\"，重新广播列表");

            BroadcastLobby();
        }

        void BroadcastLobby()
        {
            if (manager == null || !manager.IsServer) return;

            var cm = manager.CustomMessagingManager;
            if (cm == null) return;

            var ids = manager.ConnectedClientsIds;

            for (int i = 0; i < ids.Count; i++)
            {
                ulong target = ids[i];

                // 主机自己的列表已经在本地更新过了，不用发给自己
                if (target == manager.LocalClientId) continue;

                SendLobbyTo(cm, target);
            }
        }

        /// <summary>
        /// 外部（比如菜单的「准备」按钮）改了本地大厅状态之后，
        /// 让主机把最新列表重新广播一遍。
        /// 非主机调用是空操作。
        /// </summary>
        public void RequestLobbyRebroadcast()
        {
            BroadcastLobby();
        }

        void SendLobbyTo(Unity.Netcode.CustomMessagingManager cm, ulong target)
        {
            var players = LobbyState.Players;

            // 格式：种子|玩家1id,名字,ready,host;玩家2…
            var sb = new System.Text.StringBuilder(256);

            sb.Append(LobbyState.WorldSeed).Append('|');

            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];

                if (i > 0) sb.Append(';');

                sb.Append(p.ClientId).Append(',');
                sb.Append(EscapeText(p.Name)).Append(',');
                sb.Append(p.Ready ? '1' : '0').Append(',');
                sb.Append(p.IsHost ? '1' : '0');
            }

            string payload = sb.ToString();

            try
            {
                using (var writer = new FastBufferWriter(StringBufferSize(payload),
                                                         Unity.Collections.Allocator.Temp))
                {
                    writer.WriteValueSafe(payload);

                    cm.SendNamedMessage(LobbyMessage, target, writer,
                                        NetworkDelivery.ReliableSequenced);
                }

                Debug.Log($"[NetBootstrap] → client {target} 大厅列表：{payload}");
            }
            catch (System.Exception e)
            {
                // 一个客户端发失败不该影响其他的
                Debug.LogError($"[NetBootstrap] 发给 client {target} 的大厅列表失败：{e.Message}");
            }
        }

        static string EscapeText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";

            return s.Replace(',', ' ').Replace(';', ' ').Replace('|', ' ');
        }

        void OnLobbyMessage(ulong senderClientId, FastBufferReader reader)
        {
            reader.ReadValueSafe(out string payload);

            if (string.IsNullOrEmpty(payload)) return;

            string[] parts = payload.Split('|');

            if (parts.Length < 2) return;
            if (!int.TryParse(parts[0], out int seed)) return;

            LobbyState.WorldSeed = seed;

            var rebuilt = new List<(ulong id, string name, bool ready, bool host)>();

            string body = parts[1];

            if (body.Length > 0)
            {
                string[] rows = body.Split(';');

                for (int i = 0; i < rows.Length; i++)
                {
                    string[] f = rows[i].Split(',');

                    if (f.Length < 4) continue;
                    if (!ulong.TryParse(f[0], out ulong cid)) continue;

                    rebuilt.Add((cid, f[1], f[2] == "1", f[3] == "1"));
                }
            }

            // 整体替换本地列表
            var local = LobbyState.Players;

            var toRemove = new List<ulong>();

            for (int i = 0; i < local.Count; i++) toRemove.Add(local[i].ClientId);

            for (int i = 0; i < toRemove.Count; i++) LobbyState.Remove(toRemove[i]);

            for (int i = 0; i < rebuilt.Count; i++)
            {
                var r = rebuilt[i];

                LobbyState.Add(r.id, r.name, r.host);
                LobbyState.SetReady(r.id, r.ready);
            }

            Debug.Log($"[NetBootstrap] 收到大厅同步：{rebuilt.Count} 人，种子 {seed}");
        }

        public void ReturnToMenu()
        {
            Shutdown();

            SceneManager.LoadScene("MainMenu", LoadSceneMode.Single);
        }

        static int MakeSeed()
        {
            // 主机生成，发给所有人。同一局里所有机器用同一个值
            return Random.Range(1, int.MaxValue);
        }
    }
}
