"""Focused real-TCP traffic accounting checks; never touches an existing service."""
import json
import os
from pathlib import Path
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import time

DLL = Path(sys.argv[1] if len(sys.argv) > 1 else "artifacts/tcp-traffic/TcpFileServer.dll").resolve()


def free_port():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


def wait_until(predicate, description, timeout=12):
    limit = time.monotonic() + timeout
    while time.monotonic() < limit:
        if predicate():
            return
        time.sleep(0.04)
    raise AssertionError("Timed out: " + description)


class Server:
    def __init__(self, root, config, logs, upstream=None, extra_env=None):
        self.port = free_port()
        config.write_text(json.dumps({"rootServer": upstream, "syncIntervalSeconds": 86400,
                                      "syncTimeoutSeconds": 5}), encoding="utf-8")
        env = os.environ.copy()
        env.update(SERVER_TRAFFIC_LOG_DIR=str(logs), TRAFFIC_LOG_INTERVAL_SECONDS="1")
        if extra_env:
            for key, value in extra_env.items():
                if value is None:
                    env.pop(key, None)
                else:
                    env[key] = value
        self.lines = []
        self.proc = subprocess.Popen(["dotnet", str(DLL), str(self.port), str(root), "64", "5", str(config)],
                                     stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                     text=True, encoding="utf-8", errors="replace", env=env)
        self.reader = threading.Thread(target=lambda: self.lines.extend(self.proc.stdout), daemon=True)
        self.reader.start()
        self.logs = logs

    def ready(self):
        wait_until(lambda: any("[TCP] 监听" in line for line in self.lines) or self.proc.poll() is not None,
                   "server startup")
        assert self.proc.poll() is None, "".join(self.lines)

    def stop(self):
        if self.proc.poll() is None:
            self.proc.stdin.write("stop\n")
            self.proc.stdin.flush()
            try:
                self.proc.wait(timeout=12)
            except subprocess.TimeoutExpired:
                self.proc.kill()
                self.proc.wait()
                raise
        self.reader.join(timeout=2)
        assert self.proc.returncode == 0, "".join(self.lines)

    def records(self):
        paths = list(self.logs.glob(f"traffic-TcpFileServer-{self.port}-*.jsonl"))
        return [json.loads(line) for path in paths for line in path.read_text(encoding="utf-8").splitlines()]


def exchange(port, request):
    with socket.create_connection(("127.0.0.1", port), timeout=5) as sock:
        sock.sendall(request)
        response = bytearray()
        while True:
            part = sock.recv(65536)
            if not part:
                return bytes(response)
            response.extend(part)


def frame(name):
    encoded = name.encode("utf-8")
    return struct.pack(">i", len(encoded)) + encoded


def check_records(server, expected):
    records = server.records()
    assert records[0]["kind"] == "start", records
    assert records[-1]["kind"] == "stop", records
    assert any(r["kind"] == "interval" for r in records), records
    stop = records[-1]
    assert (stop["receivedBytes"], stop["sentBytes"]) == tuple(map(sum, zip(*expected.values()))), stop
    categories = {r["category"]: (r["receivedBytes"], r["sentBytes"]) for r in stop["categories"]}
    assert categories == expected, (categories, expected)
    assert sum(r["periodReceivedBytes"] for r in records) == stop["receivedBytes"], records
    assert sum(r["periodSentBytes"] for r in records) == stop["sentBytes"], records
    for r in records:
        assert r["service"] == "TcpFileServer" and r["port"] == server.port, r
        for count, rate in (("periodReceivedBytes", "receiveBytesPerSecond"),
                            ("periodSentBytes", "sendBytesPerSecond")):
            assert abs(r[rate] * r["periodSeconds"] - r[count]) < 0.01, r
    return {"port": server.port, "categories": categories, "records": [r["kind"] for r in records]}


def main():
    assert DLL.is_file(), DLL
    servers = []
    with tempfile.TemporaryDirectory(prefix="tcp-traffic-", dir=DLL.parent.parent) as temp:
        base = Path(temp)
        root, mirror_root, logs = base / "root", base / "mirror", base / "logs"
        root.mkdir()
        mirror_root.mkdir()
        payload = bytes(range(256)) * 1027
        (root / "payload.bin").write_bytes(payload)
        try:
            source = Server(root, base / "root.json", logs)
            servers.append(source)
            source.ready()
            direct_rx = direct_tx = 0

            def request(name=None, raw=None, status=0):
                nonlocal direct_rx, direct_tx
                wire = raw if raw is not None else frame(name)
                response = exchange(source.port, wire)
                assert len(response) >= 5 and response[0] == status, (name, response)
                assert struct.unpack(">i", response[1:5])[0] == len(response) - 5, response[:5]
                direct_rx += len(wire)
                direct_tx += len(response)
                return response[5:]

            assert request("payload.bin") == payload
            assert request("missing.bin", status=1) == b""
            assert request("../outside", status=2)
            escaped_name = "bad\n\r\x1b[31m.txt"
            assert request(escaped_name, status=2)
            assert request(raw=struct.pack(">i", 0), status=2)
            manifest = request("@mirror/manifest.json")
            assert len(json.loads(manifest)["files"]) == 1
            assert json.loads(request("@resources/emoji/manifest.json"))["items"] == []
            replica = Server(mirror_root, base / "replica.json", logs, f"127.0.0.1:{source.port}")
            servers.append(replica)
            replica.ready()
            wait_until(lambda: any("同步成功" in line or "[MIRROR] 下载 1" in line for line in replica.lines), "mirror sync")
            assert (mirror_root / "payload.bin").read_bytes() == payload
            upstream_tx = len(frame("@mirror/manifest.json")) + len(frame("payload.bin"))
            upstream_rx = 5 + len(manifest) + 5 + len(payload)
            client_request = frame("payload.bin")
            assert exchange(replica.port, client_request) == b"\0" + struct.pack(">i", len(payload)) + payload
            wait_until(lambda: all(any(r["kind"] == "interval" for r in s.records()) for s in servers), "periodic JSONL")
            replica.stop()
            source.stop()
            request_lines = [line for line in source.lines if "[TCP] 请求 " in line]
            names = [json.loads(line.split(": ", 1)[1]) for line in request_lines]
            for expected_name in ("payload.bin", "missing.bin", "../outside", escaped_name,
                                  "@mirror/manifest.json", "@resources/emoji/manifest.json"):
                assert expected_name in names, (expected_name, source.lines)
            assert all("127.0.0.1:" in line for line in request_lines), request_lines
            assert not any("[流量]" in line or "流量日志目录" in line for s in servers for line in s.lines)
            results = [check_records(source, {"clients": (direct_rx + upstream_tx, direct_tx + upstream_rx)}),
                       check_records(replica, {"upstream": (upstream_rx, upstream_tx),
                                               "clients": (len(client_request), 5 + len(payload))})]
            # Invalid settings must fail before listening; no real service is stopped.
            invalid = Server(root, base / "invalid.json", root / "forbidden-logs")
            servers.append(invalid)
            invalid.proc.wait(timeout=8)
            invalid.reader.join(timeout=2)
            assert invalid.proc.returncode == 1 and any("必须位于服务根目录之外" in line for line in invalid.lines), invalid.lines
            assert not (root / "forbidden-logs").exists()
            invalid_interval = Server(root, base / "invalid-interval.json", logs,
                                      extra_env={"TRAFFIC_LOG_INTERVAL_SECONDS": "0"})
            servers.append(invalid_interval)
            invalid_interval.proc.wait(timeout=8)
            invalid_interval.reader.join(timeout=2)
            assert invalid_interval.proc.returncode == 1 and any("1–86400" in line for line in invalid_interval.lines), invalid_interval.lines
            # Hosting the executable's directory must move default logs outside that root.
            fallback_logs = base / "logs"
            fallback = Server(DLL.parent, base / "fallback.json", fallback_logs,
                              extra_env={"SERVER_TRAFFIC_LOG_DIR": None})
            servers.append(fallback)
            fallback.ready()
            fallback.stop()
            assert fallback.records()[-1]["kind"] == "stop", fallback.lines
            assert not any("[流量]" in line or "流量日志目录" in line for line in fallback.lines), fallback.lines
            print(json.dumps({"result": "PASS", "tcpAccounting": results,
                              "checks": ["file", "missing frame", "invalid path", "bad request length", "resources manifest",
                                         "mirror manifest and file", "period sums and rates", "start/interval/stop",
                                         "root-contained log rejection", "interval rejection", "default log fallback"]}, ensure_ascii=False))
        finally:
            for server in reversed(servers):
                if server.proc.poll() is None:
                    server.stop()


if __name__ == "__main__":
    main()
