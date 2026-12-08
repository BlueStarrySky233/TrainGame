using UnityEngine;
using UnityEngine.Rendering;
using BrokenTracks;

public class PlayerController : MonoBehaviour
{
    [Header("Movement Speeds")]
    [SerializeField] float walkSpeed = 2.5f;
    [SerializeField] float runSpeed = 5.5f;
    [SerializeField] float rotateSpeed = 12f;
    [SerializeField] float gravity = -20f;

    [Header("Jump")]
    [SerializeField] float jumpHeight = 1.5f;      // 想跳多高（米）
    [SerializeField] float coyoteTime = 0.1f;       // 离开地面后仍可起跳的宽限
    [SerializeField] float jumpBufferTime = 0.1f;   // 落地前提前按跳跃的缓冲

    [Header("天花板检测")]
    [Tooltip("头顶检测球的半径。要小于 CharacterController.radius，否则会蹭到旁边的墙")]
    [SerializeField] float ceilingCheckRadius = 0.28f;

    [Tooltip("检测球心相对胶囊顶部球心的偏移。正数往上")]
    [SerializeField] float ceilingCheckOffset = 0.05f;

    [Tooltip("哪些层算天花板。默认全部层，检测时会跳过玩家自己")]
    [SerializeField] LayerMask ceilingMask = ~0;

    [Header("References")]
    [SerializeField] Transform cameraTransform;

    [Header("活动范围")]
    [Tooltip("离已生成轨道最远能走多远（横向）")]
    [SerializeField] bool restrictRange = true;

    [SerializeField] float maxDistanceFromTrack = 90f;

    [Tooltip("掉到这个高度以下就判定为掉出世界，送回列车")]
    [SerializeField] float fallRecoverY = -80f;

    CharacterController cc;
    Animator anim;
    BrokenTracks.TrackStream stream;
    BrokenTracks.BranchManager branchManager;

    float verticalVelocity;

    /// <summary>当前垂直速度。远程玩家同步要用它驱动跳跃/下落动画的退出。</summary>
    public float VerticalVelocity => verticalVelocity;

    /// <summary>脚底是不是踩着东西。TrainRider 用它判断要不要更新局部位置。</summary>
    public bool IsGrounded => cc != null && cc.isGrounded;

    /// <summary>
    /// 玩家这一帧按方向键的强度（0..1）。
    /// TrainRider 用它区分「自己在走」和「只是被车带着」。
    /// </summary>
    public float MoveInputMagnitude => moveInput.magnitude;

    /// <summary>
    /// 车厢带着玩家走的位移速度（m/s）。
    ///
    /// TrainRider 每帧算出「玩家应该被车厢搬到哪」，但它不自己调 cc.Move——
    /// 那样会把一次移动拆成两次，isGrounded 被算两遍，两次结果不一致时
    /// 站着会抽搐、跳跃会时灵时不灵。它把这个位移作为速度交给这里，
    /// 和输入、重力合并进同一次 Move。
    /// </summary>
    Vector3 carryVelocity;

    public void AddCarryDelta(Vector3 worldDelta, float dt)
    {
        if (dt < 1e-5f) return;

        carryVelocity += worldDelta / dt;
    }

    /// <summary>
    /// 把垂直速度清零。车厢瞬移对齐之后调用——
    /// 那一瞬间的着地判定已经作废，带着旧的垂直速度会让玩家
    /// 在落地后弹一下或者悬空一帧
    /// </summary>
    public void ResetVerticalVelocity()
    {
        verticalVelocity = 0f;
    }
    Vector3 moveInput;
    Vector3 localMoveDir;

    float coyoteTimer;
    float jumpBufferTimer;

    // 天花板检测的复用缓冲，避免每帧分配
    readonly Collider[] ceilingHits = new Collider[8];

    Transform rainPart;
    Transform snowPart;

    public Camera cam;
    public float interactDistance = 3f;
    public LayerMask interactMask;

    public bool canMove = true;
    public bool allowInteraction = true;

    /// <summary>状态机。canMove 的自愈以它为准。</summary>
    PlayerLocomotionState locomotion;

    int canMoveDiag;

    void Start()
    {
        GetComponentInChildren<Renderer>().shadowCastingMode = ShadowCastingMode.ShadowsOnly;
        cc = GetComponentInParent<CharacterController>();
        anim = GetComponent<Animator>();
        anim.applyRootMotion = false;

        if (cameraTransform == null)
            cameraTransform = cam.transform;

        locomotion = GetComponentInParent<PlayerLocomotionState>();

        if (locomotion == null)
            locomotion = FindFirstObjectByType<PlayerLocomotionState>(FindObjectsInactive.Include);

        // 只查找一次并缓存
        var weather = GameObject.Find("WeatherMaster");
        if (weather != null)
            rainPart = weather.GetComponent<Weather_Rain>().GetSet_gPartRain.transform;

        if (weather != null)
            snowPart = weather.GetComponent<Weather_Snow>().GetSet_gPartSnow.transform;

        // 活动范围的判据是「离已生成轨道多远」，和列车位置无关。
        // 用车当锚点的话，车开走之后玩家原地就会被判越界
        stream = FindFirstObjectByType<BrokenTracks.TrackStream>(FindObjectsInactive.Include);

        // 分支也要算进活动范围，否则列车开上分支后玩家原地就被判越界
        branchManager = FindFirstObjectByType<BrokenTracks.BranchManager>(FindObjectsInactive.Include);

        if (stream == null)
            Debug.LogWarning("[PlayerController] 场景里没有 TrackStream，" +
                             "活动范围限制失效，只靠坠落兜底");
    }

    void Interaction()
    {
        Interactive script = null;
        if (Physics.Raycast(cam.transform.position, cam.transform.forward,
                            out RaycastHit hit, interactDistance, interactMask))
        {
            var interaction = hit.collider.GetComponentInParent<Interactive>();
            if (interaction != null) script = interaction;
            else 
            {
                PlayerUIBehavior.instance.actionPrompt.gameObject.SetActive(false);
                return;
            }
            

            PlayerUIBehavior.instance.actionPrompt.text = "按 E 以" + interaction.action;
            PlayerUIBehavior.instance.actionPrompt.gameObject.SetActive(true);
        }
        else
            PlayerUIBehavior.instance.actionPrompt.gameObject.SetActive(false);

        if (!Input.GetKeyDown(KeyCode.E) || script == null) return;

        script.interaction?.Invoke(gameObject);
    }

    void Update()
    {
        if (allowInteraction)
            Interaction();

        // ---------- Weather follow ----------
        if (rainPart != null)
        {
            rainPart.position = new Vector3(
                transform.position.x,
                transform.position.y + 10f,
                transform.position.z);
        }
        if (snowPart != null)
        {
            snowPart.position = new Vector3(
                transform.position.x,
                transform.position.y + 10f,
                transform.position.z);
        }


        // 状态机（PlayerLocomotionState）才是「该不该能动」的权威。
        // canMove 是 SeatInteraction 写的第二套开关，两者会不同步：
        // isSitting 一旦卡在 true，canMove 就永久为 false，
        // 玩家在任何地方都走不了。这里以状态机为准做一次自愈。
        if (!canMove && locomotion != null && locomotion.IsWalking)
        {
            if (canMoveDiag < 3)
            {
                canMoveDiag++;

                Debug.LogWarning("[PlayerController] canMove 卡在 false，但状态机是 Walking，" +
                                 "已自动恢复。检查 SeatInteraction 是否漏了站起");
            }

            canMove = true;
        }

        if (!canMove) return;
        // ---------- Input ----------
        float h = Input.GetAxisRaw("Horizontal");
        float v = Input.GetAxisRaw("Vertical");
        Vector3 rawInput = new Vector3(h, 0f, v).normalized;

        // ---------- Camera-relative movement direction ----------
        if (cameraTransform != null && rawInput.magnitude > 0.01f)
        {
            Vector3 camForward = cameraTransform.forward;
            Vector3 camRight = cameraTransform.right;
            camForward.y = 0f;
            camRight.y = 0f;
            camForward.Normalize();
            camRight.Normalize();

            moveInput = (camForward * rawInput.z + camRight * rawInput.x).normalized;
        }
        else
        {
            moveInput = Vector3.zero;
        }

        // ---------- Character faces camera ----------
        if (cameraTransform != null)
        {
            Vector3 lookDir = cameraTransform.forward;
            lookDir.y = 0f;
            if (lookDir.sqrMagnitude > 0.001f)
            {
                Quaternion targetRot = Quaternion.LookRotation(lookDir);
                cc.transform.rotation = Quaternion.Slerp(
                    cc.transform.rotation, targetRot, rotateSpeed * Time.deltaTime);
            }
        }

        // ---------- Animation ----------
        localMoveDir = cc.transform.InverseTransformDirection(moveInput);

        bool isRunning = Input.GetKey(KeyCode.LeftShift);
        float speedParam = moveInput.magnitude > 0.01f ? (isRunning ? 2f : 1f) : 0f;

        anim.SetFloat("Speed", Mathf.MoveTowards(anim.GetFloat("Speed"), speedParam, Time.deltaTime * 8f));
        anim.SetFloat("VelocityX", localMoveDir.x);
        anim.SetFloat("VelocityY", verticalVelocity);
        anim.SetFloat("VelocityZ", localMoveDir.z * speedParam);
        anim.SetBool("IsGrounded", cc.isGrounded);

        // 如果你的 Animator 有对应参数，可以取消注释
        // anim.SetBool("IsGrounded", cc.isGrounded);

        // ---------- Jump ----------
        // 跳跃缓冲：按下跳跃后一小段时间内，落地时自动起跳
        if (Input.GetButtonDown("Jump"))
            jumpBufferTimer = jumpBufferTime;
        else
            jumpBufferTimer -= Time.deltaTime;

        // 土狼时间：刚走下边缘的一小段时间内仍可起跳
        if (cc.isGrounded)
            coyoteTimer = coyoteTime;
        else
            coyoteTimer -= Time.deltaTime;

        if (jumpBufferTimer > 0f && coyoteTimer > 0f)
        {
            // 由高度反推初速度：v = sqrt(2 * |g| * h)
            verticalVelocity = Mathf.Sqrt(2f * Mathf.Abs(gravity) * jumpHeight);
            jumpBufferTimer = 0f;
            coyoteTimer = 0f;
            anim.SetTrigger("Jump");

            // 一次性事件：远程机器只在计数器变大时播一次，
            // 后来加入的人不会重放历史
            NotifyOneShot(1);
        }

        // ---------- Gravity ----------
        if (cc.isGrounded && verticalVelocity < 0f)
            verticalVelocity = -2f;   // 贴地时给一点向下的力，防止悬空
        else
            verticalVelocity += gravity * Time.deltaTime;

        // ---------- 天花板 ----------
        // 正在上升但头顶有东西，立刻把向上的速度清掉，改为下落。
        // 不做这一步的话，CharacterController 会挡住位移但速度还在，
        // 玩家会贴在天花板上一直施加向上的推力，跳一下粘半天
        if (verticalVelocity > 0f && IsUnderCeiling())
            verticalVelocity = 0f;

        // ---------- Movement ----------
        float currentSpeed = isRunning ? runSpeed : walkSpeed;
        Vector3 horizontalMove = moveInput * currentSpeed;

        horizontalMove = ClampToRange(horizontalMove);

        // 车厢携带的位移合并进来，只调一次 cc.Move。
        //
        // 之前 TrainRider 自己调一次、这里再调一次，两次都会重算
        // isGrounded 和 CollisionFlags。两次结果不一致时：
        // 站着时重力反复累积又抵消（抽搐），
        // 跳跃时 coyote time 判断不准（有时跳不起来、有时掉不下来）。
        Vector3 finalMove = horizontalMove + Vector3.up * verticalVelocity + carryVelocity;

        // 用完就清。每帧由 TrainRider 重新给，没给就是 0
        carryVelocity = Vector3.zero;

        CollisionFlags flags = cc.Move(finalMove * Time.deltaTime);

        // 兜底：CheckSphere 可能因为球心位置差一点点漏判，
        // Move 的返回值直接告诉我们这一帧撞没撞到上方
        if ((flags & CollisionFlags.Above) != 0 && verticalVelocity > 0f)
            verticalVelocity = 0f;

        RecoverIfFellOut();
    }

    /// <summary>
    /// 头顶有没有东西。
    ///
    /// CharacterController 是胶囊：两端各一个 radius 的半圆，
    /// 所以顶部球心在 center + up * (height/2 - radius)。
    /// 在这个位置上放一个略小的球做 OverlapSphere 检测。
    ///
    /// 只认「在头顶上方」的碰撞体，避免站立时被贴脸的墙误判成天花板。
    /// </summary>
    bool IsUnderCeiling()
    {
        if (cc == null) return false;

        Vector3 worldCenter = cc.transform.position + cc.center;

        float topSphereY = worldCenter.y + cc.height * 0.5f - cc.radius;

        Vector3 probe = new Vector3(worldCenter.x,
                                    topSphereY + ceilingCheckOffset,
                                    worldCenter.z);

        int count = Physics.OverlapSphereNonAlloc(probe, ceilingCheckRadius, ceilingHits,
                                                  ceilingMask, QueryTriggerInteraction.Ignore);

        float headTopY = worldCenter.y + cc.height * 0.5f;

        for (int i = 0; i < count; i++)
        {
            var hit = ceilingHits[i];
            if (hit == null) continue;

            // 跳过自己。CharacterController 本身也是 Collider，
            // IsChildOf 对自身返回 true
            if (hit.transform.IsChildOf(cc.transform)) continue;

            // 只认头顶上方的。贴着身体侧面或脚下的不算天花板
            if (hit.ClosestPoint(probe).y < headTopY - 0.01f) continue;

            return true;
        }

        return false;
    }

    /// <summary>
    /// 掉出世界的兜底。轨道尽头没有地面也没有碰撞体，玩家会直接下坠。
    ///
    /// 阈值是相对列车的：绝对高度在不同赛道抬高下不一定适用，
    /// 而「比车低四十米」在任何地形上都意味着掉下去了。
    /// </summary>
    /// <summary>
    /// 把一次性动作告诉 PlayerSync，让它随下条姿态消息发给其他客户端。
    /// 单人模式下 PlayerSync 为空，这里什么也不做。
    /// </summary>
    void NotifyOneShot(byte kind)
    {
        if (playerSync == null)
            playerSync = FindFirstObjectByType<BrokenTracks.Net.PlayerSync>(FindObjectsInactive.Include);

        if (playerSync != null) playerSync.RaiseEvent(kind);
    }

    BrokenTracks.Net.PlayerSync playerSync;

    void RecoverIfFellOut()
    {
        var train = FindFirstObjectByType<BrokenTracks.TrainDriver>(FindObjectsInactive.Include);

        float floorY = train != null
            ? train.transform.position.y - 40f
            : fallRecoverY;

        if (transform.position.y > floorY) return;

        if (train == null)
        {
            Debug.LogWarning("[PlayerController] 玩家掉出世界但找不到列车，无法送回");
            return;
        }

        // CharacterController 会覆盖 transform 赋值，必须先关掉再改位置
        cc.enabled = false;
        transform.position = train.transform.position + Vector3.up * 2f;
        cc.enabled = true;

        verticalVelocity = 0f;

        Debug.Log($"[PlayerController] 玩家掉出世界（y={transform.position.y:F1}），已送回列车");
    }

    /// <summary>
    /// 把玩家限制在已生成轨道的范围内。
    ///
    /// 两条判据缺一不可：
    /// 横向——离轨道中心线不能太远；
    /// 纵向——弧长必须落在已生成区间内。
    /// 只测距离的话，玩家沿轨道走到尽头时距离恒为零，拦不住。
    /// </summary>
    Vector3 ClampToRange(Vector3 horizontalMove)
    {
        if (!restrictRange || stream == null) return horizontalMove;

        Vector3 next = transform.position + horizontalMove * Time.deltaTime;

        bool blocked = IsOutOfRange(next);

        // 已经越界：往回走（回到合法范围）就放行，避免卡死
        if (blocked && !IsOutOfRange(transform.position))
            blocked = false;

        return blocked ? Vector3.zero : horizontalMove;
    }

    /// <summary>
    /// 玩家是否走得太远。
    ///
    /// 只判横向距离——离任意一条已生成轨道的中心线有多远。
    /// 之前还加了弧长区间判据，但列车正常位置就在「末端 - 预读距离」处，
    /// 那个判据会把人直接锁死在禁区里，下车就动不了。
    /// 横向距离本身已经能覆盖「走到尽头」的情况：末端之外没有轨道点，
    /// 离最近点的距离会迅速变大。
    ///
    /// 主线和大大小小的分支都要查，否则列车开上分支后玩家原地就被判越界。
    /// </summary>
    bool IsOutOfRange(Vector3 pos)
    {
        float best = float.MaxValue;
        bool found = false;

        if (stream != null && stream.TryGetTrackArc(pos, out _, out float lat))
        {
            found = true;
            best = lat;
        }

        if (branchManager != null)
        {
            var list = branchManager.Branches;

            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var b = list[i];
                    if (b == null || b.Dead || b.Stream == null) continue;

                    if (b.Stream.TryGetTrackArc(pos, out _, out float bl))
                    {
                        found = true;
                        if (bl < best) best = bl;
                    }
                }
            }
        }

        if (!found) return true;

        return best > maxDistanceFromTrack;
    }
}