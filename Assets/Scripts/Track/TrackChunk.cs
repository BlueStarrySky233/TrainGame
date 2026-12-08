using UnityEngine;
using Unity.Mathematics;
using UnityEngine.Splines;

namespace BrokenTracks
{
    /// <summary>
    /// 一段曲率受控的轨道。把 spline 预先采样成「弧长 → 位置」查找表，
    /// 外部只要给沿轨距离就能取点，不必关心 spline 的 t 参数。
    /// 曲线本身存局部坐标，父物体放在世界起点，这样无限生成时世界坐标不会精度流失。
    /// </summary>
    public class TrackChunk : MonoBehaviour
    {
        const float SamplesPerMeter = 4f;
        const int MinSamples = 8;

        SplineContainer container;
        Spline spline;

        float[] sampleDist;     // 每个采样点的累计弧长
        Vector3[] samplePos;    // 局部坐标
        float length;
        Vector3 endForward = Vector3.forward;

        /// <summary>实测弧长（不是请求长度，转弯会略长）。</summary>
        public float Length => length;

        /// <summary>
        /// 这一段不铺主线轨道段。车站自带轨道，站内的线路由站台模型负责。
        /// </summary>
        public bool SkipTrackVisual { get; set; }
        public double StartDistance { get; set; }
        public double EndDistance => StartDistance + length;
        public Vector3 EndWorld => transform.position + samplePos[samplePos.Length - 1];
        public Vector3 EndForward => endForward;

        /// <summary>
        /// 生成一段轨道。曲线在局部空间，父物体被放到 startWorld。
        /// turnDeg 是整段总共转过的角度，rise 是垂直起伏。
        /// </summary>
        public void Build(Vector3 startWorld, Vector3 startForward, float segLength, float turnDeg, float rise)
        {
            transform.position = startWorld;
            transform.rotation = Quaternion.identity;

            if (container == null)
                container = gameObject.GetComponent<SplineContainer>() ??
                            gameObject.AddComponent<SplineContainer>();

            // SplineContainer 默认自带一根空 Spline（m_Splines = { new Spline() }），复用并清空即可。
            // 容器的 Spline setter 在内部数组为空时不生效，所以不能靠赋值来兜底创建。
            spline = container.Spline;
            if (spline == null)
            {
                Debug.LogError("[TrackChunk] SplineContainer 上没有可用的 Spline，无法生成轨道");
                return;
            }
            spline.Clear();

            Vector3 dir0 = startForward.normalized;
            Vector3 dir1 = Quaternion.Euler(0f, turnDeg, 0f) * dir0;

            // 用平均方向定终点，两端切线各自指向本段起止朝向，接缝处 C1 连续
            Vector3 mid = (dir0 + dir1).normalized;
            Vector3 endLocal = mid * segLength + Vector3.up * rise;

            float h = segLength / 3f;
            var k0 = new BezierKnot(
                float3.zero,
                float3.zero,
                (float3)(dir0 * h));
            var k1 = new BezierKnot(
                (float3)endLocal,
                (float3)(-dir1 * h),
                float3.zero);

            spline.Add(k0);
            spline.Add(k1);

            BuildLookup(segLength);
        }

        /// <summary>
        /// 用一条直线连接两个世界点。用于车站：进出站由站台自己的控制点给出，
        /// 中间不铺轨道段，所以只要求直着把两端连起来。
        /// </summary>
        public void BuildStraightBetween(Vector3 startWorld, Vector3 startForward, Vector3 endWorld)
        {
            transform.position = startWorld;
            transform.rotation = Quaternion.identity;

            if (container == null)
                container = gameObject.GetComponent<SplineContainer>() ??
                            gameObject.AddComponent<SplineContainer>();

            spline = container.Spline;
            if (spline == null)
            {
                Debug.LogError("[TrackChunk] SplineContainer 上没有可用的 Spline，无法生成轨道");
                return;
            }
            spline.Clear();

            Vector3 localEnd = endWorld - startWorld;
            float dist = localEnd.magnitude;
            if (dist < 0.01f)
            {
                Debug.LogWarning("[TrackChunk] 车站两个控制点重合，跳过该段");
                return;
            }

            Vector3 dir0 = startForward.normalized;
            if (dir0.sqrMagnitude < 1e-6f) dir0 = localEnd.normalized;
            Vector3 dir1 = localEnd.normalized;

            float h = dist / 3f;

            var k0 = new BezierKnot(float3.zero, float3.zero, (float3)(dir0 * h));
            var k1 = new BezierKnot((float3)localEnd, (float3)(-dir1 * h), float3.zero);

            spline.Add(k0);
            spline.Add(k1);

            BuildLookup(dist);
        }

        void BuildLookup(float segLength)
        {
            int n = Mathf.Max(MinSamples, Mathf.CeilToInt(segLength * SamplesPerMeter));
            sampleDist = new float[n];
            samplePos = new Vector3[n];

            Vector3 prev = spline.EvaluatePosition(0f);
            samplePos[0] = prev;
            sampleDist[0] = 0f;

            float acc = 0f;
            for (int i = 1; i < n; i++)
            {
                float t = i / (float)(n - 1);
                Vector3 p = spline.EvaluatePosition(t);
                acc += Vector3.Distance(prev, p);
                samplePos[i] = p;
                sampleDist[i] = acc;
                prev = p;
            }

            length = Mathf.Max(acc, 0.01f);
            Vector3 tail = samplePos[n - 1] - samplePos[n - 2];
            if (tail.sqrMagnitude > 1e-8f)
                endForward = tail.normalized;
        }

        /// <summary>按局部弧长取点。d 会被夹到 [0, Length]。</summary>
        public void SampleLocal(float d, out Vector3 localPos, out Vector3 forward)
        {
            d = Mathf.Clamp(d, 0f, length);

            int lo = 0, hi = sampleDist.Length - 1;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) >> 1;
                if (sampleDist[mid] <= d) lo = mid;
                else hi = mid;
            }

            float span = sampleDist[hi] - sampleDist[lo];
            float f = span > 1e-6f ? (d - sampleDist[lo]) / span : 0f;

            localPos = Vector3.Lerp(samplePos[lo], samplePos[hi], f);

            Vector3 dir = samplePos[hi] - samplePos[lo];
            forward = dir.sqrMagnitude > 1e-8f ? dir.normalized : endForward;
        }

        /// <summary>按局部弧长取世界点。</summary>
        public void SampleWorld(float d, out Vector3 worldPos, out Vector3 forward)
        {
            SampleLocal(d, out var p, out forward);
            worldPos = transform.position + p;
        }

        void OnDestroy()
        {
            // SplineContainer 由本物体持有，随物体一起销毁；这里只断开引用防止下次复用误用
            spline = null;
            container = null;
        }
    }
}
