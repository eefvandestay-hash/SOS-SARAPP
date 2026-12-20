using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Spoor.Core.Domain;

namespace Spoor.Core.Sync;

/// <summary>Bijlage die nog naar de server moet.</summary>
public sealed record PendingUpload(Guid AttachmentId, string ContentType, string Sha256);

/// <summary>
/// Lokale opslag op het toestel, zoals de sync-client die nodig heeft.
/// De app implementeert dit op SQLite; de tests in het geheugen.
/// </summary>
public interface ISyncLocalStore
{
    Task<IReadOnlyList<OutboxItem>> GetDueOutboxAsync(DateTimeOffset now, int max);

    /// <summary>Server accepteerde de wijziging zoals verstuurd: uit de wachtrij, revisie/volgnummer bijwerken.</summary>
    Task MarkAcceptedAsync(OutboxItem item, int serverRevision, long serverSequence);

    /// <summary>
    /// Serverversie overnemen. <paramref name="fromPushResult"/> = antwoord op onze eigen wijziging
    /// (samengevoegd/geweigerd): dan vervalt het wachtrij-item. Bij gewoon ophalen (pull) wordt een
    /// record met openstaande lokale wijziging overgeslagen; die wijziging lost de server bij push op.
    /// </summary>
    Task ApplyServerVersionAsync(string entityType, Guid id, int revision, long? sequence, bool isDeleted,
        string payloadJson, bool fromPushResult);

    /// <summary>Wachtrij-item zonder serverversie laten vallen (geweigerd nieuw record).</summary>
    Task DropOutboxAsync(OutboxItem item);

    Task UpdateOutboxAsync(OutboxItem item);

    Task<IReadOnlyList<Guid>> GetTracksWithPendingPointsAsync();
    Task<IReadOnlyList<TrackPoint>> GetUnconfirmedPointsAsync(Guid trackId, int max);
    Task ConfirmPointsAsync(Guid trackId, int highestSequence);

    Task<long> GetCursorAsync();
    Task SetCursorAsync(long sequence);

    Task<IReadOnlyList<PendingUpload>> GetPendingUploadsAsync();
    Task<Stream?> OpenAttachmentAsync(Guid attachmentId);
    Task MarkUploadedAsync(Guid attachmentId);
}

public enum SyncOutcome
{
    Success,
    /// <summary>Geen verbinding of server onbereikbaar. Niets verloren; later opnieuw.</summary>
    Offline,
    /// <summary>Token ongeldig of actie gesloten: opnieuw aanmelden.</summary>
    Unauthorized,
    /// <summary>Onverwachte fout; later opnieuw.</summary>
    Error,
}

public sealed record SyncResult(
    SyncOutcome Outcome,
    int Pushed = 0,
    int Merged = 0,
    int Rejected = 0,
    int PointsSent = 0,
    int Pulled = 0,
    int Uploaded = 0,
    string? Message = null);

/// <summary>
/// Eén volledige sync-ronde: wijzigingen versturen, GPS-punten versturen, wijzigingen ophalen,
/// foto's uploaden. Veilig om op elk moment af te breken; alles is idempotent.
/// </summary>
public sealed class SyncClient(HttpClient http, ISyncLocalStore local)
{
    public const int MaxChangesPerPush = 200;
    public const int MaxPointsPerTrack = 2000;
    private const int MaxRounds = 20;

    public Guid DeviceId { get; set; }
    public Guid MemberId { get; set; }
    public Guid OperationId { get; set; }
    public string AppVersion { get; set; } = "";

    public void SetToken(string? token) =>
        http.DefaultRequestHeaders.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);

    public async Task<SyncResult> SyncOnceAsync(CancellationToken ct = default)
    {
        int pushed = 0, merged = 0, rejected = 0, points = 0, pulled = 0, uploaded = 0;
        try
        {
            // 1. Versturen tot de wachtrij leeg is.
            for (int round = 0; round < MaxRounds; round++)
            {
                var now = DateTimeOffset.UtcNow;
                var due = (await local.GetDueOutboxAsync(now, MaxChangesPerPush))
                    .OrderBy(o => o.SyncOrder).ThenBy(o => o.Id).ToList();

                var batches = new List<TrackPointBatch>();
                foreach (var trackId in await local.GetTracksWithPendingPointsAsync())
                {
                    var pts = await local.GetUnconfirmedPointsAsync(trackId, MaxPointsPerTrack);
                    if (pts.Count > 0) batches.Add(new TrackPointBatch(trackId, pts));
                }
                if (due.Count == 0 && batches.Count == 0) break;

                var request = new PushRequest(DeviceId, MemberId, AppVersion,
                    due.Select(d => d.ToEnvelope()).ToList(), batches);

                using var response = await http.PostAsJsonAsync("api/sync/push", request, SpoorJson.Options, ct);
                if (response.StatusCode == HttpStatusCode.Unauthorized) return new(SyncOutcome.Unauthorized);
                response.EnsureSuccessStatusCode();
                var result = await response.Content.ReadFromJsonAsync<PushResponse>(SpoorJson.Options, ct)
                             ?? throw new InvalidOperationException("Leeg antwoord van server.");

                var byId = due.ToDictionary(d => d.EntityId);
                foreach (var r in result.Results)
                {
                    if (!byId.TryGetValue(r.EntityId, out var item)) continue;
                    switch (r.Status)
                    {
                        case ChangeResultStatus.Accepted:
                            await local.MarkAcceptedAsync(item, r.ServerRevision ?? item.BaseRevision, r.ServerSequence ?? 0);
                            pushed++;
                            break;
                        case ChangeResultStatus.Merged:
                        case ChangeResultStatus.Rejected:
                            if (r.ServerPayloadJson is not null)
                                await local.ApplyServerVersionAsync(item.EntityType, item.EntityId, r.ServerRevision ?? 0,
                                    r.ServerSequence, false, r.ServerPayloadJson, fromPushResult: true);
                            else
                                await local.DropOutboxAsync(item);
                            if (r.Status == ChangeResultStatus.Merged) merged++; else rejected++;
                            break;
                        default:
                            item.RegisterFailure(r.Reason ?? "Later opnieuw", DateTimeOffset.UtcNow);
                            await local.UpdateOutboxAsync(item);
                            break;
                    }
                }

                foreach (var t in result.TrackResults)
                {
                    var sent = batches.FirstOrDefault(b => b.TrackId == t.TrackId);
                    if (sent is not null) points += sent.Points.Count(p => p.Sequence <= t.HighestStoredSequence);
                    await local.ConfirmPointsAsync(t.TrackId, t.HighestStoredSequence);
                }
            }

            // 2. Ophalen.
            for (int round = 0; round < MaxRounds * 5; round++)
            {
                long cursor = await local.GetCursorAsync();
                using var response = await http.PostAsJsonAsync("api/sync/pull",
                    new PullRequest(DeviceId, cursor, [OperationId]), SpoorJson.Options, ct);
                if (response.StatusCode == HttpStatusCode.Unauthorized) return new(SyncOutcome.Unauthorized);
                response.EnsureSuccessStatusCode();
                var result = await response.Content.ReadFromJsonAsync<PullResponse>(SpoorJson.Options, ct)
                             ?? throw new InvalidOperationException("Leeg antwoord van server.");

                foreach (var c in result.Changes)
                {
                    await local.ApplyServerVersionAsync(c.EntityType, c.EntityId, c.Revision, c.ServerSequence,
                        c.IsDeleted, c.PayloadJson, fromPushResult: false);
                    pulled++;
                }
                await local.SetCursorAsync(result.NextSequence);
                if (!result.HasMore) break;
            }

            // 3. Foto's (pas na de gegevens: een melding wacht nooit op een foto).
            foreach (var up in await local.GetPendingUploadsAsync())
            {
                await using var stream = await local.OpenAttachmentAsync(up.AttachmentId);
                if (stream is null) continue;
                using var content = new StreamContent(stream);
                content.Headers.ContentType = new MediaTypeHeaderValue(up.ContentType);
                using var request = new HttpRequestMessage(HttpMethod.Put, $"api/attachments/{up.AttachmentId}") { Content = content };
                request.Headers.Add("X-Content-Sha256", up.Sha256);
                using var response = await http.SendAsync(request, ct);
                if (response.StatusCode == HttpStatusCode.Unauthorized) return new(SyncOutcome.Unauthorized);
                if (response.StatusCode == HttpStatusCode.Conflict)
                {
                    // Server kent de bijlage (nog) niet; volgende ronde opnieuw.
                    continue;
                }
                response.EnsureSuccessStatusCode();
                await local.MarkUploadedAsync(up.AttachmentId);
                uploaded++;
            }

            return new(SyncOutcome.Success, pushed, merged, rejected, points, pulled, uploaded);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null or >= HttpStatusCode.InternalServerError)
        {
            return new(SyncOutcome.Offline, pushed, merged, rejected, points, pulled, uploaded, ex.Message);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(SyncOutcome.Offline, pushed, merged, rejected, points, pulled, uploaded, "Time-out");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(SyncOutcome.Error, pushed, merged, rejected, points, pulled, uploaded, ex.Message);
        }
    }

    /// <summary>Aanmelden met de code van de zoekleider. Geeft null bij een onjuiste code.</summary>
    public static async Task<JoinResponse?> JoinAsync(HttpClient http, JoinRequest request, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync("api/join", request, SpoorJson.Options, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest) return null;
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException("Te veel pogingen. Wacht een paar minuten.");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JoinResponse>(SpoorJson.Options, ct);
    }
}
