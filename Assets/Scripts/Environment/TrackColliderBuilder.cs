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
