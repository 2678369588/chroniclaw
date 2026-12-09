using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Chroniclaw
{
    /// <summary>
    /// 三语层（中 / EN / RU）。中文是唯一的原始记录语言（events.jsonl / 卷册永不回改），
    /// 外语只在「显示与导出」时由本类即时翻译出来。
    /// WorldBox 作者 Maxim Karpenko 是俄罗斯出生，游戏原生支持俄语且俄语玩家众多，故加俄语。
    /// 语言状态存在 Chroniclaws/lang.txt（zh / en / ru），与设置系统解耦。
    /// 首次运行（没有 lang.txt）时跟随游戏自身语言自动判定；之后一律以文件为准，不再自动改。
    /// </summary>
    internal static class I18n
    {
        internal enum Lang { Zh, En, Ru }
        internal static Lang Current = Lang.Zh;
        internal static bool English { get { return Current == Lang.En; } }
        static string _root;
        static bool _loaded;

        // 中文 → [英, 俄]
        static readonly Dictionary<string, string[]> _map = new Dictionary<string, string[]>();
        static readonly List<string> _keys = new List<string>();
        // 数字句式正则：模式 → [英替换, 俄替换]
        static readonly List<KeyValuePair<Regex, string[]>> _pats = new List<KeyValuePair<Regex, string[]>>();

        internal static string Code
        {
            get { return Current == Lang.Zh ? "zh" : (Current == Lang.En ? "en" : "ru"); }
        }
        /// <summary>切换按钮文字：显式标 Language，避免外国人看不懂中文或只看到裸代码。</summary>
        internal static string ToggleLabel
        {
            get { return "Language: " + Code.ToUpperInvariant(); }
        }

        // ---------- 生命周期 ----------
        internal static void Init(string rootDir)
        {
            _root = rootDir;
            if (_loaded) return;
            _loaded = true;
            BuildMap();

            // 1) 已有 lang.txt：以玩家上次的选择为准，之后永不自动改动
            bool fromFile = false;
            try
            {
                string p = Path();
                if (File.Exists(p))
                {
                    string s = File.ReadAllText(p, Encoding.UTF8).Trim().ToLowerInvariant();
                    if (s == "en" || s == "english") { Current = Lang.En; fromFile = true; }
                    else if (s == "ru" || s == "russian" || s == "русский") { Current = Lang.Ru; fromFile = true; }
                    else if (s == "zh" || s == "chinese" || s == "中文") { Current = Lang.Zh; fromFile = true; }
                }
            }
            catch { }

            if (fromFile) return;

            // 2) 首次运行：跟随游戏自身语言。只有判定成功才落盘，
            //    否则（世界尚未载入、本地化未就绪）本次先按英文显示，下次再试，避免误判写死。
            bool ok;
            Current = DetectFromGame(out ok);
            if (ok) Save();
            try
            {
                UnityEngine.Debug.Log("[Chroniclaw] 首次运行语言判定: " + Code + (ok ? " (已落盘)" : " (未判定，未落盘)"));
            }
            catch { }
        }

        /// <summary>
        /// 采样游戏自身的本地化文本，按字符集判断当前游戏语言：
        /// 汉字 → 中文；西里尔 → 俄文；其余（英/捷克/波兰等拉丁系）→ 英文。
        /// 不依赖任何语言字段名，游戏换版本也不易失效。ok=false 表示没取到样本。
        /// </summary>
        static Lang DetectFromGame(out bool ok)
        {
            ok = false;
            string[] probes = { "month_1", "month_2", "month_3" };
            for (int i = 0; i < probes.Length; i++)
            {
                string s;
                try { s = GameBridge.LocText(probes[i]); }
                catch { continue; }
                if (string.IsNullOrEmpty(s)) continue;
                ok = true;
                if (HasCjk(s)) return Lang.Zh;
                if (HasCyrillic(s)) return Lang.Ru;
                return Lang.En;
            }
            // 全部取不到：本次按英文显示（国际玩家占多数；中文玩家一眼认得 Language 按钮）
            return Lang.En;
        }

        static bool HasCyrillic(string s)
        {
            for (int i = 0; i < s.Length; i++)
                if (s[i] >= 0x0400 && s[i] <= 0x04FF) return true;
            return false;
        }

        static string Path()
        {
            return string.IsNullOrEmpty(_root) ? null : System.IO.Path.Combine(_root, "lang.txt");
        }

        /// <summary>把当前语言写入 lang.txt（原子性不作保证，失败静默）。</summary>
        static void Save()
        {
            try
            {
                string p = Path();
                if (p == null) return;
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p));
                File.WriteAllText(p, Code, new UTF8Encoding(false));
            }
            catch { }
        }

        internal static void Toggle()
        {
            Current = Current == Lang.Zh ? Lang.En : (Current == Lang.En ? Lang.Ru : Lang.Zh);
            Save();
        }

        // ---------- 翻译 ----------
        static bool HasCjk(string s)
        {
            for (int i = 0; i < s.Length; i++)
                if (s[i] >= 0x4e00 && s[i] <= 0x9fff) return true;
            return false;
        }

        static string Pick(string[] pair)
        {
            return pair == null ? null : (Current == Lang.En ? pair[0] : pair[1]);
        }

        internal static string T(string s)
        {
            if (Current == Lang.Zh || string.IsNullOrEmpty(s) || !HasCjk(s)) return s;
            string[] exact;
            if (_map.TryGetValue(s, out exact)) return Pick(exact);
            string r = s;
            for (int i = 0; i < _pats.Count; i++)
                r = _pats[i].Key.Replace(r, Pick(_pats[i].Value));
            for (int i = 0; i < _keys.Count; i++)
            {
                string k = _keys[i];
                if (r.IndexOf(k, StringComparison.Ordinal) >= 0)
                {
                    string[] v = _map[k];
                    r = r.Replace(k, Current == Lang.En ? v[0] : v[1]);
                }
            }
            // 中文标点统一收尾
            r = r.Replace("，", ", ").Replace("。", ". ").Replace("、", ", ")
                 .Replace("（", " (").Replace("）", ")")
                 .Replace("「", "\"").Replace("」", "\"")
                 .Replace("　", " ").Replace("…", "...");
            return r;
        }

        // ---------- 词典 ----------
        static void A(string zh, string en, string ru)
        {
            if (string.IsNullOrEmpty(zh)) return;
            if (!_map.ContainsKey(zh)) { _map[zh] = new string[] { en, ru }; _keys.Add(zh); }
        }

        static void P(string pattern, string en, string ru)
        {
            _pats.Add(new KeyValuePair<Regex, string[]>(
                new Regex(pattern, RegexOptions.Compiled), new string[] { en, ru }));
        }

        static void BuildMap()
        {
            // === 带数字的句式：先跑，躲避「第 N 年」通用规则 ===
            P(@"自第\s*(-?[\d,]+)\s*年起，史钳于此世执笔。", "Since Year $1, the Chronicle begins writing here.", "С года $1 Летопись начинает здесь писать.");
            P(@"上次异常中断，已恢复至第\s*(-?[\d,]+)\s*年（补回\s*(\d+)\s*条）", "Previous crash; recovered to Year $1 ($2 entries restored)", "Сбой в прошлый раз; восстановлено с года $1 ($2 записей восстановлено)");
            P(@"上次异常中断，已恢复至第\s*(-?[\d,]+)\s*年", "Previous crash; recovered to Year $1", "Сбой в прошлый раз; восстановлено с года $1");
            P(@"起于第\s*(-?[\d,]+)\s*年", "began in Year $1", "началось в году $1");
            P(@"终于第\s*(-?[\d,]+)\s*年", "ended in Year $1", "закончилось в году $1");
            P(@"卒于第\s*(-?[\d,]+)\s*年", "died in Year $1", "умер в году $1");
            P(@"亡于第\s*(-?[\d,]+)\s*年", "fell in Year $1", "пал в году $1");
            P(@"自第\s*(-?[\d,]+)\s*年", "since Year $1", "с года $1");
            P(@"第\s*([\d,]+)\s*[–-]\s*([\d,]+)\s*年", "Years $1–$2", "Годы $1–$2");
            P(@"第\s*(-?[\d,]+)\s*年起", "from Year $1", "с года $1");
            P(@"第\s*(-?[\d,]+)\s*年", "Year $1", "Год $1");
            P(@"第\s*(\d+)\s*月", "Month $1", "Месяц $1");

            // === 年月与季节 ===
            A("首春月", "First Spring", "Ранняя весна"); A("仲春月", "Mid Spring", "Середина весны"); A("余春月", "Late Spring", "Поздняя весна");
            A("新夏月", "Early Summer", "Раннее лето"); A("盛夏月", "High Summer", "Разгар лета"); A("晚夏月", "Late Summer", "Позднее лето");
            A("初秋月", "Early Autumn", "Ранняя осень"); A("秋半月", "Mid Autumn", "Середина осени"); A("凉秋月", "Cool Autumn", "Прохладная осень");
            A("早冬月", "Early Winter", "Ранняя зима"); A("霜寒月", "Frost Winter", "Морозная зима"); A("暮冬月", "Late Winter", "Поздняя зима");
            A("首春", "First Spring", "Ранняя весна"); A("新夏", "Early Summer", "Раннее лето");
            A("初秋", "Early Autumn", "Ранняя осень"); A("早冬", "Early Winter", "Ранняя зима");
            A("四季", "Seasons", "Времена года"); A("全月名", "Full month", "Полное название"); A("关", "Off", "Выкл");

            // === 页眉与导航 ===
            A("史 钳", "Chroniclaw", "Хроноклеш"); A("史钳", "Chroniclaw", "Хроноклеш");
            A("Chroniclaw 史钳 · 世界编年史", "Chroniclaw · World Chronicle", "Хроноклеш · Мировая хроника");
            A("世界编年史", "World Chronicle", "Мировая хроника"); A("编年史", "Chronicle", "Хроника"); A("收起", "Hide", "Скрыть");
            A("世 界 史", "WORLD HISTORY", "ИСТОРИЯ МИРА"); A("神 鉴", "GAZETTEER", "СПРАВОЧНИК"); A("设 置", "SETTINGS", "НАСТРОЙКИ");
            A("王 国", "KINGDOMS", "КОРОЛЕВСТВА"); A("城 市", "CITIES", "ГОРОДА"); A("群 体", "GROUPS", "ГРУППЫ");
            A("人 物", "PEOPLE", "ЛИЧНОСТИ"); A("氏 族", "CLANS", "КЛАНЫ"); A("宗 教", "RELIGIONS", "РЕЛИГИИ");
            A("文 化", "CULTURES", "КУЛЬТУРЫ"); A("语 言", "LANGUAGES", "ЯЗЫКИ");
            A("王国", "Kingdom", "Королевство"); A("城市", "City", "Город"); A("群体", "Group", "Группа"); A("人物", "Person", "Персонаж");
            A("氏族", "Clan", "Клан"); A("宗教", "Religion", "Религия"); A("文化", "Culture", "Культура"); A("语言", "Language", "Язык");
            A("查", "Find", "Найти"); A("清", "Clear", "Очистить"); A("全 部", "All", "Все"); A("全 部", "All", "Все");
            A("全部", "All", "Все"); A("存续", "Living", "Существующие"); A("已亡", "Fallen", "Пали"); A("已毁", "Ruined", "Разрушены");
            A("尚无卷", "No volumes yet", "Томов пока нет"); A("此卷尚无记载。", "Nothing recorded in this volume.", "В этом томе пока нет записей.");
            A("未开卷", "No world", "Мир не открыт"); A("条", " entries", " записей"); A("卷", "Volume", "Том");
            A("← 目录", "← Index", "← К оглавлению"); A("（收起）", "(collapse)", "(свернуть)"); A("（展开）", "(expand)", "(развернуть)");
            A("（无名）", "(nameless)", "(безымянный)"); A("(无名)", "(nameless)", "(безымянный)"); A("(未知)", "(unknown)", "(неизвестно)");
            A("（无）", "(none)", "(нет)"); A("(空)", "(empty)", "(пусто)"); A("空", "Empty", "Пусто");
            A("书页渲染异常：", "Page render error: ", "Ошибка отрисовки страницы: ");

            // === 书页 / 检索 ===
            A("此条无坐标，未跳地图。", "No coordinates for this entry; map not moved.", "У записи нет координат; карта не перемещена.");
            A("· 第 ", " · Year ", " · Год "); A("年 · ", " · ", " · "); A(" 年", " years", " лет");
            A("见世界史。", "see World History.", "см. Историю мира."); A("另有 ", "Another ", "Ещё ");
            A("第 ", "Year ", "Год "); A(" 年", " years", " лет"); A("年", " year", " год");

            // === 神鉴 / 志 ===
            A("当前：", "Current: ", "Сейчас: "); A("（点「群 体」可展开分类）", "(click GROUPS to expand)", "(нажмите ГРУППЫ, чтобы раскрыть)");
            A("（此档早于活档案，只有旧亡国名录）", "(older archive: fallen kingdoms only)", "(старый архив: только павшие королевства)");
            A("此档未收录小群体（共 ", "Minor groups not archived (", "Малые группы не архивируются (");
            A("个群体；只收曾任国教/氏族、被神改过或已消散者）。", " groups; only former state religions/clans, god-edited or dissolved ones are kept).", " групп; сохраняются только бывшие государственные религии/кланы, изменённые богом или исчезнувшие).");
            A("此世尚无存续的条目。", "No living entries in this world.", "В этом мире нет существующих записей.");
            A("尚无故去的条目。", "No fallen entries yet.", "Пока нет павших записей.");
            A("此世尚无记录。", "No records in this world yet.", "В этом мире пока нет записей.");
            A("　城 ", "  City ", "  Город "); A("　民 ", "  Pop ", "  Население "); A("　王 ", "  King ", "  Король ");
            A("　属 ", "  of ", "  из "); A("　众 ", "  Followers ", "  Последователи "); A("　击杀 ", "  Kills ", "  Убийства ");
            A("志》", " Gazetteer》", " Справочник》"); A("旧名：", "Former names: ", "Прежние имена: ");
            A("属性", "Attributes", "Атрибуты"); A("都邑", "Capital", "Столица"); A("今王", "Current king", "Нынешний король");
            A("末王", "Last king", "Последний король"); A("辖城", "Cities", "Города"); A("人口", "Population", "Население");
            A("历代王", "Kings", "Короли"); A("任", " reigns", " правлений"); A("王室氏族", "Royal clan", "Королевский клан");
            A("国教", "State religion", "Государственная религия"); A("格言", "Motto", "Девиз"); A("所属", "Belongs to", "Принадлежит");
            A("归属变迁", "Allegiance changes", "Смена принадлежности"); A("类别", "Type", "Тип"); A("众", "Followers", "Последователи");
            A("内容", "Content", "Содержание"); A("地望", "Location", "Местоположение"); A("王位世系", "Line of kings", "Династия");
            A("（无世系记录：此国在位者未曾更换，或史条早于本档）", "(no succession record: the throne never changed, or records predate this archive)", "(нет записи о престолонаследии: король не менялся или записи старше архива)");
            A("编年（", "Chronicle (", "Хроника ("); A("条）", " entries)", " записей)");
            A("（无史条：该实体的事迹早于结构化记录，只在正文里）", "(no structured entries: this entity's deeds predate structured records and live only in the text)", "(нет структурированных записей: деяния этого объекта старше структурированных записей и есть только в тексте)");
            A("……另有 ", "... and ", "... и ещё "); A("条，见世界史。", " more entries; see World History.", " записей; см. Историю мира.");
            A("此国亡于第 ", "This kingdom fell in Year ", "Это королевство пало в году "); A("，享国 ", ", lasting ", ", просуществовав ");
            A("，历 ", ", spanning ", ", за "); A("王", " kings", " королей"); A("，末王 ", ", last king ", ", последний король ");
            A("尚无可立传之人。", "No one worthy of a biography yet.", "Пока нет достойных биографии.");
            A("卒于第 ", "Died in Year ", "Умер в году "); A("介绍", "Bio", "Биография"); A("缘：", "Reason: ", "Причина: ");
            A("登记缘由", "Registered for", "Причина внесения"); A("起于第 ", "Began in Year ", "Началось в году ");
            A("今尚在世", "still alive", "ещё жив"); A("在世", "alive", " жив"); A("在变", "changing", "изменяется");
            A("受神触碰者", "Touched by the god", "Затронутые богом"); A("另有受神触碰者 ", "Another ", "Ещё ");
            A("名人：在位年数", "Notables: reign years", "Знаменитости: годы правления"); A("名人：击杀数", "Notables: kills", "Знаменитости: убийства");
            A("名人：等级", "Notables: level", "Знаменитости: уровень");

            // === 设置页 ===
            A("记录类别（只停新条目，旧书不改）", "Record categories (new entries only; old book untouched)", "Категории записей (только новые записи; старая книга не меняется)");
            A("全部开启", "Enable all", "Включить все"); A("世界：", "World: ", "Мир: "); A("时间：", "Time: ", "Время: ");
            A("状态：", "Status: ", "Статус: "); A("体检：", "Health: ", "Проверка: "); A(" · 已录 ", " · Recorded ", " · Записано ");
            A("记录内容", "Recorded content", "Содержание записей"); A("时间与归档", "Time & archive", "Время и архив");
            A("输出与保存", "Output & save", "Вывод и сохранение"); A("界面与史官", "Interface & chronicler", "Интерфейс и летописец");
            A("高级与兼容", "Advanced & compatibility", "Дополнительно и совместимость");
            A("王国兴亡", "Kingdoms", "Королевства"); A("王位更替", "Successions", "Престолонаследие"); A("城市建毁", "Cities", "Города");
            A("战争外交", "War & diplomacy", "Войны и дипломатия"); A("法则更替", "World laws", "Законы мира"); A("神力施放", "Powers", "Силы бога");
            A("物种与最爱", "Species & favorites", "Виды и избранные"); A("神之编辑", "Divine edits", "Правки бога");
            A("群体教义", "Group creeds", "Учения групп"); A("灾变", "Disasters", "Катастрофы"); A("掉落物", "Drops", "Предметы");
            A("纪元与年总结", "Eras & annuals", "Эры и итоги года");
            A("本世界", "World", "Этот мир"); A("全局", "Global", "Глобально"); A("默认", "Default", "По умолчанию");
            A("世", "W", "М"); A("全", "G", "Г"); A("默", "D", "П");
            A("（点一下换）", "(click)", "(нажми)"); A("−", "−", "−"); A("＋", "+", "+");
            A("编年史管理：", "Chronicle management: ", "Управление хроникой: "); A("导出", "Export", "Экспорт");
            A("归档", "Archive", "Архив"); A("抹除 ", "Erase ", "Удалить "); A("（再点一次确认）", "(click again to confirm)", "(нажмите ещё раз для подтверждения)");
            A("立即刷写", "Flush now", "Записать сейчас"); A("打开目录", "Open folder", "Открыть папку");
            A("自检", "Self-check", "Самопроверка"); A("复位", "Reset", "Сброс"); A("导出清单", "Dump lists", "Вывести списки");

            // 设置项标签
            A("神力记录", "Power recording", "Запись сил"); A("阈值", "Threshold", "Порог"); A("全记", "All", "Все");
            A("未分类事件照录", "Record uncategorized", "Записывать без категории"); A("风味密度", "Flavor density", "Плотность деталей");
            A("低", "Low", "Низкая"); A("中", "Medium", "Средняя"); A("高", "High", "Высокая");
            A("收录：决定性战役", "Include: decisive battles", "Включать: решающие битвы");
            A("收录：物种灭绝", "Include: extinctions", "Включать: вымирания");
            A("收录：名人战绩", "Include: notable feats", "Включать: подвиги знаменитостей");
            A("收录：人口里程碑", "Include: population milestones", "Включать: рубежи населения");
            A("改名入史粒度", "Rename granularity", "Детализация переименований"); A("仅国号", "Kingdom only", "Только королевства");
            A("改名延迟一年确认", "Delay rename one year", "Подтверждать переименование через год");
            A("单位扫描间隔（秒）", "Unit scan interval (s)", "Интервал сканирования юнитов (с)");
            A("单位收录上限", "Unit cap", "Лимит юнитов");
            A("章节切法", "Chapter mode", "Разделение на главы"); A("纪元优先", "Era first", "Сначала эры");
            A("固定百年", "Fixed century", "Фиксированное столетие"); A("百年章长", "Chapter years", "Длина главы");
            A("纪元合卷阈值（年）", "Era merge threshold (y)", "Порог объединения эр (лет)");
            A("纪元拆卷阈值（年）", "Era split threshold (y)", "Порог разделения эр (лет)");
            A("千年索引", "Millennium index", "Индекс тысячелетий"); A("月精度", "Month precision", "Точность месяца");
            A("缺卷保留", "Keep gap notes", "Сохранять пропуски"); A("编年史目录", "Chronicle folder", "Папка хроники");
            A("导出格式", "Export format", "Формат экспорта"); A("自动保存", "Autosave", "Автосохранение");
            A("成卷", "On volume", "При создании тома"); A("定时", "Timed", "По таймеру"); A("退出", "On exit", "При выходе");
            A("定时间隔（秒）", "Interval (s)", "Интервал (с)"); A("备份保留（份）", "Backups kept", "Хранить копий");
            A("首次补录", "First backfill", "Первоначальное восстановление"); A("补录 ⟲ 标记", "Backfill ⟲ mark", "Метка ⟲ восстановления");
            A("终卷自动归档", "Auto-archive final volume", "Автоархив последнего тома"); A("编年史管理", "Chronicle management", "Управление хроникой");
            A("按钮", "Button", "Кнопка"); A("显示史钳", "Show chronicle", "Показывать летопись");
            A("卷末落款", "Volume sign-off", "Подпись в конце тома"); A("署名", "Signature", "Подпись");
            A("正文主题", "Text theme", "Тема текста"); A("素纸", "Plain paper", "Простая бумага"); A("夜读", "Night reading", "Ночное чтение");
            A("正文字体", "Body font", "Шрифт текста"); A("雅黑", "YaHei", "YaHei"); A("黑体", "HeiTi", "HeiTi");
            A("正文字号", "Font size", "Размер шрифта"); A("条目跳转地图", "Entry jumps to map", "Переход к записи на карте");
            A("神力死亡阈值", "Power death threshold", "Порог смертей от силы"); A("战争规模下限", "Min war size", "Мин. размер войны");
            A("风味占比上限（%）", "Flavor ratio cap (%)", "Лимит_detail (%)");
            A("日志校验间隔（秒）", "Log check interval (s)", "Интервал проверки журнала (с)");
            A("异步写盘", "Async writes", "Асинхронная запись"); A("同帧合并", "Same-frame merge", "Объединять в кадре");
            A("补录上限", "Backfill cap", "Лимит восстановления"); A("强同步 fsync", "Force fsync", "Принудительная синхронизация");
            A("WAL 滚切（MB）", "WAL rollover (MB)", "Ротация WAL (МБ)"); A("崩溃提示", "Crash notice", "Уведомление о сбое");
            A("调试日志", "Debug log", "Журнал отладки");

            // === 事件正文：王国 / 城市 / 王位 / 战争 ===
            A("立国。", "founded the kingdom.", "основал королевство."); A("立国", "founded", "основал");
            A("建城。", "founded a city.", "основал город."); A("建城", "founded a city", "основал город");
            A("继位。", "succeeded to the throne.", "вступил на престол."); A("即位。", "ascended the throne.", "взошёл на престол.");
            A("改称 ", "renamed to ", "переименовано в "); A("更名「", "renamed to \"", "переименовано в \"");
            A("立王室氏族 ", "established royal clan ", "основал королевский клан "); A("王室氏族改称 ", "royal clan renamed to ", "королевский клан переименован в ");
            A("亡。", "perished.", "погибло."); A("毁。", "was destroyed.", "был разрушен."); A("遇害。", "was assassinated.", "был убит.");
            A("遇弑。", "was regicides.", "был убит."); A("崩。", "collapsed.", "рухнуло."); A("绝。", "died out.", "вымерло.");
            A("叛。", "rebelled.", "восстало."); A("分裂。", "split apart.", "распалось."); A("弃都。", "abandoned the capital.", "покинуло столицу.");
            A("开战。", "declared war.", "объявило войну."); A("开战", "declared war", "объявило войну");
            A("罢兵言和。", "made peace.", "заключило мир."); A("罢兵言和", "made peace", "заключило мир");
            A("结盟。", "formed an alliance.", "заключило союз."); A("解盟。", "broke the alliance.", "расторгло союз.");
            A("宣战。", "declared war.", "объявило войну."); A("向世间宣战。", "declared war on the world.", "объявило войну всему миру.");
            A("向世间宣战", "declared war on the world", "объявило войну всему миру"); A("战起", "War began", "Война началась");
            A("战火止息", "War ceased", "Война прекратилась"); A("和议", "Peace treaty", "Мирный договор");

            // === 事件正文：法则 / 神力 / 纪元 ===
            A("法则更替：", "Law change: ", "Изменение закона: "); A("已开。", "enabled.", "включено."); A("已闭。", "disabled.", "выключено.");
            A("神力「", "Power \"", "Сила \""); A("」降于世间", "\" descended upon the world", "\" сошла на мир");
            A("施于世间", "bestowed upon the world", "ниспослано на мир"); A("降于世间", "descended upon the world", "сошло на мир");
            A("纪元更替，自此入", "The era changed; now entering ", "Эра сменилась; наступает ");
            A("此世初开，无国，无城，无人识字。", "The world begins: no kingdoms, no cities, no one can read.", "Мир только начался: нет королевств, нет городов, никто не умеет читать.");
            A("此前之事，唯存档中残存之记，已尽数补入，不足者留白。", "Earlier events were backfilled from what survived in the save; gaps left blank.", "Прошлые события восстановлены из того, что сохранилось в сейве; пропуски оставлены пустыми.");
            A("此前之事，无记可考，留白。", "Earlier events have no surviving record; left blank.", "Прошлые события не имеют сохранившихся записей; оставлено пустым.");
            A("年，无卷。史钳自第 ", " years with no volume. The Chronicle begins in Year ", " лет без тома. Летопись начинается с года ");
            A("年始录。", " onward.", "beyond."); A("年起，史钳于此世执笔。", " and the Chronicle begins writing here.", " и Летопись начинает здесь писать.");
            A("此卷所记，自第 ", "This volume records from Year ", "Этот том описывает с года "); A("此卷终。", "End of volume.", "Конец тома.");
            A("记。", " recorded.", " записано."); A("⟲ ", "(backfilled) ", "(восстановлено) ");

            // === 事件正文：灾变 ===
            A("天火降世，亡", "Heavenly fire rained down, killing ", "Небесный огонь обрушился, погибло ");
            A("火焚，亡", "Burned, killing ", "Сожжено, погибло "); A("瘟疫，亡", "Plague, killing ", "Чума, погибло ");
            A("神罚，亡", "Divine punishment, killing ", "Божья кара, погибло "); A("酸蚀，亡", "Acid, killing ", "Кислота, погибло ");
            A("重压，亡", "Crushed, killing ", "Раздавлено, погибло "); A("被噬，亡", "Devoured, killing ", "Съедено, погибло ");
            A("人。", " people.", " человек."); A("陨落，其亡也如核爆，天地为之震。", "fell; its death came like a nuclear blast, shaking heaven and earth.", "пал; его смерть была подобна ядерному взрыву и потрясла небо и землю.");
            A("灾「", "Disaster \"", "Бедствие \""); A("天降「", "A \"", "\" упало с неба");
            A("现身于此世。", "appeared in this world.", "появилось в этом мире."); A("死 ", " died: ", " погибло: ");

            // === 事件正文：神之编辑 ===
            A("神垂青 ", "The god favored ", "Бог отметил "); A("，标为最爱。", ", marked as favorite.", ", пометил как избранного.");
            A("失最爱之名。", "lost the favored status.", "потерял статус избранного."); A("神之所爱 ", "The god's favorite ", "Избранник бога ");
            A("亡故。", "passed away.", "умер."); A("神降身于 ", "The god possessed ", "Бог вселился в ");
            A("，亲驭之。", ", taking direct control.", ", управляя напрямую."); A("神离 ", "The god left ", "Бог покинул ");
            A("之身。", "'s body.", "."); A("神亲驭之 ", "The god's vessel ", "Сосуд бога ");
            A("神之目随 ", "The god's gaze follows ", "Взор бога следует за "); A("而行。", ".", ".");
            A("神赐名 ", "The god named ", "Бог дал имя "); A("神赋 ", "The god granted ", "Бог даровал ");
            A("之性。", " the trait.", " свойство."); A("之性", " the trait", " свойство");
            A("神收 ", "The god removed ", "Бог убрал "); A("神收回 ", "The god withdrew ", "Бог отозвал ");
            A("神改 ", "The god altered ", "Бог изменил "); A("神改写 ", "The god rewrote ", "Бог переписал ");
            A("神禁 ", "The god disabled ", "Бог запретил "); A("神许 ", "The god enabled ", "Бог разрешил ");
            A("神赐 ", "The god gave ", "Бог дал "); A("神之圣痕落于 ", "The divine stigma fell upon ", "Божественная метка пала на ");
            A("神之圣痕", "Divine stigma", "Божественная метка"); A("为仪", " as ritual", " как ритуал"); A("为教义", " as doctrine", " как учение");
            A("之术", " art", " искусство"); A("为「", " as \"", " как \""); A("，改其性分", ", altered its nature", ", изменил его природу");
            // 动态特质名结构词：名字保留原文，只翻「的XX」结构
            A("的血脉", "'s bloodline", " кровь"); A("的性情", "'s nature", " природу");
            A("的装束", "'s outfit", " наряд"); A("的技能", "'s skill", " навык");
            A("，授", ", granted ", ", даровал "); A("，收", ", removed ", ", убрал "); A("，废", ", disabled ", ", отключил ");
            A("，立", ", established ", ", основал "); A("，定", ", set ", ", установил "); A("，去", ", removed ", ", удалил ");
            A("，属 ", ", belonging to ", ", принадлежащий "); A("，命中 ", ", hit ", ", попал в "); A("，赋", ", granted ", ", даровал ");
            A("与 ", " and ", " и "); A("以", " with ", " с "); A("以「", " with \"", " с \"");
            A("现于世间。", "appeared in the world.", "появилось в мире."); A("」就此消散。", "\" thus vanished.", "\" тем самым исчезло.");
            A("立教", "founded a religion", "основал религию"); A("就此消散。", "thus vanished.", "таким образом исчезло.");
            A("某亚种", "a subspecies", "некий подвид"); A("无名者", "the nameless", "безымянный");

            // === 事件正文：社会关系模板 ===
            A("{0} 从 {1} 之俗。", "{0} adopted the customs of {1}.", "{0} перенял обычаи {1}.");
            A("{0} 入氏族 {1}。", "{0} joined clan {1}.", "{0} вступил в клан {1}.");
            A("{0} 出氏族 {1}。", "{0} left clan {1}.", "{0} вышел из клана {1}.");
            A("{0} 学会 {1}。", "{0} learned {1}.", "{0} выучил {1}.");
            A("{0} 弃 {1} 之俗。", "{0} abandoned the customs of {1}.", "{0} отверг обычаи {1}.");
            A("{0} 归 {1} 一族。", "{0} joined the family of {1}.", "{0} присоединился к роду {1}.");
            A("{0} 忘却 {1}。", "{0} forgot {1}.", "{0} забыл {1}.");
            A("{0} 改从 {1} 之俗。", "{0} changed to the customs of {1}.", "{0} сменил обычаи на {1}.");
            A("{0} 改宗 {1}。", "{0} converted to {1}.", "{0} перешёл в {1}.");
            A("{0} 改归 {1} 一族。", "{0} changed to the family of {1}.", "{0} перешёл в род {1}.");
            A("{0} 改说 {1}。", "{0} switched to speaking {1}.", "{0} перешёл на язык {1}.");
            A("{0} 皈依 {1}。", "{0} converted to {1}.", "{0} обратился в {1}.");
            A("{0} 离 {1} 一族。", "{0} left the family of {1}.", "{0} покинул род {1}.");
            A("{0} 脱离 {1}，不知所信。", "{0} left {1}, believing in nothing.", "{0} покинул {1} и остался без веры.");
            A("{0} 转入氏族 {1}。", "{0} transferred to clan {1}.", "{0} перешёл в клан {1}.");

            // === 掉落物 / 死因 id 显示名 ===
            A("反物质炸弹", "Antimatter Bomb", "Антиматериальная бомба"); A("蟹斯拉碎片", "Crabzilla Shard", "Осколок Крабзиллы");
            A("生命种子", "Seed of Life", "Семя жизни"); A("治愈之光", "Healing Light", "Свет исцеления");
            A("沉默咒", "Silence Spell", "Заклинание тишины"); A("魔法雨", "Magic Rain", "Волшебный дождь"); A("血雨", "Blood Rain", "Кровавый дождь");
            A("草籽", "Grass Seed", "Семена травы"); A("种子", "Seed", "Семя");
            A("雪", "Snow", "Снег"); A("火焰", "Fire", "Огонь"); A("酸液", "Acid", "Кислота"); A("水", "Water", "Вода");
            A("熔岩", "Lava", "Лава"); A("冰", "Ice", "Лёд"); A("闪电", "Lightning", "Молния");
            A("神圣洞察", "Divine Insight", "Божественное прозрение"); A("神圣加密", "Divine Cipher", "Божественный шифр");
            A("基因工程血液", "Engineered Blood", "Генно-инженерная кровь"); A("转基因生体", "Transgenic Being", "Трансгенное существо");
            A("雕刻族裔", "Carved Kin", "Высеченный род"); A("蟹斯拉", "Crabzilla", "Крабзилла");

            // === 状态 / 提示 ===
            A("记录中 · 已录 ", "Recording · ", "Запись · "); A("记录中 · ", "Recording · ", "Запись · ");
            A("条", " entries", " записей"); A("另起一线 · line_", "New line · line_", "Новая линия · line_");
            A("已归档 · ", "Archived · ", "В архиве · "); A("已抹除（可从 _discarded 找回）", "Erased (recoverable from _discarded)", "Удалено (восстановимо из _discarded)");
            A("已导出 · ", "Exported · ", "Экспортировано · ");
            A("上次异常中断，已恢复至第 ", "Previous crash; recovered to Year ", "Сбой в прошлый раз; восстановлено с года ");
            A("上次异常中断", "Previous crash", "Прошлый сбой"); A("等待世界载入…（地图=", "Waiting for world (map=", "Ожидание загрузки мира (карта=");
            A("进入地图后按 F9 打开编年史窗口（世界载入后也会自动弹一次）。", "Press F9 on the map to open the Chronicle (it also opens once on load).", "Нажмите F9 на карте, чтобы открыть Летопись (также открывается один раз при загрузке).");
            A("法则=", "Laws=", "Законы="); A("物种=", "Species=", "Виды="); A("条", " entries", " записей"); A("种", " species", " видов");
            A("爆炸亡累计=", "Explosion deaths=", "Смертей от взрывов="); A("神力钩=", "Power hooks=", "Крючки сил=");
            A("取不到", "unavailable", "недоступно"); A("异常=", "Error=", "Ошибка="); A("失败", "failed", "не удалось");

            // 长键优先：短键（如「年」「条」）不能先吃掉长词里的字
            _keys.Sort(delegate (string a, string b) { return b.Length.CompareTo(a.Length); });
        }

        /// <summary>导出时翻译整段文本（卷册 md / txt）。逐段走 T，保留换行。</summary>
        internal static string TranslateText(string s)
        {
            if (Current == Lang.Zh || string.IsNullOrEmpty(s)) return s;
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
