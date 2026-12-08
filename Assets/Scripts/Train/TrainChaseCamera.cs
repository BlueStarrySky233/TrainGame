using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 追随机车的观察相机。C 切换视角预设。
    /// 用指数平滑而不是 Lerp(a, b, t)，这样不同帧率下手感一致。
    /// </summary>
    public class TrainChaseCamera : MonoBehaviour
    {
        [SerializeField] TrainDriver train;

        [Header("视角预设")]
        [SerializeField] Vector3[] offsets =
        {
            new Vector3(-13f, 7f, -16f),   // 左后侧
            new Vector3(0f, 3.2f, 16f),    // 正前方回看
            new Vector3(0f, 34f, -10f)     // 高空俯瞰
        };
        [SerializeField] float[] lookAhead = { 16f, 0f, 12f };
        [SerializeField] KeyCode cycleKey = KeyCode.C;

        [Header("跟随")]
        [SerializeField] float positionSharpness = 5f;
        [SerializeField] float rotationSharpness = 6f;

        int preset;

        public void SetTarget(TrainDriver driver) => train = driver;

        void LateUpdate()
        {
            if (train == null) train = FindFirstObjectByType<TrainDriver>();
            if (train == null) return;

            var loco = train.Locomotive;
            if (loco == null) return;

            if (Input.GetKeyDown(cycleKey))
                preset = (preset + 1) % Mathf.Max(1, offsets.Length);

            Vector3 offset = offsets.Length > 0 ? offsets[Mathf.Clamp(preset, 0, offsets.Length - 1)] : offsets[0];
            float ahead = lookAhead.Length > 0 ? lookAhead[Mathf.Clamp(preset, 0, lookAhead.Length - 1)] : 16f;

            float dt = Time.deltaTime;
            float kPos = 1f - Mathf.Exp(-positionSharpness * dt);
            float kRot = 1f - Mathf.Exp(-rotationSharpness * dt);

            Vector3 desiredPos = loco.position + loco.rotation * offset;
            transform.position = Vector3.Lerp(transform.position, desiredPos, kPos);

            Vector3 lookTarget = loco.position + loco.forward * ahead + Vector3.up * 2.2f;
            Vector3 dir = lookTarget - transform.position;
            if (dir.sqrMagnitude > 1e-4f)
            {
                Quaternion desiredRot = Quaternion.LookRotation(dir, Vector3.up);
                transform.rotation = Quaternion.Slerp(transform.rotation, desiredRot, kRot);
            }
        }
    }
}
