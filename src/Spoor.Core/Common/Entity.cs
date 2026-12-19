namespace Spoor.Core.Common;

/// <summary>
/// Basis voor alles wat gesynchroniseerd wordt.
/// Id's worden op het toestel gemaakt (UUIDv7), zodat records offline aangemaakt
/// en onderling gekoppeld kunnen worden zonder de server te kennen.
/// </summary>
public abstract class Entity
{
    /// <summary>UUIDv7: uniek, op tijd sorteerbaar, offline aan te maken.</summary>
    public Guid Id { get; set; } = Uuid7.NewGuid();

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid CreatedByMemberId { get; set; }
    public Guid CreatedOnDeviceId { get; set; }

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid UpdatedByMemberId { get; set; }

    /// <summary>Wordt bij elke wijziging opgehoogd; gebruikt voor optimistic concurrency.</summary>
    public int Revision { get; set; } = 1;

    /// <summary>
    /// Volgnummer dat de server toekent bij opslaan. <c>null</c> = nog niet gesynchroniseerd.
    /// Clients halen wijzigingen op "sinds volgnummer X".
    /// </summary>
    public long? ServerSequence { get; set; }

    /// <summary>Soft delete: verwijderen moet ook offline naar andere toestellen kunnen.</summary>
    public bool IsDeleted { get; set; }

    /// <summary>Registreer een lokale wijziging.</summary>
    public void Touch(Guid memberId, DateTimeOffset? at = null)
    {
        UpdatedAt = at ?? DateTimeOffset.UtcNow;
        UpdatedByMemberId = memberId;
        Revision++;
    }
}

/// <summary>Entiteit die bij één zoekactie hoort (vrijwel alles behalve leden en toestellen).</summary>
public abstract class OperationEntity : Entity
{
    public Guid OperationId { get; set; }
}
