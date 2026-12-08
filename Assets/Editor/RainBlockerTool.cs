using UnityEditor;
using UnityEngine;

/// <summary>
/// 给站台顶部加一块简单的 BoxCollider 作为挡雨板。
///
/// 背景：ParticleSystem 的 Collision 在 Quality = Low 时只可靠识别
/// Box / Sphere / Capsule 这类简单碰撞体，MeshCollider 会被近似或忽略。
/// 站房的顶棚如果是 MeshCollider，雨雪就会直接穿过去。
/// 铺一块盒子既能让 Low 质量算准，又不需要把质量调回 High。
/// </summary>
public static class RainBlockerTool
{
    const float Thickness = 0.6f;

    [MenuItem("Tools/BrokenTracks/⑧ 给选中站台加挡雨碰撞板", false, 17)]
    static void AddBlocker()
    {
        var root = Selection.activeGameObject;

        if (root == null)
        {
            EditorUtility.DisplayDialog("BrokenTracks",
                "先在 Hierarchy 里选中站台的根物体（或 Project 里的站台 prefab）", "好");
            return;
        }

        // 优先只罩住有顶的部分：找名字含 roof / canopy / awning 的节点。
        // 直接用整个站台的包围盒会把露天月台也盖住，那里就不下雨了。
        Transform roofRoot = null;

        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            string n = t.name.ToLowerInvariant();
            if (n.Contains("roof") || n.Contains("canopy") || n.Contains("awning"))
            {
                roofRoot = t;
                break;
            }
        }

        Transform scope = roofRoot != null ? roofRoot : root.transform;
        var rends = scope.GetComponentsInChildren<MeshRenderer>(true);

        if (rends.Length == 0)
        {
            EditorUtility.DisplayDialog("BrokenTracks",
                $"{scope.name} 下没有 MeshRenderer，无法计算范围", "好");
            return;
        }

        Bounds world = rends[0].bounds;
        for (int i = 1; i < rends.Length; i++) world.Encapsulate(rends[i].bounds);

        if (roofRoot == null)
        {
            Debug.LogWarning("[RainBlocker] 没找到 roof / canopy / awning 节点，用了整个站台的范围，" +
                             "露天月台也会被遮住。生成后请手动缩小这块板。");
        }

        // 世界尺寸换算到 root 本地，避免缩放差异
        Vector3 lossy = root.transform.lossyScale;
        Vector3 localSize = new Vector3(
            Mathf.Abs(lossy.x) > 1e-5f ? world.size.x / lossy.x : world.size.x,
            Mathf.Abs(lossy.y) > 1e-5f ? world.size.y / lossy.y : world.size.y,
            Mathf.Abs(lossy.z) > 1e-5f ? world.size.z / lossy.z : world.size.z);

        Vector3 localCenter = root.transform.InverseTransformPoint(world.center);

        var go = new GameObject("RainBlocker");
        Undo.RegisterCreatedObjectUndo(go, "Add RainBlocker");

        go.transform.SetParent(root.transform, false);
        go.transform.localRotation = Quaternion.identity;
        go.transform.localScale = Vector3.one;
        go.transform.localPosition = new Vector3(
            localCenter.x,
            localCenter.y + localSize.y * 0.5f - Thickness * 0.5f,
            localCenter.z);

        var box = go.AddComponent<BoxCollider>();
        box.size = new Vector3(localSize.x, Thickness, localSize.z);

        Selection.activeGameObject = go;

        Debug.Log($"[RainBlocker] 已给 {root.name} 加挡雨板\n" +
                  $"  世界范围 {world.size}，厚度 {Thickness}m\n" +
                  $"  位置 localPosition = {go.transform.localPosition}\n" +
                  $"下一步：把这块板放到粒子能碰撞的 Layer，" +
                  $"并把站台其它杂碎碰撞体从粒子 Collision 的 Collides With 里排除。");
    }
}
