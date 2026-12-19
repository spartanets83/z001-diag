using System.Text;
using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.Reports;

public enum Disclosure { Masked, Full, Anonymous }
public enum MediaLogs { Exclude, Confirmed, Cancel }

internal sealed class Identifiers
{
    private readonly Dictionary<string,string> text=new(StringComparer.Ordinal);
    private readonly Dictionary<string,(byte[] Match,byte[] Replacement)> patterns=new(StringComparer.Ordinal);
    private readonly HashSet<string> known;
    private readonly string vinDid;
    private readonly HashSet<string> personal;
    private readonly Disclosure mode;
    public Identifiers(Catalog data,Disclosure mode)
    {
        this.mode=mode;
        vinDid=data.Get("identity","sea")["vin"]!.ToString();
        known=data.Rows("dids").Select(d=>d["did"]!.ToString()).ToHashSet();
        personal=data.Rows("dids").Where(d=>(bool?)d["personal"]==true)
            .Select(d=>d["did"]!.ToString()).ToHashSet();
    }

    public bool Personal(string did)=>personal.Contains(did);
    public string Vin(string vin)=>mode switch
    {
        Disclosure.Full=>vin,
        Disclosure.Masked when vin.Length==17=>vin[..11]+"******",
        _=>""
    };

    private void Pattern(byte[] bytes,int keep=0)
    {
        if(bytes.Length==0)return;
        var replacement=bytes.ToArray();
        replacement.AsSpan(keep).Fill(0x2a);
        string hex=Convert.ToHexString(bytes);
        patterns[hex]=(bytes,replacement);
        text[hex]=Convert.ToHexString(replacement);
        text[hex.ToLowerInvariant()]=text[hex];
        text[Convert.ToBase64String(bytes)]="***";
    }

    public void Learn(string value,bool vin)
    {
        if(value.Length==0 || mode==Disclosure.Full)return;
        int keep=vin && value.Length==17 && mode==Disclosure.Masked?11:0;
        var ascii=Encoding.ASCII.GetBytes(value);
        Pattern(ascii,keep);
        Pattern(Encoding.Unicode.GetBytes(value),keep*2);
        Pattern(Encoding.BigEndianUnicode.GetBytes(value),keep*2);
        var hex=Convert.ToHexString(ascii);
        Pattern(Encoding.ASCII.GetBytes(hex),keep*2);
        Pattern(Encoding.ASCII.GetBytes(hex.ToLowerInvariant()),keep*2);
        if(value.All(char.IsAsciiDigit))
        {
            Pattern(Convert.FromHexString(value.Length%2==0?value:value+"F"));
            if(value.Length%2!=0)Pattern(Convert.FromHexString("0"+value));
        }
        text[value]=vin?Vin(value):"***";
    }

    public void Learn(string did,ReadOnlySpan<byte> raw)
    {
        if(!Personal(did) || raw.IsEmpty || mode==Disclosure.Full)return;
        if(raw.Length>4096)throw new InvalidDataException();
        var trimmed=raw.TrimEnd((byte)0).TrimEnd((byte)255);
        if(trimmed.Length>0 && trimmed.Length!=raw.Length && !trimmed.ContainsAnyExceptInRange((byte)32,(byte)126))
        {
            Learn(did,trimmed);
            return;
        }
        if(!raw.ContainsAnyExceptInRange((byte)32,(byte)126))
        {
            var ascii=Encoding.ASCII.GetString(raw);
            Learn(ascii,did==vinDid);
            if(ascii.Length%2==0 && ascii.All(Uri.IsHexDigit))
            {
                var decoded=Convert.FromHexString(ascii);
                if(decoded.All(b=>b is >=32 and <=126))Learn(Encoding.ASCII.GetString(decoded),did==vinDid);
            }
        }
        else
        {
            Pattern(raw.ToArray());
            string bcd=Convert.ToHexString(raw).TrimEnd('F');
            if(bcd.Length>0 && bcd.All(char.IsAsciiDigit))Learn(bcd,false);
        }
    }

    public void Scrub(Span<byte> bytes)
    {
        if(mode==Disclosure.Full)return;
        foreach(var (match,replacement) in patterns.Values)
        {
            var tail=bytes;
            while(tail.IndexOf(match) is int index && index>=0)
            {
                replacement.CopyTo(tail[index..]);
                tail=tail[(index+match.Length)..];
            }
        }
    }

    public string Clean(string value)
    {
        if(mode==Disclosure.Full || value.Length==0)return value;
        foreach(var (secret,replacement) in text)
            if(secret.Length<=value.Length)value=value.Replace(secret,replacement,StringComparison.Ordinal);
        return value;
    }

    public string Raw(string raw,string? did=null)
    {
        if(mode==Disclosure.Full || raw.Length==0)return raw;
        if(mode==Disclosure.Anonymous)return "";
        var bytes=Convert.FromHexString(raw);
        if(did!=null && Personal(did))
            bytes.AsSpan(did==vinDid && bytes.Length==17?11:0).Fill(0x2a);
        else Scrub(bytes);
        return Convert.ToHexString(bytes);
    }

    public Field Project(Field field)
    {
        if(mode==Disclosure.Full)return field;
        var value=field.Did==vinDid?Vin(field.Value):Personal(field.Did)?"***":Clean(field.Value);
        if(mode==Disclosure.Anonymous && (!known.Contains(field.Did) || Personal(field.Did) || field.Value==field.Raw))value="";
        if(!Personal(field.Did) && field.Value==field.Raw)value=Raw(field.Raw);
        var probe=field.Probe;
        if(probe!=null && probe.Response.StartsWith("62",StringComparison.Ordinal))
        {
            string prefix=probe.Response[..6];
            probe=probe with {Response=prefix+Raw(probe.Response[6..],prefix[2..])};
        }
        return field with {Raw=Raw(field.Raw,field.Did),Value=value,Probe=probe};
    }
}
