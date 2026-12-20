using Spoor.Core.Sync;

namespace Spoor.App.Services;

/// <summary>
/// Vangt aanmeldlinks op (spoor://join?… vanaf de QR-pagina). Statische instantie, omdat Android/iOS
/// de link al kunnen afleveren voordat de schermen bestaan; de app pakt hem op zodra hij kan.
/// </summary>
public sealed class DeepLinkService
{
    public static DeepLinkService Instance { get; } = new();

    private JoinLink? _pending;

    /// <summary>Er staat een aanmeldlink klaar die nog niet verwerkt is.</summary>
    public bool HasPending => _pending is not null;

    /// <summary>Nieuwe link binnen (op de UI-thread).</summary>
    public event EventHandler? JoinLinkReceived;

    public void Handle(string? uri)
    {
        if (!JoinLink.TryParse(uri, out var link)) return;
        _pending = link;
        MainThread.BeginInvokeOnMainThread(() => JoinLinkReceived?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>Link ophalen en als verwerkt markeren.</summary>
    public JoinLink? Take()
    {
        var link = _pending;
        _pending = null;
        return link;
    }
}
