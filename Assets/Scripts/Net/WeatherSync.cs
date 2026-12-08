using System.Reflection;
using Unity.Netcode;
using UnityEngine;

namespace BrokenTracks.Net
{
    /// <summary>
    /// 昼夜和天气同步。
    ///
    /// 这套系统来自第三方资产（TimeOfDay&amp;WeatherSystem），内部自行推进时间、
    /// 自行随机切天气。同步的做法是：
    ///
    ///   服务器  —— 什么都不改，照常自己跑，周期性把当前时间和天气广播出去
    ///   客户端  —— 停掉本地时间推进（倍率设 0）、关掉随机天气，
    ///              完全跟随服务器下发的值
    ///
    /// 单人模式下 NetworkManager 不监听，两边都不做任何事，行为完全不变。
    ///
    /// 时间字段 _fCurrentTimeOfDay 是私有的，只能反射写。这是唯一一处碰第三方内部，
    /// 因为它没有提供 setter，而把它设成 0 会顺带清掉天数计数等状态。
    /// </summary>
    [DefaultExecutionOrder(50)]
    public class WeatherSync : MonoBehaviour
    {
        [Tooltip("服务器多久广播一次时间和天气（秒）")]
        [SerializeField] float sendInterval = 1f;

        const string Message = "bt.weather";

        ToD_Base tod;
        Weather_Controller weatherCtrl;

        bool isServer;
        bool isClientOnly;

        float timer;

        static readonly FieldInfo TimeOfDayField = typeof(ToD_Base).GetField(
            "_fCurrentTimeOfDay",
            BindingFlags.NonPublic | BindingFlags.Instance);

        void Start()
        {
            ResolveRefs();

            RefreshRole();

            Register();

            Debug.Log($"[WeatherSync] server={isServer} client={isClientOnly} " +
                      $"tod={(tod != null ? "有" : "无")} " +
                      $"weather={(weatherCtrl != null ? "有" : "无")}");
        }

        void ResolveRefs()
        {
            if (tod == null) tod = FindFirstObjectByType<ToD_Base>();
            if (weatherCtrl == null) weatherCtrl = FindFirstObjectByType<Weather_Controller>();
        }

        /// <summary>
        /// 每帧重算角色，并把客户端该关的东西关掉。
        ///
        /// 只在 Start 里判断一次是不够的：客户端的场景可能在连接还没完全
        /// 建立时就加载了，那时 IsListening 还是 false，会被当成「没联网」，
        /// 于是本地随机天气没被关掉——客户端自己换天气，主机那边什么都不知道。
        /// 这里做成幂等的，什么时候角色变了都能纠正过来。
        /// </summary>
        void RefreshRole()
        {
            var nm = NetworkManager.Singleton;

            bool networked = nm != null && nm.IsListening;

            isServer = networked && nm.IsServer;
            isClientOnly = networked && nm.IsClient && !nm.IsServer;

            if (!isClientOnly) return;

            if (tod != null && !Mathf.Approximately(tod.GetSet_fTimeMultiplier, 0f))
            {
                tod.GetSet_fTimeMultiplier = 0f;

                Debug.Log("[WeatherSync] 客户端：已停止本地时间推进");
            }

            if (weatherCtrl != null && weatherCtrl.GetSet_bUseRandomWeather)
            {
                weatherCtrl.GetSet_bUseRandomWeather = false;

                Debug.Log("[WeatherSync] 客户端：已关闭本地随机天气，改为跟随主机");
            }
        }

        void OnDestroy() => Unregister();

        void Register()
        {
            var cm = NetworkManager.Singleton != null
                ? NetworkManager.Singleton.CustomMessagingManager
                : null;

            if (cm == null) return;

            cm.UnregisterNamedMessageHandler(Message);
            cm.RegisterNamedMessageHandler(Message, OnWeatherMessage);
        }

        void Unregister()
        {
            var cm = NetworkManager.Singleton != null
                ? NetworkManager.Singleton.CustomMessagingManager
                : null;

            if (cm == null) return;

            cm.UnregisterNamedMessageHandler(Message);
        }

        void Update()
        {
            ResolveRefs();
            RefreshRole();

            if (!isServer) return;

            WatchServerWeather();

            timer -= Time.deltaTime;

            if (timer > 0f) return;

            timer = Mathf.Max(0.1f, sendInterval);

            Broadcast();
        }

        int lastServerWeather = -1;

        /// <summary>
        /// 主机自己换了天气就打一行。没有这行的话，出现「客户端变了主机没变」时，
        /// 分不清是主机真的没换，还是换了自己没注意到。
        /// </summary>
        void WatchServerWeather()
        {
            if (weatherCtrl == null) return;

            int current = (int)weatherCtrl.en_CurrWeather;

            if (current == lastServerWeather) return;

            if (lastServerWeather >= 0)
            {
                Debug.Log($"[WeatherSync] 主机天气变化 " +
                          $"{(Weather_Controller.WeatherType)lastServerWeather} → " +
                          $"{(Weather_Controller.WeatherType)current}");
            }

            lastServerWeather = current;
        }

        void Broadcast()
        {
            var nm = NetworkManager.Singleton;
            if (nm == null) return;

            var cm = nm.CustomMessagingManager;
            if (cm == null) return;

            float time01 = tod != null ? tod.Get_fCurrentTimeOfDay : 0f;
            int weatherType = weatherCtrl != null ? (int)weatherCtrl.en_CurrWeather : 0;

            var ids = nm.ConnectedClientsIds;

            for (int i = 0; i < ids.Count; i++)
            {
                ulong target = ids[i];

                // 单人主机时这里只有一个自己，循环什么都不做
                if (target == nm.LocalClientId) continue;

                using (var w = new FastBufferWriter(16, Unity.Collections.Allocator.Temp))
                {
                    w.WriteValueSafe(time01);
                    w.WriteValueSafe(weatherType);

                    cm.SendNamedMessage(Message, target, w, NetworkDelivery.ReliableSequenced);
                }
            }
        }

        void OnWeatherMessage(ulong senderClientId, FastBufferReader reader)
        {
            reader.ReadValueSafe(out float time01);
            reader.ReadValueSafe(out int weatherType);

            if (!isClientOnly) return;

            ApplyTime(time01);
            ApplyWeather(weatherType);
        }

        /// <summary>
        /// 直接把时间写进去。时间推进很慢（一天几百秒），
        /// 每秒一次的采样之间直接赋值看不出跳变，不需要插值。
        /// </summary>
        void ApplyTime(float time01)
        {
            if (tod == null || TimeOfDayField == null) return;

            float clamped = Mathf.Repeat(time01, 1f);

            float current = tod.Get_fCurrentTimeOfDay;

            // 差得太小就不写，省得每帧都触发太阳重算
            if (Mathf.Abs(clamped - current) < 0.00001f) return;

            TimeOfDayField.SetValue(tod, clamped);
        }

        /// <summary>
        /// 切换天气。走资产自带的调试入口，这样云、雨、雪、雷、
        /// 雾色和光照都会跟着一起过渡，不会只改一个枚举值而不生效。
        /// </summary>
        void ApplyWeather(int weatherType)
        {
            if (weatherCtrl == null) return;

            // 0 是 RANDOM 指令，不是一种天气；范围外的也直接忽略
            const int Random = 0;
            int max = (int)Weather_Controller.WeatherType.NUMBEROFWEATHERTYPES;

            if (weatherType <= Random || weatherType >= max) return;

            if ((int)weatherCtrl.en_CurrWeather == weatherType) return;

            Debug.Log($"[WeatherSync] 跟随主机切换天气 {weatherCtrl.en_CurrWeather} → " +
                      $"{(Weather_Controller.WeatherType)weatherType}");

            weatherCtrl.UseWeatherTypeDebug(weatherType);
        }

        /// <summary>
        /// 让服务器立刻换成下一个天气并同步给客户端。
        ///
        /// 默认配置下天气每 10~20 天才换一次（一天 1200 秒，相当于现实时间
        /// 三个多到六个多小时），等一小会儿是看不到变化的。这个入口
        /// 不绑按键，需要时从代码或 Inspector 的组件菜单调用即可。
        /// </summary>
        [ContextMenu("强制换下一个天气")]
        public void ForceNextWeather()
        {
            if (weatherCtrl == null) return;

            int current = (int)weatherCtrl.en_CurrWeather;
            int max = (int)Weather_Controller.WeatherType.NUMBEROFWEATHERTYPES;

            // 在 1..max-1 之间循环，跳过 0（那是 RANDOM 指令）
            int next = current + 1;

            if (next <= 0 || next >= max) next = 1;

            Debug.Log($"[WeatherSync] 强制切换天气 → {(Weather_Controller.WeatherType)next}");

            weatherCtrl.UseWeatherTypeDebug(next);
        }
    }
}
