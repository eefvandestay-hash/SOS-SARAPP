using Spoor.Core.Common;
using Spoor.Core.Domain;

namespace Spoor.Core.Sync;

public enum Resolution
{
    /// <summary>Geen conflict of inkomende versie wint: opslaan zoals verstuurd.</summary>
    AcceptIncoming,
    /// <summary>Serverversie blijft staan; toestel moet die overnemen.</summary>
    KeepServer,
    /// <summary>Samengevoegd; <see cref="ResolutionResult{T}.Result"/> is de nieuwe versie.</summary>
    Merged,
}

public sealed record ResolutionResult<T>(Resolution Resolution, T Result, string? Reason = null) where T : Entity;

/// <summary>
/// Bepaalt op de server wat er gebeurt als een toestel een wijziging stuurt.
/// De server is altijd de scheidsrechter; toestellen nemen de uitkomst over.
/// </summary>
public static class ConflictResolver
{
    /// <param name="server">Huidige versie op de server, of <c>null</c> als het record nog niet bestaat.</param>
    /// <param name="incoming">Versie van het toestel.</param>
    /// <param name="baseRevision">Revisie waarop het toestel zijn wijziging baseerde.</param>
    /// <param name="incomingIsSearchManager">Zoekleiders mogen planning (ServerWins-typen) wijzigen.</param>
    public static ResolutionResult<T> Resolve<T>(T? server, T incoming, int baseRevision, bool incomingIsSearchManager)
        where T : Entity
    {
        var policy = EntityRegistry.Get(typeof(T)).Policy;

        if (server is null)
        {
            // Nieuw record. Planning mag alleen door de zoekleider aangemaakt worden.
            if (policy == ConflictPolicy.ServerWins && !incomingIsSearchManager)
                return new(Resolution.KeepServer, incoming, "Alleen de zoekleider kan dit aanmaken.");
            return new(Resolution.AcceptIncoming, incoming);
        }

        if (policy == ConflictPolicy.AppendOnly)
        {
            // Inhoud is onveranderlijk; alleen de zoekleider mag iets als verwijderd markeren.
            if (incomingIsSearchManager && incoming.IsDeleted && !server.IsDeleted)
            {
                server.IsDeleted = true;
                server.Touch(incoming.UpdatedByMemberId, incoming.UpdatedAt);
                return new(Resolution.Merged, server);
            }
            return new(Resolution.KeepServer, server, "Alleen toevoegen toegestaan.");
        }

        if (policy == ConflictPolicy.ServerWins && !incomingIsSearchManager)
            return new(Resolution.KeepServer, server, "Planning wordt beheerd door de zoekleider.");

        bool noConflict = baseRevision == server.Revision;
        if (noConflict)
        {
            incoming.Revision = server.Revision + 1;
            return new(Resolution.AcceptIncoming, incoming);
        }

        return policy switch
        {
            ConflictPolicy.ServerWins => LastWriterWins(server, incoming),   // twee zoekleiders tegelijk
            ConflictPolicy.LastWriterWins => LastWriterWins(server, incoming),
            ConflictPolicy.StatusProgression => MergeStatus(server, incoming),
            _ => new(Resolution.KeepServer, server, "Onbekend beleid."),
        };
    }

    private static readonly System.Reflection.MethodInfo GenericResolve =
        typeof(ConflictResolver).GetMethods().Single(m => m.Name == nameof(Resolve) && m.IsGenericMethodDefinition);

    /// <summary>Zelfde als <see cref="Resolve{T}"/>, voor als het type pas tijdens het draaien bekend is (server).</summary>
    public static (Resolution Resolution, Entity Result, string? Reason) Resolve(
        Type entityType, Entity? server, Entity incoming, int baseRevision, bool incomingIsSearchManager)
    {
        var result = GenericResolve.MakeGenericMethod(entityType)
            .Invoke(null, [server, incoming, baseRevision, incomingIsSearchManager])!;
        var t = result.GetType();
        return ((Resolution)t.GetProperty(nameof(ResolutionResult<Entity>.Resolution))!.GetValue(result)!,
                (Entity)t.GetProperty(nameof(ResolutionResult<Entity>.Result))!.GetValue(result)!,
                (string?)t.GetProperty(nameof(ResolutionResult<Entity>.Reason))!.GetValue(result));
    }

    private static ResolutionResult<T> LastWriterWins<T>(T server, T incoming) where T : Entity
    {
        if (incoming.UpdatedAt > server.UpdatedAt)
        {
            incoming.Revision = server.Revision + 1;
            return new(Resolution.AcceptIncoming, incoming, "Nieuwste wijziging wint.");
        }
        return new(Resolution.KeepServer, server, "Server had een nieuwere wijziging.");
    }

    /// <summary>
    /// Velden: nieuwste wijziging wint. Status: de verst gevorderde status wint (zie <see cref="StatusRules"/>).
    /// Zo valt een offline afgeronde opdracht of gemelde vondst nooit terug.
    /// </summary>
    private static ResolutionResult<T> MergeStatus<T>(T server, T incoming) where T : Entity
    {
        bool incomingNewer = incoming.UpdatedAt > server.UpdatedAt;
        var winner = incomingNewer ? incoming : server;
        var loser = incomingNewer ? server : incoming;

        switch (winner, loser)
        {
            case (Assignment w, Assignment l):
                w.Status = StatusRules.Merge(w.Status, l.Status);
                w.StartedAt ??= l.StartedAt;
                w.CompletedAt ??= l.CompletedAt;
                w.ReportedCoveragePercent ??= l.ReportedCoveragePercent;
                w.EstimatedPod ??= l.EstimatedPod;
                w.DebriefNotes ??= l.DebriefNotes;
                break;
            case (CheckPoint w, CheckPoint l):
                w.Status = StatusRules.Merge(w.Status, l.Status);
                w.CheckedAt ??= l.CheckedAt;
                w.CheckedByMemberId ??= l.CheckedByMemberId;
                w.ResultClueId ??= l.ResultClueId;
                w.ResultNotes ??= l.ResultNotes;
                break;
            case (Clue w, Clue l):
                w.Status = StatusRules.Merge(w.Status, l.Status);
                w.AssessmentNotes ??= l.AssessmentNotes;
                break;
        }

        winner.Revision = server.Revision + 1;
        return new(Resolution.Merged, winner, "Samengevoegd: verst gevorderde status behouden.");
    }
}
