namespace Z001Diag.Protocols;

public record DtcEntry(string Code,byte Value);
public record RecordSize(int Bytes,bool Hint = false);
public record DtcPart(byte Record,string? Did,string Raw,bool Provisional=false,string? Problem=null,
    string? Name=null,string? Value=null,string? Unit=null);

public static class DtcResponse
{
    public static DtcEntry[] Entries(byte[] response,byte sub)
    {
        int start = sub is 2 or 10 or 21 ? 3 : 2;
        if (sub is not (2 or 10 or 21 or 3 or 20) || response.Length < start ||
            response[0]!=0x59 || response[1]!=sub || (response.Length-start)%4!=0)
            throw new InvalidDataException("Malformed DTC list");
        var entries = new DtcEntry[(response.Length-start)/4];
        for (int i=0,pos=start; i<entries.Length; i++,pos+=4)
            entries[i]=new(Convert.ToHexString(response,pos,3),response[pos+3]);
        return entries;
    }

    public static List<DtcPart> Details(byte[] response, ReadRequest request, Func<string,RecordSize?> size)
    {
        var uds=request.Uds;
        if (uds is not [0x19,4 or 6,_,_,_,_] || response.Length<6 || response[0]!=0x59 ||
            !response.AsSpan(1,4).SequenceEqual(uds[1..5]))
            throw new InvalidDataException("Wrong DTC echo");
        bool snapshot = uds[1]==4;
        var parts=new List<DtcPart>();
        int pos=6;
        int hint=-1;
        HashSet<byte> records=[];
        byte record=0;
        List<DtcPart> Rest(int at,string problem)
        {
            if (hint>=0)
            {
                at=hint;
                int first=parts.FindIndex(x=>x.Provisional);
                if (first>=0)
                {
                    record=parts[first].Record;
                    parts.RemoveRange(first,parts.Count-first);
                }
                problem="hintMismatch";
            }
            parts.Add(new(record,null,Convert.ToHexString(response.AsSpan(at)),Problem:problem));
            return parts;
        }
        while (pos<response.Length)
        {
            int header=pos;
            record=response[pos++];
            if (!records.Add(record) || uds[5]!=255 && (record!=uds[5] || records.Count>1))
                return Rest(header,"wrongRecord");
            if (snapshot && (pos==response.Length || response[pos]==0)) return Rest(header,"badCount");
            int count=snapshot ? response[pos++] : 1;
            for (int i=0;i<count;i++)
            {
                int start=snapshot ? pos : header;
                if (snapshot && response.Length-pos<2) return Rest(start,"badCount");
                string id=snapshot ? Convert.ToHexString(response,pos,2) : record.ToString("X2");
                if (snapshot) pos+=2;
                var format=size(id);
                if (format==null || format.Bytes<=0) return Rest(start,snapshot?"unknownDid":"unknownRecord");
                if (hint<0 && format.Hint) hint=start;
                if (response.Length-pos<format.Bytes) return Rest(start,"shortRecord");
                parts.Add(new(record,snapshot?id:null,Convert.ToHexString(response,pos,format.Bytes),format.Hint));
                pos+=format.Bytes;
            }
        }
        return parts;
    }
}
