namespace Spoor.App.Services;

/// <summary>
/// Wie gebruikt dit toestel en voor welke actie. Inloggen volgt met de backend;
/// tot die tijd een vast demolid zodat de rest gebouwd en getest kan worden.
/// </summary>
public sealed class AppSession
{
    private const string DeviceIdKey = "spoor.device_id";
    private const string MemberIdKey = "spoor.member_id";
    private const string OperationIdKey = "spoor.operation_id";

    public Guid DeviceId { get; } = GetOrCreate(DeviceIdKey);

    public Guid MemberId
    {
        get => GetGuid(MemberIdKey) ?? Guid.Empty;
        set => Preferences.Default.Set(MemberIdKey, value.ToString());
    }

    public Guid? ActiveOperationId
    {
        get => GetGuid(OperationIdKey);
        set
        {
            if (value is { } v) Preferences.Default.Set(OperationIdKey, v.ToString());
            else Preferences.Default.Remove(OperationIdKey);
        }
    }

    public string AppVersion => AppInfo.Current.VersionString;

    private static Guid GetOrCreate(string key)
    {
        if (GetGuid(key) is { } existing) return existing;
        var id = Spoor.Core.Common.Uuid7.NewGuid();
        Preferences.Default.Set(key, id.ToString());
        return id;
    }

    private static Guid? GetGuid(string key) =>
        Guid.TryParse(Preferences.Default.Get(key, ""), out var g) ? g : null;
}
