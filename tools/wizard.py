"""Drives OmbraSetup.exe's wizard by posting mouse messages to the wizard's own window, never the real mouse.

    python tools/wizard.py dist/OmbraSetup.exe "wait 3;shot a.png;click p:Next;wait 1;shot b.png;close"

Steps: click <control id>, wait <s>, shot <file> (the real screen, glass included), until <control id> (wait up
to a minute for a control to appear, e.g. the Next button after installing), zones (list the controls), close.
"""
import ctypes, ctypes.wintypes as wt, os, pathlib, subprocess, sys, tempfile, time
from PIL import ImageGrab

u = ctypes.windll.user32
u.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
u.FindWindowW.restype = wt.HWND; u.FindWindowW.argtypes = [wt.LPCWSTR, wt.LPCWSTR]
u.PostMessageW.argtypes = [wt.HWND, wt.UINT, wt.WPARAM, wt.LPARAM]
u.ClientToScreen.argtypes = [wt.HWND, ctypes.POINTER(wt.POINT)]
u.GetWindowRect.argtypes = [wt.HWND, ctypes.POINTER(wt.RECT)]
u.IsWindow.argtypes = [wt.HWND]

setup, script = sys.argv[1], sys.argv[2]
zf = os.path.join(tempfile.mkdtemp(prefix='ombra-wiz-'), 'zones.txt')
proc = subprocess.Popen([setup], env=dict(os.environ, OMBRA_ZONES=zf))


def window(timeout=30):
    end = time.time() + timeout
    while time.time() < end:
        h = u.FindWindowW('Ombra.Setup', None)
        if h: return h
        time.sleep(0.2)
    raise SystemExit('the wizard never opened')


def zones():
    out = {}
    try:
        for line in pathlib.Path(zf).read_text().splitlines():
            p = line.split('\t')
            if len(p) >= 3: out[p[0]] = (int(p[1]), int(p[2]))
    except FileNotFoundError: pass
    return out


h = window()
time.sleep(1.5)
for step in script.split(';'):
    cmd, _, arg = step.strip().partition(' ')
    if cmd == 'wait': time.sleep(float(arg))
    elif cmd == 'zones': print(sorted(zones()))
    elif cmd in ('click', 'until'):
        end = time.time() + (60 if cmd == 'until' else 3)
        while arg not in zones() and time.time() < end: time.sleep(0.3)
        z = zones()
        if arg not in z: raise SystemExit(f'no "{arg}"; there are: {sorted(z)}')
        if cmd == 'until': continue
        o = wt.POINT(0, 0); u.ClientToScreen(h, ctypes.byref(o))
        x, y = z[arg][0] - o.x, z[arg][1] - o.y
        lp = (y << 16) | (x & 0xFFFF)
        u.PostMessageW(h, 0x200, 0, lp); time.sleep(0.15)
        u.PostMessageW(h, 0x201, 1, lp); time.sleep(0.08)
        u.PostMessageW(h, 0x202, 0, lp); time.sleep(0.9)
    elif cmd == 'shot':
        r = wt.RECT(); u.GetWindowRect(h, ctypes.byref(r))
        ImageGrab.grab(bbox=(r.left, r.top, r.right, r.bottom), all_screens=True).save(arg); print('shot', arg)
    elif cmd == 'close': u.PostMessageW(h, 0x10, 0, 0)
    else: raise SystemExit('unknown step ' + step)
try: proc.wait(60)
except subprocess.TimeoutExpired: print('setup still running')
print('setup exit', proc.returncode)
