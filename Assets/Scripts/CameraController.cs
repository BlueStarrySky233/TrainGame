using UnityEngine;

/// <summary>
/// 第一人称视角。
///
/// 执行顺序 20：排在所有位置逻辑之后（TrainDriver -200、TrainRider -100、
/// PlayerController 0、CabSeat 10），这样渲染用的就是本帧最终的位置和朝向基准。
/// </summary>
[DefaultExecutionOrder(20)]
public class CameraController : MonoBehaviour
{
    [Header("Mouse Look")]
    [SerializeField] float mouseSensitivity = 150f;
    [SerializeField] float minPitch = -80f;   // looking down limit
    [SerializeField] float maxPitch = 80f;    // looking up limit
    [SerializeField] bool invertY = false;

    [Header("外部朝向基准")]
    [Tooltip("叠加到最终朝向的基准角度（度）。坐在车上时由 CabSeat 写入车头朝向，" +
             "这样可视角度的范围会跟着车身一起转，而不是锁死在世界坐标上")]
    public float yawBase = 0f;

    [Tooltip("yawBase 平滑逼近目标的速度（度/秒）。站起坐下时视角不会瞬移")]
    [SerializeField] float yawBaseBlendSpeed = 720f;

    float yawBaseTarget;

    /// <summary>
    /// 设置朝向基准的目标值。实际值会按 yawBaseBlendSpeed 平滑过去，
    /// 所以站起/坐下时视角是连续过渡而不是跳一下。
    /// </summary>
    public void SetYawBase(float value)
    {
        yawBaseTarget = value;
    }

    public bool clampYaw = false;
    public float maxYaw = 90f;
    public float minYaw = -90f;
    public bool freeCameraYaw = false;

    [SerializeField] float yaw;   // horizontal rotation
    [SerializeField] float pitch; // vertical rotation
    [SerializeField] float initialYaw;
    public float initialHeight;

    /// <summary>当前俯仰角（度）。玩家同步要把它发给其他客户端。</summary>
    public float Pitch => pitch;

    void Start()
    {
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
        initialYaw =
            transform.root.GetComponentInChildren<PlayerController>()
            .transform.localEulerAngles.y;

        // Start from the camera's current rotation
        yaw = transform.root.eulerAngles.y + initialYaw;
        pitch = transform.eulerAngles.x;
        initialHeight = transform.localPosition.y;
    }

    void Update()
    {
        // 暂停期间放开光标，让玩家能点 UI。
        //
        // 这里不再自己监听 Esc —— Esc 现在是暂停键，
        // 由 PlayerPauseInput 统一管。两处都听会互相打架。
        var net = BrokenTracks.Net.TrainNet.Instance;
        bool paused = net != null && net.IsActive && (net.IsPaused || net.IsLocalPaused);

        if (paused)
        {
            if (Cursor.lockState != CursorLockMode.None)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }

            // 暂停时不旋转视角，也不响应「点一下重新锁定」
            return;
        }

        // Re-lock when clicking (optional)
        if (Input.GetMouseButtonDown(0) && Cursor.lockState != CursorLockMode.Locked)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        // Only rotate while the cursor is locked
        if (Cursor.lockState != CursorLockMode.Locked)
            return;

        float mouseX = Input.GetAxis("Mouse X") * mouseSensitivity * Time.deltaTime;
        float mouseY = Input.GetAxis("Mouse Y") * mouseSensitivity * Time.deltaTime;

        yaw += mouseX;
        pitch += invertY ? mouseY : -mouseY;
        pitch = Mathf.Clamp(pitch, minPitch, maxPitch);

        if (clampYaw)
        {
            yaw = Mathf.Clamp(yaw, minYaw + initialYaw, maxYaw + initialYaw);
        }

        // yawBase 平滑逼近目标。用 MoveTowardsAngle 而不是 Lerp，
        // 这样跨 ±180° 时走最短路径，不会突然转一整圈
        if (!Mathf.Approximately(yawBase, yawBaseTarget))
        {
            yawBase = Mathf.MoveTowardsAngle(yawBase, yawBaseTarget,
                                             yawBaseBlendSpeed * Time.deltaTime);
        }

        // Apply rotation
        // yawBase 是外部叠加的朝向基准（坐在车上时就是车头朝向）。
        // freeCameraYaw 下 root 只负责基准朝向，相机自己在子物体上转 yaw，
        // 于是左右可视角度的范围天然跟着车身走。
        transform.root.localRotation = Quaternion.Euler(0f, yawBase + (freeCameraYaw ? 0f : yaw), 0f);
        transform.localRotation = Quaternion.Euler(pitch, freeCameraYaw ? yaw : 0f, 0f);
    }
}