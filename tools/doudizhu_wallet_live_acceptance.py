"""Arcade 1.0.42 wallet acceptance: one actual Unity host + two synthetic TCP guests.

Uses the native diagnostic API, with no OS clicks. Requires the existing Unity
client, API/TCP servers and ArcadeAcceptance142Final; starts outside a room. Plays one
real match to empty_hand, earning the host up to 500 beans under the table's
lowest-balance cap (500 when the existing baseline is at least 500). Never
writes/resets the wallet, submits fabricated snapshots, or reloads modules. Rebuild/hotload coverage
belongs to the separate wallet verification and external deployment checks.

Run only when live acceptance is authorized:
    python tools/doudizhu_wallet_live_acceptance.py

The test has a 180-second budget and eight-second turn waits. Mandatory cleanup is
attempted even after the budget expires. All wallet disk access is read-only.
"""
import argparse
import datetime
import json
from pathlib import Path
import shutil
import time
import traceback

import doudizhu_ui_live_acceptance as module


module.DIAGNOSTIC = 'ArcadeModule.ArcadeAcceptance142Release'
OUT = module.OUT
BUDGET_SECONDS = 180
TURN_TIMEOUT = 8
SYNTHETIC_GUEST_BALANCES = (500, 10000)


class WalletAcceptance(module.Acceptance):
    def remaining(self, timeout=TURN_TIMEOUT):
        remaining = self.deadline - time.monotonic()
        if remaining <= 0:
            raise TimeoutError('142 wallet acceptance exceeded its 180-second test budget')
        return min(timeout, remaining)

    def table_wait(self, predicate, description):
        data = self.wait(predicate, description, timeout=self.remaining())
        self.remaining()
        return data

    def wallet(self, table, expected_balance, label, settlement=None):
        root = table.get('wallet') or {}
        layout = (table.get('layout') or {}).get('wallet') or {}
        self.check(label,
                   type(root.get('balance')) is int and root['balance'] == expected_balance and
                   root.get('error') == '' and layout.get('balance') == expected_balance and
                   layout.get('error') == '' and
                   (settlement is None or
                    root.get('lastSettlement') == settlement == layout.get('lastSettlement')),
                   dict(root=root, layout=layout))
        return root

    def disk_balance(self, wallet, expected_balance, label):
        # Read only the documented balance. Do not depend on ledger internals, or
        # repair, replace, truncate, delete, restore or initialize the user's file.
        storage_path = wallet.get('storagePath')
        self.check(label + ': storagePath is explicit and absolute',
                   isinstance(storage_path, str) and bool(storage_path) and
                   Path(storage_path).is_absolute(), storage_path)
        document = json.loads(Path(storage_path).read_text(encoding='utf-8-sig'))
        self.check(label + ': disk balance matches diagnostics',
                   type(document.get('balance')) is int and
                   document['balance'] == expected_balance,
                   dict(storagePath=storage_path, balance=document.get('balance')))

    def capture142(self, label):
        # Reuse the existing asynchronous Unity capture. Keep its original file
        # intact and give the report a 142-prefixed screenshot for this run.
        self.remaining()
        data = self.capture(label)
        source = Path(data['screenshotPath'])
        target = OUT / f'ddz142-{self.run}-{label}.png'
        with source.open('rb') as src, target.open('xb') as dst:
            shutil.copyfileobj(src, dst)
        self.report['screenshots'][label] = str(target)
        self.report.setdefault('sourceScreenshots', {})[label] = str(source)
        print(label.upper() + '_142_SCREENSHOT ' + str(target), flush=True)
        self.remaining()
        return data

    def run_test(self):
        self.report.update(
            mode='live Unity diagnostic/native API; no OS clicks',
            scope='one actual Unity host + two synthetic TCP guests; native diagnostic API; no OS clicks',
            limitations=['Not an OS mouse/EventSystem dispatch test',
                         'One actual Unity client, two synthetic TCP guests',
                         'Module rebuild/hotload checked separately; this script never reloads modules'],
            walletPolicy='Read existing baseline; one normal match adds capped winnings; never reset or edit wallet storage',
            budgetSeconds=BUDGET_SECONDS, turnTimeoutSeconds=TURN_TIMEOUT,
            actions=[], snapshots=[])
        self.remaining()
        state = self.api('/api/state')['data']['result']
        self.check('Arcade 1.0.42 loaded in actual Unity',
                   any(m.get('id') == 'arcade' and m.get('version') == '1.0.42'
                       for m in state.get('modules', [])), state.get('modules'))
        initial = self.game('Table', 'status')
        self.check('Unity starts outside a room',
                   not (initial.get('state') or {}).get('exists'), initial.get('state'))
        self.check('Original game character is ready', state.get('playerReady'))
        initial_wallet = initial.get('wallet') or {}
        baseline = initial_wallet.get('balance')
        self.check('Existing wallet baseline is readable without reset',
                   type(baseline) is int and baseline > 0 and initial_wallet.get('error') == '',
                   initial_wallet)
        self.report['baselineWallet'] = initial_wallet
        self.report['baselineBalance'] = baseline
        settlement_cap = min(baseline, *SYNTHETIC_GUEST_BALANCES)
        # One farmer pays one unit; landlord collects two units. The frozen cap
        # covers the landlord's maximum loss, so halve it before capping a unit.
        expected_unit = min(100 * 3 * 1, settlement_cap // 2)
        expected_delta = expected_unit * 2
        expected_balance = baseline + expected_delta
        self.report.update(syntheticGuestBeanBalances=list(SYNTHETIC_GUEST_BALANCES),
                           settlementCap=settlement_cap, expectedUnit=expected_unit,
                           expectedDelta=expected_delta)
        self.check('Poorest guest cap actually reduces the uncapped bid3 settlement',
                   expected_unit < 300 and expected_delta < 600,
                   dict(uncappedDelta=600, cappedDelta=expected_delta, cap=settlement_cap))
        self.disk_balance(initial_wallet, baseline, 'Initial wallet')

        self.remaining()
        self.created = True  # A timed-out creation can still complete in Unity.
        self.game('UI', 'open-ddz')
        self.table_wait(lambda d: not d['snapshotInFlight'],
                        'Initial room snapshot did not finish before create')
        # Use the regular Create callback after selecting DDZ above. The
        # create-ddz diagnostic selects again and clears the runtime snapshot.
        # A background request can also occupy Send between diagnostic calls;
        # retry only while the host is still outside a room.
        lobby = None
        for attempt in range(3):
            self.table_wait(lambda d: not d['snapshotInFlight'] and not d['busy'],
                            'Room request remained in flight before create')
            self.game('UI', 'create')
            try:
                lobby = self.wait(lambda d: (d.get('state') or {}).get('exists') and
                                  d['state'].get('gameType') == 'doudizhu',
                                  'No actual Unity DDZ lobby', timeout=self.remaining(2))
                break
            except TimeoutError:
                if attempt == 2:
                    raise
        assert lobby is not None
        self.match = lobby['state']['matchId']
        self.channel = lobby['state']['channel']
        self_id = lobby['selfId']
        self.report.update(matchId=self.match, channel=self.channel, selfId=self_id)
        self.game('Capture', 'hud-put')
        self.table_wait(lambda d: (d['state'].get('beacon') or {}).get('placed'),
                        'Native host beacon not placed')
        for index in range(2):
            self.remaining()
            peer = module.Peer('ddz142-wallet-guest' + str(index), self.args.host,
                               self.args.port, self.remaining(), self.report['wire'])
            self.peers.append(peer)
            hello = self.request(peer, 'HELLO', nick=f'ddz142-wallet-{self.run}-{index}')
            self.identities[hello['sessionId']] = peer
            self.request(peer, 'JOIN', channel=self.channel)
            # These peers are synthetic and have no real wallets. This field is
            # only their protocol balance report; the Unity host reports its own
            # untouched wallet through its normal runtime path.
            self.request(peer, 'ARCADE', channel=self.channel, action='join',
                         matchId=self.match, headId=9005, beanBalance=SYNTHETIC_GUEST_BALANCES[index])
        full = self.table_wait(lambda d: len(d['state'].get('players', [])) == 3,
                               'Two synthetic guests did not join actual Unity host')
        self.check('Exactly the host and two synthetic guests joined',
                   {p['id'] for p in full['state']['players']} == {self_id, *self.identities},
                   full['state']['players'])
        self.game('Beacon', 'live-host-menu')
        time.sleep(.3)
        self.game('Beacon', 'live-host-start')
        bidding = self.table_wait(lambda d: (d.get('state') or {}).get('phase') == 'bidding' and
                                  self.ddz(d).get('turnId') == self_id and not d.get('busy'),
                                  'Actual Unity host did not receive its bidding turn')
        self.check('Actual host bidding has 17 private cards',
                   len(self.ddz(bidding).get('hand', [])) == 17 and
                   len(bidding['layout'].get('hand', [])) == 17)
        self.check('New match starts without bombs at multiplier one',
                   self.ddz(bidding).get('bombCount') == 0 and
                   self.ddz(bidding).get('multiplier') == 1, self.ddz(bidding))
        self.check('Bidding freezes the minimum reported balance as settlement cap',
                   self.ddz(bidding).get('settlementCap') == settlement_cap,
                   dict(expectedCap=settlement_cap, ddz=self.ddz(bidding)))
        self.game('Table', 'bid3')
        table = self.table_wait(lambda d: (d.get('state') or {}).get('phase') == 'playing' and
                                self.ddz(d).get('landlordId') == self_id and not d.get('busy'),
                                'Native host bid3 did not select landlord')
        self.check('Bid3 yields a 20-card landlord and three bottom cards',
                   len(self.ddz(table).get('hand', [])) == 20 and
                   len(self.ddz(table).get('bottom', [])) == 3 and
                   len(table['layout'].get('hand', [])) == 20 and
                   self.ddz(table).get('bids') == [dict(id=self_id, value=3)], table)
        self.check('Playing keeps the same frozen settlement cap',
                   self.ddz(table).get('settlementCap') == settlement_cap, self.ddz(table))
        self.check('Expanded table holds native input lock and uGUI shield',
                   table['input'].get('blocked') and table['input'].get('nativeModalHeld') and
                   table['input'].get('raycastShield') and table['input'].get('error') == '',
                   table['input'])
        self.wallet(table, baseline, 'Wallet stays at existing baseline before any settlement')
        self.check('Current match hides any previous settlement',
                   table['wallet'].get('lastSettlement') is None and
                   table['layout']['wallet'].get('lastSettlement') is None)
        self.capture142('landlord-wallet-before')

        # Only the host leads singles, and both guests pass. Use acknowledged TCP
        # snapshots between guest turns to avoid two slow Unity API calls per
        # pass; every host turn and play is checked through the actual Unity table.
        # Strict +1 versions and exact hand differences detect timeout/auto moves.
        current = table['state']
        host_plays = guest_passes = 0
        while current.get('phase') == 'playing':
            self.remaining()
            if len(self.report['actions']) >= 60:
                raise AssertionError('Normal 20-single match exceeded 60 actions')
            self.check('Action remains in the original match with frozen settlement cap',
                       current.get('matchId') == self.match and
                       current.get('gameType') == 'doudizhu' and
                       current.get('ddz', {}).get('settlementCap') == settlement_cap)
            ddz = current['ddz']
            turn = ddz.get('turnId')
            version = current['version']
            if turn == self_id:
                hand = list(ddz['hand'])
                self.check('Host leads a fresh single-card trick',
                           not ddz.get('lastCards') and not ddz.get('canPass') and
                           len(hand) == 20 - host_plays and not table.get('busy'), ddz)
                card = min(hand)
                self.wallet(table, baseline, f'No early settlement before host play {host_plays + 1}')
                self.game('Table', 'play-low')
                table = self.table_wait(lambda d: d['state'].get('version', 0) > version,
                                        'Host play-low did not advance the actual Unity table')
                current = table['state']
                after = current['ddz']
                expected_hand = sorted(c for c in hand if c != card)
                self.check(f'Host play {host_plays + 1} is exactly one acknowledged low single',
                           current.get('matchId') == self.match and
                           current['version'] == version + 1 and
                           after.get('lastPlayerId') == self_id and
                           after.get('lastCards') == [card] and
                           sorted(after.get('hand', [])) == expected_hand and
                           current.get('phase') == ('finished' if not expected_hand else 'playing'),
                           dict(beforeVersion=version, after=current))
                host_plays += 1
                self.report['actions'].append(dict(actor=self_id, action='play-low', cards=[card],
                                                   beforeVersion=version, afterVersion=current['version'],
                                                   remaining=len(expected_hand), source='actual Unity table'))
            elif turn in self.identities:
                self.check('Synthetic guest passes only an existing host single',
                           ddz.get('lastPlayerId') == self_id and len(ddz.get('lastCards', [])) == 1,
                           ddz)
                peer = self.identities[turn]
                peer.timeout = self.remaining()
                current = self.request(peer, 'ARCADE', channel=self.channel, action='pass',
                                       matchId=self.match)['arcade']
                after = current['ddz']
                guest_passes += 1
                returns_to_host = after.get('turnId') == self_id
                self.check(f'Guest pass {guest_passes} advances exactly one legal turn',
                           current.get('matchId') == self.match and current.get('phase') == 'playing' and
                           current['version'] == version + 1 and after.get('turnId') != turn and
                           (not after.get('lastCards') and not after.get('canPass')
                            if returns_to_host else
                            after.get('lastCards') == ddz['lastCards'] and
                            after.get('lastPlayerId') == self_id), current)
                self.report['actions'].append(dict(actor=turn, action='pass', beforeVersion=version,
                                                   afterVersion=current['version'], source='synthetic TCP guest'))
                if returns_to_host:
                    expected_version = current['version']
                    table = self.table_wait(lambda d: d['state'].get('version', 0) >= expected_version,
                                            'Two guest passes did not return Unity host lead')
                    current = table['state']
                    self.check('Unity host observes both passes without an automatic extra action',
                               current['version'] == expected_version and
                               self.ddz(table).get('turnId') == self_id and
                               not self.ddz(table).get('lastCards'), current)
            else:
                raise AssertionError('Unexpected turn identity: ' + repr(turn))

        self.check('Exactly 20 host singles and 38 guest passes finish one normal match',
                   host_plays == 20 and guest_passes == 38 and len(self.report['actions']) == 58,
                   dict(hostPlays=host_plays, guestPasses=guest_passes,
                        actions=len(self.report['actions'])))
        self.check('Actual Unity finishes normally with empty hand and landlord winner',
                   current.get('phase') == 'finished' and current.get('matchId') == self.match and
                   current['ddz'].get('reason') == 'empty_hand' and
                   current['ddz'].get('winnerSide') == 'landlord' and
                   current['ddz'].get('landlordId') == self_id and
                   current['ddz'].get('hand') == [], current)
        self.check('Single-card match finishes without bombs at multiplier one',
                   current['ddz'].get('bombCount') == 0 and
                   current['ddz'].get('multiplier') == 1, current['ddz'])
        self.check('Finished match keeps the original frozen settlement cap',
                   current['ddz'].get('settlementCap') == settlement_cap, current['ddz'])
        table = self.table_wait(lambda d: (d.get('wallet') or {}).get('balance') == expected_balance and
                                ((d.get('wallet') or {}).get('lastSettlement') or {}).get('matchId') == self.match,
                                f'Normal landlord win did not settle {expected_delta} capped beans in actual Unity')
        settled = table['wallet']['lastSettlement']
        self.check('Settlement records bid3 landlord win and exactly two capped units',
                   settled.get('channel') == self.channel and settled.get('matchId') == self.match and
                   settled.get('delta') == expected_delta and settled.get('bid') == 3 and
                   settled.get('bombCount') == 0 and settled.get('multiplier') == 1 and
                   settled.get('settlementCap') == settlement_cap and
                   settled.get('landlord') is True and settled.get('won') is True and
                   settled.get('refill') == 0 and settled.get('balance') == expected_balance,
                   dict(expectedUnit=expected_unit, expectedDelta=expected_delta,
                        expectedCap=settlement_cap, settlement=settled))
        self.wallet(table, expected_balance,
                    f'Root and displayed wallet show baseline + {expected_delta}', settled)
        self.report.update(finalBalance=expected_balance, settlement=settled, finishedState=current)
        self.capture142(f'finished-wallet-plus{expected_delta}')

        # Read diagnostics repeatedly, then cross two actual Unity polling cycles.
        # A guest snapshot alone cannot prove the host re-observed the finished
        # match, so require host serverNowMs to advance after each observation.
        finished_version = current['version']
        for index in range(2):
            self.remaining()
            table = self.game('Table', 'status')
            self.wallet(table, expected_balance, f'Repeated status {index + 1} does not resettle', settled)
        for index, peer in enumerate(self.peers):
            stamp = table['state']['serverNowMs']
            peer.timeout = self.remaining()
            snapshot = self.request(peer, 'ARCADE', channel=self.channel, action='snapshot',
                                    matchId=self.match)['arcade']
            self.check('TCP snapshot preserves real finished outcome',
                       snapshot.get('matchId') == self.match and snapshot.get('phase') == 'finished' and
                       snapshot.get('version') == finished_version and
                       snapshot.get('ddz', {}).get('reason') == 'empty_hand' and
                       snapshot.get('ddz', {}).get('settlementCap') == settlement_cap, snapshot)
            table = self.table_wait(lambda d: (d.get('state') or {}).get('matchId') == self.match and
                                    d['state'].get('serverNowMs', 0) > stamp,
                                    'No fresh actual Unity periodic snapshot after settlement')
            self.check(f'Unity periodic snapshot {index + 1} keeps the same finished version',
                       table['state'].get('version') == finished_version and
                       table['state'].get('phase') == 'finished' and
                       self.ddz(table).get('settlementCap') == settlement_cap, table['state'])
            self.wallet(table, expected_balance, f'Fresh Unity snapshot {index + 1} does not resettle', settled)
            self.report['snapshots'].append(dict(beforeStamp=stamp,
                                                  afterStamp=table['state']['serverNowMs'],
                                                  version=table['state']['version'], wallet=table['wallet']))
        self.disk_balance(table['wallet'], expected_balance, 'Settled persisted wallet')

        self.remaining()
        self.game('Table', 'leave')
        released = self.table_wait(lambda d: not (d.get('state') or {}).get('exists') and
                                   not d.get('tableVisible') and not d['input'].get('blocked'),
                                   'Automatic test exit did not release room/table/input lock')
        self.check('Automatic room exit releases native modal, key ownership and raycast shield',
                   not released['input'].get('nativeModalHeld') and
                   not released['input'].get('ownsNativeKey') and
                   not released['input'].get('raycastShield') and
                   released['input'].get('error') == '', released['input'])
        outside_wallet = released.get('wallet') or {}
        self.check('Exiting keeps the earned wallet balance without error',
                   outside_wallet.get('balance') == expected_balance and outside_wallet.get('error') == '',
                   outside_wallet)
        self.disk_balance(outside_wallet, expected_balance, 'Wallet after room exit')
        self.report['releasedInput'] = released['input']
        self.remaining()

    def main(self):
        OUT.mkdir(exist_ok=True)
        started = time.monotonic()
        self.deadline = started + BUDGET_SECONDS
        try:
            self.run_test()
        except Exception as error:
            self.report['error'] = str(error)
            self.report['traceback'] = traceback.format_exc()
            print(self.report['traceback'], flush=True)
        finally:
            self.report['testElapsedSeconds'] = round(time.monotonic() - started, 3)
            try:
                self.cleanup()
            except Exception as error:
                self.report.setdefault('cleanupErrors', []).append('Cleanup failed: ' + str(error))
            self.report['totalElapsedSeconds'] = round(time.monotonic() - started, 3)
            self.report['finishedAt'] = datetime.datetime.now().astimezone().isoformat()
            if self.report['totalElapsedSeconds'] > BUDGET_SECONDS:
                self.report.setdefault('error', '142 wallet acceptance exceeded its 180-second total budget')
            self.report['passed'] = bool(self.report['checks']) and not self.report.get('error') and \
                not self.report.get('cleanupErrors') and all(c['passed'] for c in self.report['checks'])
            path = OUT / 'ddz142-wallet-live-report.json'
            path.write_text(json.dumps(self.report, ensure_ascii=False, indent=2), encoding='utf-8')
            print('REPORT ' + str(path), flush=True)
            print(json.dumps(dict(passed=self.report['passed'], checks=len(self.report['checks']),
                                  error=self.report.get('error'), cleanupErrors=self.report.get('cleanupErrors'),
                                  totalElapsedSeconds=self.report['totalElapsedSeconds']),
                             ensure_ascii=False), flush=True)
        return 0 if self.report['passed'] else 1


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--api', default='http://127.0.0.1:8080')
    parser.add_argument('--host', default='127.0.0.1')
    parser.add_argument('--port', type=int, default=9000)
    return WalletAcceptance(parser.parse_args()).main()


if __name__ == '__main__':
    raise SystemExit(main())
