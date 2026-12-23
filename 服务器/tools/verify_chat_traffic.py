#!/usr/bin/env python3
"""Real TCP byte-accounting regression; starts only an isolated reflection host.

Build the service first:
dotnet build 服务器/Chat.Server/Chat.Server.csproj -c Release -p:SyncServerOutput=false -o artifacts/chat-traffic --no-restore
"""
import argparse
import json
import math
import os
from pathlib import Path
import queue
import socket
import subprocess
import threading
import time
import uuid


ROOT = Path(__file__).resolve().parents[2]
HOST = r'''
using System.Reflection;
var assembly = Assembly.LoadFrom(Path.GetFullPath(args[0]));
object Create(string name) => Activator.CreateInstance(assembly.GetType(name)!, true)!;
var options = Create("Chat.Server.ServerOptions");
options.GetType().GetProperty("Host")!.SetValue(options, "127.0.0.1");
options.GetType().GetProperty("Port")!.SetValue(options, int.Parse(args[1]));
options.GetType().GetProperty("HeartbeatSeconds")!.SetValue(options, 1);
options.GetType().GetProperty("TimeoutSeconds")!.SetValue(options, 30);
var hub = Create("Chat.Server.ChatHub");
var serverType = assembly.GetType("Chat.Server.ChatTcpServer")!;
var server = serverType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
    .Single().Invoke(new[] { options, hub });
using var cancellation = new CancellationTokenSource();
var run = (Task)serverType.GetMethod("RunAsync")!.Invoke(server, new object[] { cancellation.Token })!;
if (run.IsCompleted) await run;
File.WriteAllText(args[2], "ready");
await Console.In.ReadLineAsync();
cancellation.Cancel();
await run;
'''


class Peer:
    def __init__(self, port):
        self.socket = socket.create_connection(("127.0.0.1", port), timeout=5)
        self.socket.settimeout(10)
        self.sent = 0
        self.received = 0
        self.lock = threading.Lock()
        self.lines = queue.Queue()
        self.ping = threading.Event()
        self.error = None
        self.thread = threading.Thread(target=self.read, daemon=True)
        self.thread.start()

    def send(self, data):
        with self.lock:
            self.socket.sendall(data)
            self.sent += len(data)

    def command(self, command, payload):
        self.send((command + " " + json.dumps(payload, ensure_ascii=False) + "\n").encode("utf-8"))

    def read(self):
        pending = b""
        try:
            while True:
                data = self.socket.recv(65536)
                if not data:
                    break
                self.received += len(data)
                pending += data
                while b"\n" in pending:
                    raw, pending = pending.split(b"\n", 1)
                    command, _, body = raw.decode("utf-8").partition(" ")
                    if command == "PING":
                        self.send(b"PONG\n")
                        self.ping.set()
                    self.lines.put((command, json.loads(body) if body else {}, len(raw) + 1))
            assert not pending, repr(pending)
        except Exception as error:
            self.error = error

    def wait(self, command, **fields):
        deadline = time.monotonic() + 8
        while time.monotonic() < deadline:
            item = self.lines.get(timeout=max(0.01, deadline - time.monotonic()))
            if item[0] == command and all(item[1].get(key) == value for key, value in fields.items()):
                return item
        raise AssertionError((command, fields))


def wait_until(predicate, process, timeout=15):
    deadline = time.monotonic() + timeout
    while not predicate():
        assert process.poll() is None, "isolated host exited before ready"
        if time.monotonic() >= deadline:
            raise TimeoutError("waiting for isolated host/log record")
        time.sleep(0.05)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", type=Path, default=ROOT / "artifacts/chat-traffic/Chat.Server.dll")
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    server = args.server.resolve()
    assert server.is_file(), f"Build isolated server first: {server}"
    output = (args.output or ROOT / "artifacts" / ("chat-traffic-verify-" + uuid.uuid4().hex[:8])).resolve()
    output.mkdir(parents=True, exist_ok=False)
    host_dir = output / "host"
    host_dir.mkdir()
    (host_dir / "TrafficHost.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
        '<TargetFramework>net9.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>'
        '</PropertyGroup></Project>', encoding="utf-8")
    (host_dir / "Program.cs").write_text(HOST, encoding="utf-8")
    subprocess.run(["dotnet", "build", str(host_dir / "TrafficHost.csproj"), "-c", "Release", "--nologo"], check=True)
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        port = probe.getsockname()[1]
    logs = output / "logs"
    ready = output / "ready"
    env = dict(os.environ, SERVER_TRAFFIC_LOG_DIR=str(logs), TRAFFIC_LOG_INTERVAL_SECONDS="1")
    peers = []
    with (output / "host.log").open("w", encoding="utf-8") as console:
        process = subprocess.Popen(["dotnet", str(host_dir / "bin/Release/net9.0/TrafficHost.dll"),
                                    str(server), str(port), str(ready)],
                                   stdin=subprocess.PIPE, stdout=console, stderr=subprocess.STDOUT, env=env)
        try:
            wait_until(ready.exists, process)
            for nick in ("发送者", "目标甲", "目标乙"):
                peer = Peer(port)
                peers.append(peer)
                peer.wait("WELCOME")
                peer.command("HELLO", {"nick": nick, "id": 1})
                peer.wait("OK", id=1)
            sender = peers[0]
            sender.send(b"\n\r\n")  # raw empty lines must count even though dispatch ignores them
            sender.send(b'MSG {invalid-json}\n')
            sender.wait("ERR", code="bad_request")
            sender.send(b'NO_SUCH_COMMAND\n')
            sender.wait("ERR", code="unknown_command")
            message = "精确字节：中文🌍 café"
            sender.command("MSG", {"channel": "general", "text": message, "id": 2})
            sender.wait("OK", id=2, delivered=2)
            copies = [peer.wait("MSG", text=message)[2] for peer in peers[1:]]
            assert copies[0] == copies[1]
            for peer in peers:
                assert peer.ping.wait(5), "missing real heartbeat/PONG"

            def records():
                return [json.loads(line) for path in logs.glob(f"traffic-Chat.Server-{port}-*.jsonl")
                        for line in path.read_text(encoding="utf-8").splitlines(keepends=True)
                        if line.endswith("\n")]

            wait_until(lambda: any(row["kind"] == "interval" for row in records()), process)
            process.stdin.write(b"stop\n")
            process.stdin.flush()
            process.wait(timeout=15)
            assert process.returncode == 0
            for peer in peers:
                peer.thread.join(timeout=5)
                assert not peer.thread.is_alive(), "reader did not reach EOF"
                assert peer.error is None, repr(peer.error)
            rows = records()
            validate_records(rows, peers, port, process.pid)
            result = {"passed": True, "port": port, "pid": process.pid,
                      "receivedBytes": sum(peer.sent for peer in peers),
                      "sentBytes": sum(peer.received for peer in peers),
                      "broadcastCopies": len(copies), "broadcastBytes": sum(copies),
                      "records": len(rows), "output": str(output)}
            (output / "result.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
            print(json.dumps(result, ensure_ascii=False))
        finally:
            if process.poll() is None:
                process.kill()  # only the host process created by this test
                process.wait(timeout=5)
            for peer in peers:
                peer.socket.close()


def validate_records(rows, peers, port, pid):
    assert rows[0]["kind"] == "start"
    assert rows[-1]["kind"] == "stop"
    assert any(row["kind"] == "interval" for row in rows)
    assert all(row["service"] == "Chat.Server" and row["port"] == port and row["processId"] == pid for row in rows)
    final = rows[-1]
    assert final["receivedBytes"] == sum(peer.sent for peer in peers), final
    assert final["sentBytes"] == sum(peer.received for peer in peers), final
    previous_rx = previous_tx = 0
    for row in rows:
        assert row["timestamp"] and row["startedAt"]
        assert row["periodReceivedBytes"] == row["receivedBytes"] - previous_rx
        assert row["periodSentBytes"] == row["sentBytes"] - previous_tx
        previous_rx, previous_tx = row["receivedBytes"], row["sentBytes"]
        for direction, rate in (("Received", "receive"), ("Sent", "send")):
            expected = row[f"period{direction}Bytes"] / row["periodSeconds"] if row["periodSeconds"] else 0
            assert math.isclose(row[f"{rate}BytesPerSecond"], expected, abs_tol=1e-8)
        if row["categories"]:
            assert len(row["categories"]) == 1
            category = row["categories"][0]
            assert category["category"] == "clients"
            for field in ("receivedBytes", "sentBytes", "periodReceivedBytes", "periodSentBytes"):
                assert category[field] == row[field]
    assert sum(row["periodReceivedBytes"] for row in rows) == final["receivedBytes"]
    assert sum(row["periodSentBytes"] for row in rows) == final["sentBytes"]


if __name__ == "__main__":
    main()
