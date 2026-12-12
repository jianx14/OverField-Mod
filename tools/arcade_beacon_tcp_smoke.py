#!/usr/bin/env python3
"""Real TCP smoke test; standard library only, no server startup/deployment.

Run: python tools/arcade_beacon_tcp_smoke.py --host 127.0.0.1 --port 9000
Optional: --report artifacts/beacon-tcp-smoke.json --timeout 5
Creates one random isolated channel and exactly two TCP connections. HELLO may
implicitly join a server-configured default channel; this test never sends game
commands there. All writes target the generated channel. Exit 0 means all checks
passed; 1 means failure/unsupported capability; 2 means invalid CLI arguments.
The JSON report includes the complete TX/RX evidence and cleanup results.
"""
import argparse
import datetime
import json
import math
from pathlib import Path
import socket
import sys
import time
import uuid


class Peer:
    def __init__(self, label, host, port, timeout, wire):
        self.label, self.timeout, self.wire = label, timeout, wire
        self.sock = socket.create_connection((host, port), timeout)
        self.buffer = b""
        self.pending = []
        self.serial = 0

    def send(self, command, payload):
        self.wire.append(dict(peer=self.label, direction="TX", command=command, payload=payload))
        self.sock.sendall((command + " " + json.dumps(payload, ensure_ascii=False, allow_nan=False) + "\n").encode("utf-8"))

    def receive(self, deadline):
        while b"\n" not in self.buffer:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise TimeoutError(f"{self.label}: response deadline exceeded")
            self.sock.settimeout(remaining)
            data = self.sock.recv(65536)
            if not data:
                raise ConnectionError(f"{self.label}: TCP closed")
            self.buffer += data
            if len(self.buffer) > 4 * 1024 * 1024:
                raise ValueError("Receive buffer exceeds 4 MiB")
        raw, self.buffer = self.buffer.split(b"\n", 1)
        command, _, text = raw.decode("utf-8-sig").strip().partition(" ")
        payload = json.loads(text) if text else {}
        self.wire.append(dict(peer=self.label, direction="RX", command=command, payload=payload))
        if command == "PING":
            self.send("PONG", payload)
        return command, payload

    def wait(self, predicate):
        deadline = time.monotonic() + self.timeout
        for i, message in enumerate(self.pending):
            if predicate(*message):
                return self.pending.pop(i)
        while time.monotonic() < deadline:
            message = self.receive(deadline)
            if predicate(*message):
                return message
            if message[0] != "PING":
                self.pending.append(message)
        raise TimeoutError(f"{self.label}: matching message not received")

    def request(self, command, **payload):
        self.serial += 1
        request_id = self.serial
        self.send(command, dict(payload, id=request_id))
        return self.wait(lambda cmd, body: cmd in ("OK", "ERR") and body.get("id") == request_id)

    def arcade(self, channel, action, **payload):
        return self.request("ARCADE", channel=channel, action=action, **payload)

    def event(self, channel, match_id, kind, version):
        return self.wait(lambda cmd, body: cmd == "ARCADE_EVENT" and body.get("type") == kind
                         and body.get("arcade", {}).get("channel") == channel
                         and body["arcade"].get("matchId") == match_id
                         and body["arcade"].get("version") == version)[1]["arcade"]

    def close(self):
        self.sock.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=9000)
    parser.add_argument("--timeout", type=float, default=5.0)
    parser.add_argument("--report", type=Path, help="Write complete JSON wire evidence")
    args = parser.parse_args()
    if not 1 <= args.port <= 65535 or not math.isfinite(args.timeout) or args.timeout <= 0:
        parser.error("port must be 1..65535 and timeout must be positive and finite")
    tag = uuid.uuid4().hex[:16]
    channel = "beacon-smoke-" + tag
    report = dict(startedUtc=datetime.datetime.now(datetime.timezone.utc).isoformat(),
                  host=args.host, port=args.port, channel=channel, checks=[], wire=[])
    peers = []
    joined = []

    def check(name, passed, evidence=None):
        report["checks"].append(dict(name=name, passed=bool(passed), evidence=evidence))
        print(f"{'PASS' if passed else 'FAIL'} {name}: {json.dumps(evidence, ensure_ascii=True)}")
        return passed

    def ok(peer, command, **payload):
        cmd, body = peer.request(command, **payload)
        if cmd != "OK":
            raise RuntimeError(f"{peer.label} {command}: {body}")
        return body

    def state(peer, action, **payload):
        return ok(peer, "ARCADE", channel=channel, action=action, **payload)["arcade"]

    try:
        print(f"Target {args.host}:{args.port}; isolated channel {channel}")
        identities = []
        for label in ("host", "guest"):
            peer = Peer(label, args.host, args.port, args.timeout, report["wire"])
            peers.append(peer)
            hello = ok(peer, "HELLO", nick="bs-" + label + "-" + tag)
            identities.append(hello["sessionId"])
            ok(peer, "JOIN", channel=channel)
            joined.append(peer)
        owner, guest = peers
        empty = state(owner, "snapshot")
        if not check("isolated channel starts empty", empty.get("exists") is False, empty):
            raise RuntimeError("Random channel unexpectedly occupied; refusing mutation")
        created = state(owner, "create")
        match_id = created["matchId"]
        check("create binds host and lobby", created.get("phase") == "lobby" and created.get("hostId") == identities[0]
              and len(created.get("players", [])) == 1 and bool(match_id), created)
        beacon = dict(scene="City_TCP_smoke", ownerId=9223372036854775807, placed=True,
                      x=1.25, y=-2.5, z=3.75, yaw=270.5)
        cmd, body = owner.arcade(channel, "beacon", matchId=match_id, beacon=beacon)
        published = body.get("arcade", {})
        accepted = check("beacon preserves decimal coordinates and Int64 owner", cmd == "OK" and published.get("beacon") == beacon, body)
        if accepted:
            broadcast = guest.event(channel, match_id, "beacon", published["version"])
            check("guest receives beacon broadcast", broadcast.get("beacon") == beacon, broadcast)
        else:
            check("guest receives beacon broadcast", False, "Not verified: beacon request rejected")
        snapshot = state(guest, "snapshot")
        check("visitor snapshot includes beacon without joining match", snapshot.get("beacon") == beacon
              and snapshot.get("matchId") == match_id and len(snapshot.get("players", [])) == 1, snapshot)
        cmd, denied = guest.arcade(channel, "beacon", matchId=match_id, beacon=dict(beacon, x=9.125))
        check("visitor beacon rejected as not_arcade_host", cmd == "ERR" and denied.get("code") == "not_arcade_host", denied)
        after = state(owner, "snapshot")
        check("rejected beacon leaves state unchanged", after.get("version") == snapshot.get("version")
              and after.get("beacon") == snapshot.get("beacon"), after)
        cmd, stale = guest.arcade(channel, "join", matchId="stale-" + tag)
        check("join rejects mismatched matchId", cmd == "ERR" and stale.get("code") == "stale_arcade", stale)
        unchanged = state(guest, "snapshot")
        check("stale join preserves membership", unchanged.get("players") == after.get("players")
              and unchanged.get("version") == after.get("version"), unchanged)
        entered = state(guest, "join", matchId=match_id)
        check("join accepts matching matchId", entered.get("matchId") == match_id
              and {p["id"] for p in entered.get("players", [])} == set(identities), entered)
        # Channel LEAVE exercises relay cleanup as well as membership removal.
        ok(owner, "LEAVE", channel=channel)
        joined.remove(owner)
        cleared = state(guest, "snapshot")
        check("host channel leave clears beacon and transfers host", accepted and "beacon" in cleared and cleared["beacon"] is None
              and cleared.get("hostId") == identities[1] and len(cleared.get("players", [])) == 1, cleared)
        left = state(guest, "leave", matchId=match_id)
        check("last player leave transitions to idle", left.get("phase") == "idle" and "beacon" in left and left["beacon"] is None, left)
        released = state(guest, "snapshot")
        check("empty match released with cleared beacon", released.get("exists") is False and "beacon" in released and released["beacon"] is None, released)
    except (OSError, ValueError, KeyError, TypeError, RuntimeError) as exc:
        check("execution", False, f"{type(exc).__name__}: {exc}")
    finally:
        for peer in joined:
            try:
                reply = ok(peer, "LEAVE", channel=channel)
                check(f"cleanup {peer.label} channel leave", True, reply)
            except (OSError, ValueError, KeyError, TypeError, RuntimeError) as exc:
                check(f"cleanup {peer.label} channel leave", False, str(exc))
        for peer in peers:
            peer.close()
    report["passed"] = bool(report["checks"]) and all(c["passed"] for c in report["checks"])
    report["finishedUtc"] = datetime.datetime.now(datetime.timezone.utc).isoformat()
    if args.report:
        args.report.parent.mkdir(parents=True, exist_ok=True)
        args.report.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(f"Evidence: {args.report}")
    failures = sum(not c["passed"] for c in report["checks"])
    print(f"{'PASS' if report['passed'] else 'FAIL'}: {len(report['checks']) - failures}/{len(report['checks'])} checks passed")
    return 0 if report["passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
