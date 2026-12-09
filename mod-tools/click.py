"""极简 UI 驱动：click(x,y) 左键单击，shot(path) 截屏。供自动化验证 mod 用。"""
import ctypes
import sys
import time

user32 = ctypes.windll.user32


def click(x, y, double=False):
    user32.SetCursorPos(int(x), int(y))
    time.sleep(0.12)
    for _ in range(2 if double else 1):
        user32.mouse_event(0x0002, 0, 0, 0, 0)   # LEFTDOWN
        time.sleep(0.05)
        user32.mouse_event(0x0004, 0, 0, 0, 0)   # LEFTUP
        time.sleep(0.20)


def key(vk):
    user32.keybd_event(vk, 0, 0, 0)
    time.sleep(0.08)
    user32.keybd_event(vk, 0, 0x0002, 0)


def shot(path):
    from PIL import ImageGrab
    im = ImageGrab.grab()
    im.save(path)
    return im.size


if __name__ == "__main__":
    if sys.argv[1] == "hover":
        user32.SetCursorPos(int(sys.argv[2]), int(sys.argv[3]))
        print("hover", sys.argv[2], sys.argv[3])
    elif sys.argv[1] == "key":
        vk = int(sys.argv[2])
        key(vk)
        print("key", vk)
    elif sys.argv[1] == "click":
        click(int(sys.argv[2]), int(sys.argv[3]), len(sys.argv) > 4 and sys.argv[4] == "d")
        print("clicked", sys.argv[2], sys.argv[3])
    elif sys.argv[1] == "shot":
        print(shot(sys.argv[2]))
