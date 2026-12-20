using Microsoft.Extensions.Logging;
using Spoor.App.Data;
using Spoor.Core.Sync;

namespace Spoor.App.Services;

public enum SyncState
{
    NotJoined,
    Idle,
    Syncing,
    Offline,
    NeedsRejoin,
    Error,
}

public sealed record SyncStatus(SyncState State, DateTimeOffset? LastSuccessAt, int Pending, string? Message);

/// <summary>
/// Synchroniseert op de achtergrond: elke 30 seconden, enkele seconden na een lokale wijziging,
/// en direct als de verbinding terugkomt. Loopt ook tijdens tracking met het scherm uit
/// (de Android foreground service houdt de app in leven).
/// </summary>
public sealed class SyncEngine
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AfterChangeDelay = TimeSpan.FromSeconds(3);

    private readonly AppSession _session;
    private readonly EntityStore _store;
    private readonly SqliteSyncLocalStore _local;
    private readonly ILogger<SyncEngine> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private HttpClient? _http;
    private string? _httpBase;
    private CancellationTokenSource? _loopCts;
    private CancellationTokenSource? _debounceCts;
    private DateTimeOffset? _lastSuccess;

    public SyncEngine(AppSession session, EntityStore store, SqliteSyncLocalStore local, ILogger<SyncEngine> logger)
    {
        _session = session;
        _store = store;
        _local = local;
        _logger = logger;

        _store.LocalChange += (_, _) => TriggerSoon();
        Connectivity.Current.ConnectivityChanged += (_, e) =>
        {
            if (e.NetworkAccess == NetworkAccess.Internet) TriggerSoon(TimeSpan.FromSeconds(1));
        };
    }

    public SyncStatus Status { get; private set; } = new(SyncState.NotJoined, null, 0, null);

    public event EventHandler<SyncStatus>? StatusChanged;

    /// <summary>Starten (na aanmelden of bij het opstarten van de app).</summary>
    public void Start()
    {
        if (!_session.IsJoined || _loopCts is not null) return;
        _loopCts = new CancellationTokenSource();
        _ = LoopAsync(_loopCts.Token);
    }

    public void Stop()
    {
        _loopCts?.Cancel();
        _loopCts = null;
        _ = SetStatusAsync(SyncState.NotJoined, null);
    }

    public void TriggerSoon(TimeSpan? delay = null)
    {
        if (!_session.IsJoined) return;
        _debounceCts?.Cancel();
        var cts = _debounceCts = new CancellationTokenSource();
        _ = Task.Delay(delay ?? AfterChangeDelay, cts.Token).ContinueWith(
            t => { if (!t.IsCanceled) _ = SyncNowAsync(); }, TaskScheduler.Default);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Interval);
        await SyncNowAsync();
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
                await SyncNowAsync();
        }
        catch (OperationCanceledException) { }
    }

    public async Task<SyncResult?> SyncNowAsync()
    {
        if (!_session.IsJoined) return null;
        if (!await _gate.WaitAsync(0)) return null; // loopt al

        try
        {
            await SetStatusAsync(SyncState.Syncing, null);

            if (Connectivity.Current.NetworkAccess is not (NetworkAccess.Internet or NetworkAccess.ConstrainedInternet))
            {
                await SetStatusAsync(SyncState.Offline, "Geen verbinding");
                return null;
            }

            var client = new SyncClient(GetHttp(), _local)
            {
                DeviceId = _session.DeviceId,
                MemberId = _session.MemberId,
                OperationId = _session.ActiveOperationId!.Value,
                AppVersion = _session.AppVersion,
            };
            client.SetToken(_session.Token);

            var result = await client.SyncOnceAsync();
            switch (result.Outcome)
            {
                case SyncOutcome.Success:
                    _lastSuccess = DateTimeOffset.UtcNow;
                    await SetStatusAsync(SyncState.Idle, null);
                    if (result.Pulled > 0) DataPulled?.Invoke(this, EventArgs.Empty);
                    break;
                case SyncOutcome.Offline:
                    await SetStatusAsync(SyncState.Offline, result.Message);
                    break;
                case SyncOutcome.Unauthorized:
                    await SetStatusAsync(SyncState.NeedsRejoin, "Opnieuw aanmelden nodig");
                    break;
                default:
                    _logger.LogWarning("Sync mislukt: {Message}", result.Message);
                    await SetStatusAsync(SyncState.Error, result.Message);
                    break;
            }
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Sync-fout");
            await SetStatusAsync(SyncState.Error, ex.Message);
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Nieuwe gegevens van de server binnen: schermen kunnen verversen.</summary>
    public event EventHandler? DataPulled;

    private HttpClient GetHttp()
    {
        string url = _session.ServerUrl.TrimEnd('/') + "/";
        if (_http is not null && _httpBase == url) return _http;
        _http?.Dispose();
        _http = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(30) };
        _httpBase = url;
        return _http;
    }

    private async Task SetStatusAsync(SyncState state, string? message)
    {
        int pending = 0;
        try { pending = await _store.CountPendingAsync(); } catch (Exception) { }
        Status = new SyncStatus(state, _lastSuccess, pending, message);
        StatusChanged?.Invoke(this, Status);
    }

    /// <summary>Aanmelden bij een actie op een server.</summary>
    public static async Task<JoinResponse?> JoinAsync(string serverUrl, JoinRequest request)
    {
        using var http = new HttpClient { BaseAddress = new Uri(serverUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(20) };
        return await SyncClient.JoinAsync(http, request);
    }
}
