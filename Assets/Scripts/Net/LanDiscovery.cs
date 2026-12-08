using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UnityEngine;

namespace BrokenTracks.Net
{
    /// <summary>
    /// 局域网发现。主机每秒往广播地址发一条小 JSON，
    /// 客户端在另一个端口上监听并列出看到的大厅。
    ///
    /// 和游戏流量完全分开：发现走 UDP 广播，只在选单里用；
    /// 进游戏之后它还在跑也没关系，只是每秒一个几十字节的包。
    /// </summary>
    public class LanDiscovery : MonoBehaviour
    {
        [Serializable]
        class Announcement
        {
            public string name;
            public string version;
            public int players;
            public int maxPlayers;
            public ushort port;
            public string host;
        }

        /// <summary>发现到的一个大厅。</summary>
        public class Entry
        {
            public string Address;
            public string Name;
            public string Version;
            public int Players;
            public int MaxPlayers;
            public ushort Port;
            public float LastSeen;

            public string Label =>
                $"{Name}  {Players}/{MaxPlayers}  {Address}:{Port}";
        }

        public bool IsAnnouncing { get; private set; }
        public bool IsListening { get; private set; }

        public IReadOnlyList<Entry> Entries => entries;

        readonly List<Entry> entries = new List<Entry>();

        NetSettings settings;

        UdpClient socket;
        float timer;
        string localIp = "127.0.0.1";

        // 收包在后台线程上做，结果排队到主线程处理
        readonly Queue<string> inbox = new Queue<string>();
        readonly object inboxLock = new object();

        System.Threading.Thread receiveThread;
        volatile bool running;

        public string LocalIp => localIp;

        void Awake()
        {
            settings = NetSettings.Load();
            localIp = ResolveLocalIp();
        }

        void OnDestroy() => StopAll();

        public void StopAll()
        {
            StopAnnouncing();
            StopListening();
        }

        /// <summary>开始往局域网广播自己。</summary>
        public void StartAnnouncing(string hostName, int players)
        {
            StopListening();
            StopAnnouncing();

            try
            {
                socket = new UdpClient { EnableBroadcast = true };
                socket.Client.SetSocketOption(SocketOptionLevel.Socket,
                                              SocketOptionName.ReuseAddress, true);

                IsAnnouncing = true;
                timer = 0f;

                Debug.Log($"[LanDiscovery] 开始公告：{settings.gameName} " +
                          $"端口 {settings.port} 广播端口 {settings.discoveryPort} " +
                          $"本机 IP {localIp}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[LanDiscovery] 公告启动失败：{e.Message}");
                IsAnnouncing = false;
            }
        }

        public void StopAnnouncing()
        {
            if (!IsAnnouncing) return;

            IsAnnouncing = false;

            try { socket?.Close(); } catch { /* 忽略 */ }
            socket = null;
        }

        /// <summary>开始监听局域网里的大厅公告。</summary>
        public void StartListening()
        {
            StopAnnouncing();
            StopListening();

            try
            {
                socket = new UdpClient();
                socket.Client.SetSocketOption(SocketOptionLevel.Socket,
                                              SocketOptionName.ReuseAddress, true);
                socket.Client.Bind(new IPEndPoint(IPAddress.Any, settings.discoveryPort));

                running = true;
                IsListening = true;

                receiveThread = new System.Threading.Thread(ReceiveLoop)
                {
                    IsBackground = true,
                    Name = "LanDiscoveryReceiver",
                };

                receiveThread.Start();

                Debug.Log($"[LanDiscovery] 开始监听 UDP {settings.discoveryPort}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[LanDiscovery] 监听启动失败：{e.Message}");
                IsListening = false;
            }
        }

        public void StopListening()
        {
            if (!IsListening) return;

            IsListening = false;
            running = false;

            try { socket?.Close(); } catch { /* 忽略 */ }

            socket = null;

            try { receiveThread?.Join(200); } catch { /* 忽略 */ }

            receiveThread = null;

            entries.Clear();

            lock (inboxLock) inbox.Clear();
        }

        void ReceiveLoop()
        {
            var any = new IPEndPoint(IPAddress.Any, 0);

            while (running)
            {
                try
                {
                    byte[] data = socket.Receive(ref any);

                    if (data == null || data.Length == 0) continue;
                    if (data.Length > 512) continue;   // 明显不是我们的包

                    string json = Encoding.UTF8.GetString(data);

                    lock (inboxLock) inbox.Enqueue(json);
                }
                catch (SocketException)
                {
                    // 关闭 socket 时会走到这里，正常退出
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[LanDiscovery] 收包异常：{e.Message}");
                    break;
                }
            }
        }

        void Update()
        {
            if (IsAnnouncing) TickAnnounce();
            if (IsListening) TickListen();
        }

        void TickAnnounce()
        {
            if (socket == null) return;

            timer -= Time.unscaledDeltaTime;
            if (timer > 0f) return;

            timer = Mathf.Max(0.2f, settings.announceInterval);

            var payload = new Announcement
            {
                name = settings.gameName,
                version = settings.protocolVersion,
                players = LobbyState.PlayerCount,
                maxPlayers = settings.maxPlayers,
                port = settings.port,
                host = localIp,
            };

            string json = JsonUtility.ToJson(payload);
            byte[] bytes = Encoding.UTF8.GetBytes(json);

            try
            {
                var target = new IPEndPoint(IPAddress.Broadcast, settings.discoveryPort);
                socket.Send(bytes, bytes.Length, target);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[LanDiscovery] 广播失败：{e.Message}");
            }
        }

        void TickListen()
        {
            if (socket == null) return;

            while (true)
            {
                string json;

                lock (inboxLock)
                {
                    if (inbox.Count == 0) break;
                    json = inbox.Dequeue();
                }

                Accept(json);
            }

            float now = Time.unscaledTime;

            for (int i = entries.Count - 1; i >= 0; i--)
            {
                if (now - entries[i].LastSeen > settings.discoveryTimeout)
                    entries.RemoveAt(i);
            }
        }

        void Accept(string json)
        {
            Announcement a;

            try { a = JsonUtility.FromJson<Announcement>(json); }
            catch { return; }

            if (a == null) return;
            if (string.IsNullOrEmpty(a.name)) return;

            // 版本不一致的客户端还是列出来，但连上去会被拒——
            // 让玩家自己看到这个区别比静默隐藏更好
            float now = Time.unscaledTime;

            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];

                if (e.Port != a.port) continue;
                if (e.Name != a.name) continue;
                if (e.Address != a.host) continue;

                e.LastSeen = now;
                e.Players = a.players;
                e.MaxPlayers = a.maxPlayers;
                e.Version = a.version;

                return;
            }

            entries.Add(new Entry
            {
                Address = a.host,
                Name = a.name,
                Version = a.version,
                Players = a.players,
                MaxPlayers = a.maxPlayers,
                Port = a.port,
                LastSeen = now,
            });

            Debug.Log($"[LanDiscovery] 发现大厅：{a.name} {a.host}:{a.port} " +
                      $"{a.players}/{a.maxPlayers} 版本 {a.version}");
        }

        /// <summary>
        /// 本机在局域网里的地址。用「连一个外部地址看本地出口」的办法，
        /// 不会真的发包（UDP connect 只是选路由）
        /// </summary>
        static string ResolveLocalIp()
        {
            try
            {
                using (var probe = new Socket(AddressFamily.InterNetwork,
                                              SocketType.Dgram, ProtocolType.Udp))
                {
                    probe.Connect("8.8.8.8", 65530);

                    if (probe.LocalEndPoint is IPEndPoint ep)
                        return ep.Address.ToString();
                }
            }
            catch
            {
                // 没有网络时退回到枚举网卡
            }

            try
            {
                var host = Dns.GetHostEntry(Dns.GetHostName());

                for (int i = 0; i < host.AddressList.Length; i++)
                {
                    var a = host.AddressList[i];
                    if (a.AddressFamily == AddressFamily.InterNetwork) return a.ToString();
                }
            }
            catch { /* 忽略 */ }

            return "127.0.0.1";
        }
    }
}
