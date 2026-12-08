#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using BrokenTracks.Menu;

namespace BrokenTracks.EditorTools
{
    /// <summary>
    /// 把 MenuTexts 资产里值为空的条目填上内置文案。
    ///
    /// 已经有非空值的条目一律不动，所以可以随时重复跑。
    /// 跑完会重新刷新场景里所有 LocalizedText，不用进 Play 就能看到文字。
    /// </summary>
    public static class MenuTextsFiller
    {
        const string AssetPath = "Assets/Resources/MenuTexts.asset";

        [MenuItem("BrokenTracks/回填空文本条目")]
        public static void Fill()
        {
            var asset = AssetDatabase.LoadAssetAtPath<MenuTexts>(AssetPath);

            if (asset == null)
            {
                Debug.LogError($"[MenuTextsFiller] 读不到 {AssetPath}");
                return;
            }

            int changed = asset.FillEmpties();

            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();

            // 静态缓存会拿着改之前那份
            MenuTexts.ClearCache();

            Debug.Log($"[MenuTextsFiller] 回填 {changed} 条，现在共 {asset.entries.Length} 条");

            RefreshAllLocalizedTexts();
        }

        /// <summary>场景里所有 LocalizedText 重新读一次文案。</summary>
        public static void RefreshAllLocalizedTexts()
        {
            var all = Resources.FindObjectsOfTypeAll<LocalizedText>();
            int count = 0;

            for (int i = 0; i < all.Length; i++)
            {
                var lt = all[i];
                if (lt == null) continue;
                if (lt.gameObject.scene.IsValid() == false) continue;   // 跳过资产

                lt.Refresh();
                EditorUtility.SetDirty(lt);

                count++;
            }

            if (count > 0)
            {
                var scene = all[0].gameObject.scene;
                if (scene.IsValid())
                    UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
            }

            Debug.Log($"[MenuTextsFiller] 刷新了 {count} 个 LocalizedText");
        }
    }
}
#endif
