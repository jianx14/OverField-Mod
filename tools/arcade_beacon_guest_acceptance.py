"""One local Unity guest clicks native buttons; TCP host is synthetic.

Tests staged 1.0.39 without publishing it. Also exercises local host placement.
"""
import json
import sys
import time
import traceback
import urllib.request
import uuid
from pathlib import Path
from arcade_beacon_tcp_smoke import Peer

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / 'artifacts'
RUN = uuid.uuid4().hex[:8]
report = {'checks': [], 'wire': [], 'commands': [], 'scope': 'one Unity client, one synthetic TCP host; native pointer events'}
peer = None
serial = 0

def api(path, body=None):
    request = urllib.request.Request('http://127.0.0.1:8080' + path,
        data=None if body is None else json.dumps(body).encode(),
        headers={'Content-Type': 'application/json'})
    with urllib.request.urlopen(request, timeout=20) as response:
        return json.load(response)

def command(text):
    receipt = api('/api/command', {'command': text, 'target': 'logic', 'id': uuid.uuid4().hex, 'waitMs': 1500})
    deadline = time.monotonic() + 15
    while receipt['data']['status'] in ('queued', 'running') and time.monotonic() < deadline:
        time.sleep(.1)
        receipt = api('/api/commands/' + receipt['data']['id'])
    report['commands'].append({'command': text, 'status': receipt['data']['status']})
    if receipt['data']['status'] != 'completed':
        raise RuntimeError(str(receipt))

def game(kind, action):
    global serial
    serial += 1
    path = OUT / f'beacon139-{RUN}-{serial:03d}-{kind.lower()}.json'
    command(f'call ArcadeModule.ArcadeAcceptance139Fix.{kind} {action} {path.as_posix()}')
    if kind == 'Capture':
        error_path = Path(str(path) + '.action-error.txt')
        if error_path.exists():
            raise RuntimeError(error_path.read_text(encoding='utf-8-sig'))
        return {'capturePath': str(path)}
    deadline = time.monotonic() + 5
    while not path.exists() and time.monotonic() < deadline:
        time.sleep(.1)
    data = json.loads(path.read_text(encoding='utf-8-sig'))
    if data.get('error'):
        raise RuntimeError(data['error'])
    return data

def check(name, passed, evidence=None):
    report['checks'].append({'name': name, 'passed': bool(passed), 'evidence': evidence})
    print(('PASS ' if passed else 'FAIL ') + name, flush=True)
    if not passed:
        raise AssertionError(name + ': ' + str(evidence))

def request(cmd, **fields):
    result, data = peer.request(cmd, **fields)
    if result != 'OK':
        raise RuntimeError(str(data))
    return data

def wait_state(predicate):
    deadline = time.monotonic() + 8
    while time.monotonic() < deadline:
        data = game('Table', 'status')
        if data.get('state') is not None and predicate(data['state']):
            return data['state']
        time.sleep(.15)
    raise TimeoutError('Unity room state did not converge: ' + str(data))

def world():
    data = api('/api/state')['data']['result']
    return {k: data.get(k) for k in ('scene', 'playerReady', 'playerName', 'position')}

def wait_beacon(predicate):
    deadline = time.monotonic() + 8
    while True:
        data = game('Beacon', 'status')
        if predicate(data) or time.monotonic() >= deadline:
            return data
        time.sleep(.3)

try:
    # Assembly bootstrap invokes the existing loader on the Unity main thread.
    bootstrap = ROOT / 'artifacts/arcade139-bootstrap/bin/Release/net6.0/Arcade139Bootstrap.dll'
    stage = ROOT / 'artifacts/arcade139-staging/ArcadeModule.dll'
    modules = api('/api/state')['data']['result']['modules']
    if not any(m['id'] == 'arcade' and m['version'] == '1.0.39' for m in modules):
        command('call System.Reflection.Assembly.LoadFile ' + bootstrap.as_posix())
        command('call Arcade139Bootstrap.Load ' + stage.as_posix())
    modules = api('/api/state')['data']['result']['modules']
    check('Staged 1.0.39 loaded locally', any(m['id'] == 'arcade' and m['version'] == '1.0.39' for m in modules))
    initial = wait_state(lambda s: True)
    check('Unity starts outside a room', not initial.get('exists'), initial)
    channel = initial['channel']
    before = world()
    check('Original game character is active before test', before['playerReady'], before)
    peer = Peer('beacon139-host', '127.0.0.1', 9000, 8, report['wire'])
    request('HELLO', nick='beacon139-pointer-host')
    request('JOIN', channel=channel)
    for cycle, game_type in enumerate(('blocks', 'doudizhu', 'blocks')):
        empty = game('Beacon', 'status')
        match = request('ARCADE', channel=channel, action='create', gameType=game_type)['arcade']['matchId']
        position = world()['position']
        request('ARCADE', channel=channel, action='beacon', matchId=match, beacon={
            'scene': before['scene'], 'ownerId': 987613901 + cycle, 'placed': True,
            'x': position['x'] + 1.5, 'y': position['y'], 'z': position['z'], 'yaw': 180})
        remote = wait_beacon(lambda d: any(r['matchId'] == match and r['exists'] for r in d['remotes']))
        check(f'{game_type}/{cycle}: directory contains native remote beacon',
              any(r['matchId'] == match and r['exists'] for r in remote['remotes']), remote)
        game('Beacon', 'live-press-join:' + match)
        # Opening the interaction panel can animate/disable its input for this frame.
        time.sleep(.6)
        if game('Table', 'status')['state'].get('matchId') != match:
            game('Beacon', 'live-press-join:' + match)
        joined = wait_state(lambda s: s.get('matchId') == match and len(s.get('players', [])) == 2)
        current = game('Beacon', 'status')
        check(f'{game_type}/{cycle}: pointer click joined exact room', joined['gameType'] == game_type, joined)
        check(f'{game_type}/{cycle}: old directory beacon recycled exactly once',
              current['nativeRecycleCalls'] - remote['nativeRecycleCalls'] == 1 and
              not any(r['matchId'] == match for r in current['remotes']) and current['exists'], current)
        now = world()
        check(f'{game_type}/{cycle}: character remains in original world after joining',
              now['playerReady'] and now['scene'] == before['scene'], now)
        game('UI', 'leave')
        wait_state(lambda s: not s.get('exists'))
        request('ARCADE', channel=channel, action='leave', matchId=match)
        # Idle clients refresh their room directory on a timer, not on a private DDZ event.
        clean = wait_beacon(lambda d: not d['exists'] and not d['remotes'])
        check(f'{game_type}/{cycle}: leave and host dissolution remove all test beacons',
              not clean['exists'] and not clean['remotes'], clean)
        check(f'{game_type}/{cycle}: complete lifecycle has three native recycles',
              clean['nativeRecycleCalls'] - empty['nativeRecycleCalls'] == 3, clean)
    # Exercise host placement through its actual native HUD button as well.
    game('UI', 'create-ddz')
    wait_state(lambda s: s.get('exists') and s.get('gameType') == 'doudizhu')
    game('Capture', 'hud-put')
    time.sleep(.5)
    placed = game('Beacon', 'status')
    check('Native host HUD places beacon', placed['stat'] == 'HasPutDown', placed)
    game('Beacon', 'live-host-menu')
    time.sleep(.6)
    game('Beacon', 'live-host-pick')
    picked = wait_beacon(lambda d: d.get('stat') == 'HasPickedUp' and d['carryUI']['visible'])
    check('Native interaction picks the host beacon up again',
          picked.get('stat') == 'HasPickedUp' and picked['carryUI']['visible'], picked)
    game('Capture', 'hud-put')
    time.sleep(.4)
    replaced = game('Beacon', 'status')
    check('Native pick and re-place remain operational', replaced['stat'] == 'HasPutDown', replaced)
    game('UI', 'leave')
    wait_state(lambda s: not s.get('exists'))
    final_beacon = game('Beacon', 'status')
    check('Host cleanup recycles only once', final_beacon['nativeRecycleCalls'] - replaced['nativeRecycleCalls'] == 1, final_beacon)
    final_world = world()
    check('Original world remains active after all guest and host cycles',
          final_world['playerReady'] and final_world['scene'] == before['scene'], final_world)
except Exception as error:
    report['error'] = str(error)
    report['traceback'] = traceback.format_exc()
    print(report['traceback'], flush=True)
finally:
    try:
        game('UI', 'leave')
    except Exception as error:
        report['cleanupError'] = str(error)
    if peer:
        try:
            request('LEAVE', channel=channel)
        except Exception as error:
            report['peerCleanupError'] = str(error)
        peer.close()
    report['passed'] = bool(report['checks']) and not report.get('error') and all(c['passed'] for c in report['checks'])
    (OUT / 'beacon139-guest-live-report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps({'passed': report['passed'], 'checks': len(report['checks']), 'error': report.get('error')}, ensure_ascii=False), flush=True)
sys.exit(0 if report['passed'] else 1)
