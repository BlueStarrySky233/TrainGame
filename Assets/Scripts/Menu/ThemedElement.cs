using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace BrokenTracks.Menu
{
    /// <summary>
    /// 把一个 UI 元素挂到主题上。角色决定它拿哪一组颜色／字号／字体。
    ///
    /// ExecuteAlways：在编辑器里改主题资产，场景里的元素立刻跟着变，
    /// 不用进 Play。想单独调某个元素就勾 overrideSelf，它会忽略主题。
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public class ThemedElement : MonoBehaviour
    {
        public enum Role
        {
            Title,
            Heading,
            SubHeading,
            Body,
            Small,
            Tiny,
            Muted,
            Faint,
            Accent,
            Error,
            Button,
            Panel,
            Input,
            Background,
        }

        [SerializeField] Role role = Role.Body;

        [Tooltip("勾上后不再跟随主题，用下面的覆盖值")]
        [SerializeField] bool overrideSelf = false;

        [SerializeField] Color overrideColor = Color.white;

        [SerializeField] float overrideFontSize = 0f;

        [SerializeField] TMP_FontAsset overrideFont;

        [SerializeField] MenuTheme theme;

        public Role CurrentRole => role;

        MenuTheme Theme
        {
            get
            {
                if (theme != null) return theme;
                return MenuTheme.Load();
            }
        }

        void OnEnable() => Apply();

        void OnValidate() => Apply();

        /// <summary>把主题应用到本物体上所有的 Graphic / TMP / Button。</summary>
        public void Apply()
        {
            var t = Theme;
            if (t == null) return;

            ApplyColor(t);
            ApplyText(t);
            ApplyButton(t);
            ApplySprite(t);
        }

        void ApplyColor(MenuTheme t)
        {
            Color c = overrideSelf ? overrideColor : t.ColorFor(role);

            // 背景和面板角色要覆盖所有 Image（包括没有文字的纯色块）
            bool paintImages =
                role == Role.Background || role == Role.Panel || role == Role.Input;

            var graphics = GetComponents<Graphic>();

            for (int i = 0; i < graphics.Length; i++)
            {
                var g = graphics[i];
                if (g == null) continue;

                // 按钮的 Image 由 Button 自己管，避免和它的颜色过渡打架
                if (!paintImages && g is Image && GetComponent<Button>() != null) continue;

                g.color = c;
            }
        }

        void ApplyText(MenuTheme t)
        {
            var tmp = GetComponent<TMP_Text>();
            if (tmp == null) return;

            if (overrideSelf)
            {
                if (overrideFont != null) tmp.font = overrideFont;
                if (overrideFontSize > 0f) tmp.fontSize = overrideFontSize;
                tmp.color = overrideColor;
                return;
            }

            var font = t.FontFor(role);
            if (font != null) tmp.font = font;

            float size = t.SizeFor(role);
            if (size > 0f) tmp.fontSize = size;

            tmp.color = t.ColorFor(role);
        }

        void ApplyButton(MenuTheme t)
        {
            var btn = GetComponent<Button>();
            if (btn == null) return;

            if (overrideSelf) return;

            var colors = btn.colors;
            colors.normalColor = t.buttonNormal;
            colors.highlightedColor = t.buttonHover;
            colors.pressedColor = t.buttonPressed;
            colors.selectedColor = t.buttonHover;
            colors.disabledColor = t.buttonDisabled;
            colors.colorMultiplier = 1f;
            colors.fadeDuration = t.colorFadeDuration;

            btn.colors = colors;

            var img = btn.targetGraphic as Image;

            if (img != null)
            {
                img.color = Color.white;   // 真正的颜色交给 ColorBlock
                if (t.buttonSprite != null) img.sprite = t.buttonSprite;
            }
        }

        void ApplySprite(MenuTheme t)
        {
            var img = GetComponent<Image>();
            if (img == null) return;

            Sprite s = null;

            switch (role)
            {
                case Role.Panel: s = t.panelSprite; break;
                case Role.Input: s = t.inputSprite; break;
                case Role.Button: s = t.buttonSprite; break;
            }

            if (s != null) img.sprite = s;
        }

        /// <summary>编辑器里的「重新应用主题」右键项。</summary>
        [ContextMenu("重新应用主题")]
        void ReapplyFromMenu()
        {
            Apply();

#if UNITY_EDITOR
            UnityEditor.EditorUtility.SetDirty(this);
            if (!Application.isPlaying)
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
#endif
        }
    }
}
