using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Spoor.App.Data;
using Spoor.App.Services;
using Spoor.Core.Sync;

namespace Spoor.App.ViewModels;

/// <summary>Aanmelden bij een zoekactie met de 6-cijferige code van de zoekleider.</summary>
public partial class JoinViewModel(
    AppSession session,
    SyncEngine sync,
    LocalDatabase database,
    EntityStore store,
    DeepLinkService deepLinks) : ObservableObject
{
    [ObservableProperty] private string infoText = "";
    [ObservableProperty] private bool hasInfo;

    [ObservableProperty] private string serverUrl = "";
    [ObservableProperty] private string code = "";
    [ObservableProperty] private string displayName = "";
    [ObservableProperty] private string callsign = "";
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private string errorText = "";
    [ObservableProperty] private bool hasError;

    public void Load()
    {
        ServerUrl = string.IsNullOrEmpty(session.ServerUrl) ? "https://" : session.ServerUrl;
        DisplayName = session.DisplayName;
        Callsign = session.Callsign;
        Code = "";
        ShowError("");
        InfoText = "";
        HasInfo = false;
        _ = ApplyPendingLinkAsync();
    }

    /// <summary>QR-code gescand: serveradres en code invullen, en direct aanmelden als de naam al bekend is.</summary>
    public async Task ApplyPendingLinkAsync()
    {
        if (deepLinks.Take() is not { } link) return;
        ServerUrl = link.ServerUrl;
        Code = link.Code;
        InfoText = "Gegevens uit de QR-code ingevuld.";
        HasInfo = true;
        if (!string.IsNullOrWhiteSpace(DisplayName)) await JoinAsync();
    }

    [RelayCommand]
    private async Task JoinAsync()
    {
        if (IsBusy) return;

        string url = ServerUrl.Trim();
        string digits = new(Code.Where(char.IsDigit).ToArray());
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
        {
            ShowError("Vul het serveradres in, bijv. https://spoor.sosdroneteam.nl");
            return;
        }
        if (digits.Length != 6)
        {
            ShowError("De aanmeldcode heeft 6 cijfers.");
            return;
        }
        if (string.IsNullOrWhiteSpace(DisplayName))
        {
            ShowError("Vul je naam in.");
            return;
        }

        try
        {
            IsBusy = true;
            ShowError("");

            var response = await SyncEngine.JoinAsync(url, new JoinRequest(
                digits, DisplayName.Trim(), string.IsNullOrWhiteSpace(Callsign) ? null : Callsign.Trim(),
                session.DeviceId, DeviceInfo.Current.Platform.ToString(), session.AppVersion));

            if (response is null)
            {
                ShowError("Onbekende of verlopen code. Vraag de zoekleider om de actuele code.");
                return;
            }

            // Andere actie dan hiervoor: lokale gegevens van de vorige actie (of demo) opruimen.
            if (session.ActiveOperationId != response.OperationId)
            {
                int pending = await store.CountPendingAsync();
                if (pending > 0 && !session.DemoMode)
                {
                    bool ok = await Shell.Current.DisplayAlertAsync("Niet-verzonden gegevens",
                        $"Er staan nog {pending} wijzigingen van de vorige actie op deze telefoon die niet verstuurd zijn. Doorgaan wist die.",
                        "Doorgaan", "Annuleren");
                    if (!ok) return;
                }
                await database.ResetAsync();
                try { Directory.Delete(MediaStore.Root, recursive: true); } catch (Exception) { }
            }

            session.ServerUrl = url.TrimEnd('/');
            session.DisplayName = DisplayName;
            session.Callsign = Callsign;
            session.MemberId = response.MemberId;
            session.ActiveOperationId = response.OperationId;
            session.OperationTitle = $"{response.OperationCode} · {response.OperationName}";
            session.DemoMode = false;
            await session.SetTokenAsync(response.Token);

            sync.Stop();
            sync.Start();
            await sync.SyncNowAsync();

            await Shell.Current.GoToAsync("..");
        }
        catch (HttpRequestException)
        {
            ShowError("Server niet bereikbaar. Controleer het adres en je internetverbinding.");
        }
        catch (TaskCanceledException)
        {
            ShowError("De server reageert niet (time-out). Probeer het opnieuw.");
        }
        catch (InvalidOperationException ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DemoAsync()
    {
        sync.Stop();
        session.DemoMode = true;
        await Shell.Current.GoToAsync("..");
    }

    private void ShowError(string text)
    {
        ErrorText = text;
        HasError = !string.IsNullOrEmpty(text);
    }
}
