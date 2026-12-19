using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Z001Diag.Core;
using Z001Diag.Protocols;
using Z001Diag.Simulator;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

public class LongRecordingTests
{
    private sealed class Clock:TimeProvider
    {
        public long Ms;
        private readonly DateTimeOffset origin=DateTimeOffset.UtcNow;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Ms;
        public override DateTimeOffset GetUtcNow()=>origin.AddMilliseconds(Ms);
    }

    [Fact]
    public void Writer()
    {
        if(Environment.GetEnvironmentVariable("Z001_WRITER") is not string root)return;
        int total=int.Parse(Environment.GetEnvironmentVariable("Z001_ROWS")!,CultureInfo.InvariantCulture);
        var library=new Library(root);
        var clock=new Clock();
        using var db=library.Create("zeekr001-2024",true);
        var data=new Catalog();
        var car=new Vehicle(data,"zeekr001-2024",clock:clock);
        var peer=new IPEndPoint(IPAddress.Loopback,39195);
        using var trace=new TraceWriter(library.Trace(db.Id),peer.Address,peer.Address,0xe80,"sea",true,clock);
        trace.Compact(true);
        var signals=Parameter.List(data,true).Where(p=>!p.Extended && p.Row["type"]!=null &&
            !data.Hazards.Any(h=>h.Target==p.Target && h.Did==p.Did) &&
            car.Respond(p.Target,ReadRequest.Identifiers(p.Did).Uds.ToArray()).FirstOrDefault()?.Bytes
                is [0x62,_,_,..] bytes && bytes.Length<=11 && Decoder.Decode(p.Row,bytes[3..]).Value is decimal)
            .DistinctBy(p=>(p.Target,p.Did)).Take(20).ToArray();
        Assert.NotEmpty(signals);
        var guard=new ReadOnlyGuard(data.Hazards,_=>{});
        long peak=0;
        var folder=new DirectoryInfo(library.Folder(db.Id));
        for(int pos=0;pos<total;pos+=20)
        {
            List<Sample> batch=[];
            for(int i=pos;i<pos+20;i++)
            {
                var p=signals[i%signals.Length];
                var request=ReadRequest.Identifiers(p.Did);
                var frame=request.ToFrame(0xe80,p.Target);
                guard.Validate(frame.Encode(),false,0xe80,new(true));
                trace.Operation(true,new(true));
                trace.Frame(true,frame,peer,false);
                trace.Frame(false,DoipFrame.Addressed(0x8002,p.Target,0xe80,[0]),peer,false);
                clock.Ms+=50;
                var bytes=car.Respond(p.Target,request.Uds.ToArray())[0].Bytes;
                trace.Frame(false,DoipFrame.Addressed(0x8001,p.Target,0xe80,bytes),peer,false);
                trace.Operation(false);
                var reading=Decoder.Decode(p.Row,bytes[3..]);
                batch.Add(new(clock.GetUtcNow().UtcDateTime,clock.Ms,p.Id,
                    Convert.ToString(reading.Value,CultureInfo.InvariantCulture)??"",p.Unit,reading.Raw,reading.Status.ToString()));
            }
            trace.Flush();
            if(pos+20==total)
            {
                IEnumerable<Sample> Crash()
                {
                    foreach(var sample in batch.Take(10))yield return sample;
                    File.WriteAllText(Path.Combine(root,"ready"),JsonSerializer.Serialize(new {
                        db.Id,peak,signals=signals.Length}));
                    Thread.Sleep(TimeSpan.FromMinutes(2));
                    throw new TimeoutException();
                }
                db.Record(Crash());
            }
            db.Record(batch);
            peak=Math.Max(peak,folder.GetFiles().Sum(f=>f.Length));
        }
    }

    [Fact]
    public async Task E25PowerLoss()
    {
        string? output=Environment.GetEnvironmentVariable("Z001_LONG");
        int total=output==null?200:576000;
        var root=Directory.CreateTempSubdirectory();
        var library=new Library(root.FullName);
        var info=new ProcessStartInfo("dotnet"){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
        info.ArgumentList.Add(typeof(LongRecordingTests).Assembly.Location);
        info.ArgumentList.Add("-method");
        info.ArgumentList.Add(typeof(LongRecordingTests).FullName+".Writer");
        info.Environment["Z001_WRITER"]=root.FullName;
        info.Environment["Z001_ROWS"]=total.ToString(CultureInfo.InvariantCulture);
        using var proc=Process.Start(info)!;
        var token=TestContext.Current.CancellationToken;
        var stdout=proc.StandardOutput.ReadToEndAsync(token);
        var stderr=proc.StandardError.ReadToEndAsync(token);
        try
        {
            string ready=Path.Combine(root.FullName,"ready");
            var timer=Stopwatch.StartNew();
            while(!File.Exists(ready))
            {
                if(proc.HasExited)throw new InvalidOperationException(await stdout+await stderr);
                if(timer.Elapsed.TotalMinutes>10)throw new TimeoutException();
                await Task.Delay(50,token);
            }
            await Task.Delay(50,token);
            proc.Refresh();
            long memory=proc.PeakWorkingSet64;
            proc.Kill();
            await proc.WaitForExitAsync(token);
            var result=JsonDocument.Parse(File.ReadAllText(ready)).RootElement;
            Guid id=result.GetProperty("Id").GetGuid();
            var folder=new DirectoryInfo(library.Folder(id));
            long peak=Math.Max(result.GetProperty("peak").GetInt64(),folder.GetFiles().Sum(f=>f.Length));
            using var db=library.Open(id);
            Assert.Equal("interrupted",db.Header().State);
            Assert.Equal(total-20,db.LastSample());
            using(var sql=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(folder.FullName,"records.sqlite"),Pooling=false}.ToString()))
            {
                sql.Open();
                using var cmd=sql.CreateCommand();
                cmd.CommandText="PRAGMA integrity_check";
                Assert.Equal("ok",cmd.ExecuteScalar());
            }
            var trace=new TraceFile(library.Trace(id));
            var data=new Catalog();
            Assert.Empty(trace.Audit(data.Hazards));
            var parameters=Parameter.List(data,true);
            int requests=0;
            var final=new Queue<Sample>();
            foreach(var row in trace.Records)
            {
                if((string?)row["dir"]=="tx")requests++;
                if(requests<=total-20 || (string?)row["dir"]!="rx" || (string?)row["uds"] is not string uds)continue;
                var raw=Convert.FromHexString(uds);
                ushort address=Connection.Hex((string)row["sa"]!);
                var p=parameters.First(x=>!x.Extended && x.Target==address && x.Did==(raw[1]<<8|raw[2]) &&
                    Decoder.Decode(x.Row,raw[3..]).Value is decimal);
                var reading=Decoder.Decode(p.Row,raw[3..]);
                final.Enqueue(new(row["t"]!.GetValue<DateTime>(),(long)row["mono_us"]!/1000,p.Id,
                    Convert.ToString(reading.Value,CultureInfo.InvariantCulture)??"",p.Unit,reading.Raw,reading.Status.ToString()));
            }
            Assert.Equal(total,requests);
            Assert.Equal(20,final.Count);
            db.Record(final,total-20);
            Assert.Throws<InvalidOperationException>(()=>db.Record(final,total-20));
            Assert.Equal(total,db.LastSample());
            long n=0;
            foreach(var row in db.Samples())Assert.Equal(++n*50,row.Milliseconds);
            Assert.Equal(total,n);
            peak=Math.Max(peak,folder.GetFiles().Sum(f=>f.Length));

            Assert.InRange(memory,1,600000000);
            Assert.InRange(peak,1,200000000);
            if(output!=null)File.WriteAllText(output,JsonSerializer.Serialize(new {total,seconds=total/20,
                signals=result.GetProperty("signals").GetInt32(),peakBytes=peak,peakWorkingSet=memory,
                committed=total-20,rolledBack=10,resumed=20,integrity="ok",audit=true,
                files=folder.GetFiles().ToDictionary(f=>f.Name,f=>f.Length)}));
        }
        finally
        {
            if(!proc.HasExited){proc.Kill();await proc.WaitForExitAsync(CancellationToken.None);}
            root.Delete(true);
        }
    }
}
