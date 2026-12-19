namespace Spoor.Core.Sync;

/// <summary>
/// Wachtrij-item op het toestel (alleen lokaal, SQLite). Elke lokale wijziging komt hier
/// in dezelfde transactie als de wijziging zelf, zodat er nooit iets verloren gaat.
/// </summary>
public sealed class OutboxItem
{
    public long Id { get; set; }  // autoincrement
    public string EntityType { get; set; } = "";
    public Guid EntityId { get; set; }
    public Guid? OperationId { get; set; }
    public ChangeKind Kind { get; set; }
    public int BaseRevision { get; set; }
    public string PayloadJson { get; set; } = "";
    /// <summary>Uit <c>SyncPolicyAttribute.Order</c>: ouders (sector) vóór kinderen (opdracht).</summary>
    public int SyncOrder { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ClientUpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; } = DateTimeOffset.MinValue;
    public string? LastError { get; set; }

    /// <summary>
    /// Een nieuwere wijziging op hetzelfde record samenvoegen met een item dat nog in de wachtrij staat:
    /// laatste inhoud, maar de oorspronkelijke BaseRevision (daar is de server van uitgegaan).
    /// </summary>
    public void Absorb(OutboxItem newer)
    {
        if (newer.EntityId != EntityId) throw new InvalidOperationException("Ander record.");
        Kind = newer.Kind;
        PayloadJson = newer.PayloadJson;
        ClientUpdatedAt = newer.ClientUpdatedAt;
        Attempts = 0;
        NextAttemptAt = DateTimeOffset.MinValue;
        LastError = null;
    }

    public ChangeEnvelope ToEnvelope() =>
        new(EntityType, EntityId, OperationId, BaseRevision, Kind, PayloadJson, ClientUpdatedAt);

    /// <summary>Exponentieel wachten bij fouten: 5 s, 10 s, 20 s … maximaal 5 minuten, met spreiding.</summary>
    public void RegisterFailure(string error, DateTimeOffset now, Random? random = null)
    {
        Attempts++;
        LastError = error;
        double seconds = Math.Min(300, 5 * Math.Pow(2, Attempts - 1));
        double jitter = 0.8 + (random ?? Random.Shared).NextDouble() * 0.4;
        NextAttemptAt = now.AddSeconds(seconds * jitter);
    }
}

/// <summary>Lokale voortgang van het uploaden van GPS-punten per track.</summary>
public sealed class TrackUploadState
{
    public Guid TrackId { get; set; }
    /// <summary>-1 = nog niets verstuurd.</summary>
    public int LastConfirmedSequence { get; set; } = -1;
    public DateTimeOffset? LastUploadAt { get; set; }
}

/// <summary>Lokale stand van het ophalen van serverwijzigingen.</summary>
public sealed class SyncCursor
{
    public long LastServerSequence { get; set; }
    public DateTimeOffset? LastPullAt { get; set; }
    public DateTimeOffset? LastSuccessfulSyncAt { get; set; }
}
