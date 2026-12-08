using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 驾驶位。三件事：
    /// 1. 观测 SeatInteraction 的坐/站状态。
    /// 2. 每帧把玩家的 CharacterController 根搬到座位位置，让人跟着车走。
    /// 3. 每帧把车头朝向写进 CameraController.yawBase，让视角和限制角跟着车体转。
    ///
    /// 不用 SetParent 把玩家挂进车厢：CameraController 会改写 transform.root 的朝向，
    /// 玩家一旦成为机车后代，transform.root 就是机车，相机会直接抹掉车体的 FBX 修正。
    /// 所以只搬运世界坐标与朝向基准，不动层级。
    ///
    /// 执行顺序 10：排在 TrainDriver(-200)、TrainRider(-100)、
    /// PlayerController(0) 之后，这样同一帧里能立刻看到"已经站起"，
    /// 不会在 LateUpdate 里再往座位上写一次位置。
    /// </summary>
    [DefaultExecutionOrder(10)]
    public class CabSeat : MonoBehaviour
    {
        [SerializeField] SeatInteraction seatInteraction;
        [Tooltip("座位锚点。留空则用本物体的位置")]
        [SerializeField] Transform seatAnchor;
        [Tooltip("留空会自动往上找 TrainCab，再通过它拿车头朝向")]
        [SerializeField] TrainCab cab;

        public bool IsOccupied { get; private set; }
        public GameObject Occupant { get; private set; }

        /// <summary>
        /// 这是不是主驾驶座。由 TrainCab 在 Awake 里标记。
        /// 只有主驾驶座在入座/站起时向服务器申报驾驶权，
        /// 副驾驶座只是个坐的地方，不参与驾驶。
        /// </summary>
        public bool IsDriverSeat { get; set; }

        TrainDriver driver;
        CameraController camController;
        float lastYawBase;

        void Awake()
        {
            if (seatInteraction == null) seatInteraction = GetComponent<SeatInteraction>();
            if (seatAnchor == null) seatAnchor = transform;

            var interactive = GetComponent<Interactive>();
            if (interactive == null) interactive = gameObject.AddComponent<Interactive>();

            if (string.IsNullOrEmpty(interactive.action))
                interactive.action = "坐上驾驶位";

            // 交互可能已经在 Inspector 里连到 SeatInteraction 了。
            // 那种情况下只观测状态，再挂一个转发就会双触发。
            if (interactive.interaction.GetPersistentEventCount() == 0)
            {
                interactive.interaction.AddListener(OnInteract);
            }
            else
            {
                Debug.Log($"[CabSeat] {name} 的 Interactive 已有绑定，CabSeat 只负责观测与跟随");
            }
        }

        void OnDestroy()
        {
            var interactive = GetComponent<Interactive>();
            if (interactive != null) interactive.interaction.RemoveListener(OnInteract);

            // 下车时把朝向基准还回去，否则玩家离开后视角还锁在车头方向。
            // 走 SetYawBase 让它平滑归零
            if (camController != null) camController.SetYawBase(0f);
        }

        int lastInteractFrame = -1;

        void OnInteract(GameObject player)
        {
            if (Time.frameCount == lastInteractFrame) return;
            lastInteractFrame = Time.frameCount;

            if (seatInteraction == null)
            {
                Debug.LogWarning("[CabSeat] 这个座位上没有 SeatInteraction，无法入座");
                return;
            }

            seatInteraction.ToggleSit(player);
        }

        void Update()
        {
            if (seatInteraction == null) return;

            bool sitting = seatInteraction.IsSitting;

            if (!IsOccupied && sitting)
            {
                IsOccupied = true;
                Occupant = seatInteraction.SittingPlayer;

                // CharacterController 的开关由 PlayerLocomotionState 统一管理，
                // 这里只做位置对齐。之前两处都在改，互相覆盖
                Debug.Log($"[SeatDiag] f={Time.frameCount} 入座 " +
                          $"Occupant={(Occupant != null ? Occupant.name : "null")}");

                if (IsDriverSeat) NotifySeatClaim(true);
            }
            else if (IsOccupied && !sitting)
            {
                Debug.LogWarning($"[SeatDiag] f={Time.frameCount} 座位被释放！" +
                                 $"Occupant={(Occupant != null ? Occupant.name : "null")} " +
                                 $"canDrive={(cab != null && cab.CanDrive)} " +
                                 $"引擎={(cab != null ? cab.State.ToString() : "无驾驶舱")}");

                // 站起时清掉朝向基准，把视角交还世界坐标。
                // 走 SetYawBase 让相机平滑过渡，不在这里瞬间归零
                if (camController != null) camController.SetYawBase(0f);
                camController = null;

                IsOccupied = false;
                Occupant = null;

                if (IsDriverSeat) NotifySeatClaim(false);
            }
        }

        /// <summary>
        /// 用 LateUpdate 是为了排在 CameraController.Update 之后，
        /// 保证这一帧渲染用的就是最新的位置与朝向基准。
        /// </summary>
        void LateUpdate()
        {
            if (!IsOccupied || Occupant == null) return;

            var ccRoot = Occupant.transform.parent;
            if (ccRoot == null) return;

            // ── MeasC：座位跟随的真实情况 ──
            // CharacterController 启用时直接写 transform.position 可能被它覆盖，
            // 玩家的实际位置和座位锚点就会错开，看起来就是"被甩下车"
            var cc = ccRoot.GetComponent<CharacterController>();

            Vector3 before = ccRoot.position;

            // 位置：人跟着座位走
            ccRoot.position = seatAnchor.position;

            Vector3 after = ccRoot.position;

            float err = Vector3.Distance(after, seatAnchor.position);
            float drift = Vector3.Distance(before, seatAnchor.position);

            if (measFrames < 400 && (err > 0.02f || drift > 0.5f))
            {
                measFrames++;

                Debug.Log($"[MeasC] f={Time.frameCount} " +
                          $"ccEnabled={(cc != null && cc.enabled)} " +
                          $"isGrounded={(cc != null && cc.isGrounded)} " +
                          $"before=({before.x:F2},{before.y:F2},{before.z:F2}) " +
                          $"after=({after.x:F2},{after.y:F2},{after.z:F2}) " +
                          $"anchor=({seatAnchor.position.x:F2},{seatAnchor.position.y:F2},{seatAnchor.position.z:F2}) " +
                          $"写后误差={err:F3}m 写入前偏差={drift:F3}m " +
                          $"sitting={seatInteraction.IsSitting} " +
                          $"canDrive={(cab != null && cab.CanDrive)} " +
                          $"ccRoot父={ccRoot.parent?.name ?? "null"}");
            }

            // 朝向：把车头方向喂给相机
            ResolveRefs();
            if (camController == null)
                camController = ccRoot.GetComponentInChildren<CameraController>(true);

            if (camController != null)
            {
                float yaw = ResolveHeadingYaw();
                if (!Mathf.Approximately(yaw, lastYawBase))
                {
                    float yawJump = Mathf.Abs(Mathf.DeltaAngle(lastYawBase, yaw));

                    if (measFrames < 400 && yawJump > 1f)
                    {
                        measFrames++;

                        Debug.Log($"[MeasC-Yaw] f={Time.frameCount} " +
                                  $"yawBase {lastYawBase:F1}° → {yaw:F1}° " +
                                  $"跳变={yawJump:F1}°");
                    }

                    // 走 SetYawBase，让相机平滑过去，不在站起/坐下瞬间跳
                    camController.SetYawBase(yaw);
                    lastYawBase = yaw;
                }
            }
        }

        int measFrames;

        /// <summary>
        /// 告诉服务器本机是否占着驾驶座。
        /// 服务器据此决定谁的油门输入有效；单人模式下不做任何事。
        /// </summary>
        void NotifySeatClaim(bool occupied)
        {
            var net = BrokenTracks.Net.TrainNet.Instance;

            if (net == null || !net.IsActive) return;

            net.ClaimDriverSeat(occupied);
        }

        float retryTimer;

        void ResolveRefs()
        {
            if (cab == null) cab = GetComponentInParent<TrainCab>();
            if (driver == null && cab != null) driver = cab.Driver;

            if (driver == null)
            {
                // 兜底：装配顺序不确定，每秒重试一次，避免每帧全局搜索
                retryTimer -= Time.deltaTime;
                if (retryTimer <= 0f)
                {
                    retryTimer = 1f;
                    driver = FindFirstObjectByType<TrainDriver>();
                }
            }
        }

        /// <summary>车头朝向换成水平面上的 yaw 角度。</summary>
        float ResolveHeadingYaw()
        {
            if (driver == null) return 0f;

            Vector3 h = driver.Heading;
            h.y = 0f;
            if (h.sqrMagnitude < 1e-6f) return 0f;

            return Mathf.Atan2(h.x, h.z) * Mathf.Rad2Deg;
        }
    }
}
