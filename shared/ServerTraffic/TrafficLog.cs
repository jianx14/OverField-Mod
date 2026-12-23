using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ServerTraffic
{
    // Counts bytes at the stream boundary, including framing. No message contents are retained.
    internal sealed class TrafficLog : IDisposable
    {
        private sealed class Counter
        {
            internal long Received, Sent, PreviousReceived, PreviousSent;
        }
        private readonly object _gate = new();
        private readonly Dictionary<string, Counter> _counters = new(StringComparer.Ordinal);
        private readonly string _service, _directory;
        private readonly int _port;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _reporter;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _previousSeconds;
        private bool _fileErrorReported;
        private int _disposed;
        private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

        public TrafficLog(string service, int port, string logDirectory)
        {
            _service = service; _port = port; _directory = Path.GetFullPath(logDirectory);
            string? setting = Environment.GetEnvironmentVariable("TRAFFIC_LOG_INTERVAL_SECONDS");
            int seconds = 60;
            if (!string.IsNullOrWhiteSpace(setting) && (!int.TryParse(setting, out seconds) || seconds < 1 || seconds > 86400))
                throw new ArgumentException("TRAFFIC_LOG_INTERVAL_SECONDS 必须为 1–86400 的整数");
            Report("start");
            _reporter = Task.Run(async () =>
            {
                try
                {
                    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
                    while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false)) Report("interval");
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            });
        }

        public Stream Wrap(Stream stream, string category, bool leaveOpen = true)
        {
            lock (_gate)
            {
                if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(TrafficLog));
                if (!_counters.TryGetValue(category, out var counter)) _counters.Add(category, counter = new Counter());
                return new MeteredStream(stream, counter, leaveOpen);
            }
        }

        private void Report(string kind)
        {
            lock (_gate)
            {
                double elapsed = _clock.Elapsed.TotalSeconds;
                double period = Math.Max(0, elapsed - _previousSeconds);
                long received = 0, sent = 0, deltaReceived = 0, deltaSent = 0;
                var categories = _counters.Select(pair =>
                {
                    Counter c = pair.Value;
                    long rx = Interlocked.Read(ref c.Received), tx = Interlocked.Read(ref c.Sent);
                    long dr = rx - c.PreviousReceived, dt = tx - c.PreviousSent;
                    received += rx; sent += tx; deltaReceived += dr; deltaSent += dt;
                    c.PreviousReceived = rx; c.PreviousSent = tx;
                    return new { category = pair.Key, receivedBytes = rx, sentBytes = tx, periodReceivedBytes = dr, periodSentBytes = dt };
                }).ToArray();
                _previousSeconds = elapsed;
                // Advance the check boundary even while idle, so the next rate covers
                // its actual check period rather than all skipped idle periods.
                if (kind == "interval" && deltaReceived == 0 && deltaSent == 0) return;
                DateTimeOffset now = DateTimeOffset.UtcNow;
                var record = new
                {
                    timestamp = now, startedAt = _startedAt, service = _service, port = _port,
                    processId = Environment.ProcessId, kind, elapsedSeconds = elapsed, periodSeconds = period,
                    receivedBytes = received, sentBytes = sent, periodReceivedBytes = deltaReceived, periodSentBytes = deltaSent,
                    receiveBytesPerSecond = period > 0 ? deltaReceived / period : 0,
                    sendBytesPerSecond = period > 0 ? deltaSent / period : 0, categories
                };
                try
                {
                    Directory.CreateDirectory(_directory);
                    string path = Path.Combine(_directory, $"traffic-{_service}-{_port}-{now:yyyyMMdd}.jsonl");
                    File.AppendAllText(path, JsonSerializer.Serialize(record) + "\n", new UTF8Encoding(false));
                    _fileErrorReported = false;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    if (!_fileErrorReported)
                    {
                        try { Console.Error.WriteLine("[流量] 日志写入失败，计数继续，后续记录时重试: " + ex.Message); }
                        catch (IOException) { }
                        _fileErrorReported = true;
                    }
                }
            }
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _stop.Cancel();
            _reporter.GetAwaiter().GetResult();
            Report("stop");
            _stop.Dispose();
        }

        private sealed class MeteredStream : Stream
        {
            private readonly Stream _inner;
            private readonly Counter _counter;
            private readonly bool _leaveOpen;
            internal MeteredStream(Stream inner, Counter counter, bool leaveOpen) { _inner = inner; _counter = counter; _leaveOpen = leaveOpen; }
            public override bool CanRead => _inner.CanRead;
            public override bool CanSeek => _inner.CanSeek;
            public override bool CanWrite => _inner.CanWrite;
            public override bool CanTimeout => _inner.CanTimeout;
            public override long Length => _inner.Length;
            public override long Position { get => _inner.Position; set => _inner.Position = value; }
            public override int ReadTimeout { get => _inner.ReadTimeout; set => _inner.ReadTimeout = value; }
            public override int WriteTimeout { get => _inner.WriteTimeout; set => _inner.WriteTimeout = value; }
            public override int Read(byte[] buffer, int offset, int count) { int n = _inner.Read(buffer, offset, count); Interlocked.Add(ref _counter.Received, n); return n; }
            public override int Read(Span<byte> buffer) { int n = _inner.Read(buffer); Interlocked.Add(ref _counter.Received, n); return n; }
            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            { int n = await _inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false); Interlocked.Add(ref _counter.Received, n); return n; }
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            { int n = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false); Interlocked.Add(ref _counter.Received, n); return n; }
            public override void Write(byte[] buffer, int offset, int count) { _inner.Write(buffer, offset, count); Interlocked.Add(ref _counter.Sent, count); }
            public override void Write(ReadOnlySpan<byte> buffer) { _inner.Write(buffer); Interlocked.Add(ref _counter.Sent, buffer.Length); }
            public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            { await _inner.WriteAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false); Interlocked.Add(ref _counter.Sent, count); }
            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            { await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false); Interlocked.Add(ref _counter.Sent, buffer.Length); }
            public override void Flush() => _inner.Flush();
            public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
            public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
            public override void SetLength(long value) => _inner.SetLength(value);
            protected override void Dispose(bool disposing) { if (disposing && !_leaveOpen) _inner.Dispose(); base.Dispose(disposing); }
            public override ValueTask DisposeAsync() { if (!_leaveOpen) return _inner.DisposeAsync(); return default; }
        }
    }
}
