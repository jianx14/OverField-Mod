using Chat.Protocol;
using EmojiModule;
using System.Security.Cryptography;
using System.Text;

internal static class EmojiTransportVerification
{
    private static readonly string Hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("transport regression")));
    private const string Channel = "#emoji-regression";
    private const string Name = "hello 世界";
    private const string Prefix = "[mod-emoji:v1:]";

    public static async Task Run(Action<bool, string> check)
    {
        int before = 0;
        void Check(bool ok, string message) { check(ok, "transport: " + message); before++; }
        static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        static async Task<Exception?> Error(Task<bool> operation)
        {
            try { await operation; return null; }
            catch (Exception error) { return error; }
        }

        using var lifetime = new CancellationTokenSource();
        var nativeGate = Gate();
        int nativeCalls = 0, textCalls = 0;
        var native = new EmojiTransport(async (channel, hash, name, token) =>
        {
            nativeCalls++;
            Check(channel == Channel && hash == Hash && name == Name && token == lifetime.Token,
                "native receives channel, hash, name and cancellation token unchanged");
            await nativeGate.Task;
        }, async (_, _, _) => { textCalls++; await Task.Yield(); return 1; });
        var sending = native.SendAsync(Channel, Hash, Name, lifetime.Token);
        Check(nativeCalls == 1 && !sending.IsCompleted && textCalls == 0,
            "native send waits for actual async completion without MSG");
        nativeGate.SetResult();
        Check(!await sending && textCalls == 0 && !native.Legacy,
            "native success requires no local echo and never calls MSG");
        Check(!await native.SendAsync(Channel, Hash, Name, lifetime.Token) && nativeCalls == 2 && textCalls == 0,
            "native success keeps using native on subsequent sends");

        int probes = 0, messages = 0;
        var msgGate = Gate();
        var legacy = new EmojiTransport(async (_, _, _, _) =>
        {
            probes++;
            await Task.Yield();
            throw new ChatException("unknown_command", "native unavailable");
        }, async (channel, text, token) =>
        {
            messages++;
            Check(channel == Channel && text == Prefix + Hash && token == lifetime.Token,
                "fallback MSG carries only canonical codec payload and original channel/token");
            await msgGate.Task;
            return 42;
        });
        // Wait until the MSG delegate is entered without relying on scheduler timing.
        // A separate completion signal also proves SendAsync cannot report an early local echo.
        var entered = Gate();
        var observed = new EmojiTransport(async (_, _, _, _) =>
        {
            await Task.Yield();
            throw new ChatException("unknown_command", "unsupported");
        }, async (_, _, _) => { entered.SetResult(); await msgGate.Task; return 1; });
        var pending = observed.SendAsync(Channel, Hash, Name, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(!pending.IsCompleted, "fallback cannot return success/local echo before MSG completes");
        msgGate.SetResult();
        Check(await pending, "successful async MSG requests exactly the caller's local echo");
        Check(await legacy.SendAsync(Channel, Hash, Name, lifetime.Token), "first unknown_command retries successfully via MSG");
        Check(await legacy.SendAsync(Channel, Hash, Name, lifetime.Token) && probes == 1 && messages == 2 && legacy.Legacy,
            "one unknown_command probe is cached for two consecutive sends on that instance");
        int freshCalls = 0;
        var fresh = new EmojiTransport(async (_, _, _, _) => { freshCalls++; await Task.Yield(); },
            async (_, _, _) => { await Task.Yield(); throw new Exception("fresh instance unexpectedly used MSG"); });
        Check(!await fresh.SendAsync(Channel, Hash, Name, default) && freshCalls == 1 && !fresh.Legacy && legacy.Legacy,
            "new instance probes native independently of another instance's legacy state");

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Exception[] failures =
        {
            new TimeoutException("native timeout"),
            new OperationCanceledException(canceled.Token),
            new ChatException("not_in_channel", "join first"),
            new ChatException("rate_limited", "wait"),
            new ChatException("UNKNOWN_COMMAND", "case must not downgrade"),
            new InvalidOperationException("unknown_command")
        };
        foreach (Exception failure in failures)
        {
            int attempts = 0, fallback = 0;
            var transport = new EmojiTransport(async (_, _, _, _) =>
            { attempts++; await Task.Yield(); throw failure; },
                async (_, _, _) => { fallback++; await Task.Yield(); return 1; });
            var error = await Error(transport.SendAsync(Channel, Hash, Name, lifetime.Token));
            Check(ReferenceEquals(error, failure) && fallback == 0 && !transport.Legacy,
                $"{failure.GetType().Name}/{(failure as ChatException)?.Code ?? failure.Message} propagates without fallback");
            await Error(transport.SendAsync(Channel, Hash, Name, lifetime.Token));
            Check(attempts == 2 && fallback == 0 && !transport.Legacy,
                "failed native attempt does not poison later capability probing: " + failure.GetType().Name + "/" + (failure as ChatException)?.Code);
        }

        foreach (Exception failure in new Exception[]
        {
            new IOException("MSG connection lost"),
            new ChatException("rate_limited", "MSG rejected"),
            new OperationCanceledException(canceled.Token)
        })
        {
            int attempts = 0, fallback = 0;
            var transport = new EmojiTransport(async (_, _, _, _) =>
            { attempts++; await Task.Yield(); throw new ChatException("unknown_command", "unsupported"); },
                async (_, _, _) => { fallback++; await Task.Yield(); throw failure; });
            var error = await Error(transport.SendAsync(Channel, Hash, Name, lifetime.Token));
            Check(ReferenceEquals(error, failure) && attempts == 1 && fallback == 1 && transport.Legacy,
                "MSG failure propagates instead of reporting success/local echo: " + failure.GetType().Name);
            error = await Error(transport.SendAsync(Channel, Hash, Name, lifetime.Token));
            Check(ReferenceEquals(error, failure) && attempts == 1 && fallback == 2,
                "MSG failure retains established legacy capability without repeating native");
        }

        int canceledNative = 0, canceledText = 0;
        var preCanceled = new EmojiTransport(async (_, _, _, _) => { canceledNative++; await Task.Yield(); },
            async (_, _, _) => { canceledText++; await Task.Yield(); return 1; });
        Check(await Error(preCanceled.SendAsync(Channel, Hash, Name, canceled.Token)) is OperationCanceledException
              && canceledNative == 0 && canceledText == 0 && !preCanceled.Legacy,
            "pre-canceled native send invokes neither delegate");
        int oldMessages = messages;
        Check(await Error(legacy.SendAsync(Channel, Hash, Name, canceled.Token)) is OperationCanceledException
              && probes == 1 && messages == oldMessages,
            "pre-canceled legacy send invokes neither delegate");
        using var between = new CancellationTokenSource();
        var cancelDuringProbe = new EmojiTransport(async (_, _, _, _) =>
        { await Task.Yield(); between.Cancel(); throw new ChatException("unknown_command", "unsupported"); },
            async (_, _, _) => { canceledText++; await Task.Yield(); return 1; });
        Check(await Error(cancelDuringProbe.SendAsync(Channel, Hash, Name, between.Token)) is OperationCanceledException
              && canceledText == 0, "cancellation during unknown_command probe prevents fallback MSG");

        string encoded = EmojiTransport.Encode(Hash);
        Check(encoded == Prefix + Hash && EmojiTransport.TryDecode(encoded, out string decoded) && decoded == Hash,
            "codec roundtrip uses fixed v1 prefix followed by exactly the canonical SHA256");
        var rejected = new (string Label, string? Text)[]
        {
            ("null", null), ("ordinary text", "hello world"), ("bare hash", Hash),
            ("short length", Prefix + Hash[..63]), ("long length", Prefix + Hash + "0"),
            ("uppercase hash", Prefix + Hash.ToUpperInvariant()), ("extra text", encoded + " trailing"),
            ("leading text", "prefix " + encoded), ("malformed hex", Prefix + new string('g', 64)),
            ("wrong prefix case", "[MOD-EMOJI:v1:]" + Hash), ("wrong version", "[mod-emoji:v2:]" + Hash),
            ("newline", encoded + "\n"), ("embedded separator", Prefix + Hash[..32] + ":" + Hash[33..]),
            ("forged from field", Prefix + "{\"hash\":\"" + Hash + "\",\"from\":\"admin\"}"),
            ("appended from field", encoded + ";from=admin"),
            ("json envelope", "{\"hash\":\"" + Hash + "\",\"from\":\"admin\",\"channel\":\"#admin\"}")
        };
        foreach (var (label, text) in rejected)
            Check(!EmojiTransport.TryDecode(text, out string badHash) && badHash == "", "strict codec rejects " + label + " without exposing a hash");
        foreach (string invalid in new[] { "", Hash[..63], Hash + "0", Hash.ToUpperInvariant(), new string('g', 64), "../" + Hash })
        {
            bool rejectedEncode = false;
            try { EmojiTransport.Encode(invalid); }
            catch (ArgumentException) { rejectedEncode = true; }
            Check(rejectedEncode, "encoder rejects noncanonical hash: " + (invalid.Length == 64 ? invalid[..8] : "length " + invalid.Length));
        }
        Console.WriteLine($"Emoji transport v1 verification: {before} passed");
        await VerifyScopes(Check);
        await EmojiPrivateVerification.Run(Check);
        Console.WriteLine($"Emoji transport verification total: {before} passed");
    }

    private static async Task VerifyScopes(Action<bool, string> check)
    {
        static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        static async Task<Exception?> Error(Task<bool> operation)
        {
            try { await operation; return null; }
            catch (Exception error) { return error; }
        }
        using var lifetime = new CancellationTokenSource();
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        string longName = new string('界', 200) + ".png";
        var scopes = new[] { EmojiScope.Nearby, EmojiScope.World };
        foreach (EmojiScope scope in scopes)
        {
            string prefix = scope == EmojiScope.Nearby ? "[mod-emoji:v2:n:]" : "[mod-emoji:v2:w:]";
            string encoded = EmojiTransport.Encode(Hash, scope);
            check(encoded == prefix + Hash && encoded.Length == prefix.Length + 64,
                $"{scope}: v2 contains only fixed scope prefix and canonical hash");
            check(EmojiTransport.TryDecode(encoded, out string decoded, out EmojiScope decodedScope)
                  && decoded == Hash && decodedScope == scope
                  && EmojiTransport.TryDecode(encoded, out string compatibleHash) && compatibleHash == Hash,
                $"{scope}: both decoder entry points accept v2");
            foreach (EmojiScope receiverTab in scopes)
            {
                // A receiver's current tab is deliberately not an input to decoding/routing.
                EmojiScope routedScope = receiverTab;
                bool decodedForReceiver = EmojiTransport.TryDecode(encoded, out string routedHash, out routedScope);
                EmojiScope nativeScope = receiverTab;
                bool decodedNativeForReceiver = EmojiTransport.TryDecodeNativeScope(prefix, out nativeScope);
                var envelope = new EmojiEnvelope(Channel, "authenticated-sender", routedHash, Name, routedScope);
                check(decodedForReceiver && decodedNativeForReceiver && nativeScope == scope
                      && envelope.Scope == scope && envelope.From == "authenticated-sender" && envelope.Channel == Channel,
                    $"{scope}: receiver tab {receiverTab} cannot alter decoded scope or authenticated identity");
            }

            var nativeGate = Gate();
            int nativeCalls = 0, textCalls = 0;
            var native = new EmojiTransport(async (channel, hash, name, token) =>
            {
                nativeCalls++;
                check(channel == Channel && hash == Hash && token == lifetime.Token && name == prefix,
                    $"{scope}: native preserves channel/hash/token and uses exact scope name instead of long filename");
                check(name.Length <= 64 && !name.Any(char.IsControl)
                      && EmojiTransport.TryDecodeNativeScope(name, out EmojiScope received) && received == scope,
                    $"{scope}: server-compatible native name roundtrips scope");
                await nativeGate.Task;
            }, (_, _, _) => { textCalls++; return Task.FromResult(1); });
            Task<bool> pending = native.SendAsync(Channel, Hash, longName, lifetime.Token, scope);
            check(nativeCalls == 1 && textCalls == 0 && !pending.IsCompleted,
                $"{scope}: scoped native waits for completion before returning");
            nativeGate.SetResult();
            check(!await pending && !native.Legacy && textCalls == 0,
                $"{scope}: scoped native succeeds without local echo or MSG");

            int probes = 0, messages = 0;
            var msgGate = Gate();
            var entered = Gate();
            var legacy = new EmojiTransport(async (_, _, name, _) =>
            {
                probes++;
                check(name == prefix, $"{scope}: capability probe uses scoped native name");
                await Task.Yield();
                throw new ChatException("unknown_command", "unsupported");
            }, async (channel, text, token) =>
            {
                messages++;
                check(channel == Channel && token == lifetime.Token && text == encoded
                      && EmojiTransport.TryDecode(text, out string hash, out EmojiScope received)
                      && hash == Hash && received == scope,
                    $"{scope}: actual fallback MSG roundtrips hash/scope without filename or sender identity");
                entered.TrySetResult();
                await msgGate.Task;
                return 1;
            });
            pending = legacy.SendAsync(Channel, Hash, longName, lifetime.Token, scope);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            check(!pending.IsCompleted && legacy.Legacy, $"{scope}: fallback waits for MSG before local echo");
            msgGate.SetResult();
            check(await pending, $"{scope}: fallback success requests local echo");
            check(await legacy.SendAsync(Channel, Hash, longName, lifetime.Token, scope)
                  && probes == 1 && messages == 2, $"{scope}: fallback capability is cached");

            foreach (Exception failure in new Exception[]
            {
                new TimeoutException("native timeout"), new OperationCanceledException(canceled.Token),
                new ChatException("not_in_channel", "join first"), new ChatException("rate_limited", "wait"),
                new ChatException("UNKNOWN_COMMAND", "wrong case"), new InvalidOperationException("unknown_command")
            })
            {
                int attempts = 0, fallback = 0;
                var transport = new EmojiTransport(async (_, _, _, _) =>
                { attempts++; await Task.Yield(); throw failure; },
                    (_, _, _) => { fallback++; return Task.FromResult(1); });
                var error = await Error(transport.SendAsync(Channel, Hash, longName, lifetime.Token, scope));
                check(ReferenceEquals(error, failure) && attempts == 1 && fallback == 0 && !transport.Legacy,
                    $"{scope}: native {failure.GetType().Name}/{(failure as ChatException)?.Code} propagates without downgrade");
                await Error(transport.SendAsync(Channel, Hash, longName, lifetime.Token, scope));
                check(attempts == 2 && fallback == 0 && !transport.Legacy,
                    $"{scope}: native failure leaves capability probing available");
            }
            foreach (Exception failure in new Exception[]
            {
                new IOException("MSG lost"), new ChatException("rate_limited", "MSG rejected"),
                new OperationCanceledException(canceled.Token)
            })
            {
                int attempts = 0, fallback = 0;
                var transport = new EmojiTransport((_, _, _, _) =>
                { attempts++; throw new ChatException("unknown_command", "unsupported"); },
                    async (_, _, _) => { fallback++; await Task.Yield(); throw failure; });
                var error = await Error(transport.SendAsync(Channel, Hash, longName, lifetime.Token, scope));
                check(ReferenceEquals(error, failure) && attempts == 1 && fallback == 1 && transport.Legacy,
                    $"{scope}: MSG failure never reports success/local echo");
                error = await Error(transport.SendAsync(Channel, Hash, longName, lifetime.Token, scope));
                check(ReferenceEquals(error, failure) && attempts == 1 && fallback == 2,
                    $"{scope}: MSG failure preserves legacy state");
            }
            int canceledNative = 0, canceledText = 0;
            var preCanceled = new EmojiTransport((_, _, _, _) => { canceledNative++; return Task.CompletedTask; },
                (_, _, _) => { canceledText++; return Task.FromResult(1); });
            check(await Error(preCanceled.SendAsync(Channel, Hash, longName, canceled.Token, scope)) is OperationCanceledException
                  && canceledNative == 0 && canceledText == 0 && !preCanceled.Legacy,
                $"{scope}: pre-canceled native invokes neither delegate");
            check(await Error(legacy.SendAsync(Channel, Hash, longName, canceled.Token, scope)) is OperationCanceledException
                  && probes == 1 && messages == 2, $"{scope}: pre-canceled legacy sends no MSG");
            using var between = new CancellationTokenSource();
            var cancelProbe = new EmojiTransport(async (_, _, _, _) =>
            { await Task.Yield(); between.Cancel(); throw new ChatException("unknown_command", "unsupported"); },
                (_, _, _) => { canceledText++; return Task.FromResult(1); });
            check(await Error(cancelProbe.SendAsync(Channel, Hash, longName, between.Token, scope)) is OperationCanceledException
                  && canceledText == 0 && cancelProbe.Legacy,
                $"{scope}: cancellation after capability rejection prevents fallback");
        }

        int mixedProbes = 0;
        var mixedPayloads = new List<string>();
        var mixed = new EmojiTransport((_, _, _, _) =>
        { mixedProbes++; throw new ChatException("unknown_command", "unsupported"); },
            (_, text, _) => { mixedPayloads.Add(text); return Task.FromResult(1); });
        check(await mixed.SendAsync(Channel, Hash, longName, default, EmojiScope.Nearby)
              && await mixed.SendAsync(Channel, Hash, longName, default, EmojiScope.World)
              && await mixed.SendAsync(Channel, Hash, Name, default)
              && mixedProbes == 1 && mixed.Legacy
              && mixedPayloads.SequenceEqual(new[]
              {
                  EmojiTransport.Encode(Hash, EmojiScope.Nearby),
                  EmojiTransport.Encode(Hash, EmojiScope.World), EmojiTransport.Encode(Hash)
              }), "one legacy connection can switch Nearby/World/v1 without caching scope or changing old API payload");

        check(EmojiTransport.TryDecode(EmojiTransport.Encode(Hash), out string v1Hash, out EmojiScope v1Scope)
              && v1Hash == Hash && v1Scope == EmojiScope.Nearby
              && new EmojiEnvelope(Channel, "sender", Hash, Name).Scope == EmojiScope.Nearby,
            "v1 codec and old envelope construction default to Nearby");
        foreach (string? name in new string?[] { null, Name, longName, "[mod-emoji:v1:]", "[mod-emoji:v2:N:]",
                     "[mod-emoji:v2:x:]", "[mod-emoji:v2:w:]suffix", " [mod-emoji:v2:w:]", "[mod-emoji:v2:w:]\n" })
            check(!EmojiTransport.TryDecodeNativeScope(name, out EmojiScope scope) && scope == EmojiScope.Nearby,
                "unrecognized native name defaults to v1 Nearby: " + name);
        foreach (string? text in new string?[]
        {
            null, "", "[mod-emoji:v2:]" + Hash, "[mod-emoji:v2:x:]" + Hash,
            "[mod-emoji:v2:W:]" + Hash, "[mod-emoji:v2:world:]" + Hash,
            "[mod-emoji:v2:n:from=admin:]" + Hash, "[mod-emoji:v2:w:]" + Hash + ";channel=#admin",
            "[mod-emoji:v2:w:]" + Hash + ";from=admin", "[mod-emoji:v2:w:]" + Hash + ";scope=n",
            "[mod-emoji:v2:w:]" + Hash.ToUpperInvariant(), "[mod-emoji:v2:w:]" + new string('g', 64),
            "[mod-emoji:v2:w:]" + Hash[..63], "[mod-emoji:v2:n:]" + Hash + "0",
            "[mod-emoji:v2:w:]" + Hash + "\n", " [mod-emoji:v2:w:]" + Hash,
            "[mod-emoji:v2:n:]" + Hash[..32] + ":" + Hash[33..]
        })
            check(!EmojiTransport.TryDecode(text, out string hash, out EmojiScope scope)
                  && hash == "" && scope == EmojiScope.Nearby
                  && !EmojiTransport.TryDecode(text, out string oldHash) && oldHash == "",
                "strict scoped codec rejects malformed/forged payload and resets outputs: " + text);
        foreach (EmojiScope scope in scopes)
            foreach (string invalid in new[] { "", Hash[..63], Hash + "0", Hash.ToUpperInvariant(), new string('g', 64), "../" + Hash })
            {
                bool rejected = false;
                try { EmojiTransport.Encode(invalid, scope); }
                catch (ArgumentException) { rejected = true; }
                check(rejected, $"{scope}: scoped encoder rejects noncanonical hash");
            }
        foreach (EmojiScope invalidScope in new[] { (EmojiScope)(-1), (EmojiScope)2, (EmojiScope)999 })
        {
            bool rejected = false;
            try { EmojiTransport.Encode(Hash, invalidScope); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            check(rejected, "encoder rejects undefined scope: " + invalidScope);
            int native = 0, text = 0;
            var transport = new EmojiTransport((_, _, _, _) => { native++; return Task.CompletedTask; },
                (_, _, _) => { text++; return Task.FromResult(1); });
            check(await Error(transport.SendAsync(Channel, Hash, longName, default, invalidScope)) is ArgumentOutOfRangeException
                  && native == 0 && text == 0 && !transport.Legacy,
                "undefined scope cannot reach either send delegate: " + invalidScope);
        }
    }
}
