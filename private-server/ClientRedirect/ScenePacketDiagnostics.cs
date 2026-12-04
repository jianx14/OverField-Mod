using System.Buffers.Binary;

namespace OverField.PrivateServer;

// Passive downstream observer. Never changes framing, backpressure or the bytes sent to the game.
// Only scene/channel numbers and counts are emitted; player records are skipped without decoding.
internal sealed class ScenePacketDiagnostics
{
    private readonly Action<string>? log;
    private readonly byte[] prefix = new byte[2];
    private byte[] header = Array.Empty<byte>(), body = Array.Empty<byte>();
    private int phase, offset, remaining, message, reports;
    private bool disabled;
    internal ScenePacketDiagnostics(Action<string>? log) { this.log = log; }
    internal void Feed(ReadOnlySpan<byte> input)
    {
        if (disabled || log == null) return;
        try
        {
            while (!input.IsEmpty)
            {
                if (phase == 0)
                {
                    int n = Math.Min(2 - offset, input.Length);
                    input[..n].CopyTo(prefix.AsSpan(offset)); input = input[n..]; offset += n;
                    if (offset != 2) continue;
                    int size = BinaryPrimitives.ReadUInt16BigEndian(prefix);
                    if (size < 1 || size > 4096) throw new FormatException();
                    header = new byte[size]; offset = 0; phase = 1;
                }
                else if (phase == 1)
                {
                    int n = Math.Min(header.Length - offset, input.Length);
                    input[..n].CopyTo(header.AsSpan(offset)); input = input[n..]; offset += n;
                    if (offset != header.Length) continue;
                    ulong id = Number(header, 2), size = Number(header, 4), flag = Number(header, 3);
                    if (size > 32 * 1024 * 1024) throw new FormatException();
                    message = id <= int.MaxValue ? (int)id : 0; remaining = (int)size;
                    bool selected = message is 1016 or 1202 or 1208;
                    body = selected && flag == 0 && size <= 4 * 1024 * 1024 ? new byte[remaining] : Array.Empty<byte>();
                    if (selected && (flag != 0 || size > 4 * 1024 * 1024)) Report($"msg={message} payload=not-inspected");
                    offset = 0; phase = 2;
                    if (remaining == 0) Complete();
                }
                else
                {
                    int n = Math.Min(remaining, input.Length);
                    if (body.Length != 0) input[..n].CopyTo(body.AsSpan(offset));
                    input = input[n..]; offset += n; remaining -= n;
                    if (remaining == 0) Complete();
                }
            }
        }
        catch { disabled = true; header = body = Array.Empty<byte>(); }
    }
    private void Complete()
    {
        if (body.Length != 0)
        {
            if (message == 1016)
            {
                var data = Bytes(body, 2);
                Report($"SceneData scene={Number(data, 1)} channel={Number(data, 23)} players={Count(data, 22)}");
            }
            else if (message == 1202)
                Report($"ChangeChannel status={Number(body, 1)} scene={Number(body, 2)} channel={Number(body, 3)}");
            else if (message == 1208)
                Report($"SceneSync entries={Count(body, 2)}");
        }
        body = header = Array.Empty<byte>(); phase = offset = remaining = 0;
    }
    private void Report(string text)
    {
        if (reports++ < 120) log!("[SceneWire] " + text);
    }
    private static ulong Var(ref ReadOnlySpan<byte> data)
    {
        ulong value = 0;
        for (int shift = 0; shift < 70; shift += 7)
        {
            if (data.IsEmpty) throw new FormatException();
            byte b = data[0]; data = data[1..];
            if (shift == 63 && b > 1) throw new FormatException();
            value |= (ulong)(b & 127) << shift;
            if (b < 128) return value;
        }
        throw new FormatException();
    }
    private static int Field(ref ReadOnlySpan<byte> data, out int wire, out ulong number, out ReadOnlySpan<byte> bytes)
    {
        ulong key = Var(ref data); wire = (int)(key & 7); int field = checked((int)(key >> 3));
        if (field == 0) throw new FormatException();
        number = 0; bytes = default;
        if (wire == 0) number = Var(ref data);
        else
        {
            int size = wire switch { 1 => 8, 2 => checked((int)Var(ref data)), 5 => 4, _ => throw new FormatException() };
            bytes = data[..size]; data = data[size..];
        }
        return field;
    }
    private static ulong Number(ReadOnlySpan<byte> data, int wanted)
    {
        ulong result = 0;
        while (!data.IsEmpty) if (Field(ref data, out int wire, out ulong n, out _) == wanted && wire == 0) result = n;
        return result;
    }
    private static ReadOnlySpan<byte> Bytes(ReadOnlySpan<byte> data, int wanted)
    {
        while (!data.IsEmpty)
        {
            ulong key = Var(ref data);
            int wire = (int)(key & 7);
            if ((key >> 3) == 0) throw new FormatException();
            if (wire == 0) { Var(ref data); continue; }
            int size = wire switch { 1 => 8, 2 => checked((int)Var(ref data)), 5 => 4, _ => throw new FormatException() };
            if (wire == 2 && (key >> 3) == (ulong)wanted) return data[..size];
            data = data[size..];
        }
        return default;
    }
    private static int Count(ReadOnlySpan<byte> data, int wanted)
    {
        int count = 0;
        while (!data.IsEmpty) if (Field(ref data, out int wire, out _, out _) == wanted && wire == 2) count++;
        return count;
    }
}
