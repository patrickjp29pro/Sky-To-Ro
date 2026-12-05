using System.Collections.Concurrent;
using Microsoft.Win32.SafeHandles;

namespace SkyToRo.PortalLister;

/// <summary>One Skylanders portal (HID 0x1430:0x0150). Reads status reports and figure blocks 0 and 1.</summary>
internal sealed class Portal : IDisposable
{
    public int Number { get; }
    public string Path { get; }
    public string ModelId { get; private set; } = "unknown";

    private readonly SafeFileHandle _readHandle;   // separate handles: synchronous handles serialize I/O,
    private readonly SafeFileHandle _writeHandle;  // so a pending ReadFile would block our writes
    private readonly BlockingCollection<byte[]> _reports = new(256);
    private readonly Thread _reader;
    private volatile bool _running = true;
    private readonly bool[] _present = new bool[16];
    // Debounce: a slot's new state must hold for this many status reports (~70/s) before we act on it.
    // The portal flickers its "added/removed" flags for the first moments after activation.
    private const int StableReports = 5;
    private readonly bool[] _candidate = new bool[16];
    private readonly int[] _candidateCount = new int[16];
    private uint _lastLoggedStatus = uint.MaxValue;
    private readonly Action<string> _log;
    private readonly bool _verbose;

    /// <summary>Raised when a figure is read (info set) or removed (info null). Args: portal number, slot, info.</summary>
    public event Action<int, int, FigureInfo?>? SlotChanged;

    public Portal(int number, string path, Action<string> log, bool verbose)
    {
        Number = number; Path = path; _log = log; _verbose = verbose;
        _readHandle = Hid.Open(path);
        _writeHandle = Hid.Open(path);
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = $"portal{number}-reader" };
        _reader.Start();
    }

    private void ReadLoop()
    {
        while (_running)
        {
            byte[]? r;
            try { r = Hid.Read(_readHandle); } catch { r = null; }
            if (r == null) { if (_running) { _log($"Portal {Number}: read failed, stopping (unplugged?)"); } _running = false; _reports.CompleteAdding(); return; }
            // Status reports arrive ~70 times a second; in verbose mode only log them when they change.
            if (_verbose && (r[0] != (byte)'S' || BitConverter.ToUInt32(r, 1) != _lastLoggedStatus))
            {
                if (r[0] == (byte)'S') _lastLoggedStatus = BitConverter.ToUInt32(r, 1);
                _log($"Portal {Number} <- {Hex(r, 20)}");
            }
            _reports.TryAdd(r);
        }
    }

    private void Send(params byte[] cmd)
    {
        if (_verbose) _log($"Portal {Number} -> {Hex(cmd, cmd.Length)}");
        if (!Hid.Write(_writeHandle, cmd)) _log($"Portal {Number}: write of '{(char)cmd[0]}' failed (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
    }

    /// <summary>Send a command and wait for a reply that matches. Retries because wireless Wii portals drop commands.</summary>
    private byte[]? Ask(byte[] cmd, Func<byte[], bool> isReply, int attempts = 5, int timeoutMs = 400)
    {
        for (int a = 0; a < attempts; a++)
        {
            Send(cmd);
            var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < until)
            {
                if (!_reports.TryTake(out var r, 50)) continue;
                if (isReply(r)) return r;
                if (r[0] == (byte)'S') HandleStatus(r); // don't lose status changes while waiting
            }
        }
        return null;
    }

    public void Start(byte red, byte green, byte blue)
    {
        var reset = Ask(new[] { (byte)'R' }, r => r[0] == (byte)'R');
        ModelId = reset == null ? "no reply" : $"0x{reset[1]:X2} 0x{reset[2]:X2}";
        _log($"Portal {Number}: model ID {ModelId} ({Names.PortalModel(reset)})");
        var act = Ask(new byte[] { (byte)'A', 0x01 }, r => r[0] == (byte)'A');
        if (act == null) _log($"Portal {Number}: no reply to activate; continuing anyway");
        Send((byte)'C', red, green, blue);
    }

    private readonly Queue<int> _pendingReads = new();

    /// <summary>Process reports until the deadline. Returns false if the portal went away.</summary>
    public bool Pump(DateTime until)
    {
        while (DateTime.UtcNow < until)
        {
            while (_pendingReads.Count > 0) ReadFigure(_pendingReads.Dequeue());
            if (_reports.IsCompleted) return false;
            if (!_reports.TryTake(out var r, 50)) continue;
            if (r[0] == (byte)'S') HandleStatus(r);
        }
        return true;
    }

    private void HandleStatus(byte[] r)
    {
        uint status = BitConverter.ToUInt32(r, 1);
        for (int slot = 0; slot < 16; slot++)
        {
            bool present = ((status >> (slot * 2)) & 1) != 0;
            if (present != _candidate[slot]) { _candidate[slot] = present; _candidateCount[slot] = 1; continue; }
            if (_candidateCount[slot] < StableReports) { _candidateCount[slot]++; if (_candidateCount[slot] < StableReports) continue; }
            if (present == _present[slot]) continue;
            _present[slot] = present;
            if (present) _pendingReads.Enqueue(slot);
            else { _log($"Portal {Number}: - figure removed from slot {slot}"); SlotChanged?.Invoke(Number, slot, null); }
        }
    }

    private byte[]? ReadBlock(int slot, int block)
    {
        // Older portals answer queries addressed 0x10+slot, some newer ones 0x20+slot; try both.
        foreach (byte prefix in new byte[] { 0x10, 0x20 })
        {
            var r = Ask(new byte[] { (byte)'Q', (byte)(prefix | slot), (byte)block },
                        x => x[0] == (byte)'Q' && x[2] == block && (x[1] & 0x0F) == slot && x[1] != 0x01,
                        attempts: 3);
            if (r != null) return r.AsSpan(3, 16).ToArray();
        }
        return null;
    }

    private void ReadFigure(int slot)
    {
        // Right after a figure lands, the portal can answer before it has read the tag, giving an
        // all-zero block 1 (seen once as a phantom "Whirlwind", ID 0). Retry until block 1 has data.
        byte[]? b0 = null, b1 = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (attempt > 0) Thread.Sleep(150);
            b0 = ReadBlock(slot, 0);
            b1 = ReadBlock(slot, 1);
            if (b1 != null && b1.Take(14).Any(x => x != 0)) break;
            b1 = null;
        }
        if (b0 == null || b1 == null) { _log($"Portal {Number}: + figure in slot {slot}, but reading it failed (try --verbose)"); return; }
        string serial = BitConverter.ToString(b0, 0, 4).Replace("-", "");
        int charId = b1[0] | (b1[1] << 8);
        int variant = b1[12] | (b1[13] << 8);
        _log($"Portal {Number}: + {Names.Character(charId)} (ID 0x{charId:X4} = {charId}, variant 0x{variant:X4}) slot {slot}, serial {serial}");
        SlotChanged?.Invoke(Number, slot, new FigureInfo(charId, variant, serial));
    }

    public static string Hex(byte[] b, int n) => BitConverter.ToString(b, 0, Math.Min(n, b.Length)).Replace("-", " ");

    public void Dispose()
    {
        _running = false;
        try { Send((byte)'C', 0, 0, 0); } catch { }
        _readHandle.Dispose(); // unblocks the reader thread
        _writeHandle.Dispose();
    }
}

internal sealed record FigureInfo(int CharacterId, int Variant, string Serial);
