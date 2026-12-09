using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace Chroniclaw
{
    /// <summary>
    /// 与游戏内部之间唯一的通道：全部走反射，不硬编码字段名，
    /// 找不到就降级并记录原因（宁可少记，不可崩）。
    /// </summary>
    internal static class GameBridge
    {
        internal static bool Ready;
        internal static string Error = "";
        internal static readonly List<string> Notes = new List<string>();

        // 反射句柄
        static object _logInstance;
        static object _logOwner;          // 日志列表的持有者（MapBox 实例）
        static FieldInfo _logListField;
        static string _logOwnerName = "";
        static object _stats;
        static Type _msgType;

        static readonly Dictionary<string, MemberInfo> _msgMembers = new Dictionary<string, MemberInfo>();

        // 缓存
        internal static int LogCount = -1;
        internal static int Year = -1;
        internal static int Month = -1;
        internal static string WorldName = "";
        internal static string LifeDna = "";

        static Type FindType(string fullName)        {
            try
            {
                Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < asms.Length; i++)
                {
                    Type t = asms[i].GetType(fullName, false);
                    if (t != null) return t;
                }
            }
            catch (Exception e) { Error = "FindType " + fullName + ": " + e.Message; }
            return null;
        }

        static FieldInfo FindStaticField(Type t, string name)
        {
            return t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        }

        static object ReadMember(object obj, string name)
        {
            if (obj == null) return null;
            Type t = obj.GetType();
            MemberInfo mi = null;

            // 缓存键必须带类型：同名成员在不同类型里可能是完全不同的东西
            // （City 的 name 是 get_name()，PlayerOptionData 的 name 是字段），
            // 只按名字缓存会把前者套到后者身上，取到 null。
            string key = t.FullName + "|" + name;
            if (!_msgMembers.TryGetValue(key, out mi) || mi == null)
            {
                try
                {
                    // 顺序：属性 → 字段 → get_xxx 方法（游戏属性表被混淆剥掉，必须靠方法名兜底）
                    PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (p != null) mi = p;
                    else
                    {
                        FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (f != null) mi = f;
                        else
                        {
                            string cap = name.Length > 0 ? char.ToUpperInvariant(name[0]) + name.Substring(1) : name;
                            string[] cands = { "get_" + name, "get_" + cap, "Get" + cap, name };
                            for (int i = 0; i < cands.Length && mi == null; i++)
                            {
                                MethodInfo m = t.GetMethod(cands[i],
                                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
                                if (m != null) mi = m;
                            }
                        }
                    }
                }
                catch { mi = null; }
                _msgMembers[key] = mi;
            }
            if (mi == null) return null;
            try
            {
                PropertyInfo p = mi as PropertyInfo;
                if (p != null) return p.GetValue(obj, null);
                FieldInfo f = mi as FieldInfo;
                if (f != null) return f.GetValue(obj);
                MethodInfo m2 = mi as MethodInfo;
                if (m2 != null) return m2.Invoke(obj, null);
            }
            catch
            {
                // 缓存的成员可能因为类型不匹配而失效，清掉让下次重新解析
                _msgMembers.Remove(key);
            }
            return null;
        }

        /// <summary>从游戏本地化里取月份名（12 个），取不到则返回空串。</summary>
        static string[] _months;

        internal static string[] MonthNames()
        {
            if (_months != null) return _months;
            string[] arr = new string[12];
            try
            {
                // 游戏本地化有现成的中文月份：month_1=首春月 … month_12=暮冬月。
                // getText() 对这批键同样取不到（和法则 *_title 一个毛病），必须走 LocText 的字典兜底。
                for (int i = 0; i < 12; i++)
                    arr[i] = LocText("month_" + (i + 1));
            }
            catch { }
            // 全空说明本地化还没就绪（比如主菜单期），别把空表缓存住，下次再试
            if (!string.IsNullOrEmpty(arr[0])) _months = arr;
            return arr;
        }

        internal static object Get(object obj, string name)
        {
            return ReadMember(obj, name);
        }

        /// <summary>调用无参方法（属性表被混淆剥掉时靠这个取值）。</summary>
        internal static object Call(object obj, string method)
        {
            if (obj == null) return null;
            try
            {
                MethodInfo m = obj.GetType().GetMethod(method,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
                if (m == null) return null;
                return m.Invoke(obj, null);
            }
            catch { return null; }
        }

        /// <summary>读静态字段（MapBox.width/height 在 0.51.2 是 static，按实例读永远拿不到）。</summary>
        internal static int StaticInt(Type t, string name, int fallback = -1)
        {
            if (t == null) return fallback;
            try
            {
                FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (f == null) return fallback;
                object v = f.GetValue(null);
                return v == null ? fallback : Convert.ToInt32(v);
            }
            catch { return fallback; }
        }

        internal static bool StatsOk { get { return _stats != null; } }

        internal static Type FindTypePublic(string name) { return FindType(name); }

        // ---------- 游戏自带历史库（首次补录用） ----------
        // 0.51.2 实测：db.DBGetter.getWorldLogMessages() 是**静态方法**，内部从
        // map_stats.s3db 取最近 2000 条 WorldLogMessage（按 timestamp 倒序）。
        // 它带 asset_id / special1-3 / unit_id / kingdom_id / x / y / timestamp，
        // 比自己猜字段差分可靠得多。只在装 mod 首次补录时调一次，不进帧循环。
        static Type _dbGetterType;
        static MethodInfo _getWorldLogMessages;

        internal static IList GetWorldLogMessages()
        {
            try
            {
                if (_dbGetterType == null)
                {
                    _dbGetterType = FindType("db.DBGetter");
                    if (_dbGetterType != null)
                        _getWorldLogMessages = _dbGetterType.GetMethod("getWorldLogMessages",
                            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                            null, Type.EmptyTypes, null);
                    if (_getWorldLogMessages == null)
                        DebugLog("[Chroniclaw] 历史库读口 getWorldLogMessages 未找到");
                }
                if (_getWorldLogMessages == null) return null;
                object pool = _getWorldLogMessages.Invoke(null, null);
                // ListPool<T> 自己实现了 IList（显式实现），直接 cast 即可；
                // 万一版本变了，再退到它的 _items 数组。
                IList list = pool as IList;
                if (list != null) return list;
                if (pool != null)
                {
                    FieldInfo f = FindMemberField(pool.GetType(), "_items");
                    if (f != null) return SafeVal(f, pool) as IList;
                }
                return null;
            }
            catch (Exception e)
            {
                DebugLog("[Chroniclaw] 历史库读取失败: " + e.Message);
                return null;
            }
        }

        /// <summary>WorldLogMessage 的字段是自动属性，优先读 backing field（Property 常被 Beebyte 剥掉）。</summary>
        internal static object LogValue(object msg, string name)
        {
            if (msg == null) return null;
            object v = Get(msg, "<" + name + ">k__BackingField");
            if (v != null) return v;
            return Get(msg, name);
        }

        static void DebugLog(string s)
        {
            try { UnityEngine.Debug.Log(s); } catch { }
        }

        /// <summary>点条目跳地图：MoveCamera.instance.focusOn(new Vector3(x,y,0))。
        /// IL 实证 focusOn 会清跟随、把目标缩放设为 15，并把相机 transform 移到该点（保留 z）。
        /// 任何一步失败都只返回 false，不影响书页。</summary>
        internal static bool JumpMap(int x, int y)
        {
            if (x < 0 || y < 0) return false;
            try
            {
                Type t = FindType("MoveCamera");
                if (t == null) return false;
                FieldInfo fi = t.GetField("instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                object cam = fi == null ? null : fi.GetValue(null);
                if (cam == null) return false;
                MethodInfo m = t.GetMethod("focusOn", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                                           null, new[] { typeof(UnityEngine.Vector3) }, null);
                if (m == null) return false;
                m.Invoke(cam, new object[] { new UnityEngine.Vector3(x, y, 0f) });
                return true;
            }
            catch (Exception e)
            {
                DebugLog("[Chroniclaw] 跳地图失败: " + e.Message);
                return false;
            }
        }

        internal static string LogStr(object msg, string name)
        {
            object v = LogValue(msg, name);
            return v == null ? "" : v.ToString();
        }

        internal static int LogInt(object msg, string name, int fallback = 0)
        {
            object v = LogValue(msg, name);
            if (v == null) return fallback;
            try { return Convert.ToInt32(v); } catch { return fallback; }
        }

        internal static long LogLong(object msg, string name, long fallback = 0)
        {
            object v = LogValue(msg, name);
            if (v == null) return fallback;
            try { return Convert.ToInt64(v); } catch { return fallback; }
        }

        /// <summary>
        /// 资产的身份。注意：GodPower / WorldLawAsset 这类**没有 id 字段**，
        /// 身份存在 name 字段里（例如 "nuke"、"world_law_hunger"）。
        /// </summary>
        internal static string AssetId(object asset)
        {
            if (asset == null) return "";
            string id = Str(asset, "id", "");
            if (!string.IsNullOrEmpty(id)) return id;
            id = Str(asset, "name", "");
            if (!string.IsNullOrEmpty(id)) return id;
            object v = Call(asset, "getID");
            return v == null ? "" : v.ToString();
        }

        /// <summary>资产显示名：本地化优先，退 id。</summary>
        internal static string AssetName(object asset)
        {
            if (asset == null) return "";
            string s = "";
            object v = Call(asset, "getTranslatedName");
            if (v != null && !string.IsNullOrEmpty(v.ToString())) s = v.ToString();
            if (string.IsNullOrEmpty(s))
            {
                v = Call(asset, "getLocalizedName");
                if (v != null && !string.IsNullOrEmpty(v.ToString())) s = v.ToString();
            }
            if (string.IsNullOrEmpty(s))
            {
                string id = AssetId(asset);
                object loc = Call(asset, "getLocaleID");
                string key = loc == null ? "" : loc.ToString();
                if (!string.IsNullOrEmpty(key)) s = LocText(key);
                if (string.IsNullOrEmpty(s) && !string.IsNullOrEmpty(id)) s = LocText(id);
                if (string.IsNullOrEmpty(s)) s = id;
            }
            return s;
        }

        /// <summary>当前纪元 id（如 hope / dark / chaos），取不到返回空串。</summary>
        internal static string EraId()
        {
            return _stats == null ? "" : Str(_stats, "world_age_id", "");
        }

        static readonly Dictionary<string, string> _eraNames = new Dictionary<string, string>();

        /// <summary>纪元显示名：优先本地化，其次资产英文名，最后退回 id。</summary>
        internal static string EraName()
        {
            string id = EraId();
            if (string.IsNullOrEmpty(id)) return "";

            string cached;
            if (_eraNames.TryGetValue(id, out cached)) return cached;

            string name = "";
            try
            {
                // MapBox.era_manager → getCurrentAge() → WorldAgeAsset
                object box = MapBox();
                object mgr = box != null ? Get(box, "era_manager") : null;
                object age = mgr != null ? Call(mgr, "getCurrentAge") : null;
                if (age != null)
                {
                    object locId = Call(age, "getLocaleID");
                    if (locId != null)
                    {
                        string key = locId.ToString();
                        string t = LocText(key);
                        if (!string.IsNullOrEmpty(t)) name = t;
                    }
                    if (string.IsNullOrEmpty(name))
                    {
                        string en = Str(age, "english_name", "");
                        if (!string.IsNullOrEmpty(en)) name = en;
                    }
                }
            }
            catch { }

            if (string.IsNullOrEmpty(name)) name = id;
            _eraNames[id] = name;
            return name;
        }

        /// <summary>
        /// 按 id 取特质资产的显示名。群体的 `data.saved_traits` 只存 id（List&lt;string&gt;），
        /// 拿不到对象就没法 AssetName；这里按 6 个特质库反查（Unity 进程内类型都已加载，能成）。
        /// 取不到就原样返回 id，至少不会写出空白。
        /// </summary>
        static readonly Dictionary<string, string> _traitName = new Dictionary<string, string>();
        static readonly string[] TraitLibraries =
        {
            "traits", "culture_traits", "religion_traits", "language_traits", "clan_traits",
            "subspecies_traits", "kingdoms_traits"
        };

        internal static string TraitNameById(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            string cached;
            if (_traitName.TryGetValue(id, out cached)) return cached;

            string name = "";
            Type am = FindType("AssetManager");
            if (am != null)
            {
                for (int i = 0; i < TraitLibraries.Length && string.IsNullOrEmpty(name); i++)
                {
                    try
                    {
                        FieldInfo f = am.GetField(TraitLibraries[i], BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                        if (f == null) continue;
                        object lib = f.GetValue(null);
                        if (lib == null) continue;

                        object asset = null;
                        FieldInfo dict = lib.GetType().GetField("dict", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (dict != null)
                        {
                            IDictionary d = dict.GetValue(lib) as IDictionary;
                            if (d != null && d.Contains(id)) asset = d[id];
                        }
                        if (asset == null)
                        {
                            MethodInfo get = lib.GetType().GetMethod("get",
                                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[] { typeof(string) }, null);
                            if (get != null) asset = get.Invoke(lib, new object[] { id });
                        }
                        if (asset != null) name = AssetName(asset);
                    }
                    catch { }
                }
            }
            // 资产库取不到就翻本地化表：特质的名字键通常就是 id 本身（religion_trait_divine_insight 等）
            if (string.IsNullOrEmpty(name) || name == id)
            {
                string loc = LocText(id);
                if (!string.IsNullOrEmpty(loc) && loc != id && loc.IndexOf("MISSING", StringComparison.Ordinal) < 0) name = loc;
            }
            if (string.IsNullOrEmpty(name) || name == id) name = id;
            name = FixMojibake(name);
            _traitName[id] = name;
            return name;
        }

        internal static string LocText(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            try
            {
                Type tLoc = FindType("LocalizedTextManager");
                if (tLoc == null) return "";
                FieldInfo fInst = tLoc.GetField("instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                object loc = fInst != null ? fInst.GetValue(null) : null;
                if (loc == null) return "";
                MethodInfo m = loc.GetType().GetMethod("getText",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[] { typeof(string) }, null);
                if (m != null)
                {
                    string v = m.Invoke(loc, new object[] { key }) as string;
                    if (!string.IsNullOrEmpty(v) && !v.Contains("MISSING") && v != key) return v;
                }
                // getText 对某些键（尤其世界法则的 *_title）取不到，直接翻它手上的字典：
                // LocalizedTextManager 实例里有一张 string→中文 的 IDictionary，键与游戏里一致。
                foreach (FieldInfo f in SafeFields(loc.GetType()))
                {
                    IDictionary d = f.GetValue(loc) as IDictionary;
                    if (d == null) continue;
                    try
                    {
                        object vv = d[key];
                        string s = vv == null ? "" : vv.ToString();
                        if (!string.IsNullOrEmpty(s) && s != key && !s.Contains("MISSING")) return s;
                    }
                    catch { }
                }
                return "";
            }
            catch { return ""; }
        }

        /// <summary>地图是否已装载（主菜单上为 false）。</summary>
        internal static bool MapOk { get { return MapBox() != null; } }

        internal static string Str(object obj, string name, string fallback = "")
        {
            object v = ReadMember(obj, name);
            return v == null ? fallback : v.ToString();
        }

        internal static int Int(object obj, string name, int fallback = -1)
        {
            object v = ReadMember(obj, name);
            if (v == null) return fallback;
            try { return Convert.ToInt32(v); } catch { return fallback; }
        }

        // ---------- 深读：社会字段在 XxxData 上，包装对象只有 king/cities/count ----------
        // 0.51.2 实测：Kingdom 包装对象（混淆名）直接读 `id_religion` / `royal_clan_id` 取不到，
        // 它们挂在 `data`（KingdomData）里；城市同理（CityData）。旧代码只读包装对象，
        // 结果神鉴里「国教 / 文化 / 语言 / 王室氏族」全是空的。这里补一层「包装 → data」。
        static readonly Dictionary<Type, FieldInfo> _dataFi = new Dictionary<Type, FieldInfo>();
        static readonly HashSet<Type> _noData = new HashSet<Type>();

        internal static object DataOf(object obj)
        {
            if (obj == null) return null;
            Type t = obj.GetType();
            FieldInfo f;
            if (_dataFi.TryGetValue(t, out f))
            {
                try { return f == null ? null : f.GetValue(obj); } catch { return null; }
            }
            if (_noData.Contains(t)) return null;
            try
            {
                // 常见名先试（data / _data），再按运行时类型名含 "Data" 精确定位
                Type cur = t;
                while (cur != null && cur != typeof(object) && f == null)
                {
                    FieldInfo[] fs = SafeFields(cur);
                    for (int i = 0; i < fs.Length; i++)
                    {
                        string n = fs[i].Name;
                        if (n == "data" || n == "_data") { f = fs[i]; break; }
                    }
                    cur = cur.BaseType;
                }
                if (f == null)
                {
                    FieldInfo cand = null;
                    int hits = 0;
                    cur = t;
                    while (cur != null && cur != typeof(object) && hits < 2)
                    {
                        FieldInfo[] fs = SafeFields(cur);
                        for (int i = 0; i < fs.Length; i++)
                        {
                            if (fs[i].FieldType.IsValueType || fs[i].FieldType == typeof(string)) continue;
                            if (fs[i].FieldType.Name.IndexOf("Data", StringComparison.Ordinal) < 0) continue;
                            cand = fs[i]; hits++;
                        }
                        cur = cur.BaseType;
                    }
                    if (hits == 1) f = cand;
                }
            }
            catch { f = null; }
            if (f == null) { _noData.Add(t); return null; }
            _dataFi[t] = f;
            try { return f.GetValue(obj); } catch { return null; }
        }

        /// <summary>先读对象自身，读不到再读它的 Data（包装对象上的 id_* 全在这条路上）。</summary>
        internal static object Deep(object obj, string name)
        {
            object v = ReadMember(obj, name);
            if (v != null) return v;
            object d = DataOf(obj);
            if (d == null || ReferenceEquals(d, obj)) return null;
            return ReadMember(d, name);
        }

        internal static int DeepInt(object obj, string name, int fallback = -1)
        {
            object v = Deep(obj, name);
            if (v == null) return fallback;
            try { return Convert.ToInt32(v); } catch { return fallback; }
        }

        internal static string DeepStr(object obj, string name, string fallback = "")
        {
            object v = Deep(obj, name);
            return v == null ? fallback : v.ToString();
        }

        // ⚠ 不能在静态字段初始化器里调 Encoding.GetEncoding(936)：本机运行环境会抛
        // 「不支持该代码页」，异常发生在 GameBridge 的静态构造里 → TypeInitializationException
        // → 整个 GameBridge 类型废掉，mod 直接不出界面（2026-12-08 踩过，已改惰性）。
        static Encoding _gbk;
        static bool _gbkTried;
        static Encoding GbkEncoding()
        {
            if (_gbkTried) return _gbk;
            _gbkTried = true;
            try { _gbk = Encoding.GetEncoding(936); }
            catch
            {
                try { _gbk = Encoding.GetEncoding("GBK"); }
                catch
                {
                    // Unity 运行环境可能没带 936 代码页；中文 Windows 的 ANSI 就是 936。
                    // 若 Default 不是 936，还原出来的串等于原串，FixMojibake 会原样返回，不会改坏东西。
                    try { _gbk = Encoding.Default; } catch { _gbk = null; }
                }
            }
            return _gbk;
        }

        /// <summary>像乱码吗（UTF-8 被当 GBK 读的痕迹）。游戏运行时没有 936 代码页，
        /// 有些串还原不回来，那就不显示——宁可不写，也不要满屏「榄斿コ琛€」。</summary>
        internal static bool IsGarbled(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length < 2) return false;
            return s.IndexOf('€') >= 0 || s.IndexOf('鈥') >= 0 ||
                   s.IndexOf('銆') >= 0 || s.IndexOf('锛') >= 0 ||
                   s.IndexOf('鑴') >= 0 || s.IndexOf('斿') >= 0;
        }

        internal static string FixMojibake(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length < 2) return s;
            if (!IsGarbled(s)) return s;
            try
            {
                Encoding gbk = GbkEncoding();
                if (gbk == null) return s;
                byte[] b = gbk.GetBytes(s);
                string t = new UTF8Encoding(false, true).GetString(b);
                if (!string.IsNullOrEmpty(t) && t != s) return t;
            }
            catch { }
            return s;
        }

        /// <summary>读布尔成员（字段 / get_xxx / 0-1 数值都容错）。取不到按 fallback。</summary>
        internal static bool Bool(object obj, string name, bool fallback = false)
        {
            object v = ReadMember(obj, name);
            if (v == null) return fallback;
            if (v is bool) return (bool)v;
            try { return Convert.ToInt32(v) != 0; } catch { return fallback; }
        }

        /// <summary>
        /// 是不是「真王国」（会写进史书的那种）。
        /// 参考 mod「Chronicle」用的 pKingdom.isCiv()/isNeutral() 在本版游戏里**不存在**
        /// （probe 实测：isCiv 只挂在 Building 上，isNeutral 全库没有），所以改看王国资产字段：
        ///   KingdomAsset.civ / nomads / neutral / mobs / nature / abandoned
        /// 语义等价于「文明 且 非中立」：人类/精灵/兽人/矮人 = civ；
        /// 隐藏的中立国（无主城市挂靠处）、野兽群、自然势力都不入史。
        /// 拿不到资产时按「是」处理，宁可多记也不静默吞掉真事件。
        /// </summary>
        internal static bool IsRealm(object kingdom)
        {
            if (kingdom == null) return false;

            object asset = Call(kingdom, "getAsset");
            if (asset == null) asset = Get(kingdom, "asset");
            if (asset != null)
            {
                if (!Bool(asset, "civ", true)) return false;
                if (Bool(asset, "neutral", false)) return false;
                if (Bool(asset, "mobs", false)) return false;
                if (Bool(asset, "nature", false)) return false;
                if (Bool(asset, "abandoned", false)) return false;
            }

            // 少数版本确实有这两个方法，留着兜底（本版取不到不会误杀）
            if (!Bool(kingdom, "isAlive", true)) return false;
            if (Bool(kingdom, "isNeutral", false)) return false;
            return true;
        }

        // ---------- 初始化 ----------

        internal static void Init()
        {
            Ready = false;
            Error = "";
            Notes.Clear();
            _logOwner = null;
            _logListField = null;
            _logOwnerName = "";
            _logInstance = null;
            _stats = null;

            try
            {
                Type tWorldLog = FindType("WorldLog");
                _msgType = FindType("WorldLogMessage");
                if (_msgType == null) Notes.Add("找不到 WorldLogMessage 类型。");

                if (tWorldLog != null)
                {
                    FieldInfo fInst = FindStaticField(tWorldLog, "instance");
                    if (fInst != null) _logInstance = fInst.GetValue(null);
                }

                ResolveLogList();
                if (_logListField == null)
                    Notes.Add("未找到日志容器：只统计计数，不抓条目。已找到的容器名=" + _logOwnerName);

                _stats = ResolveStats();
                if (_stats == null) Notes.Add("未取得 MapStats 实例，年份/世界名不可用。");

                Refresh();
                // v0.2 走世界状态差分：只要 MapBox 与 MapStats 可读就算就绪，
                // 不再要求日志列表（那个容器在游戏里抓不到）。
                Ready = _stats != null && MapBox() != null;
                if (!Ready && _stats == null) Notes.Add("MapStats 不可读，无法记录。");
            }
            catch (Exception e)
            {
                Error = "Init: " + e.GetType().Name + " " + e.Message;
            }
        }

        /// <summary>
        /// 日志容器实测在 MapBox 实例的 _world_log 上（不是 WorldLog.instance）。
        /// 三条路径依次试，最后兜底扫一遍所有含 WorldLog 的类型。
        /// </summary>
        static void ResolveLogList()
        {
            // 1) MapBox.instance._world_log（实测字段名，最稳）
            object box = ResolveMapBox();
            if (box != null)
            {
                FieldInfo named = box.GetType().GetField("_world_log",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (named != null && TakeIfList(box, named, "MapBox._world_log")) return;

                FieldInfo f = FindListFieldOn(box.GetType());
                if (f != null && TakeIfList(box, f, "MapBox." + f.Name)) return;
                Notes.Add("MapBox 存在，但未找到列表字段。");
            }
            else Notes.Add("MapBox.instance 取不到。");

            // 2) WorldLog.instance 自身及其基类
            if (_logInstance != null)
            {
                FieldInfo f = FindListFieldOn(_logInstance.GetType());
                if (f != null && TakeIfList(_logInstance, f, "WorldLog." + f.Name)) return;
            }

            // 3) 兜底：所有名字含 WorldLog 的类型里的静态 IList
            try
            {
                Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                for (int a = 0; a < asms.Length; a++)
                {
                    Type[] ts;
                    try { ts = asms[a].GetTypes(); } catch { continue; }
                    for (int i = 0; i < ts.Length; i++)
                    {
                        Type t = ts[i];
                        if (t.Name.IndexOf("WorldLog", StringComparison.Ordinal) < 0) continue;
                        FieldInfo[] fs = SafeFields(t, true);
                        for (int j = 0; j < fs.Length; j++)
                        {
                            if (!typeof(IList).IsAssignableFrom(fs[j].FieldType)) continue;
                            object owner = fs[j].GetValue(null);
                            if (owner == null) continue;
                            if (TakeIfList(owner, null, t.Name + "." + fs[j].Name + "(static)")) return;
                        }
                    }
                }
            }
            catch (Exception e) { Notes.Add("兜底扫描失败: " + e.Message); }
        }

        static bool TakeIfList(object owner, FieldInfo f, string label)
        {
            try
            {
                object listObj = f != null ? f.GetValue(owner) : owner;
                IList list = listObj as IList;
                if (list == null) return false;
                _logOwner = owner;
                _logListField = f;
                _logOwnerName = label;
                Notes.Add("日志容器: " + label + " (" + list.Count + " 条)");
                return true;
            }
            catch { return false; }
        }

        static object ResolveMapBox()
        {
            Type t = FindType("MapBox");
            if (t == null) return null;
            try
            {
                FieldInfo f = t.GetField("instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (f != null) return f.GetValue(null);
                PropertyInfo p = t.GetProperty("instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (p != null) return p.GetValue(null, null);
            }
            catch { }
            return null;
        }

        static FieldInfo FindListFieldOn(Type t, bool anyList = false)
        {
            while (t != null)
            {
                FieldInfo[] fs = SafeFields(t);
                for (int i = 0; i < fs.Length; i++)
                {
                    FieldInfo f = fs[i];
                    if (!typeof(IList).IsAssignableFrom(f.FieldType)) continue;
                    Type elem = f.FieldType.IsArray ? f.FieldType.GetElementType() : FirstGenericArg(f.FieldType);
                    if (elem != null && elem.Name.IndexOf("WorldLogMessage", StringComparison.Ordinal) >= 0)
                        return f;
                }
                t = t.BaseType;
            }
            return null;
        }

        static Type FirstGenericArg(Type t)
        {
            try
            {
                Type[] args = t.GetGenericArguments();
                if (args.Length > 0) return args[0];
            }
            catch { }
            return null;
        }

        static object ResolveStats()
        {
            try
            {
                // 1) MapBox.map_stats（静态）
                Type tBox = FindType("MapBox");
                if (tBox != null)
                {
                    FieldInfo[] fs = SafeFields(tBox, true);
                    for (int i = 0; i < fs.Length; i++)
                    {
                        if (fs[i].FieldType.Name.IndexOf("MapStats", StringComparison.Ordinal) >= 0)
                        {
                            object v = fs[i].GetValue(null);
                            if (v != null) { Notes.Add("MapStats via MapBox." + fs[i].Name); return v; }
                        }
                    }
                    // 2) MapBox 实例字段（box 由 MapBox() 统一解析，instance 是字段不是属性）
                    object box = MapBox();
                    if (box != null)
                    {
                        Type bt = box.GetType();
                        while (bt != null)
                        {
                            FieldInfo[] fs2 = SafeFields(bt);
                            for (int i = 0; i < fs2.Length; i++)
                            {
                                if (fs2[i].FieldType.Name.IndexOf("MapStats", StringComparison.Ordinal) >= 0)
                                {
                                    object v = fs2[i].GetValue(box);
                                    if (v != null) { Notes.Add("MapStats via MapBox(inst)." + fs2[i].Name); return v; }
                                }
                            }
                            bt = bt.BaseType;
                        }
                    }
                }

                // 3) World.world.map_stats
                Type tWorld = FindType("World");
                if (tWorld != null)
                {
                    PropertyInfo pw = tWorld.GetProperty("world", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    object w = pw != null ? pw.GetValue(null, null) : null;
                    if (w != null)
                    {
                        object v = ReadMember(w, "map_stats") ?? ReadMember(w, "stats");
                        if (v != null) { Notes.Add("MapStats via World.world"); return v; }
                    }
                }
            }
            catch (Exception e) { Notes.Add("ResolveStats: " + e.Message); }
            return null;
        }

        // ---------- 世界集合（差分用，走 publicized 程序集的公开成员） ----------

        static object _mapBox;

        internal static object MapBox()
        {
            if (_mapBox == null) _mapBox = ResolveMapBox();
            return _mapBox;
        }

        /// <summary>
        /// 按名字取 MapBox 上的集合（kingdoms / cities / wars ...）。
        /// 依次尝试：同名字段（实例/静态）→ 同名属性 → 按元素类型名兜底。
        /// </summary>
        internal static IList GetList(string field, string elemName = null)
        {
            object box = MapBox();
            if (box == null) { NoteOnce("MapBox 取不到，集合无法读取"); return null; }
            Type t = box.GetType();

            FieldInfo f = FindMemberField(t, field);
            if (f != null)
            {
                IList l = ToIList(SafeVal(f, box));
                if (l != null) return l;
            }

            PropertyInfo p = FindMemberProp(t, field);
            if (p != null)
            {
                try
                {
                    IList l = ToIList(p.GetValue(box, null));
                    if (l != null) return l;
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(elemName))
            {
                Type cur = t;
                while (cur != null)
                {
                    FieldInfo[] fs = SafeFields(cur, InstFlags | BindingFlags.Static);
                    for (int i = 0; i < fs.Length; i++)
                    {
                        if (!typeof(IList).IsAssignableFrom(fs[i].FieldType)) continue;
                        Type el = FirstGenericArg(fs[i].FieldType);
                        if (el != null && el.Name == elemName)
                        {
                            IList l = SafeVal(fs[i], box) as IList;
                            if (l != null) { NoteOnce(field + " 按类型兜底命中: " + fs[i].Name); return l; }
                        }
                    }
                    cur = cur.BaseType;
                }
            }

            NoteOnce(field + " 取不到");
            return null;
        }

        /// <summary>
        /// 游戏里 MapBox.kingdoms 是 KingdomManager，真正的东西在它的 list 字段里。
        /// 这里把「管理器」或「列表」统一扒成 IList。
        /// </summary>
        static IList ToIList(object v)
        {
            if (v == null) return null;
            IList direct = v as IList;
            if (direct != null) return direct;

            Type t = v.GetType();

            FieldInfo lf = FindMemberField(t, "list");
            if (lf != null)
            {
                IList l = SafeVal(lf, v) as IList;
                if (l != null) return l;
            }

            PropertyInfo lp = FindMemberProp(t, "list");
            if (lp != null)
            {
                try { IList l = lp.GetValue(v, null) as IList; if (l != null) return l; }
                catch { }
            }

            // 兜底：任意 IList 字段（管理器一般只有一个真正的列表）
            Type cur = t;
            while (cur != null)
            {
                FieldInfo[] fs = SafeFields(cur);
                for (int i = 0; i < fs.Length; i++)
                {
                    if (!typeof(IList).IsAssignableFrom(fs[i].FieldType)) continue;
                    IList l = SafeVal(fs[i], v) as IList;
                    if (l != null) return l;
                }
                cur = cur.BaseType;
            }
            return null;
        }

        /// <summary>安全字段表：Beebyte 混淆下，只要有一个字段的类型加载失败，`GetFields()` 就会整体抛
        /// `TypeLoadException` —— 一抛整段兜底就静默失效（曾导致单位列表/掉落物列表取不到）。
        /// 失败时退化成逐基类 `DeclaredOnly` 重取，跳过取不出来的字段。</summary>
        internal const BindingFlags InstFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        internal static FieldInfo[] SafeFields(Type t) { return SafeFields(t, InstFlags); }

        /// <summary>staticToo = 只取**静态**字段（等价于 Public|NonPublic|Static）。</summary>
        internal static FieldInfo[] SafeFields(Type t, bool staticToo)
        {
            return SafeFields(t, BindingFlags.Public | BindingFlags.NonPublic |
                                 (staticToo ? BindingFlags.Static : BindingFlags.Instance));
        }

        internal static FieldInfo[] SafeFields(Type t, BindingFlags fl)
        {
            if (t == null) return new FieldInfo[0];
            try { return t.GetFields(fl); }
            catch { }
            List<FieldInfo> ok = new List<FieldInfo>();
            Type cur = t;
            while (cur != null && cur != typeof(object))
            {
                try
                {
                    foreach (FieldInfo f in cur.GetFields(fl | BindingFlags.DeclaredOnly))
                    {
                        try { string ignore = f.FieldType.Name; ok.Add(f); } catch { }
                    }
                }
                catch { }
                cur = cur.BaseType;
            }
            return ok.ToArray();
        }

        static object SafeVal(FieldInfo f, object box)
        {
            try { return f.GetValue(f.IsStatic ? null : box); } catch { return null; }
        }

        static FieldInfo FindMemberField(Type t, string name)
        {
            while (t != null)
            {
                FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
                if (f != null) return f;
                t = t.BaseType;
            }
            return null;
        }

        static PropertyInfo FindMemberProp(Type t, string name)
        {
            while (t != null)
            {
                PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
                if (p != null) return p;
                t = t.BaseType;
            }
            return null;
        }

        static void NoteOnce(string s)
        {
            if (!Notes.Contains(s)) Notes.Add(s);
        }

        internal static string Diagnostics()
        {
            StringBuilder sb = new StringBuilder();
            object box = MapBox();
            sb.Append("MapBox=").Append(box == null ? "无" : box.GetType().Name);
            string[] names = { "kingdoms", "cities", "wars" };
            string[] elems = { "Kingdom", "City", "War" };
            for (int i = 0; i < names.Length; i++)
            {
                IList l = GetList(names[i], elems[i]);
                sb.Append(" · ").Append(names[i]).Append("=").Append(l == null ? "取不到" : l.Count.ToString());
            }
            return sb.ToString();
        }

        internal static int StatInt(string field, int fallback = 0)
        {
            return _stats == null ? fallback : Int(_stats, field, fallback);
        }

        /// <summary>
        /// 读 MapStats 的**自动属性**计数（deaths_explosion 这类真实成员是
        /// get_deaths_explosion() 或 &lt;deaths_explosion&gt;k__BackingField）。
        /// </summary>
        internal static int StatAuto(string name, int fallback = 0)
        {
            if (_stats == null) return fallback;
            object v = Call(_stats, "get_" + name);
            if (v == null) v = ReadMember(_stats, "<" + name + ">k__BackingField");
            if (v == null) v = ReadMember(_stats, name);
            if (v == null) return fallback;
            try { return Convert.ToInt32(v); } catch { return fallback; }
        }

        static bool HasId(object o)
        {
            if (o == null) return false;
            try { return !string.IsNullOrEmpty(Str(o, "id", "")); } catch { return false; }
        }

        /// <summary>掉落物列表：MapBox.drop_manager 的 _drops（炸弹、陨石、水雷等）。</summary>
        internal static IList GetDropList()
        {
            try
            {
                object box = MapBox();
                if (box == null) return null;
                object mgr = Get(box, "drop_manager");
                if (mgr == null) return null;

                FieldInfo f = FindMemberField(mgr.GetType(), "_drops");
                if (f != null)
                {
                    IList l = f.GetValue(mgr) as IList;
                    if (l != null) return l;
                }
                Type cur = mgr.GetType();
                while (cur != null)
                {
                    FieldInfo[] fs = SafeFields(cur);
                    for (int i = 0; i < fs.Length; i++)
                    {
                        if (!typeof(IList).IsAssignableFrom(fs[i].FieldType)) continue;
                        Type el = FirstGenericArg(fs[i].FieldType);
                        if (el == null || el.Name.IndexOf("Drop", StringComparison.Ordinal) < 0) continue;
                        IList l = fs[i].GetValue(mgr) as IList;
                        if (l != null) return l;
                    }
                    cur = cur.BaseType;
                }
            }
            catch (Exception e) { Notes.Add("GetDropList: " + e.Message); }
            return null;
        }

        /// <summary>单位列表：MapBox.units 是 ActorManager，真正列表在 units_only_alive。</summary>
        internal static IList GetUnitList()
        {
            try
            {
                object box = MapBox();
                if (box == null) return null;
                object mgr = Get(box, "units");
                if (mgr == null) return null;

                string[] fields = { "units_only_alive", "units_only_wild", "units_only_civ" };
                for (int i = 0; i < fields.Length; i++)
                {
                    FieldInfo f = FindMemberField(mgr.GetType(), fields[i]);
                    if (f == null) continue;
                    IList l = f.GetValue(mgr) as IList;
                    if (l != null && l.Count > 0) return l;
                }
                // 兜底：管理器里任一 List<Actor>
                Type cur = mgr.GetType();
                while (cur != null)
                {
                    FieldInfo[] fs = SafeFields(cur);
                    for (int i = 0; i < fs.Length; i++)
                    {
                        if (!typeof(IList).IsAssignableFrom(fs[i].FieldType)) continue;
                        Type el = FirstGenericArg(fs[i].FieldType);
                        if (el == null || el.Name != "Actor") continue;
                        IList l = fs[i].GetValue(mgr) as IList;
                        if (l != null && l.Count > 0) return l;
                    }
                    cur = cur.BaseType;
                }
            }
            catch (Exception e) { Notes.Add("GetUnitList: " + e.Message); }
            return null;
        }

        /// <summary>世界法则集合：list 为空时改取 dict 的值。</summary>
        internal static IList GetLawList()        {
            try
            {
                object box = MapBox();
                if (box == null) return null;
                object laws = Get(box, "world_laws");
                if (laws == null) return null;

                IList l = Get(laws, "list") as IList;
                if (l != null && l.Count > 0) return l;

                object dict = Get(laws, "dict");
                IDictionary d = dict as IDictionary;
                if (d != null)
                {
                    // dict 可能是 <资产, bool> 或 <string, 资产>，按「谁有 id 谁是资产」取
                    List<object> vals = new List<object>();
                    foreach (DictionaryEntry e in d)
                    {
                        object asset = HasId(e.Key) ? e.Key : (HasId(e.Value) ? e.Value : null);
                        if (asset != null) vals.Add(asset);
                    }
                    if (vals.Count > 0) return vals;
                }
                return l;
            }
            catch { return null; }
        }

        // ---------- 刷新 ----------

        internal static void Refresh()
        {
            // 每次刷新都重绑当前地图的 MapStats：
            // 主菜单阶段解析到的那份是旧对象，世界一换，年份就永远停在 0。
            RebindStats();

            if (_stats != null)
            {
                // history_current_year 是「历史系统」的年份：世界里没有智慧生物时它永远 -1（历史系统不跑），
                // 而 UI 显示的年份走 _last_year。取两者较大值，两边谁活着用谁。
                int hy = Int(_stats, "history_current_year", -1);
                int ly = Int(_stats, "_last_year", -1);
                Year = hy >= ly ? hy : ly;
                Month = Int(_stats, "_last_month", Month);
                string n = Str(_stats, "name", null);
                if (!string.IsNullOrEmpty(n)) WorldName = n;
                object dna = ReadMember(_stats, "life_dna");
                if (dna != null) LifeDna = dna.ToString();
            }
            LogCount = ReadLogCount();
        }

        static void RebindStats()
        {
            try
            {
                object box = MapBox();
                if (box == null) return;
                Type t = box.GetType();
                while (t != null)
                {
                    FieldInfo f = t.GetField("map_stats", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (f != null)
                    {
                        object v = f.GetValue(box);
                        if (v != null && !ReferenceEquals(v, _stats))
                        {
                            _stats = v;
                            NoteOnce("MapStats 重绑到当前地图");
                        }
                        return;
                    }
                    t = t.BaseType;
                }
            }
            catch { }
        }

        static int ReadLogCount()
        {
            try
            {
                IList list = ReadLogList();
                return list == null ? -1 : list.Count;
            }
            catch { return -1; }
        }

        static IList ReadLogList()
        {
            try
            {
                if (_logListField == null || _logOwner == null) return null;
                return _logListField.GetValue(_logOwner) as IList;
            }
            catch { return null; }
        }

        internal static object GetLogAt(int index)
        {
            IList l = ReadLogList();
            if (l == null || index < 0 || index >= l.Count) return null;
            return l[index];
        }

        /// <summary>一条日志的稳定签名，用于去重。</summary>
        internal static string Signature(object msg)
        {
            if (msg == null) return "";
            return Str(msg, "asset_id") + "|" + Str(msg, "timestamp") + "|" +
                   Str(msg, "unit_id") + "|" + Str(msg, "kingdom_id") + "|" +
                   Str(msg, "special1") + "|" + Str(msg, "special2");
        }

        internal static string SelfCheckReport()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.AppendLine("Chroniclaw 自检 · " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("就绪: " + Ready);
            if (!string.IsNullOrEmpty(Error)) sb.AppendLine("错误: " + Error);
            sb.AppendLine("世界名: " + (string.IsNullOrEmpty(WorldName) ? "(未知)" : WorldName));
            sb.AppendLine("life_dna: " + (string.IsNullOrEmpty(LifeDna) ? "(未知)" : LifeDna));
            sb.AppendLine("年份: " + Year + " / 月: " + Month);
            sb.AppendLine("日志条数: " + LogCount);
            sb.AppendLine("日志容器: " + (string.IsNullOrEmpty(_logOwnerName) ? "未找到" : _logOwnerName));
            sb.AppendLine("MapStats: " + (_stats == null ? "未取得" : _stats.GetType().Name));
            for (int i = 0; i < Notes.Count; i++) sb.AppendLine("备注: " + Notes[i]);
            object sample = GetLogAt(LogCount > 0 ? LogCount - 1 : 0);
            if (sample != null)
            {
                sb.AppendLine("末条样本: asset_id=" + Str(sample, "asset_id") +
                              " s1=" + Str(sample, "special1") +
                              " s2=" + Str(sample, "special2") +
                              " s3=" + Str(sample, "special3") +
                              " x=" + Str(sample, "x") + " y=" + Str(sample, "y"));
            }
            return sb.ToString();
        }
    }
}
