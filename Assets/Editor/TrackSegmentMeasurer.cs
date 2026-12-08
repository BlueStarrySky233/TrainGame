using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 测量轨道段 prefab 的真实几何。
/// 这些数值无法从 prefab 的 YAML 里读出来（几何都在 fbx 顶点里），
/// 必须在 Unity 里实例化一次才能量到。
/// </summary>
public static class TrackSegmentMeasurer
{
    const string PrefabPath = "Assets/Prefab/track_segment.prefab";

    [MenuItem("Tools/BrokenTracks/⑤ 测量轨道段 prefab", false, 14)]
    static void Measure()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (prefab == null)
        {
            EditorUtility.DisplayDialog("BrokenTracks", $"找不到 {PrefabPath}", "好");
            return;
        }

        var inst = PrefabUtility.InstantiatePrefab(prefab) as GameObject;
        if (inst == null)
        {
            EditorUtility.DisplayDialog("BrokenTracks", "实例化 prefab 失败", "好");
            return;
        }

        inst.hideFlags = HideFlags.HideAndDontSave;

        try
        {
            var log = new StringBuilder();
            log.AppendLine($"[测量] {PrefabPath}");

            var rends = inst.GetComponentsInChildren<MeshRenderer>(true);

            bool any = false;
            Bounds total = default;

            foreach (var r in rends)
            {
                if (!any) { total = r.bounds; any = true; }
                else total.Encapsulate(r.bounds);
            }

            if (any)
            {
                log.AppendLine($"  整体 bounds center=({total.center.x:F3}, {total.center.y:F3}, {total.center.z:F3})");
                log.AppendLine($"  整体尺寸 沿Z={total.size.z:F3}m  横向X={total.size.x:F3}m  高Y={total.size.y:F3}m");
            }

            log.AppendLine("  ── 子件 ──");
            foreach (var r in rends)
            {
                var mf = r.GetComponent<MeshFilter>();
                int vc = mf != null && mf.sharedMesh != null ? mf.sharedMesh.vertexCount : 0;
                string mat = r.sharedMaterial != null ? r.sharedMaterial.name : "(无)";

                log.AppendLine($"    {r.name,-26} size=({r.bounds.size.x:F3},{r.bounds.size.y:F3},{r.bounds.size.z:F3}) " +
                               $"center=({r.bounds.center.x:F3},{r.bounds.center.y:F3},{r.bounds.center.z:F3}) " +
                               $"verts={vc} mat={mat}");
            }

            // 轨距与钢轨截面
            var railL = FindByName(inst, "rail_L");
            var railR = FindByName(inst, "rail_R");

            if (railL != null && railR != null)
            {
                var bl = GetUnionBounds(railL);
                var br = GetUnionBounds(railR);

                float gauge = Mathf.Abs(bl.center.x - br.center.x);

                log.AppendLine("  ── 钢轨 ──");
                log.AppendLine($"    轨距（两轨 bounds 中心 x 差）= {gauge:F3} m");
                log.AppendLine($"    左轨中心 x={bl.center.x:F3}，右轨中心 x={br.center.x:F3}");
                log.AppendLine($"    单轨截面 宽={bl.size.x:F3}m 高={bl.size.y:F3}m");
                log.AppendLine($"    轨面高度 y={Mathf.Max(bl.max.y, br.max.y):F3}m（相对 prefab 原点）");
            }
            else
            {
                log.AppendLine("  ── 钢轨 ── 没找到 rail_L / rail_R，需要手动确认");
            }

            // 枕木
            var sleepers = FindByName(inst, "sleepers");
            if (sleepers != null)
            {
                var bs = GetUnionBounds(sleepers);
                var mf = sleepers.GetComponent<MeshFilter>();
                int vc = mf != null && mf.sharedMesh != null ? mf.sharedMesh.vertexCount : 0;

                log.AppendLine("  ── 枕木 ──");
                log.AppendLine($"    网格 size=({bs.size.x:F3},{bs.size.y:F3},{bs.size.z:F3}) verts={vc}");

                if (vc > 0 && vc % 24 == 0)
                {
                    int count = vc / 24;
                    float spacing = count > 1 ? bs.size.z / count : 0f;
                    log.AppendLine($"    按 24 顶点/根推算：{count} 根，间距约 {spacing:F3} m，单根长 {bs.size.x:F3} m，高 {bs.size.y:F3} m");
                }
                else
                {
                    log.AppendLine("    顶点数不是 24 的整数倍，根数需要按网格手动确认");
                }
            }

            // 道砟
            var ballast = FindByName(inst, "ballast");
            if (ballast != null)
            {
                var bb = GetUnionBounds(ballast);
                log.AppendLine("  ── 道砟 ──");
                log.AppendLine($"    size=({bb.size.x:F3},{bb.size.y:F3},{bb.size.z:F3}) " +
                               $"底/顶 y: {bb.min.y:F3} → {bb.max.y:F3}");
                log.AppendLine($"    顶面半宽约 {bb.size.x * 0.5f:F3} m（若为梯形需再看网格）");
            }

            log.AppendLine("  ── 材质汇总 ──");
            foreach (var r in rends)
            {
                if (r.sharedMaterial == null) continue;
                log.AppendLine($"    {r.name,-26} → {r.sharedMaterial.name}");
            }

            Debug.Log(log.ToString());
        }
        finally
        {
            Object.DestroyImmediate(inst);
        }
    }

    static Transform FindByName(GameObject root, string fragment)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name.IndexOf(fragment, System.StringComparison.OrdinalIgnoreCase) >= 0)
                return t;
        }
        return null;
    }

    static Bounds GetUnionBounds(Transform t)
    {
        var rends = t.GetComponentsInChildren<MeshRenderer>(true);
        if (rends.Length == 0) return new Bounds(t.position, Vector3.zero);

        Bounds b = rends[0].bounds;
        for (int i = 1; i < rends.Length; i++) b.Encapsulate(rends[i].bounds);
        return b;
    }
}
