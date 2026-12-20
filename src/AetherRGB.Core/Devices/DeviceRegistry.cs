namespace AetherRGB.Core.Devices;

/// <summary>Hält alle aktiven Provider und bündelt Geräteabfragen/-steuerung providerübergreifend.
/// Ein einzelner nicht erreichbarer Provider (z. B. OpenRGB läuft nicht, WLED offline) darf die
/// anderen nie beeinträchtigen — jeder Fehler wird isoliert geloggt, nie weitergeworfen.</summary>
public sealed class DeviceRegistry : IAsyncDisposable
{
    private readonly List<IDeviceProvider> _providers = new();
    // Verbindungsversuche, die die Zeitgrenze überschritten haben und im Hintergrund weiterlaufen
    private readonly Dictionary<IDeviceProvider, Task> _pendingConnects = new();

    /// <summary>Höchstens so lange wird auf einen einzelnen Provider gewartet. Hängt er länger
    /// (z. B. ein SDK-Aufruf, der nie zurückkommt), läuft sein Versuch im Hintergrund weiter und die
    /// Suche geht mit den übrigen Providern weiter. Wird er später fertig, erscheinen seine Geräte
    /// bei der nächsten Suche.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(20);
    public TimeSpan GetDevicesTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Provider hat die Zeitgrenze überschritten (Provider, Zeitgrenze).</summary>
    public event Action<IDeviceProvider, TimeSpan>? ProviderTimedOut;
    public event Action<string, Exception>? ProviderError;
    /// <summary>Nach jedem Verbindungsversuch: Provider und Dauer — für die Log-Leiste.</summary>
    public event Action<IDeviceProvider, TimeSpan>? ProviderConnectFinished;

    public void Register(IDeviceProvider provider) => _providers.Add(provider);

    public IReadOnlyList<IDeviceProvider> Providers => _providers;

    public async Task ConnectAllAsync(CancellationToken ct = default)
    {
        foreach (var provider in _providers)
        {
            // Bereits verbundene Provider NICHT erneut verbinden: ConnectAsync() ist für viele
            // Provider (z. B. ASRock Polychrome USB) kein harmloses "nochmal prüfen" — es setzt den
            // internen Zustand zurück und schreibt dabei aktiv Schwarz/Grundeinstellungen an die
            // Hardware. Lief diese Methode bei jedem periodischen Hintergrund-Scan (alle 20 s) für
            // JEDEN Provider durch, auch für längst verbundene, wurde dadurch eine laufende Effekt-
            // Ausgabe alle 20 Sekunden kurz auf Schwarz zurückgesetzt — sichtbar als "RGB schaltet
            // nicht/flackert nicht sichtbar". Ein echter Neuaufbau (z. B. nach Settings-Änderung)
            // läuft ohnehin über einen frischen Provider mit IsConnected == false.
            if (provider.IsConnected) continue;

            // Ein früherer Versuch hängt noch: nicht noch einen starten
            if (_pendingConnects.TryGetValue(provider, out var pending))
            {
                if (!pending.IsCompleted) continue;
                _pendingConnects.Remove(provider);
                if (provider.IsConnected) continue;
            }

            var started = System.Diagnostics.Stopwatch.StartNew();
            Task connect = Task.CompletedTask;
            try
            {
                // Task.Run: auch ein Provider, der synchron blockiert, darf die Suche nicht aufhalten
                connect = Task.Run(() => provider.ConnectAsync(ct), ct);
                await connect.WaitAsync(ConnectTimeout, ct);
            }
            catch (TimeoutException)
            {
                _pendingConnects[provider] = ObserveLater(provider, connect);
                ProviderTimedOut?.Invoke(provider, ConnectTimeout);
                continue;
            }
            catch (Exception ex)
            {
                ProviderError?.Invoke(provider.ProviderId, ex);
            }
            ProviderConnectFinished?.Invoke(provider, started.Elapsed);
        }
    }

    public async Task<IReadOnlyList<RgbDevice>> GetAllDevicesAsync(CancellationToken ct = default)
    {
        var all = new List<RgbDevice>();
        foreach (var provider in _providers)
        {
            if (!provider.IsConnected) continue;
            try
            {
                all.AddRange(await Task.Run(() => provider.GetDevicesAsync(ct), ct).WaitAsync(GetDevicesTimeout, ct));
            }
            catch (TimeoutException)
            {
                ProviderTimedOut?.Invoke(provider, GetDevicesTimeout);
            }
            catch (Exception ex)
            {
                ProviderError?.Invoke(provider.ProviderId, ex);
            }
        }
        return all;
    }

    /// <summary>Fehler eines im Hintergrund weiterlaufenden Versuchs trotzdem melden.</summary>
    private async Task ObserveLater(IDeviceProvider provider, Task connect)
    {
        try { await connect; }
        catch (Exception ex) { ProviderError?.Invoke(provider.ProviderId, ex); }
    }

    public IDeviceProvider? FindProviderFor(string deviceId) =>
        deviceId.Contains(':') ? _providers.FirstOrDefault(p => deviceId.StartsWith(p.ProviderId + ":", StringComparison.OrdinalIgnoreCase)) : null;

    public async ValueTask DisposeAsync()
    {
        foreach (var provider in _providers)
            await provider.DisposeAsync();
    }
}
