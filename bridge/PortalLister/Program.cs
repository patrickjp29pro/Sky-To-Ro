using SkyToRo.PortalLister;

// Usage: PortalLister.exe [--seconds N] [--verbose] [--relay URL] [--pair CODE]
//   --relay URL   send figures to the Sky-To-Ro relay (pairing is saved, so --pair is only needed once)
//   --pair CODE   the 6-character code the Roblox game shows you
//   Lists every Skylanders portal (USB HID 0x1430:0x0150) and prints figures as they are added or removed.
//   Everything printed is also written to portal-log.txt next to the exe.

int seconds = 0;
bool verbose = false;
string? relayUrl = null, pairCode = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--seconds" && i + 1 < args.Length) seconds = int.Parse(args[++i]);
    else if (args[i] == "--verbose") verbose = true;
    else if (args[i] == "--relay" && i + 1 < args.Length) relayUrl = args[++i];
    else if (args[i] == "--pair" && i + 1 < args.Length) pairCode = args[++i];
}

var logPath = Path.Combine(AppContext.BaseDirectory, "portal-log.txt");
var logLock = new object();
using var logFile = new StreamWriter(logPath, append: false) { AutoFlush = true };
void Log(string line)
{
    var stamped = $"{DateTime.Now:HH:mm:ss.fff}  {line}";
    lock (logLock) { Console.WriteLine(stamped); logFile.WriteLine(stamped); }
}

var paths = Hid.FindDevicePaths(0x1430, 0x0150);
Log($"Found {paths.Count} portal(s).");
for (int i = 0; i < paths.Count; i++) Log($"  Portal {i + 1}: {paths[i]}");
if (paths.Count == 0)
{
    Log("No portals found. Check they are plugged in and show up in Device Manager as 'HID-compliant device'.");
    return 1;
}

RelayClient? relay = null;
if (relayUrl != null)
{
    relay = new RelayClient(relayUrl, Log);
    if (!await relay.ConnectAsync(pairCode)) { relay.Dispose(); relay = null; }
}

var colours = new (byte, byte, byte)[] { (0, 0, 255), (0, 255, 0), (255, 0, 0), (255, 255, 0) };
var portals = new List<Portal>();
for (int i = 0; i < paths.Count; i++)
{
    try
    {
        var p = new Portal(i + 1, paths[i], Log, verbose);
        if (relay != null) p.SlotChanged += relay.OnSlotChanged;
        var (r, g, b) = colours[i % colours.Length];
        p.Start(r, g, b);
        Log($"Portal {i + 1} is lit {(i % 4) switch { 0 => "blue", 1 => "green", 2 => "red", _ => "yellow" }}.");
        portals.Add(p);
    }
    catch (Exception e) { Log($"Portal {i + 1}: could not open ({e.Message})"); }
}

Log(seconds > 0 ? $"Watching for {seconds} seconds. Add or remove figures now." : "Watching. Add or remove figures; Ctrl+C to quit.");
var end = seconds > 0 ? DateTime.UtcNow.AddSeconds(seconds) : DateTime.MaxValue;
var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

// One pump thread per portal so a slow wireless portal doesn't hold up the other.
var threads = portals.Select(p => new Thread(() =>
{
    while (!cts.IsCancellationRequested && DateTime.UtcNow < end)
        if (!p.Pump(DateTime.UtcNow.AddMilliseconds(250))) break;
}) { IsBackground = true }).ToList();
threads.ForEach(t => t.Start());
threads.ForEach(t => t.Join());

foreach (var p in portals) p.Dispose();
relay?.Dispose();
Log($"Done. Log saved to {logPath}");
return 0;
