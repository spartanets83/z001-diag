using System.Text;
using System.Text.Json.Nodes;

namespace Z001Diag.Core;

public enum ReadingStatus { Value, Unavailable, Raw, LengthMismatch, OutsideRange, Refused, NoResponse }
public sealed record Reading(ReadingStatus Status, string Raw, object? Value);

public static class Decoder
{
    public static Reading Decode(JsonObject? signal, byte[]? response, byte? nrc = null)
    {
        string raw = Convert.ToHexString(response ?? []);
        Reading Result(ReadingStatus status, object? value = null) => new(status, raw, value);
        if (nrc.HasValue) return Result(ReadingStatus.Refused, DescribeNrc(nrc.Value));
        if (response is null) return Result(ReadingStatus.NoResponse);
        if (signal is null) return Result(ReadingStatus.Raw);
        if(signal["variants"] is JsonArray variants && response.Length!=(int?)signal["len"])
        {
            var format=variants.SingleOrDefault(v=>(int?)v!["len"]==response.Length);
            return format==null?Result(ReadingStatus.LengthMismatch):Decode(format.AsObject(),response);
        }
        if (signal["response_len"] is JsonNode exact && response.Length != (int)exact) return Result(ReadingStatus.LengthMismatch);
        int start = (int?)signal["offset"] ?? 0;
        if (start < 0 || start > response.Length) return Result(ReadingStatus.LengthMismatch);
        if (signal["repeat"] is JsonObject element)
        {
            int width = (int)element["len"]!;
            if (width <= 0 || (response.Length - start) % width != 0) return Result(ReadingStatus.LengthMismatch);
            int count = (response.Length - start) / width;
            if ((bool?)element["count_by_length"] != true && count != (int?)element["count"]) return Result(ReadingStatus.LengthMismatch);
            var values = new List<object?>();
            for (int i = 0; i < count; i++)
            {
                byte[] slice = response.AsSpan(start + i * width, width).ToArray();
                if (string.Equals((string?)element["padding"], Convert.ToHexString(slice), StringComparison.OrdinalIgnoreCase))
                    values.Add(null);
                else
                {
                    var item = Decode(element, slice);
                    if (item.Status != ReadingStatus.Value && item.Status != ReadingStatus.Unavailable) return Result(item.Status);
                    values.Add(item.Value);
                }
            }
            if (element.ContainsKey("padding")) while (values.Count > 0 && values[^1] is null) values.RemoveAt(values.Count - 1);
            return Result(ReadingStatus.Value, values);
        }
        int length = (int?)signal["len"] ?? response.Length - start;
        if (length <= 0 || length > response.Length - start) return Result(ReadingStatus.LengthMismatch);
        var bytes = response.AsSpan(start, length);
        string hex = Convert.ToHexString(bytes);
        if (signal["unavailable"] is JsonArray markers && markers.Any(n => string.Equals((string?)n, hex, StringComparison.OrdinalIgnoreCase)))
            return Result(ReadingStatus.Unavailable);
        if (signal["values"] is JsonObject labels)
        {
            foreach (var (key, value) in labels)
                if (key.Equals(hex, StringComparison.OrdinalIgnoreCase)) return Result(ReadingStatus.Value, value!.ToString());
            return Result(ReadingStatus.Raw);
        }
        string? type = (string?)signal["type"];
        if (type is "ascii" or "ascii-hex" or "bcd")
        {
            if (type == "bcd") return hex.All(char.IsAsciiDigit) ? Result(ReadingStatus.Value, hex) : Result(ReadingStatus.Raw);
            if (bytes.ContainsAnyExceptInRange((byte)0, (byte)127)) return Result(ReadingStatus.Raw);
            string ascii = Encoding.ASCII.GetString(bytes);
            if (type == "ascii") return Result(ReadingStatus.Value, ascii);
            return ascii.Length % 2 == 0 && ascii.All(Uri.IsHexDigit)
                ? Result(ReadingStatus.Value, Encoding.ASCII.GetString(Convert.FromHexString(ascii))) : Result(ReadingStatus.Raw);
        }
        if (type is not ("u" or "s" or "bits")) return Result(ReadingStatus.Raw);
        if (length > 4) return Result(ReadingStatus.LengthMismatch);
        long number = 0;
        bool little = (string?)signal["endian"] == "LE";
        for (int i = 0; i < length; i++) number = (number << 8) | bytes[little ? length - 1 - i : i];
        if (type == "s" && (number & (1L << (length * 8 - 1))) != 0) number -= 1L << (length * 8);
        if (type == "bits")
        {
            int bit = (int?)signal["bit"] ?? 0;
            int width = (int?)signal["width"] ?? 1;
            if (bit < 0 || width < 1 || bit > length * 8 - width) return Result(ReadingStatus.LengthMismatch);
            number = (number >> bit) & ((1L << width) - 1);
        }
        decimal scaled = number * ((decimal?)signal["scale"] ?? 1) + ((decimal?)signal["add"] ?? 0);
        if (scaled < (decimal?)signal["min"] || scaled > (decimal?)signal["max"]) return Result(ReadingStatus.OutsideRange, scaled);
        return Result(ReadingStatus.Value, scaled);
    }

    /// <summary>The signal as one module encodes it: <c>overrides</c> keyed by address (З7-7, TCAM odometer little-endian).</summary>
    public static JsonObject ForModule(JsonObject signal, string address)
    {
        string key = address.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? address[2..] : address;
        if (signal["overrides"]?[key.ToUpperInvariant()] is not JsonObject change) return signal;
        var copy = signal.DeepClone().AsObject();
        foreach (var (name, value) in change) copy[name] = value?.DeepClone();
        return copy;
    }

    public static string DescribeNrc(byte code) => $"0x{code:X2} " + (code switch
    {
        0x11 => "Service not supported",
        0x12 => "Subfunction not supported",
        0x13 => "Incorrect length or format",
        0x22 => "Conditions not correct",
        0x31 => "Request out of range",
        0x33 => "Access denied",
        0x78 => "Response pending",
        0x7e or 0x7f => "Unavailable in this session",
        _ => "Unrecognised NRC"
    });
}
