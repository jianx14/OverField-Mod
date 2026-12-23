"""Exercise the deployed ARCADE service: 2 DDZ tables, 7 peers, privacy and a full round."""
import argparse
import json
import select
import sys
import time
import uuid
from pathlib import Path
from arcade_beacon_tcp_smoke import Peer


def run(port, report_path):
    report = {"port": port, "checks": [], "wire": []}
    peers = []
    channel = "ddz-smoke-" + uuid.uuid4().hex[:12]
    def check(name, condition, evidence=None):
        report["checks"].append(dict(name=name, passed=bool(condition), evidence=evidence))
        print(("PASS " if condition else "FAIL ") + name, flush=True)
        if not condition:
            raise AssertionError(name + ": " + repr(evidence))
    def request(peer, command, **fields):
        cmd, body = peer.request(command, **fields)
        if cmd != "OK":
            raise AssertionError((peer.label, command, fields, body))
        return body
    def state(peer, action="snapshot", match=None, **fields):
        if match:
            fields["matchId"] = match
        return request(peer, "ARCADE", channel=channel, action=action, **fields)["arcade"]
    def drain(peer):
        end = time.monotonic() + .15
        while time.monotonic() < end:
            if b"\n" not in peer.buffer and not select.select([peer.sock], [], [], .01)[0]:
                continue
            peer.pending.append(peer.receive(time.monotonic() + .5))
    try:
        identities = []
        for i in range(7):
            p = Peer(str(i), "127.0.0.1", port, 5, report["wire"])
            peers.append(p)
            identities.append(request(p, "HELLO", nick=f"ddz-{channel[-6:]}-{i}")["sessionId"])
            request(p, "JOIN", channel=channel)
        a = state(peers[0], "create", gameType="doudizhu")
        ma = a["matchId"]
        b = state(peers[3], "create", gameType="doudizhu")
        mb = b["matchId"]
        check("two independently identified three-seat tables", ma != mb and a["gameType"] == "doudizhu" and a["maxPlayers"] == 3)
        cmd, err = peers[0].arcade(channel, "start", matchId=ma)
        check("one-player start is rejected", cmd == "ERR", err)
        state(peers[1], "join", ma)
        cmd, err = peers[0].arcade(channel, "start", matchId=ma)
        check("two-player start is rejected", cmd == "ERR", err)
        state(peers[2], "join", ma)
        cmd, err = peers[6].arcade(channel, "join", matchId=ma)
        check("fourth connection cannot join full table", cmd == "ERR", err)
        for i in (4, 5):
            state(peers[i], "join", mb)
        directory = request(peers[6], "ARCADE", channel=channel, action="snapshot")
        check("outsider sees discovery metadata without hand data", len(directory["rooms"]) == 2 and all(not ({"ddz", "players", "seed", "hand"} & room.keys()) for room in directory["rooms"]) and not directory["arcade"].get("exists"), directory)
        state(peers[0], "start", ma)
        state(peers[3], "start", mb)
        hands = [state(peers[i], match=ma)["ddz"]["hand"] for i in range(3)]
        check("each member receives exactly their own 17-card hand", all(len(h) == 17 for h in hands) and len(set(sum(hands, []))) == 51)
        for idx in (3, 6):
            cmd, body = peers[idx].arcade(channel, "snapshot", matchId=ma)
            check(f"peer {idx} cannot inspect active foreign table", cmd == "ERR" or ("ddz" not in body.get("arcade", {}) and "players" not in body.get("arcade", {})), body)
        before_b = state(peers[3], match=mb)
        turn = state(peers[0], match=ma)["ddz"]["turnId"]
        landlord = identities.index(turn)
        state(peers[landlord], "bid", ma, value=3)
        opening = state(peers[landlord], match=ma)
        check("bid 3 chooses landlord and adds three bottom cards", opening["phase"] == "playing" and opening["ddz"]["landlordId"] == turn and len(opening["ddz"]["hand"]) == 20 and len(opening["ddz"]["bottom"]) == 3)
        allowed_hands = [set(h) | (set(opening["ddz"]["bottom"]) if i == landlord else set()) for i, h in enumerate(hands)]
        illegal = peers[landlord].arcade(channel, "play", matchId=ma, cards=[opening["ddz"]["hand"][0]] * 2)
        check("duplicate-card play rejected without state change", illegal[0] == "ERR" and state(peers[landlord], match=ma)["version"] == opening["version"], illegal[1])
        current = opening
        steps = 0
        while current["phase"] == "playing" and steps < 70:
            actor = identities.index(current["ddz"]["turnId"])
            own = state(peers[actor], match=ma)
            if own["ddz"]["canPass"]:
                current = state(peers[actor], "pass", ma)
            else:
                current = state(peers[actor], "play", ma, cards=[min(own["ddz"]["hand"])])
            steps += 1
        check("full legal round reaches landlord victory without podium", current["phase"] == "finished" and current["ddz"]["winnerSide"] == "landlord", {"steps": steps, "phase": current["phase"]})
        after_b = state(peers[3], match=mb)
        check("table A actions do not change table B", before_b["version"] == after_b["version"] and before_b["ddz"]["hand"] == after_b["ddz"]["hand"])
        for p in peers:
            drain(p)
        for idx in (0, 1, 2):
            events = [body for cmd, body in peers[idx].pending if cmd == "ARCADE_EVENT"]
            check(f"table A member {idx} receives only table A events", bool(events) and all(e["arcade"]["matchId"] == ma for e in events))
            check(f"member {idx} event hands are personalized", all("ddz" not in e["arcade"] or set(e["arcade"]["ddz"].get("hand", [])) <= allowed_hands[idx] for e in events))
        for idx in (3, 4, 5):
            events = [body for cmd, body in peers[idx].pending if cmd == "ARCADE_EVENT"]
            check(f"table B member {idx} receives no table A events", bool(events) and all(e["arcade"]["matchId"] == mb for e in events))
        check("same-channel outsider receives zero DDZ broadcasts", not any(cmd == "ARCADE_EVENT" for cmd, body in peers[6].pending))
        for idx in (0, 1, 2):
            state(peers[idx], "leave", ma)
        peers[4].close()
        peers[4] = None
        time.sleep(.25)
        cancelled = state(peers[3], match=mb)
        check("member disconnect cancels remaining table without podium", cancelled["phase"] == "cancelled", cancelled.get("phase"))
        report["passed"] = True
    except Exception as exc:
        import traceback
        report["passed"] = False
        report["error"] = traceback.format_exc()
        print(report["error"], flush=True)
    finally:
        for p in peers:
            if p:
                p.close()
        report_path.parent.mkdir(parents=True, exist_ok=True)
        report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    return report["passed"]

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, default=9000)
    parser.add_argument("--report", type=Path, default=Path("artifacts/doudizhu-tcp-smoke.json"))
    args = parser.parse_args()
    sys.exit(0 if run(args.port, args.report) else 1)
