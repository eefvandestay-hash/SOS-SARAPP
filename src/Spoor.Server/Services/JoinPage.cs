using System.Net;
using Spoor.Core.Sync;

namespace Spoor.Server.Services;

/// <summary>
/// De pagina achter de QR-code (https://server/j/123456). Elke telefooncamera opent een https-link;
/// deze pagina opent daarna de SPOOR-app met serveradres en code al ingevuld.
/// </summary>
public static class JoinPage
{
    public static string Render(string serverUrl, string code)
    {
        var link = new JoinLink(serverUrl, code);
        string app = WebUtility.HtmlEncode(link.ToAppUri());
        string server = WebUtility.HtmlEncode(serverUrl);
        string pretty = WebUtility.HtmlEncode(code.Length == 6 ? $"{code[..3]} {code[3..]}" : code);

        return $$"""
        <!DOCTYPE html>
        <html lang="nl">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Aanmelden bij SPOOR</title>
        <link rel="icon" href="../favicon.svg" type="image/svg+xml">
        <style>
          body { margin: 0; font: 17px/1.45 system-ui, -apple-system, "Segoe UI", Roboto, sans-serif; background: #1b1f24; color: #e8eaed; }
          main { max-width: 440px; margin: 0 auto; padding: 28px 20px; display: grid; gap: 18px; }
          h1 { margin: 0; color: #f57c00; letter-spacing: 1px; }
          .open { display: block; text-align: center; background: #f57c00; color: #fff; font-weight: 700; font-size: 20px; padding: 18px; border-radius: 14px; text-decoration: none; }
          .card { background: #262b33; border-radius: 12px; padding: 14px 16px; }
          .label { color: #9aa1ab; font-size: 13px; }
          .code { font-size: 34px; font-weight: 800; letter-spacing: 5px; }
          .server { word-break: break-all; font-weight: 600; }
          button { font: inherit; background: #39404a; color: #fff; border: 0; border-radius: 8px; padding: 6px 12px; margin-top: 6px; }
          ol { margin: 0; padding-left: 20px; color: #c8ccd2; }
        </style>
        </head>
        <body>
        <main>
          <h1>SPOOR</h1>
          <div>Je bent uitgenodigd voor een zoekactie.</div>
          <a class="open" href="{{app}}">Open in de SPOOR-app</a>
          <div class="card">
            <div class="label">Lukt openen niet? Vul dit in de app in:</div>
            <div class="label" style="margin-top:8px">Aanmeldcode</div>
            <div class="code">{{pretty}}</div>
            <div class="label" style="margin-top:8px">Serveradres</div>
            <div class="server" id="srv">{{server}}</div>
            <button type="button" onclick="navigator.clipboard && navigator.clipboard.writeText(document.getElementById('srv').textContent).then(() => this.textContent = 'Gekopieerd ✓')">Serveradres kopiëren</button>
          </div>
          <div class="card">
            <div class="label">Nog geen app?</div>
            <ol>
              <li>Vraag de zoekleider om de installatielink (APK voor Android).</li>
              <li>Installeer de app en scan deze QR-code daarna opnieuw.</li>
            </ol>
          </div>
        </main>
        </body>
        </html>
        """;
    }
}
