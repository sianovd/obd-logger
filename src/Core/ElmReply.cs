namespace ObdLogger;

public enum ReplyStatus { Ok, NoData, Timeout, AdapterReset, Refused, ParseError }

/// <summary>How the car talks: the CAN bus of newer cars, or the single K-Line wire of older ones.</summary>
public enum Bus { Can, KLine }

/// <summary>One adapter answer: headers on, spaces off, engine control unit only (7E8 on CAN).</summary>
public sealed record ElmReply(ReplyStatus Status, byte[] Payload, string Raw, int RefusalCode = 0)
{
    const string EngineHeader = "7E8";

    public static ElmReply Parse(string? text, byte service, Bus bus = Bus.Can)
    {
        if (text is null) return new(ReplyStatus.Timeout, [], "");
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Replace(" ", "").ToUpperInvariant()).Where(l => l.Length > 0).ToList();
        var raw = string.Join('|', lines);
        ElmReply Fail(ReplyStatus s) => new(s, [], raw);

        if (lines.Any(l => l.Contains("LVRESET") || l.Contains("ELM327"))) return Fail(ReplyStatus.AdapterReset);
        if (lines.Any(l => l.Contains("NODATA") || l.Contains("UNABLETOCONNECT") || l.StartsWith("BUSINIT") && l.EndsWith("ERROR"))) return Fail(ReplyStatus.NoData);
        if (bus == Bus.KLine) return ParseKLine(lines, service, raw);

        byte[]? message = null;
        var expected = 0;
        var sequence = 0;
        var refusal = 0;
        foreach (var line in lines)
        {
            if (!line.StartsWith(EngineHeader)) 
            {
                if (line.StartsWith("SEARCHING")) continue;
                return Fail(ReplyStatus.ParseError);
            }
            byte[] frame;
            try { frame = Convert.FromHexString(line[3..]); }
            catch (FormatException) { return Fail(ReplyStatus.ParseError); }
            if (frame.Length < 2 || frame.Length > 8) return Fail(ReplyStatus.ParseError);

            switch (frame[0] >> 4)
            {
                case 0:
                    var length = frame[0] & 0x0F;
                    if (length == 0 || length > frame.Length - 1 || expected != 0) return Fail(ReplyStatus.ParseError);
                    var single = frame[1..(1 + length)];
                    if (single.Length == 3 && single[0] == 0x7F)
                    {
                        // 0x78 means "still working on it"; the real answer follows.
                        if (single[1] == service) refusal = single[2];
                        continue;
                    }
                    message = single;
                    break;
                case 1:
                    if (expected != 0 || frame.Length != 8) return Fail(ReplyStatus.ParseError);
                    expected = (frame[0] & 0x0F) << 8 | frame[1];
                    message = frame[2..];
                    sequence = 1;
                    break;
                case 2:
                    if (expected == 0 || (frame[0] & 0x0F) != sequence) return Fail(ReplyStatus.ParseError);
                    message = [.. message!, .. frame[1..]];
                    sequence = (sequence + 1) & 0x0F;
                    break;
                default:
                    return Fail(ReplyStatus.ParseError);
            }
        }
        if (message is null)
            return refusal is 0 or 0x78 ? Fail(ReplyStatus.ParseError) : new(ReplyStatus.Refused, [], raw, refusal);
        if (expected != 0)
        {
            if (message.Length < expected) return Fail(ReplyStatus.ParseError);
            message = message[..expected];
        }
        return message[0] == service + 0x40 ? new(ReplyStatus.Ok, message, raw) : Fail(ReplyStatus.ParseError);
    }

    /// <summary>
    /// Each line is a whole message: three bytes of address, the data and a sum. KWP2000 keeps the length in
    /// the first byte (84 F1 11), ISO 9141-2 always begins with 48 6B.
    /// </summary>
    static ElmReply ParseKLine(List<string> lines, byte service, string raw)
    {
        ElmReply Fail(ReplyStatus s) => new(s, [], raw);
        byte[]? message = null;
        byte unit = 0;
        var refusal = 0;
        foreach (var line in lines)
        {
            if (line.StartsWith("SEARCHING") || line.StartsWith("BUSINIT")) continue;
            byte[] frame;
            try { frame = Convert.FromHexString(line); }
            catch (FormatException) { return Fail(ReplyStatus.ParseError); }
            if (frame.Length < 5 || (byte)frame[..^1].Sum(b => b) != frame[^1]) return Fail(ReplyStatus.ParseError);
            var data = frame[3..^1];
            if (frame[0] == 0x48 && frame[1] == 0x6B) { if (data.Length > 7) return Fail(ReplyStatus.ParseError); }
            else if (frame[0] >> 6 is not (2 or 3) || (frame[0] & 0x3F) != data.Length) return Fail(ReplyStatus.ParseError);
            // Another unit, a gearbox for one, may answer too; the engine is the one that answers first.
            if (unit == 0) unit = frame[2]; else if (unit != frame[2]) continue;
            if (data.Length == 3 && data[0] == 0x7F)
            {
                if (data[1] == service) refusal = data[2];
                continue;
            }
            if (data[0] != service + 0x40) return Fail(ReplyStatus.ParseError);
            // Fault codes come three to a message and without their count, which CAN puts first.
            if (service is 0x03 or 0x07) message = [data[0], 0, .. message is null ? [] : message[2..], .. data[1..]];
            else if (message is null) message = data;
            else return Fail(ReplyStatus.ParseError);
        }
        if (message is null)
            return refusal is 0 or 0x78 ? Fail(ReplyStatus.ParseError) : new(ReplyStatus.Refused, [], raw, refusal);
        return new(ReplyStatus.Ok, message, raw);
    }
}
