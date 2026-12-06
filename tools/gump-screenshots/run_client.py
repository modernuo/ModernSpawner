# Runs the ClassicUO POC client once against the ModernSpawner test shard: writes a throwaway settings.json
# (password from CUO_TEST_PASSWORD, stored encrypted, never on a command line), plays an -ecsdriver scene,
# closes the client at --timeout and copies its log to --out. Adapted from the POC's measure/legacy-instanced
# launcher, with the shard port as a parameter. Exit: 0 ok, 1 abnormal exit, 2 timeout.
import argparse, ctypes, ctypes.wintypes as wt, json, os, shutil, subprocess, sys, tempfile, time

p = argparse.ArgumentParser()
p.add_argument('--exe', required=True)
p.add_argument('--script', required=True, help='-ecsdriver scene file')
p.add_argument('--out', required=True, help='where the client log is copied')
p.add_argument('--pack', required=True)
p.add_argument('--user', default='kbatman2')
p.add_argument('--port', type=int, default=2594)
p.add_argument('--timeout', type=float, default=240)
p.add_argument('--window', default='1800x1000', help='window client size WxH; big enough that no gump is cut off')
p.add_argument('--uo', default=r'C:\Ultima Online Classic')
p.add_argument('--env', action='append', default=[], help='extra KEY=VALUE for the client')
a = p.parse_args()

user32 = ctypes.WinDLL('user32', use_last_error=True)


# ClassicUO's Crypter.Encrypt: "1-" + hex of the password XOR the machine name
def enc_password(pw):
    key = os.environ.get('COMPUTERNAME', '')
    return '1-' + ''.join('%02X' % (ord(c) ^ ord(key[i % len(key)])) for i, c in enumerate(pw))


pw = os.environ.get('CUO_TEST_PASSWORD')
if not pw:
    sys.exit('CUO_TEST_PASSWORD not set')

exe = os.path.abspath(a.exe)
work = tempfile.mkdtemp(prefix='ms-gumps-')
os.makedirs(os.path.join(work, 'profiles'))
settings = dict(username=a.user, password=enc_password(pw), ip='127.0.0.1', port=a.port, ultimaonlinedirectory=a.uo,
                clientversion='7.0.103.0', lastservernum=1, is_win_maximized=False, saveaccount=False, autologin=True,
                login_music=False, plugins=[], pack=a.pack)
win_w, win_h = (int(v) for v in a.window.split('x'))
settings['window_size'] = {'X': win_w, 'Y': win_h}
settings['window_position'] = {'X': 0, 'Y': 0}
spath = os.path.join(work, 'settings.json')
json.dump(settings, open(spath, 'w'))
log = os.path.join(work, 'client.log')

# No CUO_* from the job's environment except what --env passes: a switch override would beat settings.json.
env = {k: v for k, v in os.environ.items() if not k.upper().startswith('CUO_')}
env['DOTNET_GCHeapHardLimit'] = '0x200000000'
for kv in a.env:
    k, v = kv.split('=', 1)
    env[k] = v

# Client defaults otherwise (frame cap and idle wait on): this is a correctness run, not a timing run.
args = [exe, '-settings', spath, '-profilespath', os.path.join(work, 'profiles'), '-skiploginscreen', '-autologin', 'true',
        '-nomessagebox', '-ecsdriver', os.path.abspath(a.script)]
t0 = time.time()
proc = subprocess.Popen(args, cwd=os.path.dirname(exe), env=env, stdout=open(log, 'w'), stderr=subprocess.STDOUT)
print('pid', proc.pid, flush=True)
timed_out = False
try:
    proc.wait(a.timeout)
except subprocess.TimeoutExpired:
    timed_out = True
    print('timeout; closing', flush=True)
finally:
    if proc.poll() is None:
        def close(hwnd, _):
            pid = wt.DWORD()
            user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
            if pid.value == proc.pid:
                user32.PostMessageW(hwnd, 0x0010, 0, 0)  # WM_CLOSE
            return True
        user32.EnumWindows(ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)(close), 0)
        try:
            proc.wait(15)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait(10)
    print('exit', proc.returncode, 'seconds', round(time.time() - t0, 1), flush=True)

shutil.copyfile(log, a.out)
shutil.rmtree(work, ignore_errors=True)  # the settings.json holds the encrypted password
sys.exit(2 if timed_out else (0 if proc.returncode == 0 else 1))
