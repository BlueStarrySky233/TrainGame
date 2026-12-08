using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 检查选中物体（站台）上所有 Collider 的配置。
/// 重点看 Layer 和 isTrigger——粒子的 Collision 模块只处理非 Trigger 的碰撞体，
/// 并且要 Collides With 里勾了对应 Layer。
/// </summary>
public static class ColliderInspectorTool
{
    [MenuItem("Tools/BrokenTracks/⑨ 检查选中物体的碰撞体", false, 18)]
    static void Inspect()
    {
        var root = Selection.activeGameObject;

        if (root == null)
        {
            EditorUtility.DisplayDialog("BrokenTracks", "先选中要检查的物体（比如站台根节点）", "好");
            return;
        }

        var cols = root.GetComponentsInChildren<Collider>(true);
        var log = new StringBuilder();

        log.AppendLine($"[碰撞体检查] {root.name} 下共 {cols.Length} 个 Collider");

        int triggerCount = 0;
        int disabledCount = 0;

        foreach (var c in cols)
        {
            string state = "";

            if (!c.enabled) { state += " [禁用]"; disabledCount++; }
            if (c.isTrigger) { state += " [Trigger]"; triggerCount++; }

            log.AppendLine($"   {c.GetType().Name,-18} layer={LayerMask.LayerToName(c.gameObject.layer)}({c.gameObject.layer})" +
                           $"  enabled={c.enabled}  isTrigger={c.isTrigger}  go={c.gameObject.name}{state}");

            if (c is BoxCollider box)
                log.AppendLine($"       box center={box.center} size={box.size}");
        }

        if (triggerCount > 0)
            log.AppendLine($"⚠ 有 {triggerCount} 个是 Trigger。粒子的 Collision 模块不处理 Trigger，" +
                           "要挡雨的话它们不能是 Trigger");

        if (disabledCount > 0)
            log.AppendLine($"⚠ 有 {disabledCount} 个被禁用");

        log.AppendLine("对照项：粒子的 Collision 模块里，");
        log.AppendLine("  type 必须是 World（不是 Planes）");
        log.AppendLine("  mode 必须是 3D");
        log.AppendLine("  Collides With 必须勾上上面这些 Collider 所在的 Layer");

        Debug.Log(log.ToString());
    }
}
