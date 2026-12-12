#!/usr/bin/env python3
"""Four-peer real TCP multi-room regression; imports the shared beacon smoke Peer.

No startup/deployment. All mutations target one random isolated channel.
python tools/arcade_rooms_tcp_smoke.py --host 127.0.0.1 --port 19091 --report artifacts/rooms-tcp.json
"""
import argparse
import datetime
import json
import math
from pathlib import Path
import sys
import uuid
from arcade_beacon_tcp_smoke import Peer


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--host', default='127.0.0.1')
    parser.add_argument('--port', type=int, default=19091)
    parser.add_argument('--timeout', type=float, default=5)
    parser.add_argument('--report', type=Path)
    args = parser.parse_args()
    if not 1 <= args.port <= 65535 or not math.isfinite(args.timeout) or args.timeout <= 0:
        parser.error('invalid port or timeout')
    tag = uuid.uuid4().hex[:16]
    channel = 'rooms-smoke-' + tag
    report = dict(startedUtc=datetime.datetime.now(datetime.timezone.utc).isoformat(),
                  host=args.host, port=args.port, channel=channel, checks=[], wire=[])
    peers, joined = [], []

    def check(name, value, evidence=None):
        report['checks'].append(dict(name=name, passed=bool(value), evidence=evidence))
        print(('PASS ' if value else 'FAIL ') + name)
        if not value:
            raise RuntimeError(name + ': ' + json.dumps(evidence, ensure_ascii=True))

    def ok(peer, command, **payload):
        cmd, body = peer.request(command, **payload)
        if cmd != 'OK':
            raise RuntimeError(f'{peer.label} {command}: {body}')
        return body

    def arcade(peer, action, **payload):
        return ok(peer, 'ARCADE', channel=channel, action=action, **payload)

    def denied(peer, name, code, action, **payload):
        cmd, body = peer.arcade(channel, action, **payload)
        check(name, cmd == 'ERR' and body.get('code') == code, body)

    def chat(sender, receiver, label):
        text = label + '-' + tag
        body = ok(sender, 'MSG', channel=channel, text=text)
        cmd, message = receiver.wait(lambda cmd, body: cmd == 'MSG' and body.get('channel') == channel and body.get('text') == text)
        check(label, body.get('delivered', 0) >= 1 and message.get('text') == text, body)

    try:
        for label in ('host-a', 'host-b', 'guest-a', 'guest-b'):
            p = Peer(label, args.host, args.port, args.timeout, report['wire']); peers.append(p)
            hello = ok(p, 'HELLO', nick='rs-' + label + '-' + tag)
            p.identity = hello['sessionId']
            ok(p, 'JOIN', channel=channel); joined.append(p)
        a, b, c, d = peers
        idle = arcade(a, 'snapshot')
        check('isolated channel initially empty', idle['arcade'].get('exists') is False and idle.get('rooms') == [], idle)
        sa = arcade(a, 'create')['arcade']; ra = sa['matchId']
        sb = arcade(b, 'create')['arcade']; rb = sb['matchId']
        check('two independent rooms coexist', ra != rb and sa['hostId'] == a.identity and sb['hostId'] == b.identity)
        ba = dict(scene='TCP_rooms', ownerId=9223372036854775807, placed=True, x=1.25, y=2.5, z=-3.75, yaw=90)
        bb = dict(ba, ownerId=9223372036854775806, x=8.125, yaw=270)
        pa = arcade(a, 'beacon', matchId=ra, beacon=ba)['arcade']
        pb = arcade(b, 'beacon', matchId=rb, beacon=bb)['arcade']
        check('separate beacons preserve Int64 and placement', pa['beacon'] == ba and pb['beacon'] == bb)
        event = c.wait(lambda cmd, body: cmd == 'ARCADE_EVENT' and body.get('type') == 'beacon' and body.get('arcade', {}).get('matchId') == rb)[1]
        rooms = {r['matchId']: r for r in event.get('rooms', [])}
        check('broadcast directory contains both beacons and titles', len(rooms) == 2 and rooms[ra]['beacon'] == ba and rooms[rb]['beacon'] == bb and all(r.get('hostName') and r.get('exists') and r.get('channel') == channel and r.get('serverNowMs') for r in rooms.values()) and event.get('serverNowMs'), event)
        check('visitor defaults idle with full directory', arcade(c, 'snapshot')['arcade'].get('exists') is False)
        check('explicit view does not join', arcade(c, 'snapshot', matchId=ra)['arcade']['players'] == pa['players'])
        denied(c, 'missing target rejected', 'match_id_required', 'join')
        denied(c, 'stale target rejected', 'stale_arcade', 'join', matchId='stale-' + tag)
        ca = arcade(c, 'join', matchId=ra)['arcade']; db = arcade(d, 'join', matchId=rb)['arcade']
        check('targeted membership isolated', {p['id'] for p in ca['players']} == {a.identity, c.identity} and {p['id'] for p in db['players']} == {b.identity, d.identity})
        denied(c, 'single member cannot join another room', 'already_in_arcade', 'join', matchId=rb)
        denied(c, 'cross-room start rejected', 'not_arcade_player', 'start', matchId=rb)
        denied(c, 'cross-room beacon rejected', 'not_arcade_player', 'beacon', matchId=rb, beacon=ba)
        denied(c, 'nonhost cannot start own room', 'not_arcade_host', 'start', matchId=ra)
        chat(a, d, 'chat across rooms before start')
        before = arcade(b, 'snapshot')['arcade']
        running = arcade(a, 'start', matchId=ra)['arcade']
        after = arcade(b, 'snapshot')['arcade']
        check('start clears only targeted beacon', running['phase'] == 'running' and running['beacon'] is None and after['phase'] == 'lobby' and after['beacon'] == bb and after['version'] == before['version'], after)
        rb_running = arcade(b, 'start', matchId=rb)['arcade']
        ra_running = arcade(a, 'snapshot')['arcade']
        check('both same-channel games run independently', rb_running['phase'] == 'running' and ra_running['phase'] == 'running' and ra_running['version'] == running['version'])
        left = arcade(c, 'leave', matchId=ra)['arcade']
        check('leave reply clears selection', left['exists'] is False and left['phase'] == 'idle', left)
        check('other running room survives leave', arcade(b, 'snapshot')['arcade']['version'] == rb_running['version'])
        new_room = arcade(c, 'create')['arcade']['matchId']
        check('leave releases player for new room', new_room not in (ra, rb))
        arcade(c, 'leave', matchId=new_room)
        check('new room removed from full directory', new_room not in {r['matchId'] for r in arcade(c, 'snapshot')['rooms']})
        ok(a, 'LEAVE', channel=channel); joined.remove(a)
        ok(a, 'JOIN', channel=channel); joined.append(a)
        check('channel leave releases current membership', arcade(a, 'snapshot')['arcade']['exists'] is False)
        chat(b, c, 'chat remains connected after game leave')
        arcade(d, 'leave', matchId=rb)
        arcade(b, 'leave', matchId=rb)
        check('four connections remain usable', all(ok(p, 'LIST') is not None for p in peers))
    except (OSError, ValueError, KeyError, TypeError, RuntimeError) as exc:
        report['checks'].append(dict(name='execution', passed=False, evidence=f'{type(exc).__name__}: {exc}'))
        print('FAIL execution: ' + str(exc))
    finally:
        for p in joined:
            try:
                ok(p, 'LEAVE', channel=channel)
                report['checks'].append(dict(name='cleanup ' + p.label, passed=True))
            except (OSError, ValueError, KeyError, TypeError, RuntimeError) as exc:
                report['checks'].append(dict(name='cleanup ' + p.label, passed=False, evidence=str(exc)))
        for p in peers:
            p.close()
    report['passed'] = bool(report['checks']) and all(c['passed'] for c in report['checks'])
    report['finishedUtc'] = datetime.datetime.now(datetime.timezone.utc).isoformat()
    if args.report:
        args.report.parent.mkdir(parents=True, exist_ok=True)
        args.report.write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(f"{'PASS' if report['passed'] else 'FAIL'}: {sum(c['passed'] for c in report['checks'])}/{len(report['checks'])} checks")
    return 0 if report['passed'] else 1


if __name__ == '__main__':
    sys.exit(main())
