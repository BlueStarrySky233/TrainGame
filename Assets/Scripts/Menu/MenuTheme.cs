using UnityEngine;
using TMPro;

namespace BrokenTracks.Menu
{
    /// <summary>
    /// 菜单外观。所有颜色、字体、字号、间距、精灵都在这里，
    /// 改这个资产就改整个菜单，不用碰任何脚本。
    ///
    /// 默认值复刻的是重建前那套深色界面。
    /// </summary>
    [CreateAssetMenu(fileName = "MenuTheme", menuName = "BrokenTracks/Menu Theme")]
    public class MenuTheme : ScriptableObject
    {
        public const string ResourcePath = "MenuTheme";

        [Header("颜色")]
        public Color background = new Color(0.06f, 0.07f, 0.08f, 1f);
        public Color panel = new Color(0.10f, 0.11f, 0.13f, 1f);
        public Color text = Color.white;
        public Color textMuted = new Color(0.65f, 0.68f, 0.72f, 1f);
        public Color textFaint = new Color(0.55f, 0.60f, 0.66f, 1f);
        public Color accent = new Color(0.95f, 0.72f, 0.30f, 1f);
        public Color error = new Color(1f, 0.55f, 0.45f, 1f);

        [Header("按钮颜色")]
        public Color buttonNormal = new Color(0.16f, 0.18f, 0.21f, 1f);
        public Color buttonHover = new Color(0.22f, 0.25f, 0.29f, 1f);
        public Color buttonPressed = new Color(0.12f, 0.14f, 0.16f, 1f);
        public Color buttonDisabled = new Color(0.12f, 0.13f, 0.14f, 1f);
        public Color buttonText = Color.white;

        [Header("输入框")]
        public Color inputBackground = new Color(0.12f, 0.13f, 0.15f, 1f);
        public Color inputPlaceholder = new Color(0.50f, 0.52f, 0.55f, 1f);

        [Header("字体")]
        [Tooltip("标题用。留空则退回 TMP 默认字体")]
        public TMP_FontAsset titleFont;

        [Tooltip("正文和按钮用")]
        public TMP_FontAsset bodyFont;

        [Header("字号")]
        public float sizeTitle = 54f;
        public float sizeHeading = 34f;
        public float sizeSubHeading = 28f;
        public float sizeBody = 18f;
        public float sizeButton = 18f;
        public float sizeSmall = 15f;
        public float sizeTiny = 13f;

        [Header("间距")]
        public float spacingTight = 4f;
        public float spacingNormal = 8f;
        public float spacingLoose = 16f;
        public float buttonHeight = 54f;
        public float inputHeight = 44f;
        public float buttonWidth = 320f;

        [Header("精灵（可留空）")]
        public Sprite panelSprite;
        public Sprite buttonSprite;
        public Sprite inputSprite;
        public Sprite logo;

        [Header("按钮过渡")]
        public float colorFadeDuration = 0.08f;

        static MenuTheme cached;

        public static MenuTheme Load()
        {
            if (cached != null) return cached;

            cached = Resources.Load<MenuTheme>(ResourcePath);

            if (cached == null)
            {
                cached = CreateInstance<MenuTheme>();
                cached.name = "MenuTheme (runtime default)";
            }

            return cached;
        }

        /// <summary>按角色取字号。</summary>
        public float SizeFor(ThemedElement.Role role)
        {
            switch (role)
            {
                case ThemedElement.Role.Title: return sizeTitle;
                case ThemedElement.Role.Heading: return sizeHeading;
                case ThemedElement.Role.SubHeading: return sizeSubHeading;
                case ThemedElement.Role.Button: return sizeButton;
                case ThemedElement.Role.Small: return sizeSmall;
                case ThemedElement.Role.Tiny: return sizeTiny;
                default: return sizeBody;
            }
        }

        /// <summary>按角色取字体颜色。</summary>
        public Color ColorFor(ThemedElement.Role role)
        {
            switch (role)
            {
                case ThemedElement.Role.Title: return text;
                case ThemedElement.Role.Heading: return text;
                case ThemedElement.Role.SubHeading: return text;
                case ThemedElement.Role.Muted: return textMuted;
                case ThemedElement.Role.Faint: return textFaint;
                case ThemedElement.Role.Accent: return accent;
                case ThemedElement.Role.Error: return error;
                case ThemedElement.Role.Button: return buttonText;
                case ThemedElement.Role.Panel: return text;
                default: return text;
            }
        }

        /// <summary>按角色取字体资源。</summary>
        public TMP_FontAsset FontFor(ThemedElement.Role role)
        {
            bool isTitle = role == ThemedElement.Role.Title ||
                           role == ThemedElement.Role.Heading ||
                           role == ThemedElement.Role.SubHeading;

            return isTitle ? titleFont : bodyFont;
        }
    }
}
