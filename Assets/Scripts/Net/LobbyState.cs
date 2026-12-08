using System.Collections.Generic;
using UnityEngine;

namespace BrokenTracks.Net
{
    /// <summary>
    /// 大厅状态。进游戏之前所有客户端共享的少量信息。
    ///
    /// 这里只放「选单需要知道的」东西：谁是主机、玩家叫什么、准备没准备好、
    /// 世界种子是什么。真正的游戏状态在 TrainNet 里。
    ///
    /// 静态的，因为它是场景切换时要活下来的东西，
    /// 而 NetworkManager 是 DontDestroyOnLoad，天然只有一个实例。
    /// </summary>
    public static class LobbyState
    {
        public class Player
        {
            public ulong ClientId;
            public string Name;
            public bool Ready;
            public bool IsHost;
        }

        static readonly List<Player> players = new List<Player>();

        public static IReadOnlyList<Player> Players => players;

        /// <summary>主机在开局前生成的世界种子。</summary>
        public static int WorldSeed { get; set; }

        /// <summary>游戏是否已经开始。开始之后不再接受新连接。</summary>
        public static bool GameStarted { get; set; }

        /// <summary>本机是不是主机。</summary>
        public static bool IsHost { get; set; }

        /// <summary>本机玩家名。</summary>
        public static string LocalPlayerName { get; set; } = "Player";

        public static int PlayerCount => players.Count;

        public static void Reset()
        {
            players.Clear();
            GameStarted = false;
            IsHost = false;
            WorldSeed = 0;
        }

        public static Player Add(ulong clientId, string name, bool isHost)
        {
            var existing = Find(clientId);
            if (existing != null) return existing;

            var p = new Player
            {
                ClientId = clientId,
                Name = string.IsNullOrEmpty(name) ? $"Player {clientId}" : name,
                Ready = isHost,        // 主机默认就绪
                IsHost = isHost,
            };

            players.Add(p);

            Debug.Log($"[Lobby] 加入：{p.Name} (client {clientId}){(isHost ? " [主机]" : "")}，" +
                      $"现在 {players.Count} 人");

            return p;
        }

        public static void Remove(ulong clientId)
        {
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i].ClientId != clientId) continue;

                Debug.Log($"[Lobby] 离开：{players[i].Name} (client {clientId})");
                players.RemoveAt(i);
                return;
            }
        }

        public static Player Find(ulong clientId)
        {
            for (int i = 0; i < players.Count; i++)
                if (players[i].ClientId == clientId) return players[i];

            return null;
        }

        public static void SetReady(ulong clientId, bool ready)
        {
            var p = Find(clientId);
            if (p != null) p.Ready = ready;
        }

        public static bool AllReady()
        {
            if (players.Count == 0) return false;

            for (int i = 0; i < players.Count; i++)
                if (!players[i].Ready) return false;

            return true;
        }

        /// <summary>除主机之外的所有人都准备好了。主机按下开始时用它判断。</summary>
        public static bool AllClientsReady()
        {
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p.IsHost) continue;
                if (!p.Ready) return false;
            }

            return true;
        }
    }
}
