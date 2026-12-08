using UnityEngine;
using TMPro;

namespace BrokenTracks.Menu
{
    /// <summary>
    /// 把一个 TMP 文本绑到 MenuTexts 里的某个键。
    ///
    /// 界面里不写死任何字符串：改文本只改 MenuTexts 资产。
    /// 找不到键就显示键名并在 Console 报一次警告，不会静默空白。
    ///
    /// 带占位符的键可以用 SetArgs 传参，例如 "err.full" 的 {0}。
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(TMP_Text))]
    public class LocalizedText : MonoBehaviour
    {
        [SerializeField] string key = "";

        [Tooltip("勾上后不在编辑器里刷新，只运行时应用")]
        [SerializeField] bool runtimeOnly = false;

        [SerializeField] MenuTexts texts;

        TMP_Text label;
        object[] args;

        public string Key => key;

        MenuTexts Texts
        {
            get
            {
                if (texts != null) return texts;
                return MenuTexts.Load();
            }
        }

        void Awake()
        {
            label = GetComponent<TMP_Text>();
            Refresh();
        }

        void OnEnable()
        {
            if (label == null) label = GetComponent<TMP_Text>();

            if (Application.isPlaying || !runtimeOnly) Refresh();
        }

        void OnValidate()
        {
            if (runtimeOnly) return;

            if (label == null) label = GetComponent<TMP_Text>();

            Refresh();
        }

        /// <summary>换键。</summary>
        public void SetKey(string newKey)
        {
            key = newKey;
            Refresh();
        }

        /// <summary>设置占位符参数并立刻刷新。</summary>
        public void SetArgs(params object[] newArgs)
        {
            args = newArgs;
            Refresh();
        }

        /// <summary>把当前键和参数重新写进 TMP。</summary>
        public void Refresh()
        {
            if (label == null) label = GetComponent<TMP_Text>();
            if (label == null) return;

            var t = Texts;
            if (t == null) return;

            if (string.IsNullOrEmpty(key))
            {
                label.text = "";
                return;
            }

            string value = args != null && args.Length > 0 ? t.Get(key, args) : t.Get(key);

            if (label.text != value) label.text = value;
        }
    }
}
