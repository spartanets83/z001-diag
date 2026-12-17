namespace Z001Diag.Core;

public record Wear(DateTime At,string? Odometer,decimal? Health,decimal? Estimate,decimal? CapacityAh,decimal? EnergyKwh,decimal? Cycles);
public record EnergyRecord(BatterySnapshot Snapshot,Assessment Assessment,string? Chemistry,string? Odometer,
    Nominal? Reference,Guid Recording,ChargeResult? Charge,Dictionary<string,string> Thresholds,bool Partial)
{
    public Wear ToWear()
    {
        decimal? rated=Reference is {Unit:"Ah",Value:>0}?Reference.Value:Charge?.CounterAh??Charge?.IntegratedAh;
        return new(Snapshot.At,Odometer,Snapshot.Number("soh_bms")??Snapshot.Number("soh_obd"),Charge?.Health,
            Charge?.CounterAh??Charge?.IntegratedAh,Charge?.EnergyKwh,rated>0?Snapshot.Number("discharge_counter")/1000/rated:null);
    }
}
public record BatterySection(EnergyRecord Record,IReadOnlyList<Wear> History);
