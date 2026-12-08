using UnityEngine;

namespace BrokenTracks.Net
{
    /// <summary>
    /// 局域网多人设置。放在 Resources 下，找不到时用代码默认值，不需要手动建资产。
    ///
    /// 全部是局域网参数：没有 Relay、没有 UGS、没有任何外网调用。
    /// </summary>
    [CreateAssetMenu(fileName = "NetSettings", menuName = "BrokenTracks/Net Settings")]
    public class NetSettings : ScriptableObject
    {
        public const string ResourcePath = "NetSettings";

        [Header("大厅")]
        [Tooltip("最多同时在线玩家，含主机")]
        public int maxPlayers = 4;

        [Tooltip("游戏开始后是否允许中途加入。默认关闭——" +
                 "世界的顺序随机数决定了从非零里程起步会长出不同的轨道")]
        public bool allowLateJoin = false;

        [Tooltip("可选密码，留空表示不需要")]
        public string password = "";

        [Header("网络")]
        [Tooltip("传输层端口。主机监听 0.0.0.0")]
        public ushort port = 7777;

        [Tooltip("服务器每秒 tick 数")]
        public int tickRate = 30;

        [Tooltip("客户端渲染相对服务器延后多少毫秒。" +
                 "必须大到让道岔选择在客户端列车到达之前送达")]
        public float interpolationDelay = 0.12f;

        [Header("局域网发现")]
        [Tooltip("UDP 广播端口。和游戏端口分开，避免和 Transport 冲突")]
        public ushort discoveryPort = 47777;

        [Tooltip("主机公告间隔（秒）")]
        public float announceInterval = 1f;

        [Tooltip("客户端多久收不到公告就把这条记录移除（秒）")]
        public float discoveryTimeout = 3.5f;

        [Tooltip("显示在大厅和发现列表里的游戏名")]
        public string gameName = "Broken Tracks";

        [Tooltip("协议版本。客户端和主机不一致时拒绝连接")]
        public string protocolVersion = "1.0";

        [Header("失步检测")]
        [Tooltip("每隔多少米列车里程做一次世界哈希比对。0 = 关掉")]
        public float desyncCheckInterval = 200f;

        [Tooltip("哈希覆盖的主线区块数量")]
        public int desyncChunkWindow = 8;

        [Header("远程头像")]
        [Tooltip("离相机超过这个距离就降低 Animator 更新率")]
        public float avatarLodDistance = 60f;

        [Tooltip("超远距离直接关掉 Animator")]
        public float avatarCullDistance = 150f;

        [Tooltip("是否显示玩家名字标签")]
        public bool showNameTags = true;

        static NetSettings cached;

        /// <summary>
        /// 取设置。Resources 里没有资产时用代码默认值，
        /// 这样不需要手动创建一个资产就能跑
        /// </summary>
        public static NetSettings Load()
        {
            if (cached != null) return cached;

            cached = Resources.Load<NetSettings>(ResourcePath);

            if (cached == null)
            {
                cached = CreateInstance<NetSettings>();
                cached.name = "NetSettings (runtime default)";
            }

            return cached;
        }
    }
}
