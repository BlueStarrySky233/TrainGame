using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using BrokenTracks;

/// <summary>
/// 场景装配工具。轨道系统与驾驶舱分开两条菜单。
/// 驾驶舱装配只在已有座位上挂组件，不新建任何物体。
/// </summary>
public static class BrokenTracksSetup
{
    // 站点接入用的是 Station 里的 ControlPoints，轨道段用 Prefab 下专门做的那个
    const string TrackSegPath = "Assets/Prefab/track_segment.prefab";
    const string StationPath = "Assets/Prefab/Station.prefab";

    const string DriversSeatName = "DriversSeat";
    const string AssistantsSeatName = "AssistantsSeat";

    // ────────────────────────────────────────────────────────────
    // ① 轨道系统
    // ────────────────────────────────────────────────────────────

    [MenuItem("Tools/BrokenTracks/① 搭建无限线路系统", false, 10)]
    static void Setup()
    {
        var seg = Load(TrackSegPath);
        var station = Load(StationPath);

        if (seg == null)
        {
            EditorUtility.DisplayDialog("BrokenTracks",
                $"缺少轨道段资产：\n{TrackSegPath}", "好");
            return;
        }

        var boot = Object.FindFirstObjectByType<BrokenTracksBootstrap>(FindObjectsInactive.Include);
        if (boot == null)
        {
            var go = new GameObject("BrokenTracks");
            Undo.RegisterCreatedObjectUndo(go, "创建 BrokenTracks");
            boot = go.AddComponent<BrokenTracksBootstrap>();
        }

        Undo.RecordObject(boot, "配置 BrokenTracks");
        boot.Configure(seg, station);

        var log = new StringBuilder();
        log.AppendLine("[BrokenTracks] 轨道系统装配完成");

        if (TryMeasure(seg, out var segB))
            log.AppendLine($"  轨道段实测 {segB.size.x:F2} × {segB.size.y:F2} × {segB.size.z:F2} m");

        if (station != null && TryMeasure(station, out var stB))
        {
            float side = -(stB.size.x * 0.5f + 1.2f);
            boot.SetStationPlacement(side, false);
            log.AppendLine($"  站台实测 {stB.size.x:F2} × {stB.size.y:F2} × {stB.size.z:F2} m，" +
                           $"已挪到轨道左侧 {side:F2} m");
        }

        EditorUtility.SetDirty(boot);
        EditorSceneManager.MarkSceneDirty(boot.gameObject.scene);
        Selection.activeGameObject = boot.gameObject;

        Debug.Log(log.ToString());
    }

    // ────────────────────────────────────────────────────────────
    // ④ 驾驶舱（复用已有座位）
    // ────────────────────────────────────────────────────────────

    [MenuItem("Tools/BrokenTracks/④ 装配驾驶舱（复用 DriversSeat）", false, 13)]
    static void SetupCab()
    {
        var loco = FindRootByName("SteamLocomotive");
        if (loco == null)
        {
            EditorUtility.DisplayDialog("BrokenTracks",
                "场景里没找到名为 SteamLocomotive 的根物体。\n" +
                "确认火车已经从 Assets/Prefab 拖进场景了。", "好");
            return;
        }

        var drivers = FindDescendant(loco, DriversSeatName);
        var assistant = FindDescendant(loco, AssistantsSeatName);

        if (drivers == null)
        {
            EditorUtility.DisplayDialog("BrokenTracks",
                $"机车里没找到名字含 {DriversSeatName} 的节点。\n\n" +
                "这条菜单不新建座位，只在已有座位上挂组件。\n" +
                "请确认驾驶位节点的名字里包含 DriversSeat。", "好");
            return;
        }

        var log = new StringBuilder();
        log.AppendLine("[BrokenTracks] 驾驶舱装配（只挂组件，不新建任何物体）");

        var driverSeat = SetupSeat(drivers, "坐上驾驶位", log);

        CabSeat assistantSeat = null;
        if (assistant != null)
            assistantSeat = SetupSeat(assistant, "坐上副驾驶位", log);
        else
            log.AppendLine($"  没找到 {AssistantsSeatName}，副驾驶位跳过");

        var cab = loco.GetComponent<TrainCab>();
        if (cab == null)
        {
            cab = Undo.AddComponent<TrainCab>(loco.gameObject);
            log.AppendLine("  机车根物体上新增 TrainCab");
        }
        else
        {
            log.AppendLine("  复用机车上已有的 TrainCab");
        }

        // 连引用，这样 Inspector 里能直接看见，不依赖运行时按名字兜底
        var so = new SerializedObject(cab);
        var pSeat = so.FindProperty("seat");
        if (pSeat != null) pSeat.objectReferenceValue = driverSeat;

        var pAssist = so.FindProperty("assistantSeat");
        if (pAssist != null) pAssist.objectReferenceValue = assistantSeat;

        so.ApplyModifiedProperties();

        EnsureTrackSystem();

        var driver = EnsureDriver();
        driver.Configure(null, cab);

        log.AppendLine("  玩法：走近驾驶位按 E 入座 → 按 F 启动引擎（2.5s）→ W 加速 / S 制动 / 空格急停 / Esc 下车");

        var player = Object.FindFirstObjectByType<PlayerController>();
        if (player == null)
        {
            log.AppendLine("  ⚠ 场景里没有 PlayerController，入座逻辑无法测试");
        }
        else if (player.GetComponentInParent<CharacterController>() == null)
        {
            log.AppendLine("  ⚠ 玩家的父物体上没有 CharacterController，" +
                           "现有 SeatInteraction 会报空引用，需要先对齐玩家结构");
        }

        EditorSceneManager.MarkSceneDirty(loco.gameObject.scene);
        Selection.activeGameObject = drivers.gameObject;

        Debug.Log(log.ToString());
    }

    /// <summary>
    /// 在已有座位上补齐组件，不创建新 GameObject。
    /// 座位结构通常是 DriversSeat > Seat，而 SeatInteraction 已经在 Seat 上了，
    /// 所以一律往「真正承载交互的那个节点」挂，避免重复组件。
    /// </summary>
    static CabSeat SetupSeat(Transform seatRoot, string action, StringBuilder log)
    {
        var target = FindSeatTarget(seatRoot);
        var go = target.gameObject;

        if (target != seatRoot)
            log.AppendLine($"  {seatRoot.name} 的交互节点是子物体 {target.name}");

        // 玩家射线要打得到
        if (go.GetComponent<Collider>() == null)
        {
            var box = Undo.AddComponent<BoxCollider>(go);
            FitBoxToRenderers(go, box);
            log.AppendLine($"    {go.name}: 加 BoxCollider ({box.size.x:F2}, {box.size.y:F2}, {box.size.z:F2})");
        }

        var interactive = go.GetComponent<Interactive>();
        if (interactive == null) interactive = Undo.AddComponent<Interactive>(go);
        if (string.IsNullOrEmpty(interactive.action)) interactive.action = action;

        var iso = new SerializedObject(interactive);
        var calls = iso.FindProperty("interaction.m_PersistentCalls.m_Calls");
        if (calls != null && calls.arraySize > 0)
            log.AppendLine($"    Interactive 已绑定 {calls.arraySize} 个事件，保留不动");
        else
            log.AppendLine("    Interactive 尚未绑定，由 CabSeat 接管入座转发");

        // 关键：SeatInteraction 绝不重复加
        var seatInter = go.GetComponent<SeatInteraction>();
        if (seatInter == null)
        {
            seatInter = Undo.AddComponent<SeatInteraction>(go);
            log.AppendLine("    SeatInteraction 不存在，补一个");
        }
        else
        {
            log.AppendLine("    复用已有的 SeatInteraction");
        }

        if (seatInter.sitPoint == null)
        {
            seatInter.sitPoint = target;
            log.AppendLine($"    sitPoint 原本为空，指向 {target.name}");
        }
        else
        {
            log.AppendLine($"    sitPoint 已有值 {seatInter.sitPoint.name}，保留不动");
        }

        var cabSeat = go.GetComponent<CabSeat>();
        if (cabSeat == null) cabSeat = Undo.AddComponent<CabSeat>(go);

        log.AppendLine($"  {seatRoot.name}: CabSeat 就位");
        return cabSeat;
    }

    /// <summary>
    /// 找座位上真正承载交互的节点：优先已有 SeatInteraction 的，
    /// 其次名字含 Seat 的子物体，最后退回座位根本身。
    /// </summary>
    static Transform FindSeatTarget(Transform seatRoot)
    {
        if (seatRoot.GetComponent<SeatInteraction>() != null) return seatRoot;

        foreach (var t in seatRoot.GetComponentsInChildren<Transform>(true))
        {
            if (t != seatRoot && t.GetComponent<SeatInteraction>() != null) return t;
        }

        var named = FindDescendant(seatRoot, "Seat");
        return named != null ? named : seatRoot;
    }

    /// <summary>
    /// 创建一个可保存、可调参的 TrackProfile 资产，并顺手绑到 Bootstrap 上。
    /// 不跑这个也能用：Bootstrap 会在运行时按脚本默认值临时建一个。
    /// </summary>
    [MenuItem("Tools/BrokenTracks/⑥ 创建 TrackProfile 资产", false, 15)]
    static void CreateTrackProfile()
    {
        var profile = ScriptableObject.CreateInstance<TrackProfile>();

        string path = AssetDatabase.GenerateUniqueAssetPath("Assets/TrackProfile.asset");
        AssetDatabase.CreateAsset(profile, path);
        AssetDatabase.SaveAssets();

        var boot = Object.FindFirstObjectByType<BrokenTracksBootstrap>(FindObjectsInactive.Include);

        if (boot != null)
        {
            var so = new SerializedObject(boot);

            var pProfile = so.FindProperty("trackProfile");
            if (pProfile != null) pProfile.objectReferenceValue = profile;

            var pEnabled = so.FindProperty("useProceduralTrack");
            if (pEnabled != null) pEnabled.boolValue = true;

            so.ApplyModifiedProperties();

            EditorUtility.SetDirty(boot);
            EditorSceneManager.MarkSceneDirty(boot.gameObject.scene);
        }

        Selection.activeObject = profile;
        EditorGUIUtility.PingObject(profile);

        Debug.Log($"[BrokenTracks] 已创建 {path}（默认值取自 track_segment.prefab 实测），" +
                  "并绑定到 Bootstrap" + (boot == null ? "（场景里没有 Bootstrap，需要手动拖）" : ""));
    }

    [MenuItem("Tools/BrokenTracks/② 移除无限线路系统", false, 11)]
    static void Remove()
    {
        var boot = Object.FindFirstObjectByType<BrokenTracksBootstrap>(FindObjectsInactive.Include);
        if (boot == null)
        {
            Debug.Log("[BrokenTracks] 当前场景没有 Bootstrap");
            return;
        }

        var scene = boot.gameObject.scene;
        Undo.DestroyObjectImmediate(boot.gameObject);
        EditorSceneManager.MarkSceneDirty(scene);
        Debug.Log("[BrokenTracks] 已移除。运行时生成的物体会随 Play 结束自动清理");
    }

    [MenuItem("Tools/BrokenTracks/③ 列出驾驶舱相关节点", false, 12)]
    static void ProbeOriginCandidates()
    {
        var log = new StringBuilder();
        log.AppendLine("[BrokenTracks] 场景里的候选节点：");

        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsSortMode.None))
        {
            string n = t.name;
            if (n.Contains("Nurbs") || n.Contains("Path") || n.Contains("Track") ||
                n.Contains("Station") || n.Contains("Seat") || n.Contains("Locomotive"))
            {
                log.AppendLine($"  {n}  pos={t.position}  parent={(t.parent != null ? t.parent.name : "—")}");
            }
        }

        Debug.Log(log.ToString());
    }

    // ────────────────────────────────────────────────────────────
    // 工具
    // ────────────────────────────────────────────────────────────

    /// <summary>④ 需要轨道系统才能驱动列车，没有就顺手补一个。</summary>
    static void EnsureTrackSystem()
    {
        if (Object.FindFirstObjectByType<BrokenTracksBootstrap>(FindObjectsInactive.Include) != null)
            return;

        var seg = Load(TrackSegPath);
        var station = Load(StationPath);

        var go = new GameObject("BrokenTracks");
        Undo.RegisterCreatedObjectUndo(go, "创建 BrokenTracks");
        var boot = go.AddComponent<BrokenTracksBootstrap>();
        boot.Configure(seg, station);

        if (station != null && TryMeasure(station, out var stB))
            boot.SetStationPlacement(-(stB.size.x * 0.5f + 1.2f), false);

        EditorUtility.SetDirty(boot);
        Debug.Log("[BrokenTracks] ④ 顺带补上了轨道系统，否则列车没有路径可走");
    }

    static TrainDriver EnsureDriver()
    {
        var d = Object.FindFirstObjectByType<TrainDriver>(FindObjectsInactive.Include);
        if (d != null) return d;

        var go = new GameObject("Train");
        Undo.RegisterCreatedObjectUndo(go, "创建 Train");
        return go.AddComponent<TrainDriver>();
    }

    static Transform FindRootByName(string name)
    {
        foreach (var root in Object.FindObjectsByType<Transform>(FindObjectsSortMode.None))
        {
            if (root.parent != null) continue;
            if (root.name.Contains(name)) return root;
        }
        return null;
    }

    static Transform FindDescendant(Transform root, string nameFragment)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t == root) continue;
            if (t.name.IndexOf(nameFragment, System.StringComparison.OrdinalIgnoreCase) >= 0)
                return t;
        }
        return null;
    }

    /// <summary>把 BoxCollider 贴合到该节点及其子物体的渲染包围盒。</summary>
    static void FitBoxToRenderers(GameObject go, BoxCollider box)
    {
        var rends = go.GetComponentsInChildren<Renderer>(true);
        if (rends.Length == 0)
        {
            // 纯空节点：给一个够玩家瞄到的小盒子
            box.size = new Vector3(0.7f, 1.0f, 0.7f);
            box.center = new Vector3(0f, 0.5f, 0f);
            return;
        }

        var b = rends[0].bounds;
        for (int i = 1; i < rends.Length; i++) b.Encapsulate(rends[i].bounds);

        var m = go.transform.worldToLocalMatrix;
        box.center = m.MultiplyPoint3x4(b.center);
        var s = m.MultiplyVector(b.size);
        box.size = new Vector3(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
    }

    static GameObject Load(string path)
    {
        var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (go == null) Debug.LogWarning($"[BrokenTracks] 找不到资产：{path}");
        return go;
    }

    /// <summary>临时实例化量包围盒，量完立刻销毁。</summary>
    static bool TryMeasure(GameObject prefab, out Bounds bounds)
    {
        bounds = default;
        if (prefab == null) return false;

        var inst = PrefabUtility.InstantiatePrefab(prefab) as GameObject;
        if (inst == null) return false;
        inst.hideFlags = HideFlags.HideAndDontSave;

        try
        {
            return TryMeasureInstance(inst, out bounds);
        }
        finally
        {
            Object.DestroyImmediate(inst);
        }
    }

    /// <summary>量场景里已有物体的世界包围盒。</summary>
    static bool TryMeasureInstance(GameObject go, out Bounds bounds)
    {
        bounds = default;
        var rends = go.GetComponentsInChildren<Renderer>(true);
        if (rends.Length == 0) return false;

        bounds = rends[0].bounds;
        for (int i = 1; i < rends.Length; i++) bounds.Encapsulate(rends[i].bounds);
        return true;
    }
}
