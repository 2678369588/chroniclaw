#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""清理「神力刷屏」的历史条目（默认只预览，不改文件）。

背景：油漆/草籽/魔法种子这类神力只有 click_action，按住拖动时鼠标每移一格触发一次，
旧版按坐标去重 → 同月同神力落了几十条。新版已改为「同神力同月一条」，
但**已经写进 events.jsonl 的旧条目不会被自动清掉**。

用法：
    python .workbuddy/tools/dedupe_power.py                # 只看报告
    python .workbuddy/tools/dedupe_power.py --apply        # 真的改（先自动备份 .bak）
    python .workbuddy/tools/dedupe_power.py --apply --world "Isles and Magnificence"

规则：cat == "power" 的条目，按 (id, year, month) 分组，只保留第一条，其余删除。
其它分类（settle/city/kingdom/edit…）一律不动。分卷 md 不改（书页读的是 jsonl）。
"""

import argparse
import collections
import json
import os
import shutil
import sys

GAME = os.environ.get("WORLDBOX_HOME", r"E:/steam/steamapps/common/worldbox")
CHRON = os.path.join(GAME, "Chroniclaws")


def iter_jsonl(world=None):
    if not os.path.isdir(CHRON):
        return
    for w in sorted(os.listdir(CHRON)):
        wdir = os.path.join(CHRON, w)
        if not os.path.isdir(wdir) or w.startswith("_"):
            continue
        if world and w != world:
            continue
        for line in sorted(os.listdir(wdir)):
            f = os.path.join(wdir, line, "events.jsonl")
            if os.path.isfile(f):
                yield w, line, f


def process(path, apply):
    kept, dropped = [], []
    with open(path, "r", encoding="utf-8", errors="replace") as fh:
        for raw in fh:
            line = raw.rstrip("\n")
            if not line.strip():
                continue
            try:
                e = json.loads(line)
            except Exception:
                kept.append(line)
                continue
            if e.get("cat") != "power":
                kept.append(line)
                continue
            key = (e.get("id", ""), e.get("year", -1), e.get("month", -1))
            if key in getattr(process, "_seen", set()):
                dropped.append(e)
            else:
                process._seen.add(key)
                kept.append(line)
    return kept, dropped


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--apply", action="store_true")
    ap.add_argument("--world")
    args = ap.parse_args()

    total_drop = 0
    for w, line, path in iter_jsonl(args.world):
        process._seen = set()
        kept, dropped = process(path, args.apply)
        if not dropped:
            continue
        total_drop += len(dropped)
        print("%-28s %-8s 可删 %d 条（保留 %d 条）" % (w, line, len(dropped), len(kept)))
        if args.apply:
            shutil.copy2(path, path + ".bak")
            with open(path, "w", encoding="utf-8", newline="\n") as fh:
                for ln in kept:
                    fh.write(ln + "\n")
            print("   已写入，备份 = " + os.path.basename(path) + ".bak")

    if total_drop == 0:
        print("没有发现重复的神力条目。")
    elif not args.apply:
        print("\n共可删 %d 条。确认后加 --apply 执行（会先备份 .bak）。" % total_drop)
        print("注意：分卷 md 里的文字不会改；书页读的是 jsonl，所以界面会立刻变干净。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
