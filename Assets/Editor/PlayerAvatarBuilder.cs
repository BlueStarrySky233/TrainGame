#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace BrokenTracks.EditorTools
{
    /// <summary>
    /// 从场景里的玩家模型生成远程头像预制体。
    ///
    /// 复制的是模型子树（Animator + 蒙皮网格 + 骨骼），
    /// 剥掉 PlayerController —— 远程头像不读输入、不自己移动，
    /// 位置完全由收到的车厢局部姿态决定。
    ///
    /// 没有 CharacterController、没有相机、没有 AudioListener、
    /// 没有碰撞体，所以不会挡雨、不会挤本地玩家。
    /// </summary>
    public static class PlayerAvatarBuilder
    {
        const string Dir = "Assets/Prefabs/Menu";
        const string AvatarDir = "Assets/Prefabs/Player";
        const string AvatarPath = "Assets/Prefabs/Player/PlayerAvatar.prefab";

        [MenuItem("BrokenTracks/生成玩家头像预制体")]
        public static void Build()
        {
            if (!AssetDatabase.IsValidFolder("Assets/Prefabs"))
                AssetDatabase.CreateFolder("Assets", "Prefabs");

            if (!AssetDatabase.IsValidFolder(AvatarDir))
                AssetDatabase.CreateFolder("Assets/Prefabs", "Player");

            // 找场景里的本地玩家模型
            var pc = Object.FindFirstObjectByType<PlayerController>(FindObjectsInactive.Include);

            if (pc == null)
            {
                Debug.LogError("[PlayerAvatarBuilder] 场景里找不到 PlayerController，无法定位玩家模型");
                return;
            }

            var source = pc.gameObject;

            // 复制一份
            var copy = Object.Instantiate(source);
            copy.name = "PlayerAvatar";

            // 剥掉所有会影响模拟或表现的东西
            Strip(copy);

            // 保证有 Animator
            var animator = copy.GetComponentInChildren<Animator>(true);

            if (animator == null)
                Debug.LogWarning("[PlayerAvatarBuilder] 模型里没有 Animator，远程玩家不会有动画");

            var prefab = PrefabUtility.SaveAsPrefabAsset(copy, AvatarPath);

            Object.DestroyImmediate(copy);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            if (prefab != null)
            {
                Debug.Log($"[PlayerAvatarBuilder] 已生成 {AvatarPath}，" +
                          $"Animator={(animator != null ? "有" : "无")}");
            }
            else
            {
                Debug.LogError("[PlayerAvatarBuilder] 保存预制体失败");
            }
        }

        /// <summary>把不属于「远程展示」的组件全部删掉。</summary>
        static void Strip(GameObject root)
        {
            var all = root.GetComponentsInChildren<Component>(true);

            for (int i = all.Length - 1; i >= 0; i--)
            {
                var c = all[i];

                if (c == null) continue;

                // 这些必须留下：位置、模型、动画
                if (c is Transform) continue;
                if (c is Animator) continue;
                if (c is SkinnedMeshRenderer) continue;
                if (c is MeshRenderer) continue;
                if (c is MeshFilter) continue;

                // 其余一律删：
                // CharacterController、Camera、AudioListener、PlayerController、
                // 各种 Collider、CameraController……
                Object.DestroyImmediate(c);
            }
        }
    }
}
#endif
