"""校验书页虚拟滚动的定位算法（不启动游戏）。

复刻 ChroniclawHost.DrawBookBody / BuildBodyIndex 的算术：
- 索引按「新→旧」排，累计偏移；
- 二分找第一条底边越过视口顶部的记录；
- 至少画一条，末尾用 Space 补齐到内容总高。

断言：任何滚动位置都不会出现空白页、顶部大留白、或底部该画却没画。
"""
import math
import random

W = 580 - 175          # 正文可用宽度（窗口 580 - 左栏 132 - 边距）
VIEW_H = 640 - 96      # 视口高度


def body_h(s, w):
    if not s:
        return 20.0
    per = max(8.0, (w - 16.0) / 12.0)
    ln = sum(0.55 if ord(c) < 128 else 1.0 for c in s)
    lines = max(1, min(12, math.ceil(ln / per)))
    return 15.0 * lines + 3.0


def build(texts, years):
    idx, off, hs = [], [], []
    total = 0.0
    last = None
    for i in range(len(texts) - 1, -1, -1):
        h = body_h(texts[i], W)
        if years[i] != last:
            last = years[i]
            h += 26.0
        idx.append(i)
        off.append(total)
        hs.append(h)
        total += h
    return idx, off, hs, total


def visible(off, hs, total, top, view_h):
    bottom = top + view_h
    lo, hi, start = 0, len(off) - 1, len(off)
    while lo <= hi:
        mid = (lo + hi) // 2
        if off[mid] + hs[mid] > top:
            start = mid
            hi = mid - 1
        else:
            lo = mid + 1
    start = min(start, len(off) - 1)
    if start > 0:
        start -= 1
    drawn, end = [], start
    while end < len(off):
        if end > start and off[end] > bottom:
            break
        drawn.append(end)
        end += 1
    return drawn, end


def main():
    random.seed(7)
    texts, years = [], []
    for i in range(3000):
        body = "神改写 宗教「Test%d」" % i + "，赋" + "「特质名」" * random.randint(1, 6) + "之性。"
        texts.append(body)
        years.append(i // 12 + 1)

    idx, off, hs, total = build(texts, years)
    print("条目 %d · 内容总高 %.0f · 视口 %d" % (len(idx), total, VIEW_H))

    problems = []
    tops = [0, 1, 37, 100, 999, 5000, total / 2, total - VIEW_H - 5, total - 60, total - 1, total]
    for top in tops:
        top = max(0.0, min(top, total))
        drawn, end = visible(off, hs, total, top, VIEW_H)
        if not drawn:
            problems.append((int(top), "空白页"))
            continue
        if off[drawn[0]] > top + 1:
            problems.append((int(top), "顶部留白 %d" % int(off[drawn[0]] - top)))
        last_bottom = off[drawn[-1]] + hs[drawn[-1]]
        if end < len(off) and last_bottom < top + VIEW_H - 2:
            problems.append((int(top), "底部未覆盖 %d/%d" % (int(last_bottom), int(top + VIEW_H))))
        # 相邻连续
        if drawn != list(range(drawn[0], drawn[-1] + 1)):
            problems.append((int(top), "区间不连续"))

    print("检查点 %d · 问题 %d" % (len(tops), len(problems)))
    for p in problems:
        print("   ", p)
    print("最多一次渲染条数：%d" % max(len(visible(off, hs, total, t, VIEW_H)[0]) for t in tops))
    return 0 if not problems else 1


if __name__ == "__main__":
    raise SystemExit(main())
