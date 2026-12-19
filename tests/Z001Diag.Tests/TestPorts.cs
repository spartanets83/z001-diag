using System.Net;
using System.Net.Sockets;
using Z001Diag.Simulator;

namespace Z001Diag.Tests;

[CollectionDefinition("ExclusivePorts",DisableParallelization=true)]
public sealed class ExclusivePorts { }

[Collection("ExclusivePorts")]
public class TestPorts
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Occupied(bool tcp)
    {
        using var busy=LoopbackListeners.Bind(new(IPAddress.Loopback,39165));
        if(tcp)busy.Udp.Dispose();else busy.Tcp.Dispose();
        using var next=LoopbackListeners.Bind(busyEndpoint());
        Assert.NotEqual(busyEndpoint().Port,next.Endpoint.Port);
        Assert.Equal(next.Endpoint,next.Udp.LocalEndPoint);
        using var probe=new Socket(AddressFamily.InterNetwork,tcp?SocketType.Dgram:SocketType.Stream,tcp?ProtocolType.Udp:ProtocolType.Tcp);
        probe.Bind(busyEndpoint());
        IPEndPoint busyEndpoint()=>(IPEndPoint)(tcp?busy.Tcp:busy.Udp).LocalEndPoint!;
    }

    [Fact]
    public void Exhausted()
    {
        HashSet<int> tried=[];
        Assert.Throws<SocketException>(()=>LoopbackListeners.Select(39165,p=>{
            Assert.InRange(p,39100,39199);
            Assert.True(tried.Add(p));
            throw new SocketException((int)SocketError.AddressAlreadyInUse);
        }));
        Assert.Equal(100,tried.Count);
    }
}
