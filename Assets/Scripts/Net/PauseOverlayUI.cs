using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;
using BrokenTracks.Menu;

namespace BrokenTracks.Net
{
    /// <summary>
    /// 暂停面板。
    ///
    /// 全运行时生成，不改场景：只要有这个组件就能工作，
    /// 换主题只要改 MenuTheme，换文案只要改 MenuTexts。
    /// 单人模式下不会出现——TrainNet 不活跃时整个组件什么都不做。
    ///
    /// 显示两种状态：
    ///   全员暂停  → 世界停住，面板列出每个人的状态
    ///   只有自己暂停 → 世界还在跑，面板提示还在等谁
    /// </summary>
    [DefaultExecutionOrder(200)]
    public class PauseOverlayUI : MonoBehaviour
    {
        [Tooltip("面板最大宽度。分辨率变化时按比例缩放")]
        [SerializeField] float panelWidth = 420f;

        Canvas canvas;
        CanvasGroup group;
        Image backdrop;
        Image panel;
        TMP_Text titleLabel;
        TMP_Text stateLabel;
        TMP_Text listLabel;
        TMP_Text hintLabel;

        bool built;
        bool shown;

        /// <summary>取一条文案。MenuTexts 是实例方法，Load 内部有缓存。</summary>
        static string Text(string key) => MenuTexts.Load().Get(key);

        void Start() => Build();

        void Build()
        {
            if (built) return;

            built = true;

            var theme = MenuTheme.Load();

            var go = new GameObject("PauseCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(CanvasGroup));

            go.transform.SetParent(transform, false);

            canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 500;

            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, 720f);
            scaler.matchWidthOrHeight = 0.5f;

            group = go.GetComponent<CanvasGroup>();
            group.alpha = 0f;
            group.blocksRaycasts = false;
            group.interactable = false;

            // 背景压暗
            backdrop = NewImage(go.transform, "Backdrop", new Color(0f, 0f, 0f, 0.55f));
            Stretch(backdrop.rectTransform);

            // 面板
            panel = NewImage(go.transform, "Panel",
                             theme != null ? theme.panel : new Color(0.10f, 0.11f, 0.13f, 0.96f));

            panel.sprite = theme != null ? theme.panelSprite : null;
            panel.type = Image.Type.Sliced;

            var pr = panel.rectTransform;
            pr.anchorMin = new Vector2(0.5f, 0.5f);
            pr.anchorMax = new Vector2(0.5f, 0.5f);
            pr.pivot = new Vector2(0.5f, 0.5f);
            pr.sizeDelta = new Vector2(panelWidth, 300f);
            pr.anchoredPosition = Vector2.zero;

            float pad = theme != null ? theme.spacingLoose : 16f;

            // 标题
            titleLabel = NewText(pr, "Title",
                                 Text("pause.title"),
                                 theme != null ? theme.sizeHeading : 34f,
                                 theme != null ? theme.text : Color.white,
                                 theme,
                                 TextAlignmentOptions.Center);

            Anchor(titleLabel.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f),
                   new Vector2(pad, -pad), new Vector2(-pad, -pad - 44f));

            // 状态（世界停了 / 还在跑）
            stateLabel = NewText(pr, "State",
                                 Text("pause.waiting"),
                                 theme != null ? theme.sizeBody : 18f,
                                 theme != null ? theme.accent : Color.yellow,
                                 theme,
                                 TextAlignmentOptions.Center);

            Anchor(stateLabel.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f),
                   new Vector2(pad, -pad - 50f), new Vector2(-pad, -pad - 78f));

            // 玩家列表
            listLabel = NewText(pr, "List",
                                string.Empty,
                                theme != null ? theme.sizeBody : 18f,
                                theme != null ? theme.textMuted : Color.gray,
                                theme,
                                TextAlignmentOptions.TopLeft);

            Anchor(listLabel.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f),
                   new Vector2(pad * 2f, -pad - 92f), new Vector2(-pad * 2f, -pad - 210f));

            // 提示
            hintLabel = NewText(pr, "Hint",
                                Text("pause.hint"),
                                theme != null ? theme.sizeSmall : 15f,
                                theme != null ? theme.textFaint : Color.gray,
                                theme,
                                TextAlignmentOptions.Center);

            Anchor(hintLabel.rectTransform, new Vector2(0f, 0f), new Vector2(1f, 0f),
                   new Vector2(pad, pad), new Vector2(-pad, pad + 24f));

            ApplyVisibility(false, true);
        }

        void Update()
        {
            if (!built) return;

            var net = TrainNet.Instance;

            // 单人、或者还没进游戏：不显示
            if (net == null || !net.IsActive)
            {
                ApplyVisibility(false);
                return;
            }

            // 只有自己暂停时世界还在跑，那也得让玩家知道在等谁；
            // 全员暂停时世界已经停了
            if (!net.IsPaused && !net.IsLocalPaused)
            {
                ApplyVisibility(false);
                return;
            }

            Refresh(net);
            ApplyVisibility(true);
        }

        void Refresh(TrainNet net)
        {
            stateLabel.text = net.IsPaused
                ? Text("pause.waiting")
                : Text("pause.waitingOthers");

            stateLabel.color = net.IsPaused
                ? (MenuTheme.Load() is { } t1 ? t1.accent : Color.yellow)
                : (MenuTheme.Load() is { } t2 ? t2.textMuted : Color.gray);

            hintLabel.text = net.IsLocalPaused
                ? Text("pause.hint")
                : string.Empty;

            // 每个人一行：名字 + 状态
            var players = LobbyState.Players;
            int mask = net.PausedMask;

            var nm = NetworkManager.Singleton;
            ulong local = nm != null ? nm.LocalClientId : 0;

            var sb = listScratch;
            sb.Clear();

            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];

                bool paused = (mask & (1 << (int)p.ClientId)) != 0;

                sb.Append(paused ? "● " : "○ ");
                sb.Append(string.IsNullOrEmpty(p.Name) ? $"Player {p.ClientId}" : p.Name);

                if (p.ClientId == local) sb.Append(Text("pause.row.you"));

                sb.Append("   ").Append(Text(paused
                    ? "pause.row.paused"
                    : "pause.row.active"));

                if (i < players.Count - 1) sb.Append('\n');
            }

            if (players.Count == 0) sb.Append(Text("lobby.empty"));

            listLabel.text = sb.ToString();

            // 按人数调整面板高度，不用滚动条
            float rowHeight = 26f;
            float bodyHeight = Mathf.Max(1, players.Count) * rowHeight;
            float total = 92f + bodyHeight + 80f;

            panel.rectTransform.sizeDelta = new Vector2(panelWidth, Mathf.Max(240f, total));
        }

        readonly System.Text.StringBuilder listScratch = new System.Text.StringBuilder(256);

        /// <summary>
        /// 显隐切换。force 用于构建结束时把初始状态真正应用一次——
        /// 否则 shown 的默认值和实际画布状态对不上，第一次切换会被当成
        /// "状态没变"直接跳过，画布就一直开着白占渲染。
        /// </summary>
        void ApplyVisibility(bool show, bool force = false)
        {
            if (!force && show == shown) return;

            shown = show;

            if (group != null)
            {
                group.alpha = show ? 1f : 0f;
                group.blocksRaycasts = show;
                group.interactable = show;
            }

            if (canvas != null) canvas.enabled = show;
        }

        // ── 构建辅助 ──

        static Image NewImage(Transform parent, string name, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));

            go.transform.SetParent(parent, false);

            var img = go.GetComponent<Image>();
            img.color = color;

            return img;
        }

        static TMP_Text NewText(Transform parent, string name, string content,
                                float size, Color color, MenuTheme theme,
                                TextAlignmentOptions align)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer));

            go.transform.SetParent(parent, false);

            var t = go.AddComponent<TextMeshProUGUI>();

            t.text = content;
            t.fontSize = size;
            t.color = color;
            t.alignment = align;
            t.enableWordWrapping = true;
            t.raycastTarget = false;

            var font = theme != null ? theme.bodyFont : null;

            if (font == null) font = TMP_Settings.defaultFontAsset;
            if (font != null) t.font = font;

            return t;
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        static void Anchor(RectTransform rt, Vector2 anchorMin, Vector2 anchorMax,
                           Vector2 offsetMin, Vector2 offsetMax)
        {
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
        }
    }
}
