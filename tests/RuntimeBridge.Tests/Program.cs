using AO2DCLauncher;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;

static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
static async Task Until(Func<bool> predicate,string label)
{
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));
    while(!predicate())await Task.Delay(25,timeout.Token);
    Console.WriteLine(label);
}
var frame=new byte[24];"STAT"u8.CopyTo(frame);BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(4),1);
BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(12),2);BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(16),3);
Check(BridgeWire.ReadStatus(frame,out var epoch,out var mode,out var caps,out var active)&&epoch==1&&mode==BridgeMode.Solo&&caps==3&&active==0,"status wire");
BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(20),4);
Check(!BridgeWire.ReadStatus(frame,out _,out _,out _,out _),"invalid active flag");
BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(20),1);BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(12),1);
Check(!BridgeWire.ReadStatus(frame,out _,out _,out _,out _),"online-active rejected");
Check(!BridgeWire.ReadStatus(frame.AsSpan(0,23),out _,out _,out _,out _),"truncated frame");
Check(!BridgeWire.ValidFlag(3)&&!BridgeWire.ValidFlag(256)&&BridgeWire.ValidFlag(128),"single flag");
Check(BridgeWire.Reply(1,3).SequenceEqual(new byte[]{67,77,78,68,1,0,0,0,0,0,0,0,3,0,0,0}),"reply bytes");
if(!OperatingSystem.IsWindows()){Console.WriteLine("Wire tests passed; Windows pipe tests skipped.");return;}
if(args.Length is <1 or >2)throw new Exception("Provide compiled native mock_host.exe and optionally probe_windows_test.exe.");
// Stock kit/no runtime connection must not allow any controls.
using(var noHost=new RuntimeBridgeSession())
{
    Check(!noHost.SetRequested(1,true),"no host fail closed");
    noHost.Start(Environment.ProcessId);
}
using(var wrong=new RuntimeBridgeSession())
{
    var info=new ProcessStartInfo("unused"){UseShellExecute=false};wrong.Configure(info);wrong.Start(Environment.ProcessId+1);
    using var client=new NamedPipeClientStream(".",info.Environment["AO2DC_BRIDGE_PIPE"]!,PipeDirection.InOut,PipeOptions.Asynchronous);
    await client.ConnectAsync(3000);
    await Until(()=>wrong.Snapshot.State.StartsWith("Rejected"),"Wrong client PID rejected");
    Check(!wrong.SetRequested(1,true),"wrong PID no request");
}
using(var wrong=new RuntimeBridgeSession())
{
    var info=new ProcessStartInfo("unused"){UseShellExecute=false};wrong.Configure(info);wrong.Start(Environment.ProcessId);
    using var client=new NamedPipeClientStream(".",info.Environment["AO2DC_BRIDGE_PIPE"]!,PipeDirection.InOut,PipeOptions.Asynchronous);
    await client.ConnectAsync(3000);var invalidToken=new byte[20];"A2R1"u8.CopyTo(invalidToken);
    await client.WriteAsync(invalidToken);
    await Until(()=>wrong.Snapshot.State.StartsWith("Rejected"),"Wrong token with valid magic rejected");
    Check(!wrong.SetRequested(1,true),"wrong token no request");
}
using(var bridge=new RuntimeBridgeSession())
{
    var info=new ProcessStartInfo(Path.GetFullPath(args[0])){UseShellExecute=false};
    bridge.Configure(info);using var host=Process.Start(info)??throw new Exception("Mock host did not start");
    try
    {
        bridge.Start(host.Id);
        await Until(()=>bridge.Snapshot.CanRequest(1),"Native mock authenticated, solo capabilities received");
        Check(!bridge.SetRequested(4,true),"unsupported capability");
        Check(bridge.SetRequested(1,true),"valid request");
        await Until(()=>(bridge.Snapshot.Confirmed&1)!=0,"Native mock confirmed damage policy");
        await Until(()=>bridge.Snapshot.Mode==BridgeMode.Online,"Native mock transitioned online");
        Check(bridge.Snapshot.Confirmed==0&&bridge.Snapshot.Requested==0&&!bridge.SetRequested(1,true),"online cleared");
        bridge.Dispose();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await host.WaitForExitAsync(timeout.Token);Check(host.ExitCode==0,"mock validated policy and disconnect");
    }
    finally{if(!host.HasExited){host.Kill();await host.WaitForExitAsync();}}
}
Console.WriteLine("Runtime adapter wire, PID, token, offline session and native mock integration passed.");


if(args.Length==2)
{
    using var bridge=new RuntimeBridgeSession();
    var info=new ProcessStartInfo(Path.GetFullPath(args[1])){UseShellExecute=false};
    info.ArgumentList.Add("--wait");
    bridge.Configure(info);
    using var host=Process.Start(info)??throw new Exception("Native bootstrap smoke host did not start");
    try
    {
        bridge.Start(host.Id);
        await Until(()=>bridge.Snapshot.Fresh&&bridge.Snapshot.State=="Connected","Native bootstrap authenticated");
        Check(bridge.Snapshot.Mode==BridgeMode.Unknown&&bridge.Snapshot.Supported==0&&
            !bridge.SetRequested(1,true),"Unregistered native bootstrap remains unavailable");
        bridge.Dispose();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await host.WaitForExitAsync(timeout.Token);
        Check(host.ExitCode==0,"Native bootstrap smoke host exited normally");
    }
    finally { if(!host.HasExited){host.Kill();await host.WaitForExitAsync();} }
}
