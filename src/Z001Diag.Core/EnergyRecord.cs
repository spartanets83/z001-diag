namespace Z001Diag.Core;

public record Wear(DateTime At,string? Odometer,decimal? Health,decimal? Estimate,decimal? CapacityAh,decimal? EnergyKwh,decimal? Cycles,
    decimal? SpreadMv=null,decimal? SupplyV=null);
public record EnergyRecord(BatterySnapshot Snapshot,Assessment Assessment,string? Chemistry,string? Odometer,
    Nominal? Reference,Guid Recording,ChargeResult? Charge,Dictionary<string,string> Thresholds,bool Partial,
    CapacityEstimate? Capacity=null)
{
    public Wear ToWear()
    {
        decimal? measured=Charge?.CounterAh??Charge?.IntegratedAh??Capacity?.Ah;
        decimal? rated=Reference is {Unit:"Ah",Value:>0}?Reference.Value:measured;
        return new(Snapshot.At,Odometer,Snapshot.Number("soh_bms")??Snapshot.Number("soh_obd")??BatteryHealth.Candidate(Snapshot)?.Min,
            Charge?.Health??Capacity?.Health,measured,Charge?.EnergyKwh,rated>0?Snapshot.Number("discharge_counter")/1000/rated:null,
            Snapshot.Range?.Spread*1000,Snapshot.Number("supply_v_dd02")??Snapshot.Number("low_volt_rail"));
    }
}
public record BatterySection(EnergyRecord Record,IReadOnlyList<Wear> History);
