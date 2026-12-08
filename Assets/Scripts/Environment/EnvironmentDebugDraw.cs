using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 环境系统的调试可视化。挂在场景任意物体上、选中它就能在 Scene 视图看到：
    /// 轨道走廊边界、地面条带外缘、chunk 中心线。
    /// 只在 Gizmos 里画，不进游戏画面，也不参与任何逻辑。
    /// </summary>
    public class EnvironmentDebugDraw : MonoBehaviour
    {
        [SerializeField] TrackStream stream;
        [SerializeField] EnvironmentSettings settings;

        [Header("分层显示")]
        [SerializeField] bool showCorridor = true;
        [SerializeField] bool showStripEdges = true;
        [SerializeField] bool showChunkAxis = false;

        [Tooltip("画出运行时生成的水体包围盒。湖泊轮廓现在由 WaterSystem 自己绘制")]
        [SerializeField] bool showWater = false;

        [Tooltip("绘制采样的弧长间距，调大避免画满整屏")]
        [SerializeField] float sampleStep = 6f;

        [Header("颜色")]
        [SerializeField] Color corridorColor = new Color(1f, 0.62f, 0.2f, 1f);
        [SerializeField] Color stripColor = new Color(0.2f, 0.9f, 0.5f, 1f);
        [SerializeField] Color chunkColor = new Color(0.4f, 0.7f, 1f, 1f);
        [SerializeField] Color waterColor = new Color(0.3f, 0.75f, 1f, 1f);

        void OnDrawGizmos()
        {
            if (stream == null) stream = FindFirstObjectByType<TrackStream>();
            if (stream == null) return;

            var chunks = stream.Chunks;
            if (chunks == null || chunks.Count == 0) return;

            float half = settings != null ? settings.corridorHalfWidth : 12f;
            float strip = settings != null ? settings.stripHalfWidth : 24f;
            float drop = settings != null ? settings.outerDrop : 1.2f;

            float step = Mathf.Max(1f, sampleStep);

            for (int ci = 0; ci < chunks.Count; ci++)
            {
                var chunk = chunks[ci];
                if (chunk == null) continue;

                float len = chunk.Length;
                if (len < 0.5f) continue;

                int steps = Mathf.Clamp(Mathf.CeilToInt(len / step), 2, 200);

                for (int i = 0; i < steps; i++)
                {
                    float d0 = len * i / steps;
                    float d1 = len * (i + 1) / steps;

                    chunk.SampleWorld(d0, out var p0, out var f0);
                    chunk.SampleWorld(d1, out var p1, out var f1);

                    if (f0.sqrMagnitude < 1e-8f || f1.sqrMagnitude < 1e-8f) continue;

                    Vector3 r0 = Vector3.Cross(Vector3.up, f0.normalized).normalized;
                    Vector3 r1 = Vector3.Cross(Vector3.up, f1.normalized).normalized;

                    if (showCorridor)
                    {
                        Gizmos.color = corridorColor;
                        Gizmos.DrawLine(p0 - r0 * half, p1 - r1 * half);
                        Gizmos.DrawLine(p0 + r0 * half, p1 + r1 * half);
                    }

                    if (showStripEdges)
                    {
                        Gizmos.color = stripColor;

                        Vector3 a0 = p0 - r0 * strip; a0.y -= drop;
                        Vector3 a1 = p1 - r1 * strip; a1.y -= drop;
                        Vector3 b0 = p0 + r0 * strip; b0.y -= drop;
                        Vector3 b1 = p1 + r1 * strip; b1.y -= drop;

                        Gizmos.DrawLine(a0, a1);
                        Gizmos.DrawLine(b0, b1);
                    }
                }

                if (showChunkAxis)
                {
                    Gizmos.color = chunkColor;
                    chunk.SampleWorld(0f, out var s, out _);
                    chunk.SampleWorld(chunk.Length, out var e, out _);
                    Gizmos.DrawLine(s, e);
                }
            }
        }
    }
}
