using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace AO2DCLauncher;

// Strict little-endian protocol. No commands, files, paths or arbitrary settings.
public enum BridgeMode : uint { Unknown, Online, Solo, LocalCoop }
public static class BridgeWire
{
    public const uint Capabilities = 255;
    public static bool Offline(BridgeMode mode)=>mode is BridgeMode.Solo or BridgeMode.LocalCoop;
    public static bool ValidFlag(uint flag)=>flag!=0&&(flag&(flag-1))==0&&(flag&Capabilities)==flag;
    public static bool ReadStatus(ReadOnlySpan<byte> data,out ulong epoch,out BridgeMode mode,out uint caps,out uint active)
    {
        epoch=0;mode=BridgeMode.Unknown;caps=active=0;
        if(data.Length!=24||!data[..4].SequenceEqual("STAT"u8))return false;
        epoch=BinaryPrimitives.ReadUInt64LittleEndian(data[4..]);mode=(BridgeMode)BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
        caps=BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);active=BinaryPrimitives.ReadUInt32LittleEndian(data[20..]);
        return epoch!=0&&(uint)mode<=3&&(caps&~Capabilities)==0&&(active&~caps)==0&&(Offline(mode)||active==0);
    }
    public static byte[] Reply(ulong epoch,uint requested)
    {
        var data=new byte[16];"CMND"u8.CopyTo(data);BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(4),epoch);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12),requested&Capabilities);return data;
    }
}

public sealed record BridgeSnapshot(string State,ulong Epoch=0,BridgeMode Mode=BridgeMode.Unknown,
    uint Supported=0,uint Requested=0,uint Confirmed=0,long LastTick=0)
{
    public bool Fresh=>State=="Connected"&&Environment.TickCount64-LastTick<=1500;
    public bool CanRequest(uint flag)=>Fresh&&BridgeWire.Offline(Mode)&&BridgeWire.ValidFlag(flag)&&(Supported&flag)!=0;
}

// Created before launching a verified native kit. Only the exact child can connect.
public sealed class RuntimeBridgeSession : IDisposable
{
    private readonly object _gate=new();
    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _stop=new();
    private readonly byte[] _token=RandomNumberGenerator.GetBytes(16);
    private readonly string _name="AO2DC-Runtime-"+Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    private BridgeSnapshot _state=new("Waiting for an adapter-enabled runtime");
    private bool _started,_disposed;
    private Task? _worker;
    public RuntimeBridgeSession()
    {
        _pipe=new NamedPipeServerStream(_name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,4096,4096);
    }

    // Values are per-launch, child environment only. Never persist or log them.
    public void Configure(ProcessStartInfo start)
    {
        start.Environment["AO2DC_BRIDGE_PIPE"]=_name;
        start.Environment["AO2DC_BRIDGE_TOKEN"]=Convert.ToHexString(_token);
    }
    public BridgeSnapshot Snapshot
    {
        get{lock(_gate){return _state.Fresh?_state:_state with {Requested=0,Confirmed=0};}}
    }
    public bool SetRequested(uint flag,bool enabled)
    {
        lock(_gate)
        {
            if(_disposed||!_state.CanRequest(flag))return false;
            _state=_state with {Requested=enabled?_state.Requested|flag:_state.Requested&~flag};
            return true;
        }
    }
    public void DisableAll(){lock(_gate)_state=_state with {Requested=0};}
    public void Start(int processId)
    {
        lock(_gate)
        {
            if(_started||_disposed)throw new InvalidOperationException("Bridge already used.");
            _started=true;
            _worker=RunAsync(processId,_stop.Token);
        }
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint processId);

    private async Task ReadAsync(byte[] data,CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        await _pipe.ReadExactlyAsync(data,timeout.Token).ConfigureAwait(false);
    }
    private async Task WriteAsync(byte[] data,CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        await _pipe.WriteAsync(data,timeout.Token).ConfigureAwait(false);
    }
    private void State(string state){lock(_gate){if(!_disposed)_state=new(state);}}
    private async Task RunAsync(int pid,CancellationToken ct)
    {
        try
        {
            await _pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            if(!GetNamedPipeClientProcessId(_pipe.SafePipeHandle,out uint peer)||peer!=(uint)pid)
            {State("Rejected: runtime process identity mismatch");return;}
            var hello=new byte[20];await ReadAsync(hello,ct).ConfigureAwait(false);
            if(!hello.AsSpan(0,4).SequenceEqual("A2R1"u8)||!CryptographicOperations.FixedTimeEquals(hello.AsSpan(4),_token))
            {State("Rejected: incompatible or unauthenticated adapter");return;}
            var frame=new byte[24];
            while(!ct.IsCancellationRequested)
            {
                await ReadAsync(frame,ct).ConfigureAwait(false);
                if(!BridgeWire.ReadStatus(frame,out ulong epoch,out BridgeMode mode,out uint caps,out uint active))
                {State("Rejected: invalid runtime status");return;}
                uint desired;
                lock(_gate)
                {
                    // A new session, changed mode/capability set, or stale heartbeat clears all opt-ins.
                    bool same=_state.Fresh&&_state.Epoch==epoch&&_state.Mode==mode&&_state.Supported==caps;
                    desired=same&&BridgeWire.Offline(mode)?_state.Requested&caps:0;
                    if(_disposed)return;
                    _state=new("Connected",epoch,mode,caps,desired,active,Environment.TickCount64);
                }
                await WriteAsync(BridgeWire.Reply(epoch,desired),ct).ConfigureAwait(false);
                // Prevent a buggy host from flooding the launcher. Typical polling is 250 ms.
                await Task.Delay(25,ct).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){State("Adapter disconnected or timed out");}
        catch(IOException){State("Adapter disconnected");}
        catch(ObjectDisposedException){}
        catch(Exception){State("Adapter unavailable");}
        finally
        {
            lock(_gate){if(!_disposed&&_state.State=="Connected")_state=new("Adapter disconnected");}
            _pipe.Dispose();
        }
    }
    public void Dispose()
    {
        Task? worker;
        lock(_gate)
        {
            if(_disposed)return;
            _disposed=true;_state=new("Session ended");worker=_worker;
        }
        _stop.Cancel();_pipe.Dispose();
        if(worker==null)_stop.Dispose();
        else _=worker.ContinueWith(_=>_stop.Dispose(),TaskScheduler.Default);
    }
}

