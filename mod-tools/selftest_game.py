"""全自动：重启游戏 → 等 Init OK → 关弹窗 → F8 试验台 → 回报结果。"""
import os
import subprocess
import sys
import time

import click as ui

LOG = r"C:\Users\26783\AppData\LocalLow\mkarpenko\WorldBox\Player.log"
EVENTS = r"E:\steam\steamapps\common\worldbox\Chroniclaws\World and War\line_01\events.jsonl"


def tail_lines(n=40):
    with open(LOG, "rb") as f:
        text = f.read().decode("utf-8", "replace")
    return text.splitlines()[-n:]


def main():
    fresh = 0  # Player.log 每次启动都会被截断重写，旧计数不能用
    subprocess.run(["taskkill", "/IM", "worldbox.exe", "/F"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(3)
    subprocess.run(["cmd", "/c", "start", "", "steam://rungameid/1206560"], shell=False)
    print("launched; closing welcome popup", flush=True)
    time.sleep(30)
    ui.click(1152, 857)  # 欢迎回来 → 关闭
    time.sleep(2)

    deadline = time.time() + 150
    retried = False
    while time.time() < deadline:
        try:
            n = len([x for x in tail_lines(10000) if "Init OK" in x])
        except OSError:
            n = fresh
        if n > fresh:
            break
        if not retried and time.time() > deadline - 130:
            ui.click(1152, 857)  # 弹窗出现得晚时补一次
            retried = True
        time.sleep(2)
    else:
        print("TIMEOUT: Init OK 没出现（弹窗没关掉？）")
        return

    print("Init OK; F8", flush=True)
    ui.key(0x77)  # F8
    time.sleep(7)

    keep = ("harness", "天降", "Init OK", "钩子已挂", "Poll:", "SelfTest", "Init:")
    for line in tail_lines(400):
        if any(k in line for k in keep):
            print(line[:500], flush=True)

    with open(EVENTS, encoding="utf-8") as f:
        text = f.read()
    print("天降 count =", text.count("天降"), flush=True)
    for line in text.splitlines()[-6:]:
        print(line, flush=True)


if __name__ == "__main__":
    main()
