namespace Spoor.Core.Domain;

/// <summary>
/// Regels voor statussen die zowel in het veld als op de commandopost wijzigen.
/// Bij een conflict wint de "verst gevorderde" status, zodat bijvoorbeeld
/// een offline afgeronde opdracht nooit terugvalt naar "Bezig".
/// </summary>
public static class StatusRules
{
    // ---------- Opdracht ----------

    public static AssignmentStatus Merge(AssignmentStatus a, AssignmentStatus b)
    {
        if (a == b) return a;
        // Intrekken wint, tenzij het team het werk al gedaan heeft: dat zoekwerk moet in het verslag blijven.
        if (a == AssignmentStatus.Cancelled) return b >= AssignmentStatus.Completed ? b : a;
        if (b == AssignmentStatus.Cancelled) return a >= AssignmentStatus.Completed ? a : b;
        return a > b ? a : b;
    }

    public static bool CanTransition(AssignmentStatus from, AssignmentStatus to) => (from, to) switch
    {
        (AssignmentStatus.Draft, AssignmentStatus.Issued) => true,
        (AssignmentStatus.Issued, AssignmentStatus.Accepted) => true,
        (AssignmentStatus.Issued or AssignmentStatus.Accepted, AssignmentStatus.InProgress) => true,
        (AssignmentStatus.InProgress, AssignmentStatus.Completed) => true,
        (AssignmentStatus.Completed, AssignmentStatus.Debriefed) => true,
        // Heropenen: per ongeluk afgerond, of het team moet terug de sector in.
        (AssignmentStatus.Completed, AssignmentStatus.InProgress) => true,
        (< AssignmentStatus.Completed, AssignmentStatus.Cancelled) => true,
        _ => false,
    };

    // ---------- Controlepunt ----------

    public static CheckPointStatus Merge(CheckPointStatus a, CheckPointStatus b)
    {
        if (a == b) return a;
        // Vervallen wint alleen als er nog niet gecontroleerd is.
        if (a == CheckPointStatus.Dismissed) return b >= CheckPointStatus.CheckedNothing ? b : a;
        if (b == CheckPointStatus.Dismissed) return a >= CheckPointStatus.CheckedNothing ? a : b;
        // "Waarneming gemaakt" gaat boven "niets gevonden".
        return a > b ? a : b;
    }

    // ---------- Waarneming ----------

    private static int Rank(ClueStatus s) => s switch
    {
        ClueStatus.New => 0,
        ClueStatus.Acknowledged => 1,
        ClueStatus.NotRelevant => 2,
        ClueStatus.Relevant => 3,
        ClueStatus.Confirmed => 4,
        _ => 0,
    };

    /// <summary>Bij twijfel wint de zwaarste beoordeling: een vondst mag nooit wegvallen.</summary>
    public static ClueStatus Merge(ClueStatus a, ClueStatus b) => Rank(a) >= Rank(b) ? a : b;
}
