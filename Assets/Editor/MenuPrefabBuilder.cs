#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace BrokenTracks.EditorTools
{
    /// <summary>
    /// 生成菜单用的两个列表条目预制体。
    ///
    /// 只建预制体，不碰场景。建完之后菜单脚本会把它们实例化到
    /// 大厅玩家列表和局域网发现列表里。
    /// </summary>
    public static class MenuPrefabBuilder
    {
        const string Dir = "Assets/Prefabs/Menu";

        [MenuItem("BrokenTracks/重建菜单预制体")]
        public static void RebuildAll()
        {
            EnsureDir();
            BuildPlayerEntry();
            BuildLanEntry();

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            Debug.Log("[MenuPrefabBuilder] 两个预制体已生成在 " + Dir);
        }

        static void EnsureDir()
        {
            if (!AssetDatabase.IsValidFolder("Assets/Prefabs"))
                AssetDatabase.CreateFolder("Assets", "Prefabs");

            if (!AssetDatabase.IsValidFolder(Dir))
                AssetDatabase.CreateFolder("Assets/Prefabs", "Menu");
        }

        static void BuildPlayerEntry()
        {
            var root = new GameObject("LobbyPlayerEntry", typeof(RectTransform));

            var rt = root.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(420f, 32f);

            var hlg = root.AddComponent<HorizontalLayoutGroup>();
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.spacing = 8f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            var le = root.AddComponent<LayoutElement>();
            le.minHeight = 32f;
            le.preferredHeight = 32f;

            AddLabel(root.transform, "Name", 220f);
            AddLabel(root.transform, "Status", 90f);
            AddLabel(root.transform, "HostTag", 70f);

            Save(root, Dir + "/LobbyPlayerEntry.prefab");
        }

        static void BuildLanEntry()
        {
            var root = new GameObject("LanGameEntry", typeof(RectTransform),
                                      typeof(Image), typeof(Button));

            var rt = root.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(420f, 44f);

            var img = root.GetComponent<Image>();
            img.color = new Color(0.16f, 0.18f, 0.21f, 1f);

            var btn = root.GetComponent<Button>();
            btn.targetGraphic = img;

            var le = root.AddComponent<LayoutElement>();
            le.minHeight = 44f;
            le.preferredHeight = 44f;

            var label = AddLabel(root.transform, "Label", 420f);

            // 这条要铺满整行，不用 LayoutElement
            var labelRt = label.rectTransform;
            labelRt.anchorMin = Vector2.zero;
            labelRt.anchorMax = Vector2.one;
            labelRt.offsetMin = new Vector2(12f, 0f);
            labelRt.offsetMax = new Vector2(-12f, 0f);

            Save(root, Dir + "/LanGameEntry.prefab");
        }

        static TextMeshProUGUI AddLabel(Transform parent, string name, float width)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);

            var rt = go.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(width, 32f);

            var t = go.GetComponent<TextMeshProUGUI>();
            t.fontSize = 16f;
            t.alignment = TextAlignmentOptions.Left;
            t.color = Color.white;
            t.text = "";

            var le = go.AddComponent<LayoutElement>();
            le.preferredWidth = width;
            le.minHeight = 32f;

            return t;
        }

        static void Save(GameObject root, string path)
        {
            PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
        }
    }
}
#endif
