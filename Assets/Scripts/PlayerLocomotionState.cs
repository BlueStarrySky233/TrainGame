using System;
using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 玩家移动状态的唯一持有者。
    ///
    /// 之前 isSitting 存在 SeatInteraction，CabSeat 又靠观测它来驱动跟随和 yawBase，
    /// PlayerController 用 canMove，CameraController 用 clampYaw/freeCameraYaw——
    /// 四份状态各改各的，很容易出现「座位说站着、相机说坐着」这种不一致。
    ///
    /// 现在只有这里能改。其他地方一律查询，改状态必须走 Sit() / Stand()。
    /// </summary>
    [DefaultExecutionOrder(-300)]
    public class PlayerLocomotionState : MonoBehaviour
    {
        public enum Mode { Walking, Seated }

        [SerializeField] Mode mode = Mode.Walking;

        public Mode Current => mode;
        public bool IsWalking => mode == Mode.Walking;
        public bool IsSeated => mode == Mode.Seated;

        /// <summary>状态变化时触发。参数是新状态。</summary>
        public event Action<Mode> Changed;

        /// <summary>持有 CharacterController 的那个物体。座位和携带都要用它。</summary>
        public Transform CcRoot { get; private set; }

        public CharacterController Controller { get; private set; }

        void Awake()
        {
            var pc = GetComponentInChildren<PlayerController>(true);

            if (pc == null) pc = GetComponentInParent<PlayerController>();

            Controller = pc != null
                ? pc.GetComponentInParent<CharacterController>()
                : GetComponentInParent<CharacterController>();

            if (Controller != null) CcRoot = Controller.transform;
            else Debug.LogError("[PlayerLocomotionState] 找不到 CharacterController");
        }

        public void Sit()
        {
            if (mode == Mode.Seated)
            {
                Debug.LogWarning("[PlayerLocomotionState] 已经坐着，重复 Sit 被忽略");
                return;
            }

            Set(Mode.Seated);
        }

        public void Stand()
        {
            if (mode == Mode.Walking)
            {
                Debug.LogWarning("[PlayerLocomotionState] 已经站着，重复 Stand 被忽略");
                return;
            }

            Set(Mode.Walking);
        }

        void Set(Mode next)
        {
            if (mode == next) return;

            mode = next;

            Debug.Log($"[PlayerLocomotionState] {next} " +
                      $"(cc={(Controller != null ? Controller.enabled.ToString() : "无")})");

            Changed?.Invoke(next);
        }

        /// <summary>
        /// 强制把 CharacterController 设成指定开关状态。
        /// 只有状态机自己能调，避免别处随手改。
        /// </summary>
        public void SetControllerEnabled(bool on)
        {
            if (Controller == null) return;
            if (Controller.enabled == on) return;

            Controller.enabled = on;
        }
    }
}
