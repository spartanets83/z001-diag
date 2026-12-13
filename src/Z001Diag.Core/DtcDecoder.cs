using System.Text.Json.Nodes;
using Z001Diag.Protocols;

namespace Z001Diag.Core;

public sealed class DtcDecoder(Catalog data, bool demo)
{
    public string[] Categories(byte status, byte mask, bool permanent)
    {
        bool? Bit(string name)
        {
            int bit=1<<(name[^1]-'0');
            return (mask&bit)==0 ? null : (status&bit)!=0;
        }
        bool Match(string rule) => rule.Split(' ') switch
        {
            [var b] => Bit(b)==true,
            [var a,"and","not",var b] => Bit(a)==true && Bit(b)==false,
            [var a,"or",var b] => Bit(a)==true || Bit(b)==true,
            _ => false
        };
        return data.Rows("status-bits").Where(x=>x["rule"]!=null &&
            ((string?)x["id"]=="permanent" ? permanent : Match((string)x["rule"]!)))
            .Select(x=>(string)x["id"]!).ToArray();
    }

    public List<DtcPart> Details(string address, ReadRequest request, byte[] raw)
    {
        JsonObject? Format(string id)
        {
            var row=data.Find("formats",address+"-"+id)??data.Find("formats",id);
            return !demo && (bool?)row?["demo"]==true ? null : row;
        }
        RecordSize? Size(string id)
        {
            if (Format(id) is {} format) return new((int)format["length"]!);
            if (id.Length==4 && data.Find("p4-lengths",address[2..]+"-"+id) is {} hint)
                return new((int)hint["length"]!,true);
            return null;
        }
        var result=DtcResponse.Details(raw,request,Size);
        for (int i=0;i<result.Count;i++)
        {
            var part=result[i];
            if (part.Problem!=null || part.Provisional || Format(part.Did??part.Record.ToString("X2")) is not {} format) continue;
            var signal=(string?)format["signal"];
            var row=signal==null ? format : data.Find("signals",signal);
            var reading=Decoder.Decode(row,Convert.FromHexString(part.Raw));
            result[i]=part with { Name=signal??(string?)format["field"], Value=reading.Value?.ToString(),
                Unit=((string?)row?["unit"])?.Trim(), Problem=reading.Status==ReadingStatus.Value?null:reading.Status.ToString() };
        }
        return result;
    }
}
