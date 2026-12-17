using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.App;

public sealed partial class Workspace
{
    internal List<Wear> Trend=[];
    internal BatterySection? BatteryReport=>Record==null?null:new(Record,Trend);
    internal string? EffectiveChemistry=>Chemistry??Passport?.Chemistry??(Demo?"NCM":null);
    internal EnergyRecord? Record;
    internal void SaveEnergy(bool partial=false)
    {
        if(Session is not {} db || Battery is not {} shot)return;
        var assessment=Core.Assessment.Evaluate(Data,shot,EffectiveChemistry,Charge?.Health);
        var thresholds=Data.Rows("thresholds").ToDictionary(row=>row["id"]!.ToString(),row=>row["definition"]!.ToJsonString());
        Record=new(shot,assessment,EffectiveChemistry,Passport?.Odometer,Reference(),ChargeId,Charge,thresholds,partial);
        db.SaveEnergy(Record);
        if(!partial) ReloadHistory(db.Header());
    }

    internal void ReloadHistory(Summary current)
    {
        Trend=[];
        if(Record==null || current.Vin.Length!=17 || Record.Snapshot.Cells==null)return;
        foreach(var summary in Library.List(e=>Log.Write(Event.FileError,e)).OrderBy(s=>s.Started))
        {
            if(summary.Profile!=current.Profile || !FaultCheck.SameVehicle(current.Vin,summary.Vin) || current.Demo!=summary.Demo)continue;
            try
            {
                using var db=Library.Open(summary.Id);
                var prior=db.LatestEnergy<EnergyRecord>();
                if(prior is not {Partial:false} || prior.Snapshot==null || prior.Snapshot.Fields==null ||
                    prior.Snapshot.Cells?.Length!=Record.Snapshot.Cells?.Length || prior.Chemistry!=Record.Chemistry ||
                    prior.Reference?.Unit!=Record.Reference?.Unit || prior.Reference?.Value!=Record.Reference?.Value ||
                    prior.Reference?.Basis!=Record.Reference?.Basis) continue;
                Trend.Add(prior.ToWear());
            }
            catch(Exception ex){Log.Write(Event.FileError,ex);}
        }
    }
    internal void RestoreEnergy(Session db,Summary header)
    {
        var record=db.LatestEnergy<EnergyRecord>();
        if(record!=null && (record.Snapshot?.Fields==null || record.Assessment?.Ratings==null ||
            record.Assessment.Ratings.Count(r=>r.Key=="supply")!=1 || record.Snapshot.Fields.Any(p=>p.Value==null || p.Value.Id!=p.Key)))
            throw new InvalidDataException();
        if(record!=null && (record.Assessment.Outliers==null || record.Assessment.Hot==null ||
            record.Snapshot.Fields.Values.Any(v=>v.Status==null || v.Raw==null || v.Unit==null || v.Array is {Length:0 or >1024}) ||
            record.Charge is {Pauses:null})) throw new InvalidDataException();
        if(record is {Reference.Unit:"kWh",Charge.Estimate:null})
            record=record with {Assessment=Core.Assessment.Evaluate(Data,record.Snapshot,record.Chemistry,null)};
        Record=record;
        Battery=record?.Snapshot;
        Chemistry=record?.Chemistry;
        Plate=record?.Reference;
        Assessment=record?.Assessment;
        Charge=record?.Charge;
        ChargeId=record?.Recording??Guid.Empty;
        Points=ChargeId==Guid.Empty?[]:db.ChargePoints<ChargePoint>(ChargeId);
        ReloadHistory(header);
    }

    internal async Task CaptureBattery(CancellationToken token)
    {
        var link=Link!;
        await link.Refresh(token);
        if(link.Stop){Warning=link.Moving?"driveWarning":"Stopped";return;}
        BatterySnapshot? latest=null;
        try
        {
            Battery=await new BatteryReader(Data,link).Capture(token,Demo,part=>latest=part);
            Assessment=Core.Assessment.Evaluate(Data,Battery,EffectiveChemistry,Charge?.Health);
            SaveEnergy(link.Stop);
        }
        catch
        {
            if(latest!=null)
            {
                Battery=latest;
                Assessment=Core.Assessment.Evaluate(Data,latest,EffectiveChemistry,Charge?.Health);
                SaveEnergy(true);
            }
            throw;
        }
    }
}
