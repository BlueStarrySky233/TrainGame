using System.Collections.Generic;
using BrokenTracks.Menu;
using BrokenTracks.Net;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// 主菜单的行为。
///
/// 这个脚本不创建任何 UI：布局、文字、颜色、面板全部在场景和 ScriptableObject 里。
/// 它只做三件事：
///   1. 从序列化引用读界面状态（输入框内容、按钮按没按）
///   2. 调 NetBootstrap 启动单人／主机／客户端
///   3. 把网络状态和玩家列表写回界面
///
/// 面板切换交给 MenuPanelManager，文字交给 LocalizedText，
/// 外观交给 ThemedElement。这里不碰它们。
/// </summary>
public class MainMenuBehavior : MonoBehaviour
{
    [Header("面板")]
    [SerializeField] MenuPanelManager panelManager;

    [Tooltip("面板 id。必须和 MenuPanelManager.panels 里的 id 一致")]
    [SerializeField] string mainPanelId = "Main";
    [SerializeField] string joinPanelId = "Join";
    [SerializeField] string lobbyPanelId = "Lobby";
    [SerializeField] string errorPanelId = "Error";
    [SerializeField] string loadingPanelId = "Loading";

    [Header("主菜单")]
    [SerializeField] TMP_InputField nameField;
    [SerializeField] TMP_Text statusLabel;

    [Header("加入页")]
    [SerializeField] TMP_InputField addressField;
    [SerializeField] TMP_InputField portField;
    [SerializeField] Transform discoveryListRoot;
    [SerializeField] GameObject discoveryEmptyLabel;

    [Header("大厅")]
    [SerializeField] TMP_Text lobbyTitleLabel;
    [SerializeField] Transform playerListRoot;

    [Header("错误页")]
    [SerializeField] TMP_Text errorLabel;

    [Header("按钮")]
    [SerializeField] Button btnSingle;
    [SerializeField] Button btnHost;
    [SerializeField] Button btnJoin;
    [SerializeField] Button btnConnect;
    [SerializeField] Button btnReady;
    [SerializeField] Button btnStart;
    [SerializeField] Button btnLeave;
    [SerializeField] Button btnBackFromError;

    [Header("列表条目预制体")]
    [Tooltip("大厅里的一行玩家。留空则退化成纯文本拼接")]
    [SerializeField] GameObject playerEntryPrefab;

    [Tooltip("局域网发现列表的一行。留空则退化成纯文本拼接")]
    [SerializeField] GameObject lanEntryPrefab;

    [Header("设置")]
    [SerializeField] MenuSettings settings;

    NetBootstrap net;
    LanDiscovery discovery;

    bool localReady;
    float discoveryTimer;

    readonly List<GameObject> spawnedPlayerEntries = new List<GameObject>();
    readonly List<GameObject> spawnedLanEntries = new List<GameObject>();
    readonly List<LanDiscovery.Entry> discovered = new List<LanDiscovery.Entry>();

    string lastStatusKey;
    object[] lastStatusArgs;

    void Awake()
    {
        if (settings == null) settings = MenuSettings.Load();

        // 错误消息用 SetKey 换，这里先记着上一次的，避免每帧重设
    }

    void Start()
    {
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        EnsureNetwork();
        ApplyDefaults();
        WireButtons();
        ShowStartingPanel();
    }

    void EnsureNetwork()
    {
        net = NetBootstrap.Instance;

        // 静态引用可能是 null 但场景里其实有一个（域重载、销毁顺序等）
        if (net == null)
            net = FindFirstObjectByType<NetBootstrap>(FindObjectsInactive.Include);

        if (net == null)
        {
            var go = new GameObject("NetBootstrap");
            go.AddComponent<NetBootstrap>();

            // 不能用 AddComponent 的返回值：如果此时已经存在一个实例，
            // 新对象的 Awake 会判定重复并 Destroy 自己，
            // 但 AddComponent 仍然返回那个空壳，Manager 永远是 null
            net = NetBootstrap.Instance;
        }

        if (net == null)
        {
            Debug.LogError("[MainMenu] NetBootstrap 创建失败，菜单无法联网");
            return;
        }

        if (settings != null)
            net.GameSceneName = settings.gameSceneName;

        discovery = net.Discovery;
    }

    void ApplyDefaults()
    {
        if (settings == null) return;

        if (nameField != null && string.IsNullOrEmpty(nameField.text))
            nameField.text = settings.defaultPlayerName;

        if (addressField != null && string.IsNullOrEmpty(addressField.text))
            addressField.text = settings.defaultAddress;

        if (portField != null && string.IsNullOrEmpty(portField.text))
            portField.text = settings.ResolvePort().ToString();

        if (btnSingle != null) btnSingle.interactable = settings.enableSinglePlayer;
        if (btnHost != null) btnHost.interactable = settings.enableHost;
        if (btnJoin != null) btnJoin.interactable = settings.enableJoin;

        if (btnStart != null) btnStart.gameObject.SetActive(LobbyState.IsHost);
    }

    void WireButtons()
    {
        // 场景里的按钮已经在 Inspector 里连了 OnClick（持久监听）。
        // 这里只在按钮「没有」指向本组件的监听时才补一条，
        // 否则一次点击会调两遍——准备按钮就是这样一次 true 一次 false
        BindIfUnbound(btnSingle, OnSinglePlayer);
        BindIfUnbound(btnHost, OnHost);
        BindIfUnbound(btnJoin, OnShowJoin);
        BindIfUnbound(btnConnect, OnJoin);
        BindIfUnbound(btnReady, OnToggleReady);
        BindIfUnbound(btnStart, OnStartGame);
        BindIfUnbound(btnLeave, OnLeaveLobby);
        BindIfUnbound(btnBackFromError, OnBackFromError);
    }

    /// <summary>
    /// 按钮的 OnClick 里已经有指向本组件的持久监听就直接返回，
    /// 没有才用代码绑一条。两种接法都支持，但不会同时生效。
    /// </summary>
    void BindIfUnbound(Button b, UnityEngine.Events.UnityAction action)
    {
        if (b == null) return;

        int count = b.onClick.GetPersistentEventCount();

        for (int i = 0; i < count; i++)
        {
            if (b.onClick.GetPersistentTarget(i) == (UnityEngine.Object)this) return;
        }

        b.onClick.AddListener(action);
    }

    void ShowStartingPanel()
    {
        if (panelManager == null) return;

        string id = net != null && net.Manager != null && net.Manager.IsServer
            ? lobbyPanelId
            : mainPanelId;

        panelManager.Show(id);
    }

    // ── 生命周期 ──

    void Update()
    {
        if (net == null) return;

        PollConnection();
        RefreshStatus();
        RefreshLobby();
        TickDiscoveryList();
        ApplyHostOnlyVisibility();
    }

    void OnDestroy()
    {
        // 回菜单再进游戏时，按钮上的监听要清掉，否则会叠加
        RemoveListener(btnSingle, OnSinglePlayer);
        RemoveListener(btnHost, OnHost);
        RemoveListener(btnJoin, OnShowJoin);
        RemoveListener(btnConnect, OnJoin);
        RemoveListener(btnReady, OnToggleReady);
        RemoveListener(btnStart, OnStartGame);
        RemoveListener(btnLeave, OnLeaveLobby);
        RemoveListener(btnBackFromError, OnBackFromError);

        ClearAllEntries();
    }

    static void RemoveListener(Button b, UnityEngine.Events.UnityAction action)
    {
        if (b == null) return;
        b.onClick.RemoveListener(action);
    }

    // ── 连接状态 ──

    void PollConnection()
    {
        var m = net.Manager;
        if (m == null) return;

        // 客户端连上之后进大厅
        if (net.CurrentMode == NetBootstrap.Mode.Client && m.IsConnectedClient)
        {
            if (panelManager != null && panelManager.CurrentPanelId != lobbyPanelId)
                panelManager.Show(lobbyPanelId);

            return;
        }

        // 已经在游戏里但连接断了
        if (net.CurrentMode != NetBootstrap.Mode.None && !m.IsListening)
        {
            string msg = net.LastError;

            if (string.IsNullOrEmpty(msg))
                msg = "err.host.left";

            OpenError(msg);
        }
    }

    void OpenError(string textKey, params object[] args)
    {
        if (panelManager != null) panelManager.Show(errorPanelId);

        if (errorLabel == null) return;

        var lt = errorLabel.GetComponent<LocalizedText>();

        if (lt == null)
        {
            errorLabel.text = textKey;
            return;
        }

        // 带点号的是文本键，走 MenuTexts；不带的当作已经写好的句子直接显示
        if (!string.IsNullOrEmpty(textKey) && textKey.IndexOf('.') >= 0)
        {
            lt.SetKey(textKey);

            if (args != null && args.Length > 0) lt.SetArgs(args);
        }
        else
        {
            lt.SetKey("");
            errorLabel.text = textKey;
        }
    }

    // ── 动作 ──

    void OnSinglePlayer()
    {
        if (settings != null) net.GameSceneName = settings.gameSceneName;

        net.PlayerName = ResolveName();

        if (!net.StartSinglePlayer())
        {
            OpenError("err.single.failed");
            return;
        }

        LoadGame();
    }

    void OnHost()
    {
        if (settings != null) net.GameSceneName = settings.gameSceneName;

        // 已经是主机在跑了（比如上一次点了但没切面板），
        // 直接回大厅，不再重新启动一个
        var m = net.Manager;

        if (m != null && m.IsListening && net.CurrentMode == NetBootstrap.Mode.Host)
        {
            if (panelManager != null) panelManager.Show(lobbyPanelId);
            return;
        }

        net.PlayerName = ResolveName();

        if (!net.StartHost())
        {
            string key = string.IsNullOrEmpty(net.LastError) ? "err.host.failed" : net.LastError;

            // LastError 里可能是键名，也可能是句子；OpenError 会按有没有点号区分
            if (key.IndexOf('.') >= 0)
                OpenError(key, NetSettings.Load().port);
            else
                OpenError(key);

            return;
        }

        if (panelManager != null) panelManager.Show(lobbyPanelId);
    }

    /// <summary>
    /// 主菜单的「加入游戏」按钮。方法名必须和场景里 Inspector 连的
    /// 持久监听一致，改名会让那条连线指向不存在的方法
    /// </summary>
    void OnShowJoin()
    {
        if (panelManager != null) panelManager.Show(joinPanelId);

        StartDiscoveryListening();
    }

    void OnJoin()
    {
        net.PlayerName = ResolveName();

        string addr = addressField != null ? addressField.text.Trim() : "";
        string portText = portField != null ? portField.text.Trim() : "";

        if (string.IsNullOrEmpty(addr) && settings != null)
            addr = settings.defaultAddress;

        ushort port = NetSettings.Load().port;

        if (settings != null && settings.IsPortValid(portText, out var parsed))
            port = parsed;
        else if (settings != null && !string.IsNullOrEmpty(portText))
        {
            // 端口不合法：不发起连接，直接提示
            OpenError("err.client.failed");
            return;
        }

        var ns = NetSettings.Load();

        if (port != ns.port)
        {
            // 端口是 Transport 的全局设置，连之前改
            ns.port = port;
            if (net.Settings != null) net.Settings.port = port;
        }

        if (!net.StartClient(addr))
        {
            OpenError("err.client.failed");
            return;
        }

        StopDiscoveryListening();
    }

    void OnToggleReady()
    {
        localReady = !localReady;

        var m = net.Manager;

        if (m == null) return;

        // 本地先改，界面立刻有反馈
        LobbyState.SetReady(m.LocalClientId, localReady);

        if (m.IsServer)
        {
            // 主机改自己的状态，直接广播给所有人
            net.RequestLobbyRebroadcast();
        }
        else
        {
            // 客户端必须告诉主机，否则主机那边根本不知道按过准备。
            // 之前的版本只改了本地静态类，主机永远收不到
            net.SendReadyToServer(localReady);
        }
    }

    void OnStartGame()
    {
        if (net == null) return;

        if (settings != null && LobbyState.PlayerCount < settings.minPlayersToStart)
            return;

        net.StartGame();
    }

    void OnLeaveLobby()
    {
        net.Shutdown();
        localReady = false;

        if (panelManager != null)
        {
            panelManager.ClearHistory();
            panelManager.Show(mainPanelId);
        }
    }

    void OnBackFromError()
    {
        if (panelManager != null)
        {
            panelManager.ClearHistory();
            panelManager.Show(mainPanelId);
        }
    }

    void LoadGame()
    {
        string sceneName = settings != null ? settings.gameSceneName : "SampleScene";

        var m = net.Manager;

        if (m != null && m.IsServer)
            m.SceneManager.LoadScene(sceneName, LoadSceneMode.Single);
        else
            SceneManager.LoadScene(sceneName);
    }

    string ResolveName()
    {
        string raw = nameField != null ? nameField.text : "";

        return settings != null ? settings.SanitizeName(raw) : raw;
    }

    // ── 状态显示 ──

    void RefreshStatus()
    {
        if (statusLabel == null || net == null) return;

        var m = net.Manager;
        if (m == null) return;

        string key = null;
        object[] args = null;

        if (net.CurrentMode == NetBootstrap.Mode.Client && !m.IsConnectedClient)
        {
            key = "net.connecting";
            args = new object[]
            {
                addressField != null ? addressField.text : "",
                portField != null ? portField.text : "",
            };
        }
        else if (net.CurrentMode == NetBootstrap.Mode.Host)
        {
            key = "net.host.online";
            args = new object[]
            {
                discovery != null ? discovery.LocalIp : "?",
                NetSettings.Load().port,
            };
        }

        if (key == lastStatusKey && SameArgs(args, lastStatusArgs)) return;

        lastStatusKey = key;
        lastStatusArgs = args;

        var lt = statusLabel.GetComponent<LocalizedText>();

        if (lt != null)
        {
            if (string.IsNullOrEmpty(key))
            {
                lt.SetKey("");
            }
            else
            {
                lt.SetKey(key);
                lt.SetArgs(args);
            }
        }
    }

    static bool SameArgs(object[] a, object[] b)
    {
        if (a == null && b == null) return true;
        if (a == null || b == null) return false;
        if (a.Length != b.Length) return false;

        for (int i = 0; i < a.Length; i++)
        {
            if (!Equals(a[i], b[i])) return false;
        }

        return true;
    }

    void RefreshLobby()
    {
        if (net == null) return;

        var m = net.Manager;

        if (m == null) return;
        if (panelManager != null && panelManager.CurrentPanelId != lobbyPanelId) return;

        var players = LobbyState.Players;

        if (lobbyTitleLabel != null)
        {
            var lt = lobbyTitleLabel.GetComponent<LocalizedText>();

            if (lt != null)
            {
                lt.SetKey("lobby.counter");
                lt.SetArgs(players.Count, NetSettings.Load().maxPlayers, LobbyState.WorldSeed);
            }
            else
            {
                lobbyTitleLabel.text = $"大厅   {players.Count}/{NetSettings.Load().maxPlayers}   " +
                                       $"种子 {LobbyState.WorldSeed}";
            }
        }

        RebuildPlayerList(players);
    }

    int lastPlayerSignature = -1;

    void RebuildPlayerList(IReadOnlyList<LobbyState.Player> players)
    {
        if (playerListRoot == null) return;

        // 玩家列表没变化就不重建，避免每帧实例化
        int sig = players.Count;

        for (int i = 0; i < players.Count; i++)
        {
            var p = players[i];
            sig = sig * 31 + (int)p.ClientId;
            sig = sig * 31 + (p.Ready ? 1 : 0);
            sig = sig * 31 + (string.IsNullOrEmpty(p.Name) ? 0 : p.Name.GetHashCode());
        }

        if (sig == lastPlayerSignature) return;

        lastPlayerSignature = sig;

        ClearPlayerEntries();

        if (playerEntryPrefab == null || playerListRoot == null) return;

        for (int i = 0; i < players.Count; i++)
        {
            var p = players[i];

            var go = Instantiate(playerEntryPrefab, playerListRoot);
            go.SetActive(true);

            spawnedPlayerEntries.Add(go);

            FillPlayerEntry(go, p);
        }
    }

    void FillPlayerEntry(GameObject entry, LobbyState.Player p)
    {
        // 优先用 LocalizedText；没有就退回到名字里带 hint 的 TMP
        var label = entry.GetComponent<TMP_Text>();

        if (label != null)
        {
            var lt = label.GetComponent<LocalizedText>();

            if (lt != null)
            {
                lt.SetKey(p.IsHost ? "lobby.entry.host" : "lobby.entry");
                lt.SetArgs(p.Name, p.Ready ? "✔" : "…", p.IsHost ? "HOST" : "", p.ClientId);
                return;
            }

            label.text = $"{(p.IsHost ? "★ " : "  ")}{p.Name}   " +
                         $"{(p.Ready ? "已准备" : "等待中")}   client {p.ClientId}";

            return;
        }

        // 子物体里找名字带这些关键字的文本
        var texts = entry.GetComponentsInChildren<TMP_Text>(true);

        for (int i = 0; i < texts.Length; i++)
        {
            var t = texts[i];
            string n = t.name.ToLowerInvariant();

            if (n.Contains("name")) t.text = p.Name;
            else if (n.Contains("status") || n.Contains("ready"))
                t.text = p.Ready ? "已准备" : "等待中";
            else if (n.Contains("id")) t.text = p.ClientId.ToString();
            else if (n.Contains("host")) t.text = p.IsHost ? "HOST" : "";
        }
    }

    // ── 局域网发现 ──

    void StartDiscoveryListening()
    {
        if (discovery == null) return;

        discovery.StartListening();
        discoveryTimer = 0f;
    }

    void StopDiscoveryListening()
    {
        if (discovery == null) return;

        discovery.StopListening();
        ClearLanEntries();
        discovered.Clear();
    }

    void TickDiscoveryList()
    {
        if (discovery == null || discoveryListRoot == null) return;
        if (panelManager == null || panelManager.CurrentPanelId != joinPanelId) return;

        if (settings != null && settings.discoveryRefreshInterval > 0f)
        {
            discoveryTimer -= Time.unscaledDeltaTime;
            if (discoveryTimer > 0f) return;
            discoveryTimer = settings.discoveryRefreshInterval;
        }

        var entries = discovery.Entries;

        int max = settings != null ? settings.discoveryMaxEntries : 8;

        int count = Mathf.Min(entries.Count, Mathf.Max(1, max));

        if (count == discovered.Count && count > 0) return;   // 数量没变就不重建

        discovered.Clear();

        for (int i = 0; i < count; i++) discovered.Add(entries[i]);

        ClearLanEntries();

        if (discoveryEmptyLabel != null)
            discoveryEmptyLabel.SetActive(count == 0);

        if (lanEntryPrefab == null) return;

        for (int i = 0; i < count; i++)
        {
            var e = entries[i];

            var go = Instantiate(lanEntryPrefab, discoveryListRoot);
            go.SetActive(true);

            spawnedLanEntries.Add(go);

            FillLanEntry(go, e);
        }
    }

    void FillLanEntry(GameObject entry, LanDiscovery.Entry e)
    {
        var label = entry.GetComponentInChildren<TMP_Text>(true);

        if (label != null)
            label.text = $"{e.Name}   {e.Players}/{e.MaxPlayers}   {e.Address}:{e.Port}";

        var btn = entry.GetComponentInChildren<Button>(true);

        if (btn != null)
        {
            btn.onClick.RemoveAllListeners();

            btn.onClick.AddListener(() =>
            {
                if (addressField != null) addressField.text = e.Address;
                if (portField != null) portField.text = e.Port.ToString();

                OnJoin();
            });
        }
    }

    /// <summary>清掉大厅玩家条目，并强制下次重建。</summary>
    void ClearPlayerEntries()
    {
        for (int i = 0; i < spawnedPlayerEntries.Count; i++)
        {
            var go = spawnedPlayerEntries[i];
            if (go != null) Destroy(go);
        }

        spawnedPlayerEntries.Clear();

        lastPlayerSignature = -1;
    }

    /// <summary>
    /// 清掉局域网发现条目。
    /// 只销毁物体，不动 discovered 列表——那个是"上次渲染了什么"的记录，
    /// 由 TickDiscoveryList 自己维护。这里跟着清会让它每帧都判定成"有变化"。
    /// </summary>
    void ClearLanEntries()
    {
        for (int i = 0; i < spawnedLanEntries.Count; i++)
        {
            var go = spawnedLanEntries[i];
            if (go != null) Destroy(go);
        }

        spawnedLanEntries.Clear();
    }

    /// <summary>两个列表都清掉。</summary>
    void ClearAllEntries()
    {
        ClearPlayerEntries();
        ClearLanEntries();
    }

    // ── 主机专属 UI ──

    void ApplyHostOnlyVisibility()
    {
        if (btnStart == null) return;

        bool isHost = LobbyState.IsHost;

        if (btnStart.gameObject.activeSelf != isHost)
            btnStart.gameObject.SetActive(isHost);
    }
}
