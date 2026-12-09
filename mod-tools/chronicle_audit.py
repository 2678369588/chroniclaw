#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""
编年史对账工具（离线，不开游戏）
================================
游戏自己把重要事件写进存档目录的 `map_stats.s3db`（SQLite 表 WorldLogMessage），
Chroniclaw 则把事件写进 `Chroniclaws/<世界>/line_NN/events.jsonl`。
两边对一遍，就能看出「游戏记了、我们没记」的缺口 —— 这是找 bug 最快的路子。

用法：
    python .workbuddy/tools/chronicle_audit.py                 # 审计最近存档 vs 全部世界线
    python .workbuddy/tools/chronicle_audit.py --world "Free Sanctum"
    python .workbuddy/tools/chronicle_audit.py --dump 40       # 打印最近 40 条游戏日志

事实（来自 wb-chronicler 与实测）：
    world_time 单位：5 单位 = 1 月，60 单位 = 1 年
    WorldLogMessage 列：asset_id, timestamp, special1..3, unit_id, kingdom_id, x, y
"""

import argparse
import json
import os
import sqlite3
import sys
from collections import Counter

GAME = os.environ.get("WORLDBOX_HOME", r"E:/steam/steamapps/common/worldbox")
SAVES = os.path.join(os.path.expanduser("~"), "AppData", "LocalLow", "mkarpenko", "WorldBox", "saves")
CHRON = os.path.join(GAME, "Chroniclaws")

UNITS_PER_YEAR = 60
UNITS_PER_MONTH = 5

# 游戏事件 id → 中文名（只为报告好读；不在表里的照原样显示）
EVENT_CN = {
    "kingdom_new": "建国",
    "kingdom_destroyed": "亡国",
    "kingdom_royal_clan_new": "王室氏族立",
    "kingdom_royal_clan_dead": "王室氏族绝",
    "kingdom_royal_clan_changed": "王室氏族更替",
    "city_new": "建城",
    "city_destroyed": "毁城",
    "city_revolt": "城市叛乱",
    "king_new": "新王",
    "king_dead": "王崩",
    "king_killed": "王被杀",
    "king_murder": "弑君",
    "king_left": "王去位",
    "king_fled_capital": "王弃都",
    "king_fled_city": "王弃城",
    "diplomacy_war_started": "开战",
    "diplomacy_war_ended": "停战",
    "alliance_created": "结盟",
    "alliance_dissolved": "盟散",
    "shattered_crown": "王冠碎裂",
    "fractured_kingdom": "王国分裂",
}

DISASTER_PREFIX = "disaster_"


def world_to_year(ts):
    return int(ts // UNITS_PER_YEAR) + 1


def world_to_month(ts):
    return int((ts % UNITS_PER_YEAR) // UNITS_PER_MONTH) + 1


def find_saves(root):
    """返回 [(存档目录名, s3db 路径)]"""
    out = []
    if not os.path.isdir(root):
        return out
    for name in sorted(os.listdir(root)):
        p = os.path.join(root, name, "map_stats.s3db")
        if os.path.isfile(p):
            out.append((name, p))
    return out


def read_log(db_path, limit=None):
    con = sqlite3.connect("file:%s?mode=ro" % db_path.replace("\\", "/"), uri=True)
    try:
        sql = ("SELECT timestamp, asset_id, special1, special2, special3, unit_id, kingdom_id, x, y "
               "FROM WorldLogMessage ORDER BY timestamp")
        rows = con.execute(sql).fetchall()
    finally:
        con.close()
    items = []
    for ts, asset, s1, s2, s3, uid, kid, x, y in rows:
        items.append({
            "ts": ts, "year": world_to_year(ts), "month": world_to_month(ts),
            "asset": asset, "s1": s1, "s2": s2, "s3": s3,
            "unit_id": uid, "kingdom_id": kid, "x": x, "y": y,
        })
    return items


def read_events(world=None):
    """读 Chroniclaws 下的 events.jsonl：[{world, line, cat, kind, year, body}]"""
    out = []
    if not os.path.isdir(CHRON):
        return out
    for w in sorted(os.listdir(CHRON)):
        wdir = os.path.join(CHRON, w)
        if not os.path.isdir(wdir) or w.startswith("_"):
            continue
        if world and w != world:
            continue
        for line in sorted(os.listdir(wdir)):
            ldir = os.path.join(wdir, line)
            f = os.path.join(ldir, "events.jsonl")
            if not os.path.isfile(f):
                continue
            with open(f, "r", encoding="utf-8", errors="replace") as fh:
                for raw in fh:
                    raw = raw.strip()
                    if not raw:
                        continue
                    try:
                        e = json.loads(raw)
                    except Exception:
                        continue
                    out.append({
                        "world": w, "line": line,
                        "cat": e.get("cat", ""), "kind": e.get("kind", ""),
                        "year": e.get("year", -1), "body": e.get("body", ""),
                    })
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--world", help="只看某个世界（Chroniclaws 下的目录名）")
    ap.add_argument("--dump", type=int, default=0, help="打印最近 N 条游戏日志")
    ap.add_argument("--save", help="指定存档目录名（默认全部）")
    args = ap.parse_args()

    print("游戏目录:", GAME)
    saves = find_saves(SAVES)
    if not saves:
        print("没找到任何存档 s3db，退出。")
        return 1
    if args.save:
        saves = [s for s in saves if s[0] == args.save]

    audit_report = []
    for name, path in saves:
        items = read_log(path)
        print("\n" + "=" * 60)
        print("存档 %s：%d 条游戏日志" % (name, len(items)))
        if not items:
            continue
        y0, y1 = items[0]["year"], items[-1]["year"]
        print("时间范围：第 %d 年 → 第 %d 年（%d 年）" % (y0, y1, max(0, y1 - y0)))

        kinds = Counter()
        for it in items:
            a = it["asset"]
            if a.startswith(DISASTER_PREFIX):
                kinds["灾变·" + a[len(DISASTER_PREFIX):]] += 1
            else:
                kinds[EVENT_CN.get(a, a)] += 1
        print("事件分布（前 20）：")
        for k, v in kinds.most_common(20):
            print("   %-14s %d" % (k, v))

        if args.dump:
            print("最近 %d 条：" % args.dump)
            for it in items[-args.dump:]:
                print("   [%d年%02d月] %-26s %s / %s / %s  (%s,%s)" % (
                    it["year"], it["month"], it["asset"], it["s1"], it["s2"], it["s3"], it["x"], it["y"]))

    # ---- 与我们自己的记录对账 ----
    evs = read_events(args.world)
    print("\n" + "=" * 60)
    print("Chroniclaw 记录：%d 条%s" % (len(evs), "（世界 " + args.world + "）" if args.world else ""))

    if evs:
        years = [e["year"] for e in evs if isinstance(e["year"], int) and e["year"] >= 0]
        if years:
            print("覆盖年份：第 %d → %d 年" % (min(years), max(years)))
        by_cat = Counter(e["cat"] for e in evs)
        print("分类分布：")
        for k, v in by_cat.most_common(15):
            print("   %-14s %d" % (k, v))

        # 按年份比对：游戏有事件、我们没有该年任何记录 → 疑似漏记
        game_years = set()
        for name, path in saves:
            for it in read_log(path):
                game_years.add(it["year"])
        have_years = set(y for y in years)
        missing = sorted(y for y in game_years if y not in have_years)
        if missing:
            print("\n疑似漏记年份（游戏有事件、Chroniclaw 该年无条目）：")
            print("   " + ", ".join(str(y) for y in missing[:40]) + (" …" if len(missing) > 40 else ""))
        else:
            print("\n没有发现整年漏记。")

    print("\n注：对账按「年」比对，只能发现整年漏记；单条事件级比对需要两侧都有 id 映射。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
