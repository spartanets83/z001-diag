using System.Net;
using System.Net.Sockets;

namespace Z001Diag.Simulator;

public sealed class LoopbackListeners : IDisposable
{
    public Socket Tcp {get;}=new(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
    public Socket Udp {get;}=new(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
    public IPEndPoint Endpoint=>(IPEndPoint)Tcp.LocalEndPoint!;
    private LoopbackListeners() { }
    public void Dispose(){Tcp.Dispose();Udp.Dispose();}

    public static LoopbackListeners Bind(IPEndPoint preferred)
    {
        if(!IPAddress.IsLoopback(preferred.Address) || preferred.Port!=13400 &&
            (!preferred.Address.Equals(IPAddress.Loopback) || preferred.Port is <39100 or >39199))
            throw new ArgumentOutOfRangeException(nameof(preferred));
        return Select(preferred.Port,port=>{
            var pair=new LoopbackListeners();
            try
            {
                var address=new IPEndPoint(preferred.Address,port);
                pair.Tcp.Bind(address);
                pair.Tcp.Listen(8);
                pair.Udp.Bind(address);
                return pair;
            }
            catch {pair.Dispose();throw;}
        });
    }

    internal static LoopbackListeners Select(int first,Func<int,LoopbackListeners> bind)
    {
        if(first==13400)return bind(first);
        for(int i=0;i<100;i++)
        {
            try {return bind(39100+(first-39100+i)%100);}
            catch(SocketException e) when(e.SocketErrorCode==SocketError.AddressAlreadyInUse) { }
        }
        throw new SocketException((int)SocketError.AddressAlreadyInUse);
    }
}
