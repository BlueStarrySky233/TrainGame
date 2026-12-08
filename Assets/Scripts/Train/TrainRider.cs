using System.Collections.Generic;
using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 让玩家在行驶中的列车里稳稳站着。
    ///
    /// 核心思路：玩家在车厢里的位置用**车厢局部坐标**保存。
    /// 每帧先把「上一帧的局部坐标」换算成「这一帧的世界坐标」，
    /// 差值用 CharacterController.Move 交给它去解算——这样墙壁照样挡人，
    /// 但车厢带着人走。然后再让 PlayerController 叠加玩家自己的行走输入。
    ///
    /// 顺序很关键：
    ///   TrainDriver(-200) → TrainRider.Update(-100) → PlayerController(0)
    ///   → CabinetSeat(10) → CameraController(20)
    /// 少了任何一步都会有一帧延迟，高速时表现为抖动。
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class TrainRider : MonoBehaviour
    {
        [Header("引用")]
        [Tooltip("留空自动找")]
        [SerializeField] TrainDriver driver;
        [Tooltip("留空自动找")]
        [SerializeField] PlayerLocomotionState locomotion;

        [Header("车厢内部体积")]
        [Tooltip("按渲染器包围盒自动生成地板和四壁。只有车厢模型本身没带碰撞体时才需要")]
        [SerializeField] bool autoBuildCarriageColliders = true;

        [Tooltip("地板顶面距车厢包围盒底部的高度（米）")]
        [SerializeField] float floorHeightFromBottom = 0.35f;

        [Tooltip("地板/墙壁的厚度")]
        [SerializeField] float shellThickness = 0.15f;

        [Tooltip("车厢内部碰撞体所在层。必须不在雨粒子的 Collides With 里")]
        [SerializeField] int carriageLayer = 2;

        [Tooltip("内部体积向外留多少余量，让人能走到门口")]
        [SerializeField] float volumePadding = 0.6f;

        [Header("规则")]
        [Tooltip("玩家离列车超过这个距离就判定为脱离")]
        [SerializeField] float maxDistanceFromTrain = 40f;

        [Tooltip("玩家掉到列车下方超过这个距离就重生")]
        [SerializeField] float fallRespawnDistance = 30f;

        [Header("诊断")]
        [SerializeField] bool verbose = true;

        class Carriage
        {
            public Transform transform;
            public Bounds localBounds;      // 车厢局部空间的包围盒
            public Vector3 lastWorldPos;
            public Quaternion lastWorldRot;
            public bool hasLast;
        }

        readonly List<Carriage> carriages = new List<Carriage>();

        Transform ccRoot;
        CharacterController cc;

        Transform carriedCar;               // 当前所在车厢
        Vector3 localPos;                   // 玩家在车厢局部空间的位置
        float localYaw;                     // 玩家相对车厢的偏航
        bool riding;

        float lastCarYaw;
        int lastCarId = -1;

        public bool IsRiding => riding;
        public int CarriedCarId => lastCarId;
        public Vector3 LocalPosition => localPos;
        public float LocalYaw => localYaw;

        // 跳变监视
        Vector3 prevCarPos;
        Quaternion prevCarRot;
        bool hasPrevCar;
        int jumpReports;

        void Awake()
        {
            if (driver == null) driver = FindFirstObjectByType<TrainDriver>(FindObjectsInactive.Include);

            if (locomotion == null)
                locomotion = FindFirstObjectByType<PlayerLocomotionState>(FindObjectsInactive.Include);

            if (locomotion != null)
            {
                ccRoot = locomotion.CcRoot;
                cc = locomotion.Controller;
            }

            if (ccRoot == null)
            {
                var pc = FindFirstObjectByType<PlayerController>(FindObjectsInactive.Include);

                if (pc != null)
                {
                    cc = pc.GetComponentInParent<CharacterController>();
                    if (cc != null) ccRoot = cc.transform;
                }
            }
        }

        void Start()
        {
            if (driver == null || ccRoot == null)
            {
                Debug.LogWarning("[TrainRider] 缺 driver 或 CharacterController，携带功能不工作");
                enabled = false;
                return;
            }

            CollectCarriages();

            if (autoBuildCarriageColliders) BuildCarriageShells();

            WarnIfRainHitsCarriageLayer();
        }

        void CollectCarriages()
        {
            carriages.Clear();

            var cars = driver.Cars;

            for (int i = 0; i < cars.Count; i++)
            {
                var t = cars[i];
                if (t == null) continue;

                var c = new Carriage { transform = t };
                c.localBounds = MeasureLocalBounds(t);

                carriages.Add(c);

                if (verbose)
                {
                    Debug.Log($"[TrainRider] 车厢 {i} {t.name}：" +
                              $"局部包围盒中心={c.localBounds.center} 尺寸={c.localBounds.size}");
                }
            }
        }

        /// <summary>把车厢下所有渲染器的世界包围盒换算到车厢局部空间。</summary>
        static Bounds MeasureLocalBounds(Transform car)
        {
            var renderers = car.GetComponentsInChildren<Renderer>(true);

            bool has = false;
            Bounds world = default;

            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.enabled) continue;

                if (!has) { world = r.bounds; has = true; }
                else world.Encapsulate(r.bounds);
            }

            if (!has) return new Bounds(Vector3.zero, Vector3.one);

            // 用 8 个角点换算，避免旋转后的包围盒失真
            Vector3 center = car.InverseTransformPoint(world.center);
            Vector3 ext = world.extents;

            Vector3 localSize = Vector3.zero;

            for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                Vector3 corner = world.center + Vector3.Scale(ext, new Vector3(sx, sy, sz));
                Vector3 lc = car.InverseTransformPoint(corner);
                Vector3 d = lc - center;

                localSize.x = Mathf.Max(localSize.x, Mathf.Abs(d.x) * 2f);
                localSize.y = Mathf.Max(localSize.y, Mathf.Abs(d.y) * 2f);
                localSize.z = Mathf.Max(localSize.z, Mathf.Abs(d.z) * 2f);
            }

            return new Bounds(center, localSize);
        }

        /// <summary>
        /// 给每节车厢铺一层简化的内部外壳：一块地板 + 四面墙。
        /// 只用 BoxCollider，不碰 MeshCollider。
        /// </summary>
        void BuildCarriageShells()
        {
            for (int i = 0; i < carriages.Count; i++)
            {
                var c = carriages[i];
                if (c.transform == null) continue;

                // 已经有 Collider 就认为模型自带，不重复加
                if (c.transform.GetComponentInChildren<Collider>(true) != null)
                {
                    if (verbose) Debug.Log($"[TrainRider] {c.transform.name} 已有碰撞体，跳过自动生成");
                    continue;
                }

                var b = c.localBounds;

                float floorY = b.min.y + floorHeightFromBottom;
                float halfW = b.size.x * 0.5f;
                float halfL = b.size.z * 0.5f;
                float wallH = Mathf.Max(0.5f, b.size.y * 0.6f);

                // 地板
                MakeBox(c.transform, "CarFloor",
                        new Vector3(b.center.x, floorY - shellThickness * 0.5f, b.center.z),
                        new Vector3(b.size.x, shellThickness, b.size.z));

                // 左右墙
                MakeBox(c.transform, "CarWallL",
                        new Vector3(b.center.x - halfW, floorY + wallH * 0.5f, b.center.z),
                        new Vector3(shellThickness, wallH, b.size.z));

                MakeBox(c.transform, "CarWallR",
                        new Vector3(b.center.x + halfW, floorY + wallH * 0.5f, b.center.z),
                        new Vector3(shellThickness, wallH, b.size.z));

                // 前后端墙
                MakeBox(c.transform, "CarWallF",
                        new Vector3(b.center.x, floorY + wallH * 0.5f, b.center.z + halfL),
                        new Vector3(b.size.x, wallH, shellThickness));

                MakeBox(c.transform, "CarWallB",
                        new Vector3(b.center.x, floorY + wallH * 0.5f, b.center.z - halfL),
                        new Vector3(b.size.x, wallH, shellThickness));

                if (verbose)
                {
                    Debug.Log($"[TrainRider] {c.transform.name} 已生成内部外壳：" +
                              $"地板 y={floorY:F2} 尺寸={b.size.x:F1}×{b.size.z:F1} 墙高={wallH:F1}");
                }
            }
        }

        void MakeBox(Transform parent, string name, Vector3 localCenter, Vector3 size)
        {
            var go = new GameObject(name);
            go.layer = carriageLayer;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localCenter;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            var bc = go.AddComponent<BoxCollider>();
            bc.size = size;
        }

        /// <summary>
        /// 车厢内部碰撞体如果落在雨粒子的碰撞遮罩里，雨会被挡住。
        /// 这里只检查并报警，不改雨设置。
        /// </summary>
        void WarnIfRainHitsCarriageLayer()
        {
            var rains = FindObjectsByType<ParticleSystem>(FindObjectsInactive.Include, FindObjectsSortMode.None);

            for (int i = 0; i < rains.Length; i++)
            {
                var ps = rains[i];
                if (ps == null) continue;
                if (!ps.name.Contains("Rain") && !ps.name.Contains("Snow")) continue;

                var col = ps.collision;
                if (!col.enabled) continue;

                int mask = col.collidesWith;

                if ((mask & (1 << carriageLayer)) != 0)
                {
                    Debug.LogWarning($"[TrainRider] {ps.name} 的碰撞遮罩包含层 {carriageLayer}，" +
                                     "车厢内部碰撞体可能阻挡雨雪。把 carriageLayer 换到一个未被使用的层");
                }
            }
        }

        void Update()
        {
            if (ccRoot == null || cc == null) return;

            // 坐着的时候由 CabSeat 负责对齐，这里不参与
            if (locomotion != null && locomotion.IsSeated)
            {
                riding = false;
                carriedCar = null;
                lastCarId = -1;
                return;
            }

            // 先用上一帧的绑定，把玩家搬到车厢「现在」所在的位置，
            // 然后再做本帧的绑定检测。
            //
            // 顺序不能反过来：一帧卡顿之后车厢已经开出去几十米，
            // 玩家还留在原地。如果先检测，他不在任何车厢体积内，
            // 会当场被判成下车，之后再也不会被携带——表现就是
            // 「一阵卡顿过后人被卡下车」
            if (riding && carriedCar != null) Carry();

            UpdateCarriage();
            CheckFallRespawn();

            if (!riding) return;

            // 正常情况下上面已经带过，这里再带一次是为了覆盖本帧
            // 刚绑定上车、还没有被搬过去的情形。delta 接近 0 时是空操作
            Carry();
            MonitorJump();
        }

        /// <summary>
        /// 掉出世界就送回最后所在车厢的中心。
        /// 只在列车确实存在时生效，且不悄悄改状态——会记一条日志。
        ///
        /// 行驶中走出车厢是允许的（车门随时能开），所以外面没有地板时
        /// 玩家会掉下去，这里负责把人捞回来。
        /// </summary>
        void CheckFallRespawn()
        {
            if (driver == null || ccRoot == null) return;

            var cars = driver.Cars;
            if (cars.Count == 0) return;

            Transform reference = carriedCar != null ? carriedCar : cars[0];

            float below = reference.position.y - ccRoot.position.y;

            if (below <= fallRespawnDistance) return;

            Vector3 target = reference.TransformPoint(new Vector3(0f, 2f, 0f));

            cc.enabled = false;
            ccRoot.position = target;
            cc.enabled = true;

            riding = false;
            carriedCar = null;
            lastCarId = -1;

            Debug.LogWarning($"[TrainRider] 玩家掉出世界（低于车厢 {below:F1}m），" +
                             $"已送回车厢位置");
        }

        void LateUpdate()
        {
            if (!riding || carriedCar == null || ccRoot == null)
            {
                // 行走却没绑上车厢，且不在任何体积内——携带没生效
                if (locomotion != null && locomotion.IsWalking && ccRoot != null &&
                    driver != null && Mathf.Abs(driver.Speed) > 1f && !IsInsideVolume)
                {
                    if (unboundReports < 20)
                    {
                        unboundReports++;

                        Debug.LogWarning($"[TrainRider] 玩家在行走但未绑定车厢，" +
                                         $"且不在任何车厢体积内（速度 {driver.Speed:F1}m/s）");
                    }
                }

                return;
            }

            Vector3 prevLocal = localPos;

            // 只有玩家自己主动走动时才更新局部坐标。
            //
            // 无输入时把 localPos 冻住。携带过程里的微小误差
            // （cc.Move 的 skinWidth、CabSeat 后写位置、碰撞推挤）
            // 不该被吸收进来——每帧吸收一点，高速行驶时就会攒成
            // 肉眼可见的「玩家在车厢里缓慢向前爬」，
            // 而且远端同步过去之后同样在爬。
            //
            // 判断依据必须是真的按了方向键。之前用 playerInputMagnitude，
            // 而那个字段全项目没有任何地方赋值，永远是 0，于是 localPos
            // 永久冻结，人一进车厢就被拉回原位，手感像撞空气墙
            bool selfMoving = ResolveSelfMoving();

            if (selfMoving)
                localPos = carriedCar.InverseTransformPoint(ccRoot.position);

            Vector3 flat = ccRoot.forward;
            flat.y = 0f;

            if (flat.sqrMagnitude > 1e-6f)
            {
                float worldYaw = Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg;
                float carYaw = carriedCar.eulerAngles.y;

                localYaw = Mathf.DeltaAngle(carYaw, worldYaw);
            }

            // ── 漂移监视 ──
            // 玩家在车厢局部空间的坐标，站着不动时应该完全恒定。
            // 如果它持续朝一个方向爬，说明携带没跟上（一帧滞后会表现为稳定漂移）
            float dt = Time.deltaTime;

            if (dt > 1e-5f)
            {
                Vector3 d = localPos - prevLocal;
                driftSpeed = d.magnitude / dt;

                bool moving = ResolveSelfMoving();

                if (!moving && driver != null && Mathf.Abs(driver.Speed) > 1f &&
                    driftSpeed > 0.05f && driftReports < 30)
                {
                    driftReports++;

                    Debug.LogWarning($"[TrainRider] 玩家在车厢内漂移：{driftSpeed:F3}m/s " +
                                     $"方向={Fmt(d)} 局部位置={Fmt(localPos)} " +
                                     $"车速={driver.Speed:F1}m/s");
                }
            }

            unboundReports = 0;
        }

        static string Fmt(Vector3 v) => $"({v.x:F2}, {v.y:F2}, {v.z:F2})";

        /// <summary>玩家自己的输入强度，用来区分「漂移」和「正常走动」。</summary>
        public float playerInputMagnitude;

        /// <summary>
        /// 玩家自己这一帧有没有在主动移动（走或者跳）。
        ///
        /// 判断依据必须包含「在空中」：只按键的话，跳起来那一瞬输入是 0，
        /// localPos 就被冻住，而携带逻辑每帧都在把人往那个冻结的高度拉，
        /// 起跳速度被当成偏差抵消掉——表现就是站着跳不动。
        /// </summary>
        bool ResolveSelfMoving()
        {
            if (playerController == null)
                playerController = FindFirstObjectByType<PlayerController>(FindObjectsInactive.Include);

            if (playerController != null)
            {
                if (!playerController.IsGrounded) return true;

                return playerController.MoveInputMagnitude > 0.05f;
            }

            return playerInputMagnitude > 0.05f;
        }

        PlayerController playerController;

        [Tooltip("单帧携带位移超过这个距离就直接瞬移。" +
                 "正常最高速一帧只走一两米，几十米只可能是卡顿或暂停之后")]
        [SerializeField] float teleportThreshold = 5f;

        int teleportReports;

        float driftSpeed;
        int driftReports;
        int unboundReports;

        /// <summary>当前漂移速度（m/s）。站着不动时应该接近 0。</summary>
        public float DriftSpeed => driftSpeed;

        /// <summary>判断玩家在哪节车厢里。用局部体积，不看地面命中，跳跃时也能判定。</summary>
        void UpdateCarriage()
        {
            Vector3 p = ccRoot.position;

            int bestIndex = -1;
            float bestDist = float.MaxValue;

            for (int i = 0; i < carriages.Count; i++)
            {
                var c = carriages[i];
                if (c.transform == null) continue;

                Vector3 lp = c.transform.InverseTransformPoint(p);
                var b = c.localBounds;
                b.Expand(volumePadding * 2f);

                if (!b.Contains(lp)) continue;

                float d = (lp - c.localBounds.center).sqrMagnitude;
                if (d < bestDist) { bestDist = d; bestIndex = i; }
            }

            if (bestIndex < 0)
            {
                // 离开所有车厢体积
                if (riding)
                {
                    riding = false;
                    carriedCar = null;
                    lastCarId = -1;

                    if (verbose) Debug.Log("[TrainRider] 已离开车厢，交还世界空间");
                }

                return;
            }

            var target = carriages[bestIndex];

            if (!riding || carriedCar != target.transform)
            {
                // 换车或开始携带：用当前世界位置反算局部坐标，保证不跳
                carriedCar = target.transform;
                localPos = carriedCar.InverseTransformPoint(p);

                Vector3 flat = ccRoot.forward;
                flat.y = 0f;

                if (flat.sqrMagnitude > 1e-6f)
                {
                    float worldYaw = Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg;
                    localYaw = Mathf.DeltaAngle(carriedCar.eulerAngles.y, worldYaw);
                }

                riding = true;
                lastCarId = bestIndex;
                target.hasLast = false;

                if (verbose)
                {
                    Debug.Log($"[TrainRider] 开始携带：车厢 {bestIndex} {carriedCar.name} " +
                              $"局部位置={localPos}");
                }

                return;
            }

            lastCarId = bestIndex;

            // 玩家可能走到体积边缘，把局部坐标钳在体积内，防止下一帧被甩出去
            var bounds = target.localBounds;
            bounds.Expand(volumePadding * 2f);

            if (!bounds.Contains(localPos))
                localPos = bounds.ClosestPoint(localPos);
        }

        /// <summary>
        /// 把玩家从「上一帧的车厢局部位置」搬到「这一帧对应的世界位置」。
        ///
        /// 不自己调 cc.Move，而是把位移交给 PlayerController，让它和
        /// 输入、重力合并成同一次 Move。理由见 PlayerController.AddCarryDelta。
        /// </summary>
        void Carry()
        {
            Vector3 targetWorld = carriedCar.TransformPoint(localPos);
            Vector3 delta = targetWorld - ccRoot.position;

            float dist = delta.magnitude;

            if (dist < 1e-4f) return;

            // 卡顿、掉帧、或者暂停之后，车厢可能已经开出去很远。
            // 这么大的位移不能当作速度交给 cc.Move——它会被判定为
            // 一次高速冲刺，撞在车厢壁上就被挡下来，人被留在原地而车照开。
            // 超过这个距离就直接瞬移，跳过碰撞检测
            if (dist > teleportThreshold)
            {
                Teleport(targetWorld);

                if (teleportReports < 8)
                {
                    teleportReports++;

                    Debug.LogWarning($"[TrainRider] 携带位移过大（{dist:F1}m，" +
                                     $"一帧内车厢移动超过 {teleportThreshold:F1}m），" +
                                     "已直接瞬移对齐，避免被车厢壁挡下");
                }

                return;
            }

            if (playerController == null)
                playerController = FindFirstObjectByType<PlayerController>(FindObjectsInactive.Include);

            if (playerController != null)
                playerController.AddCarryDelta(delta, Time.deltaTime);
            else
                cc.Move(delta);   // 找不到控制器时退回旧做法
        }

        /// <summary>
        /// 关掉 CharacterController 再改位置，绕开它的碰撞解算。
        /// 恢复原来的启用状态，不碰 PlayerLocomotionState 的管理权。
        /// </summary>
        void Teleport(Vector3 worldPos)
        {
            bool wasEnabled = cc.enabled;

            cc.enabled = false;
            ccRoot.position = worldPos;
            cc.enabled = wasEnabled;

            // 瞬移之后上一帧的着地判定已经失效，
            // 让控制器下一帧重新检测，避免带着陈旧状态起跳
            var pc = playerController;
            if (pc != null) pc.ResetVerticalVelocity();
        }

        /// <summary>
        /// 车厢姿态跳变监视。不修正、不钳制，只报告——
        /// 分支道岔处的断口会在这里显形。
        /// </summary>
        void MonitorJump()
        {
            if (carriedCar == null) return;

            Vector3 pos = carriedCar.position;
            Quaternion rot = carriedCar.rotation;

            if (hasPrevCar && prevCarPos != Vector3.zero && prevCarRot != default)
            {
                float moved = Vector3.Distance(prevCarPos, pos);
                float turned = Quaternion.Angle(prevCarRot, rot);

                float speed = driver != null ? Mathf.Abs(driver.Speed) : 0f;
                float expected = speed * Time.deltaTime;

                if (jumpReports < 40 && (moved > expected + 0.05f || turned > 0.5f))
                {
                    jumpReports++;

                    Debug.LogWarning($"[TrainRider] 车厢姿态跳变：位移={moved:F3}m " +
                                     $"(预期 {expected:F3}m) 旋转={turned:F2}° " +
                                     $"车厢={carriedCar.name} 速度={speed:F1}m/s");
                }
            }

            prevCarPos = pos;
            prevCarRot = rot;
            hasPrevCar = true;
        }

        // ── 对外查询，给调试叠加层用 ──

        public int CarriageCount => carriages.Count;

        public bool IsInsideVolume
        {
            get
            {
                if (ccRoot == null) return false;

                Vector3 p = ccRoot.position;

                for (int i = 0; i < carriages.Count; i++)
                {
                    var c = carriages[i];
                    if (c.transform == null) continue;

                    var b = c.localBounds;
                    b.Expand(volumePadding * 2f);

                    if (b.Contains(c.transform.InverseTransformPoint(p))) return true;
                }

                return false;
            }
        }

        public Bounds GetLocalBounds(int index)
        {
            if (index < 0 || index >= carriages.Count) return default;
            return carriages[index].localBounds;
        }

        public Transform GetCarriage(int index)
        {
            if (index < 0 || index >= carriages.Count) return null;
            return carriages[index].transform;
        }
    }
}
