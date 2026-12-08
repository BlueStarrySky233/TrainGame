using System.Text;
using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 长期运行的泄漏探针。
    ///
    /// 每秒把一批计数器打进 Console，用来回答「开了 20 公里之后到底什么在长」。
    /// 只统计和打印，不修改任何状态。
    ///
    /// 用法：挂在场景任意物体上，勾 verbose 就会每秒一行。
    /// </summary>
    [DefaultExecutionOrder(500)]
    public class LeakProbe : MonoBehaviour
    {
        [SerializeField] bool verbose = true;

        [Tooltip("每隔多少秒打一行")]
        [SerializeField] float interval = 1f;

        [SerializeField] bool logOnlyOnChange = false;

        [Header("道具审计")]
        [Tooltip("每隔多少秒扫描一次「已经种下但压在轨道上」的道具。0 = 关掉")]
        [SerializeField] float auditInterval = 5f;

        [Tooltip("离轨道多近算压在轨道上")]
        [SerializeField] float auditRadius = 15f;

        TrackStream stream;
        BranchManager branchManager;
        TrainDriver driver;
        EnvironmentScatter scatter;

        float auditTimer;

        float timer;
        string lastLine;

        int frames;
        float fpsTimer;
        float fps;

        // 上一次的数值，用来算增长率
        int prevBranches = -1;
        int prevChunks = -1;
        int prevScatters = -1;
        int prevObjects = -1;
        float prevDistance = -1f;

        public int LiveBranches { get; private set; }
        public int DeadBranches { get; private set; }
        public int LiveChunks { get; private set; }
        public int LiveScatterRoots { get; private set; }
        public int LiveGameObjects { get; private set; }

        void Update()
        {
            frames++;
            fpsTimer += Time.unscaledDeltaTime;

            if (fpsTimer >= 0.5f)
            {
                fps = frames / fpsTimer;
                frames = 0;
                fpsTimer = 0f;
            }

            timer += Time.unscaledDeltaTime;
            if (timer < interval) return;

            timer = 0f;

            if (stream == null) stream = FindFirstObjectByType<TrackStream>(FindObjectsInactive.Include);
            if (branchManager == null) branchManager = FindFirstObjectByType<BranchManager>(FindObjectsInactive.Include);
            if (driver == null) driver = FindFirstObjectByType<TrainDriver>(FindObjectsInactive.Include);
            if (scatter == null) scatter = FindFirstObjectByType<EnvironmentScatter>(FindObjectsInactive.Include);

            // 道具审计：地面真值版，不依赖 IsNearAnyTrack 那套谓词
            if (auditInterval > 0f && scatter != null)
            {
                auditTimer += interval;

                if (auditTimer >= auditInterval)
                {
                    auditTimer = 0f;
                    scatter.AuditGroundTruth(3f, 20);
                }
            }

            Sample();

            if (!verbose) return;

            string line = Build();

            if (logOnlyOnChange && line == lastLine) return;

            lastLine = line;
            Debug.Log(line);
        }

        void Sample()
        {
            LiveBranches = 0;
            DeadBranches = 0;
            LiveChunks = 0;
            LiveScatterRoots = 0;

            if (branchManager != null)
            {
                var list = branchManager.Branches;

                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var b = list[i];
                        if (b == null) continue;

                        if (b.Dead) DeadBranches++;
                        else LiveBranches++;

                        if (b.Stream != null && b.Stream.Chunks != null)
                            LiveChunks += b.Stream.Chunks.Count;
                    }
                }
            }

            if (stream != null)
            {
                if (stream.Chunks != null) LiveChunks += stream.Chunks.Count;
                if (stream.LeadInChunks != null) LiveChunks += stream.LeadInChunks.Count;
            }

            // 场景里所有叫 "Scatter" 的根节点
            var all = Resources.FindObjectsOfTypeAll<Transform>();

            for (int i = 0; i < all.Length; i++)
            {
                var t = all[i];
                if (t == null) continue;
                if (t.name != "Scatter") continue;
                if (!t.gameObject.scene.IsValid()) continue;   // 跳过 prefab 资产

                LiveScatterRoots++;
            }

            LiveGameObjects = all.Length;
        }

        string Build()
        {
            var sb = new StringBuilder(320);

            float dist = driver != null ? (float)driver.Distance : 0f;
            sb.Append("[Leak] d=").Append(dist.ToString("F0")).Append("m");
            sb.Append(" fps=").Append(fps.ToString("F0"));
            sb.Append(" | branch live=").Append(LiveBranches);
            sb.Append(" dead=").Append(DeadBranches);
            sb.Append(" | chunks=").Append(LiveChunks);
            sb.Append(" scatter=").Append(LiveScatterRoots);
            sb.Append(" | objs=").Append(LiveGameObjects);

            if (stream != null)
            {
                sb.Append(" | stream head=").Append(stream.HeadDistance.ToString("F0"));
                sb.Append(" arc=").Append(stream.StreamedArcMin.ToString("F0"))
                  .Append("~").Append(stream.StreamedArcMax.ToString("F0"));
            }

            // 每公里增长率
            if (prevDistance >= 0f && dist > prevDistance + 1f)
            {
                float km = (dist - prevDistance) / 1000f;

                sb.Append(" | per km: branch=")
                  .Append(((LiveBranches - prevBranches) / km).ToString("F1"));
                sb.Append(" chunks=")
                  .Append(((LiveChunks - prevChunks) / km).ToString("F1"));
                sb.Append(" scatter=")
                  .Append(((LiveScatterRoots - prevScatters) / km).ToString("F1"));
                sb.Append(" objs=")
                  .Append(((LiveGameObjects - prevObjects) / km).ToString("F0"));
            }

            prevBranches = LiveBranches;
            prevChunks = LiveChunks;
            prevScatters = LiveScatterRoots;
            prevObjects = LiveGameObjects;
            prevDistance = dist;

            return sb.ToString();
        }
    }
}
