using Spoor.App.Data;
using Spoor.Core.Domain;
using Spoor.Core.Geo;

namespace Spoor.App.Services;

/// <summary>Legt een waarneming vast: waarneming, foto's en logboekregel in één keer.</summary>
public sealed class ClueService(EntityStore store, AppSession session)
{
    /// <summary>
    /// Code die over de portofoon uit te spreken is, bijv. "W-03-K7".
    /// Volgnummer per toestel + twee tekens van het toestel, zodat twee zoekers offline nooit dezelfde code maken.
    /// </summary>
    public async Task<string> NextCodeAsync(Guid operationId)
    {
        var mine = (await store.ListAsync<Clue>(operationId)).Count(c => c.CreatedOnDeviceId == session.DeviceId);
        string device = session.DeviceId.ToString("N")[^2..].ToUpperInvariant();
        return $"W-{mine + 1:00}-{device}";
    }

    public async Task<Clue> ReportAsync(
        Assignment? assignment,
        Guid operationId,
        ClueType type,
        string description,
        GeoPosition position,
        DateTimeOffset observedAt,
        bool leftInPlace,
        IReadOnlyList<StoredMedia> photos)
    {
        var now = DateTimeOffset.UtcNow;
        var clue = new Clue
        {
            OperationId = operationId,
            Code = await NextCodeAsync(operationId),
            Type = type,
            Description = description.Trim(),
            Position = position,
            ObservedAt = observedAt,
            ReportedByMemberId = session.MemberId,
            AssignmentId = assignment?.Id,
            TeamId = assignment?.TeamId,
            LeftInPlace = leftInPlace,
            Status = ClueStatus.New,
            CreatedAt = now,
            UpdatedAt = now,
            CreatedByMemberId = session.MemberId,
            UpdatedByMemberId = session.MemberId,
            CreatedOnDeviceId = session.DeviceId,
        };
        await store.SaveAsync(clue);

        foreach (var p in photos)
        {
            await store.SaveAsync(new Spoor.Core.Domain.Attachment
            {
                Id = p.Id,
                OperationId = operationId,
                OwnerType = nameof(Clue),
                OwnerId = clue.Id,
                FileName = p.FileName,
                ContentType = p.ContentType,
                SizeBytes = p.SizeBytes,
                Sha256 = p.Sha256,
                CapturedAt = observedAt,
                Position = position,
                CreatedAt = now,
                UpdatedAt = now,
                CreatedByMemberId = session.MemberId,
                UpdatedByMemberId = session.MemberId,
                CreatedOnDeviceId = session.DeviceId,
            });
        }

        string where = assignment is null ? "" : $" ({assignment.Code})";
        await store.SaveAsync(new LogEntry
        {
            OperationId = operationId,
            MemberId = session.MemberId,
            CreatedByMemberId = session.MemberId,
            CreatedOnDeviceId = session.DeviceId,
            Category = LogCategory.Clue,
            Message = $"Waarneming {clue.Code}{where}: {DutchText.Of(type)} – {clue.Description}",
            RelatedEntityType = nameof(Clue),
            RelatedEntityId = clue.Id,
            Position = position,
        });

        return clue;
    }

    public async Task<List<Clue>> ForAssignmentAsync(Assignment assignment) =>
        (await store.ListAsync<Clue>(assignment.OperationId))
            .Where(c => c.AssignmentId == assignment.Id)
            .OrderBy(c => c.ObservedAt)
            .ToList();
}
