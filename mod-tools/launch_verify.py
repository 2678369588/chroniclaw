"""启动游戏 → 等 Init OK → 关欢迎弹窗 → 观察 30 秒 → 打印关键日志行。
用途：验证新 DLL（世界线续写 / 历史回载 / 战争与王国通道）有没有异常。
不按 F8、不改游戏状态；跑完游戏保持运行。
"""
import subprocess
import sys
import time

sys.path.insert(0, r"E:\steam\steamapps\common\worldbox\.workbuddy\tools")
import click as ui  # noqa: E402

LOG = r"C:\Users\26783\AppData\LocalLow\mkarpenko\WorldBox\Player.log"


def tail(n=20000):
    try:
        with open(LOG, "rb") as f:
            return f.read().decode("utf-8", "replace").splitlines()[-n:]
    except OSError:
        return []


def main():
    subprocess.run(["taskkill", "/IM", "worldbox.exe", "/F"],
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(3)
    subprocess.run(["cmd", "/c", "start", "", "steam://rungameid/1206560"], shell=False)
    print("launched", flush=True)

    time.sleep(28)
    ui.click(1152, 857)          # 关「欢迎回来」
    time.sleep(2)

    deadline = time.time() + 160
    ok = False
    retried = False
    while time.time() < deadline:
        lines = tail(3000)
        if any("Init OK" in x for x in lines):
            ok = True
            break
        if not retried and time.time() > deadline - 140:
            ui.click(1152, 857)
            retried = True
        time.sleep(2)

    if not ok:
        print("TIMEOUT: 没有 Init OK", flush=True)
        for x in tail(40):
            print("  ", x[:200], flush=True)
        return

    print("Init OK，观察 30 秒…", flush=True)
    time.sleep(30)

    keys = ("Init OK", "LoadHistory", "Restart", "Branch", "换世界", "dna 变更",
            "采集异常", "Poll:", "Update:", "OnGUI:", "wheel-lock", "找不到", "Exception")
    hits = []
    for x in tail(4000):
        if any(k in x for k in keys):
            hits.append(x.strip())
    print("--- 关键日志 ---", flush=True)
    for x in hits[-40:]:
        print(" ", x[:300], flush=True)


if __name__ == "__main__":
    main()
