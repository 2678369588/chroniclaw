using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Chroniclaw
{
    /// <summary>
    /// 双语层。中文是唯一的原始记录语言（events.jsonl / 卷册永不回改），
    /// 英文只在「显示与导出」时由本类即时翻译出来。
    /// 语言状态存在 Chroniclaws/lang.txt（zh / en），与设置系统解耦，避免初始化顺序问题。
    /// </summary>
    internal static class I18n
    {
        internal static bool English = false;
        static string _root;
        static bool _loaded;

        static readonly Dictionary<string, string> _map = new Dictionary<string, string>();
        static readonly List<string> _keys = new List<string>();
        static readonly List<KeyValuePair<Regex, string>> _pats = new List<KeyValuePair<Regex, string>>();

        internal static string Code { get { return English ? "en" : "zh"; } }
        internal static string ToggleLabel { get { return English ? "中 / EN" : "中 / EN"; } }

        // ---------- 生命周期 ----------
        internal static void Init(string rootDir)
        {
            _root = rootDir;
            if (_loaded) return;
            _loaded = true;
            BuildMap();
            try
            {
                string p = Path();
                if (File.Exists(p))
                {
                    string s = File.ReadAllText(p, Encoding.UTF8).Trim().ToLowerInvariant();
                    English = s == "en" || s == "english";
                }
            }
            catch { }
        }

        static string Path()
        {
            return string.IsNullOrEmpty(_root) ? null : System.IO.Path.Combine(_root, "lang.txt");
        }

        internal static void Toggle()
        {
            English = !English;
            try
            {
                string p = Path();
                if (p != null)
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p));
                    File.WriteAllText(p, Code, new UTF8Encoding(false));
                }
            }
            catch { }
        }

        // ---------- 翻译 ----------
        static bool HasCjk(string s)
        {
            for (int i = 0; i < s.Length; i++)
                if (s[i] >= 0x4e00 && s[i] <= 0x9fff) return true;
            return false;
        }

        internal static string T(string s)
        {
            if (!English || string.IsNullOrEmpty(s) || !HasCjk(s)) return s;
            string exact;
            if (_map.TryGetValue(s, out exact)) return exact;
            string r = s;
            for (int i = 0; i < _pats.Count; i++)
                r = _pats[i].Key.Replace(r, _pats[i].Value);
            for (int i = 0; i < _keys.Count; i++)
            {
                string k = _keys[i];
                if (r.IndexOf(k, StringComparison.Ordinal) >= 0) r = r.Replace(k, _map[k]);
            }
            // 中文标点统一收尾（词典里的译文已用英文标点，不受影响）
            r = r.Replace("，", ", ").Replace("。", ". ").Replace("、", ", ")
                 .Replace("（", " (").Replace("）", ")")
                 .Replace("「", "\"").Replace("」", "\"")
                 .Replace("　", " ").Replace("…", "...");
            return r;
        }

        // ---------- 词典 ----------
        static void A(string zh, string en)
        {
            if (string.IsNullOrEmpty(zh)) return;
            if (!_map.ContainsKey(zh)) { _map[zh] = en; _keys.Add(zh); }
        }

        static void P(string pattern, string replacement)
        {
            _pats.Add(new KeyValuePair<Regex, string>(
                new Regex(pattern, RegexOptions.Compiled), replacement));
        }

        static void BuildMap()
        {
            // === 带数字的句式：先跑，躲避「第 N 年」通用规则 ===
            P(@"上次异常中断，已恢复至第\s*(-?[\d,]+)\s*年（补回\s*(\d+)\s*条）", "Previous crash; recovered to Year $1 ($2 entries restored)");
            P(@"上次异常中断，已恢复至第\s*(-?[\d,]+)\s*年", "Previous crash; recovered to Year $1");
            P(@"起于第\s*(-?[\d,]+)\s*年", "began in Year $1");
            P(@"终于第\s*(-?[\d,]+)\s*年", "ended in Year $1");
            P(@"卒于第\s*(-?[\d,]+)\s*年", "died in Year $1");
            P(@"亡于第\s*(-?[\d,]+)\s*年", "fell in Year $1");
            P(@"自第\s*(-?[\d,]+)\s*年", "since Year $1");
            P(@"第\s*(-?[\d,]+)\s*年起", "from Year $1");
            P(@"第\s*(-?[\d,]+)\s*年", "Year $1");
            P(@"第\s*(\d+)\s*月", "Month $1");

            // === 年月与季节 ===
            A("首春月", "First Spring"); A("仲春月", "Mid Spring"); A("余春月", "Late Spring");
            A("新夏月", "Early Summer"); A("盛夏月", "High Summer"); A("晚夏月", "Late Summer");
            A("初秋月", "Early Autumn"); A("秋半月", "Mid Autumn"); A("凉秋月", "Cool Autumn");
            A("早冬月", "Early Winter"); A("霜寒月", "Frost Winter"); A("暮冬月", "Late Winter");
            A("首春", "First Spring"); A("新夏", "Early Summer");
            A("初秋", "Early Autumn"); A("早冬", "Early Winter");
            A("四季", "Seasons"); A("全月名", "Full month"); A("关", "Off");

            // === 页眉与导航 ===
            A("史 钳", "CHRONICLE"); A("史钳", "Chronicle");
            A("世界编年史", "World Chronicle"); A("编年史", "Chronicle"); A("收起", "Hide");
            A("世 界 史", "WORLD HISTORY"); A("神 鉴", "GAZETTEER"); A("设 置", "SETTINGS");
            A("王 国", "KINGDOMS"); A("城 市", "CITIES"); A("群 体", "GROUPS");
            A("人 物", "PEOPLE"); A("氏 族", "CLANS"); A("宗 教", "RELIGIONS");
            A("文 化", "CULTURES"); A("语 言", "LANGUAGES");
            A("王国", "Kingdom"); A("城市", "City"); A("群体", "Group"); A("人物", "Person");
            A("氏族", "Clan"); A("宗教", "Religion"); A("文化", "Culture"); A("语言", "Language");
            A("查", "Find"); A("清", "Clear"); A("全 部", "All"); A("全 部", "All");
            A("全部", "All"); A("存续", "Living"); A("已亡", "Fallen"); A("已毁", "Ruined");
            A("尚无卷", "No volumes yet"); A("此卷尚无记载。", "Nothing recorded in this volume.");
            A("未开卷", "No world"); A("条", " entries"); A("卷", "Volume");
            A("← 目录", "← Index"); A("（收起）", "(collapse)"); A("（展开）", "(expand)");
            A("（无名）", "(nameless)"); A("(无名)", "(nameless)"); A("(未知)", "(unknown)");
            A("（无）", "(none)"); A("(空)", "(empty)"); A("空", "Empty");
            A("书页渲染异常：", "Page render error: ");

            // === 书页 / 检索 ===
            A("此条无坐标，未跳地图。", "No coordinates for this entry; map not moved.");
            A("· 第 ", " · Year "); A("年 · ", " · "); A(" 年", " years");
            A("见世界史。", "see World History."); A("另有 ", "Another ");
            A("第 ", "Year "); A(" 年", " years"); A("年", " year");

            // === 神鉴 / 志 ===
            A("当前：", "Current: "); A("（点「群 体」可展开分类）", "(click GROUPS to expand)");
            A("（此档早于活档案，只有旧亡国名录）", "(older archive: fallen kingdoms only)");
            A("此档未收录小群体（共 ", "Minor groups not archived (");
            A("个群体；只收曾任国教/氏族、被神改过或已消散者）。", " groups; only former state religions/clans, god-edited or dissolved ones are kept).");
            A("此世尚无存续的条目。", "No living entries in this world.");
            A("尚无故去的条目。", "No fallen entries yet.");
            A("此世尚无记录。", "No records in this world yet.");
            A("　城 ", "  City "); A("　民 ", "  Pop "); A("　王 ", "  King ");
            A("　属 ", "  of "); A("　众 ", "  Followers "); A("　击杀 ", "  Kills ");
            A("志》", " Gazetteer》"); A("旧名：", "Former names: ");
            A("属性", "Attributes"); A("都邑", "Capital"); A("今王", "Current king");
            A("末王", "Last king"); A("辖城", "Cities"); A("人口", "Population");
            A("历代王", "Kings"); A("任", " reigns"); A("王室氏族", "Royal clan");
            A("国教", "State religion"); A("格言", "Motto"); A("所属", "Belongs to");
            A("归属变迁", "Allegiance changes"); A("类别", "Type"); A("众", "Followers");
            A("内容", "Content"); A("地望", "Location"); A("王位世系", "Line of kings");
            A("（无世系记录：此国在位者未曾更换，或史条早于本档）",
              "(no succession record: the throne never changed, or records predate this archive)");
            A("编年（", "Chronicle ("); A("条）", " entries)");
            A("（无史条：该实体的事迹早于结构化记录，只在正文里）",
              "(no structured entries: this entity's deeds predate structured records and live only in the text)");
            A("……另有 ", "... and "); A("条，见世界史。", " more entries; see World History.");
            A("此国亡于第 ", "This kingdom fell in Year "); A("，享国 ", ", lasting ");
            A("，历 ", ", spanning "); A("王", " kings"); A("，末王 ", ", last king ");
            A("尚无可立传之人。", "No one worthy of a biography yet.");
            A("卒于第 ", "Died in Year "); A("介绍", "Bio"); A("缘：", "Reason: ");
            A("登记缘由", "Registered for"); A("起于第 ", "Began in Year ");
            A("今尚在世", "still alive"); A("在世", "alive"); A("在变", "changing");
            A("受神触碰者", "Touched by the god"); A("另有受神触碰者 ", "Another ");
            A("名人：在位年数", "Notables: reign years"); A("名人：击杀数", "Notables: kills");
            A("名人：等级", "Notables: level");

            // === 设置页 ===
            A("记录类别（只停新条目，旧书不改）", "Record categories (new entries only; old book untouched)");
            A("全部开启", "Enable all"); A("世界：", "World: "); A("时间：", "Time: ");
            A("状态：", "Status: "); A("体检：", "Health: "); A(" · 已录 ", " · Recorded ");
            A("记录内容", "Recorded content"); A("时间与归档", "Time & archive");
            A("输出与保存", "Output & save"); A("界面与史官", "Interface & chronicler");
            A("高级与兼容", "Advanced & compatibility");
            A("王国兴亡", "Kingdoms"); A("王位更替", "Successions"); A("城市建毁", "Cities");
            A("战争外交", "War & diplomacy"); A("法则更替", "World laws"); A("神力施放", "Powers");
            A("物种与最爱", "Species & favorites"); A("神之编辑", "Divine edits");
            A("群体教义", "Group creeds"); A("灾变", "Disasters"); A("掉落物", "Drops");
            A("纪元与年总结", "Eras & annuals");
            A("本世界", "World"); A("全局", "Global"); A("默认", "Default");
            A("世", "W"); A("全", "G"); A("默", "D");
            A("（点一下换）", "(click to cycle)"); A("−", "−"); A("＋", "+");
            A("编年史管理：", "Chronicle management: "); A("导出", "Export");
            A("归档", "Archive"); A("抹除 ", "Erase "); A("（再点一次确认）", "(click again to confirm)");
            A("立即刷写", "Flush now"); A("打开目录", "Open folder");
            A("自检", "Self-check"); A("复位", "Reset"); A("导出清单", "Dump lists");

            // 设置项标签
            A("神力记录", "Power recording"); A("阈值", "Threshold"); A("全记", "All");
            A("未分类事件照录", "Record uncategorized"); A("风味密度", "Flavor density");
            A("低", "Low"); A("中", "Medium"); A("高", "High");
            A("收录：决定性战役", "Include: decisive battles");
            A("收录：物种灭绝", "Include: extinctions");
            A("收录：名人战绩", "Include: notable feats");
            A("收录：人口里程碑", "Include: population milestones");
            A("改名入史粒度", "Rename granularity"); A("仅国号", "Kingdom only");
            A("改名延迟一年确认", "Delay rename one year");
            A("单位扫描间隔（秒）", "Unit scan interval (s)");
            A("单位收录上限", "Unit cap");
            A("章节切法", "Chapter mode"); A("纪元优先", "Era first");
            A("固定百年", "Fixed century"); A("百年章长", "Chapter years");
            A("纪元合卷阈值（年）", "Era merge threshold (y)");
            A("纪元拆卷阈值（年）", "Era split threshold (y)");
            A("千年索引", "Millennium index"); A("月精度", "Month precision");
            A("缺卷保留", "Keep gap notes"); A("编年史目录", "Chronicle folder");
            A("导出格式", "Export format"); A("自动保存", "Autosave");
            A("成卷", "On volume"); A("定时", "Timed"); A("退出", "On exit");
            A("定时间隔（秒）", "Interval (s)"); A("备份保留（份）", "Backups kept");
            A("首次补录", "First backfill"); A("补录 ⟲ 标记", "Backfill ⟲ mark");
            A("终卷自动归档", "Auto-archive final volume"); A("编年史管理", "Chronicle management");
            A("按钮", "Button"); A("显示史钳", "Show chronicle");
            A("卷末落款", "Volume sign-off"); A("署名", "Signature");
            A("正文主题", "Text theme"); A("素纸", "Plain paper"); A("夜读", "Night reading");
            A("正文字体", "Body font"); A("雅黑", "YaHei"); A("黑体", "HeiTi");
            A("正文字号", "Font size"); A("条目跳转地图", "Entry jumps to map");
            A("神力死亡阈值", "Power death threshold"); A("战争规模下限", "Min war size");
            A("风味占比上限（%）", "Flavor ratio cap (%)");
            A("日志校验间隔（秒）", "Log check interval (s)");
            A("异步写盘", "Async writes"); A("同帧合并", "Same-frame merge");
            A("补录上限", "Backfill cap"); A("强同步 fsync", "Force fsync");
            A("WAL 滚切（MB）", "WAL rollover (MB)"); A("崩溃提示", "Crash notice");
            A("调试日志", "Debug log");

            // === 事件正文：王国 / 城市 / 王位 / 战争 ===
            A("立国。", "founded the kingdom."); A("立国", "founded");
            A("建城。", "founded a city."); A("建城", "founded a city");
            A("继位。", "succeeded to the throne."); A("即位。", "ascended the throne.");
            A("改称 ", "renamed to "); A("更名「", "renamed to \"");
            A("立王室氏族 ", "established royal clan "); A("王室氏族改称 ", "royal clan renamed to ");
            A("亡。", "perished."); A("毁。", "was destroyed."); A("遇害。", "was assassinated.");
            A("遇弑。", "was regicides."); A("崩。", "collapsed."); A("绝。", "died out.");
            A("叛。", "rebelled."); A("分裂。", "split apart."); A("弃都。", "abandoned the capital.");
            A("开战。", "declared war."); A("开战", "declared war");
            A("罢兵言和。", "made peace."); A("罢兵言和", "made peace");
            A("结盟。", "formed an alliance."); A("解盟。", "broke the alliance.");
            A("宣战。", "declared war."); A("向世间宣战。", "declared war on the world.");
            A("向世间宣战", "declared war on the world"); A("战起", "War began");
            A("战火止息", "War ceased"); A("和议", "Peace treaty");

            // === 事件正文：法则 / 神力 / 纪元 ===
            A("法则更替：", "Law change: "); A("已开。", "enabled."); A("已闭。", "disabled.");
            A("神力「", "Power \""); A("」降于世间", "\" descended upon the world");
            A("施于世间", "bestowed upon the world"); A("降于世间", "descended upon the world");
            A("纪元更替，自此入", "The era changed; now entering ");
            A("此世初开，无国，无城，无人识字。", "The world begins: no kingdoms, no cities, no one can read.");
            A("此前之事，唯存档中残存之记，已尽数补入，不足者留白。",
              "Earlier events were backfilled from what survived in the save; gaps left blank.");
            A("此前之事，无记可考，留白。", "Earlier events have no surviving record; left blank.");
            A("年，无卷。史钳自第 ", " years with no volume. The Chronicle begins in Year ");
            A("年始录。", " onward."); A("年起，史钳于此世执笔。", " and the Chronicle begins writing here.");
            A("此卷所记，自第 ", "This volume records from Year "); A("此卷终。", "End of volume.");
            A("记。", " recorded."); A("⟲ ", "(backfilled) ");

            // === 事件正文：灾变 ===
            A("天火降世，亡", "Heavenly fire rained down, killing ");
            A("火焚，亡", "Burned, killing "); A("瘟疫，亡", "Plague, killing ");
            A("神罚，亡", "Divine punishment, killing "); A("酸蚀，亡", "Acid, killing ");
            A("重压，亡", "Crushed, killing "); A("被噬，亡", "Devoured, killing ");
            A("人。", " people."); A("陨落，其亡也如核爆，天地为之震。",
              "fell; its death came like a nuclear blast, shaking heaven and earth.");
            A("灾「", "Disaster \""); A("天降「", "A \"");
            A("现身于此世。", "appeared in this world."); A("死 ", " died: ");

            // === 事件正文：神之编辑 ===
            A("神垂青 ", "The god favored "); A("，标为最爱。", ", marked as favorite.");
            A("失最爱之名。", "lost the favored status."); A("神之所爱 ", "The god's favorite ");
            A("亡故。", "passed away."); A("神降身于 ", "The god possessed ");
            A("，亲驭之。", ", taking direct control."); A("神离 ", "The god left ");
            A("之身。", "'s body."); A("神亲驭之 ", "The god's vessel ");
            A("神之目随 ", "The god's gaze follows "); A("而行。", ".");
            A("神赐名 ", "The god named "); A("神赋 ", "The god granted ");
            A("之性。", " the trait."); A("之性", " the trait");
            A("神收 ", "The god removed "); A("神收回 ", "The god withdrew ");
            A("神改 ", "The god altered "); A("神改写 ", "The god rewrote ");
            A("神禁 ", "The god disabled "); A("神许 ", "The god enabled ");
            A("神赐 ", "The god gave "); A("神之圣痕落于 ", "The divine stigma fell upon ");
            A("神之圣痕", "Divine stigma"); A("为仪", " as ritual"); A("为教义", " as doctrine");
            A("之术", " art"); A("为「", " as \""); A("，改其性分", ", altered its nature");
            A("，授", ", granted "); A("，收", ", removed "); A("，废", ", disabled ");
            A("，立", ", established "); A("，定", ", set "); A("，去", ", removed ");
            A("，属 ", ", belonging to "); A("，命中 ", ", hit "); A("，赋", ", granted ");
            A("与 ", " and "); A("以", " with "); A("以「", " with \"");
            A("现于世间。", "appeared in the world."); A("」就此消散。", "\" thus vanished.");
            A("立教", "founded a religion"); A("就此消散。", "thus vanished.");
            A("某亚种", "a subspecies"); A("无名者", "the nameless");

            // === 事件正文：社会关系模板 ===
            A("{0} 从 {1} 之俗。", "{0} adopted the customs of {1}.");
            A("{0} 入氏族 {1}。", "{0} joined clan {1}.");
            A("{0} 出氏族 {1}。", "{0} left clan {1}.");
            A("{0} 学会 {1}。", "{0} learned {1}.");
            A("{0} 弃 {1} 之俗。", "{0} abandoned the customs of {1}.");
            A("{0} 归 {1} 一族。", "{0} joined the family of {1}.");
            A("{0} 忘却 {1}。", "{0} forgot {1}.");
            A("{0} 改从 {1} 之俗。", "{0} changed to the customs of {1}.");
            A("{0} 改宗 {1}。", "{0} converted to {1}.");
            A("{0} 改归 {1} 一族。", "{0} changed to the family of {1}.");
            A("{0} 改说 {1}。", "{0} switched to speaking {1}.");
            A("{0} 皈依 {1}。", "{0} converted to {1}.");
            A("{0} 离 {1} 一族。", "{0} left the family of {1}.");
            A("{0} 脱离 {1}，不知所信。", "{0} left {1}, believing in nothing.");
            A("{0} 转入氏族 {1}。", "{0} transferred to clan {1}.");

            // === 掉落物 / 死因 id 显示名 ===
            A("反物质炸弹", "Antimatter Bomb"); A("蟹斯拉碎片", "Crabzilla Shard");
            A("生命种子", "Seed of Life"); A("治愈之光", "Healing Light");
            A("沉默咒", "Silence Spell"); A("魔法雨", "Magic Rain"); A("血雨", "Blood Rain");
            A("草籽", "Grass Seed"); A("种子", "Seed");
            A("雪", "Snow"); A("火焰", "Fire"); A("酸液", "Acid"); A("水", "Water");
            A("熔岩", "Lava"); A("冰", "Ice"); A("闪电", "Lightning");
            A("神圣洞察", "Divine Insight"); A("神圣加密", "Divine Cipher");
            A("基因工程血液", "Engineered Blood"); A("转基因生体", "Transgenic Being");
            A("雕刻族裔", "Carved Kin"); A("蟹斯拉", "Crabzilla");

            // === 状态 / 提示 ===
            A("记录中 · 已录 ", "Recording · "); A("记录中 · ", "Recording · ");
            A("条", " entries"); A("另起一线 · line_", "New line · line_");
            A("已归档 · ", "Archived · "); A("已抹除（可从 _discarded 找回）", "Erased (recoverable from _discarded)");
            A("已导出 · ", "Exported · ");
            A("上次异常中断，已恢复至第 ", "Previous crash; recovered to Year ");
            A("上次异常中断", "Previous crash"); A("等待世界载入…（地图=", "Waiting for world (map=");
            A("进入地图后按 F9 打开编年史窗口（世界载入后也会自动弹一次）。",
              "Press F9 on the map to open the Chronicle (it also opens once on load).");
            A("法则=", "Laws="); A("物种=", "Species="); A("条", " entries"); A("种", " species");
            A("爆炸亡累计=", "Explosion deaths="); A("神力钩=", "Power hooks=");
            A("取不到", "unavailable"); A("异常=", "Error="); A("失败", "failed");

            // 长键优先：短键（如「年」「条」）不能先吃掉长词里的字
            _keys.Sort(delegate (string a, string b) { return b.Length.CompareTo(a.Length); });
        }

        /// <summary>导出时翻译整段文本（卷册 md / txt）。逐段走 T，保留换行。</summary>
        internal static string TranslateText(string s)
        {
            if (!English || string.IsNullOrEmpty(s)) return s;
            string[] parts = s.Split('\n');
            StringBuilder sb = new StringBuilder(s.Length + 64);
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append(T(parts[i]));
            }
            return sb.ToString();
        }
    }
}
