"""Live Unity checks through diagnostic/native methods, NOT OS mouse acceptance.
Uses one Unity host and two synthetic TCP peers; always leaves the test room.
"""
import argparse
import json
import time
import traceback
from doudizhu_ui_live_acceptance import Acceptance, Peer, OUT

class NativeAcceptance(Acceptance):
    def run_test(self):
        self.report['mode']='live Unity diagnostic/native API; no OS mouse events'
        self.report['scope']='one Unity host, two synthetic TCP guests; diagnostic/native API only'
        self.report['limitations']=['Not a physical mouse/EventSystem dispatch test',
                                     'One Unity client and two synthetic TCP guests']
        self.report['mouseClicks']=[]
        state=self.api('/api/state')['data']['result']
        self.check('Arcade 1.0.41 loaded in actual Unity', any(m['id']=='arcade' and m['version']=='1.0.41' for m in state['modules']))
        initial=self.game('Table','status')
        self.check('Unity starts outside a room',not (initial.get('state') or {}).get('exists'))
        self.check('Original player is ready',state['playerReady'])
        self.created=True
        self.game('UI','open-ddz')
        self.wait(lambda d: not d['snapshotInFlight'],'Initial room refresh did not finish')
        self.game('UI','create-ddz')
        lobby=self.wait(lambda d:(d.get('state') or {}).get('gameType')=='doudizhu','No DDZ lobby')
        self.match=lobby['state']['matchId'];self.channel=lobby['state']['channel'];self_id=lobby['selfId']
        self.game('Capture','hud-put')
        self.wait(lambda d:(d['state'].get('beacon') or {}).get('placed'),'Beacon not placed')
        for i in range(2):
            peer=Peer('ddz141-native-guest'+str(i),self.args.host,self.args.port,8,self.report['wire'])
            self.peers.append(peer)
            hello=self.request(peer,'HELLO',nick=f'ddz141-native-{self.run}-{i}')
            self.identities[hello['sessionId']]=peer
            self.request(peer,'JOIN',channel=self.channel)
            self.request(peer,'ARCADE',channel=self.channel,action='join',matchId=self.match,headId=9005)
        self.wait(lambda d:len(d['state'].get('players',[]))==3,'Three guests not joined')
        self.game('Beacon','live-host-menu');time.sleep(.3);self.game('Beacon','live-host-start')
        bidding=self.wait(lambda d:(d.get('state') or {}).get('phase')=='bidding' and self.ddz(d).get('turnId')==self_id,'No host bid')
        self.check('Actual Unity bidding contains 17 private cards',len(self.ddz(bidding)['hand'])==17 and len(bidding['layout']['hand'])==17,bidding)
        self.game('Table','bid3')
        playing=self.wait(lambda d:(d.get('state') or {}).get('phase')=='playing' and self.ddz(d).get('landlordId')==self_id,'Host not landlord')
        loaded=self.wait(lambda d:len(d['layout'].get('seats',[]))==3 and all(s.get('avatarLoaded') for s in d['layout']['seats']),'Game avatars did not load',timeout=8)
        seats=loaded['layout']['seats'];inp=loaded['input']
        self.check('All three actual game avatar sprites loaded',all(s['avatarLoaded'] for s in seats),seats)
        self.check('Only landlord receives the crown', [s['id'] for s in seats if s['landlord']]==[self_id],seats)
        self.check('Native input modal owns its unique state',inp['blocked'] and inp['nativeModalHeld'] and inp['ownsNativeKey'] and inp['error']=='',inp)
        self.check('Actual uGUI raycast shield exists at highest canvas order',inp['raycastShield'] and inp['raycaster'] and inp['sortingOrder']==32767,inp)
        self.check('Actual landlord hand has 20 cards and 3 bottom cards',len(self.ddz(loaded)['hand'])==20 and len(self.ddz(loaded)['bottom'])==3)
        self.capture('native-landlord')
        # Placing the native beacon can move the host before the table opens.
        # Measure table behavior from the settled, expanded table onward.
        play_start=self.api('/api/state')['data']['result']
        observations=[]
        for i in range(8):
            d=self.game('Table','status');observations.append(dict(busy=d['busy'],snapshot=d['snapshotInFlight'],handCount=len(d['layout']['hand']),selected=d['layout']['selectedCardIds'],input=d['input']['blocked']))
            time.sleep(.35)
        self.check('Actual periodic sync preserves enabled table and input ownership',all(not o['busy'] and o['input'] and o['handCount']==20 for o in observations),observations)
        self.game('Table','play-low')
        played=self.wait(lambda d:len(self.ddz(d).get('hand',[]))==19 and self.ddz(d).get('turnId') in self.identities,'Host diagnostic play failed')
        own=next(s for s in played['layout']['seats'] if s['id']==self_id)
        self.check('Own real play stays above buttons',len(own['playedCards'])==1 and all(r['y']+r['height']<432 for r in own['playedCardRects']),own)
        last=self.ddz(played)['lastCards'][0]
        rank=lambda c: c//4+3 if c<52 else c-36
        for i in range(2):
            turn=self.ddz(played)['turnId'];peer=self.identities[turn]
            own_snapshot=self.request(peer,'ARCADE',channel=self.channel,action='snapshot',matchId=self.match)
            hand=own_snapshot['arcade']['ddz']['hand']
            card=min((c for c in hand if rank(c)>rank(last)),key=rank)
            self.request(peer,'ARCADE',channel=self.channel,action='play',matchId=self.match,cards=[card])
            played=self.wait(lambda d:self.ddz(d).get('lastPlayerId')==turn and self.ddz(d).get('lastCards')==[card],'Opponent public play absent')
            last=card
        opponents=[s for s in played['layout']['seats'] if s['id']!=self_id]
        self.check('Both opponent public plays retained next to their seats',all(len(s['playedCards'])==1 for s in opponents) and all(s['playArea']['x'] in (230,720) for s in opponents),opponents)
        self.capture('native-opponent-plays')
        self.game('Table','leave')
        released=self.wait(lambda d:not (d.get('state') or {}).get('exists') and not d['tableVisible'] and not d['input']['blocked'],'Input lock not released after native leave')
        self.check('Actual room exit removes native lock and raycast shield',not released['input']['nativeModalHeld'] and not released['input']['raycastShield'],released)
        after=self.api('/api/state')['data']['result']
        self.check('Scene and player position unchanged while using the table',after['scene']==play_start['scene'] and all(abs(after['position'][axis]-play_start['position'][axis])<0.001 for axis in ('x','y','z')),dict(beforeTable=play_start['position'],afterTable=after['position'],tolerance=0.001))

    def main(self):
        try:
            self.run_test()
        except Exception as error:
            self.report['error']=str(error);self.report['traceback']=traceback.format_exc();print(self.report['traceback'],flush=True)
        finally:
            self.cleanup()
            self.report['passed']=bool(self.report['checks']) and not self.report.get('error') and not self.report['cleanupErrors'] and all(c['passed'] for c in self.report['checks'])
            path=OUT/'ddz141-ui-native-live-report.json'
            path.write_text(json.dumps(self.report,ensure_ascii=False,indent=2),encoding='utf-8')
            print('REPORT '+str(path));print(json.dumps(dict(passed=self.report['passed'],checks=len(self.report['checks']),error=self.report.get('error'),cleanupErrors=self.report['cleanupErrors']),ensure_ascii=True))
        return 0 if self.report['passed'] else 1

if __name__=='__main__':
    args=argparse.Namespace(api='http://127.0.0.1:8080',host='127.0.0.1',port=9000)
    raise SystemExit(NativeAcceptance(args).main())
