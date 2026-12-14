using System.Diagnostics;
using System.Text.Json.Nodes;
using Z001Diag.Protocols;

namespace Z001Diag.Core;

public sealed record Parameter(string Id, ushort Target, ushort Did, string Unit, bool DriveSafe, JsonObject Row)
{
    public string Section { get; init; } = "other";
    public string? Translation { get; init; }
    public string Name(bool russian) => (russian ? Translation : null) ?? (string?)Row[russian?"name_ru":"name_en"] ?? (string?)Row["name_en"] ?? Id;
    public bool Extended => (string?)Row["session"] == "extended";
    public static Parameter[] List(Catalog catalog,bool demo) => catalog.Rows("signals").Select(row =>
    {
        ushort target = Connection.Hex((string)row["modules"]![0]!);
        ushort did = Connection.Hex((string)row["did"]!);
        return new Parameter((string)row["id"]!, target,did, ((string?)row["unit"]??"").Trim(),
            demo && catalog.DriveSafe.Contains((target,did)), row)
        {
            Section=catalog.Get("live","demo")["sections"]!.AsObject()
                .FirstOrDefault(section=>section.Value!.AsArray().Any(id=>id!.ToString()==row["id"]!.ToString())).Key??"other",
            Translation=(string?)catalog.Get("live","demo")["labels"]?[row["id"]!.ToString()]
        };
    }).Where(p=>!catalog.Hazards.Any(h=>h.Target==p.Target && h.Did==p.Did)).ToArray();
}

