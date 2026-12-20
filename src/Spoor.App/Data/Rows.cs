using SQLite;

namespace Spoor.App.Data;

// Opslagrijen voor SQLite op het toestel. De domeinklassen uit Spoor.Core worden als JSON
// bewaard (documentopslag), met de velden die we nodig hebben om te zoeken als losse kolommen.
// Zo hoeft het lokale schema niet mee te veranderen met elk nieuw veld in het model.
// Tijden staan als UTC-ticks: eenduidig en sorteerbaar.

[Table("entities")]
public sealed class EntityRow
{
    [PrimaryKey]
    public Guid Id { get; set; }

    [Indexed(Name = "ix_entities_type_op", Order = 1)]
    public string EntityType { get; set; } = "";

    [Indexed(Name = "ix_entities_type_op", Order = 2)]
    public Guid? OperationId { get; set; }

    /// <summary>Lokale revisie (na eigen wijzigingen).</summary>
    public int Revision { get; set; }

    /// <summary>Laatste revisie die de server kent; 0 = nog nooit gesynchroniseerd.</summary>
    public int ServerRevision { get; set; }

    public long? ServerSequence { get; set; }
    public long UpdatedAtTicks { get; set; }
    public bool IsDeleted { get; set; }
    public string Json { get; set; } = "";
}

[Table("outbox")]
public sealed class OutboxRow
{
    [PrimaryKey, AutoIncrement]
    public long Id { get; set; }

    public string EntityType { get; set; } = "";

    [Indexed]
    public Guid EntityId { get; set; }

    public Guid? OperationId { get; set; }
    public int Kind { get; set; }
    public int BaseRevision { get; set; }
    public string PayloadJson { get; set; } = "";
    public int SyncOrder { get; set; }
    public long CreatedAtTicks { get; set; }
    public long ClientUpdatedAtTicks { get; set; }
    public int Attempts { get; set; }
    public long NextAttemptAtTicks { get; set; }
    public string? LastError { get; set; }
}

[Table("track_points")]
public sealed class TrackPointRow
{
    [PrimaryKey, AutoIncrement]
    public long RowId { get; set; }

    [Indexed(Name = "ux_track_points", Order = 1, Unique = true)]
    public Guid TrackId { get; set; }

    [Indexed(Name = "ux_track_points", Order = 2, Unique = true)]
    public int Sequence { get; set; }

    public long TimestampTicks { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? AltitudeMeters { get; set; }
    public double? AccuracyMeters { get; set; }
    public double? SpeedMetersPerSecond { get; set; }
    public double? BearingDegrees { get; set; }
}

[Table("track_upload_state")]
public sealed class TrackUploadRow
{
    [PrimaryKey]
    public Guid TrackId { get; set; }
    public int LastConfirmedSequence { get; set; } = -1;
    public long? LastUploadAtTicks { get; set; }
}

/// <summary>Foto's die al op de server staan.</summary>
[Table("uploads")]
public sealed class UploadRow
{
    [PrimaryKey]
    public Guid AttachmentId { get; set; }
    public long UploadedAtTicks { get; set; }
}

/// <summary>Kleine sleutel/waarde-tabel voor sync-stand (cursor).</summary>
[Table("sync_state")]
public sealed class SyncStateRow
{
    [PrimaryKey]
    public string Key { get; set; } = "";
    public long Value { get; set; }
}

internal static class Ticks
{
    public static long From(DateTimeOffset value) => value.UtcTicks;
    public static DateTimeOffset To(long ticks) => new(ticks, TimeSpan.Zero);
}
