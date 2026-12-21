using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Z001Diag.Core;

public record Formula(int Offset,int Width,bool Little,decimal Factor,decimal Add)
{
    public decimal Calculate(ReadOnlySpan<byte> raw)
    {
        var b=raw.Slice(Offset,Width);
        uint value=Width switch
        {
            1=>b[0],
            2=>Little?BinaryPrimitives.ReadUInt16LittleEndian(b):BinaryPrimitives.ReadUInt16BigEndian(b),
            4=>Little?BinaryPrimitives.ReadUInt32LittleEndian(b):BinaryPrimitives.ReadUInt32BigEndian(b),
            _=>throw new ArgumentOutOfRangeException(nameof(Width))
        };
        return value*Factor+Add;
    }

    public static IEnumerable<Formula> Find(byte[] bytes,decimal expected,decimal offset=0)
    {
        foreach(int width in new[]{1,2,4})
        for(int i=0;i+width<=bytes.Length;i++)
        foreach(bool little in width==1?new[]{false}:new[]{false,true})
        foreach(decimal scale in new decimal[]{1,2,10,100,1000,0.5m,0.1m,0.01m,0.001m})
        foreach(decimal add in new[]{0m,-40m,offset,-273.15m}.Distinct())
        {
            var f=new Formula(i,width,little,scale,add);
            if(f.Calculate(bytes)==expected) yield return f;
        }
    }

    public static double? Correlation(IReadOnlyDictionary<long,double> a,IReadOnlyDictionary<long,double> b)
    {
        var keys=a.Keys.Intersect(b.Keys).ToArray();
        if (keys.Length<2) return null;
        double x=keys.Average(k=>a[k]),y=keys.Average(k=>b[k]);
        double norm=Math.Sqrt(keys.Sum(k=>Math.Pow(a[k]-x,2))*keys.Sum(k=>Math.Pow(b[k]-y,2)));
        return norm==0?null:keys.Sum(k=>(a[k]-x)*(b[k]-y))/norm;
    }

    public static IEnumerable<int> Changes(byte[] before,byte[] after,byte[]? third=null) =>
        Enumerable.Range(0,Math.Min(Math.Min(before.Length,after.Length),third?.Length??int.MaxValue))
            .Where(i=>before[i]!=after[i] && (third==null || before[i]==third[i]));
}

public record Finding(ushort Address,ushort Did,string Description,string Unit,Formula Formula,byte[] Example,string? Scaling=null)
{
    private static readonly Regex Identifiers=new(
        @"(?i)\b(?:VIN|IMEI|S/N|serial|серийн\w*|lat|lon|gps)\b|[a-z0-9]{10,}|\d{6,}|[-+]?\d{1,3}[.,]\d{3,}|[A-Z]{2,}[-_]\d{2,}",
        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

    public string Document()
    {
        if (Address is <0x1000 or >=0x1fff || Description.Length is 0 or >120 || Unit.Length>16 ||
            Example.Length is <1 or >64 || Scaling is not null && (Scaling.Length is 0 or >32 || Scaling.Length%2!=0 || !Scaling.All(Uri.IsHexDigit))) throw new InvalidDataException();
        var value=Formula.Calculate(Example);
        return JsonSerializer.Serialize(new[]{new{
            id=$"user-{Address:X4}-{Did:X4}",source="observation",status="experimental",
            modules=new[]{Address.ToString("X4")},did=Did.ToString("X4"),name_ru=Description,name_en=Description,
            unit=Unit,type="u",len=Formula.Width,offset=Formula.Offset,endian=Formula.Little?"LE":"BE",
            scale=Formula.Factor,add=Formula.Add,session="default",drive_safe=false,scaling=Scaling,
            examples=new[]{new{raw=Convert.ToHexString(Example),value}}
        }},new JsonSerializerOptions{WriteIndented=true});
    }

    public void Save(string root)
    {
        var folder=Directory.CreateDirectory(Path.Combine(root,"signals"));
        var file=Path.Combine(folder.FullName,$"user-{Address:X4}-{Did:X4}.yaml");
        File.WriteAllText(file+".tmp",Document());
        File.Move(file+".tmp",file,true);
    }

    public void Export(string file,IEnumerable<string> secrets)
    {
        var tokens=secrets.Where(s=>s.Length>3).ToArray();
        string Mask(string text)
        {
            foreach(var secret in tokens) text=text.Replace(secret,"…",StringComparison.OrdinalIgnoreCase);
            return Identifiers.Replace(text,"…");
        }
        // Only the numeric bytes used by the formula are shared. Strip unrelated payload.
        var raw=Example.AsSpan(Formula.Offset,Formula.Width).ToArray();
        var clean=this with {Description=Mask(Description),Unit=Mask(Unit),Example=raw,
            Formula=Formula with {Offset=0}};
        string json=clean.Document();
        if (tokens.Any(t=>json.Contains(t,StringComparison.OrdinalIgnoreCase)||
            json.Contains(Convert.ToHexString(Encoding.UTF8.GetBytes(t)),StringComparison.OrdinalIgnoreCase)) ||
            Identifiers.IsMatch(clean.Description+" "+clean.Unit)) throw new InvalidDataException();
        using var archive=ZipFile.Open(file,ZipArchiveMode.Create);
        using var writer=new StreamWriter(archive.CreateEntry($"signals/user-{Address:X4}-{Did:X4}.yaml").Open());
        writer.Write(json);
    }
}

/// <summary>rc.9: what the car shows on its screen (tyre pressure, 12 V, a percentage, a temperature) searched in every DID
/// a survey read, in the encodings cars commonly use. A DID that holds the value in several places (four tyres) ranks first.</summary>
public sealed record ValueMatch(ushort Address,ushort Did,int Offset,int Width,bool Little,decimal Factor,decimal Add,decimal Value,int Places);

public static class ValueSearch
{
    public static readonly string[] Kinds=["pressure","voltage","percent","temperature","number"];

    // (factor, add) pairs: value = raw * factor + add. Pressure is searched in bar.
    private static (decimal Factor,decimal Add)[] Encodings(string kind)=>kind switch
    {
        "pressure"=>[(0.1m,0),(0.01m,0),(0.001m,0),(0.025m,0),(0.04m,0),(0.02m,0),(0.01m,-1.013m),(0.025m,-1.013m),(0.0689476m,0),
            (0.00689476m,0),(0.0137895m,0),(1,0)],
        "voltage"=>[(0.001m,0),(0.01m,0),(0.1m,0),(0.08m,0),(0.25m,0),(0.05m,0),(0.02m,0),(0.0625m,0)],
        "percent"=>[(1,0),(0.1m,0),(0.01m,0),(0.5m,0),(0.4m,0),(100m/255,0),(100m/65535,0)],
        "temperature"=>[(1,-40),(0.5m,-40),(0.1m,-40),(1,0),(0.1m,0),(0.01m,-50),(0.1m,-50),(1,-50),(0.01m,0),(0.03125m,-273)],
        _=>[(1,0),(0.1m,0),(0.01m,0),(0.001m,0),(10,0),(0.5m,0)]
    };

    public static decimal Tolerance(string kind,decimal expected)=>kind switch
    {
        "pressure"=>0.05m, "voltage"=>0.06m, "percent"=>0.6m, "temperature"=>0.6m,
        _=>Math.Max(Math.Abs(expected)*0.005m,0.001m)
    };

    public static List<ValueMatch> Find(IEnumerable<Probe> results,string kind,decimal expected,int limit=40)
    {
        decimal tolerance=Tolerance(kind,expected);
        var encodings=Encodings(kind);
        List<ValueMatch> found=[];
        foreach (var probe in results.Where(p=>p.State=="responded" && p.Did!=null && p.Raw.Length>6)
                     .GroupBy(p=>(p.Address,p.Did)).Select(g=>g.Last()))
        {
            byte[] bytes;
            try { bytes=Convert.FromHexString(probe.Raw[6..]); } catch (FormatException) { continue; }
            if (bytes.Length>512) continue;
            List<ValueMatch> here=[];
            foreach (int width in new[]{1,2})
            for (int i=0;i+width<=bytes.Length;i++)
            foreach (bool little in width==1?new[]{false}:new[]{false,true})
            {
                uint raw=width==1?bytes[i]:little?BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i)):BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i));
                if (raw is 0 or 0xFF or 0xFFFF) continue;
                foreach (var (factor,add) in encodings)
                {
                    decimal value=raw*factor+add;
                    if (Math.Abs(value-expected)<=tolerance)
                    {
                        here.Add(new(probe.Address,probe.Did!.Value,i,width,little,factor,add,Math.Round(value,3),0));
                        break;
                    }
                }
            }
            // The same encoding at several places of one DID (four wheels, several sensors) is the stronger lead.
            foreach (var group in here.GroupBy(m=>(m.Width,m.Little,m.Factor,m.Add)))
            {
                var best=group.First();
                found.Add(best with { Places=group.Select(m=>m.Offset).Distinct().Count() });
            }
        }
        return found.OrderByDescending(m=>m.Places).ThenBy(m=>m.Width).ThenBy(m=>Math.Abs(m.Value-expected))
            .ThenBy(m=>m.Address).ThenBy(m=>m.Did).Take(limit).ToList();
    }
}
