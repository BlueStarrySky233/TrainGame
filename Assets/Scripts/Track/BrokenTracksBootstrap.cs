using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 场景装配器：确保轨道流和列车驱动器存在并互相接上。
    /// 不生成火车（用场景里已经摆好的编组），默认也不碰相机。
    /// </summary>
    public class BrokenTracksBootstrap : MonoBehaviour
    {
        [Header("轨道资产")]
        [SerializeField] GameObject trackSegmentPrefab;
        [SerializeField] GameObject stationPrefab;

        [SerializeField] Vector3 streamOffset;

        [Header("程序化轨道")]
        [Tooltip("勾选后用程序化网格替代直件拼接，消除弯道扭结。关掉即回到旧的直件摆放，方便 A/B 对比")]
        [SerializeField] bool useProceduralTrack = false;
        [Tooltip("截面与采样设置。留空则按脚本内默认值（已按实测填好）临时创建一个")]
        [SerializeField] TrackProfile trackProfile;

        [Header("站台摆放")]
        [Tooltip("站台沿轨道右方向的偏移，负值偏向左侧。站台压在轨道上时调这个")]
        [SerializeField] float stationSideOffset = 0f;
        [SerializeField] bool mirrorStation = false;

        [Header("车站间隔")]
        [Tooltip("两站之间的最小间隔（米）")]
        [SerializeField] float stationIntervalMin = 450f;

        [Tooltip("两站之间的最大间隔（米）。和最小值填反了会自动交换")]
        [SerializeField] float stationIntervalMax = 900f;

        [Header("随机")]
        [SerializeField] int seed = 0;

        [Header("调试相机（第一人称驾驶时保持关闭）")]
        [SerializeField] bool spawnChaseCamera = false;
        [SerializeField] bool takeOverMainCamera = false;

        TrackStream stream;
        TrainDriver driver;

        public void Configure(GameObject trackSeg, GameObject station, int randomSeed = 0)
        {
            trackSegmentPrefab = trackSeg;
            stationPrefab = station;
            seed = randomSeed;
        }

        public void SetStationPlacement(float sideOffset, bool mirror)
        {
            stationSideOffset = sideOffset;
            mirrorStation = mirror;
        }

        void Awake()
        {
            // 多人：主机在开局前生成种子并广播，这里必须用它。
            // 场景里配的 seed 只在单人模式（WorldSeed 为 0）时生效，
            // 而且即使是单人也要落到固定值上，不能是 0
            int worldSeed = BrokenTracks.Net.LobbyState.WorldSeed;

            if (worldSeed != 0)
            {
                if (worldSeed != seed)
                    Debug.Log($"[Bootstrap] 使用主机下发的世界种子 {worldSeed}（原 {seed}）");

                seed = worldSeed;
            }
            else if (seed == 0)
            {
                const int FallbackSeed = 12345;

                Debug.Log($"[Bootstrap] 没有下发种子也没有配置种子，用固定值 {FallbackSeed}");

                seed = FallbackSeed;
            }

            EnsureTrackStream();
            EnsureTrain();
            if (spawnChaseCamera) EnsureChaseCamera();
        }

        void EnsureTrackStream()
        {
            stream = FindFirstObjectByType<TrackStream>(FindObjectsInactive.Include);
            if (stream == null)
            {
                var go = new GameObject("TrackStream");
                stream = go.AddComponent<TrackStream>();
            }

            stream.Configure(trackSegmentPrefab, stationPrefab, seed);
            stream.StationSideOffset = stationSideOffset;
            stream.MirrorStation = mirrorStation;
            stream.StationIntervalMin = stationIntervalMin;
            stream.StationIntervalMax = stationIntervalMax;

            // 起点偏移交给 TrackStream，在高度基准确定之后再叠加。
            // 直接在这里改 transform.position 会被 TrainDriver 的 SetOrigin 覆盖掉。
            stream.StreamOffset = streamOffset;

            // 程序化轨道：没指定 profile 就按脚本内默认值（已按实测填好）临时建一个，
            // 这样只勾开关就能看到效果，不必先去建资产
            if (useProceduralTrack && trackProfile == null)
            {
                trackProfile = ScriptableObject.CreateInstance<TrackProfile>();
                trackProfile.name = "TrackProfile (runtime default)";
                Debug.Log("[BrokenTracks] 未指定 TrackProfile，已按实测默认值创建临时实例");
            }

            stream.ConfigureProcedural(useProceduralTrack, trackProfile);
        }

        void EnsureTrain()
        {
            driver = FindFirstObjectByType<TrainDriver>(FindObjectsInactive.Include);
            if (driver == null)
            {
                var go = new GameObject("Train");
                driver = go.AddComponent<TrainDriver>();
            }

            var cab = FindFirstObjectByType<TrainCab>(FindObjectsInactive.Include);
            driver.Configure(stream, cab);
        }

        void EnsureChaseCamera()
        {
            if (FindFirstObjectByType<TrainChaseCamera>() != null) return;

            if (takeOverMainCamera)
            {
                foreach (var cam in FindObjectsByType<Camera>(FindObjectsSortMode.None))
                {
                    if (cam.enabled)
                    {
                        cam.enabled = false;
                        Debug.Log($"[BrokenTracks] 已关闭相机 {cam.name}，需要时在 Inspector 里重新勾上");
                    }
                }
            }

            var go = new GameObject("TrainCam");
            var cam2 = go.AddComponent<Camera>();
            cam2.depth = 10;
            cam2.fieldOfView = 60f;

            var chase = go.AddComponent<TrainChaseCamera>();
            chase.SetTarget(driver);
        }
    }
}
