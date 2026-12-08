using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 程序化轨道的全部可调参数。放在 ScriptableObject 里，
    /// 一处修改，所有 chunk 生成的网格都跟着变。
    /// </summary>
    [CreateAssetMenu(menuName = "BrokenTracks/Track Profile", fileName = "TrackProfile")]
    public class TrackProfile : ScriptableObject
    {
        [Header("采样")]
        [Tooltip("沿弧长的基础采样步长（米）。越小越平滑，顶点数线性增加")]
        public float sampleStep = 0.5f;

        [Tooltip("曲率半径小于这个值时改用 tightCurveStep 加密采样")]
        public float tightCurveRadius = 120f;

        [Tooltip("弯道上的采样步长（米）")]
        public float tightCurveStep = 0.25f;

        [Tooltip("曲率半径大于 straightRadius 就按直线处理，用这个大间隔采样。" +
                 "站台段的 chunk 有 160m 以上且全是直线，密采样会白白生成几万顶点")]
        public float straightRadius = 2000f;

        [Tooltip("直线段的采样步长（米）")]
        public float straightStep = 4f;

        [Header("钢轨")]
        [Tooltip("轨距（两轨中心距，米）。实测 track_segment.prefab = 1.380")]
        public float gauge = 1.380f;

        [Tooltip("钢轨顶面宽度。实测包围盒 0.180 是轨底宽，轨头比它窄")]
        public float railHeadWidth = 0.072f;

        [Tooltip("钢轨总高度。实测 0.176（从 y=-0.176 到轨面 y=0）")]
        public float railHeight = 0.176f;

        [Tooltip("轨底宽度（最宽处）。实测 0.180")]
        public float railFootWidth = 0.180f;

        [Tooltip("轨腰（腹板）宽度")]
        public float railWebWidth = 0.040f;

        [Tooltip("轨头厚度（顶面往下）")]
        public float railHeadDepth = 0.045f;

        [Tooltip("轨底厚度（底面往上）")]
        public float railFootDepth = 0.040f;

        [Header("道砟")]
        [Tooltip("道砟顶面半宽。实测 1.811")]
        public float ballastTopHalfWidth = 1.811f;

        [Tooltip("道砟底面半宽。比顶面宽就是梯形截面；实测原模型是矩形，填 1.811 即可还原")]
        public float ballastBottomHalfWidth = 2.3f;

        [Tooltip("道砟顶面相对轨面的高度。实测 -0.200（比枕木顶低 0.024，枕木才露得出来）")]
        public float ballastTopY = -0.200f;

        [Tooltip("道砟高度。实测 0.300")]
        public float ballastHeight = 0.300f;

        [Header("枕木")]
        [Tooltip("枕木间距（米）。实测 0.616")]
        public float sleeperSpacing = 0.616f;

        [Tooltip("单根枕木尺寸。实测长 2.576、高 0.200，厚度按 0.26")]
        public Vector3 sleeperSize = new Vector3(2.576f, 0.200f, 0.26f);

        [Tooltip("枕木埋进道砟的深度。实测顶面正好在 y=-0.176，填 0 即可")]
        public float sleeperSink = 0f;

        [Header("护栏（可选，实测在 x=-2.2）")]
        public bool includeFence = true;

        [Tooltip("把护栏对齐到近处地面的平坦区外沿，而不是用固定的 fenceOffset。" +
                 "这样地面变宽时护栏会自动跟着走，始终站在可走区域的边界上")]
        public bool fenceAlignToGround = true;

        [Tooltip("对齐时使用的地面平坦区半宽。必须与 EnvironmentSettings.flatHalfWidth 一致")]
        public float fenceGroundHalfWidth = 8.5f;

        [Tooltip("对齐时向地面外侧多推的距离，让护栏站在地面边缘之外一点")]
        public float fenceEdgeMargin = 0.3f;

        [Tooltip("关闭 fenceAlignToGround 时才用：护栏相对车道中心的横向位置")]
        public float fenceOffset = -2.2f;

        [Tooltip("上横杆：相对轨面的高度与截面（宽, 高）")]
        public float fenceTopY = 1.23f;
        public Vector2 fenceTopSize = new Vector2(0.066f, 0.076f);

        [Tooltip("中横杆：相对轨面的高度与截面（宽, 高）")]
        public float fenceMidY = 0.31f;
        public Vector2 fenceMidSize = new Vector2(0.048f, 0.056f);

        [Tooltip("立柱间距（实测 2.56）")]
        public float fencePostSpacing = 2.56f;

        [Tooltip("立柱尺寸与中心高度（相对轨面）")]
        public Vector3 fencePostSize = new Vector3(0.095f, 1.8f, 0.11f);
        public float fencePostCenterY = 0.4f;

        [Header("路基（可选，默认关闭以免盖住地形）")]
        public bool includeGround = false;
        public float groundWidth = 8.2f;
        public float groundHeight = 0.2f;
        public float groundCenterY = -0.6f;

        [Header("材质（留空则自动沿用 trackSegmentPrefab 的材质）")]
        public Material railMaterial;
        public Material ballastMaterial;
        public Material sleeperMaterial;

        [Header("车站")]
        [Tooltip("允许主线轨道直穿车站。勾选后程序化轨道不再跳过站台范围，" +
                 "会在月台位置生成轨道。注意这排可能和站台自带的月台线重叠")]
        public bool allowTrackThroughStation = false;

        [Tooltip("车站内不渲染栅栏。栅栏会横穿站台挡住上下车通道")]
        public bool hideFencesInStations = true;

        [Tooltip("栅栏避让车站区间两端的余量（米）。正值让栅栏更早停下，负值则更靠近站台")]
        public float stationFenceMargin = 0f;

        [Header("双线")]
        [Tooltip("生成第二条平行轨道。纯视觉，列车仍走真实样条")]
        public bool enableSecondTrack = true;

        [Tooltip("第二条轨道相对主线的横向偏移（米）。" +
                 "4.2 = Station.prefab 里两股道的中心距，填这个值接入车站不会有横向跳变。" +
                 "如果第二条跑到左边去了，改成负数")]
        public float trackSpacing = 4.2f;

        [Header("渲染")]
        public bool castShadows = true;
        public bool receiveShadows = true;

        [Tooltip("顶点色。原模型若把 AO 烘进顶点色（表面本应偏暗），" +
                 "程序化网格没有这个通道就会读成纯白而显得更亮。填同等灰度即可匹配。白色表示不写顶点色")]
        public Color vertexColor = Color.white;

        [Tooltip("UV 每米重复次数。取值 ≈ 1 ÷ 原模型一张贴图覆盖的长度。" +
                 "原 track_segment 段长 10.37m，若一张图铺满整段，这里填 0.096。" +
                 "填太大（例如 1）会让贴图每米 tile 一次，密集到看起来像纯色")]
        public float uvPerMeter = 0.096f;

        /// <summary>轨面在 spline 上的相对高度。spline 就是轨面，所以是 0。</summary>
        public float RailSurfaceY => 0f;
    }
}
