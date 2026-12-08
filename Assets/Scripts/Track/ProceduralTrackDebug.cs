using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 轨道接缝调试可视化。挂在场景里任意物体上，选中它就能在 Scene 视图看到
    /// 样条采样点和 chunk 边界，用来检查接缝是否连续。
    ///
    /// 只在 Unity 编辑器的 Gizmos 里绘制，不进游戏画面，也不参与任何模拟。
    /// </summary>
    public class ProceduralTrackDebug : MonoBehaviour
    {
        [SerializeField] TrackStream stream;

        [Header("显示")]
        [SerializeField] bool showSamples = true;
        [SerializeField] bool showChunkBoundaries = true;

        [Tooltip("采样点间距（米）。调大一点避免画满整屏")]
        [SerializeField] float sampleSpacing = 2f;
        [SerializeField] float sampleRadius = 0.08f;

        [Header("颜色")]
        [SerializeField] Color sampleColor = new Color(0.2f, 0.9f, 1f, 1f);
        [SerializeField] Color boundaryColor = new Color(1f, 0.85f, 0.2f, 1f);

        void OnDrawGizmos()
        {
            if (stream == null) stream = FindFirstObjectByType<TrackStream>();
            if (stream == null) return;

            var chunks = stream.Chunks;
            if (chunks == null || chunks.Count == 0) return;

            if (showSamples)
            {
                Gizmos.color = sampleColor;

                foreach (var chunk in chunks)
                {
                    if (chunk == null) continue;

                    float step = Mathf.Max(0.2f, sampleSpacing);
                    for (float d = 0f; d <= chunk.Length; d += step)
                    {
                        chunk.SampleWorld(d, out var pos, out _);
                        Gizmos.DrawSphere(pos, sampleRadius);
                    }
                }
            }

            if (showChunkBoundaries)
            {
                Gizmos.color = boundaryColor;

                foreach (var chunk in chunks)
                {
                    if (chunk == null) continue;

                    chunk.SampleWorld(0f, out var start, out _);
                    chunk.SampleWorld(chunk.Length, out var end, out _);

                    // 竖线标出每段的起止，接缝处会看到两根线重合
                    Gizmos.DrawLine(start - Vector3.up * 1.5f, start + Vector3.up * 1.5f);
                    Gizmos.DrawLine(end - Vector3.up * 1.5f, end + Vector3.up * 1.5f);
                }
            }
        }
    }
}
