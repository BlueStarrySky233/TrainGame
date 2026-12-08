using System.Collections.Generic;
using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 把一段轨道的地形采样成连续网格。纯视觉层：
    /// 只读 TrackChunk.SampleWorld（弧长 → 位置与切线），不写任何模拟状态。
    ///
    /// 三件事必须成立：
    /// 1. 顶点用「相对 chunk 的局部坐标」。SampleWorld 给的是世界坐标，
    ///    直接用会叠加一次 chunk 位置，导致每段错开、接缝露缝。
    /// 2. 落在禁铺区（车站）的采样点要标 blocked，跳过它们之间的面，
    ///    否则站台上会横着长出一条轨道。
    /// 3. 钢轨是工字形截面，不是矩形。
    /// </summary>
    public static class ProceduralTrackBuilder
    {
        struct Frame
        {
            public Vector3 pos;
            public Vector3 fwd;
            public Vector3 right;
            public float distance;       // 主线弧长，用于 UV
            public float localDistance;  // 本条轨道自身的累积长度，用于枕木间距
            public bool blocked;
        }

        public const int SubRail = 0;
        public const int SubBallast = 1;
        public const int SubSleeper = 2;
        public const int SubCount = 3;

        public static void Build(TrackChunk chunk, TrackProfile profile, float verticalOffset,
                                 Mesh mesh, System.Func<Vector3, bool> isBlocked, float lateralOffset,
                                 Vector2 fenceSkipRange, System.Func<Vector3, bool> fenceBlockedWorld)
        {
            if (chunk == null || profile == null || mesh == null) return;

            var frames = SampleFrames(chunk, profile, verticalOffset, isBlocked);

            if (frames.Count < 2)
            {
                mesh.Clear();
                return;
            }

            var mb = new MeshBuilder();

            var railSection = RailSection(profile);
            float halfGauge = profile.gauge * 0.5f;

            // 两条钢轨以本车道中心为基准左右分开；lateralOffset 决定这是第几条轨道
            BuildExtrudedPolygon(mb, frames, lateralOffset - halfGauge, railSection, profile, SubRail);
            BuildExtrudedPolygon(mb, frames, lateralOffset + halfGauge, railSection, profile, SubRail);

            BuildBallast(mb, frames, profile, lateralOffset);
            BuildSleepers(mb, frames, profile, lateralOffset);

            // 护栏和路基同样跟随每条车道，保证第二条轨道与主线外观完全一致。
            // 栅栏额外接受车站禁区，站内不画
            BuildFence(mb, frames, profile, lateralOffset, fenceSkipRange, fenceBlockedWorld);
            BuildGround(mb, frames, profile, lateralOffset);

            // 顶点从世界坐标转成相对 chunk 的局部坐标
            mb.Apply(mesh, chunk.transform.position);

            // 只有显式指定了非白顶点色才写入，避免白白多一份顶点流
            if (profile.vertexColor != Color.white)
            {
                int vc = mesh.vertexCount;
                var cols = new Color[vc];
                for (int i = 0; i < vc; i++) cols[i] = profile.vertexColor;
                mesh.SetColors(cols);
            }
        }

        // ────────────────────────────────────────────────────────
        // 截面
        // ────────────────────────────────────────────────────────

        /// <summary>
        /// 工字形钢轨截面（12 点，闭合）。坐标以轨面 y=0 为基准，向下为负。
        /// 尺寸取自 track_segment.prefab 实测：总高 0.176，轨底宽 0.180。
        /// </summary>
        static Vector2[] RailSection(TrackProfile p)
        {
            float hwFoot = p.railFootWidth * 0.5f;
            float hwWeb = p.railWebWidth * 0.5f;
            float hwHead = p.railHeadWidth * 0.5f;

            float yBottom = -p.railHeight;
            float yFootTop = yBottom + p.railFootDepth;
            float yHeadBottom = -p.railHeadDepth;
            float yTop = 0f;

            return new Vector2[]
            {
                new Vector2(-hwFoot, yBottom),
                new Vector2( hwFoot, yBottom),
                new Vector2( hwFoot, yFootTop),
                new Vector2( hwWeb,  yFootTop),
                new Vector2( hwWeb,  yHeadBottom),
                new Vector2( hwHead, yHeadBottom),
                new Vector2( hwHead, yTop),
                new Vector2(-hwHead, yTop),
                new Vector2(-hwHead, yHeadBottom),
                new Vector2(-hwWeb,  yHeadBottom),
                new Vector2(-hwWeb,  yFootTop),
                new Vector2(-hwFoot, yFootTop),
            };
        }

        static Vector2[] RectSection(float width, float height, float yCenter)
        {
            float hw = width * 0.5f;
            float yb = yCenter - height * 0.5f;
            float yt = yCenter + height * 0.5f;

            return new Vector2[]
            {
                new Vector2(-hw, yb),
                new Vector2( hw, yb),
                new Vector2( hw, yt),
                new Vector2(-hw, yt),
            };
        }

        // ────────────────────────────────────────────────────────
        // 采样
        // ────────────────────────────────────────────────────────

        static List<Frame> SampleFrames(TrackChunk chunk, TrackProfile p, float yOffset,
                                        System.Func<Vector3, bool> isBlocked)
        {
            var frames = new List<Frame>();
            float len = chunk.Length;
            if (len <= 0.01f) return frames;

            float d = 0f;
            int guard = 0;

            while (guard++ < 20000)
            {
                float cur = Mathf.Min(d, len);

                chunk.SampleWorld(cur, out var pos, out var fwd);

                Vector3 f = fwd.sqrMagnitude > 1e-8f ? fwd.normalized : Vector3.forward;
                Vector3 right = Vector3.Cross(Vector3.up, f);
                right = right.sqrMagnitude > 1e-8f ? right.normalized : Vector3.right;

                pos.y += yOffset;

                // 本轨道自身的累积长度（偏移后与主线弧长不同），枕木据此保持均匀
                float localAcc = frames.Count > 0
                    ? frames[frames.Count - 1].localDistance +
                      Vector3.Distance(frames[frames.Count - 1].pos, pos)
                    : 0f;

                frames.Add(new Frame
                {
                    pos = pos,
                    fwd = f,
                    right = right,
                    distance = cur,
                    localDistance = localAcc,
                    blocked = isBlocked != null && isBlocked(pos)
                });

                if (cur >= len - 1e-4f) break;

                // 用前方一小段的转角估计半径，急弯加密
                float probeEnd = Mathf.Min(cur + 2f, len);
                float step = p.sampleStep;

                if (probeEnd > cur + 1e-3f)
                {
                    chunk.SampleWorld(probeEnd, out _, out var fwd2);
                    float turn = Vector3.Angle(f, fwd2);
                    float radius = turn > 1e-3f
                        ? (probeEnd - cur) / (turn * Mathf.Deg2Rad)
                        : float.MaxValue;

                    if (radius < p.tightCurveRadius) step = p.tightCurveStep;
                    else if (radius > p.straightRadius) step = p.straightStep;
                }

                d = cur + Mathf.Max(0.05f, step);
            }

            return frames;
        }

        // ────────────────────────────────────────────────────────
        // 沿弧长挤出一个闭合截面
        // ────────────────────────────────────────────────────────

        static void BuildExtrudedPolygon(MeshBuilder mb, List<Frame> frames,
                                         float lateral, Vector2[] section,
                                         TrackProfile p, int sub)
        {
            int n = section.Length;
            if (n < 3) return;

            // 截面每个点的累积周长，用作 UV 的纵向坐标。
            // 不用 0..1：钢轨截面周长才半米，归一化会让贴图被压缩到几乎不可见。
            var vCoords = new float[n + 1];
            float perimeter = 0f;

            for (int i = 0; i < n; i++)
            {
                vCoords[i] = perimeter;
                perimeter += Vector2.Distance(section[i], section[(i + 1) % n]);
            }
            vCoords[n] = perimeter;

            for (int f = 0; f < frames.Count - 1; f++)
            {
                Frame a = frames[f];
                Frame b = frames[f + 1];

                // 站台范围内不铺
                if (a.blocked || b.blocked) continue;

                float ua = a.distance * p.uvPerMeter;
                float ub = b.distance * p.uvPerMeter;

                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;

                    Vector2 sa = section[i];
                    Vector2 sb = section[j];

                    Vector3 a0 = a.pos + a.right * (lateral + sa.x) + Vector3.up * sa.y;
                    Vector3 a1 = a.pos + a.right * (lateral + sb.x) + Vector3.up * sb.y;
                    Vector3 b0 = b.pos + b.right * (lateral + sa.x) + Vector3.up * sa.y;
                    Vector3 b1 = b.pos + b.right * (lateral + sb.x) + Vector3.up * sb.y;

                    // 外法线：截面按逆时针排列，边方向顺时针转 90° 就是外法线。
                    // 不能用「质心指向边中点」——工字钢是凹多边形，
                    // 轨头底面这类凹角处那个方向会指反，导致整片面被背面剔除（看着像缺面、发白）。
                    Vector2 e = sb - sa;
                    Vector2 out2 = new Vector2(e.y, -e.x);
                    Vector3 outward = a.right * out2.x + Vector3.up * out2.y;

                    float va = vCoords[i] * p.uvPerMeter;
                    float vb = vCoords[i + 1] * p.uvPerMeter;

                    mb.Quad(a0, a1, b1, b0, outward,
                            new Vector2(ua, va), new Vector2(ua, vb),
                            new Vector2(ub, vb), new Vector2(ub, va), sub);
                }
            }
        }

        // ────────────────────────────────────────────────────────
        // 道砟
        // ────────────────────────────────────────────────────────

        static void BuildBallast(MeshBuilder mb, List<Frame> frames, TrackProfile p, float lateralOffset)
        {
            float topY = p.ballastTopY;
            float bottomY = topY - p.ballastHeight;

            float tw = p.ballastTopHalfWidth;
            float bw = p.ballastBottomHalfWidth;

            var section = new Vector2[]
            {
                new Vector2(-bw, bottomY),
                new Vector2( bw, bottomY),
                new Vector2( tw, topY),
                new Vector2(-tw, topY),
            };

            BuildExtrudedPolygon(mb, frames, lateralOffset, section, p, SubBallast);
        }

        // ────────────────────────────────────────────────────────
        // 枕木
        // ────────────────────────────────────────────────────────

        static void BuildSleepers(MeshBuilder mb, List<Frame> frames, TrackProfile p, float lateralOffset)
        {
            if (p.sleeperSpacing <= 0.01f) return;

            Vector3 half = p.sleeperSize * 0.5f;
            float next = 0f;

            for (int i = 0; i < frames.Count - 1; i++)
            {
                Frame a = frames[i];
                Frame b = frames[i + 1];

                // 用本轨道的实际长度而不是主线弧长，偏移轨道上的枕木间距才均匀
                if (b.localDistance <= a.localDistance) continue;

                while (next <= b.localDistance)
                {
                    float t = Mathf.Clamp01((next - a.localDistance) / (b.localDistance - a.localDistance));

                    Vector3 fwd = Vector3.Slerp(a.fwd, b.fwd, t).normalized;
                    Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                    Vector3 pos = Vector3.Lerp(a.pos, b.pos, t) + right * lateralOffset;

                    if (!(a.blocked || b.blocked))
                    {
                        Vector3 center = pos - Vector3.up * (p.railHeight + half.y - p.sleeperSink);

                        AddBox(mb, center,
                               right * half.x,
                               Vector3.up * half.y,
                               fwd * half.z,
                               SubSleeper, p.uvPerMeter);
                    }

                    next += p.sleeperSpacing;
                }
            }
        }

        static void AddBox(MeshBuilder mb, Vector3 c, Vector3 ex, Vector3 ey, Vector3 ez,
                           int sub, float uvPerMeter)
        {
            Vector3 p000 = c - ex - ey - ez;
            Vector3 p100 = c + ex - ey - ez;
            Vector3 p110 = c + ex + ey - ez;
            Vector3 p010 = c - ex + ey - ez;

            Vector3 p001 = c - ex - ey + ez;
            Vector3 p101 = c + ex - ey + ez;
            Vector3 p111 = c + ex + ey + ez;
            Vector3 p011 = c - ex + ey + ez;

            // 每个面按自己的实际尺寸展开 UV，避免一根 2.5m 长的枕木只贴一张图
            float ux = ex.magnitude * 2f * uvPerMeter;
            float uy = ey.magnitude * 2f * uvPerMeter;
            float uz = ez.magnitude * 2f * uvPerMeter;

            void Face(Vector3 v0, Vector3 v1, Vector3 v2, Vector3 v3,
                      Vector3 outward, float w, float h)
            {
                mb.Quad(v0, v1, v2, v3, outward,
                        new Vector2(0f, 0f), new Vector2(0f, h),
                        new Vector2(w, h), new Vector2(w, 0f), sub);
            }

            Face(p000, p010, p110, p100, -ez, ux, uy);   // 前
            Face(p001, p101, p111, p011, ez, ux, uy);    // 后
            Face(p000, p001, p011, p010, -ex, uz, uy);   // 左
            Face(p100, p110, p111, p101, ex, uz, uy);    // 右
            Face(p000, p100, p101, p001, -ey, ux, uz);   // 下
            Face(p010, p011, p111, p110, ey, ux, uz);    // 上
        }

        // ────────────────────────────────────────────────────────
        // 护栏
        // ────────────────────────────────────────────────────────

        static void BuildFence(MeshBuilder mb, List<Frame> frames, TrackProfile p,
                               float lateralOffset, Vector2 skipRange,
                               System.Func<Vector3, bool> blockedWorld)
        {
            if (!p.includeFence) return;

            // 护栏朝轨道外侧。默认对齐到近处地面的平坦区外沿，
            // 这样地面宽度变化时护栏会自动跟着走，不会留在场地中间
            float fenceLateral;

            if (p.fenceAlignToGround)
            {
                float groundCenter = p.enableSecondTrack ? p.trackSpacing * 0.5f : 0f;
                float edge = Mathf.Abs(p.fenceGroundHalfWidth) + Mathf.Abs(p.fenceEdgeMargin);

                // 主车道在左、偏移车道在右
                float s = lateralOffset <= 0f ? -1f : 1f;

                fenceLateral = groundCenter + s * edge;
            }
            else
            {
                float side = lateralOffset == 0f
                    ? Mathf.Sign(p.fenceOffset)
                    : Mathf.Sign(lateralOffset);

                fenceLateral = lateralOffset + side * Mathf.Abs(p.fenceOffset);
            }

            // 先在车站禁区两端插入精确边界帧，栅栏才能正好停在控制点的弧长处，
            // 否则会停在最近的采样点，误差最多一个采样步长。
            var workFrames = InsertRangeBoundaries(frames, skipRange);

            foreach (var run in SplitFenceRuns(workFrames, fenceLateral, skipRange, blockedWorld))
            {
                if (run.Count < 2) continue;

                BuildExtrudedPolygon(mb, run, fenceLateral,
                                     RectSection(p.fenceTopSize.x, p.fenceTopSize.y, p.fenceTopY),
                                     p, SubRail);

                BuildExtrudedPolygon(mb, run, fenceLateral,
                                     RectSection(p.fenceMidSize.x, p.fenceMidSize.y, p.fenceMidY),
                                     p, SubRail);

                BuildFencePosts(mb, run, p, fenceLateral);

                // 端柱：让断口看起来是收口，而不是被截断
                AddFencePost(mb, run[0], p, fenceLateral);
                AddFencePost(mb, run[run.Count - 1], p, fenceLateral);
            }
        }

        /// <summary>在 skipRange 的两个端点处插入精确帧。</summary>
        static List<Frame> InsertRangeBoundaries(List<Frame> frames, Vector2 range)
        {
            if (range.y <= range.x) return frames;

            var result = new List<Frame>(frames.Count + 2);
            bool insertedStart = false;
            bool insertedEnd = false;

            for (int i = 0; i < frames.Count; i++)
            {
                if (!insertedStart && frames[i].distance > range.x)
                {
                    if (i > 0) result.Add(LerpFrame(frames[i - 1], frames[i], range.x));
                    insertedStart = true;
                }

                if (!insertedEnd && frames[i].distance > range.y)
                {
                    if (i > 0) result.Add(LerpFrame(frames[i - 1], frames[i], range.y));
                    insertedEnd = true;
                }

                result.Add(frames[i]);
            }

            return result;
        }

        static Frame LerpFrame(Frame a, Frame b, float s)
        {
            float t = Mathf.Clamp01(Mathf.InverseLerp(a.distance, b.distance, s));

            return new Frame
            {
                pos = Vector3.Lerp(a.pos, b.pos, t),
                fwd = Vector3.Slerp(a.fwd, b.fwd, t).normalized,
                right = Vector3.Slerp(a.right, b.right, t).normalized,
                distance = s,
                localDistance = Mathf.Lerp(a.localDistance, b.localDistance, t),
                blocked = a.blocked || b.blocked
            };
        }

        /// <summary>按车站禁区把栅栏切成若干连续可画区间。</summary>
        static List<List<Frame>> SplitFenceRuns(List<Frame> frames, float fenceLateral,
                                                Vector2 skipRange,
                                                System.Func<Vector3, bool> blockedWorld)
        {
            bool hasRange = skipRange.y > skipRange.x;

            var runs = new List<List<Frame>>();
            List<Frame> cur = null;

            for (int i = 0; i < frames.Count; i++)
            {
                Frame f = frames[i];
                bool skip = f.blocked;

                if (!skip && hasRange && f.distance >= skipRange.x && f.distance <= skipRange.y)
                    skip = true;

                // 预放置的场景车站：用它自己的世界空间轴线判定
                if (!skip && blockedWorld != null)
                    skip = blockedWorld(f.pos + f.right * fenceLateral);

                if (skip)
                {
                    if (cur != null)
                    {
                        if (cur.Count >= 2) runs.Add(cur);
                        cur = null;
                    }
                    continue;
                }

                if (cur == null) cur = new List<Frame>();
                cur.Add(f);
            }

            if (cur != null && cur.Count >= 2) runs.Add(cur);
            return runs;
        }

        static void BuildFencePosts(MeshBuilder mb, List<Frame> run, TrackProfile p, float fenceLateral)
        {
            if (p.fencePostSpacing <= 0.01f) return;

            float startD = run[0].localDistance;
            float endD = run[run.Count - 1].localDistance;
            if (endD <= startD) return;

            Vector3 half = p.fencePostSize * 0.5f;

            for (float d = startD; d < endD; d += p.fencePostSpacing)
            {
                for (int i = 0; i < run.Count - 1; i++)
                {
                    Frame a = run[i];
                    Frame b = run[i + 1];

                    if (d < a.localDistance || d > b.localDistance) continue;
                    if (b.localDistance <= a.localDistance) break;

                    float t = Mathf.InverseLerp(a.localDistance, b.localDistance, d);
                    Vector3 fwd = Vector3.Slerp(a.fwd, b.fwd, t).normalized;
                    Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                    Vector3 pos = Vector3.Lerp(a.pos, b.pos, t) + right * fenceLateral;

                    AddBox(mb, pos + Vector3.up * p.fencePostCenterY,
                           right * half.x, Vector3.up * half.y, fwd * half.z,
                           SubRail, p.uvPerMeter);
                    break;
                }
            }
        }

        static void AddFencePost(MeshBuilder mb, Frame f, TrackProfile p, float fenceLateral)
        {
            Vector3 half = p.fencePostSize * 0.5f;
            Vector3 right = f.right;
            Vector3 pos = f.pos + right * fenceLateral + Vector3.up * p.fencePostCenterY;

            AddBox(mb, pos, right * half.x, Vector3.up * half.y, f.fwd * half.z,
                   SubRail, p.uvPerMeter);
        }

        // ────────────────────────────────────────────────────────
        // 路基
        // ────────────────────────────────────────────────────────

        static void BuildGround(MeshBuilder mb, List<Frame> frames, TrackProfile p, float lateralOffset)
        {
            if (!p.includeGround) return;

            BuildExtrudedPolygon(mb, frames, lateralOffset,
                                 RectSection(p.groundWidth, p.groundHeight, p.groundCenterY),
                                 p, SubBallast);
        }

        // ────────────────────────────────────────────────────────
        // 构建器
        // ────────────────────────────────────────────────────────

        class MeshBuilder
        {
            readonly List<Vector3> verts = new List<Vector3>();
            readonly List<Vector3> norms = new List<Vector3>();
            readonly List<Vector2> uvs = new List<Vector2>();
            readonly List<int>[] tris =
            {
                new List<int>(),
                new List<int>(),
                new List<int>()
            };

            public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outward,
                             Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud, int sub)
            {
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.sqrMagnitude < 1e-12f)
                {
                    n = Vector3.Cross(d - a, c - a);
                    if (n.sqrMagnitude < 1e-12f) return;
                }

                if (Vector3.Dot(n, outward) < 0f)
                {
                    Vector3 tb = b; b = d; d = tb;
                    Vector2 ub2 = ub; ub = ud; ud = ub2;
                    n = Vector3.Cross(b - a, c - a);
                }

                n.Normalize();

                int i0 = verts.Count;
                verts.Add(a); verts.Add(b); verts.Add(c); verts.Add(d);
                norms.Add(n); norms.Add(n); norms.Add(n); norms.Add(n);
                uvs.Add(ua); uvs.Add(ub); uvs.Add(uc); uvs.Add(ud);

                var t = tris[sub];
                t.Add(i0); t.Add(i0 + 1); t.Add(i0 + 2);
                t.Add(i0); t.Add(i0 + 2); t.Add(i0 + 3);
            }

            /// <summary>origin 是 chunk 的世界位置，顶点要转成相对它的局部坐标。</summary>
            public void Apply(Mesh mesh, Vector3 origin)
            {
                for (int i = 0; i < verts.Count; i++)
                    verts[i] -= origin;

                mesh.Clear();
                mesh.SetVertices(verts);
                mesh.SetNormals(norms);
                mesh.SetUVs(0, uvs);
                mesh.subMeshCount = SubCount;

                for (int i = 0; i < SubCount; i++)
                    mesh.SetTriangles(tris[i], i);

                mesh.RecalculateBounds();

                // 法线贴图必须靠切线空间。不调这个，Mesh.tangents 是空的，
                // URP Lit 的法线贴图会失效，表面变平变亮，和原模型对不上。
                mesh.RecalculateTangents();
            }
        }
    }
}
