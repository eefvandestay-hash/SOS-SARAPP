namespace Spoor.Core.Common;

/// <summary>Hoe conflicten tussen toestel en server worden opgelost.</summary>
public enum ConflictPolicy
{
    /// <summary>
    /// Alleen toevoegen, nooit wijzigen (tracks, logboek). Conflicten kunnen niet ontstaan.
    /// Alleen <see cref="Entity.IsDeleted"/> mag nog door de zoekleider worden gezet.
    /// </summary>
    AppendOnly,

    /// <summary>Planning van de zoekleider (sectoren, teams). Server wint; veldtoestellen lezen alleen.</summary>
    ServerWins,

    /// <summary>Laatste wijziging (op <see cref="Entity.UpdatedAt"/>) wint. Voor weinig kritieke velden.</summary>
    LastWriterWins,

    /// <summary>
    /// Status volgt een vaste volgorde; de "verst gevorderde" status wint
    /// (bijv. Afgerond gaat boven Bezig). Zie <c>StatusRules</c>.
    /// </summary>
    StatusProgression,
}

/// <summary>Wie een entiteit mag aanmaken/wijzigen en hoe conflicten worden opgelost.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class SyncPolicyAttribute(ConflictPolicy policy) : Attribute
{
    public ConflictPolicy Policy { get; } = policy;

    /// <summary>Sync-volgorde: lagere waarden eerst, zodat ouders vóór kinderen aankomen.</summary>
    public int Order { get; init; } = 100;
}

/// <summary>
/// Bevat persoonsgegevens (AVG): versleuteld opslaan op het toestel,
/// alleen tonen aan rollen met toegang, verwijderen na de bewaartermijn.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, Inherited = false)]
public sealed class SensitiveAttribute : Attribute;
