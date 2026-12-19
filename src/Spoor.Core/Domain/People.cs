using Spoor.Core.Common;

namespace Spoor.Core.Domain;

/// <summary>Lid van het SAR-team. Wordt beheerd op de server; toestellen krijgen een kopie.</summary>
[SyncPolicy(ConflictPolicy.ServerWins, Order = 10)]
[Sensitive]
public sealed class Member : Entity
{
    public string DisplayName { get; set; } = "";
    /// <summary>Roepnaam over portofoon/WhatsApp, bijv. "Alpha-3".</summary>
    public string? Callsign { get; set; }
    public string? PhoneNumber { get; set; }
    public string? Email { get; set; }
    public MemberRole Roles { get; set; } = MemberRole.Searcher;
    public bool IsActive { get; set; } = true;
}

/// <summary>Een telefoon/tablet/pc. Elk toestel heeft een vaste Id voor sync en logging.</summary>
[SyncPolicy(ConflictPolicy.LastWriterWins, Order = 11)]
public sealed class Device : Entity
{
    public Guid MemberId { get; set; }
    public DevicePlatform Platform { get; set; }
    public string? Model { get; set; }
    public string AppVersion { get; set; } = "";
    public DateTimeOffset? LastSyncAt { get; set; }
    public int? LastBatteryPercent { get; set; }
}
