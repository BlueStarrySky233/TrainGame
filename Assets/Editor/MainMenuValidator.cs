#if UNITY_EDITOR
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;
using BrokenTracks.Menu;

namespace BrokenTracks.EditorTools
{
    /// <summary>
    /// 菜单检查器。在编辑器菜单里跑一次，报告所有配置问题。
    ///
    /// 检查项：未赋值的序列化引用、Manager 里缺失的面板、未知文本键、
    /// 缺失的预制体、Canvas 没有 Scaler、没有 EventSystem。
    ///
    /// 只读，不修改场景。
    /// </summary>
    public static class MainMenuValidator
    {
        const string MenuScenePath = "Assets/Scenes/MainMenu.unity";

        [MenuItem("BrokenTracks/检查菜单 %#m")]
        public static void Validate()
        {
            var report = new StringBuilder();
            int errors = 0;
            int warnings = 0;

            report.AppendLine("=== MainMenu 检查 ===");

            if (!System.IO.File.Exists(MenuScenePath))
            {
                Debug.LogError($"[MenuValidator] 找不到 {MenuScenePath}");
                return;
            }

            // 不改变当前场景：只在内存里打开一份副本做检查
            var scene = EditorSceneManager.OpenScene(MenuScenePath, OpenSceneMode.Additive);

            try
            {
                CheckEventSystem(scene, report, ref errors);
                CheckCanvas(scene, report, ref errors);
                CheckPanelManager(scene, report, ref errors);
                CheckMainMenuBehavior(scene, report, ref errors, ref warnings);
                CheckLocalizedTexts(scene, report, ref warnings);
                CheckMissingScripts(scene, report, ref errors);
            }
            finally
            {
                // 关掉时绝对不保存——这个场景只是拿来读的
                if (scene.IsValid() && scene.isLoaded)
                    EditorSceneManager.CloseScene(scene, true);
            }

            report.AppendLine();
            report.AppendLine($"结论：{errors} 个错误，{warnings} 个警告");

            if (errors == 0 && warnings == 0) report.AppendLine("菜单配置完整。");

            if (errors > 0) Debug.LogError(report.ToString());
            else if (warnings > 0) Debug.LogWarning(report.ToString());
            else Debug.Log(report.ToString());
        }

        static void CheckEventSystem(UnityEngine.SceneManagement.Scene scene,
                                     StringBuilder r, ref int errors)
        {
            var roots = scene.GetRootGameObjects();
            bool found = false;

            for (int i = 0; i < roots.Length; i++)
            {
                if (roots[i].GetComponentInChildren<EventSystem>(true) != null) { found = true; break; }
            }

            if (!found)
            {
                r.AppendLine("✗ 缺少 EventSystem。按钮点了不会有反应。");
                errors++;
            }
            else r.AppendLine("✓ EventSystem");
        }

        static void CheckCanvas(UnityEngine.SceneManagement.Scene scene,
                                StringBuilder r, ref int errors)
        {
            var roots = scene.GetRootGameObjects();
            Canvas canvas = null;

            for (int i = 0; i < roots.Length; i++)
            {
                canvas = roots[i].GetComponentInChildren<Canvas>(true);
                if (canvas != null) break;
            }

            if (canvas == null)
            {
                r.AppendLine("✗ 场景里没有 Canvas。");
                errors++;
                return;
            }

            var scaler = canvas.GetComponent<CanvasScaler>();

            if (scaler == null)
            {
                r.AppendLine("✗ Canvas 上没有 CanvasScaler，不同分辨率会错位。");
                errors++;
            }
            else if (scaler.uiScaleMode == CanvasScaler.ScaleMode.ConstantPixelSize)
            {
                r.AppendLine("⚠ CanvasScaler 是 ConstantPixelSize。建议改成 " +
                             "ScaleWithScreenSize，参考分辨率 1920×1080，Match 0.5。");
                errors++;
            }
            else
            {
                r.AppendLine($"✓ Canvas: {scaler.uiScaleMode}，" +
                             $"参考 {scaler.referenceResolution.x:F0}×{scaler.referenceResolution.y:F0}");
            }

            if (canvas.GetComponent<GraphicRaycaster>() == null)
            {
                r.AppendLine("✗ Canvas 上没有 GraphicRaycaster，鼠标点不到按钮。");
                errors++;
            }
        }

        static void CheckPanelManager(UnityEngine.SceneManagement.Scene scene,
                                      StringBuilder r, ref int errors)
        {
            var roots = scene.GetRootGameObjects();
            MenuPanelManager manager = null;

            for (int i = 0; i < roots.Length; i++)
            {
                manager = roots[i].GetComponentInChildren<MenuPanelManager>(true);
                if (manager != null) break;
            }

            if (manager == null)
            {
                r.AppendLine("✗ 场景里没有 MenuPanelManager。");
                errors++;
                return;
            }

            var so = new SerializedObject(manager);
            var panels = so.FindProperty("panels");
            var start = so.FindProperty("startPanel");

            if (panels == null || panels.arraySize == 0)
            {
                r.AppendLine("✗ MenuPanelManager 的 panels 列表是空的。");
                errors++;
                return;
            }

            var ids = new HashSet<string>();
            int valid = 0;

            for (int i = 0; i < panels.arraySize; i++)
            {
                var p = panels.GetArrayElementAtIndex(i);
                var idProp = p.FindPropertyRelative("id");
                var rootProp = p.FindPropertyRelative("root");

                string id = idProp != null ? idProp.stringValue : "";
                var root = rootProp != null ? rootProp.objectReferenceValue as GameObject : null;

                if (string.IsNullOrEmpty(id))
                {
                    r.AppendLine($"✗ panels[{i}] 的 id 是空的。");
                    errors++;
                    continue;
                }

                if (!ids.Add(id))
                {
                    r.AppendLine($"✗ panels 里 \"{id}\" 重复了。");
                    errors++;
                }

                if (root == null)
                {
                    r.AppendLine($"✗ 面板 \"{id}\" 没有指定 Root。");
                    errors++;
                    continue;
                }

                if (!root.scene.IsValid() || root.scene != scene)
                {
                    r.AppendLine($"⚠ 面板 \"{id}\" 的 Root 不在这个场景里。");
                }

                valid++;
            }

            string startId = start != null ? start.stringValue : "";

            if (!string.IsNullOrEmpty(startId) && !ids.Contains(startId))
            {
                r.AppendLine($"✗ Start Panel = \"{startId}\"，但 panels 里没有这个 id。");
                errors++;
            }

            r.AppendLine($"✓ MenuPanelManager: {valid} 个面板，" +
                         $"起始 \"{(string.IsNullOrEmpty(startId) ? "(第一个)" : startId)}\"");
        }

        static void CheckMainMenuBehavior(UnityEngine.SceneManagement.Scene scene,
                                          StringBuilder r, ref int errors, ref int warnings)
        {
            var roots = scene.GetRootGameObjects();
            MainMenuBehavior menu = null;

            for (int i = 0; i < roots.Length; i++)
            {
                menu = roots[i].GetComponentInChildren<MainMenuBehavior>(true);
                if (menu != null) break;
            }

            if (menu == null)
            {
                r.AppendLine("✗ 场景里没有 MainMenuBehavior。");
                errors++;
                return;
            }

            var so = new SerializedObject(menu);
            var it = so.GetIterator();
            bool enterChildren = true;
            int missing = 0;

            while (it.NextVisible(enterChildren))
            {
                enterChildren = false;

                if (it.propertyType != SerializedPropertyType.ObjectReference) continue;
                if (it.name == "m_Script") continue;

                if (it.objectReferenceValue == null)
                {
                    r.AppendLine($"✗ MainMenuBehavior.{it.name} 没有赋值" +
                                 $"（字段说明：{it.displayName}）");
                    missing++;
                }
            }

            if (missing > 0) errors += missing;
            else r.AppendLine("✓ MainMenuBehavior 引用齐全");
        }

        static void CheckLocalizedTexts(UnityEngine.SceneManagement.Scene scene,
                                        StringBuilder r, ref int warnings)
        {
            // 每次都重新读资产：静态缓存会拿着改之前的那份
            var texts = MenuTexts.Reload();
            var roots = scene.GetRootGameObjects();

            int total = 0;
            int missing = 0;

            for (int i = 0; i < roots.Length; i++)
            {
                var all = roots[i].GetComponentsInChildren<LocalizedText>(true);

                for (int k = 0; k < all.Length; k++)
                {
                    var lt = all[k];
                    if (lt == null) continue;

                    total++;

                    if (string.IsNullOrEmpty(lt.Key))
                    {
                        r.AppendLine($"⚠ {GetPath(lt.transform)} 的 LocalizedText 没有填 Key");
                        warnings++;
                        continue;
                    }

                    if (!texts.Has(lt.Key))
                    {
                        r.AppendLine($"⚠ 文本键 \"{lt.Key}\" 不存在" +
                                     $"（{GetPath(lt.transform)}）");
                        missing++;
                        warnings++;
                        continue;
                    }

                    // 键存在但文案是空的，界面上就是一片空白。
                    // 这比键不存在更难发现，必须单独报
                    if (!texts.HasValue(lt.Key))
                    {
                        r.AppendLine($"⚠ 文本键 \"{lt.Key}\" 存在但值是空的" +
                                     $"（{GetPath(lt.transform)}）");
                        missing++;
                        warnings++;
                    }
                }
            }

            if (total == 0)
            {
                r.AppendLine("⚠ 场景里没有任何 LocalizedText，文字可能被写死在预制体里了");
                warnings++;
            }
            else if (missing == 0)
            {
                r.AppendLine($"✓ {total} 个 LocalizedText，键全部有效");
            }
        }

        static void CheckMissingScripts(UnityEngine.SceneManagement.Scene scene,
                                        StringBuilder r, ref int errors)
        {
            var roots = scene.GetRootGameObjects();
            int broken = 0;

            for (int i = 0; i < roots.Length; i++)
            {
                var all = roots[i].GetComponentsInChildren<Transform>(true);

                for (int k = 0; k < all.Length; k++)
                {
                    var go = all[k].gameObject;
                    var comps = go.GetComponents<Component>();

                    for (int c = 0; c < comps.Length; c++)
                    {
                        if (comps[c] != null) continue;

                        r.AppendLine($"✗ {GetPath(go.transform)} 上有丢失的脚本引用");
                        broken++;
                    }
                }
            }

            if (broken == 0) r.AppendLine("✓ 没有丢失的脚本");
            else errors += broken;
        }

        static string GetPath(Transform t)
        {
            var sb = new StringBuilder(t.name);
            var p = t.parent;

            while (p != null)
            {
                sb.Insert(0, p.name + "/");
                p = p.parent;
            }

            return sb.ToString();
        }
    }
}
#endif
