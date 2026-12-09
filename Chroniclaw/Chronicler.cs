using System;
using System.Collections;
using System.Reflection;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;

namespace Chroniclaw
{
    /// <summary>
    /// 采集 → 写入。
    /// v0.2 改走「世界状态差分」：王国/城市的增删改名与国王更替都在 MapBox 的公开集合里，
    /// 不再依赖抓不到的 WorldLog 消息列表。逐年另有统计条（MapStats 计数器差值）。
    /// </summary>
    internal static class Chronicler
    {
        internal static string RootDir = "";
        internal static string WorldDir = "";
        internal static string LineDir = "";
        /// <summary>当前线标签，如 line_02（神鉴与档案都用它标「这是第几线」）。</summary>
        internal static string LineTag { get { return "line_" + _lineIndex.ToString("00"); } }
        internal static string LastMessage = "尚未开始";
        internal static int Recorded;
        internal static long Seq;
        internal static readonly List<string> Recent = new List<string>();

        internal class Entry
        {
            public int year;
            public int month;
            public bool hasDate;
            public string cat = "";
            public string id = "";
            public string body = "";
            public string text = "";
            // 事件的结构化字段（跳地图 / 检索 / 列传的前置）。
            // 旧条目没有这些字段，回载时留空，正文照常显示。
            public string eid = "";     // "K:12|K:34" 之类的稳定实体 id，多实体用 | 分隔
            public string ename = "";   // 写入时的名字快照，同上分隔
            public string sp = "";      // 原始 special1-3，多值用 | 分隔
            public string src = "";     // poll / backfill / derive / hook / system
            public string tpl = "";     // 模板 id
            public int x = -1, y = -1;  // 坐标（没有就不跳地图）
            public long seq;
        }

        internal class KingdomRow
        {
            public string name = "";
            public string king = "";
            public int cities;
            public int founded = -1;
            public int population = -1;
        }

        internal class CityRow
        {
            public string name = "";
            public string kingdom = "";
            public int population = -1;
            public int founded = -1;
        }

        internal static readonly List<Entry> Entries = new List<Entry>();
        internal static readonly List<KingdomRow> KingdomRows = new List<KingdomRow>();
        internal static readonly List<CityRow> CityRows = new List<CityRow>();
        internal static readonly List<string> DeadNames = new List<string>();

        /// <summary>名人登记簿的一行：候选 → 名人 → 亡故（设计定稿 §6.3 / §10.4）。</summary>
        internal class BioRow
        {
            public string name = "";
            public string title = "";
            public string reason = "";
            public string kingdom = "";
            public int first = -1, last = -1, death = -1;
            public int kills = -1, level = -1;      // 来自活档案的采样，没采过就是 -1
            public int reign = -1;                  // 王的在位年数（下任即位年 − 本人即位年）
            public bool lastKing;                   // 亡国之君：一律立传
            public bool miracle;                    // 有过神迹（垂青/降身/赐名/圣痕）→ 无条件立传
            public bool dead { get { return death >= 0; } }
            public int tenure
            {
                get
                {
                    if (reign >= 0) return reign;
                    return first < 0 ? 0 : (last >= 0 ? last : 0) - first + 1;
                }
            }
        }
        internal static readonly List<BioRow> Bios = new List<BioRow>();

        /// <summary>受造者简表：被神点过的无名者/野怪，不占列传，只在人物页底折起来一行一条。</summary>
        internal class ArtifactRow
        {
            public string name = "";
            public string deed = "";
            public int year = -1;
        }
        internal static readonly List<ArtifactRow> Artifacts = new List<ArtifactRow>();

        class PendingRename { public string body, eid, names; public object focus; }
        static readonly Dictionary<string, PendingRename> _pendingRenames = new Dictionary<string, PendingRename>();
        internal static readonly Dictionary<long, int> _cityFounded = new Dictionary<long, int>();

        static string _curWorld = "";
        static string _curDna = "";
        static int _lineIndex = 1;
        static int _maxYear = -1;
        static string _lastEra = "";

        static StreamWriter _jsonl;
        // WAL：每条事件同时写一份冗余日志，后台每秒/每 64 条刷一次；
        // 崩溃后启动时把 WAL 里 seq 更大的行补回 events.jsonl（不改旧条目）。
        static StreamWriter _wal;
        static string _walPath;
        static long _walBytes;
        static int _walSince;
        static readonly object _flushLock = new object();
        static Thread _flushThread;
        static volatile bool _stopFlush;
        static string _crashNote = "";
        static float _flushTimer, _retryTimer, _diffTimer;
        // 有未落盘的内容才写：以前每秒无条件 Flush 一次，空转也在写盘
        static bool _dirty;
        // 换存档/换世界标记：Restart 置位，下一次成功 Init 时强制另起世界线。
        // 修复：以前换档走 Restart→Init→PickLine 会复用旧 line_NN，新世界的记录直接混进旧线。
        static bool _forceNewLine;
        static bool _rewindLogged;
        static int _lastYear = -1;
        static int _lastMonth = -1;

        static Dictionary<long, string> _king = new Dictionary<long, string>();
        static Dictionary<long, string> _city = new Dictionary<long, string>();
        // 城市对象缓存：王国事件要借首都的位置跳地图（王国数据本身没有 x/y）
        static Dictionary<long, object> _cityObjs = new Dictionary<long, object>();
        static readonly Dictionary<long, int> _kingSince = new Dictionary<long, int>();
        static readonly Dictionary<long, int> _kingdomFounded = new Dictionary<long, int>();
        static Dictionary<string, bool> _laws = new Dictionary<string, bool>();
        static Dictionary<long, string> _units = new Dictionary<long, string>();
        static int _unitTick;
        static float _dropTimer;
        static string _lawError = "";
        static readonly Dictionary<string, int> _base = new Dictionary<string, int>();
        static string _listError = "";

        static readonly string[] Months =
        {
            "首春月", "仲春月", "余春月", "新夏月", "盛夏月", "晚夏月",
            "初秋月", "秋半月", "凉秋月", "早冬月", "霜寒月", "暮冬月"
        };

        // ---------- 完整设置：五组，全局 config.json / 本世界 settings.json 两级 ----------
        // 优先级：本世界 > 全局 > 默认值。UI 里每项右侧的小标记点一下切作用域。
        internal enum CfgKind { Bool, Int, Enum, Text }

        internal class SettingDef
        {
            internal string Key, Label, Default;
            internal int Group;
            internal CfgKind Kind;
            internal string[] Options;
            internal SettingDef(string k, string l, int g, CfgKind kd, string d, params string[] opts)
            { Key = k; Label = l; Group = g; Kind = kd; Default = d; Options = opts; }
        }

        internal static readonly string[] CfgGroupNames = { "记录内容", "时间与归档", "输出与保存", "界面与史官", "高级与兼容" };

        internal static readonly string[] CatKeys =
        {
            "kingdom", "crown", "city", "war", "law", "power",
            "unit", "edit", "group", "disaster", "drop", "era_stats"
        };
        internal static readonly string[] CatLabels =
        {
            "王国兴亡", "王位更替", "城市建毁", "战争外交", "法则更替", "神力施放",
            "物种与最爱", "神之编辑", "群体教义", "灾变", "掉落物", "纪元与年总结"
        };

        internal static readonly SettingDef[] Defs =
        {
            new SettingDef("power_mode","神力记录",0,CfgKind.Enum,"阈值","阈值","全记","关"),
            new SettingDef("unclassified","未分类事件照录",0,CfgKind.Bool,"true"),
            new SettingDef("flavor_density","风味密度",0,CfgKind.Enum,"中","关","低","中","高"),
            new SettingDef("flavor_battles","收录：决定性战役",0,CfgKind.Bool,"true"),
            new SettingDef("flavor_extinctions","收录：物种灭绝",0,CfgKind.Bool,"true"),
            new SettingDef("flavor_feats","收录：名人战绩",0,CfgKind.Bool,"true"),
            new SettingDef("flavor_milestones","收录：人口里程碑",0,CfgKind.Bool,"true"),
            new SettingDef("rename_mode","改名入史粒度",0,CfgKind.Enum,"全部","全部","仅国号","关"),
            new SettingDef("rename_delay","改名延迟一年确认",0,CfgKind.Bool,"true"),
            new SettingDef("unit_scan_interval","单位扫描间隔（秒）",0,CfgKind.Int,"5"),
            new SettingDef("unit_cap","单位收录上限",0,CfgKind.Int,"300"),

            new SettingDef("chapter_mode","章节切法",1,CfgKind.Enum,"纪元优先","纪元优先","固定百年"),
            new SettingDef("chapter_years","百年章长",1,CfgKind.Int,"100"),
            new SettingDef("era_merge","纪元合卷阈值（年）",1,CfgKind.Int,"50"),
            new SettingDef("era_split","纪元拆卷阈值（年）",1,CfgKind.Int,"500"),
            new SettingDef("millennium","千年索引",1,CfgKind.Bool,"true"),
            new SettingDef("month_precision","月精度",1,CfgKind.Enum,"全月名","全月名","四季","关"),
            new SettingDef("gap_note","缺卷保留",1,CfgKind.Bool,"true"),

            new SettingDef("output_dir","编年史目录",2,CfgKind.Text,"Chroniclaws"),
            new SettingDef("export_format","导出格式",2,CfgKind.Enum,"md+jsonl","md","md+jsonl","txt"),
            new SettingDef("autosave","自动保存",2,CfgKind.Enum,"成卷","成卷","定时","退出"),
            new SettingDef("autosave_interval","定时间隔（秒）",2,CfgKind.Int,"600"),
            new SettingDef("backup_keep","备份保留（份）",2,CfgKind.Int,"3"),
            new SettingDef("first_backfill","首次补录",2,CfgKind.Bool,"true"),
            new SettingDef("backfill_mark","补录 ⟲ 标记",2,CfgKind.Bool,"true"),
            new SettingDef("auto_archive","终卷自动归档",2,CfgKind.Bool,"false"),
            new SettingDef("archive_manage","编年史管理",2,CfgKind.Text,"按钮"),

            new SettingDef("show_claw","显示史钳",3,CfgKind.Bool,"true"),
            new SettingDef("signoff","卷末落款",3,CfgKind.Bool,"true"),
            new SettingDef("signature","署名",3,CfgKind.Text,"史钳"),
            new SettingDef("theme","正文主题",3,CfgKind.Enum,"素纸","素纸","夜读"),
            new SettingDef("font","正文字体",3,CfgKind.Enum,"雅黑","雅黑","黑体","Noto"),
            new SettingDef("font_size","正文字号",3,CfgKind.Int,"14"),
            new SettingDef("jump_map","条目跳转地图",3,CfgKind.Bool,"true"),

            new SettingDef("power_death_threshold","神力死亡阈值",4,CfgKind.Int,"15"),
            new SettingDef("war_min_size","战争规模下限",4,CfgKind.Int,"20"),
            new SettingDef("flavor_ratio_cap","风味占比上限（%）",4,CfgKind.Int,"30"),
            new SettingDef("notable_tenure","名人：在位年数",4,CfgKind.Int,"20"),
            new SettingDef("notable_kills","名人：击杀数",4,CfgKind.Int,"50"),
            new SettingDef("notable_level","名人：等级",4,CfgKind.Int,"10"),
            new SettingDef("log_check_interval","日志校验间隔（秒）",4,CfgKind.Int,"300"),
            new SettingDef("async_write","异步写盘",4,CfgKind.Bool,"true"),
            new SettingDef("same_frame_merge","同帧合并",4,CfgKind.Bool,"true"),
            new SettingDef("backfill_cap","补录上限",4,CfgKind.Int,"2000"),
            new SettingDef("fsync","强同步 fsync",4,CfgKind.Bool,"false"),
            new SettingDef("wal_roll","WAL 滚切（MB）",4,CfgKind.Int,"5"),
            new SettingDef("crash_notice","崩溃提示",4,CfgKind.Bool,"true"),
            new SettingDef("debug_log","调试日志",4,CfgKind.Bool,"false"),
        };

        static readonly Dictionary<string, string> _globalCfg = new Dictionary<string, string>();
        static readonly Dictionary<string, string> _worldCfg = new Dictionary<string, string>();

        internal static bool CfgBool(string key)
        {
            bool v;
            return bool.TryParse(CfgText(key), out v) ? v : false;
        }

        internal static int CfgInt(string key)
        {
            int v;
            return int.TryParse(CfgText(key), out v) ? v : 0;
        }

        internal static string CfgText(string key)
        {
            string s;
            if (_worldCfg.TryGetValue(key, out s)) return s;
            if (_globalCfg.TryGetValue(key, out s)) return s;
            for (int i = 0; i < Defs.Length; i++) if (Defs[i].Key == key) return Defs[i].Default;
            for (int i = 0; i < CatKeys.Length; i++) if (CatKeys[i] == key) return "true";
            return "";
        }

        internal static bool CfgOptionNext(string key, out string scope)
        {
            SettingDef d = null;
            for (int i = 0; i < Defs.Length; i++) if (Defs[i].Key == key) { d = Defs[i]; break; }
            if (d == null || d.Options == null || d.Options.Length == 0) { scope = ""; return false; }
            string cur = CfgText(key), next = cur;
            for (int i = 0; i < d.Options.Length; i++)
                if (d.Options[i] == cur) { next = d.Options[(i + 1) % d.Options.Length]; break; }
            if (next == cur) next = d.Options[0];
            scope = _worldCfg.ContainsKey(key) ? "本世界" : "全局";
            SetCfg(key, next, scope == "全局");
            return true;
        }

        internal static string CfgScope(string key)
        {
            if (_worldCfg.ContainsKey(key)) return "本世界";
            if (_globalCfg.ContainsKey(key)) return "全局";
            return "默认";
        }

        internal static void SetCfg(string key, string value, bool global)
        {
            Dictionary<string, string> d = global ? _globalCfg : _worldCfg;
            d[key] = value;
            WriteCfgFile(global ? GlobalPath() : SettingsPath(), d);
        }

        /// <summary>设置项右侧的小标记：本世界 ⇄ 全局/默认 来回切。</summary>
        internal static void ToggleCfgScope(string key)
        {
            if (_worldCfg.ContainsKey(key))
            {
                _worldCfg.Remove(key);
                WriteCfgFile(SettingsPath(), _worldCfg);
            }
            else
            {
                _worldCfg[key] = CfgText(key);
                WriteCfgFile(SettingsPath(), _worldCfg);
            }
        }

        internal static bool CatEnabled(string key) { return CfgBool(key); }

        internal static void SetCatEnabled(string key, bool on) { SetCfg(key, on ? "true" : "false", false); }

        static string GlobalPath()
        {
            return string.IsNullOrEmpty(RootDir) ? null : Path.Combine(RootDir, "config.json");
        }

        static string SettingsPath()
        {
            return string.IsNullOrEmpty(WorldDir) ? null : Path.Combine(WorldDir, "settings.json");
        }

        static void LoadSettings()
        {
            try
            {
                _globalCfg.Clear(); _worldCfg.Clear();
                string gp = GlobalPath();
                if (gp != null && File.Exists(gp)) ReadCfg(File.ReadAllText(gp), _globalCfg);
                string p = SettingsPath();
                if (p != null && File.Exists(p)) ReadCfg(File.ReadAllText(p), _worldCfg);
                Debug.Log("[Chroniclaw] 设置已载入 · 全局 " + _globalCfg.Count + " 项 · 本世界 " +
                          _worldCfg.Count + " 项 · 关闭 " + DisabledCatList());
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] LoadSettings: " + e.Message); }
        }

        static void ReadCfg(string s, Dictionary<string, string> into)
        {
            if (string.IsNullOrEmpty(s)) return;
            for (int i = 0; i < Defs.Length; i++) ReadOne(s, Defs[i].Key, Defs[i].Kind, into);
            for (int i = 0; i < CatKeys.Length; i++) ReadOne(s, CatKeys[i], CfgKind.Bool, into);
        }

        static void ReadOne(string s, string key, CfgKind kind, Dictionary<string, string> into)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(
                s, "\"" + System.Text.RegularExpressions.Regex.Escape(key) + "\"\\s*:\\s*(\"[^\"]*\"|true|false|-?\\d+)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success) return;
            string v = m.Groups[1].Value;
            if (v.StartsWith("\"")) v = v.Substring(1, Math.Max(0, v.Length - 2));
            into[key] = v;
        }

        static void WriteCfgFile(string path, Dictionary<string, string> d)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                StringBuilder sb = new StringBuilder("{\"schema\":1");
                foreach (KeyValuePair<string, string> kv in d)
                {
                    bool quoted = false;
                    for (int i = 0; i < Defs.Length; i++)
                        if (Defs[i].Key == kv.Key && (Defs[i].Kind == CfgKind.Text || Defs[i].Kind == CfgKind.Enum)) quoted = true;
                    sb.Append(",\"").Append(Esc(kv.Key)).Append("\":");
                    if (quoted) sb.Append('"').Append(Esc(kv.Value)).Append('"');
                    else sb.Append(kv.Value);
                }
                sb.Append("}");
                File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] 写配置失败: " + e.Message); }
        }

        static string DisabledCatList()
        {
            List<string> xs = new List<string>();
            for (int i = 0; i < CatKeys.Length; i++) if (!CatEnabled(CatKeys[i])) xs.Add(CatKeys[i]);
            return xs.Count == 0 ? "无" : string.Join(",", xs.ToArray());
        }

        static string CatKeyOf(string cat)
        {
            switch (cat)
            {
                case "kingdom": return "kingdom";
                case "crown": return "crown";
                case "city": return "city";
                case "war": case "diplo": return "war";
                case "law": return "law";
                case "power": return "power";
                case "unit": return "unit";
                case "edit": return "edit";
                case "group": return "group";
                case "disaster": return "disaster";
                case "drop": return "drop";
                case "era": case "stats": return "era_stats";
                default: return "";   // system / gap_note 等骨架说明不受开关影响
            }
        }

        static readonly string[] Counters =
        {
            "kingdomsCreated","kingdomsDestroyed","citiesCreated","citiesDestroyed",
            "warsStarted","peacesMade","religionsCreated","culturesCreated","languagesCreated",
            "clansCreated","clansDestroyed","alliancesMade","alliancesDissolved","deaths"
        };

        // ---------- 初始化 ----------

        internal static void Init()
        {
            try
            {
                string gameRoot = Path.GetDirectoryName(Application.dataPath.TrimEnd('\\', '/'));
                RootDir = Path.Combine(gameRoot, "Chroniclaws");
                Directory.CreateDirectory(RootDir);

                // 异常中断提示：正常退出会删掉 _running；还在就说明上次没走 Shutdown。
                try
                {
                    string run = Path.Combine(RootDir, "_running");
                    if (File.Exists(run))
                    {
                        if (string.IsNullOrEmpty(_crashNote) && CfgBool("crash_notice"))
                            _crashNote = "上次异常中断，已恢复至第 " + GameBridge.Year + " 年";
                        File.Delete(run);
                    }
                    File.WriteAllText(run, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                }
                catch { }

                GameBridge.Init();
                File.WriteAllText(Path.Combine(RootDir, "_selfcheck.txt"), GameBridge.SelfCheckReport(), Encoding.UTF8);

                // 门槛：地图已装载 + 世界名非空 + 年份已可读。
                // 载入过程中（读图约 12 秒）世界名已经出现、年份仍是 -1，若此时初始化，
                // 基线会建在「半张图」上，随后的 LifeDna 变化还会把世界线切走 —— 必须先等年份就绪。
                if (!GameBridge.MapOk || string.IsNullOrEmpty(GameBridge.WorldName) || GameBridge.Year < 0)
                {
                    LastMessage = "等待世界载入…（地图=" + (GameBridge.MapOk ? "已装载" : "无") +
                                  " · 名=" + (string.IsNullOrEmpty(GameBridge.WorldName) ? "空" : GameBridge.WorldName) +
                                  " · 年=" + GameBridge.Year + "）";
                    return;
                }

                string world = Sanitize(GameBridge.WorldName);
                WorldDir = Path.Combine(RootDir, world);
                WriteWorldInfo();
                LoadSettings();
                PickLine();
                if (_forceNewLine)
                {
                    _lineIndex++;
                    LineDir = Path.Combine(WorldDir, "line_" + _lineIndex.ToString("00"));
                    _forceNewLine = false;
                    Debug.Log("[Chroniclaw] 换档另起 " + LineDir + " · dna=" + GameBridge.LifeDna);
                }
                Directory.CreateDirectory(LineDir);
                OpenFiles();
                WriteMeta(null, null);
                Registry.Load(LineDir);          // 活档案，只认本线（跨线会串身份）
                // 首次装 mod（这个世界一条记录都没有）时，把游戏自带历史库的残存记录补进书；
                // 已有记录的世界绝不补，避免和此前逐条记下的事件重复。
                Backfill();
                LoadHistory();          // 把同世界所有旧线的条目并进书页（否则重启后看着像历史丢了）
                RebuildMillenniumIndex();
                _maxYear = LastYear(Path.Combine(LineDir, "events.jsonl"));
                if (GameBridge.Year > _maxYear) _maxYear = GameBridge.Year;
                _rewindLogged = false;
                Debug.Log("[Chroniclaw] Init _maxYear=" + _maxYear + " · year=" + GameBridge.Year + " · " + LineDir);
                _curWorld = GameBridge.WorldName;
                _curDna = GameBridge.LifeDna;
                if (_crashNote.StartsWith("上次异常中断", StringComparison.Ordinal) && GameBridge.Year >= 0)
                    _crashNote = "上次异常中断，已恢复至第 " + GameBridge.Year.ToString("N0") + " 年";

                Baseline();

                // 每局第一次进入世界时，把游戏内容清单倒出来一份（只读）
                if (!GameDumper.Done) GameDumper.DumpAll();

                // 神力钩子：世界就绪后再挂，确保神力资产已加载
                PowerHook.Install();

                LastMessage = "记录中 · " + world + " · line_" + _lineIndex.ToString("00");
                Debug.Log("[Chroniclaw] Init OK · " + world + " · line_" + _lineIndex.ToString("00") +
                          " · 第 " + GameBridge.Year + " 年 · dna=" + GameBridge.LifeDna);
            }
            catch (Exception e)
            {
                LastMessage = "初始化失败：" + e.Message;
                Debug.LogError("[Chroniclaw] Init: " + e);
            }
        }

        /// <summary>选一条世界线：已有 line_NN 里取编号最大的继续写，没有就从 01 开始。</summary>
        static void PickLine()
        {
            int max = 0;
            try
            {
                if (!string.IsNullOrEmpty(WorldDir) && Directory.Exists(WorldDir))
                {
                    string[] dirs = Directory.GetDirectories(WorldDir, "line_*");
                    for (int i = 0; i < dirs.Length; i++)
                    {
                        string name = Path.GetFileName(dirs[i]);
                        int n;
                        if (int.TryParse(name.Substring(5), out n) && n > max) max = n;
                    }
                }
            }
            catch { }
            _lineIndex = max > 0 ? max : 1;
            LineDir = Path.Combine(WorldDir, "line_" + _lineIndex.ToString("00"));
        }

        /// <summary>读档回退：不覆盖旧卷，另起一条世界线。</summary>
        static void Branch(string why)
        {
            CloseWriters();

            int prev = _maxYear;
            _lineIndex++;
            LineDir = Path.Combine(WorldDir, "line_" + _lineIndex.ToString("00"));
            Directory.CreateDirectory(Path.Combine(LineDir, "卷"));

            _king.Clear(); _city.Clear(); _base.Clear(); _kingSince.Clear();
            _knownUids.Clear();
            Entries.Clear(); Recent.Clear(); KingdomRows.Clear(); CityRows.Clear(); DeadNames.Clear();
            Seq = 0;
            _chapYear = -1;
            _maxYear = GameBridge.Year;

            WriteMeta("line_" + (_lineIndex - 1).ToString("00"),
                      "读档回退 " + prev + " → " + GameBridge.Year);
            Debug.Log("[Chroniclaw] Branch " + why + " → line_" + _lineIndex.ToString("00") +
                      "（" + prev + " → " + GameBridge.Year + "）");
            OpenFiles();
            // 另起一线后，书页要把**所有线**重新并进来。
            Registry.Reset(LineDir);         // 新线从零建档，不继承旧线的末王与国教
            // 否则 Branch 时清空的 Entries 只剩新线内容，作者会以为「刚做的事没进历史」
            // （实际都写在 events.jsonl 里，只是界面看不到）。
            LoadHistory();
            RebuildMillenniumIndex();
            Baseline();
            LastMessage = "另起一线 · line_" + _lineIndex.ToString("00");
        }

        static void WriteMeta(string branchOf, string reason)
        {
            try
            {
                string p = Path.Combine(LineDir, "meta.json");
                if (File.Exists(p)) return;
                StringBuilder sb = new StringBuilder();
                sb.Append("{\"schema\":1,\"line\":\"line_").Append(_lineIndex.ToString("00")).Append("\"");
                sb.Append(",\"world\":\"").Append(Esc(GameBridge.WorldName)).Append("\"");
                sb.Append(",\"life_dna\":\"").Append(Esc(GameBridge.LifeDna)).Append("\"");
                sb.Append(",\"start_year\":").Append(GameBridge.Year);
                sb.Append(",\"branch_of\":").Append(branchOf == null ? "null" : "\"" + branchOf + "\"");
                sb.Append(",\"reason\":").Append(reason == null ? "null" : "\"" + Esc(reason) + "\"");
                sb.Append(",\"created\":\"").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("\"}");
                File.WriteAllText(p, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        // ---------- world.json / 百年快照 / 千年索引 ----------

        static int _lastSnapshotYear = -1;
        static int _millennium = -1;

        static void WriteWorldInfo()
        {
            try
            {
                string p = Path.Combine(WorldDir, "world.json");
                if (File.Exists(p)) return;
                object box = GameBridge.MapBox();
                StringBuilder sb = new StringBuilder("{\"schema\":1");
                sb.Append(",\"name\":\"").Append(Esc(GameBridge.WorldName)).Append('"');
                sb.Append(",\"life_dna\":\"").Append(Esc(GameBridge.LifeDna)).Append('"');
                Type boxType = box == null ? GameBridge.FindTypePublic("MapBox") : box.GetType();
                sb.Append(",\"width\":").Append(GameBridge.StaticInt(boxType, "width"));
                sb.Append(",\"height\":").Append(GameBridge.StaticInt(boxType, "height"));
                sb.Append(",\"first_year\":").Append(GameBridge.Year);
                sb.Append(",\"created\":\"").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("\"}");
                File.WriteAllText(p, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] world.json: " + e.Message); }
        }

        static string JsonNames(List<string> xs)
        {
            StringBuilder sb = new StringBuilder("[");
            for (int i = 0; i < xs.Count && i < 30; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('"').Append(Esc(xs[i])).Append('"');
            }
            return sb.Append(']').ToString();
        }

        static List<string> GroupNames(string field)
        {
            List<string> xs = new List<string>();
            try
            {
                IList list = GameBridge.GetList(field);
                if (list == null) return xs;
                for (int i = 0; i < list.Count && xs.Count < 30; i++)
                {
                    string n = list[i] == null ? "" : MetaObjName(list[i]);
                    if (!string.IsNullOrEmpty(n)) xs.Add(n);
                }
            }
            catch { }
            return xs;
        }

        // ---------- 编年史管理：归档 / 抹除三步 / 导出 ----------
        static int _discardStep;

        static void CloseWriters()
        {
            try
            {
                Flush();
                CloseChapter();
                if (_jsonl != null) { _jsonl.Dispose(); _jsonl = null; }
                if (_wal != null) { _wal.Dispose(); _wal = null; }
            }
            catch { }
        }

        static void CloseAllFiles() { CloseWriters(); }

        internal static string DiscardHint()
        {
            return "抹除 " + _discardStep + "/3" + (_discardStep == 2 ? "（再点一次确认）" : "");
        }

        internal static void ArchiveCurrent()
        {
            if (string.IsNullOrEmpty(WorldDir) || !Directory.Exists(WorldDir)) return;
            try
            {
                CloseAllFiles();
                string parent = Path.Combine(RootDir, "_archive");
                Directory.CreateDirectory(parent);
                string dest = Path.Combine(parent, Sanitize(GameBridge.WorldName) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                Directory.Move(WorldDir, dest);
                Debug.Log("[Chroniclaw] 已归档 → " + dest);
                LastMessage = "已归档 · " + Path.GetFileName(dest);
                Restart();
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] 归档失败: " + e.Message); }
        }

        /// <summary>抹除三步：点三次才真移走；移走的是软删除，仍能在 _discarded 找回。</summary>
        internal static void DiscardCurrent()
        {
            _discardStep++;
            if (_discardStep < 3) return;
            _discardStep = 0;
            if (string.IsNullOrEmpty(WorldDir) || !Directory.Exists(WorldDir)) return;
            try
            {
                CloseAllFiles();
                string parent = Path.Combine(RootDir, "_discarded");
                Directory.CreateDirectory(parent);
                string dest = Path.Combine(parent, DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Sanitize(GameBridge.WorldName));
                Directory.Move(WorldDir, dest);
                Debug.Log("[Chroniclaw] 已软删除 → " + dest);
                LastMessage = "已抹除（可从 _discarded 找回）";
                Restart();
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] 抹除失败: " + e.Message); }
        }

        internal static void ExportCurrent()
        {
            if (string.IsNullOrEmpty(WorldDir) || !Directory.Exists(WorldDir)) return;
            try
            {
                Flush();
                string parent = Path.Combine(RootDir, "_exports");
                Directory.CreateDirectory(parent);
                string dest = Path.Combine(parent, Sanitize(GameBridge.WorldName) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                Directory.CreateDirectory(dest);
                string fmt = CfgText("export_format");
                StringBuilder md = new StringBuilder("# " + GameBridge.WorldName + I18n.T(" · 世界编年史") + Environment.NewLine);
                StringBuilder txt = new StringBuilder();
                StringBuilder events = new StringBuilder();
                string[] lines = Directory.GetDirectories(WorldDir, "line_*");
                Array.Sort(lines, StringComparer.Ordinal);
                for (int d = 0; d < lines.Length; d++)
                {
                    string volDir = Path.Combine(lines[d], "卷");
                    if (Directory.Exists(volDir))
                    {
                        string[] vols = Directory.GetFiles(volDir, "*.md");
                        Array.Sort(vols, StringComparer.Ordinal);
                        for (int v = 0; v < vols.Length; v++)
                        {
                            // 自己的 StreamWriter 以 FileShare.Read 占着当前卷，直接 ReadAllText 会撞
                            // Sharing violation（踩过）；必须 FileShare.ReadWrite 自读。
                            using (FileStream fs = new FileStream(vols[v], FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                            using (StreamReader rd = new StreamReader(fs, Encoding.UTF8))
                                md.AppendLine(I18n.TranslateText(rd.ReadToEnd())).AppendLine();
                        }
                    }
                    string ef = Path.Combine(lines[d], "events.jsonl");
                    if (File.Exists(ef))
                    {
                        using (FileStream fs = new FileStream(ef, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (StreamReader rd = new StreamReader(fs, Encoding.UTF8))
                        {
                            string ln;
                            while ((ln = rd.ReadLine()) != null)
                            {
                                events.AppendLine(ln);   // jsonl 永远保留中文原文，不回改
                                Entry e = ParseEntry(ln);
                                if (e != null) txt.AppendLine(I18n.T(e.text));
                            }
                        }
                    }
                }
                if (fmt == "txt") File.WriteAllText(Path.Combine(dest, "chronicle.txt"), txt.ToString(), Encoding.UTF8);
                else
                {
                    File.WriteAllText(Path.Combine(dest, "chronicle.md"), md.ToString(), Encoding.UTF8);
                    if (fmt == "md+jsonl")
                        File.WriteAllText(Path.Combine(dest, "events.jsonl"), events.ToString(), Encoding.UTF8);
                }
                Debug.Log("[Chroniclaw] 已导出 " + fmt + " → " + dest);
                LastMessage = "已导出 · " + fmt;
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] 导出失败: " + e.Message); }
        }

        internal static void ManageArchives() { ExportCurrent(); }

        internal static void TestSnapshot() { MaybeSnapshot(100); }

        static void MaybeSnapshot(int year)
        {
            if (year <= 0 || year % 100 != 0 || year == _lastSnapshotYear) return;
            _lastSnapshotYear = year;
            BuildBios();
            try
            {
                StringBuilder sb = new StringBuilder("{\"schema\":1,\"year\":").Append(year);
                sb.Append(",\"population\":").Append(GameBridge.StatInt("population"));
                List<string> kn = new List<string>();
                for (int i = 0; i < KingdomRows.Count && i < 30; i++)
                    kn.Add(KingdomRows[i].name + (string.IsNullOrEmpty(KingdomRows[i].king) ? "" : "（王：" + KingdomRows[i].king + "）"));
                sb.Append(",\"kingdoms\":").Append(JsonNames(kn));
                sb.Append(",\"cities\":").Append(CityRows.Count);
                sb.Append(",\"religions\":").Append(JsonNames(GroupNames("religions")));
                sb.Append(",\"cultures\":").Append(JsonNames(GroupNames("cultures")));
                sb.Append(",\"languages\":").Append(JsonNames(GroupNames("languages")));
                sb.Append(",\"clans\":").Append(JsonNames(GroupNames("clans")));
                List<string> bios = new List<string>();
                for (int i = 0; i < Bios.Count && i < 30; i++)
                    bios.Add(Bios[i].name + "（" + Bios[i].tenure + "年）");
                sb.Append(",\"notables\":").Append(JsonNames(bios));
                sb.Append(",\"deaths\":{");
                string[] deathKeys = { "deaths", "deaths_explosion", "deaths_fire", "deaths_divine",
                                       "deaths_plague", "deaths_eaten", "deaths_gravity" };
                for (int i = 0; i < deathKeys.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append('"').Append(deathKeys[i]).Append("\":").Append(GameBridge.StatAuto(deathKeys[i]));
                }
                sb.Append("}}");
                string text = sb.ToString();
                string dir = Path.Combine(LineDir, "卷");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "snapshot_" + year.ToString("0000") + ".json"), text, Encoding.UTF8);
                File.WriteAllText(Path.Combine(LineDir, "snapshot.json"), text, Encoding.UTF8);
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] snapshot: " + e.Message); }
        }

        /// <summary>千年索引：每 1000 年一页，只放统计与大事索引（派生文件，可随时重造）。</summary>
        static void RebuildMillenniumIndex()
        {
            try
            {
                if (string.IsNullOrEmpty(LineDir) || !CfgBool("millennium")) return;
                List<Entry> es = Entries;
                int[] blocks = new int[es.Count];
                int n = 0;
                for (int i = 0; i < es.Count; i++)
                {
                    int b = es[i].year <= 0 ? 0 : (es[i].year / 1000) * 1000;
                    if (n == 0 || blocks[n - 1] != b) blocks[n++] = b;
                }
                StringBuilder sb = new StringBuilder("# 千年索引 · ").Append(GameBridge.WorldName).AppendLine();
                sb.AppendLine();
                int pos = 0;
                for (int k = 0; k < n; k++)
                {
                    int b = blocks[k];
                    sb.AppendLine("## 第 " + (b / 1000 + 1).ToString("N0") + " 千年（第 " +
                                  b.ToString("N0") + "–" + (b + 999).ToString("N0") + " 年）");
                    sb.AppendLine();
                    int cnt = 0;
                    while (pos < es.Count)
                    {
                        int eb = es[pos].year <= 0 ? 0 : (es[pos].year / 1000) * 1000;
                        if (eb != b) break;
                        Entry e = es[pos++];
                        string line = e.text.Length > 80 ? e.text.Substring(0, 80) + "…" : e.text;
                        sb.AppendLine("- 第 " + e.year.ToString("N0") + " 年 · " + line);
                        cnt++;
                        if (cnt > 3000) break;
                    }
                    sb.AppendLine();
                }
                File.WriteAllText(Path.Combine(LineDir, "00_千年索引.md"), sb.ToString(), Encoding.UTF8);
                _millennium = es.Count > 0 ? es[es.Count - 1].year / 1000 : 0;
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] 千年索引: " + e.Message); }
        }

        /// <summary>取日志文件里出现过的最大年份，用来判断读档回退。</summary>
        static int LastYear(string path)
        {
            try
            {
                if (!File.Exists(path)) { Debug.Log("[Chroniclaw] LastYear: 文件不存在 " + path); return -1; }
                // 不能用 File.ReadAllBytes：自己的 StreamWriter 已以 FileShare.Read 占着文件，
                // ReadAllBytes 会吃 Sharing violation，让 LastYear 从上线起一直静默失败。
                byte[] all;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    all = new byte[fs.Length];
                    int read = 0;
                    while (read < all.Length)
                    {
                        int n = fs.Read(all, read, all.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                }
                int from = Math.Max(0, all.Length - 8192);
                string tail = Encoding.UTF8.GetString(all, from, all.Length - from);
                int i = tail.LastIndexOf("\"year\":", StringComparison.Ordinal);
                if (i < 0) { Debug.Log("[Chroniclaw] LastYear: 尾部无 year 键（" + all.Length + "B）"); return -1; }
                i += 7;
                int j = i;
                while (j < tail.Length && (char.IsDigit(tail[j]) || tail[j] == '-')) j++;
                int v;
                if (int.TryParse(tail.Substring(i, j - i), out v))
                {
                    Debug.Log("[Chroniclaw] LastYear=" + v + "（tail " + (all.Length - from) + "B）");
                    return v;
                }
                Debug.Log("[Chroniclaw] LastYear: 解析失败 片段=" + tail.Substring(i, Math.Max(0, Math.Min(40, tail.Length - i))));
                return -1;
            }
            catch (Exception ex) { Debug.LogWarning("[Chroniclaw] LastYear 失败 " + ex.Message); return -1; }
        }

        static string Sanitize(string s)
        {            char[] bad = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(s);
            for (int i = 0; i < sb.Length; i++)
                for (int j = 0; j < bad.Length; j++)
                    if (sb[i] == bad[j]) sb[i] = '_';
            return sb.ToString().Trim();
        }

        static void OpenFiles()
        {
            string jsonl = Path.Combine(LineDir, "events.jsonl");

            if (File.Exists(jsonl)) Seq = RepairTail(jsonl);
            ReplayWal(jsonl);
            _jsonl = new StreamWriter(new FileStream(jsonl, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                                      new UTF8Encoding(false));
            _jsonl.AutoFlush = false;

            _walPath = Path.Combine(LineDir, "events.wal");
            _wal = new StreamWriter(new FileStream(_walPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                                    new UTF8Encoding(false));
            _wal.AutoFlush = false;
            _walBytes = new FileInfo(_walPath).Length;
            _walSince = 0;
            StartFlushThread();

            Directory.CreateDirectory(Path.Combine(LineDir, "卷"));
        }

        /// <summary>崩溃恢复：WAL 里 seq 大于主文件最后 seq 的完整行补回去；坏尾行丢弃。</summary>
        static void ReplayWal(string jsonl)
        {
            try
            {
                string[] wals = Directory.GetFiles(Path.GetDirectoryName(jsonl), "*.wal");
                long maxSeq = Seq;
                List<string> pending = new List<string>();
                for (int w = 0; w < wals.Length; w++)
                {
                    using (FileStream fs = new FileStream(wals[w], FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (StreamReader rd = new StreamReader(fs, Encoding.UTF8))
                    {
                        string ln;
                        while ((ln = rd.ReadLine()) != null)
                        {
                            if (ln.IndexOf("\"seq\":", StringComparison.Ordinal) < 0) continue;
                            int p = ln.IndexOf("\"seq\":", StringComparison.Ordinal) + 6;
                            int q = p;
                            while (q < ln.Length && char.IsDigit(ln[q])) q++;
                            long s;
                            if (!long.TryParse(ln.Substring(p, q - p), out s)) continue;
                            if (s <= maxSeq) continue;
                            pending.Add(ln);
                            maxSeq = s;
                        }
                    }
                }
                if (pending.Count > 0)
                {
                    using (FileStream fs = new FileStream(jsonl, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    using (StreamWriter sw = new StreamWriter(fs, new UTF8Encoding(false)))
                        for (int i = 0; i < pending.Count; i++) sw.WriteLine(pending[i]);
                    Debug.Log("[Chroniclaw] WAL 恢复 " + pending.Count + " 条 → " + jsonl);
                    if (CfgBool("crash_notice"))
                        _crashNote = "上次异常中断，已恢复至第 " + GameBridge.Year + " 年（补回 " + pending.Count + " 条）";
                }
                for (int w = 0; w < wals.Length; w++)
                {
                    try { File.Move(wals[w], wals[w] + ".done-" + DateTime.Now.ToString("yyyyMMdd_HHmmss")); }
                    catch { }
                }
                Seq = Math.Max(Seq, maxSeq);
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] WAL 恢复失败: " + e.Message); }
        }

        static void StartFlushThread()
        {
            if (_flushThread != null && _flushThread.IsAlive) return;
            _stopFlush = false;
            _flushThread = new Thread(delegate ()
            {
                while (!_stopFlush)
                {
                    Thread.Sleep(1000);
                    try { Flush(); } catch { }
                }
            });
            _flushThread.IsBackground = true;
            _flushThread.Start();
        }

        static void WalWrite(string line)
        {
            try
            {
                if (_wal == null) return;
                _wal.WriteLine(line);
                _walBytes += Encoding.UTF8.GetByteCount(line) + 2;
                _walSince++;
                int every = Math.Max(8, 64);
                if (_walSince >= every) FlushWal();
                int rollMb = Math.Max(1, CfgInt("wal_roll"));
                if (_walBytes > rollMb * 1024 * 1024) RollWal();
            }
            catch { }
        }

        static void FlushWal()
        {
            try
            {
                if (_wal == null) return;
                _wal.Flush();
                ((FileStream)_wal.BaseStream).Flush(CfgBool("fsync"));
                _walSince = 0;
            }
            catch { }
        }

        static void RollWal()
        {
            try
            {
                FlushWal();
                _wal.Dispose();
                string done = Path.Combine(LineDir, "events_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".wal");
                File.Move(_walPath, done);
                _wal = new StreamWriter(new FileStream(_walPath, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite),
                                        new UTF8Encoding(false));
                _wal.AutoFlush = false;
                _walBytes = 0;
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] WAL 滚切失败: " + e.Message); }
        }

        // ---------- 首次补录：把游戏自带历史库的残存之记补进书 ----------
        // 设计定稿 §8：src=backfill；旧条目永不回改。游戏历史库是 db.DBGetter 的
        // 静态读口（最近 2000 条结构化 WorldLogMessage，带 x/y/单位/王国 id），
        // 只在「这个世界从没有过我们的记录」时读一次，不进帧循环。

        class LogRow
        {
            public int year, month, ts;
            public string id = "", s1 = "", s2 = "", s3 = "";
            public string cat = "system", tpl = "", body = "", eid = "", names = "", sp = "";
            public int x = -1, y = -1;
        }

        static string BackfillFlag()
        {
            return string.IsNullOrEmpty(WorldDir) ? null : Path.Combine(WorldDir, "_backfilled.txt");
        }

        /// <summary>已经写进书里的事件（年|正文），补录时逐条比对，绝不重复、绝不回改旧条目。</summary>
        static HashSet<string> ExistingEventKeys()
        {
            HashSet<string> keys = new HashSet<string>();
            try
            {
                if (string.IsNullOrEmpty(WorldDir) || !Directory.Exists(WorldDir)) return keys;
                string[] dirs = Directory.GetDirectories(WorldDir, "line_*");
                for (int d = 0; d < dirs.Length; d++)
                {
                    string f = Path.Combine(dirs[d], "events.jsonl");
                    if (!File.Exists(f)) continue;
                    using (FileStream fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (StreamReader rd = new StreamReader(fs, Encoding.UTF8))
                    {
                        string ln;
                        while ((ln = rd.ReadLine()) != null)
                        {
                            Entry e = ParseEntry(ln);
                            if (e != null) keys.Add(e.year + "|" + e.text);
                        }
                    }
                }
            }
            catch { }
            return keys;
        }

        internal static void Backfill()
        {
            try
            {
                if (!CfgBool("first_backfill")) return;
                string flag = BackfillFlag();
                if (flag != null && File.Exists(flag)) return;   // 这个世界已经补过，绝不再补
                IList logs = GameBridge.GetWorldLogMessages();
                if (logs == null) { Debug.Log("[Chroniclaw] 历史库不可读，跳过首次补录"); return; }

                List<LogRow> rows = new List<LogRow>();
                int guard = 0;
                int cap = Math.Max(100, CfgInt("backfill_cap"));
                for (int i = 0; i < logs.Count && guard < cap; i++, guard++)
                {
                    object msg = null;
                    try { msg = logs[i]; } catch { continue; }
                    if (msg == null) continue;
                    LogRow r = new LogRow();
                    r.ts = GameBridge.LogInt(msg, "timestamp");
                    r.year = r.ts / 60 + 1;
                    r.month = (r.ts % 60) / 5 + 1;
                    if (r.month < 1) r.month = 1;
                    if (r.month > 12) r.month = 12;
                    r.id = GameBridge.LogStr(msg, "asset_id");
                    r.s1 = GameBridge.LogStr(msg, "special1");
                    r.s2 = GameBridge.LogStr(msg, "special2");
                    r.s3 = GameBridge.LogStr(msg, "special3");
                    r.x = GameBridge.LogInt(msg, "x", -1);
                    r.y = GameBridge.LogInt(msg, "y", -1);
                    long kid = GameBridge.LogLong(msg, "kingdom_id", -1);
                    long uid = GameBridge.LogLong(msg, "unit_id", -1);
                    if (kid > 0) r.eid = "K:" + kid;
                    else if (uid > 0) r.eid = "U:" + uid;
                    r.names = Join3(r.s1, r.s2, r.s3);
                    r.sp = r.names;
                    RenderLog(r);
                    if (!string.IsNullOrEmpty(r.body)) rows.Add(r);
                }
                rows.Sort(delegate (LogRow a, LogRow b) { return a.ts.CompareTo(b.ts); });

                HashSet<string> seen = ExistingEventKeys();
                int first = -1, last = -1, added = 0;
                for (int i = 0; i < rows.Count; i++)
                {
                    LogRow r = rows[i];
                    string key = r.year + "|" + MonthText(r.year, r.month) + r.body;
                    if (seen.Contains(key)) continue;
                    seen.Add(key);
                    if (first < 0) first = r.year;
                    last = r.year;
                    added++;
                    EmitEx(r.cat, r.id,
                           CfgBool("backfill_mark") ? "⟲ " + r.body : r.body, true, r.year, r.month,
                           "backfill", r.tpl, r.eid, r.names, r.sp, r.x, r.y);
                }
                if (added == 0)
                {
                    Debug.Log("[Chroniclaw] 首次补录 · 历史库 " + logs.Count + " 条，无新条目（已记全）");
                    return;
                }

                // 缺卷说明：装 mod 前后的空档留一页，不补写、不掩盖（设计定稿 §4.3）
                int live = GameBridge.Year;
                if (live > 0 && CfgBool("gap_note"))
                {
                    int gapFrom = last >= 0 ? last + 1 : 1;
                    if (live - gapFrom >= 1)
                    {
                        int gapTo = live - 1;
                        string note = "第 " + gapFrom.ToString("N0") + " – " + gapTo.ToString("N0") +
                                      " 年，共 " + (gapTo - gapFrom + 1).ToString("N0") +
                                      " 年，无卷。史钳自第 " + live.ToString("N0") + " 年始录。" +
                                      (first >= 0
                                        ? "此前之事，唯存档中残存之记，已尽数补入，不足者留白。"
                                        : "此前之事，无记可考，留白。");
                        WriteMd(gapFrom, note);
                        EmitEx("system", "gap_note", note, false, gapFrom, -1,
                               "derive", "gap", "", "", "", -1, -1);
                    }
                }
                if (flag != null) File.WriteAllText(flag, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                Flush();
                Debug.Log("[Chroniclaw] 首次补录 · 历史库 " + logs.Count + " 条 → 入书 " + added +
                          " 条（第 " + first + "–" + last + " 年）");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Chroniclaw] 首次补录失败（不影响后续记录）: " + e.Message);
            }
        }

        static string Join3(string a, string b, string c)
        {
            List<string> xs = new List<string>();
            if (!string.IsNullOrEmpty(a)) xs.Add(a);
            if (!string.IsNullOrEmpty(b)) xs.Add(b);
            if (!string.IsNullOrEmpty(c)) xs.Add(c);
            return string.Join("|", xs.ToArray());
        }

        static string LogLocale(string id)
        {
            string[] keys = { "disaster_" + id, "world_log_" + id, id };
            for (int i = 0; i < keys.Length; i++)
            {
                string s = GameBridge.LocText(keys[i]);
                if (!string.IsNullOrEmpty(s) && s != keys[i]) return s;
            }
            return id;
        }

        /// <summary>游戏日志键 → 史书口吻的一句话。未知键原样保留 special1-3（宁可难看，不可丢失）。</summary>
        static void RenderLog(LogRow r)
        {
            string a = r.s1, b = r.s2, c = r.s3;
            string id = r.id;
            r.tpl = id;
            if (id == "kingdom_new") { r.cat = "kingdom"; r.body = a + " 立国。"; }
            else if (id == "kingdom_destroyed") { r.cat = "kingdom"; r.body = a + " 亡。"; }
            else if (id == "kingdom_shattered" || id == "kingdom_fractured") { r.cat = "kingdom"; r.body = a + " 分裂。"; }
            else if (id == "city_new") { r.cat = "city"; r.body = a + " 建城。"; }
            else if (id == "city_destroyed") { r.cat = "city"; r.body = a + " 毁。"; }
            else if (id == "log_city_revolted") { r.cat = "city"; r.body = a + " 叛。"; }
            else if (id == "king_new") { r.cat = "crown"; r.body = a + " 王 " + b + " 即位。"; }
            else if (id == "king_dead") { r.cat = "crown"; r.body = a + " 王 " + b + " 崩。"; }
            else if (id == "king_killed") { r.cat = "crown"; r.body = a + " 王 " + b + " 遇弑。"; r.tpl = "king_killed"; }
            else if (id == "king_fled_city" || id == "king_fled_capital") { r.cat = "crown"; r.body = a + " 王 " + b + " 弃都。"; }
            else if (id == "diplomacy_war_started") { r.cat = "war"; r.body = a + " 向 " + b + " 宣战。"; r.tpl = "war_start"; }
            else if (id == "total_war_started") { r.cat = "war"; r.body = a + " 向世间宣战。"; }
            else if (id == "diplomacy_war_ended") { r.cat = "war"; r.body = a + " 罢兵言和。"; }
            else if (id == "alliance_new") { r.cat = "diplo"; r.body = a + " 与 " + b + " 结盟。"; }
            else if (id == "alliance_dissolved") { r.cat = "diplo"; r.body = a + " 与 " + b + " 解盟。"; }
            else if (id == "kingdom_royal_clan_new") { r.cat = "clan"; r.body = a + " 立王室氏族 " + b + "。"; }
            else if (id == "kingdom_royal_clan_changed") { r.cat = "clan"; r.body = a + " 王室氏族改称 " + b + "。"; }
            else if (id == "kingdom_royal_clan_dead") { r.cat = "clan"; r.body = a + " 王室氏族 " + b + " 绝。"; }
            else if (id == "favorite_dead") { r.cat = "unit"; r.body = "神之所爱 " + a + " 亡故。"; }
            else if (id == "favorite_killed") { r.cat = "unit"; r.body = "神之所爱 " + a + " 遇害。"; }
            else if (id.StartsWith("disaster_", StringComparison.Ordinal))
            {
                r.cat = "disaster";
                r.body = "灾「" + LogLocale(id.Substring("disaster_".Length)) + "」降于世间" +
                         (string.IsNullOrEmpty(a) ? "。" : "，" + a + "。");
            }
            else
            {
                string extra = Join3(a, b, c).Replace("|", "，");
                r.body = "旧事「" + LogLocale(id) + "」" + (string.IsNullOrEmpty(extra) ? "。" : "，" + extra + "。");
            }
        }

        // ---------- 历史回载：把同一个世界所有 line_NN 的条目并进书页 ----------
        // 以前 Entries 只装「本次会话写下的」，重启后旧线条目在磁盘上、书页里看不见，
        // 作者以为是历史丢了。这里一次读全（按年/月排序），新条目照常追加。

        static void LoadHistory()
        {
            try
            {
                Entries.Clear();
                if (string.IsNullOrEmpty(WorldDir) || !Directory.Exists(WorldDir)) return;

                string[] dirs = Directory.GetDirectories(WorldDir, "line_*");
                Array.Sort(dirs, StringComparer.Ordinal);

                List<Entry> all = new List<Entry>();
                for (int d = 0; d < dirs.Length; d++)
                {
                    string f = Path.Combine(dirs[d], "events.jsonl");
                    if (!File.Exists(f)) continue;
                    try
                    {
                        using (FileStream fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (StreamReader rd = new StreamReader(fs, Encoding.UTF8))
                        {
                            string ln;
                            while ((ln = rd.ReadLine()) != null)
                            {
                                Entry e = ParseEntry(ln);
                                if (e != null) all.Add(e);
                            }
                        }
                    }
                    catch (Exception ex) { Debug.LogWarning("[Chroniclaw] LoadHistory 读 " + f + " 失败: " + ex.Message); }
                }

                all.Sort(delegate (Entry a, Entry b)
                {
                    if (a.year != b.year) return a.year.CompareTo(b.year);
                    if (a.month != b.month) return a.month.CompareTo(b.month);
                    return 0;
                });

                int skip = Math.Max(0, all.Count - 3000);
                for (int i = skip; i < all.Count; i++) Entries.Add(all[i]);
                Recorded = all.Count;
                Debug.Log("[Chroniclaw] LoadHistory · " + all.Count + " 条 · 来自 " + dirs.Length + " 条线");
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] LoadHistory: " + e.Message); }
        }

        /// <summary>解析 events.jsonl 的一行：{"seq","year","month","cat","id","text"}。</summary>
        static Entry ParseEntry(string ln)
        {
            try
            {
                if (ln == null) return null;
                int iy = ln.IndexOf("\"year\":", StringComparison.Ordinal);
                int im = ln.IndexOf("\"month\":", StringComparison.Ordinal);
                int it = ln.IndexOf("\"text\":\"", StringComparison.Ordinal);
                int ic = ln.IndexOf("\"cat\":\"", StringComparison.Ordinal);
                int ii = ln.IndexOf("\"id\":\"", StringComparison.Ordinal);
                if (iy < 0 || it < 0) return null;

                int y = ReadInt(ln, iy + 7);
                int m = im < 0 ? -1 : ReadInt(ln, im + 8);

                string cat = "";
                if (ic >= 0)
                {
                    int cs = ic + 7, ce = ln.IndexOf('"', cs);
                    if (ce > cs) cat = ln.Substring(cs, ce - cs);
                }

                int ts = it + 8;
                StringBuilder sb = new StringBuilder();
                for (int i = ts; i < ln.Length; i++)
                {
                    char c = ln[i];
                    if (c == '\\' && i + 1 < ln.Length)
                    {
                        char n = ln[++i];
                        if (n == 'n') sb.Append('\n');
                        else if (n == 't') sb.Append('\t');
                        else if (n == 'r') sb.Append('\r');
                        else if (n == 'u' && i + 4 < ln.Length)
                        {
                            int code;
                            if (int.TryParse(ln.Substring(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out code))
                            { sb.Append((char)code); i += 4; }
                            else sb.Append(n);
                        }
                        else sb.Append(n);
                        continue;
                    }
                    if (c == '"') break;
                    sb.Append(c);
                }

                Entry e = new Entry();
                e.year = y;
                e.month = m;
                e.hasDate = false;      // text 里已含日期前缀，EntryLine 直接显示 body 即可
                e.cat = cat;
                e.id = ii >= 0 && ii < it ? JsonString(ln, "\"id\":", it) : "";
                e.text = sb.ToString();
                e.body = e.text;

                // 结构化字段：新条目有，旧条目没有。读不到就留空，正文照常。
                int headEnd = it > 0 ? it : ln.Length;
                e.eid = PairValues(ln, "\"eid\":", headEnd);
                e.ename = PairValues(ln, "\"name\":", headEnd);
                e.sp = PairValues(ln, "\"sp\":", headEnd);
                e.src = JsonString(ln, "\"src\":", headEnd);
                e.tpl = JsonString(ln, "\"tpl\":", headEnd);
                int ix = ln.IndexOf("\"x\":", StringComparison.Ordinal);
                int iy2 = ln.IndexOf("\"y\":", StringComparison.Ordinal);
                if (ix >= 0 && ix < headEnd) e.x = ReadInt(ln, ix + 4);
                if (iy2 >= 0 && iy2 < headEnd) e.y = ReadInt(ln, iy2 + 4);
                int isq = ln.IndexOf("\"seq\":", StringComparison.Ordinal);
                if (isq >= 0 && isq < headEnd) e.seq = ReadInt(ln, isq + 6);
                return e;
            }
            catch { return null; }
        }

        /// <summary>从 jsonl 行里取一个字符串值（只在 text 字段之前找，避免正文里出现同名键）。</summary>
        static string JsonString(string s, string key, int end)
        {
            int i = s.IndexOf(key, StringComparison.Ordinal);
            if (i < 0 || i + key.Length >= end) return "";
            int p = i + key.Length;
            while (p < end && s[p] != '"') p++;
            if (p >= end) return "";
            p++;
            StringBuilder sb = new StringBuilder();
            for (; p < end; p++)
            {
                char c = s[p];
                if (c == '\\' && p + 1 < end)
                {
                    char n = s[++p];
                    if (n == 'u' && p + 4 < end)
                    {
                        int code;
                        if (int.TryParse(s.Substring(p + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out code))
                        { sb.Append((char)code); p += 4; continue; }
                    }
                    sb.Append(n); continue;
                }
                if (c == '"') break;
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>eid/name/sp 在 json 里是对象或数组，回载时压成 "a|b" 供界面用。</summary>
        static string PairValues(string s, string key, int end)
        {
            int i = s.IndexOf(key, StringComparison.Ordinal);
            if (i < 0 || i + key.Length >= end) return "";
            int p = i + key.Length;
            while (p < end && s[p] != '{' && s[p] != '[') p++;
            if (p >= end) return "";
            bool isObj = s[p] == '{';
            char close = isObj ? '}' : ']';
            List<string> toks = new List<string>();
            StringBuilder sb = new StringBuilder();
            bool inStr = false, esc = false;
            for (p++; p < end; p++)
            {
                char c = s[p];
                if (esc) { sb.Append(c); esc = false; continue; }
                if (c == '\\' && inStr) { esc = true; continue; }
                if (c == '"')
                {
                    if (inStr) { toks.Add(sb.ToString()); sb.Length = 0; inStr = false; }
                    else inStr = true;
                    continue;
                }
                if (!inStr && c == close) break;
                if (inStr) sb.Append(c);
            }
            List<string> vals = new List<string>();
            // 对象形如 {"a":"K:1","b":"K:2"}：奇数下标才是值；数组全是值。
            for (int k = 0; k < toks.Count; k++)
                if (!isObj || (k & 1) == 1) vals.Add(toks[k]);
            return string.Join("|", vals.ToArray());
        }

        static int ReadInt(string s, int from)
        {
            int v = 0, sign = 1;
            int i = from;
            while (i < s.Length && s[i] == ' ') i++;
            if (i < s.Length && (s[i] == '-' || s[i] == '+')) { if (s[i] == '-') sign = -1; i++; }
            bool any = false;
            while (i < s.Length && s[i] >= '0' && s[i] <= '9') { v = v * 10 + (s[i] - '0'); i++; any = true; }
            return any ? v * sign : -1;
        }

        // ---------- 分卷（纪元优先，短纪元并卷，长纪元每 250 年拆卷） ----------

        static StreamWriter _chap;
        static string _chapKey = "";
        static int _chapYear = -1;
        static string _eraVolumeId = "";
        static int _eraVolumeStart = -1;

        /// <summary>纪元换了要不要另起一卷：短于 50 年并入上一卷，够长才另起。</summary>
        static void NoteEra(int year, string era)
        {
            if (string.IsNullOrEmpty(era)) return;
            if (_eraVolumeId == era && _eraVolumeStart >= 0) return;
            if (_eraVolumeId.Length > 0 && _eraVolumeStart >= 0 &&
                year - _eraVolumeStart < Math.Max(0, CfgInt("era_merge"))) return;
            _eraVolumeId = era;
            _eraVolumeStart = year;
        }

        static string ChapterKey(int year)
        {
            string era = CfgText("chapter_mode") == "固定百年" ? "" : GameBridge.EraId();
            if (!string.IsNullOrEmpty(era))
            {
                if (_eraVolumeStart >= 0 && _eraVolumeId == era)
                {
                    int span = year - _eraVolumeStart;
                    int splitAt = Math.Max(100, CfgInt("era_split"));
                    if (span > splitAt)
                    {
                        int split = _eraVolumeStart + (span / (splitAt / 2)) * (splitAt / 2);
                        return "era:" + _eraVolumeId + ":" + split;
                    }
                    return "era:" + _eraVolumeId + ":" + _eraVolumeStart;
                }
                return "era:" + era;
            }
            int len = Math.Max(10, CfgInt("chapter_years"));
            int b = year <= 0 ? 0 : (year / len) * len;
            return "cent:" + b;
        }

        static string ChapterTitle(int year)
        {
            string era = CfgText("chapter_mode") == "固定百年" ? "" : GameBridge.EraId();
            if (!string.IsNullOrEmpty(era))
            {
                string n = GameBridge.EraName();
                if (string.IsNullOrEmpty(n)) n = era;
                int start = _eraVolumeStart >= 0 ? _eraVolumeStart : year;
                int span = year - start;
                int splitAt = Math.Max(100, CfgInt("era_split"));
                if (span > splitAt)
                {
                    int step = splitAt / 2;
                    int b = start + (span / step) * step;
                    return n + " · 第 " + b.ToString("N0") + "–" + (b + step - 1).ToString("N0") + " 年";
                }
                if (start >= 0 && span > 0) return n + " · 自第 " + start.ToString("N0") + " 年起";
                return n;
            }
            int len = Math.Max(10, CfgInt("chapter_years"));
            int c = year <= 0 ? 0 : (year / len) * len;
            return "第 " + c.ToString("N0") + "–" + (c + len - 1).ToString("N0") + " 年";
        }

        static void EnsureChapter(int year)
        {
            string key = ChapterKey(year);
            if (key == _chapKey && _chap != null) return;

            CloseChapter();

            string title = ChapterTitle(year);
            string dir = Path.Combine(LineDir, "卷");
            Directory.CreateDirectory(dir);
            string safe = Sanitize(title);
            string path = Path.Combine(dir, safe + ".md");
            bool isNew = !File.Exists(path);

            _chap = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read),
                                     new UTF8Encoding(false));
            _chap.AutoFlush = false;
            _chapKey = key;
            _chapYear = -1;

            if (isNew)
            {
                _chap.WriteLine("# " + title);
                _chap.WriteLine();
                _chap.WriteLine(year <= 0
                    ? "此世初开，无国，无城，无人识字。"
                    : "此卷所记，自第 " + year.ToString("N0") + " 年起。");
                _chap.WriteLine();
            }

            AddToIndex(title, year);
        }

        static void AddToIndex(string title, int year)
        {
            try
            {
                string p = Path.Combine(LineDir, "00_卷目.md");
                bool isNew = !File.Exists(p);
                StringBuilder sb = new StringBuilder();
                if (isNew)
                {
                    sb.AppendLine("# " + GameBridge.WorldName + " · 卷目");
                    sb.AppendLine();
                }
                sb.AppendLine("- " + title + "（起于第 " + Math.Max(0, year).ToString("N0") + " 年）");
                File.AppendAllText(p, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        static void CloseChapter()
        {
            if (_chap == null) return;
            try
            {
                if (CfgBool("signoff"))
                {
                    _chap.WriteLine();
                    _chap.WriteLine("此卷终。" + CfgText("signature") + " 记。");
                }
                _chap.Flush();
                _chap.Dispose();
            }
            catch { }
            _chap = null;
            _chapKey = "";
            _flavorInChapter = 0; _totalInChapter = 0; _flavorByCat.Clear();
        }

        static void WriteMd(int year, string text)
        {
            try
            {
                EnsureChapter(year);
                if (year != _chapYear)
                {
                    _chapYear = year;
                    _chap.WriteLine();
                    _chap.WriteLine("## 第 " + (year < 0 ? "?" : year.ToString("N0")) + " 年");
                    _chap.WriteLine();
                }
                _chap.WriteLine(text);
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] WriteMd: " + e.Message); }
        }

        static long RepairTail(string path)
        {
            try
            {
                byte[] all = File.ReadAllBytes(path);
                if (all.Length == 0) return 0;
                int lastNl = Array.LastIndexOf(all, (byte)'\n');
                if (lastNl != all.Length - 1)
                {
                    using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Write))
                        fs.SetLength(lastNl < 0 ? 0 : lastNl + 1);
                    if (lastNl < 0) return 0;
                }
                string text = Encoding.UTF8.GetString(all, 0, lastNl + 1);
                string[] lines = text.Split('\n');
                for (int i = lines.Length - 1; i >= 0; i--)
                {
                    string L = lines[i].Trim();
                    int p = L.IndexOf("\"seq\":", StringComparison.Ordinal);
                    if (p < 0) continue;
                    int e = L.IndexOfAny(new char[] { ',', '}' }, p + 6);
                    if (e < 0) continue;
                    long v;
                    if (long.TryParse(L.Substring(p + 6, e - p - 6).Trim(), out v)) return v;
                }
            }
            catch (Exception ex) { Debug.LogWarning("[Chroniclaw] RepairTail: " + ex.Message); }
            return 0;
        }

        /// <summary>以当前状态为基线：既有世界不补写历史，避免一装 mod 就伪造过去。</summary>
        static void Baseline()
        {
            _lastYear = GameBridge.Year;
            _lastMonth = GameBridge.Month;
            _lastEra = GameBridge.EraId();
            _eraVolumeId = _lastEra;
            _eraVolumeStart = GameBridge.Year;
            Snapshot(_king, "kingdoms");
            Snapshot(_city, "cities");
            DiffLaws(true);
            DiffUnits();                                   // 空表即基线
            for (int i = 0; i < DisasterKeys.Length; i++)
                _deathBase[DisasterKeys[i][0]] = GameBridge.StatAuto(DisasterKeys[i][0]);
            _base.Clear();
            for (int i = 0; i < Counters.Length; i++) _base[Counters[i]] = GameBridge.StatInt(Counters[i]);

            // 诊断写进自检文件，一次性看清三个集合到底读到了什么
            try
            {
                File.AppendAllText(Path.Combine(RootDir, "_selfcheck.txt"),
                    "集合诊断: " + GameBridge.Diagnostics() + Environment.NewLine, Encoding.UTF8);
            }
            catch { }

            if (Seq == 0)
                Emit("system", "chronicle_start", "自第 " + _lastYear.ToString("N0") + " 年起，史钳于此世执笔。", false);
        }

        // ---------- 换世界 ----------

        static void Restart()
        {
            CloseWriters();

            _king.Clear();
            _city.Clear();
            _base.Clear();
            _drops.Clear();
            _dropSeen.Clear();
            _dropName.Clear();
            _dropObjs.Clear();
            _favorites.Clear();
            _possessed.Clear();
            _followed.Clear();
            _wars.Clear();
            _edits.Clear();
            _subBirth.Clear();
            _subLast.Clear();
            _subBornAt.Clear();
            _groupSig.Clear();
            _groupTraitSig.Clear();
            _groupNewSince.Clear();
            _groupFirstSeen.Clear();
            _groupDumpAt.Clear();
            _groupDumpN.Clear();
            _unmarkedLog.Clear();
            _subRound.Clear();
            _lastPowerId = _lastPowerName = "";
            _lastPowerX = _lastPowerY = -1;
            _lastPowerAt = -999f;
            _kingdomFounded.Clear();
            _cityFounded.Clear();
            _kingSince.Clear();
            _knownUids.Clear();          // 漏清会让新世界的同 id 王国继承旧世界的即位年（显示「在位 500 年」）
            Registry.Reset("");
            _yearDetails.Clear();
            _pendingRenames.Clear();
            Entries.Clear();
            Recent.Clear();
            KingdomRows.Clear();
            CityRows.Clear();
            DeadNames.Clear();
            _lastYear = -1;
            _lastMonth = -1;
            _chapYear = -1;
            _lastSnapshotYear = -1;
            _millennium = -1;
            _eraVolumeId = "";
            _eraVolumeStart = -1;
            Seq = 0;
            WorldDir = "";
            LineDir = "";
            _curWorld = "";
            _curDna = "";

            SelfTest.Reset();
            PowerHook.Reset();
            Init();
        }

        internal static void ResetSelfTest() { SelfTest.Reset(); }

        // ---------- 世界法则 ----------

        static bool BoolOf(object v, bool fallback)
        {
            if (v == null) return fallback;
            try { return Convert.ToBoolean(v); } catch { return fallback; }
        }

        static void DiffLaws(bool baselineOnly)
        {
            IList list = GameBridge.GetLawList();
            if (list == null) { _lawError = "法则集合取不到"; return; }
            _lawError = "";

            Dictionary<string, bool> now = new Dictionary<string, bool>();
            Dictionary<string, string> names = new Dictionary<string, string>();

            for (int i = 0; i < list.Count; i++)
            {
                object a = list[i];
                if (a == null) continue;
                string id = GameBridge.AssetId(a);            // 法则的 id 在 name 字段里
                if (string.IsNullOrEmpty(id)) continue;
                now[id] = GameBridge.Str(a, "boolVal", "False") == "True";
                names[id] = LawName(a, id);
            }

            if (baselineOnly || _laws.Count == 0)
            {
                _laws = now;
                return;
            }

            foreach (KeyValuePair<string, bool> kv in now)
            {
                bool was;
                if (!_laws.TryGetValue(kv.Key, out was) || was == kv.Value) continue;
                string n;
                if (!names.TryGetValue(kv.Key, out n) || string.IsNullOrEmpty(n)) n = kv.Key;
                Emit("law", "law_changed", "法则更替：" + n + (kv.Value ? " 已开。" : " 已闭。"), true);
            }

            _laws = now;
        }

        static string LawName(object asset, string id)
        {
            // 法则本地化键是 <完整 id>_title，例如
            // world_law_diplomacy_title = 外交 - 随机事件；world_law_bark_bites_back_title = 荆棘反击。
            // 之前拼成 world_law_<完整 id>，所以整本史书里只剩下 id。
            string s = GameBridge.LocText(id + "_title");
            if (string.IsNullOrEmpty(s)) s = GameBridge.LocText("world_law_" + id + "_title");
            if (string.IsNullOrEmpty(s)) s = GameBridge.LocText(id);
            if (string.IsNullOrEmpty(s)) s = GameBridge.AssetName(asset);
            if (string.IsNullOrEmpty(s) || s == id) return id;
            return s;
        }

        // ---------- 单位（按物种聚合，蟹斯拉这类没有单位名，名字在物种资产上） ----------

        static readonly HashSet<string> CivRaces = new HashSet<string> { "human", "elf", "orc", "dwarf" };
        static Dictionary<string, int> _species = new Dictionary<string, int>();
        static Dictionary<string, string> _speciesName = new Dictionary<string, string>();
        static string _unitError = "";

        static string SpeciesName(object asset, string id)
        {
            if (asset == null) return id;
            object v = GameBridge.Call(asset, "getLocalizedName");
            if (v != null && !string.IsNullOrEmpty(v.ToString())) return v.ToString();
            v = GameBridge.Call(asset, "getTranslatedName");
            if (v != null && !string.IsNullOrEmpty(v.ToString())) return v.ToString();
            v = GameBridge.Call(asset, "getLocaleID");
            if (v != null)
            {
                string s = GameBridge.LocText(v.ToString());
                if (!string.IsNullOrEmpty(s)) return s;
            }
            return id;
        }

        static void DiffUnits()
        {
            // 真实列表在 ActorManager.units_only_alive（不是 list）
            IList list = GameBridge.GetUnitList();
            if (list == null) list = GameBridge.GetList("units_only_wild", "Actor");
            if (list == null) { _unitError = "单位列表取不到"; return; }
            _unitError = "";

            Dictionary<string, int> now = new Dictionary<string, int>();
            int guard = 0;
            int unitCap = Math.Max(100, CfgInt("unit_cap"));
            for (int i = 0; i < list.Count && guard < unitCap; i++, guard++)
            {
                object u = list[i];
                if (u == null) continue;
                object asset = GameBridge.Get(u, "asset");
                if (asset == null) continue;
                string id = GameBridge.Str(asset, "id", "");
                if (string.IsNullOrEmpty(id) || CivRaces.Contains(id)) continue;

                int c;
                now.TryGetValue(id, out c);
                now[id] = c + 1;
                if (!_speciesName.ContainsKey(id)) _speciesName[id] = SpeciesName(asset, id);
            }

            if (_species.Count == 0) { _species = now; return; }

            foreach (KeyValuePair<string, int> kv in now)
            {
                if (_species.ContainsKey(kv.Key)) continue;
                if (!_notable.Contains(kv.Key)) continue;     // 只有玩家投放过的物种才记「现身」
                string n;
                if (!_speciesName.TryGetValue(kv.Key, out n)) n = kv.Key;
                Emit("unit", "species_first", n + " 现身于此世。", true);
            }
            foreach (KeyValuePair<string, int> kv in _species)
            {
                if (now.ContainsKey(kv.Key))
                {
                    // 还在，但数量减少（投放过的物种才记）
                    int after;
                    if (!_notable.Contains(kv.Key)) continue;
                    if (!now.TryGetValue(kv.Key, out after) || after >= kv.Value) continue;
                    string n2;
                    if (!_speciesName.TryGetValue(kv.Key, out n2)) n2 = kv.Key;
                    Emit("unit", "species_death", DeathText(kv.Key, n2, kv.Value - after), true);
                }
                else
                {
                    string n3;
                    if (!_speciesName.TryGetValue(kv.Key, out n3)) n3 = kv.Key;
                    bool notable = _notable.Contains(kv.Key);
                    // 野怪会自动重生，「绝迹」是常态噪音，不入史（作者反馈）；
                    // 只有玩家投放过的物种才记死亡
                    if (notable)
                        Emit("unit", "species_death", DeathText(kv.Key, n3, kv.Value), true);
                }
            }

            _species = now;
        }

        // 物种死亡文案。蟹斯拉（crabzilla）特殊：玩家操控、通常仅一只，
        // 死亡时自爆产生核爆效果，故单只死亡用专门的史书句子；多只仍按「死 N 只」记。
        // 想改措辞只动这一个方法。
        static string DeathText(string id, string name, int died)
        {
            if (id == "crabzilla" && died == 1)
                return name + " 陨落，其亡也如核爆，天地为之震。";
            return name + " 死 " + died.ToString("N0") + " 只。";
        }

        // ---------- 玩家最爱 / 附身操控 / 镜头跟随 ----------
        // Actor.isFavorite()、Actor._has_status_possessed、Actor.isCameraFollowingUnit()
        // 是三个现成的反射读口。只追单位身份（id/引用哈希），不做物种聚合。

        static Dictionary<long, string> _favorites = new Dictionary<long, string>();
        static Dictionary<long, string> _possessed = new Dictionary<long, string>();
        static Dictionary<long, string> _followed = new Dictionary<long, string>();

        static long ActorKey(object u)
        {
            object v = GameBridge.Get(u, "id");
            if (v is long) return (long)v;
            if (v is int) return (int)v;
            return ((long)u.GetHashCode()) << 1;   // 取不到真 id 时用引用哈希兜底（会话内有效）
        }

        /// <summary>试验台/诊断用：取单位显示名。</summary>
        internal static string NameOfUnit(object u) { return ActorMetaName(u); }

        static string ActorMetaName(object u)
        {
            // 真名优先（Actor.getName()）：有名字的单位一律叫真名
            string real = ActorRealName(u);
            if (!string.IsNullOrEmpty(real)) return real;
            object md = GameBridge.Get(u, "metadata");
            if (md != null)
            {
                string n = GameBridge.Str(md, "name", "");
                if (!string.IsNullOrEmpty(n)) return n.Trim();
            }
            object asset = GameBridge.Get(u, "asset");
            if (asset != null)
            {
                string id = GameBridge.Str(asset, "id", "");
                if (!string.IsNullOrEmpty(id))
                {
                    string sn;
                    if (!_speciesName.TryGetValue(id, out sn) || string.IsNullOrEmpty(sn))
                        sn = SpeciesName(asset, id);
                    if (!string.IsNullOrEmpty(sn)) return sn;
                }
            }
            return "";
        }

        /// <summary>单位自己的真名（Actor.getName() / name 属性）。没有就是空串，与物种名兜底区分开。</summary>
        static string ActorRealName(object u)
        {
            try
            {
                object n = GameBridge.Call(u, "getName");
                string s = n as string;
                if (string.IsNullOrEmpty(s)) s = GameBridge.Get(u, "name") as string;
                if (!string.IsNullOrEmpty(s)) return s.Trim();
            }
            catch { }
            return "";
        }

        /// <summary>给无名的单位用游戏自带命名器（Actor.generateNewName()）赐名。
        /// 名字会写回游戏存档，之后所有通道都认这个名字。失败就返回空串（调用方退回物种名）。
        /// 赐名成功会写入史书：「神赐名 X 为「N」。」</summary>
        static string EnsureName(object u)
        {
            string n = ActorRealName(u);
            if (!string.IsNullOrEmpty(n)) return n;
            string species = ActorMetaName(u);   // 赐名前的兜底名 = 物种名
            if (string.IsNullOrEmpty(species)) species = "生灵";
            try
            {
                GameBridge.Call(u, "generateNewName");
                n = ActorRealName(u);
                if (!string.IsNullOrEmpty(n))
                {
                    Debug.Log("[Chroniclaw] 赐名 " + n);
                    EmitUnit("unit", "name_given", "神赐名 " + species + " 为「" + n + "」。", u, "name_given");
                    return n;
                }
            }
            catch (Exception ex) { Debug.LogWarning("[Chroniclaw] generateNewName 失败 " + ex.Message); }
            return "";
        }

        /// <summary>决策（心智开关）的本地化名，取不到就退 id。</summary>
        static string LocDecisionName(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            string s = GameBridge.LocText("decision_" + id);
            if (string.IsNullOrEmpty(s)) s = GameBridge.LocText(id);
            return s;
        }

        static void DiffFavorites()
        {
            IList list = GameBridge.GetUnitList();
            if (list == null) return;

            Dictionary<long, string> favNow = new Dictionary<long, string>();
            Dictionary<long, string> possNow = new Dictionary<long, string>();
            Dictionary<long, string> folNow = new Dictionary<long, string>();
            Dictionary<long, object> unitObjs = new Dictionary<long, object>();
            HashSet<long> alive = new HashSet<long>();

            int guard = 0;
            for (int i = 0; i < list.Count && guard < 8000; i++, guard++)
            {
                object u = list[i];
                if (u == null) continue;
                long key = ActorKey(u);
                alive.Add(key);
                unitObjs[key] = u;
                string name = ActorMetaName(u);

                // 神垂青/降身的无名单位 → 赐名，让「神垂青 X」有真名可呼
                object fav0 = GameBridge.Call(u, "isFavorite");
                object pv0 = GameBridge.Get(u, "_has_status_possessed");
                bool cared = (fav0 is bool && (bool)fav0) || (pv0 is bool && (bool)pv0);
                if (cared && string.IsNullOrEmpty(ActorRealName(u)))
                {
                    string gn = EnsureName(u);
                    if (!string.IsNullOrEmpty(gn)) name = gn;
                }
                if (string.IsNullOrEmpty(name)) name = "无名者";

                if (fav0 is bool && (bool)fav0) favNow[key] = name;

                if (pv0 is bool && (bool)pv0) possNow[key] = name;

                object fo = GameBridge.Call(u, "isCameraFollowingUnit");
                if (fo is bool && (bool)fo) folNow[key] = name;
            }

            foreach (KeyValuePair<long, string> kv in favNow)
                if (!_favorites.ContainsKey(kv.Key))
                    EmitUnit("unit", "favorite_marked", "神垂青 " + kv.Value + "，标为最爱。",
                             unitObjs.ContainsKey(kv.Key) ? unitObjs[kv.Key] : null, "favorite_marked");
            foreach (KeyValuePair<long, string> kv in _favorites)
                if (!favNow.ContainsKey(kv.Key))
                    EmitUnit("unit", alive.Contains(kv.Key) ? "favorite_unmarked" : "favorite_death",
                         alive.Contains(kv.Key) ? "神移开目光，" + kv.Value + " 失最爱之名。"
                                                : "神之所爱 " + kv.Value + " 亡故。",
                         unitObjs.ContainsKey(kv.Key) ? unitObjs[kv.Key] : null, "favorite");
            _favorites = favNow;

            foreach (KeyValuePair<long, string> kv in possNow)
                if (!_possessed.ContainsKey(kv.Key))
                    EmitUnit("unit", "possess_start", "神降身于 " + kv.Value + "，亲驭之。",
                             unitObjs.ContainsKey(kv.Key) ? unitObjs[kv.Key] : null, "possess_start");
            foreach (KeyValuePair<long, string> kv in _possessed)
                if (!possNow.ContainsKey(kv.Key))
                    EmitUnit("unit", alive.Contains(kv.Key) ? "possess_end" : "possess_death",
                         alive.Contains(kv.Key) ? "神离 " + kv.Value + " 之身。"
                                                : "神亲驭之 " + kv.Value + " 亡故。",
                         unitObjs.ContainsKey(kv.Key) ? unitObjs[kv.Key] : null, "possess");
            _possessed = possNow;

            // 跟随只记开始，不记结束（结束/切换太频繁，记了就是流水账）
            foreach (KeyValuePair<long, string> kv in folNow)
                if (!_followed.ContainsKey(kv.Key))
                    EmitUnit("unit", "follow_start", "神之目随 " + kv.Value + " 而行。",
                             unitObjs.ContainsKey(kv.Key) ? unitObjs[kv.Key] : null, "follow_start");
            _followed = folNow;
        }

        // ---------- 神之编辑：特质/装备/主脑/氏族宗教文化语言/亚种血脉 ----------
        // 反射读口（实测）：Actor.getTraits()→HashSet<ActorTrait>（元素 AssetId/AssetName 直接出中文名）、
        // Actor.equipment→ActorEquipment.helmet..amulet（ActorEquipmentSlot._item）、
        // Actor.is_ai_frozen（编辑器的主脑开关）、Actor.clan/culture/family/language/religion（资产对象）、
        // Subspecies._actor_birth_traits._traits（亚种出生特质，基因编辑器的落点之一）。
        // 注意：自然突变与神之编辑无法区分（无 Harmony 钩子），统一以「神」的口吻落笔。

        class EditState
        {
            public string Traits = "";
            public string Equip = "";
            public string Mind = "";
            public string MindPending = "";  // 心志防抖：待确认的新签名
            public bool Rec;                 // 上一轮是否可记录（recordable）
            public bool CivState;            // 上一轮是否按文明/圣痕记录社会关系
            public bool Stigma;              // 本轮是否带圣痕（圣痕=游戏给「被神编辑过」的单位打的标）
            public string Rel = "", Cul = "", Lang = "", Clan = "", Fam = "";
        }

        static Dictionary<long, EditState> _edits = new Dictionary<long, EditState>();
        static Dictionary<long, string> _subBirth = new Dictionary<long, string>();
        // 血脉去重：亚种 hash → 上次落笔的 realtime（防突变风暴一秒多条，但同月多次编辑都能落）
        static Dictionary<long, float> _subLast = new Dictionary<long, float>();
        // 亚种 hash → 最近一次「有单位初次出现（出生/新放下）」的时刻。
        // 自然突变只在出生时掷骰，所以「刚有新生 + 只变了一项」基本就是变异，不是神的手。
        static Dictionary<long, float> _subBornAt = new Dictionary<long, float>();
        // 基因编辑器状态（血脉通道的「圣痕」）：编辑器开着/刚关 15 秒内才允许血脉入史
        static Type _geneEditorType;
        static float _geneEditorSeen = -999f;
        // 本轮已经算过签名的亚种（每轮清空）——克隆雨几百只同亚种时省掉重复扫描
        static HashSet<long> _subRound = new HashSet<long>();

        /// <summary>这个单位值不值得记「神的编辑」：有真名 / 最爱 / 附身。
        /// 野怪的新生特质、成年特质、捡装备都是自然现象，记了就是刷屏。</summary>
        static bool GodCares(object u)
        {
            object md = GameBridge.Get(u, "metadata");
            if (md != null && !string.IsNullOrEmpty(GameBridge.Str(md, "name", ""))) return true;
            object fav = GameBridge.Call(u, "isFavorite");
            if (fav is bool && (bool)fav) return true;
            object pv = GameBridge.Get(u, "_has_status_possessed");
            return pv is bool && (bool)pv;
        }

        static HashSet<string> SetOf(string sig)
        {
            HashSet<string> s = new HashSet<string>();
            if (string.IsNullOrEmpty(sig)) return s;
            string[] parts = sig.Split('\u0001');
            for (int i = 0; i < parts.Length; i++) if (parts[i].Length > 0) s.Add(parts[i]);
            return s;
        }

        static string TraitSigOf(object u, out List<string> names)
        {
            names = new List<string>();
            StringBuilder sb = new StringBuilder();
            object tr = GameBridge.Call(u, "getTraits");
            if (tr is IEnumerable)
            {
                foreach (object el in (IEnumerable)tr)
                {
                    if (el == null) continue;
                    string id = GameBridge.AssetId(el);
                    string n = GameBridge.AssetName(el);
                    if (string.IsNullOrEmpty(n)) n = id;
                    names.Add(n);
                    if (sb.Length > 0) sb.Append('\u0001');
                    sb.Append(id).Append('\u0002').Append(n);
                }
            }
            return sb.ToString();
        }

        static string[] SlotFields = { "helmet", "armor", "weapon", "boots", "ring", "amulet" };

        static string EquipSigOf(object u, out List<string> items)
        {
            items = new List<string>();
            StringBuilder sb = new StringBuilder();
            object eq = GameBridge.Get(u, "equipment");
            if (eq == null) return "";
            foreach (string slot in SlotFields)
            {
                object s = GameBridge.Get(eq, slot);
                if (s == null) continue;
                object item = GameBridge.Get(s, "_item");
                if (item == null) item = GameBridge.Get(s, "asset");
                if (item == null) continue;
                string id = GameBridge.AssetId(item);
                if (string.IsNullOrEmpty(id)) continue;
                string n = ItemName(item, id);
                items.Add(n);
                if (sb.Length > 0) sb.Append('\u0001');
                sb.Append(id).Append('\u0002').Append(n);
            }
            return sb.ToString();
        }

        /// <summary>
        /// 装备/物品显示名。`AssetName` 对这类资产常返回**数字 id**（实拍「神赐 Nanehel 以「10」」），
        /// 所以多路兜底：getName / getLocalizedName / 本地化键 item_&lt;id&gt;。
        /// </summary>
        static string ItemName(object item, string id)
        {
            string n = GameBridge.AssetName(item);
            if (!string.IsNullOrEmpty(n) && !IsDigits(n)) return n;

            string[] methods = { "getName", "get_name", "getLocalizedName", "getTranslatedName", "getLocaleID" };
            for (int i = 0; i < methods.Length; i++)
            {
                object v = GameBridge.Call(item, methods[i]);
                string s = v == null ? "" : v.ToString();
                if (!string.IsNullOrEmpty(s) && !IsDigits(s)) return s;
            }

            string[] keys = { "item_" + id, "equipment_" + id, id };
            for (int i = 0; i < keys.Length; i++)
            {
                string t = GameBridge.LocText(keys[i]);
                if (!string.IsNullOrEmpty(t) && t != keys[i] && !IsDigits(t)) return t;
            }
            return string.IsNullOrEmpty(n) ? id : n;
        }

        // 社会关系字段：字段名 → (加入/改变/脱离) 文案
        struct SocField { public string Field, Join, Change, Leave; public string Tag;
            public SocField(string f, string j, string c, string l, string tag) { Field = f; Join = j; Change = c; Leave = l; Tag = tag; } }

        static void DiffEdits()
        {
            // 每轮探测一次基因编辑器是否开着（血脉通道的「圣痕」：
            // 编辑器开着 = 神在做基因手术；编辑器关着时的变异 = 自然突变，不入史）
            try
            {
                if (_geneEditorType == null) _geneEditorType = GameBridge.FindTypePublic("GeneEditor");
                if (_geneEditorType != null)
                {
                    object w = UnityEngine.Object.FindObjectOfType(_geneEditorType);
                    Component c = w as Component;
                    if (c != null && c.gameObject.activeInHierarchy)
                        _geneEditorSeen = UnityEngine.Time.realtimeSinceStartup;
                }
            }
            catch { }

            IList list = GameBridge.GetUnitList();
            if (list == null) return;
            _subRound.Clear();

            HashSet<long> alive = new HashSet<long>();
            int guard = 0;
            for (int i = 0; i < list.Count && guard < 8000; i++, guard++)
            {
                object u = list[i];
                if (u == null) continue;
                // 单只出异常只跳过这一只，别把整轮差分（连同世界线分支检查）一起拖死
                try { DiffEditsOne(u, alive); }
                catch (Exception e) { Debug.LogWarning("[Chroniclaw] DiffEdits 单位异常: " + e.Message); }
            }

            // 亡者除名（死亡已有别的通道记）
            List<long> gone = new List<long>();
            foreach (long k in _edits.Keys) if (!alive.Contains(k)) gone.Add(k);
            foreach (long k in gone) _edits.Remove(k);
        }

        static void DiffEditsOne(object u, HashSet<long> alive)
        {
            // 这个方法里的每条事件都带上单位 id / 坐标：局部函数遮蔽静态 Emit，
            // 调用点一个都不用改，行为不变，只是 jsonl 多出结构化字段。
            void Emit(string cat, string eid, string body, bool withDate)
            {
                EmitUnit(cat, eid, body, u, eid);
            }
            {
                long key = ActorKey(u);
                alive.Add(key);

                EditState st;
                bool known = _edits.TryGetValue(key, out st);
                EditState ns = new EditState();
                string name = ActorMetaName(u);
                if (string.IsNullOrEmpty(name)) name = "无名者";

                // ---- 特质 ----
                // 记录资格：神在乎（真名/最爱/附身）或带圣痕（圣痕=游戏给「被神编辑过」单位打的标，
                // 作者提议用它定位被编辑的野怪）。
                List<string> tnames;
                ns.Traits = TraitSigOf(u, out tnames);
                ns.Stigma = tnames.Contains("圣痕");
                bool recordable = GodCares(u) || ns.Stigma || (known && st.Stigma);
                if (known && ns.Traits != st.Traits && recordable)
                {
                    // 要入史了还没有真名 → 用游戏命名器赐一个（会写回游戏，之后一直用这个名）
                    if (string.IsNullOrEmpty(ActorRealName(u)))
                    {
                        string gn = EnsureName(u);
                        if (!string.IsNullOrEmpty(gn)) name = gn;
                    }
                    // 圣痕第一次落身，值得单独一句
                    if (ns.Stigma && !(known && st.Stigma))
                        Emit("edit", "stigma_marked", "神之圣痕落于 " + name + "，自兹受造。", true);
                    HashSet<string> was = SetOf(st.Traits), now = SetOf(ns.Traits);
                    List<string> adds = new List<string>(), dels = new List<string>();
                    foreach (string s in now) { int p = s.IndexOf('\u0002'); if (!was.Contains(s)) adds.Add(s.Substring(p + 1)); }
                    foreach (string s in was) if (!now.Contains(s)) { int p = s.IndexOf('\u0002'); dels.Add(s.Substring(p + 1)); }
                    if (adds.Count + dels.Count > 6)
                        Emit("edit", "trait_mass", "神改写 " + name + " 的性情。", true);
                    else
                    {
                        foreach (string n in adds) Emit("edit", "trait_add", "神赋 " + name + "「" + n + "」之性。", true);
                        foreach (string n in dels) Emit("edit", "trait_remove", "神收 " + name + "「" + n + "」之性。", true);
                    }
                }

                // ---- 装备 ----（同特质：圣痕定位被编辑的野怪）
                List<string> eitems;
                ns.Equip = EquipSigOf(u, out eitems);
                if (known && ns.Equip != st.Equip && recordable)
                {
                    HashSet<string> was = SetOf(st.Equip), now = SetOf(ns.Equip);
                    List<string> adds = new List<string>(), dels = new List<string>();
                    foreach (string s in now) if (!was.Contains(s)) { int p = s.IndexOf('\u0002'); adds.Add(s.Substring(p + 1)); }
                    foreach (string s in was) if (!now.Contains(s)) { int p = s.IndexOf('\u0002'); dels.Add(s.Substring(p + 1)); }
                    if (adds.Count == 1 && dels.Count == 0)
                        Emit("edit", "equip_add", "神赐 " + name + " 以「" + adds[0] + "」。", true);
                    else if (adds.Count == 0 && dels.Count == 1)
                        Emit("edit", "equip_remove", "神收回 " + name + " 的「" + dels[0] + "」。", true);
                    else
                        Emit("edit", "equip_change", "神改 " + name + " 的装束。", true);
                }

                // ---- 氏族/宗教/文化/语言/家族 ----
                // 只记有名有姓的单位（metadata 非空）或带圣痕的：野怪也有 kingdom（自然王国），
                // 且游戏会反复给动物重排家族/冻结状态，记了就是噪音。
                bool civ = GameBridge.Get(u, "metadata") != null || ns.Stigma || (known && st.Stigma);
                // 过渡期静默：第一次开始追踪这个单位的社会关系时只存基线（鹰眼落圣痕那刻
                // 不许把既有的归属全当成「加入」倾倒出来）
                bool socSilent = !(known && st.CivState);
                if (civ)
                {
                    SocField[] socs = {
                    new SocField("religion",  "{0} 皈依 {1}。", "{0} 改宗 {1}。", "{0} 脱离 {1}，不知所信。", "relig"),
                    new SocField("culture",   "{0} 从 {1} 之俗。", "{0} 改从 {1} 之俗。", "{0} 弃 {1} 之俗。", "cult"),
                    new SocField("language",  "{0} 学会 {1}。", "{0} 改说 {1}。", "{0} 忘却 {1}。", "lang"),
                    new SocField("clan",      "{0} 入氏族 {1}。", "{0} 转入氏族 {1}。", "{0} 出氏族 {1}。", "clan"),
                    new SocField("family",    "{0} 归 {1} 一族。", "{0} 改归 {1} 一族。", "{0} 离 {1} 一族。", "family"),
                };
                foreach (SocField sf in socs)
                {
                    object a = GameBridge.Get(u, sf.Field);
                    string id = "", n = "";
                    if (a != null)
                    {
                        id = GameBridge.AssetId(a);
                        if (string.IsNullOrEmpty(id)) id = a.GetHashCode().ToString();
                        n = GameBridge.AssetName(a);
                        // AssetName 对 MetaObject 返回数字 id 字符串（如 "1"），不算名字 → metadata 兜底
                        if (string.IsNullOrEmpty(n) || IsDigits(n))
                        {
                            // 家族/氏族这类不是本地化资产，名字挂 getMetaData() 上
                            object md = GameBridge.Call(a, "getMetaData");
                            n = md == null ? "" : GameBridge.Str(md, "name", "");
                        }
                        if (string.IsNullOrEmpty(n)) n = id;
                    }
                    switch (sf.Tag)
                    {
                        case "relig": ns.Rel = id + "\u0002" + n; break;
                        case "cult": ns.Cul = id + "\u0002" + n; break;
                        case "lang": ns.Lang = id + "\u0002" + n; break;
                        case "clan": ns.Clan = id + "\u0002" + n; break;
                        case "family": ns.Fam = id + "\u0002" + n; break;
                    }
                    if (!known) continue;
                    string old = "";
                    switch (sf.Tag)
                    {
                        case "relig": old = st.Rel; break;
                        case "cult": old = st.Cul; break;
                        case "lang": old = st.Lang; break;
                        case "clan": old = st.Clan; break;
                        case "family": old = st.Fam; break;
                    }
                    if (old == id + "\u0002" + n) continue;
                    int p = old.IndexOf('\u0002');
                    string oldId = p >= 0 ? old.Substring(0, p) : "";
                    // 签名是 id + \u0002 + name，名字可能为空，p+1 处开始取，且要防越界
                    string oldName = p >= 0 && p + 1 < old.Length ? old.Substring(p + 1) : "";
                    string tmpl, ev;
                    if (oldId.Length == 0 && id.Length > 0) { tmpl = sf.Join; ev = "join"; }
                    else if (oldId.Length > 0 && id.Length == 0) { tmpl = sf.Leave; ev = "leave"; }
                    else { tmpl = sf.Change; ev = "change"; }
                    // 新群体宽限：宗教/文化/语言/氏族刚出现的 60 秒内，成员加入不落笔
                    // （新宗教一冒出来全城皈依的刷屏就是它；「现于世间」已经记过了）
                    if (ev == "join" && id.Length > 0 && sf.Tag != "family")
                    {
                        string kindKey = sf.Tag == "relig" ? "religion" : sf.Tag == "cult" ? "culture"
                                       : sf.Tag == "lang" ? "language" : sf.Tag == "clan" ? "clan" : "";
                        float newT;
                        if (kindKey.Length > 0 &&
                            _groupNewSince.TryGetValue(kindKey + ":" + id, out newT) &&
                            UnityEngine.Time.realtimeSinceStartup - newT < 60f)
                            continue;
                    }
                    if (!socSilent)
                        Emit("edit", sf.Tag + "_" + ev,
                             tmpl.Replace("{0}", name).Replace("{1}", id.Length > 0 ? n : oldName), true);
                }
                }

                // 保存：野怪的社会字段锁空（不追踪），避免日后误报「加入」
                if (!civ)
                {
                    ns.Rel = ns.Cul = ns.Lang = ns.Clan = ns.Fam = "";
                    if (known) { st.Rel = st.Cul = st.Lang = st.Clan = st.Fam = ""; }
                }
                ns.CivState = civ;

                // ---- 心志开关（心智面板：主脑/移动/逃跑/交配等决策禁用位）----
                // 只记 recordable 的单位。Actor.decisions 是 DecisionAsset[]，_decision_disabled 是同序 bool[]。
                // 防刷屏三层：① 首次可记录只存基线不落笔（鹰眼落圣痕那刻不许倾倒全部现状）
                // ② 新签名要连续两轮一致才落笔（冷却/行动导致的瞬时翻转撑不过一轮，cooldown_on_launch_failure）
                bool recBefore = known && st.Rec;
                bool mindBaseline = !recBefore || string.IsNullOrEmpty(st.Mind);
                if (recordable)
                {
                    try
                    {
                        object[] decs = GameBridge.Get(u, "decisions") as object[];
                        bool[] dis = GameBridge.Get(u, "_decision_disabled") as bool[];
                        if (decs != null && dis != null && dis.Length >= decs.Length)
                        {
                            StringBuilder msb = new StringBuilder();
                            for (int di = 0; di < decs.Length; di++)
                            {
                                if (decs[di] == null) continue;
                                string did = GameBridge.AssetId(decs[di]);
                                if (string.IsNullOrEmpty(did)) did = decs[di].GetType().Name + di;
                                string dn = GameBridge.AssetName(decs[di]);
                                if (string.IsNullOrEmpty(dn)) dn = LocDecisionName(did);
                                if (string.IsNullOrEmpty(dn)) dn = did;
                                if (msb.Length > 0) msb.Append('\u0001');
                                msb.Append(did).Append('\u0002').Append(dis[di] ? '1' : '0').Append('\u0002').Append(dn);
                            }
                            ns.Mind = msb.ToString();
                            if (!mindBaseline && ns.Mind != st.Mind && ns.Mind == st.MindPending)
                            {
                                // 连续两轮一致 → 确认变更，逐项对比禁用位
                                Dictionary<string, bool> was = new Dictionary<string, bool>(), nowD = new Dictionary<string, bool>();
                                Dictionary<string, string> nameOf = new Dictionary<string, string>();
                                foreach (string s in SetOf(st.Mind)) { string[] pr = s.Split('\u0002'); if (pr.Length >= 3) { was[pr[0]] = pr[1] == "1"; nameOf[pr[0]] = pr[2]; } }
                                foreach (string s in SetOf(ns.Mind)) { string[] pr = s.Split('\u0002'); if (pr.Length >= 3) { nowD[pr[0]] = pr[1] == "1"; nameOf[pr[0]] = pr[2]; } }
                                foreach (string did2 in nowD.Keys)
                                {
                                    bool wasDis, nowDis = nowD[did2];
                                    if (was.TryGetValue(did2, out wasDis) && wasDis == nowDis) continue;
                                    string dn2;
                                    if (!nameOf.TryGetValue(did2, out dn2)) dn2 = did2;
                                    Emit("edit", nowDis ? "mind_off" : "mind_on",
                                         nowDis ? "神禁 " + name + " 之「" + dn2 + "」。"
                                                : "神许 " + name + " 之「" + dn2 + "」。", true);
                                }
                            }
                            ns.MindPending = ns.Mind;
                        }
                        else { ns.Mind = known ? st.Mind : ""; ns.MindPending = ns.Mind; }
                    }
                    catch (Exception me) { Debug.LogWarning("[Chroniclaw] DiffMind: " + me.Message); }
                }
                else { ns.Mind = known ? st.Mind : ""; ns.MindPending = ns.Mind; }
                ns.Rec = recordable;

                _edits[key] = ns;

                // ---- 亚种/血脉 ----
                // 0.51.2 里没有 `Subspecies` 类，只有 `SubspeciesData` + 两个容器
                // （`SubspeciesActorBirthTraits` / `SubspeciesTraitsContainer`）。
                // 旧实现只认 `_actor_birth_traits._traits`，取不到就直接 return；
                // 后来又改成全字段扫，会把染色体哈希扫进来（假条目刷屏）。
                // 现在只读下面四个**稳定 id 源**。
                object ss = GameBridge.Get(u, "subspecies");
                if (ss == null) return;
                object skv = GameBridge.Get(ss, "_hashcode");
                long sk = skv is int ? (int)skv : ss.GetHashCode();

                // 每个亚种每轮只算一次：克隆雨会一次放出几百只同亚种单位，
                // 逐只重建签名（几千个字符串）就是「一放神力就卡、内存暴涨」的主因。
                // 注意：下面的「新生标记」必须在这句**之前**——同亚种的第二只单位会在这里提前返回，
                // 但它是新生的这一事实仍然要记下来（血脉门控靠它区分「变异」与「神的手」）。
                if (!known) _subBornAt[sk] = UnityEngine.Time.realtimeSinceStartup;
                if (!_subRound.Add(sk)) return;

                // 只读**稳定的 id 源**，绝不扫全字段：
                //   ① SubspeciesData.saved_traits / saved_actor_birth_traits（存档同款，运行时可能为 null）
                //   ② _actor_birth_traits.getTraitsAsStrings()（出生特质的活数据）
                //   ③ ITraitsOwner.getTraits()
                // 之前用 CollectTraitSig 全字段兜底，会把 `saved_chromosome_data`（染色体）也扫进来，
                // 里面的元素没有资产 id、只能拿 GetHashCode → 每次扫描都不同 → 签名每轮都变，
                // 于是每隔 10 秒就吐一条「神改写 XX 的血脉，去「446」「-1021721970」…」，又长又假，还卡。
                StringBuilder bsb = new StringBuilder();
                bool marked = false;
                AppendIds(GameBridge.Get(ss, "saved_traits") as IEnumerable, "saved", bsb, ref marked);
                AppendIds(GameBridge.Get(ss, "saved_actor_birth_traits") as IEnumerable, "savedbirth", bsb, ref marked);
                object bt = GameBridge.Get(ss, "_actor_birth_traits");
                if (bt != null) AppendIds(GameBridge.Call(bt, "getTraitsAsStrings") as IEnumerable, "birth", bsb, ref marked);
                object liveTr = GameBridge.Call(ss, "getTraits");
                if (liveTr != null) AppendIds(EnumerableOf(liveTr), "live", bsb, ref marked);

                string sig = bsb.ToString();
                string oldSig;
                if (!_subBirth.TryGetValue(sk, out oldSig)) { _subBirth[sk] = sig; return; }
                if (sig == oldSig) return;
                _subBirth[sk] = sig;

                float nowRT = UnityEngine.Time.realtimeSinceStartup;
                List<string> badds = new List<string>(), bdels = new List<string>();
                foreach (string s in SetOf(sig)) if (!SetOf(oldSig).Contains(s)) { int q = s.IndexOf('\u0002'); badds.Add(s.Substring(q + 1)); }
                foreach (string s in SetOf(oldSig)) if (!SetOf(sig).Contains(s)) { int q = s.IndexOf('\u0002'); bdels.Add(s.Substring(q + 1)); }
                badds = Dedup(badds); bdels = Dedup(bdels);

                // 门控：
                //   硬证据 ① 亚种带编辑器标记（圣痕/转基因生体…）
                //          ② 基因编辑器开着或刚关 15 秒
                //   软证据 ③ 这只单位「神在乎」（真名/最爱/附身/跟随）——作者改亚种基本都在盯着的那只身上，
                //           标记 id 万一漏了，靠它兜住「改了没反应」
                //        ④ 一次动了两项以上：自然突变只掷一项，成批变化一定是人手
                //   排除项：刚有新生（25 秒内）+ 只动一项 → 判为自然变异，静默更新基线
                //           （以前第三路无条件放行，于是神盯着的单位自然突变也会记一条「神改写血脉」）
                float born;
                bool justBred = _subBornAt.TryGetValue(sk, out born) && nowRT - born < 25f;
                bool bulkEdit = (badds.Count + bdels.Count) >= 2;
                bool softGate = recordable && !(justBred && !bulkEdit);
                bool geneGate = marked || (nowRT - _geneEditorSeen < 15f) || softGate;
                if (!geneGate)
                {
                    // 「本来会记、但被判成自然变异」也写一行诊断：作者改了亚种却没反应时能直接查到这里
                    string why = (recordable && justBred && !bulkEdit) ? "刚有新生，单特质变化判为自然变异" : "";
                    LogUnmarked("subspecies", "sub:" + sk, why + " +[" + string.Join(",", badds.ToArray()) +
                                "] -[" + string.Join(",", bdels.ToArray()) + "]");
                    return;
                }
                float lastT;
                if (_subLast.TryGetValue(sk, out lastT) && nowRT - lastT < 10f) return;

                // 亚种名（物种名）：出生特质挂的 ActorAsset → getAsset() → name 字段
                object sa = null;
                if (bt != null) sa = GameBridge.Get(bt, "_asset");
                if (sa == null) sa = GameBridge.Call(ss, "getAsset");
                string spName = sa != null ? GameBridge.AssetName(sa) : "";
                if (string.IsNullOrEmpty(spName) || IsDigits(spName)) spName = GameBridge.Str(ss, "name", "");
                if (string.IsNullOrEmpty(spName) || IsDigits(spName)) spName = "某亚种";

                if (!marked && badds.Count > 0)
                    Debug.Log("[Chroniclaw] 血脉无标记落笔 " + spName + " +[" + string.Join("|", badds.ToArray()) +
                              "] -[" + string.Join("|", bdels.ToArray()) + "]");

                StringBuilder bb = new StringBuilder("神改写 " + spName + " 的血脉");
                if (badds.Count > 0) bb.Append("，赋").Append(Quoted(badds));
                if (bdels.Count > 0) bb.Append("，去").Append(Quoted(bdels));
                bb.Append("之性。");
                _subLast[sk] = nowRT;
                Emit("edit", "blood_change", bb.ToString(), true);
            }
        }

        // ---------- 群体级：宗教/文化/语言/氏族 的出现、消散、更名 ----------
        // 这些是「面对群体」的东西，作者明确要求写入世界史。防御式：在 MapBox 上找类型名
        // 含 Religion/Culture/Language/Clan 的集合字段，逐个 id+name 签名差分。
        static readonly Dictionary<string, string> _groupSig = new Dictionary<string, string>();
        static readonly Dictionary<string, string> GroupFields = new Dictionary<string, string>
        {
            { "religion", "宗教" }, { "culture", "文化" }, { "language", "语言" }, { "clan", "氏族" },
        };

        // 编辑器特有标记（作者指路）：只有带这些特质的对象才是「神改过的」——
        // 圣痕=单位/出生特质编辑器；转基因生体=亚种基因编辑；神圣加密=语言；基因工程血液=氏族；
        // 神圣洞察=宗教；雕琢族裔=文化。
        static readonly HashSet<string> EditorMarkers = new HashSet<string>
        {
            "圣痕", "转基因生体", "神圣加密", "基因工程血液", "神圣洞察", "雕琢族裔",
        };

        // 同一批标记的 **资产 id 片段**（比中文名硬：名字随语言变，id 不变）。
        // 从游戏语言表（`.workbuddy/probe/en_locale.json`）反查到的实测映射：
        //   圣痕   = trait_scar_of_divinity
        //   宗教   = religion_trait_divine_insight
        //   文化   = culture_trait_ethno_sculpted
        //   语言   = language_trait_divine_encryption
        //   氏族   = clan_trait_geb（GEB = Genetic Engineering Blood）
        //   亚种   = 含 transgen（若版本改名，靠扫描到的真实 id 再补）
        static readonly string[] MarkerIdParts =
        {
            "scar_of_divinity", "divine_insight", "ethno_sculpted", "divine_encryption", "_geb", "transgen",
        };

        static bool IsEditorMarker(string id, string name)
        {
            if (!string.IsNullOrEmpty(name))
            {
                // 本地化表里部分特质名是「UTF-8 被当 GBK 读」的乱码，先还原再比对，
                // 否则「神圣洞察」这类标记会认不出来（群体收录门槛与「神之编辑」都靠它）。
                if (EditorMarkers.Contains(name)) return true;
                string fixedName = GameBridge.FixMojibake(name);
                if (!ReferenceEquals(fixedName, name) && EditorMarkers.Contains(fixedName)) return true;
            }
            if (string.IsNullOrEmpty(id)) return false;
            string low = id.ToLowerInvariant();
            for (int i = 0; i < MarkerIdParts.Length; i++)
                if (low.IndexOf(MarkerIdParts[i], StringComparison.Ordinal) >= 0) return true;
            return false;
        }
        // 群体特质签名（教义/习俗等的差分基线）
        static readonly Dictionary<string, string> _groupTraitSig = new Dictionary<string, string>();
        // 群体第一次被扫到的时刻（新群体填充期宽限）
        static readonly Dictionary<string, float> _groupFirstSeen = new Dictionary<string, float>();
        // 新群体宽限：刚出现的宗教/文化/语言/氏族，60 秒内成员的加入不落笔（出现本身就是新闻）
        static readonly Dictionary<string, float> _groupNewSince = new Dictionary<string, float>();

        /// <summary>像个名字：非空、非纯数字（AssetName 对 MetaObject 常返回 "1" 这种 id）。</summary>
        static bool GoodName(string s)
        {
            return !string.IsNullOrEmpty(s) && s != "null" && !IsDigits(s);
        }

        static string MetaObjName(object o)
        {
            if (o == null) return "";
            string n = GameBridge.AssetName(o);
            if (GoodName(n)) return n;
            // 依次试：metadata.name → 对象 name → getName() → data.name → data.custom_name
            object md = GameBridge.Call(o, "getMetaData");
            if (md != null && GoodName(n = GameBridge.Str(md, "name", ""))) return n;
            if (GoodName(n = GameBridge.Str(o, "name", ""))) return n;
            object nm = GameBridge.Call(o, "getName");
            if (nm != null && GoodName(n = nm.ToString())) return n;
            object data = GameBridge.Get(o, "data");
            if (data != null)
            {
                if (GoodName(n = GameBridge.Str(data, "name", ""))) return n;
                if (GoodName(n = GameBridge.Str(data, "custom_name", ""))) return n;
            }
            string id = GameBridge.AssetId(o);
            return string.IsNullOrEmpty(id) ? "" : id;
        }

        /// <summary>安全取字段表（实现在 GameBridge，全局一份）：遭遇 TypeLoadException 时
        /// 逐基类 DeclaredOnly 兜底，避免「一个字段加载失败 → 整层扫不到 → 静默失效」。</summary>
        static FieldInfo[] SafeFields(Type t) { return GameBridge.SafeFields(t); }

        static bool IsDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char c in s) if (!char.IsDigit(c) && c != '-') return false;
            return true;
        }

        /// <summary>群体在世的成员数（信众/族众）。游戏没有现成计数，
        /// 只能扫单位自己带的 religion/culture/language/clan 四个 id 累加。
        /// 9 秒一次、上限 2000 只：只用于「志」里的峰值，不参与任何判定。</summary>
        static float _groupCountAt = -999f;
        static void CountGroupMembers()
        {
            try
            {
                float now = UnityEngine.Time.realtimeSinceStartup;
                if (now - _groupCountAt < 9f) return;
                _groupCountAt = now;
                IList list = GameBridge.GetUnitList();
                if (list == null) return;
                Dictionary<string, int> cnt = new Dictionary<string, int>();
                int cap = Math.Min(2000, list.Count);
                for (int i = 0; i < cap; i++)
                {
                    object u = list[i];
                    if (u == null) continue;
                    object d = GameBridge.Get(u, "data");
                    if (d == null) continue;
                    CountOne(cnt, "religion", GameBridge.Int(d, "religion", -1));
                    CountOne(cnt, "culture", GameBridge.Int(d, "culture", -1));
                    CountOne(cnt, "language", GameBridge.Int(d, "language", -1));
                    CountOne(cnt, "clan", GameBridge.Int(d, "clan", -1));
                }
                foreach (KeyValuePair<string, int> kv in cnt)
                {
                    int p = kv.Key.IndexOf(':');
                    if (p <= 0) continue;
                    Registry.SetGroupMembers(kv.Key.Substring(0, p), kv.Key.Substring(p + 1), kv.Value);
                }
            }
            catch { }
        }

        static void CountOne(Dictionary<string, int> cnt, string kind, int id)
        {
            if (id < 0) return;
            string k = kind + ":" + id;
            int n;
            cnt.TryGetValue(k, out n);
            cnt[k] = n + 1;
        }

        static void DiffGroups()
        {
            object box = GameBridge.MapBox();
            if (box == null) return;
            try
            {
                foreach (FieldInfo f in SafeFields(box.GetType()))
                {
                    string ft = f.FieldType.Name.ToLowerInvariant();
                    string kind = "";
                    foreach (string k in GroupFields.Keys)
                        if (ft.Contains(k)) { kind = k; break; }
                    if (kind.Length == 0) continue;
                    // 字段值是 XxxManager 包装（ReligionManager 等），真正的列表在它的 .list 字段里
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
                    if (coll == null) continue;

                    Dictionary<string, string> now = new Dictionary<string, string>();
                    Dictionary<string, object> nowObjs = new Dictionary<string, object>();
                    int guard = 0;
                    foreach (object item in coll)
                    {
                        if (item == null || guard++ > 500) break;
                        string id = GameBridge.AssetId(item);
                        if (string.IsNullOrEmpty(id)) id = item.GetHashCode().ToString();
                        now[id] = MetaObjName(item);
                        nowObjs[id] = item;
                        // 活档案：每轮都刷新（不止变化轮），否则 last 会停在出现的年份
                        int gx, gy;
                        PosOf(item, out gx, out gy);
                        Registry.TouchGroup(kind, id, now[id], -1, gx, gy);
                        DiffGroupTraitsOf(kind, item);
                        ScanGroupContent(kind, id, item);
                    }
                    string fld = f.Name;
                    string oldSig;
                    _groupSig.TryGetValue(fld, out oldSig);
                    StringBuilder gsb = new StringBuilder();
                    foreach (KeyValuePair<string, string> kv in now)
                    {
                        if (gsb.Length > 0) gsb.Append('\u0001');
                        gsb.Append(kv.Key).Append('\u0002').Append(kv.Value);
                    }
                    string newSig = gsb.ToString();
                    if (oldSig == null) { _groupSig[fld] = newSig; continue; }
                    if (oldSig == newSig) { _groupSig[fld] = newSig; continue; }
                    _groupSig[fld] = newSig;

                    Dictionary<string, string> oldMap = new Dictionary<string, string>();
                    foreach (string s in SetOf(oldSig)) { int p = s.IndexOf('\u0002'); if (p > 0) oldMap[s.Substring(0, p)] = s.Substring(p + 1); }
                    string label = GroupFields[kind];
                    string prefix = kind == "religion" ? "R:" : kind == "culture" ? "Cu:" :
                                    kind == "language" ? "L:" : "Cl:";
                    foreach (KeyValuePair<string, string> kv in now)
                        if (!oldMap.ContainsKey(kv.Key))
                        {
                            _groupNewSince[kind + ":" + kv.Key] = UnityEngine.Time.realtimeSinceStartup;
                            object gi = nowObjs.ContainsKey(kv.Key) ? nowObjs[kv.Key] : null;
                            EmitObj("group", kind + "_new", label + "「" + kv.Value + "」现于世间。", true,
                                    prefix + kv.Key, kv.Value, gi, kind + "_new");
                        }
                        else if (oldMap[kv.Key] != kv.Value && kv.Value.Length > 0)
                        {
                            object gi = nowObjs.ContainsKey(kv.Key) ? nowObjs[kv.Key] : null;
                            EmitObj("group", kind + "_rename", label + "「" + oldMap[kv.Key] + "」更名「" + kv.Value + "」。", true,
                                    prefix + kv.Key, kv.Value, gi, kind + "_rename");
                        }
                    foreach (KeyValuePair<string, string> kv in oldMap)
                        if (!now.ContainsKey(kv.Key))
                        {
                            EmitObj("group", kind + "_gone", label + "「" + kv.Value + "」就此消散。", true,
                                    prefix + kv.Key, kv.Value, null, kind + "_gone");
                            Registry.MarkGone(prefix + kv.Key, GameBridge.Year, false);
                        }
                }
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] DiffGroups: " + e.Message); }
        }

        /// <summary>群体（宗教/文化/语言/氏族）自身内容的差分。
        /// 读口优先级：`ITraitsOwner.getTraits()`（活数据）→ 对象与 `data` 上的内容字段
        /// （`saved_traits` / `*traits*` / `decisions_assets` / `spells` / `rites`）。
        /// 内容字段不会再因成员流动自然变化，所以不强制要求编辑器标记；
        /// 成员（cities/kingdoms）与命名数据不扫，避免刷屏与遍历大列表。
        /// 新群体出现后 8 秒内「从无到有」当基线（游戏在建它），之后一律按神的手术记账。
        /// </summary>
        static void DiffGroupTraitsOf(string kind, object item)
        {
            try
            {
                string gid = GameBridge.AssetId(item);
                if (string.IsNullOrEmpty(gid)) gid = item.GetHashCode().ToString();
                string gname = MetaObjName(item);
                // 首次见到这个群体的时刻（用于「刚建好时的自然填充」宽限）
                if (!_groupFirstSeen.ContainsKey(kind + ":" + gid))
                    _groupFirstSeen[kind + ":" + gid] = UnityEngine.Time.realtimeSinceStartup;

                // 扫**所有**候选源：包装对象 + 它身上每个类型名含 "Data" 的字段（`data` / `_data` / …）
                // + getMetaData()。以前只认 `data` 这一个字段名；0.51.2 里取不到它就整层漏扫，
                // 于是 `saved_traits`（宗教/文化/语言/氏族的特质 id 列表）永远看不到 ——
                // 这就是作者「改宗教/文化/语言/氏族全都没反应」的根因。
                List<object> srcs = new List<object>();
                srcs.Add(item);
                Type ot = item.GetType();
                while (ot != null && ot != typeof(object))
                {
                    foreach (FieldInfo df in SafeFields(ot))
                    {
                        // 按**运行时类型**认，不按字段声明类型：`data` 可能是泛型字段 `T`，
                        // 声明类型名里没有 "Data"，但取值出来是 `ReligionData` 这种。
                        object dv;
                        try { dv = df.GetValue(item); } catch { continue; }
                        if (dv == null || ReferenceEquals(dv, item)) continue;
                        string dn;
                        try { dn = dv.GetType().Name; } catch { continue; }
                        if (dn.IndexOf("Data", StringComparison.Ordinal) < 0) continue;
                        bool dup = false;
                        for (int i = 0; i < srcs.Count; i++) if (ReferenceEquals(srcs[i], dv)) { dup = true; break; }
                        if (!dup) srcs.Add(dv);
                    }
                    ot = ot.BaseType;
                }
                object meta = GameBridge.Call(item, "getMetaData");
                if (meta != null && !ReferenceEquals(meta, item))
                {
                    bool dup = false;
                    for (int i = 0; i < srcs.Count; i++) if (ReferenceEquals(srcs[i], meta)) { dup = true; break; }
                    if (!dup) srcs.Add(meta);
                }

                DumpGroupOnce(kind, item, srcs);

                // 正路：群体自己就是 ITraitsOwner，`getTraits()` 返回**活着的**特质集合。
                // 字段里的 `saved_traits` 只在存档序列化时才是实时数据，运行时常常是 null ——
                // 这就是「宗教能记（借 spells 顺带）、氏族/文化/语言记不到」的真正原因。
                object live = GameBridge.Call(item, "getTraits");
                IEnumerable liveEnum = live == null ? null : EnumerableOf(live);
                // 一次编辑的变化先全部收集，扫完再合成一句（见 EmitGroupEdit）
                List<GroupDelta> deltas = new List<GroupDelta>();
                if (liveEnum != null)
                {
                    GroupDelta d0 = DiffOneGroupList(kind, gid, item, gname, kind + ":" + gid + ":@traits", "@traits", liveEnum);
                    if (d0 != null) deltas.Add(d0);
                }

                for (int layer = 0; layer < srcs.Count; layer++)
                {
                    object src = srcs[layer];
                    if (src == null) continue;
                    foreach (FieldInfo tf in SafeFields(src.GetType()))
                    {
                        // 只做「内容字段」：特质/教义/法术/仪式。
                        // 其余（cities/kingdoms/books/_onomastics_data/base_stats…）是成员与统计，
                        // 既有别的通道在记，又会在自然增长时刷屏；顺带省掉每轮遍历大列表的开销。
                        if (!IsGroupContentField(tf.Name)) continue;
                        // getTraits() 已经覆盖了持久化特质列表，别重复记一遍
                        if (liveEnum != null && tf.Name.StartsWith("saved_traits", StringComparison.Ordinal)) continue;
                        object raw;
                        try { raw = tf.GetValue(src); } catch { continue; }
                        IEnumerable tc = EnumerableOf(raw);
                        if (tc == null) continue;
                        string key = kind + ":" + gid + ":" + src.GetType().Name + ":" + tf.Name;
                        GroupDelta d = DiffOneGroupList(kind, gid, item, gname, key, tf.Name, tc);
                        if (d != null) deltas.Add(d);
                    }
                }
                bool statsChanged = false;
                // BaseStats（编辑器改成员加成会动它）：把原始数值字段做成签名
                foreach (FieldInfo tf in SafeFields(item.GetType()))
                {
                    object v;
                    try { v = tf.GetValue(item); } catch { continue; }
                    if (v == null || !v.GetType().Name.Contains("BaseStats")) continue;
                    string key = kind + ":" + gid + ":bs_" + tf.Name;
                    StringBuilder tsb = new StringBuilder();
                    foreach (FieldInfo bf in SafeFields(v.GetType()))
                    {
                        object bv;
                        try { bv = bf.GetValue(v); } catch { continue; }
                        if (bv == null || !(bv is string || bv.GetType().IsPrimitive || bv.GetType().IsEnum)) continue;
                        if (tsb.Length > 0) tsb.Append('\u0001');
                        tsb.Append(bf.Name).Append('\u0002').Append(bv);
                    }
                    string sig = tsb.ToString();
                    string oldSig;
                    if (!_groupTraitSig.TryGetValue(key, out oldSig)) { _groupTraitSig[key] = sig; continue; }
                    if (sig == oldSig) continue;
                    _groupTraitSig[key] = sig;
                    // BaseStats 变化只在群体带标记时入史；无标记只记日志
                    if (!GroupMarked(kind, item))
                    {
                        LogUnmarked(kind, key, "BaseStats 变化 old=" + oldSig.Substring(0, Math.Min(120, oldSig.Length)));
                        continue;
                    }
                    statsChanged = true;
                }

                EmitGroupEdit(kind, gname, deltas, statsChanged);
            }
            catch (Exception e) { LogUnmarked(kind, "grp-ex:" + e.GetType().Name, e.Message); }
        }

        /// <summary>群体上值得入史的「内容字段」：特质 / 教义 / 法术 / 仪式。
        /// 成员（cities/kingdoms）、命名数据、题材列表都不算——那些会自然增长。</summary>
        static bool IsGroupContentField(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.ToLowerInvariant();
            if (n == "traits" || n == "saved_traits" || n == "saved_actor_birth_traits") return true;
            // 所有 `saved_*` 都是持久化层（saved_traits / saved_actor_birth_traits / saved_chromosome_data…），
            // 编辑器的写入最终都落在这里。
            if (n.StartsWith("saved_")) return true;
            // clan_traits / culture_traits / religion_traits 这类带前缀的也要认；
            // 但 `_traits_town_plan_zones`（城镇规划区域）会自然变动，排除掉。
            if (n.IndexOf("trait", StringComparison.Ordinal) >= 0 && n.IndexOf("town_plan", StringComparison.Ordinal) < 0) return true;
            if (n.IndexOf("decisions", StringComparison.Ordinal) >= 0) return true;
            if (n.IndexOf("spells", StringComparison.Ordinal) >= 0) return true;
            if (n.IndexOf("rites", StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        // 群体结构诊断导出：每 kind 每 45 秒一行，最多 8 行。
        // **列出全部字段（含 null）**——之前只列「可枚举且非空」的字段，结果 `saved_traits` 为 null 时
        // 连字段名都看不到，误判成「没有这个字段」。改成这样能直接看出：字段在不在、是不是 null。
        static readonly Dictionary<string, float> _groupDumpAt = new Dictionary<string, float>();
        static readonly Dictionary<string, int> _groupDumpN = new Dictionary<string, int>();
        static bool _diagOn;
        static float _diagCheckedAt = -999f;
        /// <summary>`_diag.on` 开关（5 秒缓存，别每次扫描都发一次文件系统调用）。</summary>
        internal static bool DiagOn()
        {
            float t = UnityEngine.Time.realtimeSinceStartup;
            if (t - _diagCheckedAt < 5f) return _diagOn;
            _diagCheckedAt = t;
            try
            {
                _diagOn = !string.IsNullOrEmpty(RootDir) && File.Exists(Path.Combine(RootDir, "_diag.on"));
            }
            catch { _diagOn = false; }
            return _diagOn;
        }

        static void DumpGroupOnce(string kind, object item, List<object> srcs)
        {
            try
            {
                if (!DiagOn() && !CfgBool("debug_log")) return;
                float now = UnityEngine.Time.realtimeSinceStartup;
                float last;
                int n;
                _groupDumpN.TryGetValue(kind, out n);
                if (n >= 8) return;
                if (_groupDumpAt.TryGetValue(kind, out last) && now - last < 45f) return;
                _groupDumpAt[kind] = now;
                _groupDumpN[kind] = n + 1;

                StringBuilder b = new StringBuilder("[Chroniclaw] dump#" + (n + 1) + " " + kind +
                                                    " item=" + item.GetType().Name);
                // getTraits() 是群体特质的正路读口，单独报一下：null / 元素数 / 类型
                try
                {
                    object lt = GameBridge.Call(item, "getTraits");
                    if (lt == null) b.Append(" | getTraits=null");
                    else
                    {
                        IEnumerable le = lt as IEnumerable;
                        int lc = -1;
                        if (le != null)
                        {
                            lc = 0;
                            foreach (object o in le) { if (o == null || lc > 200) break; lc++; }
                        }
                        b.Append(" | getTraits=").Append(lt.GetType().Name).Append(':').Append(lc);
                    }
                }
                catch (Exception ex) { b.Append(" | getTraits=EX:").Append(ex.GetType().Name); }
                for (int i = 0; i < srcs.Count; i++)
                {
                    object s = srcs[i];
                    b.Append(" | src").Append(i).Append('=').Append(s.GetType().Name).Append(':');
                    int guard = 0;
                    foreach (FieldInfo f in SafeFields(s.GetType()))
                    {
                        if (guard++ > 120) break;
                        string tn;
                        try { tn = f.FieldType.Name; } catch { tn = "?"; }
                        object v = null;
                        try { v = f.GetValue(s); } catch { }
                        string val;
                        if (v == null) val = "null";
                        else if (v is string) val = "str";
                        else
                        {
                            IEnumerable ie = v as IEnumerable;
                            if (ie != null)
                            {
                                int c = 0;
                                try { foreach (object o in ie) { if (o == null || c > 40) break; c++; } } catch { }
                                val = c.ToString();
                            }
                            else val = tn;
                        }
                        b.Append(' ').Append(f.Name).Append('<').Append(tn).Append(">=").Append(val);
                    }
                }
                Debug.Log(b.ToString());
            }
            catch { }
        }

        /// <summary>把一串 id（string 或资产对象）追进签名。哈希 id（既没有真名、id 又是数字）直接丢掉——
        /// 那些是染色体/容器里的无 id 元素，每次扫描都不一样，留着会让签名永远"在变"。</summary>
        static bool AppendIds(IEnumerable src, string tag, StringBuilder sb, ref bool marked)
        {
            if (src == null || src is string) return false;
            bool any = false;
            int guard = 0;
            foreach (object el in src)
            {
                if (el == null || guard++ > 400) break;
                string id, n;
                string s = el as string;
                if (s != null) { id = s; n = GameBridge.TraitNameById(s); }
                else
                {
                    id = GameBridge.AssetId(el);
                    n = GameBridge.AssetName(el);
                    if (string.IsNullOrEmpty(n) || IsDigits(n))
                    {
                        object md = GameBridge.Call(el, "getMetaData");
                        if (md != null) n = GameBridge.Str(md, "name", n);
                    }
                }
                // 既没有真名、id 又是纯数字 = 拿 GetHashCode 顶上的哈希 id，丢
                if (IsDigits(id) && (string.IsNullOrEmpty(n) || IsDigits(n))) continue;
                any = true;
                if (string.IsNullOrEmpty(n) || IsDigits(n)) n = id;
                if (IsEditorMarker(id, n)) marked = true;
                if (sb.Length > 0) sb.Append('\u0001');
                sb.Append(tag).Append('\u0003').Append(id).Append('\u0002').Append(n);
            }
            return any;
        }

        /// <summary>把一个字段值解成集合：本身是 IEnumerable 就用；否则往里找一层（SpellHolder 这类容器）。</summary>
        static IEnumerable EnumerableOf(object v)
        {
            if (v == null || v is string) return null;
            IEnumerable direct = v as IEnumerable;
            if (direct != null) return direct;
            try
            {
                foreach (FieldInfo f in SafeFields(v.GetType()))
                {
                    if (f.FieldType == typeof(string) || !f.FieldType.Name.Contains("Enumerable")
                        && !(f.FieldType.Name.StartsWith("List") || f.FieldType.Name.StartsWith("HashSet") || f.FieldType.Name.StartsWith("Dictionary"))) continue;
                    object inner;
                    try { inner = f.GetValue(v); } catch { continue; }
                    IEnumerable ie = inner as IEnumerable;
                    if (ie != null && !(ie is string)) return ie;
                }
            }
            catch { }
            return null;
        }

        /// <summary>群体刚出现后的 8 秒内是「填充期」：字段从无到有是游戏在建它，不是神的手术。
        /// 实测填充发生在建组后 1~2 个 tick（≤3 秒），给太长会把作者刚进世界就做的编辑吞掉。</summary>
        static bool IsGroupInGrace(string kind, string gid)
        {
            float seen;
            if (!_groupFirstSeen.TryGetValue(kind + ":" + gid, out seen)) return false;
            return UnityEngine.Time.realtimeSinceStartup - seen < 8f;
        }

        /// <summary>一次群体差分里的「一条变化」：哪个字段、加了什么、去了什么。
        /// 不直接落笔 —— 同一个群体一次编辑常常同时动教义/法术/特质，
        /// 收集起来最后合成一句话（见 `EmitGroupEdit`），否则一次编辑会拆成 2~3 行。</summary>
        class GroupDelta
        {
            public string Field;
            public List<string> Adds = new List<string>();
            public List<string> Dels = new List<string>();
            public GroupDelta(string f) { Field = f; }
        }

        static GroupDelta DiffOneGroupList(string kind, string gid, object item, string gname, string key, string fieldName, IEnumerable tc)
        {
            try
            {
                // 「内容字段」= 特质/教义/法术/性状——这些是编辑器改出来的，
                // 靠成员流动、命名数据变化不会自然产生，所以不做标记门控。
                // （成员 cities/kingdoms、_onomastics_data 这类仍走诊断，避免刷屏）
                bool contentField =
                    fieldName.IndexOf("saved_traits", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    fieldName.IndexOf("traits", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    fieldName.IndexOf("decisions", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    fieldName.IndexOf("spells", StringComparison.OrdinalIgnoreCase) >= 0;

                StringBuilder tsb = new StringBuilder();
                bool marked = false;
                List<string> names = new List<string>();
                int guard = 0;
                foreach (object el in tc)
                {
                    if (el == null || guard++ > 300) break;

                    string id;
                    string n;
                    if (el is string)
                    {
                        id = (string)el;
                        n = GameBridge.TraitNameById(id);
                    }
                    else
                    {
                        id = GameBridge.AssetId(el);
                        if (string.IsNullOrEmpty(id)) id = el.GetHashCode().ToString();
                        n = GameBridge.AssetName(el);
                        try { if (string.IsNullOrEmpty(n) || IsDigits(n)) { object md = GameBridge.Call(el, "getMetaData"); if (md != null) n = GameBridge.Str(md, "name", n); } } catch { }
                    }
                    if (string.IsNullOrEmpty(n)) n = id;
                    if (IsEditorMarker(id, n)) marked = true;
                    names.Add(n);
                    if (tsb.Length > 0) tsb.Append('\u0001');
                    tsb.Append(id).Append('\u0002').Append(n);
                }
                string sig = tsb.ToString();
                string oldSig;
                bool fresh = !_groupTraitSig.TryGetValue(key, out oldSig);
                if (fresh) oldSig = "";
                if (sig == oldSig) { _groupTraitSig[key] = sig; return null; }
                bool inGrace = IsGroupInGrace(kind, gid);
                _groupTraitSig[key] = sig;

                // 三种情况都不记，当作「基线」：
                // ① 这一轮第一次见到这个字段（新建群体正在被游戏填充）
                // ② 宽限期内、且是从「空」被填成有内容（同上，只是字段晚一步出现）
                if (fresh && inGrace) return null;
                if (inGrace && string.IsNullOrEmpty(oldSig)) return null;

                if (!marked && !contentField)
                {
                    LogUnmarked(kind, key, fieldName + " 变化 +[" + DiffBrief(oldSig, sig, true) + "] -[" + DiffBrief(oldSig, sig, false) + "]");
                    return null;
                }
                List<string> adds = new List<string>(), dels = new List<string>();
                foreach (string s in SetOf(sig)) if (!SetOf(oldSig).Contains(s)) { int q = s.IndexOf('\u0002'); adds.Add(s.Substring(q + 1)); }
                foreach (string s in SetOf(oldSig)) if (!SetOf(sig).Contains(s)) { int q = s.IndexOf('\u0002'); dels.Add(s.Substring(q + 1)); }
                adds = Dedup(adds); dels = Dedup(dels);
                if (adds.Count == 0 && dels.Count == 0) return null;

                // 这里**不落笔**：把变化交回 DiffGroupTraitsOf，等这轮扫完再合成一句
                // （同一次编辑常常同时动教义/法术/特质，各发一条会拆成 2~3 行）。
                GroupDelta d = new GroupDelta(fieldName);
                d.Adds = adds; d.Dels = dels;
                return d;
            }
            catch { }
            return null;
        }

        /// <summary>把一次群体差分收集到的所有变化合成**一句**：
        /// 「神改写 宗教「Naism」，定「施肥中」为教义，授「spawn_vegetation」之术，赋「神圣洞察」之性。」
        /// 按类别排序（教义→法术→仪式→特质），跨字段同名去重，每类最多列 8 项。</summary>
        static void EmitGroupEdit(string kind, string gname, List<GroupDelta> deltas, bool stats)
        {
            if ((deltas == null || deltas.Count == 0) && !stats) return;
            string label = GroupFields.ContainsKey(kind) ? GroupFields[kind] : kind;
            StringBuilder sb = new StringBuilder("神改写 ").Append(label).Append("「").Append(gname).Append("」");
            AppendCat(sb, deltas, 0, "，定", "，废", "为教义");
            AppendCat(sb, deltas, 1, "，授", "，收", "之术");
            AppendCat(sb, deltas, 2, "，立", "，废", "为仪");
            AppendCat(sb, deltas, 3, "，赋", "，去", "之性");
            if (stats) sb.Append("，改其性分");
            sb.Append("。");
            Emit("group", kind + "_traits", sb.ToString(), true);
        }

        /// <summary>字段 → 类别：0 教义（decisions）1 法术（spells）2 仪式（rites）3 特质/其余。</summary>
        static int FieldCat(string field)
        {
            if (string.IsNullOrEmpty(field)) return 3;
            string n = field.ToLowerInvariant();
            if (n.IndexOf("decisions", StringComparison.Ordinal) >= 0) return 0;
            if (n.IndexOf("spells", StringComparison.Ordinal) >= 0) return 1;
            if (n.IndexOf("rites", StringComparison.Ordinal) >= 0) return 2;
            return 3;
        }

        /// <summary>把某一类别的「增/减」合并成一个分句。跨字段按名字去重
        /// （`getTraits()` 与 `saved_traits` 常常给同一批特质）。</summary>
        static void AppendCat(StringBuilder sb, List<GroupDelta> ds, int cat, string addVerb, string delVerb, string tail)
        {
            if (ds == null || ds.Count == 0) return;
            List<string> adds = new List<string>(), dels = new List<string>();
            HashSet<string> seenA = new HashSet<string>(), seenD = new HashSet<string>();
            for (int i = 0; i < ds.Count; i++)
            {
                if (FieldCat(ds[i].Field) != cat) continue;
                for (int j = 0; j < ds[i].Adds.Count; j++) if (seenA.Add(ds[i].Adds[j])) adds.Add(ds[i].Adds[j]);
                for (int j = 0; j < ds[i].Dels.Count; j++) if (seenD.Add(ds[i].Dels[j])) dels.Add(ds[i].Dels[j]);
            }
            if (adds.Count > 0) sb.Append(addVerb).Append(Quoted(adds)).Append(tail);
            if (dels.Count > 0) sb.Append(delVerb).Append(Quoted(dels));
        }

        /// <summary>把名字表排成「「a」「b」…等 N 项」。一次编辑动几十项时别把整页塞满。</summary>
        static string Quoted(List<string> xs, int max = 8)
        {
            if (xs == null || xs.Count == 0) return "";
            StringBuilder b = new StringBuilder();
            int n = xs.Count < max ? xs.Count : max;
            for (int i = 0; i < n; i++) b.Append("「").Append(xs[i]).Append("」");
            if (xs.Count > max) b.Append("…等 ").Append(xs.Count).Append(" 项");
            return b.ToString();
        }

        static List<string> Dedup(List<string> xs)
        {
            if (xs == null || xs.Count <= 1) return xs;
            HashSet<string> seen = new HashSet<string>();
            List<string> r = new List<string>();
            for (int i = 0; i < xs.Count; i++)
                if (!string.IsNullOrEmpty(xs[i]) && seen.Add(xs[i])) r.Add(xs[i]);
            return r;
        }

        static string DiffBrief(string oldSig, string sig, bool adds)
        {
            List<string> r = new List<string>();
            foreach (string s in SetOf(sig)) if (!SetOf(oldSig).Contains(s) && adds) { int q = s.IndexOf('\u0002'); r.Add(s.Substring(q + 1)); }
            foreach (string s in SetOf(oldSig)) if (!SetOf(sig).Contains(s) && !adds) { int q = s.IndexOf('\u0002'); r.Add(s.Substring(q + 1)); }
            return string.Join(",", r.ToArray());
        }

        static Dictionary<string, float> _unmarkedLog = new Dictionary<string, float>();
        static void LogUnmarked(string kind, string key, string what)
        {
            // 只有放了 `Chroniclaws\_diag.on` 才写：这些是「看见了但没入史」的排查信息，
            // 平时留着只会把 Player.log 刷满（改稿前实测一次运行几百行）。
            if (!DiagOn() && !CfgBool("debug_log")) return;
            float now = UnityEngine.Time.realtimeSinceStartup;
            float last;
            if (_unmarkedLog.TryGetValue(key, out last) && now - last < 30f) return;
            _unmarkedLog[key] = now;
            Debug.Log("[Chroniclaw] 诊断 " + kind + " 无标记变化 " + key + " " + what);
        }

        // 群体内容抽样：教义/习俗清单要列进「志」，同时用它判「被神改过」。
        // 每群 10 秒一次即可——内容不会逐帧变，扫太勤纯烧反射。
        static readonly Dictionary<string, float> _groupContentAt = new Dictionary<string, float>();

        static void ScanGroupContent(string kind, string gid, object item)
        {
            try
            {
                string k = kind + ":" + gid;
                float now = UnityEngine.Time.realtimeSinceStartup;
                float last;
                if (_groupContentAt.TryGetValue(k, out last) && now - last < 10f) return;
                _groupContentAt[k] = now;

                List<string> names = new List<string>();
                bool marked = false;
                // 正路：getTraits()（活数据）
                IEnumerable live = EnumerableOf(GameBridge.Call(item, "getTraits"));
                CollectTraitNames(live, names, ref marked);
                // 持久化层：data.saved_traits 是 id 列表，要反查名字
                object d = GameBridge.DataOf(item);
                if (d != null && !ReferenceEquals(d, item))
                {
                    IEnumerable saved = EnumerableOf(GameBridge.Get(d, "saved_traits"));
                    CollectTraitNames(saved, names, ref marked);
                }
                if (names.Count > 0)
                {
                    if (names.Count > 10) names.RemoveRange(10, names.Count - 10);
                    Registry.SetGroupTraits(kind, gid, string.Join("、", names.ToArray()));
                }
                if (marked) Registry.MarkKept(kind, gid);
            }
            catch { }
        }

        static void CollectTraitNames(IEnumerable src, List<string> into, ref bool marked)
        {
            if (src == null) return;
            int guard = 0;
            foreach (object el in src)
            {
                if (el == null || guard++ > 60) break;
                string id, n;
                if (el is string)
                {
                    id = (string)el;
                    n = GameBridge.TraitNameById(id);
                }
                else
                {
                    id = GameBridge.AssetId(el);
                    n = GameBridge.AssetName(el);
                    try { if (string.IsNullOrEmpty(n) || IsDigits(n)) { object md = GameBridge.Call(el, "getMetaData"); if (md != null) n = GameBridge.Str(md, "name", n); } } catch { }
                }
                if (IsEditorMarker(id, n)) marked = true;
                if (string.IsNullOrEmpty(n) || IsDigits(n)) n = id;
                n = GameBridge.FixMojibake(n);
                if (GameBridge.IsGarbled(n)) continue;   // 还原不回来的乱码不往书里写
                if (!string.IsNullOrEmpty(n) && !into.Contains(n)) into.Add(n);
            }
        }

        /// <summary>群体是否带编辑器标记：扫它全部集合字段的元素名。</summary>
        static bool GroupMarked(string kind, object item)        {
            try
            {
                foreach (FieldInfo tf in SafeFields(item.GetType()))
                {
                    IEnumerable tc = EnumerableOf(tf.GetValue(item));
                    if (tc == null) continue;
                    int guard = 0;
                    foreach (object el in tc)
                    {
                        if (el == null || guard++ > 300) break;
                        string n = GameBridge.AssetName(el);
                        try { if (string.IsNullOrEmpty(n) || IsDigits(n)) { object md = GameBridge.Call(el, "getMetaData"); if (md != null) n = GameBridge.Str(md, "name", n); } } catch { }
                        string eid = el as string;
                        if (eid == null) eid = GameBridge.AssetId(el);
                        if (IsEditorMarker(eid, n)) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        // ---------- 战争起止 ----------
        // 参考 mod「Chronicle」用的是 World.world.wars + war.main_attacker/main_defender（返回 Kingdom），
        // 但我们这版游戏（probe 实测）里没有 War 包装类，只有 WarData：
        //   WarData.main_attacker / main_defender 是 **Int64（王国 id）**
        //   WarData.war_type                     是战争类型 id（spite = 向全世界宣战）
        //   WarData.winner                       结束方：Nobody(0) 表示还在打
        // 所以先把 id 映射回 Kingdom，再走 IsRealm 判定。取不到就退回老的字段扫描。

        static Dictionary<string, string> _wars = new Dictionary<string, string>();

        /// <summary>按 id 找王国对象（战争里存的是 id，不是引用）。</summary>
        static object KingdomById(long id)
        {
            IList ks = GameBridge.GetList("kingdoms", "Kingdom");
            if (ks == null) return null;
            int guard = 0;
            for (int i = 0; i < ks.Count && guard < 500; i++, guard++)
            {
                object k = null;
                try { k = ks[i]; } catch { }
                if (k == null) continue;
                if (IdOf(k, i) == id) return k;
            }
            return null;
        }

        /// <summary>人物指标采样：门槛（击杀/等级）要用，历史上从未采过。
        /// 只采有真名的单位（无名的野怪进不了列传，采了也是噪音）。</summary>
        static void SampleActors()
        {
            IList list = GameBridge.GetUnitList();
            if (list == null) return;
            int cap = Math.Max(50, CfgInt("unit_cap"));
            int guard = 0, sampled = 0;
            for (int i = 0; i < list.Count && guard < cap && sampled < 300; i++, guard++)
            {
                object u = list[i];
                if (u == null) continue;
                string nm = ActorRealName(u);
                if (string.IsNullOrEmpty(nm)) continue;
                string uid = ObjId(u).ToString();
                if (!_knownUids.Contains(uid)) continue;   // 只跟踪上过史的人
                object d = GameBridge.Get(u, "data");
                int kills = d == null ? -1 : GameBridge.Int(d, "kills", -1);
                if (kills < 0) kills = GameBridge.Int(u, "kills", -1);
                // ActorData 里确实有 `level`（设计定稿 §10.4 的 notable_level 之前一直没用上）
                int level = d == null ? -1 : GameBridge.Int(d, "level", -1);
                int px, py;
                PosOf(u, out px, out py);
                Registry.TouchActor(uid, nm, "生灵", kills, level, px, py);
                sampled++;
            }
        }

        static long ObjId(object o)
        {
            object v = GameBridge.Get(o, "id");
            if (v != null) { try { return Convert.ToInt64(v); } catch { } }
            v = GameBridge.Call(o, "getID");
            if (v != null) { try { return Convert.ToInt64(v); } catch { } }
            return o.GetHashCode();
        }

        /// <summary>把 main_attacker/main_defender 读出来的东西（Kingdom 引用或 Int64 id）统一成对象。</summary>
        static object AsKingdom(object v)
        {
            if (v == null) return null;
            if (v is int || v is long || v is short) { try { return KingdomById(Convert.ToInt64(v)); } catch { return null; } }
            return v;
        }

        /// <summary>老兜底：按字段类型扫 War 上的 Kingdom 字段拼双方名。</summary>
        static string WarPair(object w, out string key)
        {
            key = null;
            if (w == null) return null;
            List<string> names = new List<string>();
            Type t = w.GetType();
            while (t != null)
            {
                foreach (FieldInfo f in SafeFields(t))
                {
                    if (f.FieldType.Name.IndexOf("Kingdom", StringComparison.Ordinal) < 0) continue;
                    object k = null;
                    try { k = f.GetValue(w); } catch { }
                    if (k == null) continue;
                    if (!GameBridge.IsRealm(k)) continue;
                    object md = GameBridge.Call(k, "getMetaData");
                    string n = md == null ? "" : GameBridge.Str(md, "name", "");
                    if (string.IsNullOrEmpty(n)) continue;
                    names.Add(n);
                }
                t = t.BaseType;
            }
            if (names.Count == 0) return null;
            key = string.Join("|", names.ToArray());
            return names.Count >= 2 ? names[0] + " 与 " + names[1] : null;
        }

        /// <summary>战争是否还在进行。WarData 没有 isAlive/hasEnded，靠 winner（Nobody=0）。</summary>
        static bool WarOngoing(object w)
        {
            if (!GameBridge.Bool(w, "isAlive", true)) return false;
            if (GameBridge.Bool(w, "hasEnded", false)) return false;
            object win = GameBridge.Get(w, "winner");
            if (win != null)
            {
                try
                {
                    if (Convert.ToInt32(win) == 0) return true;    // Nobody
                    return false;                                  // 已分胜负 = 已结束
                }
                catch { }
            }
            return true;
        }

        /// <summary>战争双方的显示句；取不到返回 null（该战争不入史）。</summary>
        static string WarLabel(object w, out string key)
        {
            key = null;
            if (w == null) return null;

            object a = AsKingdom(GameBridge.Get(w, "main_attacker"));
            object d = AsKingdom(GameBridge.Get(w, "main_defender"));
            if (a != null)
            {
                if (!GameBridge.IsRealm(a)) return null;
                string wt = GameBridge.Str(w, "war_type", "");
                bool totalWar = wt.IndexOf("spite", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                wt.IndexOf("total", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!totalWar && d != null && !GameBridge.IsRealm(d)) return null;

                string an = NameOf(a), dn = d == null ? "" : NameOf(d);
                key = ObjId(w) + "|" + an + "|" + (totalWar ? "*" : dn);
                if (totalWar || string.IsNullOrEmpty(dn)) return an + " 向世间宣战";
                return an + " 与 " + dn;
            }

            return WarPair(w, out key);
        }

        static void DiffWars()
        {
            IList list = GameBridge.GetList("wars");
            if (list == null) return;

            Dictionary<string, string> now = new Dictionary<string, string>();
            int guard = 0;
            for (int i = 0; i < list.Count && guard < 200; i++, guard++)
            {
                object w = null;
                try { w = list[i]; } catch { }
                if (w == null) continue;
                if (!WarOngoing(w)) continue;

                string key, pair;
                try { pair = WarLabel(w, out key); } catch { continue; }
                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(pair) && !now.ContainsKey(key))
                    now[key] = pair;
            }

            if (_wars.Count == 0) { _wars = now; return; }   // 开局基线

            // 战争双方是 WarData 上的 kingdom id（Int64），拼成 K: 前缀写进 eid；
            // 名字快照按「A 与 B」拆开写进 name，供检索/列传用。
            Dictionary<string, string> warEid = new Dictionary<string, string>();
            Dictionary<string, string> warName = new Dictionary<string, string>();
            for (int i = 0; i < list.Count && i < 200; i++)
            {
                object w = null;
                try { w = list[i]; } catch { }
                if (w == null) continue;
                string key, pair;
                try { pair = WarLabel(w, out key); } catch { continue; }
                if (string.IsNullOrEmpty(key)) continue;
                object av = GameBridge.Get(w, "main_attacker"), dv = GameBridge.Get(w, "main_defender");
                long aid = -1, did = -1;
                try { aid = Convert.ToInt64(av); } catch { }
                try { did = Convert.ToInt64(dv); } catch { }
                string eid = (aid > 0 ? "K:" + aid : "") + (did > 0 ? "|K:" + did : "");
                if (!string.IsNullOrEmpty(eid)) warEid[key] = eid;
                string[] parts = pair == null ? new string[0] : pair.Split(new[] { " 与 " }, StringSplitOptions.None);
                warName[key] = pair == null ? "" : string.Join("|", parts);
            }
            foreach (KeyValuePair<string, string> kv in now)
                if (!_wars.ContainsKey(kv.Key))
                    EmitObj("war", "war_start", kv.Value + " 开战。", true,
                            warEid.ContainsKey(kv.Key) ? warEid[kv.Key] : "",
                            warName.ContainsKey(kv.Key) ? warName[kv.Key] : kv.Value, null, "war_start");
            foreach (KeyValuePair<string, string> kv in _wars)
                if (!now.ContainsKey(kv.Key))
                    EmitObj("war", "war_end", kv.Value + " 罢兵言和。", true,
                            warEid.ContainsKey(kv.Key) ? warEid[kv.Key] : "",
                            warName.ContainsKey(kv.Key) ? warName[kv.Key] : kv.Value, null, "war_end");
            _wars = now;
        }

        // ---------- 灾变（核弹/天火这类走死亡分项计数器，日志不可达也能记） ----------

        static readonly string[][] DisasterKeys =
        {
            new[] { "deaths_explosion", "天火降世，亡" },
            new[] { "deaths_fire", "火焚，亡" },
            new[] { "deaths_divine", "神罚，亡" },
            new[] { "deaths_gravity", "重压，亡" },
            new[] { "deaths_acid", "酸蚀，亡" },
            new[] { "deaths_plague", "瘟疫，亡" },
            new[] { "deaths_eaten", "被噬，亡" }
        };

        static readonly Dictionary<string, int> _deathBase = new Dictionary<string, int>();

        // 最近一次神力施放（用于把死因增量归到具体神力/坐标，不引 Harmony 依赖）
        static string _lastPowerId = "", _lastPowerName = "";
        static int _lastPowerX = -1, _lastPowerY = -1;
        static float _lastPowerAt = -999f;

        internal static void NotePowerCast(string id, string name, int x, int y)
        {
            _lastPowerId = id ?? "";
            _lastPowerName = string.IsNullOrEmpty(name) ? id : name;
            _lastPowerX = x; _lastPowerY = y;
            _lastPowerAt = Time.realtimeSinceStartup;
        }

        static void DiffDisasters()
        {
            for (int i = 0; i < DisasterKeys.Length; i++)
            {
                string key = DisasterKeys[i][0];
                int now = GameBridge.StatAuto(key);
                int was;
                if (!_deathBase.TryGetValue(key, out was)) { _deathBase[key] = now; continue; }
                int d = now - was;
                _deathBase[key] = now;
                if (d < CfgInt("power_death_threshold")) continue;   // 零星死亡不入史（阈值可设）
                string line = DisasterKeys[i][1] + " " + d.ToString("N0") + " 人。";
                // 十秒内刚施放过神力 → 把这次死因归到它身上（事实关联，不猜凶手）
                bool fresh = Time.realtimeSinceStartup - _lastPowerAt < 10f &&
                             !string.IsNullOrEmpty(_lastPowerName);
                if (fresh)
                {
                    line = line.Substring(0, line.Length - 1) + "（神力「" + _lastPowerName + "」）。";
                    EmitEx("disaster", key, line, true, GameBridge.Year, GameBridge.Month,
                           "poll", "disaster", "P:" + _lastPowerId, _lastPowerName, "",
                           _lastPowerX, _lastPowerY);
                }
                else Emit("disaster", key, line, true);
            }
        }

        // ---------- 掉落物（炸弹/陨石/水雷这类「投下去的东西」） ----------

        static Dictionary<string, int> _drops = new Dictionary<string, int>();
        // 已见过的掉落物：每条世界线每种只记一次「天降」。
        // 没有它，思想之滴等法则反复产出的 lifeseed 会被当成一次次「首次出现」刷屏。
        static HashSet<string> _dropSeen = new HashSet<string>();
        static Dictionary<string, string> _dropName = new Dictionary<string, string>();
        static Dictionary<string, object> _dropObjs = new Dictionary<string, object>();
        static Dictionary<string, string> _powerNames;

        /// <summary>掉落物自己的本地化名常常取不到，退回同 id 神力的中文名（反物质炸弹 → 反物质炸弹）。</summary>
        static string DropDisplayName(string id, object asset)
        {
            string n = asset == null ? "" : GameBridge.AssetName(asset);
            if (!string.IsNullOrEmpty(n) && n != id) return n;
            if (_powerNames == null)
            {
                _powerNames = new Dictionary<string, string>();
                List<object> ps = PowerHook.AllPowers();
                for (int i = 0; i < ps.Count; i++)
                {
                    string pid = GameBridge.AssetId(ps[i]);
                    if (!string.IsNullOrEmpty(pid)) _powerNames[pid] = PowerHook.PowerName(ps[i]);
                }
            }
            string pn;
            if (_powerNames.TryGetValue(id, out pn) && !string.IsNullOrEmpty(pn)) return pn;
            // 掉落物自己的键：drop_x / drops_x / item_x（实测有的取不到，所以还有下面的对照表）
            string[] keys = { "drop_" + id, "drops_" + id, "item_" + id };
            for (int i = 0; i < keys.Length; i++)
            {
                string loc = GameBridge.LocText(keys[i]);
                if (!string.IsNullOrEmpty(loc) && loc != keys[i] && !loc.Contains("MISSING")) return loc;
            }
            if (_dropCn.TryGetValue(id, out pn)) return pn;
            return id;
        }

        // 掉落物 id → 中文。游戏不给这些键做本地化（实测 getLocaleID/LocText 都返回原文），
        // 只能人工对照；只在历史里出现过、且能确认含义的才收，拿不准的不编。
        static readonly Dictionary<string, string> _dropCn = new Dictionary<string, string>
        {
            { "life_seed", "生命种子" }, { "cure", "治愈之光" }, { "crab_bomb_shrapnel", "蟹斯拉碎片" },
            { "snow", "雪" }, { "fire", "火焰" }, { "acid", "酸液" }, { "water", "水" },
            { "lava", "熔岩" }, { "ice", "冰" }, { "lightning", "闪电" },
            { "spell_silence", "沉默咒" }, { "magic_rain", "魔法雨" },
            { "blood_rain", "血雨" }, { "antimatter_bomb", "反物质炸弹" },
            { "seed", "种子" }, { "grass_seed", "草籽" },
        };

        /// <summary>把历史正文里裸露的 id 换成中文（只用于显示，不改写已落盘的历史）。</summary>
        internal static string CnizeIds(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('「') < 0) return s;
            try
            {
                StringBuilder sb = new StringBuilder(s.Length + 16);
                int i = 0;
                while (i < s.Length)
                {
                    int a = s.IndexOf('「', i);
                    if (a < 0) { sb.Append(s, i, s.Length - i); break; }
                    sb.Append(s, i, a - i);
                    int b = s.IndexOf('」', a + 1);
                    if (b < 0) { sb.Append(s, a, s.Length - a); break; }
                    string id = s.Substring(a + 1, b - a - 1);
                    string cn;
                    if (LooksLikeId(id) && _dropCn.TryGetValue(id, out cn))
                    {
                        sb.Append('「').Append(cn).Append('」');
                        i = b + 1;
                        continue;
                    }
                    sb.Append('「').Append(id).Append('」');
                    i = b + 1;
                }
                return sb.ToString();
            }
            catch { return s; }
        }

        /// <summary>像 asset id：小写字母开头，只含小写字母/数字/下划线，长度 ≥3。</summary>
        static bool LooksLikeId(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length < 3) return false;
            if (s[0] < 'a' || s[0] > 'z') return false;
            for (int i = 1; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_') continue;
                return false;
            }
            return true;
        }

        static bool IsAscii(string s)
        {
            foreach (char c in s) if (c > 127) return false;
            return true;
        }

        static void DiffDrops()
        {
            IList list = GameBridge.GetDropList();
            if (list == null) return;

            Dictionary<string, int> now = new Dictionary<string, int>();
            int guard = 0;
            for (int i = 0; i < list.Count && guard < 600; i++, guard++)
            {
                object d = list[i];
                if (d == null) continue;
                // Drop 的资产字段是私有的 _asset（不是 asset）；只读 asset 会退化成
                // 所有掉落物都叫 p_drop(Clone)，于是「首次出现」永远不落条。
                object asset = GameBridge.Get(d, "_asset");
                if (asset == null) asset = GameBridge.Get(d, "asset");
                string id = GameBridge.AssetId(asset != null ? asset : d);
                if (string.IsNullOrEmpty(id)) continue;
                // 闪电/特效这类瞬时效损掉落物解析不出真名，只剩 p_drop(Clone)，别入史
                if (id.IndexOf("Clone", StringComparison.Ordinal) >= 0) continue;
                // 神力自己也产出「掉落物」（油漆/草籽/反物质炸弹…）：神力通道已经记过一条，
                // 这里再记「天降「油漆」」就是同一件事写两遍，还会在按住画笔时不断新建 → 卡。
                if (PowerHook.IsPowerId(id)) continue;
                int c;
                now.TryGetValue(id, out c);
                now[id] = c + 1;
                if (!_dropName.ContainsKey(id))
                    _dropName[id] = DropDisplayName(id, asset);
                _dropObjs[id] = d;
            }

            if (_drops.Count == 0)
            {
                _drops = now;
                foreach (string k in now.Keys) _dropSeen.Add(k);
                return;
            }

            foreach (KeyValuePair<string, int> kv in now)
            {
                if (_dropSeen.Contains(kv.Key)) continue;
                _dropSeen.Add(kv.Key);
                string n;
                if (!_dropName.TryGetValue(kv.Key, out n)) n = kv.Key;
                object dropObj;
                if (!_dropObjs.TryGetValue(kv.Key, out dropObj)) dropObj = null;
                EmitObj("drop", "drop_first", "天降「" + n + "」。", true,
                        "", n, dropObj, "drop_first");
            }

            _drops = now;
        }

        // ---------- 轮询 ----------

        internal static void Poll(float dt)
        {
            SelfTest.Tick(dt);

            if (_jsonl == null)
            {
                _retryTimer += dt;
                if (_retryTimer > 1.5f) { _retryTimer = 0f; Init(); }
                return;
            }

            _flushTimer += dt;
            if (_flushTimer >= 1f) { _flushTimer = 0f; if (_dirty) Flush(); }

            try
            {
                GameBridge.Refresh();

                // 换世界：世界名变了，另起目录与记录线。
                if (!string.IsNullOrEmpty(_curWorld) && GameBridge.WorldName != _curWorld)
                {
                    Debug.Log("[Chroniclaw] Restart 换世界 · " + _curWorld + " → " + GameBridge.WorldName);
                    _forceNewLine = true;
                    Restart();
                    return;
                }

                // 同名但 dna 变了：**不能一律另起线**。
                // life_dna 在载入期会抖动，以前这里只要变了就 Restart+另起线，
                // 结果同一个世界重启两三次就被切成 line_01/02/03，史书看着像丢了一半。
                // 现在只有「年份明显回退」（= 同名开了个新世界）才另起线；否则静默更新 dna 继续写。
                if (!string.IsNullOrEmpty(_curDna) && GameBridge.LifeDna != _curDna)
                {
                    bool rewound = _maxYear > 0 && GameBridge.Year >= 0 && _maxYear - GameBridge.Year >= 1;
                    if (rewound)
                    {
                        Debug.Log("[Chroniclaw] Restart 同名新世界（年份回退 " + _maxYear + "→" + GameBridge.Year + "）· 另起线");
                        _forceNewLine = true;
                        Restart();
                        return;
                    }
                    Debug.Log("[Chroniclaw] dna 变更但年份连续（" + GameBridge.Year + "）· 续写同线 · dna=" + GameBridge.LifeDna);
                    _curDna = GameBridge.LifeDna;
                }

                // 读档回退自证：第一条 Poll 把三个关键值写进日志，分支没触发时看这三者就知道为什么
                if (!_rewindLogged)
                {
                    _rewindLogged = true;
                    Debug.Log("[Chroniclaw] 首次差分 · max=" + _maxYear + " · year=" + GameBridge.Year +
                              " · era=" + GameBridge.EraId());
                }

                _lastMonth = GameBridge.Month;

                // 纪元更替：换卷，并在新卷开头记一句
                string era = GameBridge.EraId();
                if (!string.IsNullOrEmpty(era))
                {
                    if (!string.IsNullOrEmpty(_lastEra) && era != _lastEra)
                    {
                        NoteEra(GameBridge.Year, era);
                        Emit("era", "era_changed", "纪元更替，自此入" + GameBridge.EraName() + "。", true);
                    }
                    _lastEra = era;
                }

                // 读档回退：年份倒退（≥1 年）视为另一条世界线，另起一卷。
                // 之前要求「倒退 > 2 年」是为了躲 dna 抖动，但同名新地图通常只从第 2 年回到第 1 年，
                // 结果新世界的历史被追加到旧线上（作者反馈「之前的历史正在覆盖」）。
                if (GameBridge.Year > _maxYear) _maxYear = GameBridge.Year;
                else if (GameBridge.Year >= 0 && _maxYear - GameBridge.Year >= 1)
                {
                    Branch("读档回退");
                    return;
                }

                if (GameBridge.Year != _lastYear)
                {
                    _lastYear = GameBridge.Year;
                    YearEntry();
                }

                // 炸弹/陨石这类掉落物可能只存在一瞬间，0.6 秒扫一次能抓到；
                // 早先是 0.25 秒，可油漆/草籽一刷就是成百上千个贴花，每 0.25 秒对每个掉落物做一次反射取值
                // 直接把帧率吃掉（作者：「油漆极其卡」）。0.6 秒 + 上限 600 个足够。
                _dropTimer += dt;
                if (_dropTimer >= 0.6f) { _dropTimer = 0f; DiffDrops(); }

                _diffTimer += dt;
                if (_diffTimer >= 1.5f)
                {
                    _diffTimer = 0f;
                    if (PowerHook.Hooked == 0) PowerHook.Retry();
                    Diff(_king, "kingdoms", true);
                    Diff(_city, "cities", false);
                    DiffLaws(false);

                    DiffFavorites();
                    DiffWars();
                    DiffGroups();
                    CountGroupMembers();
                    int every = Math.Max(1, CfgInt("unit_scan_interval") / 2);
                    _unitTick++;
                    if (_unitTick % every == 0) { DiffUnits(); DiffEdits(); SampleActors(); }
                    DiffDisasters();
                    Registry.Tick();          // 活档案节流落盘（20 秒或状态变更）
                }
            }
            catch (Exception e)
            {
                LastMessage = "采集异常：" + e.Message;
                Debug.LogError("[Chroniclaw] Poll: " + e);
            }
        }

        static void Snapshot(Dictionary<long, string> map, string field)
        {
            map.Clear();
            IList list = GameBridge.GetList(field, field == "kingdoms" ? "Kingdom" : "City");
            if (list == null) { _listError = field + " 取不到"; return; }
            for (int i = 0; i < list.Count; i++)
            {
                object o = list[i];
                if (o == null) continue;
                map[IdOf(o, i)] = SigOf(o);
            }
        }

        static long IdOf(object o, int fallback)
        {
            object v = GameBridge.Get(o, "id");
            if (v == null)
            {
                object d = GameBridge.Call(o, "getMetaData");
                if (d != null) v = GameBridge.Get(d, "id");
            }
            if (v == null) return fallback + 1;
            try { return Convert.ToInt64(v); } catch { return fallback + 1; }
        }

        static string NameOf(object o)
        {
            string s = GameBridge.Str(o, "name", "");
            if (!string.IsNullOrEmpty(s)) return s;

            object v = GameBridge.Call(o, "get_name");
            if (v != null)
            {
                s = v.ToString();
                if (!string.IsNullOrEmpty(s) && s != "(null)") return s;
            }

            // 名字实际挂在 getMetaData() 返回的数据对象上（BaseSystemData.name）
            object data = GameBridge.Call(o, "getMetaData");
            if (data != null)
            {
                s = GameBridge.Str(data, "name", "");
                if (!string.IsNullOrEmpty(s)) return s;
                s = GameBridge.Str(data, "custom_name", "");
                if (!string.IsNullOrEmpty(s)) return s;
            }

            object d2 = GameBridge.Get(o, "data");
            if (d2 == null) d2 = GameBridge.Get(o, "_data");
            if (d2 != null)
            {
                s = GameBridge.Str(d2, "name", "");
                if (!string.IsNullOrEmpty(s)) return s;
            }
            return "(无名)";
        }

        /// <summary>王国的签名含国王名，用于检出继位。</summary>
        static string SigOf(object o)
        {
            string name = NameOf(o);
            object king = GameBridge.Get(o, "king");
            if (king == null) return name;
            return name + "|" + NameOf(king);
        }

        static void Diff(Dictionary<long, string> map, string field, bool isKingdom)
        {
            IList list = GameBridge.GetList(field, field == "kingdoms" ? "Kingdom" : "City");
            if (list == null) return;

            Dictionary<long, string> now = new Dictionary<long, string>();
            Dictionary<long, object> objs = new Dictionary<long, object>();
            for (int i = 0; i < list.Count; i++)
            {
                object o = list[i];
                if (o == null) continue;
                // 王国通道只认「真王国」：游戏把无主城市挂在隐藏的中立国下，那些一冒头就被记成
                // 「XX 立国」，是长期存在的假事件来源（见 GameBridge.IsRealm 注释）。
                if (isKingdom && !GameBridge.IsRealm(o)) continue;
                long id = IdOf(o, i);
                now[id] = SigOf(o);
                objs[id] = o;
            }

            foreach (KeyValuePair<long, string> kv in now)
            {
                string old;
                if (!map.TryGetValue(kv.Key, out old))
                {
                    string line;
                    if (isKingdom)
                    {
                        line = Split(kv.Value, 0) + " 立国。";
                        _kingSince[kv.Key] = GameBridge.Year;
                        _kingdomFounded[kv.Key] = GameBridge.Year;
                    }
                    else
                    {
                        string owner = "";
                        object co;
                        if (objs.TryGetValue(kv.Key, out co) && co != null)
                        {
                            object kd = GameBridge.Get(co, "kingdom");
                            if (kd != null) owner = NameOf(kd);
                        }
                        line = Split(kv.Value, 0) + " 建城" +
                               (string.IsNullOrEmpty(owner) ? "。" : "，属 " + owner + "。");
                        _cityFounded[kv.Key] = GameBridge.Year;   // 神鉴城市行显示「立于第 N 年」
                    }
                    object focus;
                    if (!objs.TryGetValue(kv.Key, out focus)) focus = null;
                    EmitObj(isKingdom ? "kingdom" : "city",
                         isKingdom ? "kingdom_new" : "city_new", line, true,
                         (isKingdom ? "K:" : "C:") + kv.Key, Split(kv.Value, 0),
                         isKingdom ? KingdomFocus(focus) : focus,
                         isKingdom ? "kingdom_new" : "city_new");
                }
                else if (old != kv.Value)
                {
                    string on = Split(old, 0), nn = Split(kv.Value, 0);
                    string rmode = CfgText("rename_mode");
                    if (on != nn && rmode != "关" && (isKingdom || rmode == "全部"))
                    {
                        object rf;
                        if (!objs.TryGetValue(kv.Key, out rf)) rf = null;
                        if (CfgBool("rename_delay"))
                        {
                            // 延迟一年落条，防手滑；旧条目仍不回改
                            string rk = (isKingdom ? "K:" : "C:") + kv.Key;
                            _pendingRenames[rk] = new PendingRename
                            {
                                body = on + " 改称 " + nn + "。", eid = rk, names = nn, focus = rf
                            };
                        }
                        else
                            EmitObj("rename", "renamed", on + " 改称 " + nn + "。", true,
                                    (isKingdom ? "K:" : "C:") + kv.Key, nn, rf, "renamed");
                    }
                    if (isKingdom)
                    {
                        string ok = Split(old, 1), nk = Split(kv.Value, 1);
                        if (ok != nk && !string.IsNullOrEmpty(nk))
                        {
                            string body;
                            int since;
                            if (_kingSince.TryGetValue(kv.Key, out since) && GameBridge.Year >= since)
                            {
                                string span = "在位 " + (GameBridge.Year - since).ToString("N0") + " 年";
                                // 旧王的名字快照有时取不到（退位/死亡那轮对象已换），别写成「X王  在位 26 年」
                                body = string.IsNullOrEmpty(ok)
                                     ? nn + "王 易主，前任" + span + "，" + nk + " 继位。"
                                     : nn + "王 " + ok + " " + span + "，" + nk + " 继位。";
                            }
                            else
                                body = nn + "王 " + nk + " 即位。";
                            _kingSince[kv.Key] = GameBridge.Year;
                            object ko = null;
                            if (objs.TryGetValue(kv.Key, out ko)) ko = GameBridge.Get(ko, "king");
                            string kingEid = "K:" + kv.Key + (ko == null ? "" : "|U:" + ObjId(ko));
                            EmitObj("crown", "king_new", body, true, kingEid, nn + "|" + nk,
                                    KingdomFocus(objs.ContainsKey(kv.Key) ? objs[kv.Key] : null), "king_new");
                        }
                    }
                }
            }
            foreach (KeyValuePair<long, string> kv in map)
            {
                if (!now.ContainsKey(kv.Key))
                {
                    // 被 IsRealm 过滤掉的中立/非文明“王国”仍在列表里，只是不配入史——
                    // 不能把它们当成亡国（否则升级后的第一轮会冒出一串假灭国）。
                    bool stillListed = false;
                    if (isKingdom)
                        for (int i = 0; i < list.Count; i++)
                        {
                            object o = list[i];
                            if (o != null && IdOf(o, i) == kv.Key) { stillListed = true; break; }
                        }
                    if (stillListed) continue;

                    string dead = Split(kv.Value, 0);
                    object gone = null;
                    for (int i = 0; i < list.Count; i++)
                    {
                        object o = list[i];
                        if (o != null && IdOf(o, i) == kv.Key) { gone = o; break; }
                    }
                    // 设计定稿 §5.3：亡国句要带「历 N 年」（此前只有一句「X 亡。」，太秃）
                    int founded;
                    bool hasFounded = _kingdomFounded.TryGetValue(kv.Key, out founded) && founded >= 0;
                    string deathBody = dead + (isKingdom ? " 亡。" : " 毁。");
                    if (isKingdom && hasFounded && GameBridge.Year >= founded)
                        deathBody = dead + " 亡。历 " + (GameBridge.Year - founded).ToString("N0") + " 年。";
                    EmitObj(isKingdom ? "kingdom" : "city",
                         isKingdom ? "kingdom_destroyed" : "city_destroyed",
                         deathBody, true,
                         (isKingdom ? "K:" : "C:") + kv.Key, dead,
                         isKingdom ? KingdomFocus(gone) : gone,
                         isKingdom ? "kingdom_destroyed" : "city_destroyed");
                    if (isKingdom && !string.IsNullOrEmpty(dead) )
                    {
                        string span = hasFounded
                            ? "，立于第 " + founded.ToString("N0") + " 年 · 亡于第 " + GameBridge.Year.ToString("N0") +
                              " 年，历 " + Math.Max(0, GameBridge.Year - founded).ToString("N0") + " 年"
                            : "，亡于第 " + GameBridge.Year.ToString("N0") + " 年";
                        if (!DeadNames.Contains(dead)) DeadNames.Add(dead + span);
                    }
                    // 活档案只标状态，属性留最后一帧——这一轮对象已不在列表里，现场读只能是空。
                    Registry.MarkGone((isKingdom ? "K:" : "C:") + kv.Key, GameBridge.Year, false);
                }
            }

            // 神鉴用的当前状态
            if (isKingdom)
            {
                KingdomRows.Clear();
                foreach (KeyValuePair<long, string> kv in now)
                {
                    KingdomRow row = new KingdomRow();
                    row.name = Split(kv.Value, 0);
                    row.king = Split(kv.Value, 1);
                    int f0;
                    row.founded = _kingdomFounded.TryGetValue(kv.Key, out f0) ? f0 : -1;
                    object o;
                    if (objs.TryGetValue(kv.Key, out o) && o != null)
                    {
                        IList cl = GameBridge.Get(o, "cities") as IList;
                        row.cities = cl == null ? 0 : cl.Count;
                        object pop = GameBridge.Get(o, "count");
                        if (pop is int) row.population = (int)pop;
                        else { IList ul = GameBridge.Get(o, "units") as IList; if (ul != null) row.population = ul.Count; }

                        // 活档案：国教/文化/语言/氏族在王国数据里是 **id**，不是对象，得转成名字；
                        // 已消散的群体也在档里，所以老国教仍能显示。
                        // 注意：这四组 id 挂在 `data`（KingdomData）上，包装对象上读不到——
                        // 以前用 `GameBridge.Int` 直读，所以神鉴里「国教/文化/语言/氏族」全是空的。
                        int clanId = GameBridge.DeepInt(o, "royal_clan_id", -1);
                        int relId = GameBridge.DeepInt(o, "id_religion", -1);
                        int culId = GameBridge.DeepInt(o, "id_culture", -1);
                        int langId = GameBridge.DeepInt(o, "id_language", -1);
                        int capId = GameBridge.DeepInt(o, "capitalID", -1);
                        string capName = CapitalNameOf(o, capId);
                        string motto = GameBridge.DeepStr(o, "motto", "");
                        int kings = GameBridge.DeepInt(o, "total_kings", -1);
                        int rx, ry;
                        PosOf(KingdomFocus(o, capId), out rx, out ry);
                        Registry.TouchKingdom(kv.Key, row.name, row.king, row.cities, row.population,
                            Registry.GroupName("clan", clanId),
                            Registry.GroupName("religion", relId),
                            Registry.GroupName("culture", culId),
                            Registry.GroupName("language", langId),
                            capName, motto, kings,
                            rx, ry);
                        // 收录门槛之三：曾任国教 / 王室氏族 / 官方文化 / 官方语言。
                        // 群体的 id 在国亡之后就读不到了，只能趁它还在位时把话记下。
                        Registry.MarkOfficial("clan", clanId.ToString(), row.name);
                        Registry.MarkOfficial("religion", relId.ToString(), row.name);
                        Registry.MarkOfficial("culture", culId.ToString(), row.name);
                        Registry.MarkOfficial("language", langId.ToString(), row.name);
                    }
                    KingdomRows.Add(row);
                }
            }
            else
            {
                CityRows.Clear();
                bool needDump = false;
                object sample = null;
                foreach (KeyValuePair<long, string> kv in now)
                {
                    string n = Split(kv.Value, 0);
                    CityRow cr = new CityRow();
                    cr.name = n;
                    // 建城年：city_new 事件那年记进 _cityFounded
                    int f;
                    cr.founded = _cityFounded.TryGetValue(kv.Key, out f) ? f : -1;
                    object o;
                    if (objs.TryGetValue(kv.Key, out o) && o != null)
                    {
                        // 王国名：city.kingdom → metadata.name
                        object kd = GameBridge.Get(o, "kingdom");
                        if (kd != null)
                        {
                            cr.kingdom = MetaObjName(kd);
                        }
                        // 人口：防御式试 count / population / units 列表
                        object pop = GameBridge.Get(o, "count");
                        if (pop is int) cr.population = (int)pop;
                        else
                        {
                            object pop2 = GameBridge.Get(o, "population");
                            if (pop2 is int) cr.population = (int)pop2;
                            else
                            {
                                IList ul = GameBridge.Get(o, "units") as IList;
                                if (ul != null) cr.population = ul.Count;
                            }
                        }
                        int cx, cy;
                        bool hasPos = PosOf(o, out cx, out cy);
                        Registry.TouchCity(kv.Key, n, cr.kingdom, cr.population,
                            Registry.GroupName("religion", GameBridge.DeepInt(o, "id_religion", -1)),
                            Registry.GroupName("culture", GameBridge.DeepInt(o, "id_culture", -1)),
                            Registry.GroupName("language", GameBridge.DeepInt(o, "id_language", -1)),
                            hasPos ? cx : -1, hasPos ? cy : -1);
                    }
                    CityRows.Add(cr);
                    if (!needDump && n == "(无名)")
                    {
                        needDump = true;
                        if (objs.TryGetValue(kv.Key, out o)) sample = o;
                    }
                }
                if (needDump) DumpNameCandidates(sample);
            }

            map.Clear();
            foreach (KeyValuePair<long, string> kv in now) map[kv.Key] = kv.Value;
            if (!isKingdom)
            {
                _cityObjs.Clear();
                foreach (KeyValuePair<long, object> kv in objs) _cityObjs[kv.Key] = kv.Value;
            }
        }

        static string Split(string sig, int idx)
        {
            string[] p = sig.Split('|');
            return idx < p.Length ? p[idx] : "";
        }

        // 只写一次：把对象的命名相关成员全倒进自检，用来定位取值路径
        static bool _nameDumped;

        static void DumpNameCandidates(object o)
        {
            if (_nameDumped || o == null) return;
            _nameDumped = true;
            try
            {
                Type t = o.GetType();
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("—— 命名诊断 " + t.Name + " ——");
                MethodInfo[] ms = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                for (int i = 0; i < ms.Length; i++)
                    if (ms[i].GetParameters().Length == 0 && ms[i].Name.ToLowerInvariant().Contains("name"))
                        sb.AppendLine("M " + ms[i].Name);
                FieldInfo[] fs = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                for (int i = 0; i < fs.Length; i++)
                    if (fs[i].Name.ToLowerInvariant().Contains("name"))
                        sb.AppendLine("F " + fs[i].Name + " : " + fs[i].FieldType.Name);
                sb.AppendLine("get_name 结果: [" + GameBridge.Str(o, "name", "<null>") + "]");
                try
                {
                    object gn = GameBridge.Call(o, "get_name");
                    sb.AppendLine("Call get_name: [" + (gn == null ? "null" : gn.ToString()) + "]");
                }
                catch (Exception ex) { sb.AppendLine("Call get_name 抛: " + ex.GetType().Name + " " + ex.Message); }

                object meta = GameBridge.Call(o, "getMetaData");
                sb.AppendLine("getMetaData: " + (meta == null ? "null" : meta.GetType().Name));
                if (meta != null)
                {
                    sb.AppendLine("  data.name = [" + GameBridge.Str(meta, "name", "<null>") + "]");
                    sb.AppendLine("  data.custom_name = [" + GameBridge.Str(meta, "custom_name", "<null>") + "]");
                    sb.AppendLine("  data.id = [" + GameBridge.Str(meta, "id", "<null>") + "]");
                }
                File.AppendAllText(Path.Combine(RootDir, "_selfcheck.txt"), sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        // ---------- 年度统计 ----------

        static void YearEntry()
        {
            MaybeSnapshot(GameBridge.Year);
            if (GameBridge.Year / 1000 != _millennium) RebuildMillenniumIndex();
            // 去年挂起的改名到今年才落条（定稿 §7 延迟确认）
            if (_pendingRenames.Count > 0)
            {
                foreach (KeyValuePair<string, PendingRename> kv in _pendingRenames)
                    EmitObj("rename", "renamed", kv.Value.body, true,
                            kv.Value.eid, kv.Value.names, kv.Value.focus, "renamed");
                _pendingRenames.Clear();
            }
            List<string> parts = new List<string>();
            AddDelta(parts, "kingdomsCreated", "立国");
            AddDelta(parts, "kingdomsDestroyed", "灭国");
            AddDelta(parts, "citiesCreated", "建城");
            AddDelta(parts, "citiesDestroyed", "毁城");
            AddDelta(parts, "warsStarted", "战起");
            AddDelta(parts, "peacesMade", "和议");
            AddDelta(parts, "religionsCreated", "立教");
            AddDelta(parts, "culturesCreated", "新文化");
            AddDelta(parts, "languagesCreated", "新语");
            AddDelta(parts, "deaths", "亡", 20);

            if (parts.Count == 0) { _yearDetails.Clear(); return; }

            StringBuilder sb = new StringBuilder();
            sb.Append("此年：").Append(string.Join("，", parts.ToArray())).Append("。");
            Emit("stats", "year_summary", sb.ToString(), false);
            _yearDetails.Clear();   // 名单只属于刚被总结的那一年
        }

        // 当年各统计项的主语名单：id → 统计标签；有名单就输出「建城 2：Gos、Xyz」
        static readonly Dictionary<string, string> YearDetailLabels = new Dictionary<string, string>
        {
            { "kingdom_new", "立国" }, { "kingdom_destroyed", "灭国" },
            { "city_new", "建城" }, { "city_destroyed", "毁城" },
            { "war_start", "战起" }, { "war_end", "和议" },
            { "religion_new", "立教" }, { "culture_new", "新文化" }, { "language_new", "新语" },
        };
        static readonly Dictionary<string, List<string>> _yearDetails = new Dictionary<string, List<string>>();

        static void CollectYearDetail(string id, string body)
        {
            string label;
            if (!YearDetailLabels.TryGetValue(id, out label)) return;
            // 主语提取：战争句是「A 与 B 开战。」→ 去尾取整对；其余取第一个空格前的名字
            string s = body;
            int dot = s.IndexOf('。');
            if (dot >= 0) s = s.Substring(0, dot);
            string name;
            // 群体句是「文化「Odod Fon」现于世间。」——直接取「」里的名字，
            // 按空格切会切出「文化「Odod」这种半截（年度总结的乱码就是它）。
            int lq = s.IndexOf('「'), rq = s.IndexOf('」');
            if (lq >= 0 && rq > lq) name = s.Substring(lq + 1, rq - lq - 1);
            else if (id == "war_start" && s.EndsWith("开战")) name = s.Substring(0, s.Length - 2).Trim();
            else if (id == "war_end" && (s.EndsWith("罢兵言和") || s.EndsWith("战火止息")))
                name = s.EndsWith("战火止息") ? "" : s.Substring(0, s.Length - 4).Trim();
            else
            {
                int sp = s.IndexOf(' ');
                name = sp > 0 ? s.Substring(0, sp) : s;
            }
            if (string.IsNullOrEmpty(name)) return;
            List<string> list;
            if (!_yearDetails.TryGetValue(label, out list)) { list = new List<string>(); _yearDetails[label] = list; }
            if (list.Count < 20 && !list.Contains(name)) list.Add(name);
        }

        static void AddDelta(List<string> parts, string key, string label, int min = 0)
        {
            int now = GameBridge.StatInt(key);
            int was;
            _base.TryGetValue(key, out was);
            int d = now - was;
            _base[key] = now;
            if (d > 0 && d >= min)
            {
                List<string> names;
                if (_yearDetails.TryGetValue(label, out names) && names.Count > 0)
                    parts.Add(label + " " + d.ToString("N0") + "：" + string.Join("、", names.ToArray()));
                else
                    parts.Add(label + " " + d.ToString("N0"));
            }
        }

        // ---------- 名人登记簿 / 列传 ----------
        // 榜单是 UI 缓存不能抄；这里从我们自己的事件里自算：
        // 凡「继位 / 神垂青 / 神降身 / 赐名 / 神之编辑」的主语都登记，
        // 但入册要过门槛（§10.4）；无数据者只留不汰。

        /// <summary>eid 字段（"K:12|U:56"）里是否含某一段。</summary>
        internal static bool EidHas(string eidField, string want)
        {
            if (string.IsNullOrEmpty(eidField) || string.IsNullOrEmpty(want)) return false;
            string[] p = eidField.Split('|');
            for (int i = 0; i < p.Length; i++) if (p[i] == want) return true;
            return false;
        }

        /// <summary>某实体（"K:12" / "C:5" / "R:3"）的编年：志的第二段。</summary>
        // 志页每帧都要这一条实体的编年与世系。原先每帧全表扫 3000 条 ×2，开着志页就白烧 CPU。
        // 缓存以「条目数 + 首条引用」为键：历史只追加，这两个不变就是同一份。
        static readonly Dictionary<string, List<Entry>> _ofCache = new Dictionary<string, List<Entry>>();
        static readonly Dictionary<string, List<string>> _kingCache = new Dictionary<string, List<string>>();
        static int _ofCount = -1;
        static object _ofFirst;

        static void TouchOfCache()
        {
            object first = Entries.Count > 0 ? Entries[0] : null;
            if (_ofCount == Entries.Count && ReferenceEquals(first, _ofFirst)) return;
            _ofCount = Entries.Count; _ofFirst = first;
            _ofCache.Clear(); _kingCache.Clear();
        }

        internal static List<Entry> EntriesOf(string id)
        {
            if (string.IsNullOrEmpty(id)) return new List<Entry>();
            TouchOfCache();
            List<Entry> hit;
            if (_ofCache.TryGetValue(id, out hit)) return hit;
            List<Entry> r = new List<Entry>();
            for (int i = 0; i < Entries.Count; i++)
                if (EidHas(Entries[i].eid, id)) r.Add(Entries[i]);
            _ofCache[id] = r;
            return r;
        }

        /// <summary>王位世系：从这个国的历次 king_new 还原「王名 即位–止年」。
        /// 末任到亡国年为止；国还在则到现在。</summary>
        internal static List<string> KingLine(string kid)
        {
            string want = "K:" + kid;
            TouchOfCache();
            // 末任的结束年跟「现在」和「是否亡国」有关，缓存键要带上，否则年份走了一年世系还停旧的
            Registry.Row kr0 = Registry.Find(want);
            string ck = want + "|" + GameBridge.Year + "|" + (kr0 == null ? -1 : kr0.state)
                      + "|" + (kr0 == null ? -1 : kr0.death);
            List<string> hit;
            if (_kingCache.TryGetValue(ck, out hit)) return hit;
            List<Entry> seq = new List<Entry>();
            for (int i = 0; i < Entries.Count; i++)
                if (Entries[i].id == "king_new" && EidHas(Entries[i].eid, want)) seq.Add(Entries[i]);
            List<string> outl = new List<string>();
            Registry.Row kr = Registry.Find(want);
            bool gone = kr != null && kr.state == Registry.StateGone;
            for (int i = 0; i < seq.Count; i++)
            {
                string n = BioName(seq[i]);
                if (string.IsNullOrEmpty(n)) continue;
                int start = seq[i].year;
                int end = i < seq.Count - 1 ? seq[i + 1].year
                        : (gone && kr.death >= 0 ? kr.death
                        : (GameBridge.Year >= 0 ? GameBridge.Year : start));
                outl.Add(n + "　" + start.ToString("N0") + "–" + end.ToString("N0"));
            }
            if (_kingCache.Count > 64) _kingCache.Clear();   // 年份每变一次就一个新键，防涨
            _kingCache[ck] = outl;
            return outl;
        }

        static string BioReason(string id, string body)
        {
            if (id == "king_new") return "继位";
            if (id == "favorite_marked") return "神垂青";
            if (id == "possess_start") return "神降身";
            if (id == "name_given") return "神赐名";
            if (id == "stigma_marked") return "神之圣痕";
            if (id.IndexOf("trait_", StringComparison.Ordinal) == 0 ||
                id.IndexOf("equip_", StringComparison.Ordinal) == 0 ||
                id.IndexOf("mind_", StringComparison.Ordinal) == 0 ||
                id.IndexOf("_join", StringComparison.Ordinal) >= 0 ||
                id.IndexOf("_change", StringComparison.Ordinal) >= 0 ||
                id.IndexOf("_leave", StringComparison.Ordinal) >= 0) return "神之编辑";
            return "见于史";
        }

        /// <summary>从正文取主语：新条目有 name 快照优先；旧条目按成句习惯切。</summary>
        static string BioName(Entry e)
        {
            if (!string.IsNullOrEmpty(e.ename))
            {
                string[] ns = e.ename.Split('|');
                if (ns.Length > 0 && !string.IsNullOrEmpty(ns[ns.Length - 1])) return ns[ns.Length - 1];
            }
            string s = e.body;
            int dot = s.IndexOf('。');
            if (dot >= 0) s = s.Substring(0, dot);
            if (e.id == "king_new")
            {
                int w = s.IndexOf('王');
                int sp = w >= 0 ? s.IndexOf(' ', w) : -1;
                if (sp > 0)
                {
                    string rest = s.Substring(sp + 1);
                    int e2 = rest.IndexOf(' ');
                    return e2 > 0 ? rest.Substring(0, e2) : rest;
                }
                return "";
            }
            if (s.StartsWith("神垂青 ", StringComparison.Ordinal)) return Between(s, 3, "，");
            if (s.StartsWith("神降身于 ", StringComparison.Ordinal)) return Between(s, 4, "，");
            if (s.StartsWith("神赐名 ", StringComparison.Ordinal)) return Between(s, s.IndexOf('「') + 1, "」");
            if (s.StartsWith("神赋 ", StringComparison.Ordinal)) return Between(s, 2, "「");
            if (s.StartsWith("神之圣痕落于 ", StringComparison.Ordinal)) return Between(s, 6, "，");
            if (s.StartsWith("神赐 ", StringComparison.Ordinal)) return Between(s, 2, " 以");
            return "";
        }

        static string Between(string s, int from, string end)
        {
            if (from < 0 || from > s.Length) return "";
            int p = s.IndexOf(end, from, StringComparison.Ordinal);
            return p > from ? s.Substring(from, p - from).Trim() : "";
        }

        /// <summary>
        /// 重建名人册（设计定稿 §10.4「人物三档」）。
        /// 旧实现只按事件 id 白名单入册，设置里的在位/击杀/等级三个门槛一个都没读，
        /// 于是每次继位都立一个新传（实测 68 条事件 → 24 个名人，其中 23 个是继位）。
        /// 现在：王按下限筛、亡国末王必立传、神迹无条件、神之编辑的无名者转「受造者」简表。
        /// </summary>
        internal static void BuildBios()
        {
            Bios.Clear();
            Artifacts.Clear();
            Dictionary<string, BioRow> byKey = new Dictionary<string, BioRow>();
            List<Entry> es = Entries;

            // ---- 第一遍：把每个国的历代王排成序列，算在位年数与末代王 ----
            Dictionary<string, List<Entry>> kingSeq = new Dictionary<string, List<Entry>>();
            for (int i = 0; i < es.Count; i++)
            {
                if (es[i].id != "king_new") continue;
                string kid = EidPart(es[i].eid, "K:");
                if (string.IsNullOrEmpty(kid)) continue;
                List<Entry> seq;
                if (!kingSeq.TryGetValue(kid, out seq)) { seq = new List<Entry>(); kingSeq[kid] = seq; }
                seq.Add(es[i]);
            }
            Dictionary<string, bool> lastKingOf = new Dictionary<string, bool>();   // "U:id" → 是否末王
            Dictionary<string, int> reignOf = new Dictionary<string, int>();       // "U:id" → 在位年数
            foreach (KeyValuePair<string, List<Entry>> kv in kingSeq)
            {
                List<Entry> seq = kv.Value;
                bool realmGone = false;
                Registry.Row kr = Registry.Find("K:" + kv.Key);
                if (kr != null) realmGone = kr.state == Registry.StateGone;
                for (int i = 0; i < seq.Count; i++)
                {
                    string uid = EidPart(seq[i].eid, "U:");
                    if (string.IsNullOrEmpty(uid)) continue;
                    int start = seq[i].year;
                    int end;
                    if (i < seq.Count - 1) end = seq[i + 1].year;                 // 下任即位年
                    else if (realmGone && kr != null && kr.death >= 0) end = kr.death;
                    else end = GameBridge.Year >= 0 ? GameBridge.Year : start;
                    if (end < start) end = start;
                    reignOf["U:" + uid] = end - start;
                    if (i == seq.Count - 1 && realmGone) lastKingOf["U:" + uid] = true;
                }
            }

            // ---- 第二遍：全部事件按 eid（无 eid 按名字）合并 ----
            int needTenure = CfgInt("notable_tenure");
            int needKills = CfgInt("notable_kills");
            int needLevel = CfgInt("notable_level");
            if (needTenure <= 0) needTenure = 20;

            for (int i = 0; i < es.Count; i++)
            {
                Entry e = es[i];
                bool isKing = e.id == "king_new";
                bool isMiracle = e.id == "favorite_marked" || e.id == "possess_start" ||
                                 e.id == "name_given" || e.id == "stigma_marked";
                bool isEdit = !isKing && !isMiracle && BioReason(e.id, e.body) == "神之编辑";
                if (!isKing && !isMiracle && !isEdit) continue;

                string n = BioName(e);
                if (string.IsNullOrEmpty(n)) continue;

                string uid = EidPart(e.eid, "U:");
                string key = uid.Length > 0 ? "U:" + uid : "N:" + n;

                // 神之编辑一律先进「受造者」简表；若此人也是王/神迹，后面会被并入列传
                if (isEdit && !isKing && !isMiracle)
                {
                    AddArtifact(n, e.body, e.year);
                    continue;
                }

                BioRow b;
                if (!byKey.TryGetValue(key, out b))
                {
                    b = new BioRow();
                    b.name = n;
                    b.title = isKing ? "王" : "生灵";
                    b.reason = BioReason(e.id, e.body);
                    b.first = e.year;
                    if (e.ename.IndexOf('|') >= 0) b.kingdom = Split(e.ename, 0);
                    // 击杀/等级只有采样过才有（老名人这两个值是空的，不能因此把他筛掉）
                    if (uid.Length > 0)
                    {
                        Registry.Row ar = Registry.Find("U:" + uid);
                        if (ar != null)
                        {
                            b.kills = ar.Num("kills", -1);
                            b.level = ar.Num("level", -1);
                        }
                    }
                    bool isLast;
                    if (uid.Length > 0 && lastKingOf.TryGetValue("U:" + uid, out isLast)) b.lastKing = isLast;
                    int reign;
                    if (uid.Length > 0 && reignOf.TryGetValue("U:" + uid, out reign)) b.reign = reign;
                    byKey[key] = b;
                }
                if (e.year >= 0)
                {
                    if (b.first < 0 || e.year < b.first) b.first = e.year;
                    if (e.year > b.last) b.last = e.year;
                }
                bool death = e.id == "favorite_death" || e.id == "possess_death" ||
                             e.id == "king_dead" || e.id == "king_killed";
                if (death && b.death < 0) b.death = e.year;
                if (isKing && b.title != "王") b.title = "王";
                if (isMiracle) b.miracle = true;
            }

            // ---- 第三遍：按门槛收人（神迹无条件；王按在位/击杀/等级，末王必立） ----
            foreach (KeyValuePair<string, BioRow> kv in byKey)
            {
                BioRow b = kv.Value;
                bool pass = b.miracle || b.lastKing;
                if (!pass)
                {
                    // 在位年数只对君主有意义；击杀/等级对任何上过史的人都适用
                    // （此前只有王参与筛选，非王的名人即便达标也进不来）。
                    if (b.title == "王" && b.tenure >= needTenure) pass = true;
                    else if (b.kills >= 0 && b.kills >= needKills) pass = true;
                    else if (b.level >= 0 && b.level >= needLevel) pass = true;
                }
                if (pass) Bios.Add(b);
            }
            Bios.Sort(delegate (BioRow a, BioRow b)
            {
                if (a.first != b.first) return b.first.CompareTo(a.first);
                return string.Compare(a.name, b.name, StringComparison.Ordinal);
            });
            if (Artifacts.Count > 2000) Artifacts.RemoveRange(0, Artifacts.Count - 2000);
        }

        static void AddArtifact(string name, string body, int year)
        {
            for (int i = 0; i < Artifacts.Count; i++)
                if (Artifacts[i].name == name && Math.Abs(Artifacts[i].year - year) <= 1) return;
            ArtifactRow a = new ArtifactRow();
            a.name = name;
            a.year = year;
            a.deed = body;
            int dot = a.deed.IndexOf('。');
            if (dot > 0) a.deed = a.deed.Substring(0, dot);
            int sp = a.deed.IndexOf(' ');
            if (sp > 0) a.deed = a.deed.Substring(sp + 1);
            Artifacts.Add(a);
        }

        /// <summary>从 eid（"K:12|U:56"）里取某前缀那一段的值。</summary>
        static string EidPart(string eid, string pre)
        {
            if (string.IsNullOrEmpty(eid)) return "";
            string[] p = eid.Split('|');
            for (int i = 0; i < p.Length; i++)
                if (p[i].StartsWith(pre, StringComparison.Ordinal)) return p[i].Substring(pre.Length);
            return "";
        }

        // ---------- 风味层采样（密度 + 分类上限 + 占比上限） ----------
        static int _flavorInChapter, _totalInChapter;
        static readonly Dictionary<string, int> _flavorByCat = new Dictionary<string, int>();
        static readonly HashSet<string> FlavorIds = new HashSet<string>
        {
            "species_first", "species_death", "name_given", "follow_start",
            "trait_add", "trait_remove", "equip_add", "equip_remove", "equip_change",
            "mind_on", "mind_off", "drop_first"
        };

        static bool IsFlavor(string cat, string id)
        {
            if (FlavorIds.Contains(id)) return true;
            return id.EndsWith("_join", StringComparison.Ordinal) ||
                   id.EndsWith("_change", StringComparison.Ordinal) ||
                   id.EndsWith("_leave", StringComparison.Ordinal);
        }

        static bool ShouldSampleFlavor(string cat, string id, string src)
        {
            if (src == "backfill" || src == "derive") return true;
            if (!IsFlavor(cat, id)) return true;   // 骨架与血肉层不采样
            string density = CfgText("flavor_density");
            if (density == "关") return false;
            if (id == "species_death" && !CfgBool("flavor_extinctions")) return false;
            if ((id == "trait_add" || id == "mind_on" || id == "name_given") && !CfgBool("flavor_feats")) return false;
            int ratio = Math.Max(1, CfgInt("flavor_ratio_cap"));
            if (_totalInChapter > 0 && _flavorInChapter * 100 / _totalInChapter >= ratio) return false;
            int per = density == "低" ? 5 : density == "中" ? 15 : 30;
            int used;
            _flavorByCat.TryGetValue(cat, out used);
            return used * 100 / Math.Max(1, _totalInChapter) < per;
        }

        // ---------- 写入 ----------

        static void Emit(string cat, string id, string body, bool withDate)
        {
            // 年份单一来源：直接用 MapStats 的当前值，_lastYear 只作兜底，避免正文与卷头对不上
            int y = GameBridge.Year;
            if (y < 0) y = _lastYear;
            if (y < 0) y = 0;
            EmitEx(cat, id, body, withDate, y, GameBridge.Month,
                   "poll", "", "", "", "", -1, -1);
        }

        /// <summary>
        /// 写一条事件。Emit 的通用版本：年份/月份/来源由调用方指定，供首次补录写历史年份。
        /// 结构化字段（eid/name/sp/src/tpl/rev/x/y）都写进 jsonl；旧条目读不到时留空，
        /// 不影响正文——兼容优先，绝不回改旧文件。
        /// </summary>
        static void EmitEx(string cat, string id, string body, bool withDate,
                           int y, int m, string src, string tpl,
                           string eid, string names, string spRaw, int px, int py)
        {
            // 记录类别开关：只挡实时采集；补录与缺卷说明永远照写（不丢的承诺优先）。
            if (src == "poll" || src == "hook" || string.IsNullOrEmpty(src))
            {
                string ck = CatKeyOf(cat);
                if (ck.Length > 0 && !CatEnabled(ck)) return;
                if (cat == "power" && CfgText("power_mode") == "关") return;
                if (!ShouldSampleFlavor(cat, id, src)) return;
            }
            string text = withDate ? MonthText(y, m) + body : body;
            Seq++;
            _totalInChapter++;
            if (IsFlavor(cat, id))
            {
                _flavorInChapter++;
                int used;
                _flavorByCat.TryGetValue(cat, out used);
                _flavorByCat[cat] = used + 1;
            }

            // 年度统计的名单只属于当年实时事件；补录的旧事不能混进今年的统计名单
            if (src == "poll" || src == "hook") CollectYearDetail(id, body);

            if (withDate) WriteMd(y, text);

            string line = "{\"seq\":" + Seq +
                          ",\"year\":" + y +
                          ",\"month\":" + m +
                          ",\"cat\":\"" + cat + "\"" +
                          ",\"id\":\"" + id + "\"" +
                          ",\"eid\":" + PairJson(eid) +
                          ",\"name\":" + PairJson(names) +
                          ",\"sp\":" + ArrayJson(null, spRaw) +
                          ",\"x\":" + px + ",\"y\":" + py +
                          ",\"src\":\"" + (string.IsNullOrEmpty(src) ? "poll" : src) + "\"" +
                          ",\"tpl\":\"" + Esc(tpl) + "\"" +
                          ",\"rev\":1" +
                          ",\"text\":\"" + Esc(text) + "\"}";
            lock (_flushLock)
            {
                if (_jsonl != null) _jsonl.WriteLine(line);
                WalWrite(line);
                _dirty = true;
            }

            Recorded++;
            Recent.Add(text);
            if (Recent.Count > 80) Recent.RemoveAt(0);

            Entry en = new Entry();
            en.year = y;
            en.month = m;
            en.hasDate = withDate;
            en.cat = cat;
            en.id = id;
            en.body = body;
            en.text = text;
            en.eid = eid;
            en.ename = names;
            en.sp = spRaw;
            en.src = src;
            en.tpl = tpl;
            en.x = px; en.y = py;
            en.seq = Seq;
            Entries.Add(en);
            if (Entries.Count > 3000) Entries.RemoveAt(0);
            LastMessage = "记录中 · 已录 " + Recorded + " 条";

            // 不再逐条落盘：成批写入时每条一次同步写盘会掉帧；0.5 秒节流 + 定时 Flush + 退出强写。
            float t = UnityEngine.Time.realtimeSinceStartup;
            if (t - _lastFlushAt >= 0.5f) { _lastFlushAt = t; Flush(); }
        }

        /// <summary>带实体身份/坐标的 Emit：坐标能取到就带上，取不到保持 -1（跳地图功能自然降级）。</summary>
        static void EmitObj(string cat, string id, string body, bool withDate,
                            string eid, string names, object focus, string tpl)
        {
            int px = -1, py = -1;
            PosOf(focus, out px, out py);

            // 人物档案只收「上过史的人」：否则每个有随机名的野怪都会进档，几千条噪音。
            // 事件里带 U: 段就登记，并当场采一次指标（人可能下一轮就死了）。
            if (!string.IsNullOrEmpty(eid))
            {
                string[] ps = eid.Split('|');
                for (int i = 0; i < ps.Length; i++)
                {
                    if (!ps[i].StartsWith("U:", StringComparison.Ordinal)) continue;
                    string uid = ps[i].Substring(2);
                    _knownUids.Add(uid);
                    if (focus == null) break;
                    long fid = ObjId(focus);
                    long want;
                    if (!long.TryParse(uid, out want) || fid != want) break;   // focus 不是本人（如继位事件指向王国）
                    object d = GameBridge.Get(focus, "data");
                    int kills = d == null ? -1 : GameBridge.Int(d, "kills", -1);
                    if (kills < 0) kills = GameBridge.Int(focus, "kills", -1);
                    Registry.TouchActor(uid, ActorMetaName(focus), "生灵", kills, -1, px, py);
                    break;
                }
            }

            EmitEx(cat, id, body, withDate, GameBridge.Year, GameBridge.Month,
                   "poll", tpl ?? "", eid ?? "", names ?? "", "", px, py);
        }

        static readonly HashSet<string> _knownUids = new HashSet<string>();

        /// <summary>单位事件的统一入口：id 用 Actor 的真 id，名字用已解析的显示名。</summary>
        static void EmitUnit(string cat, string id, string body, object u, string tpl)
        {
            string uid = u == null ? "" : "U:" + ActorKey(u);
            EmitObj(cat, id, body, true, uid, ActorMetaName(u), u, tpl);
        }

        /// <summary>王国没有自己的 x/y，借首都城市对象定位；取不到就返回原对象（坐标留空）。</summary>
        static object KingdomFocus(object kingdom)
        {
            return KingdomFocus(kingdom, -1);
        }

        /// <summary>同上，但调用方可能已经从 data 里读到了 capitalID（包装对象上没有）。</summary>
        static object KingdomFocus(object kingdom, long knownCapitalId)
        {
            if (kingdom == null) return null;
            object cap = GameBridge.Get(kingdom, "capital");
            if (cap == null) cap = GameBridge.Get(kingdom, "capitalID");
            if (cap == null) cap = GameBridge.Get(kingdom, "capital_city");
            if (cap == null) cap = GameBridge.Call(kingdom, "getCapital");
            if (cap == null && knownCapitalId >= 0)
            {
                object found;
                if (_cityObjs.TryGetValue(knownCapitalId, out found)) return found;
                return kingdom;
            }
            if (cap is int || cap is long)
            {
                object found;
                if (_cityObjs.TryGetValue(Convert.ToInt64(cap), out found)) return found;
                return kingdom;
            }
            if (cap != null)
            {
                int x, y;
                if (PosOf(cap, out x, out y)) return cap;
            }
            return kingdom;
        }

        /// <summary>首都城名：先读首都对象，再退回活档案里的城市条目。
        /// 王国的 `capital` 成员在包装对象上不一定有，`capitalID` 更稳（在 data 里）。</summary>
        static string CapitalNameOf(object kingdom, long capitalId)
        {
            try
            {
                object cap = GameBridge.Get(kingdom, "capital");
                if (cap != null && !(cap is int) && !(cap is long))
                {
                    string n = MetaObjName(cap);
                    if (GoodName(n)) return n;
                }
                if (capitalId >= 0)
                {
                    Registry.Row cr = Registry.Find("C:" + capitalId);
                    if (cr != null && !string.IsNullOrEmpty(cr.name)) return cr.name;
                    object co;
                    if (_cityObjs.TryGetValue(capitalId, out co) && co != null)
                    {
                        string n2 = MetaObjName(co);
                        if (GoodName(n2)) return n2;
                    }
                }
            }
            catch { }
            return "";
        }

        /// <summary>坐标尽力而为：字段 x/y → current_tile → zones 首区（×8 格子）。
        /// 任何一步取不到都不抛异常，返回 -1/-1；跳地图看到 -1 就知道这事件没有位置。</summary>
        static bool PosOf(object o, out int px, out int py)
        {
            px = -1; py = -1;
            if (o == null) return false;
            try
            {
                int x = GameBridge.Int(o, "x", -1);
                int y = GameBridge.Int(o, "y", -1);
                if (x >= 0 && y >= 0) { px = x; py = y; return true; }

                object tile = GameBridge.Get(o, "current_tile");
                if (tile == null) tile = GameBridge.Get(o, "tile");
                if (tile == null) tile = GameBridge.Get(o, "currentTile");
                if (tile != null)
                {
                    int tx = GameBridge.Int(tile, "x", -1);
                    int ty = GameBridge.Int(tile, "y", -1);
                    if (tx >= 0 && ty >= 0) { px = tx; py = ty; return true; }
                }

                object zones = GameBridge.Get(o, "zones");
                IList zl = zones as IList;
                if (zl != null && zl.Count > 0 && zl[0] != null)
                {
                    int zx = GameBridge.Int(zl[0], "x", -1);
                    int zy = GameBridge.Int(zl[0], "y", -1);
                    // ZoneData 存的是 8×8 分区坐标；乘回格子坐标才能跳地图
                    if (zx >= 0 && zy >= 0) { px = zx * 8; py = zy * 8; return true; }
                }
            }
            catch { }
            return false;
        }

        // "a|b" → {"a":"...","b":"..."}（没有就是 {}）
        static string PairJson(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "{}";
            string[] p = raw.Split('|');
            StringBuilder sb = new StringBuilder("{");
            bool first = true;
            string[] keys = { "a", "b", "c" };
            for (int i = 0; i < p.Length && i < keys.Length; i++)
            {
                if (string.IsNullOrEmpty(p[i])) continue;
                if (!first) sb.Append(',');
                sb.Append('"').Append(keys[i]).Append("\":\"").Append(Esc(p[i])).Append('"');
                first = false;
            }
            return sb.Append('}').ToString();
        }

        static string ArrayJson(string[] xs, string raw)
        {
            StringBuilder sb = new StringBuilder("[");
            if (xs != null)
            {
                for (int i = 0; i < xs.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append('"').Append(Esc(xs[i] ?? "")).Append('"');
                }
            }
            else if (!string.IsNullOrEmpty(raw))
            {
                string[] p = raw.Split('|');
                for (int i = 0; i < p.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append('"').Append(Esc(p[i])).Append('"');
                }
            }
            return sb.Append(']').ToString();
        }


        static float _lastFlushAt;

        static string MonthText(int year, int month)
        {
            string s = (year < 0 ? "(年未知)" : "第 " + year.ToString("N0") + " 年");
            string precision = CfgText("month_precision");
            int idx = -1;
            if (month >= 1 && month <= 12) idx = month - 1;   // 游戏里月份是 1–12
            else if (month == 0) idx = 0;

            if (idx >= 0 && precision != "关")
            {
                string name;
                if (precision == "四季")
                {
                    string[] seasons = { "首春", "新夏", "初秋", "早冬" };
                    name = seasons[idx / 3];
                }
                else
                {
                    string[] loc = GameBridge.MonthNames();
                    name = (loc != null && idx < loc.Length) ? loc[idx] : null;
                }
                s += "，" + (string.IsNullOrEmpty(name) ? "第 " + (idx + 1) + " 月" : name);
            }
            return s + "。";
        }

        static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ").Replace("\r", " ");
        }

        internal static void Flush()
        {
            try
            {
                lock (_flushLock)
                {
                    if (_jsonl != null) { _jsonl.Flush(); ((FileStream)_jsonl.BaseStream).Flush(CfgBool("fsync")); }
                    if (_wal != null) { _wal.Flush(); ((FileStream)_wal.BaseStream).Flush(CfgBool("fsync")); }
                    if (_chap != null) _chap.Flush();
                    _walSince = 0;
                    _dirty = false;
                }
            }
            catch (Exception e) { Debug.LogWarning("[Chroniclaw] Flush: " + e.Message); }
        }

        internal static void Shutdown()
        {
            _stopFlush = true;
            Flush();
            CloseChapter();
            try { if (_jsonl != null) { _jsonl.Dispose(); _jsonl = null; } } catch { }
            try { if (_wal != null) { _wal.Dispose(); _wal = null; } } catch { }
            try
            {
                string run = Path.Combine(RootDir, "_running");
                if (File.Exists(run)) File.Delete(run);
            }
            catch { }
        }

        /// <summary>神力落地：由 PowerHook 调用，记一条「神力降世」。</summary>
        internal static void EmitPower(string name, string id, string where, bool brush)
        {
            if (string.IsNullOrEmpty(name)) name = id;
            string body = "神力「" + name + "」" + (brush ? "施于世间" : "降于世间") + where + "。";
            // where 形如（230,237）——解析成 x/y 写进事件，供点条目跳地图
            int px = -1, py = -1;
            if (!string.IsNullOrEmpty(where))
            {
                int a = where.IndexOf('(');
                if (a < 0) a = where.IndexOf('（');
                if (a >= 0)
                {
                    int comma = where.IndexOf(',', a);
                    int end = where.IndexOf(')', comma > 0 ? comma : a);
                    if (end < 0) end = where.IndexOf('）', comma > 0 ? comma : a);
                    if (comma > a && end > comma)
                    {
                        int.TryParse(where.Substring(a + 1, comma - a - 1), out px);
                        int.TryParse(where.Substring(comma + 1, end - comma - 1), out py);
                    }
                }
            }
            NotePowerCast(id, name, px, py);
            EmitEx("power", "power_" + id, body, true, GameBridge.Year, GameBridge.Month,
                   "hook", "power", "", name, id, px, py);
        }

        // ---------- 值得记录生死的物种（玩家投放过的） ----------

        static readonly HashSet<string> _notable = new HashSet<string>();

        internal static void MarkNotable(string speciesId)
        {
            if (!string.IsNullOrEmpty(speciesId)) _notable.Add(speciesId);
        }

        internal static int LawCount { get { return _laws.Count; } }
        internal static int SpeciesCount { get { return _species.Count; } }
        internal static Dictionary<string, int> SpeciesSnapshot { get { return _species; } }
        internal static bool IsNotable(string id) { return _notable.Contains(id); }
        internal static string LawNamePublic(object a) { return LawName(a, GameBridge.AssetId(a)); }

        internal static string StatusLine()        {
            string s = string.IsNullOrEmpty(_listError) ? LastMessage : LastMessage + " · " + _listError;
            return string.IsNullOrEmpty(_crashNote) ? s : s + " · " + _crashNote;
        }

        /// <summary>给面板与自检用的一行体检：三条新建路径到底通不通。</summary>
        internal static string ProbeLine()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("法则=").Append(string.IsNullOrEmpty(_lawError) ? _laws.Count + "条" : _lawError);
            sb.Append(" · 物种=").Append(string.IsNullOrEmpty(_unitError) ? _species.Count + "种" : _unitError);
            sb.Append(" · 爆炸亡累计=").Append(GameBridge.StatAuto("deaths_explosion", -1));
            sb.Append(" · 神力钩=").Append(PowerHook.Hooked);
            if (!string.IsNullOrEmpty(PowerHook.LastError)) sb.Append("（").Append(PowerHook.LastError).Append("）");
            return sb.ToString();
        }
    }
}
