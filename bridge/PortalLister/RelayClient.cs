using System.Net.Http.Json;
using System.Text.Json;

namespace SkyToRo.PortalLister;

/// <summary>Sends the full figure list to the Sky-To-Ro relay whenever it changes, and every 30 seconds.</summary>
internal sealed class RelayClient : IDisposable
{
    private static readonly string ConfigPath =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SkyToRo", "bridge.json");

    private readonly HttpClient _http;
    private readonly Action<string> _log;
    private readonly Dictionary<(int portal, int slot), FigureInfo> _figures = new();
    private readonly object _lock = new();
    private readonly SemaphoreSlim _dirty = new(0, 1);
    private readonly CancellationTokenSource _cts = new();
    private string? _token;
    private Task? _loop;

    public RelayClient(string baseUrl, Action<string> log)
    {
        _http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(15) };
        _log = log;
    }

    /// <summary>Exchange the code shown in the Roblox game for a token, or load the saved token.</summary>
    public async Task<bool> ConnectAsync(string? pairCode)
    {
        if (!string.IsNullOrWhiteSpace(pairCode))
        {
            var resp = await _http.PostAsJsonAsync("bridge/claim", new { code = pairCode });
            if (!resp.IsSuccessStatusCode)
            {
                _log($"Relay: pairing code rejected ({(int)resp.StatusCode} {await resp.Content.ReadAsStringAsync()}). Get a fresh code in the game.");
                return false;
            }
            var claim = await resp.Content.ReadFromJsonAsync<JsonElement>();
            _token = claim.GetProperty("token").GetString();
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(new { relay = _http.BaseAddress!.ToString(), token = _token }));
            _log($"Relay: paired with Roblox user {claim.GetProperty("userId").GetInt64()}. Token saved to {ConfigPath}.");
        }
        else if (File.Exists(ConfigPath))
        {
            var saved = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(ConfigPath));
            _token = saved.GetProperty("token").GetString();
            _log("Relay: using saved pairing.");
        }
        else
        {
            _log("Relay: not paired yet. Join the game, then run with --pair <code shown in game>.");
            return false;
        }
        _http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
        _loop = Task.Run(SendLoop);
        MarkDirty();
        return true;
    }

    public void OnSlotChanged(int portal, int slot, FigureInfo? info)
    {
        lock (_lock)
        {
            if (info == null) _figures.Remove((portal, slot));
            else _figures[(portal, slot)] = info;
        }
        MarkDirty();
    }

    private void MarkDirty() { try { _dirty.Release(); } catch (SemaphoreFullException) { } }

    private async Task SendLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { await _dirty.WaitAsync(TimeSpan.FromSeconds(30), _cts.Token); } catch (OperationCanceledException) { return; }
            object[] snapshot;
            lock (_lock)
                snapshot = _figures.Select(kv => (object)new
                {
                    portal = kv.Key.portal, slot = kv.Key.slot,
                    characterId = kv.Value.CharacterId, variant = kv.Value.Variant, serial = kv.Value.Serial,
                }).ToArray();
            try
            {
                var resp = await _http.PutAsJsonAsync("bridge/figures", new { figures = snapshot }, _cts.Token);
                if ((int)resp.StatusCode == 401) { _log("Relay: pairing no longer valid. Get a new code in the game and run with --pair."); return; }
                if (!resp.IsSuccessStatusCode) _log($"Relay: send failed ({(int)resp.StatusCode}); will retry.");
                else
                {
                    var r = await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: _cts.Token);
                    if (r.GetProperty("changed").GetBoolean()) _log($"Relay: sent {snapshot.Length} figure(s), version {r.GetProperty("version").GetInt32()}.");
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                if (_cts.IsCancellationRequested) return;
                _log($"Relay: offline ({e.Message}); retrying in 5 s.");
                await Task.Delay(5000);
                MarkDirty();
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(2000); } catch { }
        _http.Dispose();
    }
}
