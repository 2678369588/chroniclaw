using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace Chroniclaw
{
    /// <summary>
    /// 活档案：此世（当前世界线）所有曾经存在过的王国 / 城市 / 群体 / 人物。
    ///
    /// 存在理由：亡国、灭城之后游戏对象已经不在列表里，末王、国教、辖城一个都读不到。
    /// 所以必须活着的时候持续抄快照；对象消失时只标状态、不删记录，最后一帧就是「志」的材料。
    ///
    /// 只认当前线（line_NN）。同世界的其它线在书页里并着看，但 K:12 在两条线是两个国，
    /// 合并会串身份，所以档案文件随线走，跨线不并。
    /// </summary>
    internal static class Registry
    {
        internal const int StateAlive = 0;
        internal const int StateGone = 1;    // 亡 / 毁 / 散
        internal const int StateDead = 2;    // 人物已卒

        // 类别（字符串比 enum 好落盘，旧档读回来不用迁移）
        internal const string KindKingdom = "kingdom";
        internal const string KindCity = "city";
        internal const string KindGroup = "group";
        internal const string KindActor = "actor";

        internal class Row
        {
            public string id = "";
            public string kind = "";
            public string sub = "";          // 群体子类（religion/culture/language/clan）；人物身份
            public string name = "";
            public int state = StateAlive;
            public int first = -1;           // 初见年
            public int last = -1;            // 末见年
            public int death = -1;           // 卒年 / 亡年（= last 的语义化版本）
            public readonly List<KeyVal> attr = new List<KeyVal>();
            public readonly List<KeyVal> peak = new List<KeyVal>();
            public readonly List<string> alias = new List<string>();

            public void Set(string key, string val)
            {
                if (string.IsNullOrEmpty(val)) return;
                for (int i = 0; i < attr.Count; i++)
                {
                    if (attr[i].k == key) { attr[i].v = val; return; }
                }
                attr.Add(new KeyVal(key, val));
            }

            public string Get(string key)
            {
                for (int i = 0; i < attr.Count; i++) if (attr[i].k == key) return attr[i].v;
                return "";
            }

            public int Num(string key, int fallback)
            {
                int n;
                return int.TryParse(Get(key), out n) ? n : fallback;
            }

            /// <summary>峰值列表里取一个（`peak` 与 `attr` 是两张表：伏笔是「当前值」，
            /// 以前 UI 把当前值当峰值显示，标签是假的）。</summary>
            public int PeakNum(string key, int fallback)
            {
                for (int i = 0; i < peak.Count; i++)
                {
                    if (peak[i].k != key) continue;
                    int n;
                    return int.TryParse(peak[i].v, out n) ? n : fallback;
                }
                return fallback;
            }

            /// <summary>是否收录进神鉴（群体门槛 §10.4：被神改过 / 已消散 / 曾任国教等）。
            /// 存在属性表里而不是新加 TSV 列，旧档案读回来不会错位。</summary>
            public bool Keep { get { return Get("keep") == "1"; } }

            /// <summary>峰值只增不减：低水位不写，避免看着人数回落就以为历史被改。</summary>
            public void Bump(string key, int val)
            {
                if (val < 0) return;
                for (int i = 0; i < peak.Count; i++)
                {
                    if (peak[i].k != key) continue;
                    int old;
                    if (!int.TryParse(peak[i].v, out old) || val > old) peak[i].v = val.ToString();
                    return;
                }
                peak.Add(new KeyVal(key, val.ToString()));
            }

            public void AddAlias(string n)
            {
                if (string.IsNullOrEmpty(n) || n == name) return;
                if (!alias.Contains(n)) alias.Add(n);
            }
        }

        internal class KeyVal
        {
            public string k, v;
            public KeyVal(string k, string v) { this.k = k; this.v = v; }
        }

        static readonly Dictionary<string, Row> _rows = new Dictionary<string, Row>();
        static readonly List<Row> _cache = new List<Row>();
        static string _path = "";
        static bool _dirty;
        static int _lastSaveMs;

        // 版本号 + 按 (kind|sub|filter) 缓存：神鉴每帧要取 4~6 次列表（子标签计数 + 主体），
        // 每次都全量遍历 + 排序，条数上千时是纯粹的白烧。写操作 +1 即可整体失效。
        static int _ver;
        static int _rowCacheVer = -1;
        static readonly Dictionary<string, List<Row>> _rowCache = new Dictionary<string, List<Row>>();

        internal static int Count { get { return _rows.Count; } }
        internal static string FilePath { get { return _path; } }

        // ---------- 存取 ----------

        internal static void Load(string lineDir)
        {
            _rows.Clear(); _cache.Clear(); _rowCache.Clear(); _rowCacheVer = -1; _ver++;
            _dirty = false;
            _path = string.IsNullOrEmpty(lineDir) ? "" : Path.Combine(lineDir, "registry.tsv");
            if (string.IsNullOrEmpty(_path)) { Debug.LogWarning("[Chroniclaw] Registry 无路径"); return; }
            if (!File.Exists(_path)) { Debug.Log("[Chroniclaw] Registry 无档（本线首次）· " + _path); return; }
            try
            {
                string[] lines = File.ReadAllLines(_path, Encoding.UTF8);
                Debug.Log("[Chroniclaw] Registry 读 " + lines.Length + " 行 · " + _path);
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i];
                    if (string.IsNullOrEmpty(ln) || ln[0] == '#') continue;
                    Row r = ParseRow(ln);
                    if (r == null || string.IsNullOrEmpty(r.id)) continue;
                    _rows[r.id] = r;
                }
                Debug.Log("[Chroniclaw] Registry 载入 " + _rows.Count + " 条 · " + _path);
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] Registry.Load: " + e.Message); }
        }

        /// <summary>换线 / 换世界：内存清空，指针换到新线的文件（文件不存在即从零开始）。</summary>
        internal static void Reset(string lineDir)
        {
            _rows.Clear(); _cache.Clear(); _rowCache.Clear(); _rowCacheVer = -1; _ver++;
            _dirty = false;
            _path = string.IsNullOrEmpty(lineDir) ? "" : Path.Combine(lineDir, "registry.tsv");
        }

        internal static void Tick()
        {
            if (!_dirty) return;
            int now = Environment.TickCount;
            if (_lastSaveMs != 0 && now - _lastSaveMs < 20000 && now >= _lastSaveMs) return;
            Save();
        }

        internal static void Save()
        {
            if (string.IsNullOrEmpty(_path)) return;
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.Append("#regv1\t").Append(Chronicler.LineTag).Append('\n');
                foreach (KeyValuePair<string, Row> kv in _rows)
                {
                    Row r = kv.Value;
                    sb.Append(Clean(r.id)).Append('\t')
                      .Append(Clean(r.kind)).Append('\t')
                      .Append(Clean(r.sub)).Append('\t')
                      .Append(Clean(r.name)).Append('\t')
                      .Append(r.state).Append('\t')
                      .Append(r.first).Append('\t')
                      .Append(r.last).Append('\t')
                      .Append(r.death).Append('\t')
                      .Append(PackKV(r.attr)).Append('\t')
                      .Append(PackKV(r.peak)).Append('\t')
                      .Append(PackList(r.alias)).Append('\n');
                }
                File.WriteAllText(_path, sb.ToString(), Encoding.UTF8);
                _dirty = false;
                _lastSaveMs = Environment.TickCount;
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] Registry.Save: " + e.Message); }
        }

        static Row ParseRow(string ln)
        {
            string[] c = ln.Split('\t');
            if (c.Length < 8) return null;
            for (int i = 0; i < c.Length; i++) c[i] = c[i].Trim();
            Row r = new Row();
            r.id = c[0]; r.kind = c[1]; r.sub = c[2]; r.name = c[3];
            int.TryParse(c[4], out r.state);
            int.TryParse(c[5], out r.first);
            int.TryParse(c[6], out r.last);
            int.TryParse(c[7], out r.death);
            if (c.Length > 8) UnpackKV(c[8], r.attr);
            if (c.Length > 9) UnpackKV(c[9], r.peak);
            if (c.Length > 10) UnpackList(c[10], r.alias);
            // 旧档案迁移：群体门槛上线前就已消散的群体，读回来时补上「收录」标记，
            // 否则升级当天这些条目会一夜消失。
            if (r.kind == KindGroup && r.state != StateAlive && !r.Keep) r.Set("keep", "1");
            return r;
        }

        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
        }

        static string PackKV(List<KeyVal> list)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < list.Count; i++)
            {
                string v = Clean(list[i].v).Replace(';', ',').Replace('=', ':');
                if (string.IsNullOrEmpty(v)) continue;
                if (sb.Length > 0) sb.Append(';');
                sb.Append(Clean(list[i].k)).Append('=').Append(v);
            }
            return sb.ToString();
        }

        static void UnpackKV(string s, List<KeyVal> into)
        {
            if (string.IsNullOrEmpty(s)) return;
            string[] parts = s.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                int p = parts[i].IndexOf('=');
                if (p <= 0) continue;
                into.Add(new KeyVal(parts[i].Substring(0, p), parts[i].Substring(p + 1)));
            }
        }

        static string PackList(List<string> list)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < list.Count; i++)
            {
                if (sb.Length > 0) sb.Append('|');
                sb.Append(Clean(list[i]));
            }
            return sb.ToString();
        }

        static void UnpackList(string s, List<string> into)
        {
            if (string.IsNullOrEmpty(s)) return;
            string[] p = s.Split('|');
            for (int i = 0; i < p.Length; i++) if (p[i].Length > 0) into.Add(p[i]);
        }

        // ---------- 写口 ----------

        static Row GetOrAdd(string id, string kind, string sub)
        {
            Row r;
            if (_rows.TryGetValue(id, out r))
            {
                if (string.IsNullOrEmpty(r.sub) && !string.IsNullOrEmpty(sub)) r.sub = sub;
                return r;
            }
            r = new Row();
            r.id = id; r.kind = kind; r.sub = sub;
            _rows[id] = r;
            _dirty = true;
            _cache.Clear();
            return r;
        }

        internal static Row Find(string id)
        {
            Row r;
            return _rows.TryGetValue(id, out r) ? r : null;
        }

        /// <summary>群体 id → 名字（王国/城市的社会字段是 id，不是对象）。
        /// 已消散的群体也在档里，所以老国教的国亡之后仍能显示名字。</summary>
        internal static string GroupName(string kind, int id)
        {
            if (id < 0) return "";
            Row r = Find(PrefixOf(kind) + id);
            return r == null ? "" : r.name;
        }

        /// <summary>王国快照。名字变了记别名；状态从亡改回存续不覆盖死亡年（同名 id 复用是另一回事）。</summary>
        internal static void TouchKingdom(long id, string name, string king, int cities, int pop,
                                          string clan, string religion, string culture, string language,
                                          string capital, string motto, int totalKings,
                                          int capitalX, int capitalY)
        {
            string key = "K:" + id;
            Row r = GetOrAdd(key, KindKingdom, "");
            int y = GameBridge.Year;
            if (r.first < 0) r.first = y;
            if (y >= 0) r.last = y;
            r.state = StateAlive;
            r.death = -1;
            r.AddAlias(r.name);
            if (!string.IsNullOrEmpty(name)) r.name = name;
            r.Set("king", king);
            r.Set("cities", cities.ToString());
            r.Set("clan", clan);
            r.Set("religion", religion);
            r.Set("culture", culture);
            r.Set("language", language);
            r.Set("capital", capital);
            r.Set("motto", motto);
            if (totalKings >= 0) r.Set("kings", totalKings.ToString());
            if (pop >= 0) r.Set("pop", pop.ToString());
            r.Bump("pop", pop);
            r.Bump("cities", cities);
            if (totalKings >= 0) r.Bump("kings", totalKings);
            if (capitalX >= 0 && capitalY >= 0)
            {
                r.Set("x", capitalX.ToString());
                r.Set("y", capitalY.ToString());
            }
            // 只改内存不算数：Save() 只在 _dirty 时跑。此前 Touch* 全都没置位，结果
            // 档案第一次落盘之后就不再更新——「国教/文化/氏族、都邑、辖城、人口」永远是建行那一帧的值。
            _dirty = true;
            _ver++;
        }

        internal static void TouchCity(long id, string name, string kingdom, int pop,
                                       string religion, string culture, string language,
                                       int px, int py)
        {
            string key = "C:" + id;
            Row r = GetOrAdd(key, KindCity, "");
            int y = GameBridge.Year;
            if (r.first < 0) r.first = y;
            if (y >= 0) r.last = y;
            r.state = StateAlive;
            r.death = -1;
            r.AddAlias(r.name);
            if (!string.IsNullOrEmpty(name)) r.name = name;
            // 归属变迁：换一次国记一次「第 N 年 属 X」
            string prev = r.Get("owner");
            if (!string.IsNullOrEmpty(kingdom) && kingdom != prev)
            {
                if (!string.IsNullOrEmpty(prev) && y >= 0)
                {
                    string hist = r.Get("owners");
                    r.Set("owners", (hist.Length > 0 ? hist + "、" : "") + y.ToString("N0") + " " + kingdom);
                }
                r.Set("owner", kingdom);
            }
            r.Set("religion", religion);
            r.Set("culture", culture);
            r.Set("language", language);
            if (pop >= 0) r.Set("pop", pop.ToString());
            r.Bump("pop", pop);
            if (px >= 0 && py >= 0) { r.Set("x", px.ToString()); r.Set("y", py.ToString()); }
            _dirty = true;
            _ver++;
        }

        internal static void TouchGroup(string kind, string gid, string name, int members, int px, int py)
        {
            if (string.IsNullOrEmpty(gid)) return;
            string key = PrefixOf(kind) + gid;
            Row r = GetOrAdd(key, KindGroup, kind);
            int y = GameBridge.Year;
            if (r.first < 0) r.first = y;
            if (y >= 0) r.last = y;
            r.state = StateAlive;
            r.death = -1;
            r.AddAlias(r.name);
            if (!string.IsNullOrEmpty(name)) r.name = name;
            if (members >= 0) r.Set("members", members.ToString());
            r.Bump("members", members);
            if (px >= 0 && py >= 0) { r.Set("x", px.ToString()); r.Set("y", py.ToString()); }
            _dirty = true;
            _ver++;
        }

        /// <summary>成员数（由单位扫描顺带统计）。只在数得出来时写，取不到就留空。</summary>
        internal static void SetGroupMembers(string kind, string gid, int members)
        {
            Row r = Find(PrefixOf(kind) + gid);
            if (r == null || members < 0) return;
            r.Set("members", members.ToString());
            r.Bump("members", members);
            _dirty = true;
            _ver++;
        }

        /// <summary>群体自身的内容（教义/习俗/法术）——志页要列给人看。</summary>
        internal static void SetGroupTraits(string kind, string gid, string joined)
        {
            Row r = Find(PrefixOf(kind) + gid);
            if (r == null || string.IsNullOrEmpty(joined)) return;
            if (r.Get("traits") == joined) return;
            r.Set("traits", joined);
            _dirty = true;
            _ver++;
        }

        /// <summary>收录门槛之一：曾任某国的国教/王室氏族/官方文化/官方语言。
        /// 国亡之后这条仍然有效（这是它留档的理由）。</summary>
        internal static void MarkOfficial(string kind, string gid, string kingdom)
        {
            if (string.IsNullOrEmpty(gid) || gid == "-1") return;
            Row r = Find(PrefixOf(kind) + gid);
            if (r == null) return;
            r.Set("keep", "1");
            if (!string.IsNullOrEmpty(kingdom)) r.Set("kingdom", kingdom);
            _dirty = true;
            _ver++;
        }

        /// <summary>神之编辑留下的标记（圣痕/神圣洞察/基因工程血液…）也算收录理由。</summary>
        internal static void MarkKept(string kind, string gid)
        {
            if (string.IsNullOrEmpty(gid)) return;
            Row r = Find(PrefixOf(kind) + gid);
            if (r == null) return;
            if (r.Keep) return;
            r.Set("keep", "1");
            _dirty = true;
            _ver++;
        }

        /// <summary>人物指标采样（门槛要用）。只采有名字的，数量由调用方限流。</summary>
        internal static void TouchActor(string uid, string name, string title, int kills, int level, int px, int py)
        {
            if (string.IsNullOrEmpty(uid)) return;
            Row r = GetOrAdd("U:" + uid, KindActor, "");
            int y = GameBridge.Year;
            if (r.first < 0) r.first = y;
            if (y >= 0) r.last = y;
            r.state = StateAlive;
            r.death = -1;
            r.AddAlias(r.name);
            if (!string.IsNullOrEmpty(name)) r.name = name;
            r.Set("title", title);
            if (kills >= 0) r.Set("kills", kills.ToString());
            if (level >= 0) r.Set("level", level.ToString());
            r.Bump("kills", kills);
            r.Bump("level", level);
            if (px >= 0 && py >= 0) { r.Set("x", px.ToString()); r.Set("y", py.ToString()); }
            _dirty = true;
            _ver++;
        }

        /// <summary>对象消失：只标状态、记死亡年，属性留最后一帧。</summary>
        internal static void MarkGone(string id, int year, bool isActor)
        {
            Row r;
            if (!_rows.TryGetValue(id, out r)) return;
            if (r.state != StateAlive) return;
            r.state = isActor ? StateDead : StateGone;
            r.death = year;
            if (year >= 0) r.last = year;
            // 群体的收录门槛之二：已消散（这本身就是「世界发生了什么」，得留档）
            if (r.kind == KindGroup) r.Set("keep", "1");
            _dirty = true;
            _cache.Clear();
            _ver++;
        }

        static string PrefixOf(string kind)
        {
            if (kind == "religion") return "R:";
            if (kind == "culture") return "Cu:";
            if (kind == "language") return "L:";
            if (kind == "clan") return "Cl:";
            return kind + ":";
        }

        // ---------- 读口（给 UI） ----------

        /// <summary>档案版本号：写操作变更时递增，界面缓存以此失效。</summary>
        internal static int Version { get { return _ver; } }

        /// <summary>取某类一列。stateFilter：-1 全部、0 存续、1 已亡。结果按版本缓存，返回的是稳定引用（只读用）。</summary>
        internal static List<Row> Rows(string kind, string sub, int stateFilter)
        {
            if (_rowCacheVer != _ver) { _rowCache.Clear(); _rowCacheVer = _ver; }
            string key = kind + "|" + (sub == null ? "" : sub) + "|" + stateFilter;
            List<Row> hit;
            if (_rowCache.TryGetValue(key, out hit)) return hit;

            List<Row> list = new List<Row>();
            foreach (KeyValuePair<string, Row> kv in _rows)
            {
                Row r = kv.Value;
                if (r.kind != kind) continue;
                if (!string.IsNullOrEmpty(sub) && r.sub != sub) continue;
                if (stateFilter >= 0 && r.state != stateFilter) continue;
                // 群体的收录门槛（设计定稿 §10.4）：几十个自然生灭的小宗教不该淹掉名册。
                // 其余三类没有门槛，照旧全收。
                if (r.kind == KindGroup && !r.Keep) continue;
                list.Add(r);
            }
            list.Sort(Compare);
            _rowCache[key] = list;
            return list;
        }

        static int Compare(Row a, Row b)
        {
            bool aa = a.state == StateAlive;
            bool bb = b.state == StateAlive;
            if (aa != bb) return aa ? -1 : 1;      // 存续在前
            if (!aa) return b.last.CompareTo(a.last);  // 已亡按末年倒序
            // 存续：王国按辖城数、城市按人口、人物按登场年
            int va = 0, vb = 0;
            if (a.kind == KindKingdom) { va = a.Num("cities", 0); vb = b.Num("cities", 0); }
            else if (a.kind == KindCity || a.kind == KindGroup)
            {
                va = a.Num(a.kind == KindCity ? "pop" : "members", 0);
                vb = b.Num(b.kind == KindCity ? "pop" : "members", 0);
            }
            else { va = a.first; vb = b.first; }
            if (va != vb) return vb.CompareTo(va);
            return string.Compare(a.name, b.name, StringComparison.Ordinal);
        }

        internal static int CountOf(string kind, int stateFilter)
        {
            int n = 0;
            foreach (KeyValuePair<string, Row> kv in _rows)
            {
                Row r = kv.Value;
                if (r.kind != kind) continue;
                if (stateFilter >= 0 && r.state != stateFilter) continue;
                if (r.kind == KindGroup && !r.Keep) continue;
                n++;
            }
            return n;
        }

        /// <summary>该子类下收录的群体数（导航上的小字用，不带状态筛选）。</summary>
        internal static int CountOfSub(string sub)
        {
            int n = 0;
            foreach (KeyValuePair<string, Row> kv in _rows)
            {
                Row r = kv.Value;
                if (r.kind != KindGroup || r.sub != sub) continue;
                if (!r.Keep) continue;
                n++;
            }
            return n;
        }

        /// <summary>全部条目数（含未达收录门槛的群体）——只用于给界面一句「另有 N 个未收录」的解释。</summary>
        internal static int CountAll(string kind)
        {
            int n = 0;
            foreach (KeyValuePair<string, Row> kv in _rows)
                if (kv.Value.kind == kind) n++;
            return n;
        }

        internal static string StateText(Row r)
        {
            if (r.kind == KindActor)
                return r.state == StateDead ? "卒 " + r.death.ToString("N0") : "在世";
            if (r.state == StateAlive) return "存续";
            string verb = r.kind == KindKingdom ? "亡 " : r.kind == KindCity ? "毁 " : "散 ";
            return r.death >= 0 ? verb + r.death.ToString("N0") : "已亡";
        }

        /// <summary>存续年数 / 享国年数。</summary>
        internal static int Span(Row r)
        {
            if (r.first < 0) return 0;
            int end = r.death >= 0 ? r.death : (r.last >= 0 ? r.last : r.first);
            return Math.Max(0, end - r.first);
        }
    }
}
