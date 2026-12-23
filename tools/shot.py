"""Screenshots of Ombra's window, and clicks through it, without touching the real mouse or keyboard.

Ombra runs with its data in a temporary folder, on the made-up demo desk (--demo) or on this PC's real
displays without changing them (--dry). Controls are pressed by posting mouse messages to Ombra's own
window, at the positions it writes out for each control (OMBRA_ZONES), so nothing else on the desktop
receives any input. The window is captured with PrintWindow.

    python tools/shot.py --demo --page Home --out shot.png
    python tools/shot.py --dry --page Displays --click "seg:which1" --out after.png
    python tools/shot.py --demo --page Home --steps "click dimnow;wait 3;shot a.png;click sec:1;shot b.png"
"""
import argparse, ctypes, ctypes.wintypes as wt, os, pathlib, subprocess, sys, tempfile, time

ROOT = pathlib.Path(__file__).resolve().parent.parent
user32 = ctypes.WinDLL('user32', use_last_error=True)
# per-monitor aware, so sizes and positions are the real pixels Ombra draws in
user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
gdi32 = ctypes.WinDLL('gdi32')
user32.FindWindowW.restype = wt.HWND
user32.FindWindowW.argtypes = [wt.LPCWSTR, wt.LPCWSTR]
user32.PostMessageW.argtypes = [wt.HWND, wt.UINT, wt.WPARAM, wt.LPARAM]
user32.PrintWindow.argtypes = [wt.HWND, wt.HDC, wt.UINT]
user32.GetClientRect.argtypes = [wt.HWND, ctypes.POINTER(wt.RECT)]
user32.GetWindowRect.argtypes = [wt.HWND, ctypes.POINTER(wt.RECT)]
user32.ClientToScreen.argtypes = [wt.HWND, ctypes.POINTER(wt.POINT)]
user32.GetDC.argtypes = [wt.HWND]; user32.GetDC.restype = wt.HDC
user32.ReleaseDC.argtypes = [wt.HWND, wt.HDC]
user32.IsWindow.argtypes = [wt.HWND]
user32.SetWindowPos.argtypes = [wt.HWND, wt.HWND, ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int, wt.UINT]
user32.ShowWindow.argtypes = [wt.HWND, ctypes.c_int]
user32.SetForegroundWindow.argtypes = [wt.HWND]
gdi32.CreateCompatibleDC.argtypes = [wt.HDC]; gdi32.CreateCompatibleDC.restype = wt.HDC
gdi32.CreateCompatibleBitmap.argtypes = [wt.HDC, ctypes.c_int, ctypes.c_int]; gdi32.CreateCompatibleBitmap.restype = wt.HBITMAP
gdi32.SelectObject.argtypes = [wt.HDC, wt.HGDIOBJ]; gdi32.SelectObject.restype = wt.HGDIOBJ
gdi32.GetDIBits.argtypes = [wt.HDC, wt.HBITMAP, wt.UINT, wt.UINT, ctypes.c_void_p, ctypes.c_void_p, wt.UINT]
gdi32.DeleteObject.argtypes = [wt.HGDIOBJ]
gdi32.DeleteDC.argtypes = [wt.HDC]

WM_MOUSEMOVE, WM_LBUTTONDOWN, WM_LBUTTONUP, WM_KEYDOWN, WM_KEYUP = 0x200, 0x201, 0x202, 0x100, 0x101
WM_QUIT_APP = 0x8000 + 9


WNDENUMPROC = ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
user32.GetWindowThreadProcessId.argtypes = [wt.HWND, ctypes.POINTER(wt.DWORD)]
user32.GetClassNameW.argtypes = [wt.HWND, wt.LPWSTR, ctypes.c_int]


def own_window(pid, cls):
    """The window of this class that belongs to our own Ombra, never the user's."""
    found = []
    def each(h, _):
        p = wt.DWORD(); user32.GetWindowThreadProcessId(h, ctypes.byref(p))
        buf = ctypes.create_unicode_buffer(64); user32.GetClassNameW(h, buf, 64)
        if p.value == pid and buf.value.startswith(cls): found.append(h)
        return True
    user32.EnumWindows(WNDENUMPROC(each), 0)
    return found[0] if found else None


def find(pid, cls, timeout=15):
    end = time.time() + timeout
    while time.time() < end:
        h = own_window(pid, cls)
        if h: return h
        time.sleep(0.1)
    raise SystemExit(f'{cls} never appeared in our own Ombra')


def capture(hwnd, path):
    from PIL import Image
    r = wt.RECT(); user32.GetWindowRect(hwnd, ctypes.byref(r))
    w, h = r.right - r.left, r.bottom - r.top
    sdc = user32.GetDC(None); dc = gdi32.CreateCompatibleDC(sdc); bmp = gdi32.CreateCompatibleBitmap(sdc, w, h)
    old = gdi32.SelectObject(dc, bmp)
    user32.PrintWindow(hwnd, dc, 2)   # PW_RENDERFULLCONTENT: includes DirectComposition content
    class BIH(ctypes.Structure):
        _fields_ = [('biSize', wt.DWORD), ('biWidth', wt.LONG), ('biHeight', wt.LONG), ('biPlanes', wt.WORD), ('biBitCount', wt.WORD),
                    ('biCompression', wt.DWORD), ('biSizeImage', wt.DWORD), ('biXPelsPerMeter', wt.LONG), ('biYPelsPerMeter', wt.LONG),
                    ('biClrUsed', wt.DWORD), ('biClrImportant', wt.DWORD)]
    bih = BIH(ctypes.sizeof(BIH), w, -h, 1, 32, 0, 0, 0, 0, 0, 0)
    buf = ctypes.create_string_buffer(w * h * 4)
    gdi32.GetDIBits(dc, bmp, 0, h, buf, ctypes.byref(bih), 0)
    gdi32.SelectObject(dc, old); gdi32.DeleteObject(bmp); gdi32.DeleteDC(dc); user32.ReleaseDC(None, sdc)
    img = Image.frombuffer('RGBA', (w, h), buf, 'raw', 'BGRA', 0, 1).convert('RGB')
    img.save(path)
    print('saved', path, img.size)


def zones(path):
    out = {}
    try:
        for line in pathlib.Path(path).read_text().splitlines():
            p = line.split('\t')
            if len(p) >= 3: out[p[0]] = (int(p[1]), int(p[2]))
    except FileNotFoundError: pass
    return out


def click(hwnd, zfile, zid):
    z = zones(zfile)
    if zid not in z: raise SystemExit(f'no control "{zid}" on screen; there are: ' + ', '.join(sorted(z)))
    sx, sy = z[zid]
    o = wt.POINT(0, 0); user32.ClientToScreen(hwnd, ctypes.byref(o))
    x, y = sx - o.x, sy - o.y
    lp = (y << 16) | (x & 0xFFFF)
    user32.PostMessageW(hwnd, WM_MOUSEMOVE, 0, lp); time.sleep(0.15)
    user32.PostMessageW(hwnd, WM_LBUTTONDOWN, 1, lp); time.sleep(0.08)
    user32.PostMessageW(hwnd, WM_LBUTTONUP, 0, lp)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--live', help='a settings file to run with on the real displays (changes them)'); ap.add_argument('--demo', action='store_true'); ap.add_argument('--tv', action='store_true'); ap.add_argument('--dry', action='store_true')
    ap.add_argument('--page', default='Home'); ap.add_argument('--out')
    ap.add_argument('--click', action='append', default=[]); ap.add_argument('--steps')
    ap.add_argument('--exe', default=str(ROOT / 'bin/Debug/net10.0-windows/win-x64/Ombra.exe'))
    ap.add_argument('--settle', type=float, default=1.6)
    ap.add_argument('--keep', action='store_true', help='leave Ombra running')
    a = ap.parse_args()
    home = tempfile.mkdtemp(prefix='ombra-shot-')
    zf = os.path.join(home, 'zones.txt')
    print('data folder', home)
    env = dict(os.environ, OMBRA_HOME=home, OMBRA_ZONES=zf, OMBRA_SETTINGS=a.page)
    if a.demo: env['OMBRA_DEMO'] = '1'
    if a.tv: env['OMBRA_DEMO_TV'] = '1'
    if a.dry: env['OMBRA_DRYRUN'] = '1'
    if a.live: import shutil; shutil.copy(a.live, os.path.join(home, 'ombra.config.json'))
    if not (a.demo or a.dry or a.live): raise SystemExit('pass --demo or --dry (or --live with a settings file, which really dims)')
    p = subprocess.Popen([a.exe], env=env)
    try:
        hwnd = find(p.pid, 'Ombra.Settings')
        time.sleep(a.settle)
        steps = a.steps.split(';') if a.steps else [f'click {c}' for c in a.click] + ([f'shot {a.out}'] if a.out else [])
        for s in steps:
            s = s.strip()
            if not s: continue
            cmd, _, arg = s.partition(' ')
            if cmd == 'click': click(hwnd, zf, arg); time.sleep(0.7)
            elif cmd == 'wait': time.sleep(float(arg))
            elif cmd == 'shot': capture(hwnd, arg)
            elif cmd == 'esc': user32.PostMessageW(hwnd, WM_KEYDOWN, 0x1B, 0); time.sleep(0.08); user32.PostMessageW(hwnd, WM_KEYUP, 0x1B, 0); time.sleep(0.5)   # the window closes when Esc is let go
            elif cmd == 'size':
                w, h = (int(v) for v in arg.split('x'))
                user32.SetWindowPos(hwnd, None, 40, 40, w, h, 0x14)   # NOZORDER | NOACTIVATE
                time.sleep(0.8)
            elif cmd == 'zones': print('\n'.join(sorted(zones(zf))))
            elif cmd == 'move':
                # onto a given spot (the primary display's top left is 0,0), whichever display the pointer is on
                x, y = (int(v) for v in arg.split(','))
                user32.SetWindowPos(hwnd, None, x, y, 0, 0, 0x15)   # NOSIZE | NOZORDER | NOACTIVATE
                time.sleep(0.8)
            elif cmd in ('maximize', 'restore'):
                user32.ShowWindow(hwnd, 3 if cmd == 'maximize' else 9); time.sleep(1.5)
            elif cmd == 'grab':
                # the real screen where the window is: Windows' frosted glass included, which PrintWindow leaves out
                from PIL import ImageGrab
                user32.SetForegroundWindow(hwnd); time.sleep(1.2)
                r = wt.RECT(); user32.GetWindowRect(hwnd, ctypes.byref(r))
                ImageGrab.grab(bbox=(r.left, r.top, r.right, r.bottom), all_screens=True).save(arg)
                print('grabbed', arg)
            else: raise SystemExit('unknown step ' + s)
    finally:
        if not a.keep:
            m = own_window(p.pid, 'Ombra.Main')
            if m: user32.PostMessageW(m, WM_QUIT_APP, 0, 0)
            try: p.wait(8)
            except subprocess.TimeoutExpired: p.kill()


if __name__ == '__main__':
    main()
