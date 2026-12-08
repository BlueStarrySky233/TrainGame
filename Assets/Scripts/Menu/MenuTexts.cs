using System.Collections.Generic;
using UnityEngine;

namespace BrokenTracks.Menu
{
    /// <summary>
    /// 菜单里所有可见文字。脚本里不再出现任何界面字符串。
    ///
    /// 每条是「键 → 文本」。LocalizedText 组件按 key 取值；
    /// 找不到就显示 key 本身并在 Console 报一次警告，不会静默空白。
    ///
    /// 带 {0} 的条目会被 string.Format 处理，参数由调用方给。
    /// </summary>
    [CreateAssetMenu(fileName = "MenuTexts", menuName = "BrokenTracks/Menu Texts")]
    public class MenuTexts : ScriptableObject
    {
        public const string ResourcePath = "MenuTexts";

        [System.Serializable]
        public class Entry
        {
            public string key;
            [TextArea(1, 4)] public string value;
        }

        public Entry[] entries = new Entry[0];

        static MenuTexts cached;
        static readonly System.Collections.Generic.Dictionary<string, string> lookup =
            new System.Collections.Generic.Dictionary<string, string>();
        static readonly System.Collections.Generic.HashSet<string> warned =
            new System.Collections.Generic.HashSet<string>();

        public static MenuTexts Load()
        {
            if (cached != null) return cached;

            cached = Resources.Load<MenuTexts>(ResourcePath);

            if (cached == null)
            {
                cached = CreateInstance<MenuTexts>();
                cached.name = "MenuTexts (runtime default)";
                cached.FillDefaults();
            }

            cached.Rebuild();

            return cached;
        }

        /// <summary>
        /// 清掉静态缓存。改了资产内容之后调一次，
        /// 否则下次 Load 还会拿到旧的那份和旧的 lookup 表。
        /// </summary>
        public static void ClearCache()
        {
            cached = null;
            lookup.Clear();
            warned.Clear();
        }

        /// <summary>重新读资产并重建 lookup。</summary>
        public static MenuTexts Reload()
        {
            ClearCache();
            return Load();
        }

        void Rebuild()
        {
            lookup.Clear();

            if (entries == null) return;

            for (int i = 0; i < entries.Length; i++)
            {
                var e = entries[i];
                if (e == null || string.IsNullOrEmpty(e.key)) continue;

                lookup[e.key] = e.value;
            }
        }

        public bool Has(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            return lookup.ContainsKey(key);
        }

        public string Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";

            if (lookup.Count == 0) Rebuild();

            // 资产里条目存在但值是空字符串时，同样要走内置文案。
            // 否则界面会显示空白——这正是按钮没文字的原因
            if (lookup.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v))
                return v;

            string fallback = LookupDefault(key);

            if (fallback != null) return fallback;

            if (warned.Add(key))
                Debug.LogWarning($"[MenuTexts] 缺少文本键 \"{key}\"，界面会显示键名本身");

            return key;
        }

        /// <summary>这条键有没有非空的文案（资产或内置都算）。</summary>
        public bool HasValue(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;

            if (lookup.Count == 0) Rebuild();

            if (lookup.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v)) return true;

            return LookupDefault(key) != null;
        }

        public string Get(string key, params object[] args)
        {
            string raw = Get(key);

            if (args == null || args.Length == 0) return raw;

            try { return string.Format(raw, args); }
            catch (System.FormatException)
            {
                Debug.LogWarning($"[MenuTexts] 键 \"{key}\" 的占位符和参数数量对不上");
                return raw;
            }
        }

        /// <summary>
        /// 内置文案。资产里缺条目、或者条目值为空时，用这里补。
        /// </summary>
        static readonly (string key, string value)[] Defaults =
        {
            ("menu.title", "BROKEN TRACKS"),
            ("menu.subtitle", "局域网合作"),

            ("menu.name.label", "你的名字"),
            ("menu.name.placeholder", "Player"),

            ("menu.single", "单人游戏"),
            ("menu.host", "创建局域网游戏"),
            ("menu.join", "加入游戏"),

            ("join.title", "加入游戏"),
            ("join.address", "IP 地址"),
            ("join.port", "端口"),
            ("join.connect", "连接"),
            ("join.back", "返回"),
            ("join.list.title", "局域网里找到的游戏"),
            ("join.list.hint", "（每秒刷新）"),

            ("lobby.title", "大厅"),
            ("lobby.ready", "准备 / 取消准备"),
            ("lobby.start", "开始游戏（主机）"),
            ("lobby.leave", "离开大厅"),
            ("lobby.empty", "（还没有玩家）"),
            ("lobby.status.host", "已准备"),
            ("lobby.status.waiting", "等待中"),
            ("lobby.counter", "大厅   {0}/{1}   种子 {2}"),
            ("lobby.entry", "{0}{1}   {2}   client {3}"),
            ("lobby.entry.host", "{0}{1}   {2}   client {3}"),

            ("error.title", "出错了"),
            ("error.back", "返回主菜单"),

            ("loading.title", "正在加载…"),

            ("pause.title", "已暂停"),
            ("pause.waiting", "世界已停止"),
            ("pause.waitingOthers", "等待其他玩家…"),
            ("pause.hint", "按 Esc 取消暂停"),
            ("pause.row.paused", "已暂停"),
            ("pause.row.active", "游戏中"),
            ("pause.row.you", "（你）"),
            ("pause.row.disconnected", "已断开"),

            ("net.host.online", "主机在线  {0}:{1}   局域网内其他玩家可用「加入游戏」或从发现列表选择"),
            ("net.connecting", "正在连接 {0}:{1}…"),

            ("err.version", "版本不一致：主机 {0}，本机 {1}"),
            ("err.full", "大厅已满（上限 {0} 人）"),
            ("err.started", "游戏已经开始，无法加入"),
            ("err.timeout", "连接超时"),
            ("err.host.left", "与主机断开连接"),
            ("err.host.failed", "主机启动失败，端口 {0} 可能被占用"),
            ("err.client.failed", "连接失败"),
            ("err.single.failed", "单人启动失败"),
            ("err.password", "密码错误"),
        };

        static string LookupDefault(string key)
        {
            for (int i = 0; i < Defaults.Length; i++)
            {
                if (Defaults[i].key == key) return Defaults[i].value;
            }

            return null;
        }

        /// <summary>整体用内置文案铺一遍。</summary>
        void FillDefaults()
        {
            var list = new List<Entry>(Defaults.Length);

            for (int i = 0; i < Defaults.Length; i++)
            {
                list.Add(new Entry { key = Defaults[i].key, value = Defaults[i].value });
            }

            entries = list.ToArray();
        }

        /// <summary>
        /// 把值为空的条目填上内置文案，并补上完全缺失的条目。
        /// 已经有非空值的条目一律不动，所以可以重复调用。
        /// 返回改动了几条。
        /// </summary>
        public int FillEmpties()
        {
            if (entries == null)
            {
                FillDefaults();
                return Defaults.Length;
            }

            var have = new HashSet<string>();

            for (int i = 0; i < entries.Length; i++)
            {
                var e = entries[i];
                if (e == null || string.IsNullOrEmpty(e.key)) continue;
                have.Add(e.key);
            }

            var list = new List<Entry>(entries);
            int changed = 0;

            // 已有条目的空值
            for (int i = 0; i < list.Count; i++)
            {
                var e = list[i];
                if (e == null || string.IsNullOrEmpty(e.key)) continue;
                if (!string.IsNullOrWhiteSpace(e.value)) continue;

                string d = LookupDefault(e.key);
                if (d == null) continue;

                e.value = d;
                changed++;
            }

            // 完全缺失的条目
            for (int i = 0; i < Defaults.Length; i++)
            {
                if (have.Contains(Defaults[i].key)) continue;

                list.Add(new Entry { key = Defaults[i].key, value = Defaults[i].value });
                changed++;
            }

            entries = list.ToArray();
            Rebuild();

            return changed;
        }
    }
}
