using Unity.Netcode;
using UnityEngine;

namespace BrokenTracks.Net
{
    /// <summary>
    /// 一个玩家在某一帧的姿态。
    ///
    /// 姿态是**车厢局部**的：carId + 局部位置 + 局部偏航。
    /// 远程头像每帧用「本地那节车厢的 transform」把它换算成世界坐标，
    /// 所以不管网络延迟多大，他都稳稳坐在车里，不会被甩出去。
    ///
    /// 连续量（移动方向、速度、俯仰）量化成字节，随姿态一起走不可靠通道。
    /// 离散状态（坐/站、着地）放在 flags 里一起发——
    /// 这一条消息是幂等的「当前状态是什么」，
    /// 丢一帧只是晚一点更新，不会像触发器那样永久卡在错误姿势。
    /// </summary>
    public struct PlayerCarrierState : INetworkSerializable
    {
        public const byte FlagRiding = 1 << 0;
        public const byte FlagSeated = 1 << 1;
        public const byte FlagGrounded = 1 << 2;

        /// <summary>所在车厢索引。-1 表示不在车厢里（站在地上）。</summary>
        public int carId;

        /// <summary>车厢局部位置。</summary>
        public Vector3 localPos;

        /// <summary>车厢局部偏航（度）。</summary>
        public float localYaw;

        /// <summary>不在车厢时用的世界坐标。</summary>
        public Vector3 worldPos;

        public byte flags;

        /// <summary>移动方向，-127..127 对应 -1..1。</summary>
        public sbyte moveX;
        public sbyte moveZ;

        /// <summary>移动速度参数，0..255 对应 0..2（走/跑）。</summary>
        public byte speed;

        /// <summary>视角俯仰，-127..127 对应 -90..90 度。</summary>
        public sbyte lookPitch;

        /// <summary>
        /// 垂直速度，-127..127 对应 -12.7..12.7 m/s。
        ///
        /// 动画状态机靠它退出跳跃/下落状态。远端如果恒定给 0，
        /// 跳一次之后状态机就再也回不到站立，会一直卡在跳跃姿势。
        /// </summary>
        public sbyte velocityY;

        public bool IsRiding => (flags & FlagRiding) != 0;
        public bool IsSeated => (flags & FlagSeated) != 0;
        public bool IsGrounded => (flags & FlagGrounded) != 0;

        public float MoveX => moveX / 127f;
        public float MoveZ => moveZ / 127f;
        public float SpeedParam => speed / 127.5f;
        public float LookPitch => lookPitch / 127f * 90f;
        public float VelocityY => velocityY / 127f * 12.7f;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref carId);
            serializer.SerializeValue(ref localPos);
            serializer.SerializeValue(ref localYaw);
            serializer.SerializeValue(ref worldPos);
            serializer.SerializeValue(ref flags);
            serializer.SerializeValue(ref moveX);
            serializer.SerializeValue(ref moveZ);
            serializer.SerializeValue(ref speed);
            serializer.SerializeValue(ref lookPitch);
            serializer.SerializeValue(ref velocityY);
        }

        // ── 量化辅助 ──

        public static sbyte QuantizeUnit(float v) =>
            (sbyte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp(v, -1f, 1f) * 127f), -127, 127);

        public static byte QuantizeSpeed(float v) =>
            (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp(v, 0f, 2f) * 127.5f), 0, 255);

        public static sbyte QuantizePitch(float degrees) =>
            (sbyte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp(degrees, -90f, 90f) / 90f * 127f), -127, 127);

        /// <summary>垂直速度量化。范围 -12.7..12.7 m/s 覆盖跳跃和大多数下坠。</summary>
        public static sbyte QuantizeVelocityY(float v) =>
            (sbyte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp(v, -12.7f, 12.7f) / 12.7f * 127f), -127, 127);
    }

    /// <summary>玩家姿态 + 一次性事件（跳跃、交互）。</summary>
    public struct PlayerNetMessage : INetworkSerializable
    {
        public PlayerCarrierState state;

        /// <summary>单调递增。远程机器只在计数器变大时播放对应事件一次。</summary>
        public int eventCounter;

        /// <summary>事件类型，0 表示没有新事件。</summary>
        public byte eventKind;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            state.NetworkSerialize(serializer);
            serializer.SerializeValue(ref eventCounter);
            serializer.SerializeValue(ref eventKind);
        }
    }
}
