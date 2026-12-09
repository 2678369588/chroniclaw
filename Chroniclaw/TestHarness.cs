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
    /// 无人值守验证用的「试验台」。默认完全不生效；只有 Chroniclaws\_diag.on 存在时，
    /// 按 F8 才会反射调用指定神力，用来验证掉落物/物种死亡等平时要点鼠标才能触发的通道。
    /// </summary>
    internal static class TestHarness
    {
        static string DiagPath
        {
            get
            {
                string root = Chronicler.RootDir;
                return string.IsNullOrEmpty(root) ? null : Path.Combine(root, "_diag.on");
            }
        }

        internal static void Run()
        {
            string p = DiagPath;
            if (p == null || !File.Exists(p)) return;

            Debug.Log("[Chroniclaw] harness: 开始");
            // 临时诊断：放 _backfill_test.on 后按 F8，只跑首次补录并立刻返回。
            if (!string.IsNullOrEmpty(Chronicler.RootDir))
            {
                if (File.Exists(Path.Combine(Chronicler.RootDir, "_disaster_test.on")))
                    Chronicler.SetCfg("power_death_threshold", "1", false);   // 只为诊断，降低阈值后照常投放神力
                if (File.Exists(Path.Combine(Chronicler.RootDir, "_deepdump.on")))
                {
                    DumpDeep();
                    Debug.Log("[Chroniclaw] harness: 深读诊断结束");
                    return;
                }
                if (File.Exists(Path.Combine(Chronicler.RootDir, "_backfill_test.on")))
                {
                    Chronicler.Backfill();
                    Debug.Log("[Chroniclaw] harness: 补录诊断结束");
                    return;
                }
                if (File.Exists(Path.Combine(Chronicler.RootDir, "_snapshot_test.on")))
                {
                    Chronicler.TestSnapshot();
                    Debug.Log("[Chroniclaw] harness: 快照诊断结束");
                    return;
                }
                if (File.Exists(Path.Combine(Chronicler.RootDir, "_export_test.on")))
                {
                    Chronicler.ExportCurrent();
                    Debug.Log("[Chroniclaw] harness: 导出诊断结束");
                    return;
                }
                if (File.Exists(Path.Combine(Chronicler.RootDir, "_discard_test.on")))
                {
                    string orig = Chronicler.WorldDir;
                    string test = Path.Combine(Chronicler.RootDir, "_testdiscard_" + DateTime.Now.ToString("HHmmss"));
                    Directory.CreateDirectory(Path.Combine(test, "line_01"));
                    File.WriteAllText(Path.Combine(test, "line_01", "events.jsonl"), "{}\n");
                    System.Reflection.FieldInfo wf = typeof(Chronicler).GetField("WorldDir",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    wf.SetValue(null, test);
                    Chronicler.DiscardCurrent(); Chronicler.DiscardCurrent(); Chronicler.DiscardCurrent();
                    wf.SetValue(null, orig);
                    Debug.Log("[Chroniclaw] harness: 抹除诊断结束");
                    return;
                }
                if (File.Exists(Path.Combine(Chronicler.RootDir, "_archive_test.on")))
                {
                    // 只拿一个临时假世界测目录移动，绝不碰作者的真实世界目录
                    string orig = Chronicler.WorldDir;
                    string test = Path.Combine(Chronicler.RootDir, "_testworld_" + DateTime.Now.ToString("HHmmss"));
                    Directory.CreateDirectory(Path.Combine(test, "line_01"));
                    File.WriteAllText(Path.Combine(test, "line_01", "events.jsonl"), "{}\n");
                    System.Reflection.FieldInfo wf = typeof(Chronicler).GetField("WorldDir",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    wf.SetValue(null, test);
                    Chronicler.ArchiveCurrent();
                    wf.SetValue(null, test);
                    Chronicler.DiscardCurrent(); Chronicler.DiscardCurrent(); Chronicler.DiscardCurrent();
                    wf.SetValue(null, orig);
                    Debug.Log("[Chroniclaw] harness: 归档/抹除诊断结束");
                    return;
                }
            }
            object box = GameBridge.MapBox();
            if (box == null) { Debug.LogWarning("[Chroniclaw] harness: MapBox 为空"); return; }

            object tile = FindPopulatedTile();
            if (tile == null) tile = FindTile(box);
            if (tile == null) { Debug.LogWarning("[Chroniclaw] harness: 取不到 WorldTile"); return; }
            Debug.Log("[Chroniclaw] harness: tile=" + tile.GetType().FullName + " @ " +
                      GameBridge.Str(tile, "x", "?") + "," + GameBridge.Str(tile, "y", "?"));
            if (!string.IsNullOrEmpty(Chronicler.RootDir) &&
                File.Exists(Path.Combine(Chronicler.RootDir, "_disaster_test.on")))
            {
                TestPower(box, tile, "antimatter_bomb");
                TestPower(box, tile, "atomic_bomb");
            }
            try
            {
                foreach (FieldInfo f in tile.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    if (f.Name.IndexOf("type", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        f.Name.IndexOf("biome", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        f.Name.IndexOf("ground", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        f.Name.IndexOf("water", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        object v = f.GetValue(tile);
                        Debug.Log("[Chroniclaw] harness:   tile." + f.Name + "=" + (v == null ? "null" : v.ToString()));
                    }
            }
            catch { }

            // DumpUnitProbe 已完成使命（字段读口全部摸清），摘除以免异常中断后续测试
            // DumpUnitProbe();

            // 赐名验证：取第一只单位，读真名 → 没有就 generateNewName → 再读
            try
            {
                IList units = GameBridge.GetUnitList();
                Debug.Log("[Chroniclaw] harness: 单位数=" + (units == null ? -1 : units.Count));
                if (units != null && units.Count > 0)
                {
                    // 前 4 只：有真名的只读；没名字的调 EnsureName 实测 generateNewName
                    System.Reflection.MethodInfo rn = typeof(Chronicler).GetMethod("ActorRealName",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    System.Reflection.MethodInfo en = typeof(Chronicler).GetMethod("EnsureName",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    for (int i = 0; i < units.Count && i < 4; i++)
                    {
                        object ui = units[i];
                        string before = rn.Invoke(null, new object[] { ui }) as string;
                        string after = before;
                        if (string.IsNullOrEmpty(before)) after = en.Invoke(null, new object[] { ui }) as string;
                        Debug.Log("[Chroniclaw] harness: 单位" + i + " 真名=[" + before + "] 赐名后=[" + after + "]");
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness: 赐名测试失败 " + e.Message); }

            DumpMetaObjects();

            // 作弊入口普查：四个 Manager 的方法列表（找创建宗教/文化/语言/氏族的 API）
            DumpManagerMethods("religion", "ReligionManager");
            DumpManagerMethods("culture", "CultureManager");
            DumpManagerMethods("language", "LanguageManager");
            DumpManagerMethods("clan", "ClanManager");

            // 作弊创建：给第一只单位直接建宗教/文化/语言/氏族，并实拍新对象结构
            CheatCreateGroups();

            Debug.Log("[Chroniclaw] harness: 结束");
        }

        static void CheatCreateGroups()
        {
            try
            {
                IList units = GameBridge.GetUnitList();
                if (units == null || units.Count == 0) { Debug.LogWarning("[Chroniclaw] harness cheat: 无单位"); return; }
                object u = null;
                for (int i = 0; i < units.Count; i++) { if (units[i] != null) { u = units[i]; break; } }
                if (u == null) return;
                string[][] pairs = new string[][]
                {
                    new string[] { "ReligionManager", "newReligion", "religion" },
                    new string[] { "CultureManager", "newCulture", "culture" },
                    new string[] { "LanguageManager", "newLanguage", "language" },
                    new string[] { "ClanManager", "newClan", "clan" },
                };
                foreach (string[] pr in pairs)
                {
                    try
                    {
                        Type t = GameBridge.FindTypePublic(pr[0]);
                        if (t == null) continue;
                        object mgr = null;
                        // manager 实例：找 MapBox 上的字段
                        object box = GameBridge.MapBox();
                        foreach (FieldInfo f in box.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                            if (f.FieldType == t) { mgr = f.GetValue(box); break; }
                        if (mgr == null) { Debug.LogWarning("[Chroniclaw] harness cheat: " + pr[0] + " 实例找不到"); continue; }
                        // 只在列表为空时创建，避免反复 F8 堆垃圾群体
                        FieldInfo lf = t.GetField("list", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (lf != null)
                        {
                            IEnumerable ex = lf.GetValue(mgr) as IEnumerable;
                            int c = 0; if (ex != null) foreach (object x in ex) c++;
                            if (c > 0) { Debug.Log("[Chroniclaw] harness cheat: " + pr[2] + " 已存在 " + c + " 个，跳过"); continue; }
                        }
                        MethodInfo m = t.GetMethod(pr[1], BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (m == null) { Debug.LogWarning("[Chroniclaw] harness cheat: 方法 " + pr[1] + " 找不到"); continue; }
                        object created = null;
                        try { created = m.Invoke(mgr, new object[] { u, false }); }
                        catch { created = m.Invoke(mgr, new object[] { u, true }); }
                        Debug.Log("[Chroniclaw] harness cheat: " + pr[2] + " 创建=" + (created == null ? "null" : "OK"));
                        if (created != null) DumpOneMeta(pr[2], created);
                    }
                    catch (Exception ce) { Debug.LogWarning("[Chroniclaw] harness cheat " + pr[2] + " " + ce.Message); }
                }
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness cheat 总失败 " + e.Message); }
        }

        static void DumpManagerMethods(string kind, string typeName)
        {
            try
            {
                Type t = GameBridge.FindTypePublic(typeName);
                if (t == null) { Debug.LogWarning("[Chroniclaw] harness " + kind + " 类型找不到"); return; }
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                {
                    if (m.IsSpecialName) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length > 3) continue;
                    string sig = typeName + "." + m.Name + "(" + string.Join(",", Array.ConvertAll(ps, p => p.ParameterType.Name)) + ")";
                    Debug.Log("[Chroniclaw] harness " + kind + " M " + sig + " -> " + m.ReturnType.Name);
                }
                foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                    Debug.Log("[Chroniclaw] harness " + kind + " SF " + f.FieldType.Name + " " + f.Name);
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness " + kind + " 方法普查失败 " + e.Message); }
        }

        /// <summary>群体对象（宗教/文化/语言/氏族）结构实拍：字段、特质集合、名字来源全dump。</summary>
        static void DumpMetaObjects()
        {
            object box = GameBridge.MapBox();
            if (box == null) { Debug.LogWarning("[Chroniclaw] harness: MapBox null"); return; }
            string[] kinds = { "religion", "culture", "language", "clan" };
            try
            {
                foreach (FieldInfo f in box.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    string ft = f.FieldType.Name.ToLowerInvariant();
                    string kind = "";
                    foreach (string k in kinds) if (ft.Contains(k)) { kind = k; break; }
                    if (kind.Length == 0) continue;
                    // Manager 解包：真列表在 .list
                    object mgr = f.GetValue(box);
                    if (mgr == null) continue;
                    IEnumerable coll = null;
                    try
                    {
                        if (mgr.GetType().Name.EndsWith("Manager"))
                        {
                            FieldInfo lf = mgr.GetType().GetField("list", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                            if (lf != null) coll = lf.GetValue(mgr) as IEnumerable;
                        }
                        if (coll == null) coll = mgr as IEnumerable;
                    }
                    catch { continue; }
                    if (coll == null) { Debug.Log("[Chroniclaw] harness " + kind + " 集合=" + f.Name + " null"); continue; }
                    object first = null;
                    int count = 0;
                    foreach (object it in coll) { count++; if (first == null) first = it; }
                    Debug.Log("[Chroniclaw] harness " + kind + " 集合=" + f.Name + " 类型=" + f.FieldType.Name + " 数量=" + count);
                    if (first == null) { DumpOneMeta(kind + "-manager", mgr); continue; }
                    DumpOneMeta(kind, first);
                }
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness meta " + e.Message); }
        }

        /// <summary>深读诊断：验证「包装对象 → data」这条读口（社会字段全在 XxxData 上），
        /// 顺带确认 PlayerControl 的 UI 拦截字段还在。</summary>
        static void DumpDeep()
        {
            try
            {
                IList ks = GameBridge.GetList("kingdoms", "Kingdom");
                Debug.Log("[Chroniclaw] deep: kingdoms=" + (ks == null ? -1 : ks.Count));
                if (ks != null && ks.Count > 0)
                {
                    object k = ks[0];
                    Debug.Log("[Chroniclaw] deep: kingdomType=" + k.GetType().FullName);
                    object d = GameBridge.DataOf(k);
                    Debug.Log("[Chroniclaw] deep: dataType=" + (d == null ? "null" : d.GetType().Name));
                    string[] keys = { "id_religion", "id_culture", "id_language", "royal_clan_id", "capitalID", "total_kings" };
                    for (int i = 0; i < keys.Length; i++)
                        Debug.Log("[Chroniclaw] deep: " + keys[i] + " direct=" + GameBridge.Int(k, keys[i], -999) +
                                  " deep=" + GameBridge.DeepInt(k, keys[i], -999));
                    Debug.Log("[Chroniclaw] deep: motto direct=[" + GameBridge.Str(k, "motto", "") +
                              "] deep=[" + GameBridge.DeepStr(k, "motto", "") + "]");
                    int cid = GameBridge.DeepInt(k, "capitalID", -1);
                    Registry.Row cr = cid >= 0 ? Registry.Find("C:" + cid) : null;
                    Debug.Log("[Chroniclaw] deep: capitalID=" + cid + " 档案里城名=[" +
                              (cr == null ? "-" : cr.name) + "]");
                }
                IList cs = GameBridge.GetList("cities", "City");
                if (cs != null && cs.Count > 0)
                {
                    object c = cs[0];
                    Debug.Log("[Chroniclaw] deep: cityType=" + c.GetType().FullName +
                              " id_religion direct=" + GameBridge.Int(c, "id_religion", -999) +
                              " deep=" + GameBridge.DeepInt(c, "id_religion", -999));
                }
                Type pc = GameBridge.FindTypePublic("PlayerControl");
                FieldInfo pf = pc == null ? null : pc.GetField("_is_pointer_over_ui_object",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                Debug.Log("[Chroniclaw] deep: PlayerControl=" + (pc == null ? "null" : pc.FullName) +
                          " overUiField=" + (pf == null ? "缺" : "有"));
                Debug.Log("[Chroniclaw] deep: Registry 王国=" + Registry.CountOf(Registry.KindKingdom, -1) +
                          " 群体(收录)=" + Registry.CountOf(Registry.KindGroup, -1));
                try
                {
                    Debug.Log("[Chroniclaw] deep: Encoding.Default=" + Encoding.Default.WebName +
                              "/" + Encoding.Default.CodePage +
                              " mojibake测试=" + GameBridge.FixMojibake("榄斿コ琛€鑴夈€佺洊浜氫箣琛€"));
                }
                catch (Exception e2) { Debug.LogWarning("[Chroniclaw] deep: enc " + e2.Message); }
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] deep: EX " + e); }
        }

        static void DumpOneMeta(string kind, object o)
        {
            try
            {
                Debug.Log("[Chroniclaw] harness " + kind + " 对象类型=" + o.GetType().FullName);
                Debug.Log("[Chroniclaw] harness " + kind + " AssetId=[" + GameBridge.AssetId(o) + "] AssetName=[" + GameBridge.AssetName(o) + "]");
                try { object md = GameBridge.Call(o, "getMetaData"); Debug.Log("[Chroniclaw] harness " + kind + " metadata=[" + (md == null ? "null" : GameBridge.Str(md, "name", "?")) + "]"); }
                catch (Exception e2) { Debug.Log("[Chroniclaw] harness " + kind + " getMetaData 失败 " + e2.Message); }
                int printed = 0;
                foreach (FieldInfo f in o.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (printed++ > 80) { Debug.Log("[Chroniclaw] harness " + kind + " ...字段截断"); break; }
                    object v;
                    try { v = f.GetValue(o); } catch { continue; }
                    string vs;
                    if (v == null) vs = "null";
                    else if (v is IEnumerable && !(v is string))
                    {
                        int c = 0; string elemType = "";
                        List<string> elems = new List<string>();
                        foreach (object el in (IEnumerable)v)
                        {
                            c++;
                            if (elemType.Length == 0 && el != null) elemType = el.GetType().Name;
                            if (el != null && c <= 4)
                            {
                                string en = GameBridge.AssetName(el);
                                try { if (string.IsNullOrEmpty(en) || en == GameBridge.AssetId(el)) { object md = GameBridge.Call(el, "getMetaData"); if (md != null) en = GameBridge.Str(md, "name", en); } } catch { }
                                string eid = GameBridge.AssetId(el);
                                elems.Add(el.GetType().Name + ":" + (eid ?? "") + ":" + (en ?? ""));
                            }
                        }
                        vs = "<" + c + ">" + elemType + (elems.Count > 0 ? " [" + string.Join(" | ", elems.ToArray()) + "]" : "");
                    }
                    else if (v is string || v.GetType().IsPrimitive || v.GetType().IsEnum) vs = v.ToString();
                    else vs = "(" + v.GetType().Name + ")";
                    if (vs.Length > 110) vs = vs.Substring(0, 110);
                    Debug.Log("[Chroniclaw] harness " + kind + "." + f.Name + " (" + f.FieldType.Name + ")= " + vs);
                }
                // data 子对象（XxxData）也拍一层——语言/氏族的标记八成藏在这
                try
                {
                    object data = o.GetType().GetField("data", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(o);
                    if (data != null)
                    {
                        Debug.Log("[Chroniclaw] harness " + kind + "==data(" + data.GetType().Name + ")==");
                        int pd = 0;
                        foreach (FieldInfo f in data.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                        {
                            if (pd++ > 50) break;
                            object v;
                            try { v = f.GetValue(data); } catch { continue; }
                            string vs;
                            if (v == null) vs = "null";
                            else if (v is IEnumerable && !(v is string))
                            {
                                int c = 0; string elemType = "";
                                List<string> elems = new List<string>();
                                foreach (object el in (IEnumerable)v)
                                {
                                    c++;
                                    if (elemType.Length == 0 && el != null) elemType = el.GetType().Name;
                                    if (el != null && c <= 4)
                                    {
                                        string en = GameBridge.AssetName(el);
                                        string eid = GameBridge.AssetId(el);
                                        elems.Add(el.GetType().Name + ":" + (eid ?? "") + ":" + (en ?? ""));
                                    }
                                }
                                vs = "<" + c + ">" + elemType + (elems.Count > 0 ? " [" + string.Join(" | ", elems.ToArray()) + "]" : "");
                            }
                            else if (v is string || v.GetType().IsPrimitive || v.GetType().IsEnum) vs = v.ToString();
                            else vs = "(" + v.GetType().Name + ")";
                            if (vs.Length > 110) vs = vs.Substring(0, 110);
                            Debug.Log("[Chroniclaw] harness " + kind + "-data." + f.Name + " (" + f.FieldType.Name + ")= " + vs);
                        }
                    }
                }
                catch { }
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness dumpOne " + kind + " " + e.Message); }
        }

        /// <summary>前 2 只单位全字段普查：找特质/装备/主脑/基因/宗教/氏族/文化/语言的读口。</summary>
        static void DumpUnitProbe()
        {
            try
            {
                IList units = GameBridge.GetUnitList();
                if (units == null || units.Count == 0) { Debug.LogWarning("[Chroniclaw] harness: 无单位可查"); return; }

                // 先打印前 10 只的名字来源，验证「?」问题出在哪一层
                StringBuilder names = new StringBuilder();
                int nn = Math.Min(10, units.Count);
                for (int i = 0; i < nn; i++)
                {
                    object u = units[i];
                    if (u == null) continue;
                    object md = GameBridge.Get(u, "metadata");
                    object asset = GameBridge.Get(u, "asset");
                    names.Append(i).Append(":")
                      .Append("md=").Append(md == null ? "null" : "ok")
                      .Append("/").Append(md == null ? "" : GameBridge.Str(md, "name", ""))
                      .Append("/sp=").Append(asset == null ? "?" : GameBridge.Str(asset, "id", "?"))
                      .Append(" | ");
                }
                Debug.Log("[Chroniclaw] harness names: " + names);

                // 优先抓「带圣痕」的单位（= 作者刚编辑过的那只），没有才退回第 0 只。
                // 这样作者改完主脑/装备/亚种后按 F8，日志里就是那只单位的全字段，能直接 diff 出读口。
                object target = null;
                int guard = 0;
                foreach (object u in units)
                {
                    if (u == null || guard++ > 4000) continue;
                    object tr0 = GameBridge.Get(u, "traits");
                    if (!(tr0 is IEnumerable)) continue;
                    bool stigma = false;
                    foreach (object el in (IEnumerable)tr0)
                    {
                        if (el == null) continue;
                        if (GameBridge.AssetName(el).IndexOf("圣痕", StringComparison.Ordinal) >= 0) { stigma = true; break; }
                    }
                    if (stigma) { target = u; break; }
                }
                if (target == null && units.Count > 0) target = units[0];
                if (target == null) return;
                Debug.Log("[Chroniclaw] harness 抓取对象: " + Chronicler.NameOfUnit(target));

                int n = 1;
                for (int i = 0; i < n; i++)
                {
                    object u = target;
                    if (u == null) continue;
                    DumpSub(u, "data", 40);
                    DumpSub(u, "subspecies", 40);
                    DumpSub(u, "equipment", 30);
                    DumpMethods(u, "brain");
                    DumpMethods(u, "trait");
                    DumpMethods(u, "gene");
                    DumpMethods(u, "subspec");
                    // traits 元素长什么样
                    // 装备槽 / 出生特质 / 基因核 的内部结构
                    object eq = GameBridge.Get(u, "equipment");
                    if (eq != null)
                        foreach (string slot in new[] { "helmet", "armor", "weapon", "boots", "ring", "amulet", "_dictionary" })
                            DumpSub(eq, slot, 20);
                    object sub = GameBridge.Get(u, "subspecies");
                    if (sub != null)
                    {
                        DumpSub(sub, "_actor_birth_traits", 30);
                        DumpSub(sub, "nucleus", 40);
                        DumpSub(sub, "data", 30);
                    }
                    // traits 元素长什么样
                    object tr = GameBridge.Get(u, "traits");
                    if (tr is IEnumerable)
                    {
                        int k = 0;
                        foreach (object el in (IEnumerable)tr)
                        {
                            if (el == null) continue;
                            Debug.Log("[Chroniclaw] harness trait[" + k + "] type=" + el.GetType().FullName +
                                      " id=" + GameBridge.Str(el, "id", "?") + " name=" + GameBridge.AssetName(el));
                            if (++k >= 3) break;
                        }
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness: unit probe 失败 " + e.Message); }
        }

        /// <summary>把 u 上某字段的子对象全字段倒出来。</summary>
        static void DumpSub(object u, string fieldName, int limit)
        {
            try
            {
                object sub = GameBridge.Get(u, fieldName);
                if (sub == null) { Debug.Log("[Chroniclaw] harness sub." + fieldName + "=null"); return; }
                Debug.Log("[Chroniclaw] harness: === " + fieldName + " (" + sub.GetType().FullName + ") ===");
                int n = 0;
                Type t = sub.GetType();
                while (t != null && t != typeof(object) && n < limit)
                {
                    foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        object v;
                        try { v = f.GetValue(sub); } catch { continue; }
                        string s = v == null ? "null"
                            : (v is IList ? "<" + ((IList)v).Count + ">" : v.ToString());
                        if (s.Length > 60) s = s.Substring(0, 60);
                        Debug.Log("[Chroniclaw] harness " + fieldName + "." + t.Name + "." + f.Name + "=" + s);
                        n++;
                    }
                    t = t.BaseType;
                }
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness sub " + fieldName + " 失败 " + e.Message); }
        }

        /// <summary>倒出 u 上名字含关键字的 getter 方法并调用看返回。</summary>
        static void DumpMethods(object u, string keyword)
        {
            try
            {
                Type t = u.GetType();
                while (t != null && t != typeof(object))
                {
                    foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (m.GetParameters().Length != 0) continue;
                        if (m.Name.ToLowerInvariant().IndexOf(keyword, StringComparison.Ordinal) < 0) continue;
                        object v = null;
                        try { v = m.Invoke(u, null); } catch (Exception e) { v = "ERR " + e.InnerException; }
                        string s = v == null ? "null" : v.ToString();
                        if (s.Length > 70) s = s.Substring(0, 70);
                        Debug.Log("[Chroniclaw] harness method." + keyword + " :: " + t.Name + "." + m.Name + "() = " + s);
                    }
                    t = t.BaseType;
                }
            }
            catch { }
        }

        /// <summary>普查 WarManager：War 有哪些字段能看出「谁打谁」、什么时候开始的。</summary>
        static void DumpWars()
        {
            try
            {
                IList wars = GameBridge.GetList("wars");
                Debug.Log("[Chroniclaw] harness: wars=" + (wars == null ? "取不到" : wars.Count.ToString()));
                if (wars == null || wars.Count == 0) return;
                object w = wars[0];
                Debug.Log("[Chroniclaw] harness: war type=" + w.GetType().FullName);
                foreach (FieldInfo f in w.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    object v = null;
                    try { v = f.GetValue(w); } catch { continue; }
                    string s = v == null ? "null" : v.ToString();
                    if (s.Length > 70) s = s.Substring(0, 70);
                    Debug.Log("[Chroniclaw] harness war." + f.Name + "=" + s);
                }
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness: war 普查失败 " + e.Message); }
        }

        /// <summary>找月份的本地化键（现在史书显示「第 N 月」）。</summary>
        static void DumpMonthKeys()
        {
            try
            {
                Type t = GameBridge.FindTypePublic("LocalizedTextManager");
                FieldInfo fi = t.GetField("instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                object inst = fi == null ? null : fi.GetValue(null);
                if (inst == null) return;
                int printed = 0;
                foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    IDictionary d = f.GetValue(inst) as IDictionary;
                    if (d == null) continue;
                    foreach (DictionaryEntry e in d)
                    {
                        string k = e.Key == null ? "" : e.Key.ToString();
                        if (k.IndexOf("month", StringComparison.OrdinalIgnoreCase) < 0 &&
                            k.IndexOf("year", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        Debug.Log("[Chroniclaw] harness datekey: " + k + " = " + e.Value);
                        if (++printed >= 30) return;
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness: datekey 失败 " + e.Message); }
        }

        /// <summary>找世界日志库（战争/灾难现场消息的模板来源）。</summary>
        static void DumpLogLib()
        {
            try
            {
                Type amt = GameBridge.FindTypePublic("AssetManager");
                FieldInfo sf = amt.GetField("_instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                object am = sf == null ? null : sf.GetValue(null);
                if (am == null) { Debug.LogWarning("[Chroniclaw] harness: AssetManager null"); return; }
                foreach (FieldInfo f in am.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    string ln = f.Name.ToLowerInvariant();
                    if (ln.IndexOf("log") < 0 && ln.IndexOf("war") < 0 && ln.IndexOf("diplo") < 0 &&
                        ln.IndexOf("relig") < 0 && ln.IndexOf("culture") < 0 && ln.IndexOf("language") < 0) continue;
                    object v = f.GetValue(am);
                    Debug.Log("[Chroniclaw] harness amlib: " + f.Name + " = " +
                              (v == null ? "null" : v.GetType().FullName));
                    IDictionary dict = v as IDictionary;
                    if (dict == null) continue;
                    int n = 0;
                    foreach (DictionaryEntry e in dict)
                    {
                        Debug.Log("[Chroniclaw] harness amlib[" + f.Name + "] " + e.Key + " = " + e.Value);
                        if (++n >= 12) break;
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness: amlib 失败 " + e.Message); }
        }

        static readonly string[] ActorKeys = {
            "favor", "heart", "love", "control", "possess", "player", "follow",
            "selected", "picked", "chosen", "mark", "pinned", "kingdoms_selected"
        };

        /// <summary>
        /// 普查 Actor 上与「最喜爱/玩家操控/跟随」相关的字段与方法：
        /// ① 第一只单位打印全部命中字段（含继承链）；
        /// ② 全场扫描，把任何命中字段取值非默认的单位打出来 —— 玩家标过红心/正在操控的会在里面现形。
        /// </summary>
        static void DumpActors()
        {
            try
            {
                IList units = GameBridge.GetUnitList();
                if (units == null || units.Count == 0) { Debug.LogWarning("[Chroniclaw] harness: 无单位可查"); return; }

                object u0 = null;
                for (int i = 0; i < units.Count; i++) { u0 = units[i]; if (u0 != null) break; }
                if (u0 == null) return;
                Debug.Log("[Chroniclaw] harness: actor type=" + u0.GetType().FullName);

                // ① 单只单位字段普查
                Type t = u0.GetType();
                while (t != null)
                {
                    foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        string ln = f.Name.ToLowerInvariant();
                        bool hit = false;
                        foreach (string k in ActorKeys) if (ln.Contains(k)) { hit = true; break; }
                        if (!hit) continue;
                        object v = null;
                        try { v = f.GetValue(u0); } catch { continue; }
                        string s = v == null ? "null" : v.ToString();
                        if (s.Length > 60) s = s.Substring(0, 60);
                        Debug.Log("[Chroniclaw] harness actor." + t.Name + "." + f.Name + "=" + s);
                    }
                    t = t.BaseType;
                }

                // ② getter 方法普查（Beebyte 剥了属性元数据，get_xxx 方法还在）
                t = u0.GetType();
                while (t != null)
                {
                    foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (m.GetParameters().Length != 0 || m.ReturnType == typeof(void)) continue;
                        string ln = m.Name.ToLowerInvariant();
                        bool hit = false;
                        foreach (string k in ActorKeys) if (ln.Contains(k)) { hit = true; break; }
                        if (!hit) continue;
                        try
                        {
                            object v = m.Invoke(u0, null);
                            string s = v == null ? "null" : v.ToString();
                            if (s.Length > 60) s = s.Substring(0, 60);
                            Debug.Log("[Chroniclaw] harness actorGet." + t.Name + "." + m.Name + "()" + "=" + s);
                        }
                        catch { }
                    }
                    t = t.BaseType;
                }

                // ③ 全场扫描：命中字段取值「像被玩家标过」的单位
                int scanned = 0, hits = 0;
                for (int i = 0; i < units.Count && scanned < 8000 && hits < 25; i++, scanned++)
                {
                    object u = units[i];
                    if (u == null) continue;
                    string name = ActorName(u);
                    Type ut = u.GetType();
                    while (ut != null && hits < 25)
                    {
                        foreach (FieldInfo f in ut.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                        {
                            string ln = f.Name.ToLowerInvariant();
                            bool hit = false;
                            foreach (string k in ActorKeys) if (ln.Contains(k)) { hit = true; break; }
                            if (!hit) continue;
                            object v;
                            try { v = f.GetValue(u); } catch { continue; }
                            if (v == null) continue;
                            if (v is bool && !(bool)v) continue;
                            if (v is int && (int)v == 0) continue;
                            if (v is string && string.IsNullOrEmpty((string)v)) continue;
                            Debug.Log("[Chroniclaw] harness scan: " + name + " · " + ut.Name + "." + f.Name + "=" + v);
                            hits++;
                        }
                        ut = ut.BaseType;
                    }
                }
                Debug.Log("[Chroniclaw] harness: 扫描单位 " + scanned + "，命中 " + hits);
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness: actor 普查失败 " + e.Message); }
        }

        static string ActorName(object u)
        {
            try
            {
                object md = GameBridge.Get(u, "metadata");
                if (md != null)
                {
                    string n = GameBridge.Str(md, "name", "");
                    if (!string.IsNullOrEmpty(n)) return n;
                }
                object asset = GameBridge.Get(u, "asset");
                return asset == null ? "?" : GameBridge.Str(asset, "id", "?");
            }
            catch { return "?"; }
        }

        /// <summary>优先挑一只在场单位的脚下 —— 空海投弹当然死不了人。</summary>
        /// <summary>把本地化表里含 law 的键倒出来，找法则中文名该用哪个 key。</summary>
        static void DumpLawKeys()
        {
            try
            {
                Type t = GameBridge.FindTypePublic("LocalizedTextManager");
                if (t == null) return;
                FieldInfo fi = t.GetField("instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                object inst = fi == null ? null : fi.GetValue(null);
                if (inst == null) return;
                int printed = 0;
                foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    IDictionary d = f.GetValue(inst) as IDictionary;
                    if (d == null) continue;
                    foreach (DictionaryEntry e in d)
                    {
                        string k = e.Key == null ? "" : e.Key.ToString();
                        if (k.IndexOf("law", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        Debug.Log("[Chroniclaw] harness lawkey: " + k + " = " + e.Value);
                        if (++printed >= 60) return;
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness: lawkey 失败 " + e.Message); }
        }

        static object FindPopulatedTile()
        {
            try
            {
                System.Collections.IList units = GameBridge.GetUnitList();
                if (units == null) return null;
                int n = Math.Min(20, units.Count);
                for (int i = 0; i < n; i++)
                {
                    object u = units[i];
                    if (u == null) continue;
                    object t = GameBridge.Get(u, "current_tile");
                    if (t != null) return t;
                }
            }
            catch { }
            return null;
        }

        static object FindTile(object box)
        {
            int[,] spots = { { 50, 50 }, { 64, 64 }, { 40, 40 }, { 30, 30 }, { 8, 8 } };
            string[] names = { "GetTile", "getTile", "GetTileInsideMap", "get_tile" };
            Type t = box.GetType();
            while (t != null)
            {
                foreach (string n in names)
                {
                    MethodInfo m = t.GetMethod(n, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                                               null, new[] { typeof(int), typeof(int) }, null);
                    if (m == null) continue;
                    for (int i = 0; i < spots.GetLength(0); i++)
                    {
                        try
                        {
                            object v = m.Invoke(box, new object[] { spots[i, 0], spots[i, 1] });
                            if (v != null) return v;
                        }
                        catch { }
                    }
                }
                t = t.BaseType;
            }
            return null;
        }

        static void TestPower(object box, object tile, string id)
        {
            object power = null;
            List<object> powers = PowerHook.AllPowers();
            for (int i = 0; i < powers.Count; i++)
            {
                if (GameBridge.AssetId(powers[i]) == id) { power = powers[i]; break; }
            }
            if (power == null) { Debug.LogWarning("[Chroniclaw] harness: 找不到神力 " + id); return; }

            IList before = GameBridge.GetDropList();
            int n0 = before == null ? -1 : before.Count;
            DumpDrops(id + " 前");
            string[] fields = { "click_action", "click_special_action", "click_brush_action",
                                "click_power_action", "click_power_brush_action" };
            bool any = false;

            foreach (string f in fields)
            {
                FieldInfo fi = FindField(power.GetType(), f);
                Delegate d = fi == null ? null : fi.GetValue(power) as Delegate;
                if (d == null) continue;
                any = true;

                MethodInfo inv = d.GetType().GetMethod("Invoke");
                string sig = inv == null ? "?" : string.Join(",", Array.ConvertAll(inv.GetParameters(), p => p.ParameterType.Name));
                string result = inv == null ? "签名不可读" : TryInvoke(d, MakeArgs(inv, tile, power, id));
                Debug.Log("[Chroniclaw] harness: " + id + "." + f + "(" + sig + ") 结果=" + result +
                          " · 掉落物 " + n0 + "→" + CountDrops());
                DumpDrops(id + " 后");
                break;
            }
            if (!any)
            {
                Debug.LogWarning("[Chroniclaw] harness: " + id + " 找不到可用委托（类型=" + power.GetType().FullName + "）");
                try
                {
                    foreach (FieldInfo f in power.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                        if (f.Name.IndexOf("action", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            f.Name.IndexOf("click", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            object v = f.GetValue(power);
                            Debug.Log("[Chroniclaw] harness:   " + f.Name + " = " +
                                      (v == null ? "null" : v.GetType().Name));
                        }
                }
                catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness: 字段枚举失败 " + e.Message); }
            }
        }

        static FieldInfo FindField(Type t, string name)
        {
            while (t != null)
            {
                FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null) return f;
                t = t.BaseType;
            }
            return null;
        }

        static object[] MakeArgs(MethodInfo inv, object tile, object power, string id)
        {
            ParameterInfo[] ps = inv.GetParameters();
            object[] args = new object[ps.Length];
            for (int i = 0; i < ps.Length; i++)
            {
                Type pt = ps[i].ParameterType;
                // click_action 的第二个参数是动作 id，传空串会让游戏内部 find 失败 → NullReference
                if (pt == typeof(string)) args[i] = id;
                else if (power != null && pt.IsInstanceOfType(power)) args[i] = power;
                else if (pt.IsInstanceOfType(tile)) args[i] = tile;
                else if (typeof(IList).IsAssignableFrom(pt))
                {
                    try
                    {
                        IList l = (IList)Activator.CreateInstance(pt);
                        l.Add(tile);
                        args[i] = l;
                    }
                    catch { args[i] = null; }
                }
                else if (pt == typeof(bool)) args[i] = false;
                else if (pt == typeof(int)) args[i] = 0;
                else if (pt.IsEnum) args[i] = Enum.ToObject(pt, 0);
                else args[i] = null;
            }
            return args;
        }

        static string TryInvoke(Delegate d, object[] args)
        {
            try
            {
                object r = d.DynamicInvoke(args);
                return "返回=" + (r == null ? "null" : r.ToString());
            }
            catch (Exception e)
            {
                return "异常=" + (e.InnerException == null ? e.Message : e.InnerException.Message);
            }
        }

        static int CountDrops()
        {
            IList l = GameBridge.GetDropList();
            return l == null ? -1 : l.Count;
        }

        static void DumpDrops(string tag)
        {
            IList l = GameBridge.GetDropList();
            if (l == null) { Debug.Log("[Chroniclaw] harness: drops[" + tag + "]=null"); return; }
            StringBuilder sb = new StringBuilder();
            int n = Math.Min(20, l.Count);
            for (int i = 0; i < n; i++)
            {
                object d = l[i];
                if (d == null) { sb.Append("null "); continue; }
                object a = GameBridge.Get(d, "asset");
                sb.Append(GameBridge.AssetId(a != null ? a : d)).Append('/')
                  .Append(a != null ? GameBridge.AssetName(a) : "?").Append(' ');
            }
            Debug.Log("[Chroniclaw] harness: drops[" + tag + "] " + l.Count + " → " + sb);

            // 首次打印一件掉落物的全部字段：id 藏在哪里，靠猜没用
            if (!_dropDumped && l.Count > 0 && l[0] != null)
            {
                _dropDumped = true;
                object d0 = l[l.Count - 1];
                try
                {
                    foreach (FieldInfo f in d0.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        object v = f.GetValue(d0);
                        string s = v == null ? "null" : v.ToString();
                        if (s.Length > 80) s = s.Substring(0, 80);
                        Debug.Log("[Chroniclaw] harness:   drop." + f.Name + "=" + s);
                    }
                }
                catch (Exception e) { Debug.LogWarning("[Chroniclaw] harness: drop 字段失败 " + e.Message); }
            }
        }

        static bool _dropDumped;
    }
}
