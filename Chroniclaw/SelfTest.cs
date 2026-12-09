using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace Chroniclaw
{
    /// <summary>
    /// 夜间自检：进世界后自动跑一次，把「每条记录通道到底通没通」写成一份人可读的报告，
    /// 作者不用逐项试验，第二天看 Chroniclaws\_夜晚自检.md 即可。
    /// </summary>
    internal static class SelfTest
    {
        static bool _done;
        static float _timer;
        static float _beat;

        /// <summary>诊断开关：Chroniclaws\_diag.on 存在时，每 3 秒往 Player.log 打一行心跳，方便无人值守排查。</summary>
        // 走 Chronicler 的 5 秒缓存版：Tick 每帧都会进来，直接 File.Exists 是每帧一次系统调用
        static bool DiagOn() { return Chronicler.DiagOn(); }

        internal static void Tick(float dt)
        {
            if (_done) return;
            // 只在真正进图后跑：主菜单也会创建 MapBox（名字 WorldBox、年 -1），报告会全 ✗ 误导人
            if (string.IsNullOrEmpty(Chronicler.LineDir)) return;
            if (GameBridge.Year < 0 || string.IsNullOrEmpty(GameBridge.WorldName)) return;

            _timer += dt;

            if (DiagOn())
            {
                _beat += dt;
                if (_beat >= 3f)
                {
                    _beat = 0f;
                    Debug.Log("[Chroniclaw] beat · 第 " + GameBridge.Year + " 年 · 线=" + Path.GetFileName(Chronicler.LineDir) +
                              " · 计时=" + _timer.ToString("0.0") + "s · 钩=" + PowerHook.Hooked +
                              " · 条=" + Chronicler.Entries.Count);
                }
            }

            if (_timer < 8f) return;
            _done = true;
            try { Run(); } catch (Exception e) { Debug.LogWarning("[Chroniclaw] SelfTest: " + e.Message); }
        }

        internal static void Reset() { _done = false; _timer = 0f; }

        internal static void Run()
        {
            string root = Chronicler.RootDir;
            if (string.IsNullOrEmpty(root)) return;
            Directory.CreateDirectory(root);

            StringBuilder sb = new StringBuilder();
            var ci = System.Globalization.CultureInfo.InvariantCulture;

            sb.AppendLine("# Chroniclaw 夜间自检");
            sb.AppendLine();
            sb.AppendLine("- 时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("- 世界：" + GameBridge.WorldName);
            sb.AppendLine("- 年份：" + GameBridge.Year + " / 月：" + GameBridge.Month);
            sb.AppendLine("- 世界线：" + Path.GetFileName(Chronicler.LineDir));
            sb.AppendLine();

            sb.AppendLine("## 通道状态");
            sb.AppendLine();
            sb.AppendLine("| 通道 | 状态 | 数量/说明 |");
            sb.AppendLine("|---|---|---|");
            sb.AppendLine("| 王国差分 | " + Ok(Chronicler.KingdomRows.Count > 0) + " | " + Chronicler.KingdomRows.Count + " 个王国 |");
            sb.AppendLine("| 城市差分 | " + Ok(Chronicler.CityRows.Count > 0) + " | " + Chronicler.CityRows.Count + " 座城 |");
            sb.AppendLine("| 世界法则 | " + Ok(Chronicler.LawCount > 0) + " | " + Chronicler.LawCount + " 条 |");
            sb.AppendLine("| 物种聚合 | " + Ok(Chronicler.SpeciesCount > 0) + " | " + Chronicler.SpeciesCount + " 种 |");
            sb.AppendLine("| 神力钩子 | " + Ok(PowerHook.Hooked > 0) + " | 挂了 " + PowerHook.Hooked + " 个 |");
            sb.AppendLine("| 灾变计数 | " + Ok(true) + " | 爆炸亡 " + GameBridge.StatAuto("deaths_explosion", -1) +
                          " / 火亡 " + GameBridge.StatAuto("deaths_fire", -1) + " |");
            sb.AppendLine("| 纪元 | " + Ok(!string.IsNullOrEmpty(GameBridge.EraId())) + " | " + GameBridge.EraId() + " |");
            if (!string.IsNullOrEmpty(PowerHook.LastError)) sb.AppendLine("| 神力钩错误 | ✗ | " + PowerHook.LastError + " |");
            sb.AppendLine();

            sb.AppendLine("## 活档案（神鉴的来源）");
            sb.AppendLine();
            sb.AppendLine("- 文件：" + Registry.FilePath);
            sb.AppendLine("- 王国 存续 " + Registry.CountOf(Registry.KindKingdom, 0) +
                          " / 已亡 " + Registry.CountOf(Registry.KindKingdom, 1) +
                          " · 城市 存续 " + Registry.CountOf(Registry.KindCity, 0) +
                          " / 已毁 " + Registry.CountOf(Registry.KindCity, 1) +
                          " · 群体 " + Registry.CountOf(Registry.KindGroup, -1) +
                          " · 人物 " + Registry.CountOf(Registry.KindActor, -1));
            sb.AppendLine("- 名人册 " + Chronicler.Bios.Count + " 人 / 受造者 " + Chronicler.Artifacts.Count + " 人");
            sb.AppendLine();
            List<Registry.Row> kr2 = Registry.Rows(Registry.KindKingdom, "", -1);
            for (int i = 0; i < kr2.Count && i < 12; i++)
            {
                Registry.Row r = kr2[i];
                sb.Append("- K ").Append(r.name).Append("　").Append(Registry.StateText(r))
                  .Append("　国教=").Append(r.Get("religion"))
                  .Append("　氏族=").Append(r.Get("clan"))
                  .Append("　城=").Append(r.Num("cities", 0))
                  .AppendLine();
            }
            if (kr2.Count == 0) sb.AppendLine("- (尚无王国条目)");
            sb.AppendLine();

            sb.AppendLine("## 最近 30 条记录");
            sb.AppendLine();
            List<Chronicler.Entry> es = Chronicler.Entries;
            int start = Math.Max(0, es.Count - 30);
            if (es.Count == 0) sb.AppendLine("(无)");
            for (int i = start; i < es.Count; i++)
            {
                Chronicler.Entry en = es[i];
                sb.Append("- [").Append(en.cat).Append("] 第 ").Append(en.year).Append(" 年：").AppendLine(en.text);
            }
            sb.AppendLine();

            sb.AppendLine("## 神力清单（全部 id 与名字）");
            sb.AppendLine();
            List<object> powers = PowerHook.AllPowers();
            sb.AppendLine("共 " + powers.Count + " 个：");
            sb.AppendLine();
            for (int i = 0; i < powers.Count && i < 400; i++)
            {
                object p = powers[i];
                sb.Append("- `").Append(GameBridge.AssetId(p)).Append("` = ")
                  .Append(PowerHook.PowerName(p)).Append("（type=")
                  .Append(GameBridge.Str(p, "type", "?")).Append("）");
                object aid = GameBridge.Call(p, "getActorAssetID");
                if (aid != null && !string.IsNullOrEmpty(aid.ToString()))
                    sb.Append(" 投放物种=").Append(aid);
                sb.AppendLine();
            }
            sb.AppendLine();

            sb.AppendLine("## 物种与数量（前 30）");
            sb.AppendLine();
            Dictionary<string, int> sp = Chronicler.SpeciesSnapshot;
            int k = 0;
            foreach (KeyValuePair<string, int> kv in sp)
            {
                sb.Append("- ").Append(kv.Key).Append(" ×").Append(kv.Value);
                if (Chronicler.IsNotable(kv.Key)) sb.Append("（已投放·记生死）");
                sb.AppendLine();
                if (++k >= 30) break;
            }
            if (k == 0) sb.AppendLine("(空)");
            sb.AppendLine();

            sb.AppendLine("## 世界法则（前 20，含状态）");
            sb.AppendLine();
            System.Collections.IList laws = GameBridge.GetLawList();
            if (laws == null) sb.AppendLine("(取不到)");
            else
            {
                for (int i = 0; i < laws.Count && i < 20; i++)
                {
                    object a = laws[i];
                    sb.Append("- `").Append(GameBridge.AssetId(a)).Append("` = ")
                      .Append(GameBridge.Str(a, "boolVal", "?"))
                      .Append(" / ").Append(Chronicler.LawNamePublic(a))
                      .AppendLine();
                }
            }

            File.WriteAllText(Path.Combine(root, "_夜晚自检.md"), sb.ToString(), new UTF8Encoding(false));
            Debug.Log("[Chroniclaw] 夜间自检已写出");
        }

        static string Ok(bool ok) { return ok ? "✓" : "✗"; }
    }
}
