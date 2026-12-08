using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 环境系统的全部可调参数。
    /// 放在 ScriptableObject 里，一处修改所有单元跟着变。
    /// </summary>
    [CreateAssetMenu(menuName = "BrokenTracks/Environment Settings", fileName = "EnvironmentSettings")]
    public class EnvironmentSettings : ScriptableObject
    {
        [Header("分层开关")]
        public bool enableGround = true;
        public bool enableFarGround = true;
        public bool enableFog = true;

        [Header("近处地面条带")]
        [Tooltip("平坦地面半宽（米）。必须盖住两条轨道、道砟和护栏，" +
                 "建议 ≥ trackSpacing + 6.5。默认 8.5 覆盖单线到双线 4.2 间距")]
        public float flatHalfWidth = 8.5f;

        [Tooltip("平坦地面相对轨面的下沉量。必须低于道砟底（-0.5），" +
                 "否则地面会插进道砟、看出去是向上翘的斜面")]
        public float flatDrop = 0.7f;

        [Tooltip("肩部半宽（米）。平坦区到这里结束，开始向外下滑")]
        public float shoulderHalfWidth = 11f;

        [Tooltip("肩部相对轨面的下沉量")]
        public float shoulderDrop = 0.95f;

        [Tooltip("条带最外缘半宽（米）。必须明显小于最急弯半径 73m，否则内侧会自交")]
        public float stripHalfWidth = 24f;

        [Tooltip("最外缘相对轨面的下沉量，应接近远处地面高度以便衔接")]
        public float outerDrop = 1.5f;

        [Tooltip("近处地面整体上下偏移（米）。正值抬高。用来微调地面与道砟、远处地面的接缝，" +
                 "比逐个改 drop 更直观")]
        public float groundHeightOffset = 0f;

        [Tooltip("自动把地面居中到两条轨道之间。需要给 TrackEnvironment 指定 TrackProfile，" +
                 "会取 trackSpacing 的一半作为横向中心")]
        public bool autoCenterOnBothTracks = true;

        [Tooltip("手动指定地面剖面的横向中心偏移（米）。" +
                 "关闭 autoCenterOnBothTracks 时使用；双线 4.2 间距应填 2.1")]
        public float groundCenterOffset = 0f;

        [Tooltip("沿轨道的采样步长。地面是缓坡，不需要密采样")]
        public float sampleStep = 4f;

        [Tooltip("地面材质。留空则用 URP 默认材质加下面的颜色")]
        public Material groundMaterial;

        [Tooltip("没有材质时使用的底色")]
        public Color groundColor = new Color(0.29f, 0.31f, 0.24f);

        [Tooltip("岸边颜色。靠近水位的地面混成这个色，模拟湿沙和湿泥")]
        public Color groundShoreColor = new Color(0.38f, 0.34f, 0.26f);

        [Tooltip("岸线专用贴图。留空就用纯色湿沙。有贴图时岸边会比草地明显更粗糙")]
        public Texture2D groundShoreMap;

        [Tooltip("岸线过渡带的高度（米）。从水位往上这么高的范围内逐渐回到草地色")]
        public float groundShoreHeight = 1.8f;

        [Tooltip("UV 每米重复次数，控制地面贴图密度")]
        public float groundUvPerMeter = 0.08f;

        [Header("地面起伏")]
        [Tooltip("起伏幅度（米）。0 表示完全平整")]
        public float groundUndulation = 0.7f;

        [Tooltip("起伏的空间频率（米）。越大起伏越平缓开阔")]
        public float groundUndulationScale = 26f;

        [Tooltip("起伏的随机种子。换一个数整条线路的地形就完全不同")]
        public int groundUndulationSeed = 777;

        /// <summary>
        /// 地面起伏量（相对剖面高度的偏移）。
        /// 用世界坐标采样，所以跨 chunk 天然连续；越靠近轨道衰减越强。
        /// 显示的地面和散布道具的高度都用这一个函数，两者不会错位。
        /// </summary>
        public float SampleGroundUndulation(float worldX, float worldZ, float lateralAbs)
        {
            if (groundUndulation <= 0.001f) return 0f;

            float scale = Mathf.Max(1f, groundUndulationScale);
            float off = groundUndulationSeed * 0.0137f;

            float n1 = Mathf.PerlinNoise(worldX / scale + off, worldZ / scale + off);
            float n2 = Mathf.PerlinNoise(worldX / (scale * 0.34f) + off * 2f,
                                         worldZ / (scale * 0.34f) + off * 2f);

            // 转成 -0.5 ~ 0.5，避免整体抬高或压低
            float n = (n1 * 0.72f + n2 * 0.28f) - 0.5f;

            float flat = Mathf.Max(1f, flatHalfWidth);
            float outer = Mathf.Max(flat + 1f, stripHalfWidth);

            // 平坦区（覆盖整条铁路）一律完全平整，这里不做任何衰减计算。
            // 原因：平坦面只有两端两个顶点，只要两端高度不同，
            // 十几米宽的面就会被拉成斜面，看起来就是"铁轨下面的地面在起伏"。
            // 所以这一段必须硬编码返回 0，不能留成可配置项。
            if (lateralAbs <= flat) return 0f;

            // 起伏在条带中段达到峰值，到外缘必须回到 0。
            // 原来是一路线性升到外缘满幅，结果条带边缘正好是起伏最大的地方，
            // 两条条带在道岔处接缝时对不上，看起来就是边缘翘起来。
            float mid = (flat + outer) * 0.5f;

            float t = lateralAbs <= mid
                ? Mathf.Clamp01((lateralAbs - flat) / Mathf.Max(0.01f, mid - flat))
                : Mathf.Clamp01((outer - lateralAbs) / Mathf.Max(0.01f, outer - mid));

            return n * groundUndulation * t;
        }

        [Header("远处地面")]
        [Tooltip("远处平面边长（米）。要覆盖到雾完全遮挡的距离之外")]
        public float farGroundSize = 4000f;

        [Tooltip("远处平面相对轨面的下沉量（米）。" +
                 "用相对值而不是绝对高度，轨道抬高或偏移时地面才会跟着走")]
        public float farGroundDrop = 1.3f;

        [Tooltip("兜底用的绝对世界高度。只有在找不到 TrackStream 时才会用到")]
        public float farGroundY = -1.6f;

        [Tooltip("远处平面吸附网格的尺寸（米）。吸附后纹理不会随相机游移")]
        public float farGroundSnap = 50f;

        [Tooltip("远处平面每边的细分数。湖泊靠地形下沉成形，" +
                 "格子太大盆地会变成粗糙的多边形")]
        public int farGroundSegments = 128;

        [Tooltip("远处地面的起伏幅度（米）。这是大尺度丘陵，不是近处那种细碎起伏")]
        public float farGroundUndulation = 26f;

        [Tooltip("远处起伏的向下比例。1 = 向下和向上一样深，" +
                 "0.2 = 只允许浅浅的洼地。向下太深会形成明显的大坑")]
        [Range(0f, 1f)] public float farGroundUndulationDown = 0.2f;

        [Tooltip("远处起伏的空间频率（米）。越大丘陵越开阔")]
        public float farGroundUndulationScale = 420f;

        [Tooltip("距相机多远开始起伏（米）。这个范围内保持水平，" +
                 "避免起伏穿出覆盖在上面的近处地面条带")]
        public float farGroundUndulationStart = 110f;

        [Tooltip("从开始起伏到全幅起伏的过渡距离（米）")]
        public float farGroundUndulationFade = 280f;

        [Tooltip("轨道走廊内完全压平的半径（米）。" +
                 "起伏是 360 度全向的，不压平的话轨道向前延伸会直接撞进山体")]
        public float farGroundCorridorClearance = 70f;

        [Tooltip("走廊压平区到全幅起伏的过渡宽度（米）")]
        public float farGroundCorridorBlend = 70f;

        [Tooltip("远处地面的 UV 每米重复次数。必须远小于近处地面的 groundUvPerMeter，" +
                 "否则 4000m 上会平铺上百次，贴图糊成纯色。" +
                 "0.004 约等于每 250m 重复一次")]
        public float farGroundUvPerMeter = 0.004f;

        public Material farGroundMaterial;
        public Color farGroundColor = new Color(0.26f, 0.28f, 0.23f);

        [Header("远景山脊")]
        [Tooltip("生成环形山脊剪影，遮住地面与天空之间的硬边")]
        public bool enableBackdrop = true;

        [Tooltip("层数。越多层次感越强，每层一个网格")]
        public int backdropRings = 3;

        [Tooltip("最近一层的半径（米）。必须在雾完全遮挡之前，否则看不见")]
        public float backdropNearRadius = 320f;

        [Tooltip("每往外一层增加的半径（米）")]
        public float backdropRadiusStep = 210f;

        [Tooltip("最近一层的高度（米）")]
        public float backdropHeight = 80f;

        [Tooltip("每往外一层增加的高度，远处的层要更高才看得出层次")]
        public float backdropHeightStep = 50f;

        [Tooltip("环向分段数。64 已经足够圆滑")]
        public int backdropSegments = 64;

        [Tooltip("山脊基色。要比雾色深才看得见轮廓")]
        public Color backdropColor = new Color(0.22f, 0.28f, 0.30f);

        [Tooltip("层间明暗对比。越大近深远淡越分明，0 就是完全同色")]
        [Range(0f, 0.8f)] public float backdropContrast = 0.45f;

        [Tooltip("铁路正前方与正后方各留一个缺口的半角（度）。" +
                 "避免整个世界像被山围住，行进方向要能看远")]
        public float backdropGapHalfAngle = 30f;

        [Tooltip("缺口处的最低高度比例。0 = 完全消失")]
        [Range(0f, 1f)] public float backdropGapHeightMin = 0.04f;

        [Tooltip("缺口处的最高高度比例。和最小值之间会用噪声起伏，" +
                 "所以垭口里也有小山丘而不是一片平地")]
        [Range(0f, 1f)] public float backdropGapHeightMax = 0.22f;

        [Tooltip("缺口两侧的过渡角宽（度），避免出现生硬断崖")]
        public float backdropGapBlend = 18f;

        [Tooltip("布局跟随铁路方向的收敛速度（每秒）。" +
                 "0 = 完全固定在世界里；数值越大转得越急，" +
                 "0.1 ~ 0.2 大约是几秒钟缓慢转过去的感觉")]
        public float backdropYawFollow = 0.15f;

        [Tooltip("直接指定山脊材质。留空则自动找 URP Unlit，找不到会报错")]
        public Material backdropMaterial;

        [Tooltip("让山脊颜色跟随 RenderSettings.fogColor，保证和天空、雾是同一个色系")]
        public bool backdropFollowFog = true;

        [Tooltip("山脊底部的世界高度，要比远地面略低一点避免缝隙")]
        public float backdropBaseY = -3f;

        [Header("雾")]
        [Tooltip("指数平方雾的密度。0.002 大约在 900m 处完全遮挡，" +
                 "要保证最外一层山脊还看得见就别调得太高")]
        public float fogDensity = 0.002f;

        [Tooltip("天气系统没有给出颜色时的兜底雾色")]
        public Color fogColorFallback = new Color(0.55f, 0.58f, 0.62f);

        [Tooltip("跟随天气系统写的 RenderSettings.fogColor。关掉则固定用上面的兜底色")]
        public bool followWeatherFogColor = true;

        [Header("走廊（供后续道具避让与调试使用）")]
        [Tooltip("轨道中心线到一侧的清晰区半宽")]
        public float corridorHalfWidth = 12f;

        [Tooltip("车站附近的额外避让距离")]
        public float stationClearance = 25f;

        // ────────────────────────────────────────────────────────
        // 道具散布
        // ────────────────────────────────────────────────────────

        [Header("道具散布")]
        public bool enableProps = true;

        [Tooltip("树木 prefab，可以混用不同资产包")]
        public GameObject[] treePrefabs;

        public GameObject[] rockPrefabs;
        public GameObject[] bushPrefabs;
        public GameObject[] grassPrefabs;

        [Tooltip("道具开始出现的横向距离（米）。必须大于护栏位置，否则会立在可走区里")]
        public float propStartLateral = 12f;

        [Tooltip("道具最远出现的横向距离（米）")]
        public float propEndLateral = 110f;

        [Tooltip("沿轨道方向每个散布格的长度（米）")]
        public float cellLength = 20f;

        [Tooltip("横向每个散布格的宽度（米）")]
        public float cellLateral = 20f;

        [Header("出现概率")]
        [Range(0f, 1f)] public float treeChance = 0.55f;
        [Range(0f, 1f)] public float rockChance = 0.22f;
        [Range(0f, 1f)] public float bushChance = 0.30f;
        [Range(0f, 1f)] public float grassChance = 0.45f;

        [Header("道具表现")]
        [Tooltip("随机缩放范围。树偏小的话把上限调大")]
        public Vector2 propScaleRange = new Vector2(0.85f, 1.45f);

        [Tooltip("道具最长绘制距离（米）。超过这个距离的格子直接不生成")]
        public float propMaxDrawDistance = 260f;

        [Tooltip("道具是否投影。大量实例投影很贵，默认关闭")]
        public bool propCastShadows = false;

        [Tooltip("全局种子。相同的种子加相同的弧长永远得到相同的布置，" +
                 "将来联机客户端用同一份种子就能重建一样的景物")]
        public int propSeed = 12345;

        // ────────────────────────────────────────────────────────
        // 水体（纯视觉，无碰撞）
        // ────────────────────────────────────────────────────────

        [Header("水体")]
        public bool enableWater = true;

        [Tooltip("水面材质。留空则用程序生成的半透明纯色材质")]
        public Material waterMaterial;

        [Tooltip("没有材质时使用的兜底水色")]
        public Color waterColor = new Color(0.16f, 0.30f, 0.36f, 0.88f);

        [Header("水面外观")]
        [Tooltip("浅水颜色。岸边的水下部分主要显示这个色，" +
                 "调成偏沙土或偏泥的颜色，岸边就不会露出草地色")]
        public Color waterShallowColor = new Color(0.42f, 0.40f, 0.30f, 1f);

        [Tooltip("深水颜色。水越深越接近这个色")]
        public Color waterDeepColor = new Color(0.04f, 0.14f, 0.22f, 1f);

        [Tooltip("整体不透明度。岸线由深度淡出自动处理，不需要靠这个值压透明")]
        [Range(0f, 1f)] public float waterOpacity = 0.92f;

        [Tooltip("从这个深度开始就算深水（米）。仅在水面下方有明显深度时生效")]
        public float waterDepthRange = 5f;

        [Tooltip("法线贴图的平铺密度")]
        public float waterNormalTiling = 6f;

        [Tooltip("法线滚动速度")]
        public float waterFlowSpeed = 0.03f;

        [Tooltip("波浪法线强度。0 就完全镜面")]
        [Range(0f, 1f)] public float waterWaveStrength = 0.35f;

        [Tooltip("菲涅耳指数。越大只有越斜的视角才反射")]
        public float waterFresnelPower = 3f;

        [Tooltip("反射强度。1 就是天空/探针的原始亮度")]
        public float waterReflectionStrength = 1f;

        [Tooltip("太阳高光锐度。越大高光越小越亮")]
        public float waterSpecularPower = 128f;

        [Tooltip("太阳高光强度")]
        public float waterSpecularStrength = 1f;

        [Header("岸线")]
        [Tooltip("岸线淡出宽度（米）。水面越接近岸坡越透明，" +
                 "这样交界处是柔和过渡而不是硬边")]
        [Range(0.05f, 10f)] public float waterShoreWidth = 1.5f;
        [Tooltip("水体离轨道中心线的最小横向距离（米）。远景区应该明显大于近处地面条带")]
        public float waterMinLateral = 160f;

        [Tooltip("水体离轨道中心线的最大横向距离（米）。" +
                 "水域范围内远处地形会被压平，所以可以放得很远")]
        public float waterMaxLateral = 380f;

        [Tooltip("水体离走廊、车站的额外避让距离（米）")]
        public float waterClearance = 10f;

        [Tooltip("每个水单元出现湖泊的概率。单元长度由 waterCellLength 决定")]
        [Range(0f, 1f)] public float waterChance = 0.55f;

        [Tooltip("水单元沿弧长的长度（米）。一个单元最多放一个湖，" +
                 "所以这个值要大于湖泊直径才能让它们互不重叠")]
        public float waterCellLength = 320f;

        [Tooltip("湖泊最小半径（米）")]
        public float waterRadiusMin = 60f;

        [Tooltip("湖泊最大半径（米）。远景大水面应该做到一两百米")]
        public float waterRadiusMax = 180f;

        [Tooltip("长宽比下限，1 就是正圆")]
        public float waterAspectMin = 0.55f;

        [Tooltip("长宽比上限")]
        public float waterAspectMax = 1.8f;

        [Tooltip("轮廓噪声量。0 = 椭圆，越大越像自然湖岸")]
        [Range(0f, 1f)] public float waterNoiseAmount = 0.55f;

        [Tooltip("轮廓噪声的空间频率，控制岸边有多少个起伏")]
        public float waterNoiseFrequency = 2.4f;

        [Tooltip("水面顶点波浪的高度（米）。必须明显小于水面到湖底的间距，" +
                 "否则波谷会扎进湖底")]
        public float waterWaveHeight = 0.04f;

        [Tooltip("顶点波浪的角向频率，控制波峰疏密")]
        public float waterWaveFrequency = 0.05f;

        [Tooltip("水面相对远处地面基准的抬高量（米）。现在地形会挖成盆地，" +
                 "这个值只用来让水面略高于盆底")]
        public float waterLevelOffset = 0.15f;

        [Tooltip("水面相对周围地面的下沉深度（米）。" +
                 "这个值要够大才看得出水在坑里，3~6 比较自然")]
        public float waterSurfaceDepth = 4f;

        [Tooltip("水盆中心相对周围地面的下沉深度（米）。" +
                 "和上面的水面深度之差就是水深")]
        public float waterBasinDepth = 13f;

        [Tooltip("水盆岸坡的过渡宽度，按湖半径的比例。" +
                 "0.4 表示从湖岸再往外四成半径逐渐回到原地形")]
        [Range(0.05f, 2f)] public float waterBasinFalloff = 0.4f;

        [Tooltip("水面网格超出湖岸的比例。让水面比水盆大一圈，" +
                 "多余部分被地面挡住，保证不会露出没被盖住的水盆")]
        [Range(0f, 0.5f)] public float waterSurfaceOverscan = 0.08f;

        [Tooltip("极坐标网格的环向分段数。要和盆地的 64 段接近，" +
                 "否则水面边缘和盆地边缘是两条精度不同的折线，交错处会露出缝")]
        public int waterSegments = 64;

        [Tooltip("极坐标网格的径向圈数。越多顶点着色器的波浪越细腻，" +
                 "边缘的折线也越贴近盆地轮廓")]
        public int waterRings = 10;

        [Tooltip("水体种子。换一个数整条线路的湖泊分布就完全不同")]
        public int waterSeed = 4242;
    }
}
