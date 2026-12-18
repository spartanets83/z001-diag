namespace Z001Diag.Adb;

public static class Privacy
{
    public static string Mask(string input)=>PersonalText.Mask(input);
}

public record AdbAudit(string Template,int Exit,int Size,string Hash);
public record Field(string Key,string Source,DateTime At,string? Value,string? Reason);
public record MultimediaReport(DateTime At,List<Field> Fields,List<Field> Events,bool Partial);

public sealed partial class AdbClient
{
    public event Action<AdbAudit>? Audited;
    public async Task<Output> ReadAsync(Request request,CancellationToken token=default)
    {
        var raw=await Read(request,token);
        return request.Kind==Query.Serial?raw with {Text="***",Error=""}:raw;
    }
}
