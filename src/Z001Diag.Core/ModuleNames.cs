namespace Z001Diag.Core;

// З7-5: modules are shown with their catalogue name; a responder that is not in the catalogue is named as unknown.
public static class ModuleNames
{
    public static string Title(Catalog data, string name, string address, bool russian)
    {
        var row = name == address ? null : data.Find("modules", name);
        if (row == null) return name != address ? name : russian ? "Неизвестный блок" : "Unknown module";
        string? full = (string?)row[russian ? "name_ru" : "name_en"];
        return string.IsNullOrWhiteSpace(full) ? name : name + " · " + full;
    }
}
