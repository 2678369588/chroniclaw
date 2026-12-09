using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace Chroniclaw
{
    /// <summary>
    /// 内容导出器：把游戏里的神力、法则、物种、纪元、死因、日志键
    /// 全部从运行时倒出来，落成 Chroniclaws\_dump\ 下的文本，供写 AGENTS.md 与后续开发对齐。
    /// 只读，不修改游戏状态。
    /// </summary>
    internal static class GameDumper
    {
        internal static string LastDir = "";
        internal static bool Done;

        internal static void DumpAll()
        {
            try
            {
                string root = string.IsNullOrEmpty(Chronicler.RootDir)
                    ? Path.Combine(Path.GetDirectoryName(Application.dataPath.TrimEnd('\\', '/')), "Chroniclaws")
                    : Chronicler.RootDir;
                string dir = Path.Combine(root, "_dump");
                Directory.CreateDirectory(dir);
                LastDir = dir;

                Write(dir, "01_神力.txt", DumpPowers());                Write(dir, "02_法则.txt", DumpLaws());
                Write(dir, "03_物种.txt", DumpSpecies());
                Write(dir, "04_纪元.txt", DumpEras());
                Write(dir, "05_死因.txt", DumpDeathTypes());
                Write(dir, "06_日志键.txt", DumpLogKeys());
                Write(dir, "07_路径说明.txt", DumpPaths());
                Write(dir, "00_诊断.txt", DumpDiag());

                Done = true;
                UnityEngine.Debug.Log("[Chroniclaw] 内容清单已导出 -> " + dir);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogError("[Chroniclaw] Dump: " + e);
            }
        }

        static void Write(string dir, string name, string content)
        {
            try { File.WriteAllText(Path.Combine(dir, name), content, new UTF8Encoding(false)); }
            catch (Exception e) { UnityEngine.Debug.LogWarning("[Chroniclaw] write " + name + ": " + e.Message); }
        }

        // ---------- 公共 ----------

        static object AssetManagerInstance()
        {
            Type t = FindType("AssetManager");
            if (t == null) return null;
            string[] names = { "_instance", "instance" };
            for (int i = 0; i < names.Length; i++)
            {
                FieldInfo f = t.GetField(names[i], BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (f != null)
                {
                    object v = f.GetValue(null);
                    if (v != null) return v;
                }
            }
            PropertyInfo p = t.GetProperty("instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (p != null) return p.GetValue(null, null);
            return null;
        }

        static Type FindType(string name)
        {
            try
            {
                Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < asms.Length; i++)
                {
                    Type t = asms[i].GetType(name, false);
                    if (t != null) return t;
                }
            }
            catch { }
            return null;
        }

        static IList LibraryList(string field)
        {
            try
            {
                object am = AssetManagerInstance();
                if (am == null) return null;
                object lib = GameBridge.Get(am, field);
                if (lib == null) return null;
                object l = GameBridge.Get(lib, "list");
                IList list = l as IList;
                if (list != null && list.Count > 0) return list;
                IDictionary d = GameBridge.Get(lib, "dict") as IDictionary;
                if (d != null)
                {
                    List<object> vals = new List<object>();
                    foreach (object v in d.Values) vals.Add(v);
                    return vals;
                }
                return list;
            }
            catch { return null; }
        }

        static string NameOf(object asset)
        {
            if (asset == null) return "";
            object v = GameBridge.Call(asset, "getTranslatedName");
            if (v != null && !string.IsNullOrEmpty(v.ToString())) return v.ToString();
            v = GameBridge.Call(asset, "getLocalizedName");
            if (v != null && !string.IsNullOrEmpty(v.ToString())) return v.ToString();
            v = GameBridge.Call(asset, "getLocaleID");
            if (v != null)
            {
                string s = GameBridge.LocText(v.ToString());
                if (!string.IsNullOrEmpty(s)) return s;
            }
            return GameBridge.Str(asset, "name", "");
        }

        // ---------- 各类清单 ----------

        static string DumpPowers()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# 神力（GodPower 静态分页表 + 画布表）");
            sb.AppendLine("# 字段：id | 中文名 | type | 需付费");
            List<object> list = PowerHook.AllPowers();
            if (list.Count == 0) { sb.AppendLine("(取不到神力清单)"); return sb.ToString(); }

            // 按 type 分组，方便看哪些是「点一下」、哪些是画笔
            Dictionary<string, List<string>> groups = new Dictionary<string, List<string>>();
            for (int i = 0; i < list.Count; i++)
            {
                object p = list[i];
                if (p == null) continue;
                string id = GameBridge.AssetId(p);
                string type = GameBridge.Str(p, "type", "?");
                string prem = GameBridge.Str(p, "requires_premium", "False");
                string line = id + " | " + NameOf(p) + " | " + type + " | " + (prem == "True" ? "付费" : "");

                List<string> bucket;
                if (!groups.TryGetValue(type, out bucket)) { bucket = new List<string>(); groups[type] = bucket; }
                bucket.Add(line);
            }

            foreach (KeyValuePair<string, List<string>> kv in groups)
            {
                sb.AppendLine();
                sb.AppendLine("[type = " + kv.Key + "]");
                for (int i = 0; i < kv.Value.Count; i++) sb.AppendLine(kv.Value[i]);
            }
            sb.AppendLine();
            sb.AppendLine("# 共 " + list.Count + " 项");
            return sb.ToString();
        }

        static string DumpLaws()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# 世界法则（MapBox.instance.world_laws）");
            sb.AppendLine("# 字段：id | 中文名 | 当前开启 | 可关闭");
            IList list = GameBridge.GetLawList();
            if (list == null) { sb.AppendLine("(取不到 world_laws)"); return sb.ToString(); }

            for (int i = 0; i < list.Count; i++)
            {
                object a = list[i];
                if (a == null) continue;
                string id = GameBridge.AssetId(a);
                string nm = GameBridge.LocText("world_law_" + id);
                if (string.IsNullOrEmpty(nm)) nm = GameBridge.LocText(id);
                if (string.IsNullOrEmpty(nm)) nm = id;
                string on = GameBridge.Str(a, "boolVal", "?");
                sb.AppendLine(id + " | " + nm + " | " + on + " | " + GameBridge.Str(a, "stringVal", ""));
            }
            sb.AppendLine();
            sb.AppendLine("# 共 " + list.Count + " 项");
            return sb.ToString();
        }

        /// <summary>从在场单位里收集不重复的物种资产。</summary>
        static IList SpeciesFromUnits()
        {
            try
            {
                IList units = GameBridge.GetUnitList();
                if (units == null) return null;
                List<object> result = new List<object>();
                Dictionary<string, bool> seen = new Dictionary<string, bool>();
                for (int i = 0; i < units.Count; i++)
                {
                    object u = units[i];
                    if (u == null) continue;
                    object a = GameBridge.Get(u, "asset");
                    if (a == null) continue;
                    string id = GameBridge.AssetId(a);
                    if (string.IsNullOrEmpty(id) || seen.ContainsKey(id)) continue;
                    seen[id] = true;
                    result.Add(a);
                }
                return result;
            }
            catch { return null; }
        }

        static string DumpSpecies()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# 物种（AssetManager.actor_library）");
            sb.AppendLine("# 第一段：id | 中文名 | 死因相关字段");
            IList list = LibraryList("actor_library");
            if (list == null)
            {
                // 退路：从当前存在的单位里收集物种资产（拿不到全量，但能看到在世的）
                sb.AppendLine("(actor_library 取不到，改从在场单位收集物种)");
                list = SpeciesFromUnits();
            }
            if (list == null) { sb.AppendLine("(仍取不到)"); return sb.ToString(); }

            for (int i = 0; i < list.Count; i++)
            {
                object a = list[i];
                if (a == null) continue;
                string id = GameBridge.AssetId(a);
                string flags = DeathFlags(a);
                sb.AppendLine(id + " | " + NameOf(a) + " | " + flags);
            }
            sb.AppendLine();
            sb.AppendLine("# 共 " + list.Count + " 种");
            return sb.ToString();
        }

        /// <summary>把物种上「死亡时会引发什么」的字段全列出来（蟹斯拉死→核爆就在这些字段里）。</summary>
        static string DeathFlags(object asset)
        {
            StringBuilder sb = new StringBuilder();
            try
            {
                Type t = asset.GetType();
                FieldInfo[] fs = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                for (int i = 0; i < fs.Length; i++)
                {
                    string n = fs[i].Name.ToLowerInvariant();
                    if (!(n.Contains("explo") || n.Contains("nuke") || n.Contains("bomb") ||
                          n.Contains("nuclear") || n.Contains("death") || n.Contains("die") ||
                          n.Contains("corpse") || n.Contains("boom"))) continue;
                    object v = null;
                    try { v = fs[i].GetValue(asset); } catch { }
                    string s = v == null ? "null" : v.ToString();
                    if (s == "False" || s == "0" || s == "null" || s == "") continue;
                    if (sb.Length > 0) sb.Append("; ");
                    sb.Append(fs[i].Name).Append("=").Append(s);
                }
            }
            catch { }
            return sb.ToString();
        }

        static string DumpEras()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# 纪元（MapStats.world_ages_slots 的 id + 本地化猜测）");
            IList list = null;
            try
            {
                object stats = GameBridge.Get(GameBridge.MapBox(), "map_stats");
                if (stats != null) list = GameBridge.Get(stats, "world_ages_slots") as IList;
            }
            catch { }

            if (list == null)
            {
                sb.AppendLine("(取不到 world_ages_slots)");
                return sb.ToString();
            }

            for (int i = 0; i < list.Count; i++)
            {
                object v = list[i];
                if (v == null) continue;
                string id = v.ToString();
                string name = GameBridge.LocText("world_age_" + id);
                if (string.IsNullOrEmpty(name)) name = GameBridge.LocText("age_" + id);
                if (string.IsNullOrEmpty(name)) name = GameBridge.LocText(id);
                sb.AppendLine(i + " | " + id + " | " + name);
            }
            sb.AppendLine();
            sb.AppendLine("# 共 " + list.Count + " 个槽位");
            return sb.ToString();
        }

        static string DumpDeathTypes()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# MapStats 里所有 deaths_* 自动属性（史书可用的死因分项）");
            try
            {
                Type t = FindType("MapStats");
                if (t != null)
                {
                    MethodInfo[] ms = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    for (int i = 0; i < ms.Length; i++)
                    {
                        string n = ms[i].Name;
                        if (n.StartsWith("get_deaths") && ms[i].GetParameters().Length == 0)
                            sb.AppendLine("- " + n.Substring(4));
                    }
                }
            }
            catch (Exception e) { sb.AppendLine("(异常: " + e.Message + ")"); }
            return sb.ToString();
        }

        static string DumpLogKeys()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# 世界日志键（AssetManager.world_log_library 字段名）");
            try
            {
                object am = AssetManagerInstance();
                object lib = am == null ? null : GameBridge.Get(am, "world_log_library");
                if (lib != null)
                {
                    Type t = lib.GetType();
                    FieldInfo[] fs = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    for (int i = 0; i < fs.Length; i++)
                    {
                        object v = null;
                        try { v = fs[i].GetValue(lib); } catch { }
                        if (v == null) continue;
                        sb.AppendLine("- " + fs[i].Name);
                    }
                }
                else sb.AppendLine("(取不到 world_log_library)");
            }
            catch (Exception e) { sb.AppendLine("(异常: " + e.Message + ")"); }
            return sb.ToString();
        }

        /// <summary>诊断：把关键对象的真实类型与字段值倒出来，用来定位「为什么取不到」。</summary>
        static string DumpDiag()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# 诊断（一次看清容器与字段真身）");
            sb.AppendLine();

            object am = AssetManagerInstance();
            sb.AppendLine("AssetManager 实例: " + (am == null ? "null" : am.GetType().FullName));

            if (am != null)
            {
                string[] libs = { "powers", "actor_library", "world_laws_library", "world_log_library", "power_tab_library" };
                for (int i = 0; i < libs.Length; i++)
                {
                    object lib = GameBridge.Get(am, libs[i]);
                    sb.Append("  .").Append(libs[i]).Append(" = ").Append(lib == null ? "null" : lib.GetType().Name);
                    if (lib != null)
                    {
                        IList l = GameBridge.Get(lib, "list") as IList;
                        IDictionary d = GameBridge.Get(lib, "dict") as IDictionary;
                        sb.Append("  list=").Append(l == null ? "null" : l.Count.ToString())
                          .Append(" dict=").Append(d == null ? "null" : d.Count.ToString());
                    }
                    sb.AppendLine();
                }
            }

            // 第一个神力的全部字段
            List<object> powers = PowerHook.AllPowers();
            sb.AppendLine();
            sb.AppendLine("神力数量: " + powers.Count);
            if (powers.Count > 0) DumpObject(sb, "第一个神力", powers[0]);

            // 第一条法则
            IList laws = GameBridge.GetLawList();
            sb.AppendLine();
            sb.AppendLine("法则数量: " + (laws == null ? "null" : laws.Count.ToString()));
            if (laws != null && laws.Count > 0) DumpObject(sb, "第一条法则", laws[0]);

            // 第一个单位及其物种资产（蟹斯拉类看这里）
            try
            {
                IList units = GameBridge.GetUnitList();
                sb.AppendLine();
                sb.AppendLine("单位数量: " + (units == null ? "null" : units.Count.ToString()));
                if (units != null && units.Count > 0)
                {
                    object u = units[0];
                    object asset = GameBridge.Get(u, "asset");
                    DumpObject(sb, "第一个单位的物种资产", asset);
                }
            }
            catch (Exception e) { sb.AppendLine("单位诊断异常: " + e.Message); }

            return sb.ToString();
        }

        static void DumpObject(StringBuilder sb, string title, object o)
        {
            if (o == null) { sb.AppendLine(title + ": null"); return; }
            sb.AppendLine("—— " + title + "（" + o.GetType().FullName + "）——");
            Type t = o.GetType();
            int n = 0;
            while (t != null && n < 3)
            {
                FieldInfo[] fs = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
                for (int i = 0; i < fs.Length && i < 90; i++)
                {
                    if (!(fs[i].IsPublic || fs[i].Name.Contains("id") || fs[i].Name.Contains("name"))) continue;
                    object v = null;
                    try { v = fs[i].GetValue(fs[i].IsStatic ? null : o); } catch { }
                    string s = v == null ? "null" : v.ToString();
                    if (s.Length > 60) s = s.Substring(0, 60) + "…";
                    sb.Append("   ").Append(fs[i].Name).Append(" = ").Append(s).AppendLine();
                }
                t = t.BaseType;
                n++;
            }
        }

        static string DumpPaths()        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# 反射路径备忘（实测，勿再猜）");
            sb.AppendLine("AssetManager.instance.powers                → AssetLibrary<GodPower>.list");
            sb.AppendLine("AssetManager.instance.actor_library         → AssetLibrary<ActorAsset>.list");
            sb.AppendLine("MapBox.instance.world_laws                  → WorldLaws.list / WorldLaws.dict");
            sb.AppendLine("MapBox.instance.era_manager.getCurrentAge() → WorldAgeAsset");
            sb.AppendLine("MapBox.instance.kingdoms                    → KingdomManager.list");
            sb.AppendLine("MapBox.instance.cities                      → CityManager.list");
            sb.AppendLine("MapBox.instance.wars                        → WarManager.list");
            sb.AppendLine("MapBox.instance.units_only_alive            → List<Actor>");
            sb.AppendLine("MapBox.instance.map_stats.history_current_year / _last_month / world_age_id / life_dna");
            sb.AppendLine("名字：getMetaData().name（BaseSystemData）；Species 名：ActorAsset.getLocalizedName()");
            sb.AppendLine("法则开关：WorldLawAsset.isEnabledRaw()（isEnabled 走缓存会滞后）");
            sb.AppendLine("死因计数：MapStats 的自动属性 get_deaths_xxx / <deaths_xxx>k__BackingField（不是普通字段）");
            sb.AppendLine("坑：Property 元数据被混淆剥掉，GetProperty 全空，必须走 get_xxx 方法");
            return sb.ToString();
        }
    }
}
