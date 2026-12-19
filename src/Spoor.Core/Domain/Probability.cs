namespace Spoor.Core.Domain;

/// <summary>Standaard SAR-kansrekening (POA, POD, POS).</summary>
public static class Probability
{
    /// <summary>
    /// Cumulatieve POD na meerdere onafhankelijke zoekopdrachten in dezelfde sector:
    /// 1 − Π(1 − PODᵢ). Twee keer 50% geeft dus 75%, niet 100%.
    /// </summary>
    public static double CumulativePod(IEnumerable<double> pods)
    {
        double miss = 1.0;
        foreach (var pod in pods) miss *= 1.0 - Clamp01(pod);
        return 1.0 - miss;
    }

    /// <summary>
    /// Schatting van de POD uit de dekking (coverage) met de exponentiële detectiecurve:
    /// POD = 1 − e^(−coverage). Coverage = (effectieve zoekbreedte × afgelegde afstand) / oppervlakte.
    /// </summary>
    public static double PodFromCoverage(double coverage) => 1.0 - Math.Exp(-Math.Max(0, coverage));

    /// <summary>Coverage voor een sector op basis van tracklengte en effectieve zoekbreedte.</summary>
    public static double Coverage(double effectiveSweepWidthMeters, double trackLengthMeters, double areaSquareMeters)
        => areaSquareMeters <= 0 ? 0 : effectiveSweepWidthMeters * trackLengthMeters / areaSquareMeters;

    /// <summary>POS = POA × POD: kans dat deze opdracht de vermiste vindt.</summary>
    public static double ProbabilityOfSuccess(double poa, double pod) => Clamp01(poa) * Clamp01(pod);

    /// <summary>
    /// Nieuwe POA van een sector nadat er zonder resultaat is gezocht (Bayes),
    /// genormaliseerd over alle sectoren. Invoer: (POA, cumulatieve POD) per sector.
    /// </summary>
    public static double[] UpdatedPoas(IReadOnlyList<(double Poa, double CumulativePod)> segments)
    {
        var remaining = segments.Select(s => Clamp01(s.Poa) * (1 - Clamp01(s.CumulativePod))).ToArray();
        double total = remaining.Sum();
        return total <= 0 ? remaining : remaining.Select(r => r / total).ToArray();
    }

    private static double Clamp01(double v) => Math.Clamp(v, 0.0, 1.0);
}
