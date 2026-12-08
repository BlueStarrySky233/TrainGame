using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BrokenTracks.Menu
{
    /// <summary>
    /// 面板导航。面板不写在枚举里，而是序列化成一个列表：
    /// 加一个面板 = 在 Inspector 里加一条，不用改代码。
    ///
    /// 按钮通过 UnityEvent 调 Show("panelId") 或 Back()，
    /// 所以在编辑器里就能把新按钮接到已有操作上。
    ///
    /// 面板根对象常驻场景（不实例化），切换只是 SetActive。
    /// </summary>
    [DisallowMultipleComponent]
    public class MenuPanelManager : MonoBehaviour
    {
        [System.Serializable]
        public class Panel
        {
            [Tooltip("面板 id。按钮的 Show 参数填这个字符串")]
            public string id = "";

            [Tooltip("面板根对象。整个面板的内容都放在它下面")]
            public GameObject root;

            [Tooltip("进入这个面板时默认选中的对象，用于键盘/手柄导航。可留空")]
            public Selectable defaultSelection;

            [Tooltip("进入这个面板时触发。可留空")]
            public UnityEngine.Events.UnityEvent onEnter;

            [Tooltip("离开这个面板时触发。可留空")]
            public UnityEngine.Events.UnityEvent onExit;
        }

        [Header("面板")]
        [SerializeField] List<Panel> panels = new List<Panel>();

        [Tooltip("启动时显示哪个面板")]
        [SerializeField] string startPanel = "";

        [Header("导航")]
        [Tooltip("按 Escape 时回到上一个面板。没有历史就不动")]
        [SerializeField] bool escapeGoesBack = true;

        [Tooltip("返回栈最多记几层")]
        [SerializeField] int historyDepth = 8;

        [Header("过渡（可选）")]
        [SerializeField] bool enableTransition = false;

        [Tooltip("0 = 只有淡入，1 = 只有切换。当前用 CanvasGroup 透明度")]
        [SerializeField] float transitionDuration = 0.15f;

        [SerializeField] AnimationCurve transitionCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);

        [Header("编辑器预览")]
        [Tooltip("不进 Play 模式就在编辑器里显示这个面板")]
        [SerializeField] string editorPreviewPanel = "";

        readonly List<string> history = new List<string>();

        string currentId;
        CanvasGroup currentGroup;
        float fadeTimer;
        bool fading;

        public string CurrentPanelId => currentId;

        void Awake()
        {
            // 先把所有面板关掉，避免编辑器里多个面板叠在一起
            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                if (p?.root == null) continue;

                if (p.root.activeSelf) p.root.SetActive(false);
            }

            string start = string.IsNullOrEmpty(startPanel) && panels.Count > 0
                ? panels[0].id
                : startPanel;

            // 立刻显示，不做淡入——游戏一开始就该是可见的
            ApplyCurrent(start, true, false);
        }

        void Update()
        {
            if (escapeGoesBack && Input.GetKeyDown(KeyCode.Escape))
                Back();
        }

        /// <summary>切到指定面板。id 不存在会记一条警告。</summary>
        public void Show(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                Debug.LogWarning("[MenuPanelManager] Show 收到空 id");
                return;
            }

            var target = Find(id);

            if (target == null)
            {
                Debug.LogWarning($"[MenuPanelManager] 找不到面板 \"{id}\"。" +
                                 "在 Manager 的 panels 列表里加一条");

                // 面板名可能被用作 id，也报一下已知的
                LogKnownPanels();
                return;
            }

            // 用面板里登记的真实 id 做比较和记录。
            // 调用方写 "Lobby"、列表里登记 "lobby" 时，
            // 必须认成同一个面板，否则界面停在原地
            string realId = target.id;

            if (realId == currentId) return;

            if (!string.IsNullOrEmpty(currentId))
            {
                history.Add(currentId);

                while (history.Count > Mathf.Max(1, historyDepth))
                    history.RemoveAt(0);
            }

            ApplyCurrent(realId, false, enableTransition);
        }

        /// <summary>回到历史里的上一个面板。没有历史就不动。</summary>
        public void Back()
        {
            if (history.Count == 0) return;

            string prev = history[history.Count - 1];
            history.RemoveAt(history.Count - 1);

            // 返回时不再往历史里压
            ApplyCurrent(prev, false, enableTransition);
        }

        /// <summary>清空返回栈，例如回到主菜单之后。</summary>
        public void ClearHistory() => history.Clear();

        Panel Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;

            string trimmed = id.Trim();

            // 先找完全一致的
            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                if (p == null) continue;
                if (p.id == trimmed) return p;
            }

            // 再找忽略大小写的。写 "Lobby" 而列表里是 "lobby" 属于常见笔误，
            // 静默失败比报错更难查，所以这里容忍
            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                if (p == null) continue;
                if (string.Equals(p.id, trimmed, System.StringComparison.OrdinalIgnoreCase))
                    return p;
            }

            return null;
        }

        void LogKnownPanels()
        {
            var sb = new System.Text.StringBuilder("[MenuPanelManager] 已知面板：");

            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                if (p == null) continue;

                sb.Append(p.id);

                if (p.root == null) sb.Append("(缺 root)");
                else if (!p.root.activeSelf) sb.Append("(隐藏)");

                if (i < panels.Count - 1) sb.Append(", ");
            }

            Debug.Log(sb.ToString());
        }

        void ApplyCurrent(string id, bool instant, bool animated)
        {
            var target = Find(id);
            if (target?.root == null) return;

            // 关掉当前
            if (!string.IsNullOrEmpty(currentId))
            {
                var old = Find(currentId);

                if (old?.root != null)
                {
                    old.onExit?.Invoke();
                    old.root.SetActive(false);
                }
            }

            currentId = id;

            target.root.SetActive(true);
            target.onEnter?.Invoke();

            // 默认选中，给键盘/手柄用
            if (target.defaultSelection != null && EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(null);
                EventSystem.current.SetSelectedGameObject(target.defaultSelection.gameObject);
            }

            if (animated && !instant && transitionDuration > 0.01f)
            {
                currentGroup = target.root.GetComponent<CanvasGroup>();

                if (currentGroup == null) currentGroup = target.root.AddComponent<CanvasGroup>();

                currentGroup.alpha = 0f;
                fadeTimer = 0f;
                fading = true;
            }
            else
            {
                currentGroup = null;
                fading = false;
            }
        }

        void LateUpdate()
        {
            if (!fading || currentGroup == null) return;

            fadeTimer += Time.unscaledDeltaTime;

            float t = Mathf.Clamp01(fadeTimer / Mathf.Max(0.01f, transitionDuration));

            currentGroup.alpha = transitionCurve.Evaluate(t);

            if (t >= 1f)
            {
                currentGroup.alpha = 1f;
                fading = false;
            }
        }

#if UNITY_EDITOR
        void OnValidate()
        {
            // 编辑器预览：不进 Play 就能看到某个面板
            if (Application.isPlaying) return;
            if (string.IsNullOrEmpty(editorPreviewPanel)) return;

            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                if (p?.root == null) continue;

                bool want = p.id == editorPreviewPanel;

                if (p.root.activeSelf != want) p.root.SetActive(want);
            }
        }
#endif
    }
}
