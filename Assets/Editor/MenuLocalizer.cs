#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using TMPro;
using BrokenTracks.Menu;

namespace BrokenTracks.EditorTools
{
    /// <summary>
    /// 给菜单里已有的 TMP 文本挂上 LocalizedText 并填好键。
    ///
    /// 只加组件、只写 LocalizedText 自己的字段，不改文本内容、
    /// 不动布局、不删任何对象。
    ///
    /// 可以重复跑：已经有 LocalizedText 的会跳过，只补没填的键。
    /// </summary>
    public static class MenuLocalizer
    {
        const string MenuScenePath = "Assets/Scenes/MainMenu.unity";

        /// <summary>路径 → 文本键。</summary>
        static readonly (string path, string key)[] Bindings =
        {
            // 主菜单
            ("MenuPanels/Panel_Main/Column/Title",                  "menu.title"),
            ("MenuPanels/Panel_Main/Column/Subtitle",               "menu.subtitle"),
            ("MenuPanels/Panel_Main/Column/NameLabel",              "menu.name.label"),
            ("MenuPanels/Panel_Main/Column/Button_Single/Label",    "menu.single"),
            ("MenuPanels/Panel_Main/Column/Button_Host/Label",      "menu.host"),
            ("MenuPanels/Panel_Main/Column/Button_Join/Label",      "menu.join"),

            // 加入页
            ("MenuPanels/Panel_Join/Column/Title",                  "join.title"),
            ("MenuPanels/Panel_Join/Column/AddressLabel",           "join.address"),
            ("MenuPanels/Panel_Join/Column/PortLabel",              "join.port"),
            ("MenuPanels/Panel_Join/Column/Button_Connect/Label",   "join.connect"),
            ("MenuPanels/Panel_Join/Column/DiscoveryTitle",         "join.list.title"),
            ("MenuPanels/Panel_Join/Column/Hint",                   "join.list.hint"),
            ("MenuPanels/Panel_Join/Column/DiscoveryEmpty",         "lobby.empty"),
            ("MenuPanels/Panel_Join/Column/Button_Back/Label",      "join.back"),

            // 大厅
            ("MenuPanels/Panel_Lobby/Column/Title",                 "lobby.title"),
            ("MenuPanels/Panel_Lobby/Column/Button_Ready/Label",    "lobby.ready"),
            ("MenuPanels/Panel_Lobby/Column/Button_Start/Label",    "lobby.start"),
            ("MenuPanels/Panel_Lobby/Column/Button_Leave/Label",    "lobby.leave"),

            // 错误页
            ("MenuPanels/Panel_Error/Column/Title",                 "error.title"),
            ("MenuPanels/Panel_Error/Column/Button_Back/Label",     "error.back"),

            // 加载页
            ("MenuPanels/Panel_Loading/Column/Label",               "loading.title"),
        };

        [MenuItem("BrokenTracks/给菜单文本挂 LocalizedText")]
        public static void BindAll()
        {
            var scene = EditorSceneManager.OpenScene(MenuScenePath, OpenSceneMode.Additive);

            try
            {
                var roots = scene.GetRootGameObjects();
                Transform canvasT = null;

                for (int i = 0; i < roots.Length; i++)
                {
                    if (roots[i].GetComponent<Canvas>() != null)
                    {
                        canvasT = roots[i].transform;
                        break;
                    }
                }

                if (canvasT == null)
                {
                    Debug.LogError("[MenuLocalizer] 找不到 Canvas");
                    return;
                }

                int added = 0;
                int filled = 0;
                int missing = 0;
                var report = new System.Text.StringBuilder();

                for (int i = 0; i < Bindings.Length; i++)
                {
                    var (path, key) = Bindings[i];

                    var t = canvasT.Find(path);

                    if (t == null)
                    {
                        report.AppendLine($"  找不到 {path}");
                        missing++;
                        continue;
                    }

                    var tmp = t.GetComponent<TMP_Text>();

                    if (tmp == null)
                    {
                        report.AppendLine($"  {path} 上没有 TMP 文本");
                        missing++;
                        continue;
                    }

                    var lt = t.GetComponent<LocalizedText>();

                    if (lt == null)
                    {
                        lt = t.gameObject.AddComponent<LocalizedText>();
                        added++;
                    }

                    var so = new SerializedObject(lt);
                    var keyProp = so.FindProperty("key");

                    if (keyProp != null && string.IsNullOrEmpty(keyProp.stringValue))
                    {
                        keyProp.stringValue = key;
                        so.ApplyModifiedPropertiesWithoutUndo();
                        filled++;
                    }

                    EditorUtility.SetDirty(lt);
                }

                EditorSceneManager.MarkSceneDirty(scene);

                System.IO.File.Copy(MenuScenePath, MenuScenePath + ".bak", true);

                bool saved = EditorSceneManager.SaveScene(scene);

                report.AppendLine($"新增组件 {added}，填键 {filled}，跳过 {missing}，saved={saved}");

                Debug.Log("[MenuLocalizer] 完成\n" + report);
            }
            finally
            {
                if (scene.IsValid() && scene.isLoaded)
                    EditorSceneManager.CloseScene(scene, true);
            }
        }

        [MenuItem("BrokenBracks/清除菜单文本绑定", true)]
        static bool Dummy() => false;
    }
}
#endif
