"""Real-process mirror regression tests using only Python's standard library.

Run: python TcpFileServer/verify_mirror.py [path/to/TcpFileServer.dll]
Build Release first. All ports are dynamically allocated; all data and logs live
in a temporary directory. On failure logs are printed before cleanup. Production
files (including mod.dll) are never changed.
"""
import hashlib
import json
from pathlib import Path
import shutil
import socket
import socketserver
import struct
import subprocess
import sys
import tempfile
import threading
import time
import uuid

BASE = Path(__file__).resolve().parent
DLL = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else BASE / 'bin/Release/net6.0/win-x64/TcpFileServer.dll'
PASSED = []


def check(value, label):
    if not value:
        raise AssertionError(label)
    PASSED.append(label)
    print('PASS', label, flush=True)


def exact(sock, count):
    data = bytearray()
    while len(data) < count:
        part = sock.recv(count - len(data))
        if not part:
            raise EOFError(f'expected {count} bytes, got {len(data)}')
        data.extend(part)
    return bytes(data)


def request(port, path):
    with socket.create_connection(('127.0.0.1', port), timeout=3) as sock:
        sock.settimeout(3)
        name = path.encode('utf-8')
        sock.sendall(struct.pack('>i', len(name)) + name)
        status, length = struct.unpack('>Bi', exact(sock, 5))
        if length < 0 or length > 32 * 1024 * 1024:
            raise AssertionError(f'unexpected response length: {length}')
        return status, exact(sock, length)


def free_port():
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        return sock.getsockname()[1]


def eventually(predicate, label, seconds=12):
    deadline = time.monotonic() + seconds
    last = None
    while time.monotonic() < deadline:
        try:
            if predicate():
                check(True, label)
                return
        except (OSError, EOFError, ValueError) as error:
            last = error
        time.sleep(.05)
    raise AssertionError(f'{label}: timed out; last error: {last}')


def write_config(path, root=None, interval=60):
    path.write_text(json.dumps({'rootServer': root, 'syncIntervalSeconds': interval,
                                'syncTimeoutSeconds': 3}), encoding='utf-8')


class Server:
    def __init__(self, temp, label, root, config=None, dll=DLL):
        self.port = free_port()
        self.log_path = temp / (label + '.log')
        self.log = self.log_path.open('wb')
        # Unique bytes prove this owned child serves the probed listener, rather
        # than merely observing an unrelated listener that won a port race.
        self.marker = '.verify-owned-' + uuid.uuid4().hex
        self.token = uuid.uuid4().bytes
        (root / self.marker).write_bytes(self.token)
        args = ['dotnet', str(dll), str(self.port), str(root), '4', '1']
        if config is not None:
            args.append(str(config))
        self.process = subprocess.Popen(args, stdin=subprocess.PIPE,
                                        stdout=self.log, stderr=self.log)

    def ready(self):
        def owned():
            if self.process.poll() is not None:
                raise AssertionError(f'owned child exited: {self.process.returncode}')
            if request(self.port, self.marker) != (0, self.token):
                return False
            time.sleep(.05)
            if self.process.poll() is not None:
                raise AssertionError('owned child exited after readiness probe')
            return True
        eventually(owned, 'owned child ready: ' + self.log_path.stem)
        return self

    def command(self, text):
        if self.process.poll() is not None:
            raise AssertionError('child exited before command: ' + text)
        self.process.stdin.write((text + '\n').encode())
        self.process.stdin.flush()

    def text(self):
        data = self.log_path.read_bytes()
        try:
            return data.decode('utf-8')
        except UnicodeDecodeError:
            # .NET Console output on Windows may retain the system codepage
            # even when redirected to a file (Chinese Windows commonly CP936).
            return data.decode('gb18030', errors='replace')

    def close(self):
        try:
            if self.process.poll() is None:
                self.command('stop')
                try:
                    self.process.wait(timeout=8)
                except subprocess.TimeoutExpired:
                    self.process.kill()
                    self.process.wait(timeout=5)
                    raise AssertionError('owned child did not stop gracefully')
            check(self.process.returncode == 0, 'child exits cleanly: ' + self.log_path.stem)
        finally:
            if self.process.poll() is None:
                self.process.kill()
                self.process.wait(timeout=5)
            self.process.stdin.close()
            self.log.close()


class FakeUpstream:
    def __init__(self):
        self.lock = threading.Lock()
        self.files = []
        self.bodies = {}
        self.requests = []
        self.hold_path = None
        self.held = threading.Event()
        self.release = threading.Event()
        owner = self

        class Handler(socketserver.BaseRequestHandler):
            def handle(self):
                self.request.settimeout(3)
                try:
                    length, = struct.unpack('>i', exact(self.request, 4))
                    if length < 0 or length > 4096:
                        return
                    name = exact(self.request, length).decode('utf-8')
                    with owner.lock:
                        owner.requests.append(name)
                        if name == '@mirror/manifest.json':
                            body = json.dumps({'version': 1, 'files': owner.files}).encode()
                            reply = (0, body, len(body))
                        else:
                            reply = owner.bodies.get(name, (1, b'', 0))
                        hold = name == owner.hold_path
                    if hold:
                        owner.held.set()
                        if not owner.release.wait(timeout=10):
                            return
                    status, body, advertised = reply
                    self.request.sendall(struct.pack('>Bi', status, advertised) + body)
                except (OSError, EOFError, UnicodeError):
                    pass

        class TCPServer(socketserver.ThreadingTCPServer):
            daemon_threads = True
            allow_reuse_address = False

        self.server = TCPServer(('127.0.0.1', 0), Handler)
        self.port = self.server.server_address[1]
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()

    def configure(self, files, bodies, hold_path=None):
        with self.lock:
            self.files = files
            self.bodies = bodies
            self.requests.clear()
            self.hold_path = hold_path
            self.held.clear()
            self.release.clear()

    def close(self):
        self.release.set()
        self.server.shutdown()
        self.server.server_close()
        self.thread.join(timeout=4)
        check(not self.thread.is_alive(), 'fake upstream shuts down')


def entry(path, body):
    return {'path': path, 'size': len(body), 'sha256': hashlib.sha256(body).hexdigest()}


def main():
    if not DLL.is_file():
        raise SystemExit(f'Build the server first; missing {DLL}')
    children = []
    fake = None
    with tempfile.TemporaryDirectory(prefix='.mirror-verify-', dir=BASE) as folder:
        temp = Path(folder)
        try:
            # Exercise the unchanged four-argument form in an isolated app
            # directory: never create the default config beside the real build.
            app, standalone = temp / 'app', temp / 'standalone'
            app.mkdir()
            standalone.mkdir()
            for suffix in ('.dll', '.deps.json', '.runtimeconfig.json'):
                source = DLL.with_name(DLL.stem + suffix)
                shutil.copy2(source, app / source.name)
            default_server = Server(temp, 'default-config', standalone,
                                    dll=app / DLL.name)
            children.append(default_server)
            default_server.ready()
            default_path = app / 'TcpFileServer.sync.json'
            eventually(lambda: default_path.is_file(), 'four original arguments create default config beside executable')
            defaults = json.loads(default_path.read_text(encoding='utf-8-sig'))
            check(not defaults['rootServer'] and defaults['syncIntervalSeconds'] == 60
                  and defaults['syncTimeoutSeconds'] == 30, 'default standalone settings are 60s interval and 30s timeout')
            for label, config_body in [('malformed-json', '{'),
                                       ('invalid-interval', '{"syncIntervalSeconds":0}')]:
                bad_config = temp / (label + '.json')
                bad_config.write_text(config_body, encoding='utf-8')
                with (temp / (label + '.log')).open('wb') as bad_log:
                    failed = subprocess.run(['dotnet', str(DLL), str(free_port()), str(standalone),
                                             '4', '1', str(bad_config)], stdin=subprocess.DEVNULL,
                                            stdout=bad_log, stderr=bad_log, timeout=8)
                check(failed.returncode != 0, 'bad configuration exits before serving: ' + label)
            root, replica = temp / 'root', temp / 'replica'
            root.mkdir()
            replica.mkdir()
            (root / 'Resources' / '中文 子目录').mkdir(parents=True)
            payloads = {'hello.txt': b'hello original', 'empty.bin': b'',
                        'Resources/中文 子目录/资源.bin': bytes(range(256)) * 8192,
                        'large.bin': bytes(range(256)) * 40960,
                        'version.json': b'{"version":"initial"}'}
            for name, body in payloads.items():
                (root / name).write_bytes(body)
            root_config, child_config = temp / 'root.json', temp / 'child.json'
            # Explicit nonexistent config must be created and behave as root.
            upstream = Server(temp, 'root', root, root_config)
            children.append(upstream)
            upstream.ready()
            eventually(lambda: root_config.is_file(), 'missing explicit config is created')
            check(not json.loads(root_config.read_text(encoding='utf-8-sig'))['rootServer'],
                  'created default config runs as standalone root')
            status, manifest_body = request(upstream.port, '@mirror/manifest.json')
            manifest = json.loads(manifest_body)
            check(status == 0 and manifest['version'] == 1, 'root exposes version 1 mirror manifest')
            rows = {row['path']: row for row in manifest['files']}
            check(all(rows[name] == entry(name, body) for name, body in payloads.items()),
                  'manifest covers nested Unicode files, exact size and SHA256')
            write_config(child_config, f'127.0.0.1:{upstream.port}')
            (replica / 'keep-extra.txt').write_bytes(b'local extra')
            child = Server(temp, 'replica', replica, child_config)
            children.append(child)
            child.ready()
            saved_config = child_config.read_bytes()
            rejected = child.text().count('设置失败')
            child.command(f'root 127.0.0.1:{child.port}')
            eventually(lambda: child.text().count('设置失败') > rejected, 'direct self root is rejected')
            check(child_config.read_bytes() == saved_config,
                  'self root rejection does not persist invalid endpoint')
            def all_match(expected):
                return all((replica / name).is_file() and (replica / name).read_bytes() == body
                           for name, body in expected.items())
            eventually(lambda: all_match(payloads), 'startup immediately mirrors all files without waiting 60 seconds')
            check((replica / 'keep-extra.txt').read_bytes() == b'local extra', 'extra replica files are retained')
            check(request(child.port, 'hello.txt') == (0, payloads['hello.txt']), 'running replica serves legacy TCP clients')
            check(request(child.port, 'Resources/中文 子目录/资源.bin') == (0, payloads['Resources/中文 子目录/资源.bin']),
                  'legacy client downloads nested Unicode mirror file')
            mtimes = {name: (replica / name).stat().st_mtime_ns for name in payloads}
            child.command('sync')
            time.sleep(1.2)
            check(all((replica / name).stat().st_mtime_ns == stamp for name, stamp in mtimes.items()),
                  'unchanged manual sync does not rewrite file mtimes')
            payloads['hello.txt'] = b'changed by manual sync'
            payloads['new.txt'] = b'new addition'
            payloads['version.json'] = b'{"version":"manual"}'
            for name in ('hello.txt', 'new.txt', 'version.json'):
                (root / name).write_bytes(payloads[name])
            child.command('sync')
            eventually(lambda: all_match(payloads), 'manual sync publishes modified and added files')
            check((replica / 'Resources/中文 子目录/资源.bin').stat().st_mtime_ns == mtimes['Resources/中文 子目录/资源.bin'],
                  'changed sync leaves unchanged large file untouched')
            child.command('interval 1')
            eventually(lambda: json.loads(child_config.read_text(encoding='utf-8-sig'))['syncIntervalSeconds'] == 1,
                       'interval command persists requested config')
            payloads['periodic.txt'] = b'periodic update'
            (root / 'periodic.txt').write_bytes(payloads['periodic.txt'])
            eventually(lambda: all_match(payloads), 'one-second periodic sync runs without manual trigger', seconds=8)
            child.command('root off')
            eventually(lambda: not json.loads(child_config.read_text(encoding='utf-8-sig'))['rootServer'],
                       'root off persists standalone mode')
            # Allow an already running sync to finish before checking disabled mode.
            time.sleep(1.2)
            (root / 'disabled.txt').write_bytes(b'must not copy')
            child.command('sync')
            time.sleep(1.3)
            check(not (replica / 'disabled.txt').exists(), 'root off disables future sync rounds')
            unused_port = free_port()
            child.command(f'root 127.0.0.1:{unused_port}')
            eventually(lambda: json.loads(child_config.read_text(encoding='utf-8-sig'))['rootServer']
                       == f'127.0.0.1:{unused_port}', 'root endpoint command persists requested config')
            child.command('sync')
            time.sleep(1.2)
            check(child.process.poll() is None and request(child.port, 'hello.txt') == (0, payloads['hello.txt']),
                  'unavailable upstream preserves mirrored files and legacy service')
            fake = FakeUpstream()
            # A valid complete file precedes each invalid row. Nothing from a
            # failed round may publish, even if a prior download was successful.
            good = b'new body that must remain staged'
            old_hello = (replica / 'hello.txt').read_bytes()
            old_version = (replica / 'version.json').read_bytes()
            attack_cases = [('../outside.txt', 'traversal'),
                            ('..\\outside.txt', 'backslash traversal'),
                            (str(temp / 'outside.txt'), 'absolute path'),
                            ((temp / 'outside.txt').as_posix(), 'drive absolute path'),
                            ('hello.txt:evil', 'alternate data stream')]
            child.command('interval 60')
            for path, label in attack_cases:
                failures = child.text().count('保留本地文件')
                fake.configure([entry('hello.txt', good), entry(path, b'bad')],
                               {'hello.txt': (0, good, len(good)), path: (0, b'bad', 3)})
                child.command(f'root 127.0.0.1:{fake.port}')
                child.command('sync')
                eventually(lambda: '@mirror/manifest.json' in fake.requests, 'fake manifest requested: ' + label)
                eventually(lambda: child.text().count('保留本地文件') > failures,
                           'rejected sync round completed: ' + label)
                check((replica / 'hello.txt').read_bytes() == old_hello and not (temp / 'outside.txt').exists(),
                      'malicious manifest rejects entire round without outside write: ' + label)
            bad_body = b'x' * len(good)
            for label, response in [('hash mismatch', (0, bad_body, len(bad_body))),
                                    ('truncated body', (0, b'x', len(good)))]:
                failures = child.text().count('保留本地文件')
                fake.configure([entry('hello.txt', good), entry('zz-broken.bin', good), entry('version.json', b'new version')],
                               {'hello.txt': (0, good, len(good)), 'zz-broken.bin': response,
                                'version.json': (0, b'new version', 11)})
                child.command('sync')
                eventually(lambda: 'zz-broken.bin' in fake.requests, 'bad file requested: ' + label)
                eventually(lambda: child.text().count('保留本地文件') > failures,
                           'failed download round completed: ' + label)
                check((replica / 'hello.txt').read_bytes() == old_hello
                      and (replica / 'version.json').read_bytes() == old_version
                      and not (replica / 'zz-broken.bin').exists(),
                      'failed staged round publishes no files or version: ' + label)
            unchanged = payloads['Resources/中文 子目录/资源.bin']
            fake.configure([entry('hello.txt', good), entry('Resources/中文 子目录/资源.bin', unchanged),
                            entry('version.json', b'new version')],
                           {'hello.txt': (0, good, len(good)), 'version.json': (0, b'new version', 11)},
                           hold_path='version.json')
            child.command('sync')
            eventually(fake.held.is_set, 'upstream pauses final staged file before publication')
            check((replica / 'hello.txt').read_bytes() == old_hello
                  and (replica / 'version.json').read_bytes() == old_version,
                  'all downloads finish validation before any replacement publishes')
            check(request(child.port, 'hello.txt') == (0, old_hello),
                  'legacy downloads stay available with old complete bytes during staging')
            fake.release.set()
            eventually(lambda: (replica / 'hello.txt').read_bytes() == good
                       and (replica / 'version.json').read_bytes() == b'new version',
                       'healthy upstream recovers after rejected rounds')
            check('Resources/中文 子目录/资源.bin' not in fake.requests,
                  'sync downloads only changed files, never requests unchanged bytes')
            before_status = len(child.text())
            child.command('status')
            eventually(lambda: '状态' in child.text()[before_status:]
                       and f'127.0.0.1:{fake.port}' in child.text()[before_status:],
                       'status command emits server state')
            fake.configure([entry('cancelled.txt', b'pending')],
                           {'cancelled.txt': (0, b'pending', 7)}, hold_path='cancelled.txt')
            child.command('sync')
            eventually(fake.held.is_set, 'in-flight sync is blocked awaiting upstream response')
            child.command('root off')
            child.command('interval 1')
            eventually(lambda: not json.loads(child_config.read_text(encoding='utf-8-sig'))['rootServer'],
                       'final root off saved')
            eventually(lambda: json.loads(child_config.read_text(encoding='utf-8-sig'))['syncIntervalSeconds'] == 1,
                       'final one-second interval saved')
            check(request(child.port, 'hello.txt') == (0, good),
                  'root off keeps legacy service available while cancelling in-flight sync')
            fake.release.set()
            time.sleep(.5)
            check(not (replica / 'cancelled.txt').exists(), 'root off cancels in-flight download without publication')
            child.close()
            children.remove(child)
            resumed = Server(temp, 'replica-restart', replica, child_config)
            children.append(resumed)
            resumed.ready()
            resumed.command('status')
            eventually(lambda: '周期: 1s' in resumed.text() and '无（根服务器）' in resumed.text(),
                       'restart loads persisted root off and interval settings')
            check(request(resumed.port, 'hello.txt') == (0, good),
                  'restart preserves already mirrored files for legacy clients')
        except BaseException:
            for server in children:
                print('\n--- ' + server.log_path.name + ' ---\n' + server.text(), file=sys.stderr)
            raise
        finally:
            errors = []
            for server in reversed(children):
                try:
                    server.close()
                except BaseException as error:
                    errors.append(error)
            if fake is not None:
                fake.close()
            if errors:
                raise errors[0]
    print(f'PASS {len(PASSED)} mirror checks; owned children stopped and temporary data removed', flush=True)


if __name__ == '__main__':
    main()
