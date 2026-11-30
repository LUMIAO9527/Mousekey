"""Run Windows desktop acceptance tests with native mouse input from a separate process."""
import ctypes
from ctypes import wintypes
import os
import subprocess
import sys
import time

user32 = ctypes.WinDLL("user32", use_last_error=True)
user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
user32.GetAncestor.restype = wintypes.HWND
user32.WindowFromPoint.argtypes = [wintypes.POINT]
user32.WindowFromPoint.restype = wintypes.HWND
user32.GetForegroundWindow.restype = wintypes.HWND


def root_at(x, y):
    handle = user32.WindowFromPoint(wintypes.POINT(x, y))
    return user32.GetAncestor(wintypes.HWND(handle), 2)


def click(pid, window, x, y):
    owner = wintypes.DWORD()
    user32.GetWindowThreadProcessId(wintypes.HWND(window), ctypes.byref(owner))
    if owner.value != pid or root_at(x, y) != window:
        return False
    if not user32.SetCursorPos(x, y):
        return False
    time.sleep(0.12)
    point = wintypes.POINT()
    user32.GetCursorPos(ctypes.byref(point))
    if root_at(point.x, point.y) != window or abs(point.x-x) > 3 or abs(point.y-y) > 3:
        return False
    user32.mouse_event(2, 0, 0, 0, 0x48535141)
    time.sleep(0.08)
    user32.mouse_event(4, 0, 0, 0, 0x48535141)
    time.sleep(0.1)
    return True


def cursor():
    point = wintypes.POINT()
    user32.GetCursorPos(ctypes.byref(point))
    return point.x, point.y


def main():
    env = dict(os.environ, HOLDSPEAK_LIVE_POINTER="parent")
    original = cursor()
    last = None
    with subprocess.Popen(sys.argv[1:], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          text=True, encoding="utf-8", errors="replace", env=env) as child:
        for line in child.stdout:
            if line.startswith("POINTER "):
                pid, window, x, y = map(int, line.split()[1:])
                ok = pid == child.pid and click(pid, window, x, y)
                if ok:
                    last = (x, y)
                child.stdin.write("clicked\n" if ok else "miss\n")
                child.stdin.flush()
            else:
                print(line.rstrip(), flush=True)
        result = child.wait()
        if last is not None and all(abs(a-b) <= 3 for a,b in zip(cursor(),last)):
            user32.SetCursorPos(*original)
        return result


if __name__ == "__main__":
    sys.exit(main())
