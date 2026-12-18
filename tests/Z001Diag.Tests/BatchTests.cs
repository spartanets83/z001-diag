using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;

namespace Z001Diag.Tests;

public class BatchTests
{
    private sealed class Fixture(Vehicle car,int mode):IDiagChannel
    {
        public int Groups,Singles;
        public async Task<IReadOnlyList<DiagReply>> ReadAsync(ushort target,ReadRequest request,CancellationToken token)
        {
            byte[] uds=request.Uds.ToArray();
            if(uds[0]!=0x22)return await car.ReadAsync(target,request,token);
            if(uds.Length==3)
            {
                if(uds[1]==0xf1 && uds[2] is 0x80 or 0x81 or 0x84 or 0x87)
                {
                    Singles++;
                    return [new(target,[0x62,uds[1],uds[2],0xf1,0x81])];
                }
                return await car.ReadAsync(target,request,token);
            }
            Groups++;
            Assert.InRange(uds.Length,9,17);
            List<byte> bytes=[0x62];
            for(int i=1;i<uds.Length;i+=2)
            {
                if(uds[i]==0xdd && uds[i+1]==1){bytes.AddRange([0xdd,1,0,0,1]);continue;}
                Assert.Equal(0xf1,uds[i]);
                Assert.Contains(uds[i+1],new byte[]{0x80,0x81,0x84,0x87,0x86,0x90});
                bytes.AddRange(uds[i..(i+2)]);
                if(uds[i+1]==0x86)bytes.Add(1);
                else if(uds[i+1]==0x90)bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(car.Vin));
                else bytes.AddRange([0xf1,0x81]);
            }
            if(mode==1)return [new(target,[0x7f,0x22,0x31])];
            if(mode==2)bytes.RemoveAt(bytes.Count-1);
            if(mode==3)bytes[2]=0;
            return [new(target,bytes.ToArray())];
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task FixedLengthsOnly(int mode)
    {
        var data=new Catalog();
        foreach(string id in new[]{"F180","F181","F184","F187"})data.Get("dids",id)["len"]=2;
        var car=new Vehicle(data,"zeekr001-2024");
        var fixture=new Fixture(car,mode);
        var scan=new Inspection(data,fixture,car.Vin,car.Gateway){IncludeFaults=false};
        var passport=await scan.Run(true,TestContext.Current.CancellationToken);
        Assert.Equal(passport.Blocks,fixture.Groups);
        Assert.Equal(mode==0?0:4*passport.Blocks,fixture.Singles);
        Assert.Equal(4*passport.Blocks,scan.Fields.Count(f=>f.Raw=="F181"));
    }
}
