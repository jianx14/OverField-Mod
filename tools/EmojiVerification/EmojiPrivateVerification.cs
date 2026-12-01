using Chat.Protocol;
using EmojiModule;
using Newtonsoft.Json.Linq;

internal static class EmojiPrivateVerification
{
    public static async Task Run(Action<bool, string> check)
    {
        string hash = new('a', 64);
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var transport = new EmojiPrivateTransport((command, json, token) =>
        {
            calls++;
            var body = JObject.Parse(json);
            check(command == "EMOJIPRIVATE" && body.Properties().Count() == 2 && (string?)body["to"] == "target" && (string?)body["hash"] == hash,
                "private: dedicated request contains only recipient/hash, never public channel or forged sender");
            return gate.Task;
        });
        var pending = transport.SendAsync("target", hash, default);
        check(calls == 1 && !pending.IsCompleted, "private: no local echo before server acceptance");
        gate.SetResult("{}"); await pending;
        check(pending.IsCompletedSuccessfully, "private: accepted request completes");
        foreach (string code in new[] { "unknown_command", "target_offline", "rate_limited" })
        {
            int attempts = 0;
            var failing = new EmojiPrivateTransport((_, _, _) => { attempts++; throw new ChatException(code, code); });
            Exception? failure = null;
            try { await failing.SendAsync("target", hash, default); } catch (Exception e) { failure = e; }
            check(attempts == 1 && failure != null && (code != "unknown_command" || failure is InvalidOperationException),
                "private: " + code + " fails once without public fallback or success echo");
        }
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        int before = calls;
        try { await transport.SendAsync("target", hash, canceled.Token); } catch (OperationCanceledException) { }
        check(calls == before, "private: pre-cancellation never enters transport");
        foreach (string nick in new[] { "", "a b", "target\n", new string('x', 33) })
        {
            bool rejected = false;
            try { await transport.SendAsync(nick, hash, default); } catch (ArgumentException) { rejected = true; }
            check(rejected && calls == before, "private: invalid target never sends");
        }
        string payload = new JObject { ["from"] = "sender", ["to"] = "target", ["hash"] = hash }.ToString();
        check(EmojiPrivateTransport.TryReceive("EMOJIPRIVATEMSG", payload, "TARGET", out var message)
              && message is { Scope: EmojiScope.Private, From: "sender", Channel: "", PeerId: 0 } && message.Hash == hash,
            "private: inbound uses authenticated envelope, private scope, no public channel or untrusted game ID");
        foreach (var (command, json, nick) in new[]
        {
            ("EMOJIMSG", payload, "target"), ("EMOJIPRIVATEMSG", payload, "bystander"),
            ("EMOJIPRIVATEMSG", "{}", "target"), ("EMOJIPRIVATEMSG", "{", "target"),
            ("EMOJIPRIVATEMSG", payload.Replace(hash, hash.ToUpperInvariant()), "target"),
            ("EMOJIPRIVATEMSG", "{\"from\":\"sender\",\"to\":\"target\",\"to\":\"bystander\",\"hash\":\"" + hash + "\"}", "target"),
            ("EMOJIPRIVATEMSG", payload.Replace("\"sender\"", "123"), "target"),
            ("EMOJIPRIVATEMSG", new string('x', 2049), "target")
        })
            check(!EmojiPrivateTransport.TryReceive(command, json, nick, out var rejected) && rejected == null,
                "private: rejects wrong recipient/command, malformed/duplicate fields, invalid hash or oversized body");
        bool privateViaPublicRejected = false;
        try { EmojiTransport.Encode(hash, EmojiScope.Private); } catch (ArgumentOutOfRangeException) { privateViaPublicRejected = true; }
        check(privateViaPublicRejected, "private: public codec cannot encode private messages");
    }
}
