"""One real Unity client + two TCP guests: native DDZ entry, beacon and table."""
import json
import subprocess
import sys
import time
import traceback
from pathlib import Path
from arcade_beacon_tcp_smoke import Peer

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / 'artifacts'
report = {'checks': [], 'wire': []}
peers = []

def check(name, condition, evidence=None):
    report['checks'].append(dict(name=name, passed=bool(condition), evidence=evidence))
    print(('PASS ' if condition else 'FAIL ') + name, flush=True)
    if not condition:
        raise AssertionError(name + ': ' + str(evidence))

def game(kind, action, name):
    path = OUT / ('ddz138-' + name + '.json')
    stamp = path.stat().st_mtime_ns if path.exists() else None
    command = f'call ArcadeModule.ArcadeAcceptance138.{kind} {action} {path.as_posix()}'
    result = subprocess.run(['powershell.exe', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', str(ROOT/'Invoke-GameCommand.ps1'), '-Command', command], cwd=ROOT, capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=25)
    if result.returncode:
        raise RuntimeError(result.stderr)
    if kind == 'Capture':
        time.sleep(3.5)
    deadline = time.monotonic() + 8
    while time.monotonic() < deadline:
        if path.exists() and path.stat().st_mtime_ns != stamp:
            data = json.loads(path.read_text(encoding='utf-8-sig'))
            if data.get('error'):
                raise RuntimeError(data['error'])
            return data
        time.sleep(.1)
    raise RuntimeError('No diagnostic result: ' + result.stdout[-1500:])

def request(peer, command, **fields):
    cmd, data = peer.request(command, **fields)
    if cmd != 'OK':
        raise RuntimeError(str(data))
    return data

try:
    game('UI', 'coop-ddz', 'coop')
    time.sleep(.5)
    before = game('UI', 'status', 'before-drag')
    def check_layout(data):
        horizontal = next(s for s in data['scrolls'] if s['horizontal'])
        cards = data['cards']
        rows = [sum(p['y'] for p in card['contentCorners']) / 4 for card in cards]
        return horizontal['contentWidth'] > 1400 and len(cards) == 4 and max(rows) - min(rows) < 1
    check('Four native cards stay in one horizontal row', check_layout(before), before['scrolls'])
    game('UI', 'drag-card-right', 'drag')
    time.sleep(.8)
    dragged = game('UI', 'status', 'after-drag')
    horizontal = [s for s in dragged['scrolls'] if s['horizontal']]
    check('Native horizontal pointer drag reaches last card', bool(horizontal) and max(s['position'] for s in horizontal) > .9, horizontal)
    game('Capture', 'status', 'fourth-card')
    stable = game('UI', 'status', 'stable-right')
    check('Fourth card stays on first row after delayed canvas layout', check_layout(stable), stable['scrolls'])
    game('UI', 'drag-card-left', 'drag-left')
    left = game('UI', 'status', 'after-left')
    check('Pointer drag returns to first card', any(s['horizontal'] and s['position'] < .1 for s in left['scrolls']))
    game('UI', 'drag-card-right', 'drag-right-again')
    clicked = game('UI', 'press-ddz-card', 'card-click')
    check('Fourth native card opens DDZ with capacity three', clicked['selectedGameType'] == 'doudizhu' and clicked['maxPlayers'] == 3 and clicked['custom'])
    game('UI', 'create-ddz', 'create')
    time.sleep(.8)
    lobby = game('UI', 'status', 'lobby-one')
    state = lobby['state']
    match = state['matchId']
    channel = state['channel']
    check('Real client creates DDZ lobby and cannot start alone', state['gameType'] == 'doudizhu' and len(state['players']) == 1 and not lobby['startAllowed'])
    held = game('Beacon', 'status', 'carry')
    check('Original carry beacon exists', held.get('exists') and held.get('ownsNativeBeacon') and held.get('stat') == 'HasPickedUp', held.get('stat'))
    game('Capture', 'hud-put', 'put')
    placed = game('UI', 'status', 'placed')
    check('Original put button publishes DDZ beacon', placed['state']['beacon']['placed'])
    for i in range(2):
        p = Peer('guest'+str(i), '127.0.0.1', 9000, 5, report['wire'])
        peers.append(p)
        request(p, 'HELLO', nick='斗地主验收'+str(i))
        request(p, 'JOIN', channel=channel)
        request(p, 'ARCADE', channel=channel, action='join', matchId=match, headId=9005)
    time.sleep(.6)
    game('Beacon', 'live-host-view', 'view')
    full = game('UI', 'status', 'lobby-three')
    check('Original View opens exact room with three members', full['state']['matchId'] == match and len(full['state']['players']) == 3 and full['membersOnly'])
    baseline = game('Capture', 'status', 'members')
    game('Beacon', 'live-host-start', 'start')
    time.sleep(.8)
    bidding = game('Table', 'status', 'bidding')
    check('All Together opens private 17-card bidding table', bidding['state']['phase'] == 'bidding' and len(bidding['state']['ddz']['hand']) == 17 and bidding['tableVisible'])
    check('Bottom cards stay hidden until landlord chosen', bidding['state']['ddz']['bottom'] == [])
    game('Table', 'bid3', 'bid')
    time.sleep(.5)
    playing = game('Table', 'status', 'playing')
    check('Real client bid chooses landlord with 20 cards', playing['state']['phase'] == 'playing' and playing['state']['ddz']['landlordId'] == playing['selfId'] and len(playing['state']['ddz']['hand']) == 20)
    scene = game('Capture', 'status', 'table')
    check('DDZ start leaves player at original position', scene['scene'] == baseline['scene'] and scene['player'] == baseline['player'], {'before': baseline['player'], 'after': scene['player']})
    game('Table', 'play-low', 'play')
    time.sleep(.5)
    played = game('Table', 'status', 'played')
    check('Real client play removes owned card', len(played['state']['ddz']['hand']) == 19 and len(played['state']['ddz']['lastCards']) == 1)
    peers[0].close()
    peers[0] = None
    time.sleep(.5)
    cancelled = game('Table', 'status', 'cancelled')
    check('Disconnect cancels local table without podium', cancelled['state']['phase'] == 'cancelled' and cancelled['tableVisible'])
    game('Table', 'leave', 'leave')
    time.sleep(.5)
    final = game('Table', 'status', 'final')
    check('Leave closes table and clears room state', not final['tableVisible'] and not (final['state'] or {}).get('exists'))
    report['passed'] = True
except Exception:
    report['passed'] = False
    report['error'] = traceback.format_exc()
    print(report['error'], flush=True)
finally:
    for p in peers:
        if p:
            p.close()
    (OUT/'doudizhu-live-report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
sys.exit(0 if report['passed'] else 1)
