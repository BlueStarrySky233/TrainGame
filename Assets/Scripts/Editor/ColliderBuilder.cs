using UnityEngine;
using UnityEditor;
using System.Collections.Generic;

// 蒸汽站资产批量碰撞：静态场景 / 车辆两种模式
// 放在 Assets/Editor/ 下，菜单 Tools › 蒸汽站
public static class ColliderBuilder
{
    // 静态场景里纯视觉的件：加了只会拖慢构建和物理查询
    static readonly string[] StaticSkip =
    {
        "sleepers", "ballast", "drain", "platnum", "poster", "int_",
        "tap_pipe", "pipeclamp", "canopy_lamp", "canopy_cross", "canopy_cap",
        "sign_frame", "coal_kerb", "fence", "rail_s_post", "rail_n_post",
        "gravelpile", "path_"
    };

    // 车辆上不该单独加碰撞的：可动件（会跟着转/开）和内饰（撞不到）
    static readonly string[] VehicleSkip =
    {
        "wheel", "Wheel", "Bogie_", "rod", "Rod", "Crosshead", "crank",
        "spring", "axle", "CabDoor", "FireboxDoor", "FireboxPedal",
        "BrakeWheel", "Hatch", "seat", "lamp", "luggage", "sill", "step"
    };

    [MenuItem("Tools/蒸汽站/加碰撞 · 静态场景")]
    static void BuildStatic() => Run(false);

    [MenuItem("Tools/蒸汽站/加碰撞 · 车辆")]
    static void BuildVehicle() => Run(true);

    static void Run(bool vehicle)
    {
        var roots = Selection.gameObjects;
        if (roots.Length == 0)
        {
            Debug.LogError("[碰撞] 先在 Hierarchy 里选中根节点（或框选全部导入对象）");
            return;
        }

        int box = 0, mesh = 0, skip = 0, collided = 0, invisible = 0;
        var report = new List<string>();

        foreach (var root in roots)
        foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
        {
            var go = mf.gameObject;
            if (mf.sharedMesh == null) continue;
            if (go.GetComponent<Collider>() != null) { collided++; continue; }

            string n = go.name;

            // 隐形挡墙：保留碰撞、关掉渲染
            if (n.Contains("COL-"))
            {
                AddBox(go, true);
                box++; invisible++;
                continue;
            }

            if (Matches(n, vehicle ? VehicleSkip : StaticSkip)) { skip++; continue; }

            // 体积门槛：小于 40 升的零件不单独建碰撞（窗柱、门楣、腰线、扶手、螺栓）
            var b = go.GetComponent<Renderer>().bounds;
            if (b.size.x * b.size.y * b.size.z < 0.04f) { skip++; continue; }

            // 带门窗洞的墙 / 曲面车体：非凸网格，形状贴得准
            if (n.Contains("bld_front") || n.Contains("bld_side") || n.Contains("endwall"))
            {
                AddMesh(go, true);   // convex=true（这两种形状不复杂，凸包够用且性能好）
                mesh++;
                continue;
            }

            // 煤堆这类可以爬上去的锥体
            if (n.Contains("coal_"))
            {
                AddMesh(go, false);  // 非凸，玩家能踩着坡往上走
                mesh++;
                continue;
            }

            AddBox(go, false);
            box++;
        }

        Debug.Log($"[碰撞·{(vehicle ? "车辆" : "静态")}] BoxCollider {box}（其中隐形 {invisible}）" +
                  $" / MeshCollider {mesh} / 跳过 {skip} / 已有 {collided}");
    }

    static bool Matches(string name, string[] keys)
    {
        foreach (var k in keys)
            if (name.Contains(k)) return true;
        return false;
    }

    static void AddBox(GameObject go, bool invisible)
    {
        var bc = go.AddComponent<BoxCollider>();
        var r = go.GetComponent<Renderer>();
        if (r != null)
        {
            // Renderer.bounds 是世界空间 AABB，换算回本地；镜像对象 scale 为负，取绝对值
            var b = r.bounds;
            var m = go.transform.worldToLocalMatrix;
            bc.center = m.MultiplyPoint3x4(b.center);
            var s = m.MultiplyVector(b.size);
            bc.size = new Vector3(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
        }
        if (invisible)
        {
            var mr = go.GetComponent<MeshRenderer>();
            if (mr != null) mr.enabled = false;
        }
    }

    static void AddMesh(GameObject go, bool convex)
    {
        var mf = go.GetComponent<MeshFilter>();
        var mc = go.AddComponent<MeshCollider>();
        mc.sharedMesh = mf.sharedMesh;
        mc.convex = convex;
    }
}
