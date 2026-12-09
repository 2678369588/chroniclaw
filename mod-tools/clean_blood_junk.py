# -*- coding: utf-8 -*-
"""清理「血脉」通道因哈希 id 产生的假条目。

判定：cat/id 是 blood_change，且正文里出现**纯数字**的「…」（如「6」「-2146061797」）。
那些数字是 GetHashCode 顶出来的，不是特质名 —— 23:32 之前的构建会刷出这种条目。

用法：
    python clean_blood_junk.py            # 只报告
    python clean_blood_junk.py --apply    # 备份后删除
"""
import json, os, re, sys, shutil, datetime

ROOT = r"E:/steam/steamapps/common/worldbox/Chroniclaws"
NUM = re.compile(r"「-?\d+」")


def main(apply):
    total = 0
    for world in sorted(os.listdir(ROOT)):
        wdir = os.path.join(ROOT, world)
        if not os.path.isdir(wdir):
            continue
        for line in sorted(os.listdir(wdir)):
            if not line.startswith("line_"):
                continue
            path = os.path.join(wdir, line, "events.jsonl")
            if not os.path.isfile(path):
                continue
            rows = [l.rstrip("\n") for l in open(path, encoding="utf-8", errors="replace") if l.strip()]
            keep, drop = [], []
            for raw in rows:
                try:
                    o = json.loads(raw)
                except Exception:
                    keep.append(raw)
                    continue
                if o.get("id") == "blood_change" and NUM.search(o.get("text", "")):
                    drop.append(o)
                else:
                    keep.append(raw)
            if not drop:
                continue
            total += len(drop)
            print(f"{world}/{line}: 可删 {len(drop)} 条（保留 {len(keep)}）")
            for o in drop[:3]:
                print("   seq", o.get("seq"), o.get("text", "")[:80], "...")
            if apply:
                bak = path + ".bak-" + datetime.datetime.now().strftime("%Y%m%d_%H%M%S")
                shutil.copy2(path, bak)
                with open(path, "w", encoding="utf-8", newline="\n") as f:
                    f.write("\n".join(keep) + "\n")
                print("   已清理，备份", os.path.basename(bak))
    print("合计可删", total, "条" + ("（已应用）" if apply else "（未改动，加 --apply 执行）"))


if __name__ == "__main__":
    main("--apply" in sys.argv)
