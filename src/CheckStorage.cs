using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag;

// Compiled into the two composition roots. Neither Core nor Storage depends on the other.
internal static class CheckStorage
{
    internal static void Attach(Session db,FaultReader reader,int id,Func<FaultCheck> current)
    {
        reader.Response=r=>db.SaveResponse(id,r.Address,r.Request,r.At,r.Raw,r.Nrc,r.Nack,r.Issue);
        reader.Saved=m=>
        {
            var check=current();
            db.SaveCheck(id,check,check.State,m.Address,m,
                check.Codes.Where(c=>c.Address==m.Address).Select(c=>(c.Code,(object)c)));
        };
    }

    internal static List<FaultCheck> Load(Session db)
    {
        var list=db.Checks<FaultCheck>();
        foreach (var check in list)
        {
            if (check.Modules==null || check.Codes==null || check.Details==null ||
                check.Codes.Any(c=>c.Code==null || c.Categories==null || c.Address==null || c.Module==null))
                throw new InvalidDataException();
            if (check.State=="active") check.State="interrupted";
            check.DropMirroredPermanent();
            check.Details.Clear();
            check.Details.AddRange(db.Details<FaultDetails>(check.Id));
        }
        return list;
    }

    internal static List<FaultCheck> History(Library library,string vin,string profile,bool demo,Action<Exception> invalid)
    {
        var checks=new List<FaultCheck>();
        foreach (var entry in library.List(invalid).Where(s=>s.Profile==profile && s.Demo==demo && FaultCheck.SameVehicle(s.Vin,vin)))
        {
            try
            {
                using var db=library.Open(entry.Id);
                checks.AddRange(Load(db).Where(c=>c.Vin==vin && c.Profile==profile));
            }
            catch(Exception e) { invalid(e); }
        }
        return checks.OrderByDescending(c=>c.At).ToList();
    }
}
