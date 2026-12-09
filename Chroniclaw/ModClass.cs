using System;
using NeoModLoader.api;
using UnityEngine;

namespace Chroniclaw
{
    /// <summary>
    /// NML 入口。NML 扫描本程序集，寻找 BasicMod&lt;T&gt; 的子类并实例化。
    /// BasicMod&lt;T&gt; 虽自身是 MonoBehaviour，但可能挂在未激活对象上，
    /// 所以自建独立常驻对象来跑 Update/OnGUI，避免「加载了却没反应」。
    /// </summary>
    public class ModClass : BasicMod<ModClass>
    {
        protected override void OnModLoad()
        {
            try
            {
                LogInfo("Chroniclaw 史钳 · 世界编年史 v0.1 载入");

                if (ChroniclawHost.Instance == null)
                {
                    GameObject host = new GameObject("ChroniclawHost");
                    UnityEngine.Object.DontDestroyOnLoad(host);
                    host.AddComponent<ChroniclawHost>();
                    LogInfo("独立宿主已建立。");
                }
                else LogInfo("宿主已存在，跳过重复创建。");

                LogInfo("进入地图后按 F9 打开编年史窗口（世界载入后也会自动弹一次）。");
            }
            catch (Exception e)
            {
                LogError("载入失败：" + e);
            }
        }
    }
}
