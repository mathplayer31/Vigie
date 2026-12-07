using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace Vigie;

record ProcInfo(int Pid, string Name, double Cpu, long Mem, double Io, double Net, int BasePriority);

/// <summary>Lit tous les processus en un seul appel NtQuerySystemInformation : pas d'accès refusé, pas de handle par processus.</summary>
sealed class ProcessReader : IDisposable
{
    const int SystemProcessInformation = 5;
    const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    IntPtr _buf = Marshal.AllocHGlobal(1 << 20);
    int _bufLen = 1 << 20;
    Dictionary<int, (long cpu, long io, long created)> _prev = new();
    long _prevTicks;
    readonly int _cpuCount = Environment.ProcessorCount;
    readonly NetTracer _net = new();

    public bool NetAvailable => _net.Running;

    public ProcessReader() => _net.TryStart();

    public List<ProcInfo> Read()
    {
        int st;
        while ((st = Native.NtQuerySystemInformation(SystemProcessInformation, _buf, _bufLen, out var need)) == StatusInfoLengthMismatch)
        {
            Marshal.FreeHGlobal(_buf);
            _bufLen = Math.Max(need, _bufLen) * 2;
            _buf = Marshal.AllocHGlobal(_bufLen);
        }
        if (st != 0) return new();

        long now = DateTime.UtcNow.Ticks;
        double elapsed = _prevTicks == 0 ? 0 : now - _prevTicks; // en 100 ns
        double seconds = elapsed / 1e7;
        var netBytes = _net.TakeAndReset();
        var cur = new Dictionary<int, (long, long, long)>();
        var list = new List<ProcInfo>(400);

        IntPtr p = _buf;
        while (true)
        {
            int pid = (int)Marshal.ReadIntPtr(p, 80);
            if (pid != 0)
            {
                ushort nameLen = (ushort)Marshal.ReadInt16(p, 56);
                IntPtr namePtr = Marshal.ReadIntPtr(p, 64);
                string name = namePtr == IntPtr.Zero ? "System" : Marshal.PtrToStringUni(namePtr, nameLen / 2);
                long created = Marshal.ReadInt64(p, 32);
                long cpu = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48);
                // shortcut: compte toutes les E/S fichier du processus (comme les colonnes E/S de Process Explorer), pas seulement le disque physique ; passer à ETW DiskIo si besoin de précision.
                long io = Marshal.ReadInt64(p, 232) + Marshal.ReadInt64(p, 240);
                long mem = Marshal.ReadInt64(p, 8); // working set privé, comme le Gestionnaire des tâches
                int prio = Marshal.ReadInt32(p, 72);
                cur[pid] = (cpu, io, created);

                double cpuPct = 0, ioRate = 0;
                if (elapsed > 0 && _prev.TryGetValue(pid, out var old) && old.created == created)
                {
                    cpuPct = Math.Clamp((cpu - old.cpu) / (elapsed * _cpuCount) * 100, 0, 100);
                    ioRate = Math.Max(0, io - old.io) / seconds;
                }
                double net = seconds > 0 && netBytes.TryGetValue(pid, out var nb) ? nb / seconds : 0;
                list.Add(new ProcInfo(pid, name, cpuPct, mem, ioRate, net, prio));
            }
            int next = Marshal.ReadInt32(p);
            if (next == 0) break;
            p += next;
        }
        _prev = cur;
        _prevTicks = now;
        return list;
    }

    public void Dispose()
    {
        _net.Dispose();
        Marshal.FreeHGlobal(_buf);
    }
}

/// <summary>Réseau par processus via ETW noyau (TCP/UDP). Nécessite les droits administrateur.</summary>
sealed class NetTracer : IDisposable
{
    ConcurrentDictionary<int, long> _bytes = new();
    TraceEventSession? _session;
    public bool Running => _session != null;

    public void TryStart()
    {
        if (TraceEventSession.IsElevated() != true) return;
        try
        {
            _session = new TraceEventSession("VigieNet") { StopOnDispose = true };
            _session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
            var k = _session.Source.Kernel;
            k.TcpIpRecv += d => Add(d.ProcessID, d.size);
            k.TcpIpSend += d => Add(d.ProcessID, d.size);
            k.TcpIpRecvIPV6 += d => Add(d.ProcessID, d.size);
            k.TcpIpSendIPV6 += d => Add(d.ProcessID, d.size);
            k.UdpIpRecv += d => Add(d.ProcessID, d.size);
            k.UdpIpSend += d => Add(d.ProcessID, d.size);
            k.UdpIpRecvIPV6 += d => Add(d.ProcessID, d.size);
            k.UdpIpSendIPV6 += d => Add(d.ProcessID, d.size);
            new Thread(() => _session.Source.Process()) { IsBackground = true, Name = "ETW réseau" }.Start();
        }
        catch
        {
            _session?.Dispose();
            _session = null;
        }
    }

    void Add(int pid, int size) => _bytes.AddOrUpdate(pid, size, (_, v) => v + size);

    public Dictionary<int, long> TakeAndReset() => new(Interlocked.Exchange(ref _bytes, new()));

    public void Dispose() => _session?.Dispose();
}
