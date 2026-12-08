using System.Collections.Generic;
using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 给近处地面、轨道（道砟+钢轨）和护栏加碰撞。
    ///
    /// 用跟随弧长的分段 BoxCollider，而不是 MeshCollider：
    /// 1. MeshCollider 每 chunk 要烘焙上万顶点，生成时明显卡顿；
    /// 2. 粒子的 Collision 在 Quality = Low 时对 Box 最友好，对 Mesh 会退化。
    ///
    /// 碰撞体挂在 chunk 下，随 chunk 回收一起销毁，不需要额外释放。
    /// </summary>
    public class TrackColliderBuilder : MonoBehaviour
    {
        [SerializeField] TrackStream stream;

        [Tooltip("可选。指定后分支也会生成碰撞体，否则玩家走到分支上会掉下去")]
        [SerializeField] BranchManager branchManager;

        [Tooltip("需要与 TrackEnvironment 用同一个，地面碰撞才会和显示的地面重合")]
        [SerializeField] EnvironmentSettings environmentSettings;

        [Tooltip("用来自动把地面碰撞居中到两条轨道之间")]
        [SerializeField] TrackProfile trackProfile;

        [Header("开关")]
        public bool enableGroundCollider = true;
        public bool enableTrackCollider = true;

        [Tooltip("护栏碰撞。注意：雨雪粒子开了 Collision 时，碰撞体越多越慢，" +
                 "护栏贴脸挡雨不一定值得")]
        public bool enableFenceCollider = false;

        [Header("精度")]
        [Tooltip("每段碰撞箱覆盖的弧长（米）。越小越贴合弯道，碰撞体数量成比例增加")]
        [SerializeField] float segmentLength = 20f;

        [Tooltip("地面碰撞箱的厚度。厚一点防止高速穿过")]
        [SerializeField] float groundThickness = 3f;

        [Tooltip("轨道碰撞箱的厚度，从轨面往下")]
        [SerializeField] float trackThickness = 0.8f;

        [Tooltip("护栏碰撞箱的顶部高度（相对轨面）。" +
                 "这是隐形墙，比可见护栏高得多，纯粹用来挡住玩家不让他翻出走廊")]
        [SerializeField] float fenceColliderTop = 4f;

        [Header("层")]
        [SerializeField] int colliderLayer = 0;

        readonly HashSet<TrackChunk> builtChunks = new HashSet<TrackChunk>();

        static readonly System.Predicate<TrackChunk> NullPredicate = c => c == null;

        void Reset()
        {
            stream = FindFirstObjectByType<TrackStream>(FindObjectsInactive.Include);
        }

        void Start()
        {
            if (stream == null) stream = FindFirstObjectByType<TrackStream>(FindObjectsInactive.Include);

            // 分支也要加碰撞，没手动指定就自动找
            if (branchManager == null)
                branchManager = FindFirstObjectByType<BranchManager>(FindObjectsInactive.Include);

            if (stream == null)
            {
                Debug.LogWarning("[TrackColliderBuilder] 场景里找不到 TrackStream，没有可加碰撞的轨道");
                enabled = false;
                return;
            }

            if (environmentSettings == null)
            {
                Debug.LogWarning("[TrackColliderBuilder] 没有指定 EnvironmentSettings，地面碰撞无法对齐，已禁用");
                enableGroundCollider = false;
            }

            if (trackProfile == null)
            {
                Debug.LogWarning("[TrackColliderBuilder] 没有指定 TrackProfile，护栏与双线定位会退化");
                enableFenceCollider = false;
            }

            Debug.Log($"[TrackColliderBuilder] 已启用：地面={enableGroundCollider} " +
                      $"轨道={enableTrackCollider} 护栏={enableFenceCollider}，" +
                      $"段长 {segmentLength:F0}m，层 {colliderLayer}");
        }

        void LateUpdate()
        {
            if (stream == null) return;

            SyncFenceExclusions();

            var chunks = stream.Chunks;
            if (chunks == null) return;

            for (int i = 0; i < chunks.Count; i++)
                TryBuild(chunks[i]);

            // 起点后方的延伸段不在主链里，也要加碰撞
            var leadIn = stream.LeadInChunks;
            if (leadIn != null)
            {
                for (int i = 0; i < leadIn.Count; i++)
                    TryBuild(leadIn[i]);
            }

            // 分支也是正常铁路：它有轨道视觉就必须有碰撞，
            // 否则玩家走上去会直接掉下去
            if (branchManager != null)
            {
                var list = branchManager.Branches;

                if (list != null)
                {
                    for (int b = 0; b < list.Count; b++)
                    {
                        var branch = list[b];
                        if (branch == null || branch.Dead || branch.Stream == null) continue;

                        var bChunks = branch.Stream.Chunks;
                        if (bChunks == null) continue;

                        for (int i = 0; i < bChunks.Count; i++)
                            TryBuild(bChunks[i]);
                    }
                }
            }

            if (builtChunks.Count > chunks.Count * 2 + 8)
                builtChunks.RemoveWhere(NullPredicate);
        }

        void TryBuild(TrackChunk chunk)
        {
            if (chunk == null) return;
            if (builtChunks.Contains(chunk)) return;

            BuildForChunk(chunk);
            builtChunks.Add(chunk);
        }

        // ── 栅栏排除区的变化同步 ──

        readonly List<(double start, double end)> knownStationSpans = new List<(double, double)>();
        readonly List<Vector2> knownFenceSuppress = new List<Vector2>();

        bool exclusionsInitialized;

        /// <summary>
        /// 车站跨度和道岔抑制区都是动态的：车站生成时加入、区块回收时清除。
        ///
        /// builtChunks 让每个区块的碰撞体只建一次，所以这些区间一变，
        /// 之前按旧快照建出来的碰撞体就必须作废重建——不然车站里的栅栏
        /// 视觉已经隐藏了，碰撞体还留着，玩家会撞到一堵看不见的墙。
        ///
        /// 只在区间真的变化时才动 builtChunks，正常帧只是两轮浅比较。
        /// </summary>
        void SyncFenceExclusions()
        {
            if (stream == null) return;

            var spans = stream.StationSpans;
            var suppress = stream.FenceSuppressRanges;

            if (!exclusionsInitialized)
            {
                Copy(spans, knownStationSpans);
                Copy(suppress, knownFenceSuppress);

                exclusionsInitialized = true;
                return;
            }

            bool changed = false;

            // 新增的车站区间
            for (int i = 0; i < spans.Count; i++)
            {
                if (Contains(knownStationSpans, spans[i].start, spans[i].end)) continue;

                InvalidateRange(spans[i].start, spans[i].end);
                changed = true;
            }

            // 被移除的车站区间（区块回收）
            for (int i = 0; i < knownStationSpans.Count; i++)
            {
                if (Contains(spans, knownStationSpans[i].start, knownStationSpans[i].end)) continue;

                InvalidateRange(knownStationSpans[i].start, knownStationSpans[i].end);
                changed = true;
            }

            // 新增的道岔抑制区
            for (int i = 0; i < suppress.Count; i++)
            {
                var r = suppress[i];

                if (Contains(knownFenceSuppress, r.x, r.y)) continue;

                InvalidateRange(r.x, r.y);
                changed = true;
            }

            if (changed)
            {
                Copy(spans, knownStationSpans);
                Copy(suppress, knownFenceSuppress);
            }
        }

        /// <summary>
        /// 让落在弧长区间内的区块作废，下一帧 LateUpdate 会重判并重建。
        /// 已生成的碰撞体一并销毁——不销毁的话它们会留在场景里继续挡人。
        /// </summary>
        public void InvalidateRange(double fromS, double toS)
        {
            if (toS < fromS) (fromS, toS) = (toS, fromS);
            if (stream == null) return;

            // 先收集再处理。不能在遍历 HashSet 的过程中销毁对象，
            // 那会让回调里访问到已经销毁的引用（MissingReferenceException）
            pendingInvalidate.Clear();

            foreach (var c in builtChunks)
            {
                if (c == null) continue;

                double end = c.StartDistance + c.Length;

                if (end < fromS || c.StartDistance > toS) continue;

                pendingInvalidate.Add(c);
            }

            if (pendingInvalidate.Count == 0) return;

            for (int i = 0; i < pendingInvalidate.Count; i++)
            {
                var c = pendingInvalidate[i];

                builtChunks.Remove(c);

                if (!c) continue;

                try
                {
                    DestroyChunkColliders(c);
                }
                catch (System.Exception e)
                {
                    Debug.LogError($"[TrackColliderBuilder] 销毁区块 {c.name} 的碰撞体时出错：" +
                                   $"{e.GetType().Name}: {e.Message}\n{e.StackTrace}");
                }
            }

            int count = pendingInvalidate.Count;

            pendingInvalidate.Clear();

            Debug.LogWarning($"[TrackColliderBuilder] 栅栏排除区变化 弧长 {fromS:F0}..{toS:F0}m，" +
                             $"失效并重建 {count} 个区块的碰撞体");
        }

        readonly List<TrackChunk> pendingInvalidate = new List<TrackChunk>(16);

        /// <summary>销毁这个区块之前建出来的碰撞体对象。</summary>
        void DestroyChunkColliders(TrackChunk chunk)
        {
            if (chunk == null) return;

            // BuildForChunk 会在 chunk 下建一个名为 Colliders 的根，
            // 轨道/地面/栅栏的碰撞体都挂在它下面
            var root = chunk.transform.Find("Colliders");

            if (root == null) return;

            // 同一帧内还会重建一个新的 Colliders。先把旧的摘出层级并改名，
            // 否则 Find 可能命中旧的，新根又建在同一父级下，
            // 下一轮失效时只会销毁一个，残留越积越多
            root.name = "Colliders_Stale";
            root.SetParent(null, true);

            // 编辑器里跑审计（非 Play）时 Destroy 不会立即生效，
            // 旧碰撞体还会留在场景里被 OverlapSphere 扫到
            if (Application.isPlaying) Destroy(root.gameObject);
            else DestroyImmediate(root.gameObject);
        }

        static void Copy(IReadOnlyList<(double start, double end)> src,
                         List<(double, double)> dst)
        {
            dst.Clear();

            for (int i = 0; i < src.Count; i++) dst.Add((src[i].start, src[i].end));
        }

        static void Copy(IReadOnlyList<Vector2> src, List<Vector2> dst)
        {
            dst.Clear();

            for (int i = 0; i < src.Count; i++) dst.Add(src[i]);
        }

        static bool Contains(IReadOnlyList<(double start, double end)> list, double start, double end)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (System.Math.Abs(list[i].start - start) < 0.01
                    && System.Math.Abs(list[i].end - end) < 0.01) return true;
            }

            return false;
        }

        static bool Contains(IReadOnlyList<Vector2> list, float x, float y)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (System.Math.Abs(list[i].x - x) < 0.01f
                    && System.Math.Abs(list[i].y - y) < 0.01f) return true;
            }

            return false;
        }

        void BuildForChunk(TrackChunk chunk)
        {
            float len = chunk.Length;
            if (len < 0.5f) return;

            int segs = Mathf.Clamp(Mathf.CeilToInt(len / Mathf.Max(1f, segmentLength)), 1, 200);

            var root = new GameObject("Colliders");
            root.transform.SetParent(chunk.transform, false);
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;
            root.layer = colliderLayer;

            // 地面居中用的横向中心，与 TrackEnvironment.BuildGroundStrip 保持一致
            float center = 0f;

            if (environmentSettings != null)
            {
                center = environmentSettings.groundCenterOffset;

                if (environmentSettings.autoCenterOnBothTracks &&
                    trackProfile != null && trackProfile.enableSecondTrack)
                {
                    center = trackProfile.trackSpacing * 0.5f;
                }
            }

            float stripHalf = environmentSettings != null ? environmentSettings.stripHalfWidth : 24f;
            float flatDrop = environmentSettings != null ? environmentSettings.flatDrop : 0.7f;
            float flatHeightOffset = environmentSettings != null ? environmentSettings.groundHeightOffset : 0f;

            float ballastHalf = trackProfile != null ? trackProfile.ballastTopHalfWidth : 1.811f;
            float spacing = trackProfile != null && trackProfile.enableSecondTrack
                ? trackProfile.trackSpacing : 0f;

            float fenceLateralMain = 0f;
            float fenceLateralSecond = 0f;

            if (trackProfile != null && trackProfile.includeFence)
            {
                if (trackProfile.fenceAlignToGround)
                {
                    // 与 ProceduralTrackBuilder.BuildFence 用同一个公式：
                    // 护栏站在地面平坦区外沿，再向外挪一点
                    float edge = Mathf.Abs(trackProfile.fenceGroundHalfWidth)
                               + Mathf.Abs(trackProfile.fenceEdgeMargin);

                    fenceLateralMain = center - edge;
                    fenceLateralSecond = center + edge;
                }
                else
                {
                    float f = Mathf.Abs(trackProfile.fenceOffset);
                    fenceLateralMain = Mathf.Sign(trackProfile.fenceOffset) * f;

                    if (spacing != 0f)
                        fenceLateralSecond = spacing + Mathf.Sign(spacing) * f;
                }
            }

            for (int i = 0; i < segs; i++)
            {
                float d0 = len * i / segs;
                float d1 = len * (i + 1) / segs;
                float dMid = (d0 + d1) * 0.5f;
                float segLen = d1 - d0;

                if (segLen < 0.1f) continue;

                chunk.SampleWorld(dMid, out var pos, out var fwd);

                Vector3 f = fwd.sqrMagnitude > 1e-8f ? fwd.normalized : Vector3.forward;
                Vector3 right = Vector3.Cross(Vector3.up, f).normalized;
                Quaternion rot = Quaternion.LookRotation(f, Vector3.up);

                float railY = pos.y;

                // ── 近处地面：一块横跨整条地面条带的厚板，顶面与平坦区齐平。
                // 宽度盖到 stripHalfWidth，玩家走到边缘也不会掉下去；
                // 外缘地面虽然更低，但护栏把可走范围限制在平坦区内，所以不需要斜坡碰撞
                if (enableGroundCollider)
                {
                    float topY = railY - flatDrop + flatHeightOffset;
                    Vector3 c = pos + right * center;
                    c.y = topY - groundThickness * 0.5f;

                    AddBox(root.transform, c, rot,
                           new Vector3(stripHalf * 2f, groundThickness, segLen),
                           $"Ground_{i}");
                }

                // ── 轨道：每车道一块，覆盖道砟宽度，顶面在轨面
                if (enableTrackCollider)
                {
                    AddTrackBox(root.transform, pos, right, rot, railY,
                                0f, ballastHalf, trackThickness, segLen, $"Track_A_{i}");

                    if (spacing != 0f)
                    {
                        AddTrackBox(root.transform, pos, right, rot, railY,
                                    spacing, ballastHalf, trackThickness, segLen, $"Track_B_{i}");
                    }
                }

                // ── 护栏：一堵薄墙，从道砟底一直到上横杆
                if (enableFenceCollider)
                {
                    // 碰撞箱比可见护栏高出一大截，也更深地插进地面，
                    // 目的是彻底挡住玩家而不是贴合视觉。加厚是为了防止高速穿过
                    const float fenceThickness = 0.3f;
                    const float fenceBottom = -1.0f;

                    float fenceTop = Mathf.Max(1.5f, fenceColliderTop);

                    // 视觉上站内已经隐藏了护栏，碰撞体必须同步消失，
                    // 否则会出现一道看不见的墙挡在站台上
                    bool hideInStation = trackProfile != null && trackProfile.hideFencesInStations;
                    float fenceMargin = trackProfile != null ? trackProfile.stationFenceMargin : 0f;

                    double segArc = chunk.StartDistance + dMid;

                    if (!hideInStation || !BlockedByStation(pos, right, fenceLateralMain, segArc, fenceMargin))
                    {
                        AddFenceBox(root.transform, pos, right, rot, railY,
                                    fenceLateralMain, fenceBottom, fenceTop, fenceThickness, segLen,
                                    $"Fence_A_{i}");
                    }

                    if (spacing != 0f &&
                        (!hideInStation || !BlockedByStation(pos, right, fenceLateralSecond, segArc, fenceMargin)))
                    {
                        AddFenceBox(root.transform, pos, right, rot, railY,
                                    fenceLateralSecond, fenceBottom, fenceTop, fenceThickness, segLen,
                                    $"Fence_B_{i}");
                    }
                }
            }
        }

        /// <summary>这个护栏位置是否落在车站范围内。视觉上已经隐藏，碰撞也要跟着消失。</summary>
        bool BlockedByStation(Vector3 pos, Vector3 right, float lateral, double arc, float margin)
        {
            if (stream == null) return false;

            Vector3 world = pos + right * lateral;
            return stream.IsNearStation(world, arc, margin);
        }

        static void AddTrackBox(Transform parent, Vector3 pos, Vector3 right, Quaternion rot,
                                float railY, float lateral, float halfWidth,
                                float thickness, float segLen, string name)
        {
            Vector3 c = pos + right * lateral - Vector3.up * (thickness * 0.5f);
            c.y = railY - thickness * 0.5f;

            AddBox(parent, c, rot, new Vector3(halfWidth * 2f, thickness, segLen), name);
        }

        static void AddFenceBox(Transform parent, Vector3 pos, Vector3 right, Quaternion rot,
                                float railY, float lateral, float bottom, float top,
                                float thickness, float segLen, string name)
        {
            float h = top - bottom;
            Vector3 c = pos + right * lateral;
            c.y = railY + bottom + h * 0.5f;

            AddBox(parent, c, rot, new Vector3(thickness, h, segLen), name);
        }

        static BoxCollider AddBox(Transform parent, Vector3 worldPos, Quaternion rot,
                                  Vector3 size, string name)
        {
            var go = new GameObject(name);
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            go.transform.position = worldPos;
            go.transform.rotation = rot;
            go.transform.localScale = Vector3.one;

            var box = go.AddComponent<BoxCollider>();
            box.size = size;

            return box;
        }
    }
}
