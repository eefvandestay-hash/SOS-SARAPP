using System.Reflection;
using Spoor.Core.Common;
using Spoor.Core.Domain;

namespace Spoor.Core.Sync;

/// <summary>Alle synchroniseerbare typen met hun naam (op de lijn), beleid en volgorde.</summary>
public static class EntityRegistry
{
    public sealed record Registration(string Name, Type Type, ConflictPolicy Policy, int Order, bool IsSensitive);

    private static readonly Registration[] All =
        new[]
        {
            typeof(Member), typeof(Device), typeof(Operation), typeof(MissingPerson), typeof(KeyLocation),
            typeof(Segment), typeof(Team), typeof(TeamMembership), typeof(Assignment),
            typeof(Track), typeof(Clue), typeof(CheckPoint), typeof(Attachment), typeof(LogEntry),
        }
        .Select(t =>
        {
            var policy = t.GetCustomAttribute<SyncPolicyAttribute>()
                ?? throw new InvalidOperationException($"{t.Name} mist [SyncPolicy].");
            return new Registration(t.Name, t, policy.Policy, policy.Order,
                t.GetCustomAttribute<SensitiveAttribute>() is not null);
        })
        .OrderBy(r => r.Order)
        .ToArray();

    private static readonly Dictionary<string, Registration> ByName = All.ToDictionary(r => r.Name);
    private static readonly Dictionary<Type, Registration> ByType = All.ToDictionary(r => r.Type);

    public static IReadOnlyList<Registration> Registrations => All;

    public static Registration Get(string name) =>
        ByName.TryGetValue(name, out var r) ? r : throw new KeyNotFoundException($"Onbekend type '{name}'.");

    public static Registration Get(Type type) =>
        ByType.TryGetValue(type, out var r) ? r : throw new KeyNotFoundException($"Type {type.Name} is niet geregistreerd.");

    public static Registration Get<T>() where T : Entity => Get(typeof(T));
}
