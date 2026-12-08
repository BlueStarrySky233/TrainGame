using UnityEngine;

namespace BrokenTracks
{
    /// <summary>
    /// 程序化生成的 Mesh 是运行时资产，销毁 GameObject 不会连带释放，
    /// 所以挂在 chunk 下的网格物体上，由它负责回收。
    /// </summary>
    public class ProceduralTrackMeshHolder : MonoBehaviour
    {
        [System.NonSerialized] public Mesh mesh;

        void OnDestroy()
        {
            if (mesh != null)
            {
                Destroy(mesh);
                mesh = null;
            }
        }
    }
}
