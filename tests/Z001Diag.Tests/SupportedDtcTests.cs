using Z001Diag.Protocols;
namespace Z001Diag.Tests;

public sealed class SupportedDtcTests
{
    [Fact]
    public void AllSupportedDtcShapesRoundTripThroughReplay()
    {
        List<ReadRequest> requests=[ReadRequest.DtcCount(1),ReadRequest.DtcList(2),ReadRequest.DtcUserMemory(1,2)];
        foreach(var report in Enum.GetValues<ReadRequest.DtcReport>())requests.Add(ReadRequest.DtcInformation(report));
        foreach(bool extended in new[]{true,false})
        foreach(byte? memory in new byte?[]{null,1})requests.Add(ReadRequest.DtcRecord(0x012345,3,extended,memory));
        var guard=new ReadOnlyGuard([], _=>{});
        foreach(var request in requests)
        {
            Assert.Equal(request.Uds.ToArray(),ReadRequest.FromTrace(request.Uds).Uds.ToArray());
            guard.Validate(request.ToFrame(0xe80,0x1001).Encode(),false,0xe80,new(true));
        }
    }
}
