using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using UnityEngine;

namespace Chroniclaw
{
    /// <summary>
    /// 神力钩子：给每个 GodPower 的 click_action / click_special_action 追加一个代理，
    /// 玩家把神力真正作用到世界上时立刻记一笔。
    /// 不依赖 Harmony —— 用的是 Delegate.Combine + 表达式树生成同签名委托。
    /// 只挂「点一下」型（click_action），画笔型（click_brush_action）不挂，避免刷屏。
    /// </summary>
    internal static class PowerHook
    {
        internal static int Hooked;
        internal static string LastError = "";

        // 神力按月去重：id → 上次记录的游戏内「年*1000+月」
        static readonly Dictionary<string, float> _lastMonthKey = new Dictionary<string, float>();
        // 年度封顶：id#年 → 本年已记条数（防画笔神力按月刷屏）
        static readonly Dictionary<string, int> _powerYear = new Dictionary<string, int>();

        // 神力 id 集合（惰性建）：给掉落物通道判断「这个掉落物其实就是某个神力的产物」
        static HashSet<string> _powerIds;
        internal static bool IsPowerId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            if (_powerIds == null)
            {
                _powerIds = new HashSet<string>();
                try
                {
                    List<object> ps = AllPowers();
                    for (int i = 0; i < ps.Count; i++)
                    {
                        string pid = IdOf(ps[i], null);
                        if (!string.IsNullOrEmpty(pid)) _powerIds.Add(pid);
                    }
                }
                catch { }
            }
            return _powerIds.Contains(id);
        }
        // 性能：按住画笔时每帧都会调进来，id 与显示名按对象缓存，避免反复反射+查本地化
        static readonly Dictionary<object, string> _idCache = new Dictionary<object, string>();
        static readonly Dictionary<object, string> _nameCache = new Dictionary<object, string>();
        static MethodInfo _hookMethod;
        static MethodInfo _brushMethod;
        static bool _installed;

        /// <summary>换世界时清掉去重状态，否则上一世的「同月已记」会吞掉新世界的第一条。</summary>
        internal static void Reset()
        {
            _lastMonthKey.Clear();
            _powerYear.Clear();
            _idCache.Clear();
            _nameCache.Clear();
        }

        /// <summary>神力尚未就绪时允许重试（资产可能比世界晚加载）。</summary>
        internal static void Retry()
        {
            if (Hooked > 0) return;
            _installed = false;
            Install();
        }

        internal static void Install()
        {
            if (_installed) return;
            _installed = true;
            try
            {
                // 保险阀：根目录放一个 powerhook.off 就完全不挂，神力恢复原样
                if (!string.IsNullOrEmpty(Chronicler.RootDir) &&
                    System.IO.File.Exists(System.IO.Path.Combine(Chronicler.RootDir, "powerhook.off")))
                {
                    LastError = "已禁用（powerhook.off）";
                    return;
                }

                _hookMethod = typeof(PowerHook).GetMethod("OnPowerUsed",
                    BindingFlags.Static | BindingFlags.NonPublic);
                _brushMethod = typeof(PowerHook).GetMethod("OnPowerBrush",
                    BindingFlags.Static | BindingFlags.NonPublic);

                List<object> powers = AllPowers();
                for (int i = 0; i < powers.Count; i++) HookOne(powers[i]);
                UnityEngine.Debug.Log("[Chroniclaw] 神力钩子已挂 " + Hooked + " 个（共 " + powers.Count + "）");
            }
            catch (Exception e)
            {
                LastError = e.GetType().Name + " " + e.Message;
                UnityEngine.Debug.LogWarning("[Chroniclaw] PowerHook: " + e);
            }
        }

        /// <summary>
        /// 神力清单。注意：GodPower 的静态分页表里装的是 **PowerButton（UI 按钮）**，
        /// 真正的 GodPower 在它的 godPower 字段上；画布表可能直接是 GodPower。两种都要认。
        /// </summary>
        internal static List<object> AllPowers()
        {
            List<object> result = new List<object>();
            try
            {
                Type t = GameBridge.FindTypePublic("GodPower");
                if (t == null) return result;

                string[] names = { "powers_rank_0", "powers_rank_1", "powers_rank_2", "powers_rank_3", "powers_rank_4", "premium_powers" };
                for (int i = 0; i < names.Length; i++)
                {
                    FieldInfo f = t.GetField(names[i], BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (f == null) continue;
                    IList list = f.GetValue(null) as IList;
                    if (list == null) continue;
                    for (int j = 0; j < list.Count; j++) AddPower(result, list[j]);
                }

                FieldInfo canvas = t.GetField("god_powers_on_canvas", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (canvas != null)
                {
                    IDictionary d = canvas.GetValue(null) as IDictionary;
                    if (d != null)
                    {
                        foreach (object v in d.Values)
                        {
                            IList l = v as IList;
                            if (l == null) continue;
                            for (int j = 0; j < l.Count; j++) AddPower(result, l[j]);
                        }
                    }
                }
            }
            catch (Exception e) { LastError = "枚举神力失败: " + e.Message; }
            return result;
        }

        static void AddPower(List<object> result, object item)
        {
            object gp = AsGodPower(item);
            if (gp != null && !result.Contains(gp)) result.Add(gp);
        }

        /// <summary>PowerButton → godPower；已经是 GodPower 就原样返回。</summary>
        static object AsGodPower(object o)
        {
            if (o == null) return null;
            try
            {
                if (o.GetType().GetField("click_action", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) != null)
                    return o;
                object gp = GameBridge.Get(o, "godPower");
                return gp;
            }
            catch { return null; }
        }

        static readonly HashSet<object> _wrapped = new HashSet<object>();

        static void HookOne(object power)
        {
            if (power == null || _wrapped.Contains(power)) return;
            _wrapped.Add(power);

            try
            {
                // GodPower 上有两套动作字段：
                //   click_action / click_special_action / click_brush_action → (WorldTile, string)
                //   click_power_action / click_power_brush_action           → (WorldTile, GodPower)
                // 反物质炸弹这类 PowerSpawnDrops 只有后一套，之前只挂前三套 → 神力落不了条。
                string[] fields = { "click_action", "click_special_action", "click_brush_action",
                                    "click_power_action", "click_power_brush_action" };
                for (int i = 0; i < fields.Length; i++)
                {
                    FieldInfo f = power.GetType().GetField(fields[i], BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (f == null) continue;

                    Delegate original = f.GetValue(power) as Delegate;
                    if (original == null) continue;          // 没挂动作的神力不管

                    bool isBrush = fields[i].IndexOf("brush", StringComparison.OrdinalIgnoreCase) >= 0;
                    Delegate wrapper = BuildWrapper(f.FieldType, power, original, isBrush);
                    if (wrapper == null) continue;

                    // 用包装体替换，而不是 Combine —— Combine 会让返回值取决于最后一个委托
                    f.SetValue(power, wrapper);
                    Hooked++;
                }
            }
            catch (Exception e) { LastError = "挂 " + PowerName(power) + " 失败: " + e.Message; }
        }

        /// <summary>
        /// 生成包装委托：先调用原委托并保留其返回值，再旁听记录，最后把原返回值交还给游戏。
        /// 关键点：PowerActionWithID 返回 bool，游戏靠它判断施放是否成立，
        /// 一旦被我们改成 default(bool)=false，神力就「投不出去」。
        /// </summary>
        static Delegate BuildWrapper(Type delType, object power, Delegate original, bool isBrush)
        {
            try
            {
                MethodInfo inv = delType.GetMethod("Invoke");
                if (inv == null) return null;
                ParameterInfo[] ps = inv.GetParameters();
                Type ret = inv.ReturnType;

                ParameterExpression[] pe = new ParameterExpression[ps.Length];
                Expression[] boxed = new Expression[ps.Length];
                for (int i = 0; i < ps.Length; i++)
                {
                    pe[i] = Expression.Parameter(ps[i].ParameterType, "a" + i);
                    boxed[i] = Expression.Convert(pe[i], typeof(object));
                }

                Expression invokeOriginal = Expression.Invoke(Expression.Constant(original, delType), pe);

                Expression callHook = Expression.Call(
                    isBrush ? _brushMethod : _hookMethod,
                    Expression.Constant(power, typeof(object)),
                    Expression.NewArrayInit(typeof(object), boxed));

                Expression body;
                if (ret == typeof(void))
                {
                    body = Expression.Block(invokeOriginal, callHook);
                }
                else
                {
                    ParameterExpression tmp = Expression.Variable(ret, "ret");
                    // bool 返回值代表「这次施放是否成立」：只有成立才记，失败（如位置不合法）不记
                    Expression maybeLog = ret == typeof(bool)
                        ? (Expression)Expression.IfThen(tmp, callHook)
                        : callHook;
                    body = Expression.Block(
                        new[] { tmp },
                        Expression.Assign(tmp, invokeOriginal),
                        maybeLog,
                        tmp);
                }

                return Expression.Lambda(delType, body, pe).Compile();
            }
            catch (Exception e)
            {
                LastError = "生成包装失败: " + e.Message;
                return null;
            }
        }

        // ---------- 触发 ----------

        internal static void OnPowerUsed(object power, object[] args)
        {
            Handle(power, args, false);
        }

        internal static void OnPowerBrush(object power, object[] args)
        {
            Handle(power, args, true);
        }

        static void Handle(object power, object[] args, bool brush)
        {
            try
            {
                if (power == null) return;

                // ---- 性能：连续型神力（油漆/草籽）按住拖动时每帧都会调进来 ----
                // 旧顺序先做 AssetId / PowerName（都走反射 + 本地化查表）才去重，
                // 一月几十上百次全白算 —— 这就是作者说的「按住就卡」。
                // 现在只做「取 id（按对象缓存）+ 月度去重」两件最便宜的事，命中就直接返回。
                string id = IdOf(power, args);
                if (string.IsNullOrEmpty(id)) return;

                int monthKey = GameBridge.Year * 1000 + GameBridge.Month;
                float lastMonth;
                if (_lastMonthKey.TryGetValue(id, out lastMonth) && (int)lastMonth == monthKey) return;

                // 年度上限：同一神力一年最多 4 条。
                // 油漆/草籽这类画笔神力在加速下几乎是「每个月都用一次」，按月去重照样一串
                // 「神力「油漆」降于世间」——作者说的「循环刷屏」就是它。年度封顶后一年最多 4 条，
                // 既保留「神在这一年反复涂抹」的事实，又不淹没别的历史。
                string yearKey = id + "#" + GameBridge.Year;
                int used;
                _powerYear.TryGetValue(yearKey, out used);
                if (used >= 4) { _lastMonthKey[id] = monthKey; return; }
                _powerYear[yearKey] = used + 1;
                _lastMonthKey[id] = monthKey;

                // ---- 以下只在「这个月第一次用这个神力」时执行一次 ----
                string name = PowerNameCached(power);

                object actorId = GameBridge.Call(power, "getActorAssetID");
                if (actorId != null && !string.IsNullOrEmpty(actorId.ToString()))
                    Chronicler.MarkNotable(actorId.ToString());

                string where = "";
                if (args != null && args.Length > 0 && args[0] != null)
                {
                    object tile = args[0];
                    string x = GameBridge.Str(tile, "x", "");
                    string y = GameBridge.Str(tile, "y", "");
                    if (!string.IsNullOrEmpty(x) && !string.IsNullOrEmpty(y))
                        where = "（" + x + "," + y + "）";
                }

                Chronicler.EmitPower(name, id, where, brush);
            }
            catch (Exception e) { UnityEngine.Debug.LogWarning("[Chroniclaw] PowerHandle: " + e.Message); }
        }

        /// <summary>神力 id（按对象缓存；动作第二参是 string 时以它为准）。</summary>
        static string IdOf(object power, object[] args)
        {
            string id;
            if (!_idCache.TryGetValue(power, out id))
            {
                id = GameBridge.AssetId(power);
                if (!string.IsNullOrEmpty(id)) _idCache[power] = id;
            }
            if (args != null && args.Length > 1)
            {
                string fromArg = args[1] as string;
                if (!string.IsNullOrEmpty(fromArg)) return fromArg;
            }
            return id;
        }

        /// <summary>神力显示名（按对象缓存）：AssetName 每次都会查本地化表，按住画笔时太贵。</summary>
        static string PowerNameCached(object power)
        {
            string n;
            if (!_nameCache.TryGetValue(power, out n))
            {
                n = PowerName(power);
                _nameCache[power] = n;
            }
            return n;
        }

        internal static string PowerName(object power)
        {
            string s = GameBridge.AssetName(power);
            return string.IsNullOrEmpty(s) ? "神力" : s;
        }
    }
}
