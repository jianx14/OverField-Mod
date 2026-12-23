"""Real Windows mouse acceptance for the 1.0.41 IMGUI Dou Dizhu table.

Requires ArcadeAcceptance141Final already loaded, the game logged in and outside a
room, and the existing API/TCP servers. Never loads/publishes a DLL or substitutes
direct bid/play commands for a failed mouse click. Uses one Unity host and two
synthetic TCP guests. Do not move the mouse or switch windows while it runs.

Run: python tools/doudizhu_ui_live_acceptance.py
Optional: --pid GAME_PID, --hwnd 0xHANDLE, --window-title TITLE
"""
import argparse
import ctypes
from ctypes import wintypes
import datetime
import json
import math
import os
from pathlib import Path
import socket
import struct
import sys
import time
import traceback
import urllib.request
import uuid

from arcade_beacon_tcp_smoke import Peer


ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / 'artifacts'
DIAGNOSTIC = 'ArcadeModule.ArcadeAcceptance141Final'


class WindowsMouse:
    """DPI-aware physical mouse input; refuses obscured or unfocused targets."""

    def __init__(self, state, args, report):
        if os.name != 'nt':
            raise RuntimeError('Real mouse acceptance requires an interactive Windows desktop')
        self.user = ctypes.WinDLL('user32', use_last_error=True)
        self.kernel = ctypes.WinDLL('kernel32', use_last_error=True)
        self.report = report
        u = self.user
        u.GetForegroundWindow.restype = wintypes.HWND
        u.IsWindowVisible.argtypes = [wintypes.HWND]
        u.IsIconic.argtypes = [wintypes.HWND]
        u.GetWindowTextLengthW.argtypes = [wintypes.HWND]
        u.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
        u.GetClassNameW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
        u.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
        u.GetClientRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
        u.ClientToScreen.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.POINT)]
        u.ShowWindow.argtypes = [wintypes.HWND, ctypes.c_int]
        u.SetForegroundWindow.argtypes = [wintypes.HWND]
        u.BringWindowToTop.argtypes = [wintypes.HWND]
        u.AttachThreadInput.argtypes = [wintypes.DWORD, wintypes.DWORD, wintypes.BOOL]
        self.kernel.GetCurrentThreadId.restype = wintypes.DWORD
        u.GetAncestor.argtypes = [wintypes.HWND, wintypes.UINT]
        u.GetAncestor.restype = wintypes.HWND
        u.WindowFromPoint.argtypes = [wintypes.POINT]
        u.WindowFromPoint.restype = wintypes.HWND
        u.SetCursorPos.argtypes = [ctypes.c_int, ctypes.c_int]
        self.kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        self.kernel.OpenProcess.restype = wintypes.HANDLE
        self.kernel.QueryFullProcessImageNameW.argtypes = [
            wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, ctypes.POINTER(wintypes.DWORD)]
        self.kernel.CloseHandle.argtypes = [wintypes.HANDLE]
        try:
            u.SetProcessDpiAwarenessContext.argtypes = [ctypes.c_void_p]
            u.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
        except AttributeError:
            u.SetProcessDPIAware()

        class MouseInput(ctypes.Structure):
            _fields_ = [('dx', wintypes.LONG), ('dy', wintypes.LONG),
                        ('mouseData', wintypes.DWORD), ('dwFlags', wintypes.DWORD),
                        ('time', wintypes.DWORD), ('dwExtraInfo', ctypes.c_size_t)]

        class InputUnion(ctypes.Union):
            _fields_ = [('mi', MouseInput)]

        class Input(ctypes.Structure):
            _anonymous_ = ('data',)
            _fields_ = [('type', wintypes.DWORD), ('data', InputUnion)]

        self.Input, self.MouseInput = Input, MouseInput
        u.SendInput.argtypes = [wintypes.UINT, ctypes.POINTER(Input), ctypes.c_int]
        u.SendInput.restype = wintypes.UINT
        pid = args.pid or self.state_pid(state) or self.listener_pid(args.api)
        candidates = []
        callback_type = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

        @callback_type
        def visit(hwnd, _):
            if not u.IsWindowVisible(hwnd):
                return True
            window_pid = wintypes.DWORD()
            u.GetWindowThreadProcessId(hwnd, ctypes.byref(window_pid))
            title = ctypes.create_unicode_buffer(u.GetWindowTextLengthW(hwnd) + 1)
            klass = ctypes.create_unicode_buffer(256)
            u.GetWindowTextW(hwnd, title, len(title))
            u.GetClassNameW(hwnd, klass, len(klass))
            image = self.process_image(window_pid.value)
            text = (title.value + ' ' + image).lower()
            if 'deepseek' in text or 'harness' in text:
                return True
            if args.hwnd and int(hwnd) != args.hwnd:
                return True
            if pid and window_pid.value != pid:
                return True
            if args.window_title and args.window_title.lower() not in title.value.lower():
                return True
            # Unity's native class plus known title/process identity excludes the GUI/browser.
            known_game = any(t in text for t in ('开放空间', 'overfield', '176228'))
            if not klass.value.lower().startswith('unity') or not (pid or known_game):
                return True
            # A minimized Unity window can report a zero client rectangle. Restore
            # only the already identified game before validating its dimensions.
            if u.IsIconic(hwnd):
                u.ShowWindow(hwnd, 9)
            rect = wintypes.RECT()
            if u.GetClientRect(hwnd, ctypes.byref(rect)) and rect.right >= 640 and rect.bottom >= 360:
                candidates.append(dict(hwnd=int(hwnd), pid=window_pid.value, title=title.value,
                                       windowClass=klass.value, image=image))
            return True

        u.EnumWindows.argtypes = [callback_type, wintypes.LPARAM]
        if not u.EnumWindows(visit, 0):
            raise ctypes.WinError(ctypes.get_last_error())
        report['windowCandidates'] = candidates
        if len(candidates) != 1:
            raise RuntimeError('Expected exactly one matching Unity game window; use --pid/--hwnd: '
                               + repr(candidates))
        self.window = candidates[0]
        self.hwnd = self.window['hwnd']
        report['window'] = self.window
        self.focus()

    @staticmethod
    def state_pid(state):
        for key in ('processId', 'gameProcessId', 'gamePid', 'pid'):
            if isinstance(state.get(key), int) and state[key] > 0:
                return state[key]
        process = state.get('process')
        if isinstance(process, dict):
            return process.get('pid') or process.get('id')
        return None

    @staticmethod
    def listener_pid(api_url):
        # The API runs inside Unity. Resolve its listening socket owner when the
        # state response has no PID, avoiding ambiguity among other Unity apps.
        from urllib.parse import urlsplit
        url = urlsplit(api_url)
        if url.hostname not in ('127.0.0.1', 'localhost'):
            raise RuntimeError('OS mouse tests require the API on this Windows computer')
        size = wintypes.DWORD()
        ip = ctypes.WinDLL('iphlpapi', use_last_error=True)
        get_table = ip.GetExtendedTcpTable
        get_table.argtypes = [ctypes.c_void_p, ctypes.POINTER(wintypes.DWORD),
                             wintypes.BOOL, wintypes.ULONG, ctypes.c_int, wintypes.ULONG]
        get_table.restype = wintypes.DWORD
        result = get_table(None, ctypes.byref(size), False, socket.AF_INET, 3, 0)
        if result not in (0, 122):
            raise OSError(result, 'Cannot inspect local API socket ownership')
        buffer = ctypes.create_string_buffer(size.value)
        result = get_table(buffer, ctypes.byref(size), False, socket.AF_INET, 3, 0)
        if result:
            raise OSError(result, 'Cannot inspect local API socket ownership')
        count = struct.unpack_from('=I', buffer.raw)[0]
        pids = set()
        for index in range(count):
            row = struct.unpack_from('=6I', buffer.raw, 4 + index * 24)
            if socket.ntohs(row[2] & 0xffff) == (url.port or 80):
                pids.add(row[5])
        return next(iter(pids)) if len(pids) == 1 else None

    def process_image(self, pid):
        process = self.kernel.OpenProcess(0x1000, False, pid)
        if not process:
            return ''
        try:
            name = ctypes.create_unicode_buffer(32768)
            size = wintypes.DWORD(len(name))
            if self.kernel.QueryFullProcessImageNameW(process, 0, name, ctypes.byref(size)):
                return name.value
            return ''
        finally:
            self.kernel.CloseHandle(process)

    def focus(self):
        if self.user.IsIconic(self.hwnd):
            self.user.ShowWindow(self.hwnd, 9)
        if self.user.GetForegroundWindow() != self.hwnd:
            self.user.SetForegroundWindow(self.hwnd)
            time.sleep(.15)
        if self.user.GetForegroundWindow() != self.hwnd:
            foreground = self.user.GetForegroundWindow()
            current_thread = self.kernel.GetCurrentThreadId()
            foreground_thread = self.user.GetWindowThreadProcessId(foreground, None) if foreground else 0
            attached = foreground_thread and foreground_thread != current_thread and self.user.AttachThreadInput(current_thread, foreground_thread, True)
            try:
                self.user.BringWindowToTop(self.hwnd)
                self.user.SetForegroundWindow(self.hwnd)
            finally:
                if attached:
                    self.user.AttachThreadInput(current_thread, foreground_thread, False)
            time.sleep(.15)
        if self.user.GetForegroundWindow() != self.hwnd:
            raise RuntimeError('Windows denied game foreground focus; no mouse click was sent; '
                               f'foreground={self.user.GetForegroundWindow()}, error={ctypes.get_last_error()}')

    def click(self, rect, layout, label):
        self.focus()
        scale = float(layout['scale'])
        if not math.isfinite(scale) or scale <= 0:
            raise ValueError('Invalid diagnostic scale')
        client = wintypes.RECT()
        if not self.user.GetClientRect(self.hwnd, ctypes.byref(client)):
            raise ctypes.WinError(ctypes.get_last_error())
        screen_w = float(layout['designWidth']) * scale + 2 * float(layout['offsetX'])
        screen_h = float(layout['designHeight']) * scale + 2 * float(layout['offsetY'])
        if abs(client.right - screen_w) > 2 or abs(client.bottom - screen_h) > 2:
            raise RuntimeError(f'Unity render/client dimensions differ: '
                               f'{screen_w}x{screen_h} vs {client.right}x{client.bottom}; '
                               'refusing uncertain DPI/fullscreen coordinates')
        values = [float(rect[k]) for k in ('x', 'y', 'width', 'height')]
        if not all(math.isfinite(v) for v in values) or min(values[2:]) <= 0:
            raise ValueError('Invalid target rectangle: ' + repr(rect))
        x = round(float(layout['offsetX']) + (values[0] + values[2] * .5) * scale)
        y = round(float(layout['offsetY']) + (values[1] + values[3] * .5) * scale)
        if not 0 <= x < client.right or not 0 <= y < client.bottom:
            raise RuntimeError('Click target outside game client area')
        point = wintypes.POINT(x, y)
        if not self.user.ClientToScreen(self.hwnd, ctypes.byref(point)):
            raise ctypes.WinError(ctypes.get_last_error())
        under = self.user.WindowFromPoint(point)
        if self.user.GetAncestor(under, 2) != self.hwnd:
            raise RuntimeError(f'Click target {label} is obscured by another window; no input sent')
        if not self.user.SetCursorPos(point.x, point.y):
            raise ctypes.WinError(ctypes.get_last_error())
        time.sleep(.06)
        self.focus()

        def button(flags):
            event = self.Input(type=0, mi=self.MouseInput(dwFlags=flags))
            if self.user.SendInput(1, ctypes.byref(event), ctypes.sizeof(event)) != 1:
                raise RuntimeError('SendInput rejected mouse event; possible desktop/UIPI restriction')

        button(0x0002)
        try:
            time.sleep(.09)
        finally:
            button(0x0004)
        self.report['mouseClicks'].append(dict(target=label, designRect=rect,
                                               client=[x, y], screen=[point.x, point.y]))


class Acceptance:
    def __init__(self, args):
        self.args = args
        self.run = uuid.uuid4().hex[:8]
        self.serial = 0
        self.peers = []
        self.identities = {}
        self.channel = ''
        self.match = ''
        self.created = False
        self.cleaning = False
        self.keepalive_at = time.monotonic()
        self.report = dict(runId=self.run, startedAt=datetime.datetime.now().astimezone().isoformat(),
                           scope='one Unity host, two synthetic TCP guests; real Windows SendInput mouse',
                           checks=[], commands=[], wire=[], mouseClicks=[], screenshots={})

    def api(self, path, body=None):
        req = urllib.request.Request(self.args.api.rstrip('/') + path,
            data=None if body is None else json.dumps(body).encode('utf-8'),
            headers={'Content-Type': 'application/json'})
        with urllib.request.urlopen(req, timeout=15) as response:
            return json.load(response)

    def command(self, text):
        receipt = self.api('/api/command', dict(command=text, target='logic',
                                               id=uuid.uuid4().hex, waitMs=1500))
        deadline = time.monotonic() + 15
        while receipt['data']['status'] in ('queued', 'running') and time.monotonic() < deadline:
            time.sleep(.1)
            receipt = self.api('/api/commands/' + receipt['data']['id'])
        self.report['commands'].append(dict(command=text, status=receipt['data']['status']))
        if receipt['data']['status'] != 'completed':
            raise RuntimeError('Game command failed: ' + repr(receipt))

    def game(self, kind, action):
        self.serial += 1
        path = OUT / f'ddz141-{self.run}-{self.serial:03d}-{kind.lower()}.json'
        self.command(f'call {DIAGNOSTIC}.{kind} {action} {path.as_posix()}')
        deadline = time.monotonic() + 8
        while time.monotonic() < deadline:
            error_path = Path(str(path) + '.action-error.txt')
            if error_path.exists():
                raise RuntimeError(error_path.read_text(encoding='utf-8-sig'))
            if path.exists():
                try:
                    data = json.loads(path.read_text(encoding='utf-8-sig'))
                except json.JSONDecodeError:
                    time.sleep(.05)
                    continue
                if data.get('error'):
                    raise RuntimeError(str(data['error']))
                if kind == 'Capture':
                    png = path.with_suffix('.png')
                    if not png.exists() or png.stat().st_size < 8:
                        time.sleep(.1)
                        continue
                    data['screenshotPath'] = str(png)
                self.keepalive()
                return data
            time.sleep(.08)
        raise TimeoutError(f'No fresh diagnostic result/screenshot for {kind} {action}: {path}')

    def keepalive(self):
        if not self.cleaning and self.match and self.peers and time.monotonic() - self.keepalive_at > 8:
            self.keepalive_at = time.monotonic()
            for peer in self.peers:
                self.request(peer, 'ARCADE', channel=self.channel, action='snapshot', matchId=self.match)

    def request(self, peer, command, **fields):
        result, data = peer.request(command, **fields)
        if result != 'OK':
            raise RuntimeError(f'{peer.label}: {command} rejected: {data}')
        return data

    def check(self, name, passed, evidence=None):
        self.report['checks'].append(dict(name=name, passed=bool(passed), evidence=evidence))
        print(('PASS ' if passed else 'FAIL ') + name, flush=True)
        if not passed:
            raise AssertionError(name + ': ' + repr(evidence))

    def wait(self, predicate, description, timeout=8):
        deadline = time.monotonic() + timeout
        data = None
        while time.monotonic() < deadline:
            data = self.game('Table', 'status')
            if predicate(data):
                return data
            time.sleep(.12)
        raise TimeoutError(description + ': ' + repr(data))

    @staticmethod
    def ddz(data):
        return (data.get('state') or {}).get('ddz') or {}

    def action(self, name, allow_disabled=False):
        data = self.wait(lambda d: name in d.get('layout', {}).get('actions', {}) and
                         (allow_disabled or d['layout']['actions'][name]['enabled']),
                         'Action not available: ' + name)
        action = data['layout']['actions'][name]
        self.mouse.click(action['rect'], data['layout'], name)
        return data

    def card(self, card_id):
        data = self.wait(lambda d: not d.get('busy') and not d.get('layout', {}).get('minimized', True)
                         and any(c['cardId'] == card_id for c in d['layout'].get('hand', [])),
                         'Selectable card not available: ' + str(card_id))
        card = next(c for c in data['layout']['hand'] if c['cardId'] == card_id)
        self.mouse.click(card['hit'], data['layout'], 'card:' + str(card_id))

    def selected(self, cards):
        expected = set(cards)
        return self.wait(lambda d: set(d.get('layout', {}).get('selectedCardIds', [])) == expected,
                         'Mouse card selection did not change to ' + repr(cards))

    def capture(self, label):
        data = self.game('Capture', 'status')
        self.report['screenshots'][label] = data['screenshotPath']
        print(label.upper() + '_SCREENSHOT ' + data['screenshotPath'], flush=True)
        return data

    def run_test(self):
        if os.name != 'nt':
            raise RuntimeError('Windows is required; no game state was changed')
        state = self.api('/api/state')['data']['result']
        self.check('Arcade 1.0.41 already loaded',
                   any(m['id'] == 'arcade' and m['version'] == '1.0.41'
                       for m in state.get('modules', [])))
        initial = self.game('Table', 'status')
        self.check('Unity starts outside a room', not (initial.get('state') or {}).get('exists'),
                   initial.get('state'))
        self.check('Original game character ready', state.get('playerReady'),
                   {k: state.get(k) for k in ('scene', 'playerReady', 'position')})
        self.mouse = WindowsMouse(state, self.args, self.report)
        self.created = True  # A failed create command can still finish asynchronously.
        self.game('UI', 'open-ddz')
        self.wait(lambda d: not d['snapshotInFlight'], 'Initial room refresh did not finish')
        self.game('UI', 'create-ddz')
        lobby = self.wait(lambda d: (d.get('state') or {}).get('exists') and
                          d['state'].get('gameType') == 'doudizhu', 'DDZ lobby was not created')
        self.match = lobby['state']['matchId']
        self.channel = lobby['state']['channel']
        self.report['matchId'] = self.match
        self_id = lobby['selfId']
        self.game('Capture', 'hud-put')
        self.wait(lambda d: (d['state'].get('beacon') or {}).get('placed'), 'Host beacon not placed')
        for index in range(2):
            peer = Peer('ddz141-guest' + str(index), self.args.host, self.args.port, 8,
                        self.report['wire'])
            self.peers.append(peer)
            hello = self.request(peer, 'HELLO', nick=f'ddz141-{self.run}-{index}')
            self.identities[hello['sessionId']] = peer
            self.request(peer, 'JOIN', channel=self.channel)
            self.request(peer, 'ARCADE', channel=self.channel, action='join', matchId=self.match,
                         headId=9005)
        full = self.wait(lambda d: len(d['state'].get('players', [])) == 3,
                         'Three room members not observed')
        self.check('Three exact room members joined', full['state']['matchId'] == self.match,
                   full['state']['players'])
        # This setup action is native beacon input. All table interactions below
        # use SendInput, never diagnostic bid/play/select/minimize shortcuts.
        self.game('Beacon', 'live-host-menu')
        time.sleep(.6)
        self.game('Beacon', 'live-host-start')
        bidding = self.wait(lambda d: (d.get('state') or {}).get('phase') == 'bidding' and
                            self.ddz(d).get('turnId') == self_id and not d.get('busy'),
                            'Host bidding turn did not arrive')
        self.check('17-card bidding layout hides bottom cards',
                   len(self.ddz(bidding).get('hand', [])) == 17 and
                   self.ddz(bidding).get('bottom') == [] and
                   len(bidding.get('layout', {}).get('hand', [])) == 17, bidding)
        baseline = self.capture('before')
        self.action('bid3')
        playing = self.wait(lambda d: (d.get('state') or {}).get('phase') == 'playing' and
                            self.ddz(d).get('landlordId') == self_id and not d.get('busy'),
                            'OS bid3 click did not choose the host as landlord')
        self.check('Expanded table owns native modal and front uGUI shield',
                   playing.get('input', {}).get('blocked') and
                   playing['input'].get('nativeModalHeld') and
                   playing['input'].get('raycastShield') and
                   playing['input'].get('sortingOrder') == 32767 and
                   not playing['input'].get('error'), playing.get('input'))
        seats = playing['layout'].get('seats', [])
        self.check('Game avatars load and only landlord has crown',
                   len(seats) == 3 and all(s.get('avatarLoaded') for s in seats) and
                   [s['id'] for s in seats if s.get('landlord')] == [self_id], seats)
        hand = self.ddz(playing)['hand']
        self.check('OS bid3 yields 20-card landlord and three bottom cards',
                   len(hand) == 20 and len(self.ddz(playing).get('bottom', [])) == 3 and
                   len(playing['layout']['hand']) == 20, playing)
        chosen, second = sorted(hand)[:2]
        self.card(chosen)
        selected = self.selected([chosen])
        self.check('OS card click selects the exact card', True, selected['layout']['selectedCardIds'])
        self.card(chosen)
        self.selected([])
        self.check('Second OS card click cancels selection', True)
        self.card(chosen)
        self.selected([chosen])
        self.card(second)
        self.selected([chosen, second])
        self.action('clear')
        self.selected([])
        self.check('OS clear button clears multiple selected cards', True)
        self.card(chosen)
        self.selected([chosen])
        self.action('minimize')
        minimized = self.wait(lambda d: d.get('layout', {}).get('minimized') is True,
                              'OS minimize click did not collapse table')
        stamp = minimized['state']['serverNowMs']
        stable = self.wait(lambda d: d['state'].get('serverNowMs', 0) > stamp,
                           'No new server snapshot while minimized', timeout=6)
        self.check('Minimized table stays collapsed across a fresh server snapshot',
                   stable['layout']['minimized'] and stable['state'].get('matchId') == self.match
                   and set(stable['layout']['selectedCardIds']) == {chosen}, stable)
        released = self.wait(lambda d: not d.get('input', {}).get('blocked'),
                             'Native input did not release after minimize')
        self.check('Minimizing releases native modal and uGUI shield',
                   not released['input'].get('nativeModalHeld') and
                   not released['input'].get('raycastShield'), released['input'])
        self.action('reopen')
        reopened = self.wait(lambda d: not d.get('layout', {}).get('minimized', True),
                             'OS reopen click did not restore table')
        self.check('OS reopen preserves the exact selected card',
                   set(reopened['layout']['selectedCardIds']) == {chosen}, reopened['layout'])
        self.check('Reopening reacquires native input lock',
                   reopened.get('input', {}).get('blocked') and
                   reopened['input'].get('nativeModalHeld') and
                   reopened['input'].get('raycastShield'), reopened.get('input'))
        self.capture('landlord')
        self.check('Native pointer hits the input shield while selecting cards',
                   reopened['input'].get('topRaycastIsShield'), reopened['input'])
        self.action('play')
        played = self.wait(lambda d: self.ddz(d).get('lastPlayerId') == self_id and
                          self.ddz(d).get('lastCards') == [chosen] and
                          len(self.ddz(d).get('hand', [])) == 19, 'OS play click did not play selected card')
        self.check('OS play sends precisely the selected card', chosen not in self.ddz(played)['hand'],
                   self.ddz(played))
        own_seat = next(s for s in played['layout']['seats'] if s['id'] == self_id)
        self.check('Own played card appears above action buttons',
                   own_seat['playedCards'] == [chosen] and
                   all(r['y'] + r['height'] < 432 for r in own_seat['playedCardRects']), own_seat)
        for _ in range(2):
            turn = self.wait(lambda d: self.ddz(d).get('turnId') in self.identities,
                             'Synthetic opponent turn missing')
            owner = self.ddz(turn)['turnId']
            version = turn['state']['version']
            self.request(self.identities[owner], 'ARCADE', channel=self.channel, action='pass',
                         matchId=self.match)
            self.wait(lambda d: d['state'].get('version', 0) > version,
                      'Synthetic opponent pass not received')
        leader = self.wait(lambda d: self.ddz(d).get('turnId') == self_id and
                          not self.ddz(d).get('canPass') and not d.get('busy'),
                          'Two opponent passes did not return lead to host')
        self.check('Pass button is disabled when leading a new trick',
                   not leader['layout']['actions']['pass']['enabled'], leader['layout']['actions']['pass'])
        self.action('pass', allow_disabled=True)
        time.sleep(.3)
        unchanged = self.game('Table', 'status')
        self.check('Clicking disabled pass keeps host turn and hand unchanged',
                   self.ddz(unchanged).get('turnId') == self_id and
                   self.ddz(unchanged).get('hand') == self.ddz(leader)['hand'] and
                   unchanged['state']['version'] == leader['state']['version'] and
                   not unchanged['layout']['actions']['pass']['enabled'], unchanged)
        after = self.capture('post')
        self.check('Original scene and position unchanged by table UI',
                   after.get('scene') == baseline.get('scene') and
                   after.get('player') == baseline.get('player'),
                   dict(beforeScene=baseline.get('scene'), afterScene=after.get('scene'),
                        beforePosition=baseline.get('player'), afterPosition=after.get('player')))
        self.action('leave')
        final = self.wait(lambda d: not (d.get('state') or {}).get('exists') and
                          not d.get('tableVisible'), 'OS leave did not clear private room/table')
        self.check('OS leave closes table and room', True, final)

    def cleanup(self):
        self.cleaning = True
        errors = []
        if self.created:
            try:
                self.game('UI', 'leave')
                self.wait(lambda d: not (d.get('state') or {}).get('exists') and
                          not d.get('tableVisible'), 'Cleanup left a room/table behind')
            except Exception as error:
                errors.append('Unity leave: ' + str(error))
        for peer in self.peers:
            try:
                self.request(peer, 'LEAVE', channel=self.channel)
            except Exception as error:
                errors.append(peer.label + ' channel leave: ' + str(error))
            finally:
                try:
                    peer.close()
                except Exception as error:
                    errors.append(peer.label + ' socket close: ' + str(error))
        self.report['cleanupErrors'] = errors

    def main(self):
        OUT.mkdir(exist_ok=True)
        try:
            self.run_test()
        except Exception as error:
            self.report['error'] = str(error)
            self.report['traceback'] = traceback.format_exc()
            print(self.report['traceback'], flush=True)
        finally:
            self.cleanup()
            self.report['passed'] = bool(self.report['checks']) and not self.report.get('error') and \
                not self.report['cleanupErrors'] and all(c['passed'] for c in self.report['checks'])
            path = OUT / 'ddz141-ui-live-report.json'
            path.write_text(json.dumps(self.report, ensure_ascii=False, indent=2), encoding='utf-8')
            print('REPORT ' + str(path), flush=True)
            print(json.dumps(dict(passed=self.report['passed'], checks=len(self.report['checks']),
                                  error=self.report.get('error'), cleanupErrors=self.report['cleanupErrors']),
                             ensure_ascii=False), flush=True)
        return 0 if self.report['passed'] else 1


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--api', default='http://127.0.0.1:8080')
    parser.add_argument('--host', default='127.0.0.1')
    parser.add_argument('--port', type=int, default=9000)
    parser.add_argument('--pid', type=int)
    parser.add_argument('--hwnd', type=lambda value: int(value, 0))
    parser.add_argument('--window-title')
    return Acceptance(parser.parse_args()).main()


if __name__ == '__main__':
    sys.exit(main())
