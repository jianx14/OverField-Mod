#!/usr/bin/env python3
"""Exercise ACTION_STATE on an isolated loopback server.

dotnet build 服务器/Chat.Server/Chat.Server.csproj -c Release -p:SyncServerOutput=false -o artifacts/action-state-server
python 服务器/tools/verify_action_state.py
"""
import argparse
from contextlib import ExitStack, contextmanager
import json
import os
from pathlib import Path
import socket
import subprocess
import tempfile
import time


ROOT = Path(__file__).resolve().parents[2]
SCOPE = "map-a:instance-7"
OTHER_SCOPE = "map-a:instance-8"


class Peer:
    def __init__(self, connection):
        self.connection = connection
        self.stream = connection.makefile("rb")
        self.request_id = 0

    def receive(self):
        line = self.stream.readline()
        assert line, "server closed the connection"
        command, _, payload = line.decode("utf-8").partition(" ")
        return command, json.loads(payload)

    def request(self, command, expected="OK", **fields):
        self.request_id += 1
        body = json.dumps(dict(fields, id=self.request_id), separators=(",", ":"))
        self.connection.sendall(f"{command} {body}\n".encode("utf-8"))
        while True:
            kind, reply = self.receive()
            if reply.get("id") == self.request_id:
                assert kind == expected, (kind, reply)
                return reply

    def state(self, scope=SCOPE, error=None, **fields):
        reply = self.request("ACTION_STATE", "ERR" if error else "OK", scope=scope, **fields)
        if error:
            assert reply["code"] == error, reply
        else:
            assert isinstance(reply["serverUtcMs"], int)
            assert abs(reply["serverUtcMs"] - int(time.time() * 1000)) < 2000, reply
        return reply

    def close(self):
        self.stream.close()
        self.connection.close()


@contextmanager
def isolated_server(server, max_line=262144):
    with tempfile.TemporaryDirectory() as log_dir:
        with socket.socket() as probe:
            probe.bind(("127.0.0.1", 0))
            port = probe.getsockname()[1]
        env = dict(os.environ, SERVER_TRAFFIC_LOG_DIR=log_dir)
        with open(Path(log_dir) / "server.log", "w", encoding="utf-8") as log:
            process = subprocess.Popen([
                "dotnet", str(server), "--host", "127.0.0.1", "--port", str(port),
                "--channel=", "--heartbeat", "0", "--max-line", str(max_line),
                "--max-text", "100",
            ], stdout=log, stderr=subprocess.STDOUT, env=env)
            with ExitStack() as peers:
                try:
                    def connect(nick=None):
                        deadline = time.monotonic() + 5
                        while True:
                            try:
                                connection = socket.create_connection(("127.0.0.1", port), timeout=2)
                                break
                            except ConnectionRefusedError:
                                assert process.poll() is None, "isolated server exited before startup"
                                if time.monotonic() >= deadline:
                                    raise
                                time.sleep(0.05)
                        peer = Peer(connection)
                        peers.callback(peer.close)
                        assert peer.receive()[0] == "WELCOME"
                        if nick:
                            assert peer.request("HELLO", nick=nick)["channels"] == []
                        return peer

                    yield connect
                finally:
                    if process.poll() is None:
                        process.terminate()
                        process.wait(timeout=5)


def actors(reply):
    return {row["actorKey"]: row["playback"] for row in reply["states"]}


def clip(started, action="dance_1"):
    return {"actionId": action, "resourceHash": "Ab" * 32, "startedAtUtcMs": started}


def verify_state(server):
    with isolated_server(server) as connect:
        first = connect()
        first.state(error="not_handshaken")
        first.request("HELLO", nick="player1")
        second = connect("player2")
        observer = connect("player3")
        clock = first.state()["serverUtcMs"]
        playback = clip(clock)
        assert actors(first.state(actorKey="101", playback=playback)) == {"101": playback}
        assert actors(observer.state()) == {"101": playback}
        assert actors(observer.state(OTHER_SCOPE)) == {}

        next_playback = dict(clip(clock, "dance_2"), leaderActorKey=None)
        follower_playback = dict(playback, leaderActorKey="101")
        second.state(actorKey="101", playback=next_playback, error="action_actor_in_use")
        second.state(actorKey="101", playback=None, error="action_actor_in_use")
        assert actors(second.state(actorKey="102", playback=follower_playback)) == {
            "101": playback, "102": follower_playback,
        }
        assert actors(observer.state()) == {"101": playback, "102": follower_playback}
        assert actors(second.state(OTHER_SCOPE, actorKey="102", playback=next_playback)) == {"102": next_playback}
        assert actors(observer.state()) == {"101": playback}
        assert actors(observer.state(OTHER_SCOPE)) == {"102": next_playback}
        assert actors(first.state(actorKey="101", playback=None)) == {}
        assert actors(first.state(actorKey="101", playback=None)) == {}

        invalid_peer = connect("invalid")
        for invalid in [
            {"actorKey": "101"}, {"playback": None}, {"actorKey": "a" * 129, "playback": playback},
            {"actorKey": "101", "playback": "dance_1"},
            {"actorKey": "101", "playback": dict(playback, actionId="空")},
            {"actorKey": "101", "playback": dict(playback, resourceHash="g" * 64)},
            {"actorKey": "101", "playback": clip(clock - 1_200_001)},
            {"actorKey": "101", "playback": clip(clock + 30_000)},
            {"actorKey": "101", "playback": dict(playback, bones=[])},
            {"actorKey": "101", "playback": playback, "pose": {}},
        ]:
            invalid_peer.state(error="bad_action_state", **invalid)
        invalid_leader_peer = connect("invalidleader")
        for invalid_leader in [101, "0", "-101", "101 ", "101\x00", "0101", "103", "9223372036854775808"]:
            invalid_leader_peer.state(actorKey="103", playback=dict(playback, leaderActorKey=invalid_leader),
                                      error="bad_action_state")
        for invalid_actor in [101, "0", "0101", "bob"]:
            invalid_leader_peer.state(actorKey=invalid_actor, playback=playback, error="bad_action_state")
        assert actors(first.state()) == {}

        second.close()
        for _ in range(10):
            if actors(first.state(OTHER_SCOPE)) == {}:
                break
            time.sleep(0.15)
        else:
            raise AssertionError("disconnect left an active state")

        first.state(actorKey="101", playback=playback)
        time.sleep(3)
        first.state(actorKey="101", playback=playback)
        time.sleep(2.2)
        assert actors(first.state()) == {"101": playback}, "renewal changed start time or failed to extend the lease"
        time.sleep(3)
        assert actors(first.state()) == {}, "missed updates left stale playback"
        assert actors(observer.state(actorKey="101", playback=next_playback)) == {"101": next_playback}


def verify_limits(server):
    with isolated_server(server, max_line=512) as connect:
        first, second, third = [connect(f"limit{i}") for i in range(3)]
        playback = clip(first.state()["serverUtcMs"])
        first.state(actorKey="101", playback=playback)
        second.state(actorKey="102", playback=playback)
        third.state(OTHER_SCOPE, actorKey="103", playback=playback)
        third.state(actorKey="103", playback=playback, error="action_scope_full")
        assert actors(third.state()) == {"101": playback, "102": playback}
        assert actors(third.state(OTHER_SCOPE)) == {"103": playback}, "rejected migration discarded prior playback"
        for _ in range(8):
            third.state()
        third.state(error="action_rate_limited")
        assert third.request("PING", "PONG")["id"] == third.request_id


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", type=Path, default=ROOT / "artifacts/action-state-server/Chat.Server.dll")
    server = parser.parse_args().server.resolve()
    if not server.is_file():
        parser.error(f"Build isolated server first: {server}")
    verify_state(server)
    verify_limits(server)
    print("ACTION_STATE loopback passed: handshake, scope isolation, ownership, leader metadata, migration, stop, renewal, expiry, disconnect, validation, line size and rate limits")


if __name__ == "__main__":
    main()
