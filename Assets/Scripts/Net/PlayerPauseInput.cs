using Unity.Netcode;
using UnityEngine;

namespace BrokenTracks.Net
{
    /// <summary>
    /// 暂停开关。
    ///
    /// 单独一个组件，不改任何现有输入处理——Esc 已经被"下车"占用，
    /// 塞进去会打架。键位在这里改。
    ///
    /// 暂停是「所有人一起暂停才停」的：本机按下只把自己那一位置上，
    /// 世界照常跑，直到所有人都置上。想改成"主机说了算"，
    /// 把 TrainNet.ToggleLocalPause 里的服务器分支直接写整个掩码即可。
    /// </summary>
    public class PlayerPauseInput : MonoBehaviour
    {
        [Tooltip("暂停键。Esc 会同时放开光标，方便点 UI")]
        [SerializeField] KeyCode pauseKey = KeyCode.Escape;

        TrainNet net;

        void Update()
        {
            if (Input.GetKeyDown(pauseKey)) Toggle();
        }

        /// <summary>也可以从 UI 按钮调。</summary>
        public void Toggle()
        {
            if (net == null) net = TrainNet.Instance;

            if (net == null || !net.IsActive) return;

            net.ToggleLocalPause();
        }

        public bool IsPaused => net != null && net.IsPaused;
    }
}
