using UnityEngine;

namespace BrokenTracks.Menu
{
    /// <summary>
    /// 菜单的默认值和开关。全部可在 Inspector 里改，脚本里没有魔法数字。
    ///
    /// 网络相关的那份（NetSettings）用引用，不在这里复制一份。
    /// </summary>
    [CreateAssetMenu(fileName = "MenuSettings", menuName = "BrokenTracks/Menu Settings")]
    public class MenuSettings : ScriptableObject
    {
        public const string ResourcePath = "MenuSettings";

        [Header("默认值")]
        public string defaultPlayerName = "Player";
        public string defaultAddress = "127.0.0.1";

        [Tooltip("留空则用 NetSettings.port")]
        public string defaultPort = "";

        public int maxNameLength = 16;

        [Header("校验范围")]
        public int minPort = 1024;
        public int maxPort = 65535;

        [Header("按钮开关")]
        public bool enableSinglePlayer = true;
        public bool enableHost = true;
        public bool enableJoin = true;

        [Header("大厅规则")]
        [Tooltip("至少几个人才能开始。1 表示主机一个人也能开始")]
        public int minPlayersToStart = 1;

        [Header("标题与版本")]
        public string gameTitle = "BROKEN TRACKS";
        public string versionLabel = "v0.1";

        [Header("场景")]
        [Tooltip("按下开始／单人游戏后加载的场景名")]
        public string gameSceneName = "SampleScene";

        [Tooltip("菜单自己的场景名，用于返回")]
        public string mainMenuSceneName = "MainMenu";

        [Header("引用")]
        [Tooltip("网络设置。留空则用 NetSettings.Load()")]
        public Net.NetSettings netSettings;

        [Header("列表刷新")]
        [Tooltip("局域网发现列表多少秒重扫一次。0 表示每帧刷新")]
        public float discoveryRefreshInterval = 0.25f;

        [Tooltip("发现列表最多显示几条")]
        public int discoveryMaxEntries = 8;

        static MenuSettings cached;

        public static MenuSettings Load()
        {
            if (cached != null) return cached;

            cached = Resources.Load<MenuSettings>(ResourcePath);

            if (cached == null)
            {
                cached = CreateInstance<MenuSettings>();
                cached.name = "MenuSettings (runtime default)";
            }

            return cached;
        }

        /// <summary>默认端口。菜单设置里没填就用网络设置里的。</summary>
        public ushort ResolvePort()
        {
            if (!string.IsNullOrWhiteSpace(defaultPort) &&
                ushort.TryParse(defaultPort.Trim(), out var p))
            {
                return p;
            }

            var ns = netSettings != null ? netSettings : Net.NetSettings.Load();

            return ns != null ? ns.port : (ushort)7777;
        }

        /// <summary>名字是不是合法（非空、不超长）。</summary>
        public string SanitizeName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return defaultPlayerName;

            string s = raw.Trim();

            if (maxNameLength > 0 && s.Length > maxNameLength)
                s = s.Substring(0, maxNameLength);

            return s;
        }

        /// <summary>端口字符串是否在允许范围内。</summary>
        public bool IsPortValid(string raw, out ushort port)
        {
            port = 0;

            if (!ushort.TryParse(raw, out port)) return false;

            return port >= minPort && port <= maxPort;
        }
    }
}
