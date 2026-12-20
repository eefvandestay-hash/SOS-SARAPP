namespace Spoor.App.Services;

/// <summary>
/// Wie gebruikt dit toestel, bij welke actie en welke server. Het token staat in SecureStorage
/// (Android Keystore / iOS Keychain), de rest in Preferences.
/// </summary>
public sealed class AppSession
{
    private const string DeviceIdKey = "spoor.device_id";
    private const string MemberIdKey = "spoor.member_id";
    private const string OperationIdKey = "spoor.operation_id";
    private const string ServerUrlKey = "spoor.server_url";
    private const string DisplayNameKey = "spoor.display_name";
    private const string CallsignKey = "spoor.callsign";
    private const string OperationTitleKey = "spoor.operation_title";
    private const string DemoModeKey = "spoor.demo_mode";
    private const string TokenKey = "spoor.token";

    private string? _token;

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

    public string ServerUrl
    {
        get => Preferences.Default.Get(ServerUrlKey, "");
        set => Preferences.Default.Set(ServerUrlKey, value.Trim());
    }

    public string DisplayName
    {
        get => Preferences.Default.Get(DisplayNameKey, "");
        set => Preferences.Default.Set(DisplayNameKey, value.Trim());
    }

    public string Callsign
    {
        get => Preferences.Default.Get(CallsignKey, "");
        set => Preferences.Default.Set(CallsignKey, value.Trim());
    }

    public string OperationTitle
    {
        get => Preferences.Default.Get(OperationTitleKey, "");
        set => Preferences.Default.Set(OperationTitleKey, value);
    }

    /// <summary>Oefenen zonder server (demodata op de telefoon).</summary>
    public bool DemoMode
    {
        get => Preferences.Default.Get(DemoModeKey, false);
        set => Preferences.Default.Set(DemoModeKey, value);
    }

    public bool IsJoined => !DemoMode && ActiveOperationId is not null && !string.IsNullOrEmpty(ServerUrl) && HasToken;

    public bool HasToken => !string.IsNullOrEmpty(Token);

    /// <summary>Token uit de beveiligde opslag; eerst <see cref="LoadAsync"/> aanroepen.</summary>
    public string? Token => _token;

    private bool _loaded;

    /// <summary>Token één keer inlezen bij het opstarten (asynchroon, nooit blokkerend op de UI-thread).</summary>
    public async Task LoadAsync()
    {
        if (_loaded) return;
        try { _token = await SecureStorage.Default.GetAsync(TokenKey); }
        catch (Exception) { _token = null; }
        _loaded = true;
    }

    public async Task SetTokenAsync(string? token)
    {
        _token = token;
        try
        {
            if (token is null) SecureStorage.Default.Remove(TokenKey);
            else await SecureStorage.Default.SetAsync(TokenKey, token);
        }
        catch (Exception)
        {
            // Sommige toestellen zonder vergrendelscherm: token blijft dan alleen in het geheugen.
        }
    }

    public async Task SignOutAsync()
    {
        await SetTokenAsync(null);
        ActiveOperationId = null;
        OperationTitle = "";
        DemoMode = false;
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
