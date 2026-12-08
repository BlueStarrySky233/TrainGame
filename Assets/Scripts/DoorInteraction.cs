using System.Collections;
using UnityEngine;

public enum DoorRotationAxis { X, Y, Z }

public class DoorInteraction : MonoBehaviour
{
    public float openAngle = 90f;
    public float openSpeed = 2f;
    public bool isOpen = false;

    [Header("Rotation Axis")]
    [Tooltip("门绕本地哪个轴旋转开关。你的模型是绕 Z 轴，就选 Z")]
    public DoorRotationAxis rotationAxis = DoorRotationAxis.Z;
    [Tooltip("门板从铰链伸展的本地方向。绕 Z 转时通常是 local X (1,0,0)")]
    public Vector3 doorPanelLocalAxis = Vector3.right;

    [Header("Auto Direction")]
    public bool autoDoorDirection = false;

    [Header("Initial State")]
    [Tooltip("isOpen 为 true 时，用它标记初始打开方向是 +openAngle 还是 -openAngle。\n" +
             "autoDoorDirection 的门建议直接让 prefab 处于关闭状态（isOpen=false），那样就不需要这个猜测")]
    public float initialOpenSign = 1f;

    [Header("Audio")]
    public AudioClip openClip;
    public AudioClip closeClip;

    // 用局部旋转记录关闭姿态：父物体（车厢、车站）怎么转都不影响
    private Quaternion _closedLocalRot;
    private Coroutine _currentCoroutine;
    private AudioSource _source;
    private Interactive _interactive;

    /// <summary>
    /// 本次开门用的方向（+1 或 -1）。
    ///
    /// autoDoorDirection 让开门方向取决于「按门的人站在哪一侧」，
    /// 所以两台机器各自算会得到相反的结果。这个值必须由服务器决定并同步，
    /// 光同步 isOpen 是不够的——门会开向另一侧。
    /// </summary>
    public float CurrentOpenSign { get; private set; } = 1f;

    public bool IsOpen => isOpen;

    int doorId = int.MinValue;

    /// <summary>
    /// 稳定的门 id。由「属于第几节车厢」+「车厢内的层级路径」组成，
    /// 两台机器上同一扇门算出来必须相同。
    ///
    /// 不用 GetInstanceID，那个每台机器都不一样；
    /// 也不用世界坐标，车在动。
    /// </summary>
    public int DoorId
    {
        get
        {
            if (doorId == int.MinValue) doorId = ComputeDoorId();
            return doorId;
        }
    }

    int ComputeDoorId()
    {
        int owner = ResolveOwnerIndex();
        int local = ComputeLocalPathIndex();

        unchecked
        {
            return owner * 10007 + local;
        }
    }

    /// <summary>这扇门属于第几节车厢。-1 表示不属于任何车厢（例如车站门）。</summary>
    int ResolveOwnerIndex()
    {
        var driver = FindFirstObjectByType<BrokenTracks.TrainDriver>(FindObjectsInactive.Include);

        if (driver == null) return -1;

        var cars = driver.Cars;

        for (int i = 0; i < cars.Count; i++)
        {
            var car = cars[i];
            if (car == null) continue;
            if (transform.IsChildOf(car)) return i;
        }

        return -1;
    }

    /// <summary>
    /// 从根到本物体的层级索引累积成一个数。
    /// 车厢是同一个预制体复制出来的，内部结构完全一致，所以两台机器上算出来相同。
    /// </summary>
    int ComputeLocalPathIndex()
    {
        unchecked
        {
            int h = 17;
            var cur = transform;

            while (cur != null)
            {
                h = h * 31 + cur.GetSiblingIndex();
                cur = cur.parent;
            }

            return h;
        }
    }

    private Vector3 RotationAxisLocal => rotationAxis switch
    {
        DoorRotationAxis.X => Vector3.right,
        DoorRotationAxis.Y => Vector3.up,
        _ => Vector3.forward,   // Z
    };

    void Start()
    {
        _source = GetComponent<AudioSource>();
        _interactive = GetComponent<Interactive>();

        if (!isOpen)
        {
            _closedLocalRot = transform.localRotation;
        }
        else
        {
            // 初始就开着的门：反推关闭姿态。
            // 这里只能猜方向，所以 autoDoorDirection 的门请尽量保持 isOpen=false。
            _closedLocalRot = transform.localRotation *
                              Quaternion.AngleAxis(-openAngle * initialOpenSign, RotationAxisLocal);
        }

        _interactive.action = isOpen ? "关门" : "开门";
    }

    public void Toggle(GameObject player)
    {
        var net = BrokenTracks.Net.TrainNet.Instance;

        // 网络模式下由服务器决定开还是关、往哪边开。
        //
        // 不能各自本地切换：autoDoorDirection 依赖玩家位置，
        // 不同客户端算出来的开门方向是相反的，两台机器会看到门开向不同侧。
        if (net != null && net.IsActive)
        {
            net.RequestDoorToggle(DoorId);
            return;
        }

        float sign = isOpen ? 1f : (autoDoorDirection ? DetermineOpenAngle(player) : openAngle) / openAngle;

        ApplyToggle(sign);
    }

    /// <summary>
    /// 按给定的开门方向符号切换状态，并播动画。
    /// 服务器本地调用、客户端收到同步后也调用这个，保证表现一致。
    /// </summary>
    public void ApplyToggle(float sign)
    {
        CurrentOpenSign = sign >= 0f ? 1f : -1f;

        Quaternion targetLocal;

        if (isOpen)
        {
            targetLocal = _closedLocalRot;          // 关门永远回固定关闭姿态
            if (_source != null) _source.clip = closeClip;
        }
        else
        {
            float angle = CurrentOpenSign * openAngle;
            targetLocal = _closedLocalRot * Quaternion.AngleAxis(angle, RotationAxisLocal);
            if (_source != null) _source.clip = openClip;
        }

        if (_source != null) _source.Play();

        if (_currentCoroutine != null) StopCoroutine(_currentCoroutine);
        _currentCoroutine = StartCoroutine(ToggleDoor(targetLocal));
    }

    /// <summary>按门人位置算开门方向，返回值永远是 ±1。服务器收到客户端请求时用。</summary>
    public float ComputeSignFor(Vector3 playerPos)
    {
        if (isOpen) return CurrentOpenSign;
        if (!autoDoorDirection) return 1f;

        return DetermineOpenAngle(playerPos) >= 0f ? 1f : -1f;
    }

    /// <summary>服务器按门人位置算开门方向，返回值永远是 ±1。</summary>
    public float ComputeSignFor(GameObject player)
    {
        if (player == null) return ComputeSignFor(transform.position + transform.forward);

        return ComputeSignFor(player.transform.position);
    }

    /// <summary>按 id 找一扇门。服务器收到请求时用。</summary>
    public static DoorInteraction FindById(int id)
    {
        var all = FindObjectsByType<DoorInteraction>(FindObjectsSortMode.None);

        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] != null && all[i].DoorId == id) return all[i];
        }

        return null;
    }

    /// <summary>根据玩家位置决定开门角度：+openAngle 或 -openAngle</summary>
    private float DetermineOpenAngle(GameObject player)
    {
        if (player == null) return openAngle;

        return DetermineOpenAngle(player.transform.position);
    }

    /// <summary>
    /// 按给定位置决定开门角度。服务器收到客户端发来的坐标时走这个重载——
    /// 它没有对方的 GameObject，只有位置。
    /// </summary>
    private float DetermineOpenAngle(Vector3 playerPos)
    {
        // 旋转轴和门板方向都转到世界空间
        Vector3 axisWorld = transform.TransformDirection(RotationAxisLocal).normalized;
        Vector3 panelWorld = transform.TransformDirection(doorPanelLocalAxis);

        // 投影到垂直于旋转轴的平面上，得到“门板在转动平面内的伸展方向”
        Vector3 panelDir = Vector3.ProjectOnPlane(panelWorld, axisWorld);
        if (panelDir.sqrMagnitude < 0.0001f) return openAngle;
        panelDir.Normalize();

        Vector3 toPlayer = playerPos - transform.position;
        toPlayer = Vector3.ProjectOnPlane(toPlayer, axisWorld);
        if (toPlayer.sqrMagnitude < 0.0001f) return openAngle;
        toPlayer.Normalize();

        // Cross(panelDir, toPlayer) 在旋转轴上的投影：
        // > 0 → 玩家在门板“逆着轴看逆时针”一侧，门正向转会撞向玩家 → 用负角
        // < 0 → 玩家在另一侧 → 用正角
        float sign = Vector3.Dot(Vector3.Cross(panelDir, toPlayer), axisWorld);
        return sign > 0f ? -openAngle : openAngle;
    }

    private IEnumerator ToggleDoor(Quaternion targetLocal)
    {
        isOpen = !isOpen;
        _interactive.action = isOpen ? "关门" : "开门";

        float degPerSec = openSpeed * 90f;
        while (Quaternion.Angle(transform.localRotation, targetLocal) > 0.1f)
        {
            transform.localRotation = Quaternion.RotateTowards(
                transform.localRotation, targetLocal, degPerSec * Time.deltaTime);
            yield return null;
        }
        transform.localRotation = targetLocal;
    }
}
