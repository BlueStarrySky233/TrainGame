using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 驾驶舱。管理「没人 → 有人 → 启动中 → 可驾驶」这条唯一的状态链。
    /// TrainDriver 只认 CanDrive，所以玩家没坐进来、或者引擎没启动，车都动不了。
    /// </summary>
    public class TrainCab : MonoBehaviour
    {
        public enum EngineState { Off, Cranking, Running }

        [Header("座位（复用场景里已有的 DriversSeat / AssistantsSeat）")]
        [Tooltip("主驾驶位。留空会按名字在子物体里自动找 DriversSeat")]
        [SerializeField] CabSeat seat;
        [Tooltip("副驾驶位，只用于入座，不参与启动判定")]
        [SerializeField] CabSeat assistantSeat;

        [Header("启动")]
        [SerializeField] float crankDuration = 2.5f;
        [SerializeField] KeyCode startKey = KeyCode.F;

        [Header("表现（可留空）")]
        [SerializeField] ParticleSystem exhaustSmoke;
        [SerializeField] AudioSource audioSource;
        [SerializeField] AudioClip crankClip;
        [SerializeField] AudioClip runningClip;

        [Header("提示")]
        [SerializeField] bool showPrompts = true;

        public EngineState State { get; private set; } = EngineState.Off;
        public bool SeatOccupied => seat != null && seat.IsOccupied;

        /// <summary>
        /// 能不能开车。
        ///
        /// 网络模式下「座位上有没有人」以服务器的登记为准，
        /// 不能用本地的 seat.IsOccupied：客户端玩家站起时，
        /// 服务器那边的 seat 仍然是「有人」——它根本不知道对方站起来了。
        /// 不这样改的话，驾驶员下车后车还会照常跑。
        /// </summary>
        public bool CanDrive
        {
            get
            {
                if (State != EngineState.Running) return false;

                var net = BrokenTracks.Net.TrainNet.Instance;
                bool networked = net != null && net.IsActive;

                return networked ? net.HasDriver : SeatOccupied;
            }
        }

        /// <summary>
        /// 引擎状态由服务器写、客户端读。客户端不做状态机，
        /// 否则两边各自计时，启动时间会越差越多。
        /// </summary>
        void SetState(EngineState s)
        {
            if (State == s) return;

            State = s;
        }

        /// <summary>驾驶这列车的驱动器。由 TrainDriver 反向登记，座位靠它取车头朝向。</summary>
        public TrainDriver Driver { get; private set; }
        public void SetDriver(TrainDriver d) { Driver = d; }

        float crankTimer;
        string ownedPrompt;

        void Awake()
        {
            ResolveSeats();

            if (seat == null)
            {
                Debug.LogError("[TrainCab] 没找到驾驶位（CabSeat 组件）。" +
                               "运行 Tools/BrokenTracks/④ 装配驾驶舱，或确认座位节点名字含 DriversSeat");
            }
        }

        /// <summary>
        /// 按名字认座位。座位是用户在场景里自己摆的，
        /// 名字对不上时退化为「找到的第一个座位当主驾驶位」。
        /// </summary>
        void ResolveSeats()
        {
            if (seat == null) seat = FindSeatByName("DriversSeat");
            if (assistantSeat == null) assistantSeat = FindSeatByName("AssistantsSeat");

            if (seat == null) seat = GetComponentInChildren<CabSeat>(true);

            if (assistantSeat == seat) assistantSeat = null;

            // 只有主驾驶座参与驾驶权申报，副驾驶座只是个坐的地方
            if (seat != null) seat.IsDriverSeat = true;
            if (assistantSeat != null) assistantSeat.IsDriverSeat = false;
        }

        CabSeat FindSeatByName(string fragment)
        {
            foreach (var s in GetComponentsInChildren<CabSeat>(true))
            {
                // CabSeat 常挂在 DriversSeat 下面的 Seat 子物体上，
                // 只看自身名字会漏，要顺着祖先链比对
                if (NameChainContains(s.transform, fragment)) return s;
            }
            return null;
        }

        static bool NameChainContains(Transform t, string fragment)
        {
            var cur = t;
            while (cur != null)
            {
                if (cur.name.IndexOf(fragment, System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                cur = cur.parent;
            }
            return false;
        }

        void Update()
        {
            var net = BrokenTracks.Net.TrainNet.Instance;

            bool networked = net != null && net.IsActive;
            bool isServer = !networked || net.IsServer;

            if (isServer)
            {
                TickServer(net, networked);
            }
            else
            {
                // 客户端只跟随服务器的引擎状态，不跑自己的计时器
                SetState((EngineState)net.EngineStateClient);
            }

            UpdatePrompt();
        }

        /// <summary>服务器（或单人）跑真正的状态机。</summary>
        void TickServer(BrokenTracks.Net.TrainNet net, bool networked)
        {
            // 只有驾驶座有人时才响应启动键
            if (SeatOccupied && State == EngineState.Off && Input.GetKeyDown(startKey))
                BeginCrank();

            if (State == EngineState.Cranking)
            {
                crankTimer += Time.deltaTime;
                if (crankTimer >= crankDuration) FinishCrank();
            }

            // 状态一变就同步给客户端
            if (networked) net.PublishEngineState((int)State);
        }

        void BeginCrank()
        {
            SetState(EngineState.Cranking);
            crankTimer = 0f;

            if (audioSource != null && crankClip != null) audioSource.PlayOneShot(crankClip);
            if (exhaustSmoke != null) exhaustSmoke.Play();

            Debug.Log("[TrainCab] 引擎启动中，稍等片刻…");
        }

        void FinishCrank()
        {
            SetState(EngineState.Running);

            if (audioSource != null && runningClip != null)
            {
                audioSource.clip = runningClip;
                audioSource.loop = true;
                audioSource.Play();
            }

            Debug.Log("[TrainCab] 引擎运转正常，可以开车了（W 加速 / S 制动）");
        }

        void UpdatePrompt()
        {
            if (!showPrompts) return;
            if (PlayerUIBehavior.instance == null) return;

            var prompt = PlayerUIBehavior.instance.actionPrompt;
            if (prompt == null) return;

            if (!SeatOccupied)
            {
                // 离开座位时只撤掉自己写的那条，别去干扰玩家原有的交互提示
                if (ownedPrompt != null && prompt.text == ownedPrompt)
                    prompt.gameObject.SetActive(false);
                ownedPrompt = null;
                return;
            }

            string text;
            switch (State)
            {
                case EngineState.Off:
                    text = $"按 {startKey} 启动引擎";
                    break;
                case EngineState.Cranking:
                    text = "引擎启动中…";
                    break;
                default:
                    text = "W 加速 / S 制动 / 空格急停 / Q 起立";
                    break;
            }

            if (prompt.text != text) prompt.text = text;
            if (!prompt.gameObject.activeSelf) prompt.gameObject.SetActive(true);
            ownedPrompt = text;
        }
    }
}
