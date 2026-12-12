using System.Globalization;
using System.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Notifications;

/// <summary>Assunto e corpo HTML dos alertas. Todo texto variável é escapado.</summary>
public static class AlertEmail
{
    private static readonly Dictionary<string, string> Colors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Livre"] = "#16a34a", ["Amarelo"] = "#facc15", ["Laranja"] = "#f97316", ["Vermelho"] = "#dc2626", ["Roxo"] = "#7e22ce"
    };

    public static string Subject(DockNotification n) => n.Level == DockNotification.Released
        ? $"[{n.DockCode}] Doca liberada — permanência de {Duration(n.DurationSeconds)}{(n.ReachedLevel is null ? "" : $" ({n.ReachedLevel})")}"
        : $"[{n.DockCode}] {n.Level} — doca ocupada há {Duration(n.DurationSeconds)}";

    public static string Body(DockNotification n, string cameraName)
    {
        var released = n.Level == DockNotification.Released;
        var rows = new List<(string, string)>
        {
            ("Doca", n.DockCode),
            ("Câmera", cameraName),
            (released ? "Faixa máxima" : "Faixa", released ? n.ReachedLevel ?? "—" : n.Level),
            ("Chegada", BrazilTime.Format(n.StayStartUtc)),
            (released ? "Saída" : "Troca de faixa", BrazilTime.Format(n.TriggeredAtUtc)),
            (released ? "Permanência" : "Ocupada há", Duration(n.DurationSeconds))
        };
        var color = Colors.GetValueOrDefault(n.Level, "#64748b");
        var title = released ? "Doca liberada" : $"Doca em {n.Level}";
        return $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;color:#0f172a;max-width:560px">
              <div style="border-left:8px solid {color};padding:8px 16px;margin-bottom:16px">
                <h2 style="margin:0">{Escape(title)} — {Escape(n.DockCode)}</h2>
              </div>
              <table style="border-collapse:collapse;width:100%">
                {string.Concat(rows.Select(r => $"<tr><td style=\"padding:6px 8px;color:#64748b;border-bottom:1px solid #e2e8f0\">{Escape(r.Item1)}</td><td style=\"padding:6px 8px;border-bottom:1px solid #e2e8f0\"><b>{Escape(r.Item2)}</b></td></tr>"))}
              </table>
              <p style="color:#64748b;font-size:12px;margin-top:16px">Horários de Brasília. Permanência calculada pelo Coletor de Metadados AXIS a partir da contagem dos cenários vinculados à doca.</p>
            </div>
            """;
    }

    public static string TestBody() =>
        """
        <div style="font-family:Segoe UI,Arial,sans-serif;color:#0f172a">
          <h2>Teste de alerta</h2>
          <p>A configuração de e-mail do Coletor de Metadados AXIS está funcionando.</p>
        </div>
        """;

    /// <summary>"45 s", "22 min", "1 h 24 min".</summary>
    public static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(seconds)));
        if (t.TotalMinutes < 1)
            return $"{t.Seconds} s";
        return t.TotalHours < 1
            ? $"{t.Minutes} min"
            : $"{((int)t.TotalHours).ToString(CultureInfo.InvariantCulture)} h {t.Minutes} min";
    }

    private static string Escape(string text) => SecurityElement.Escape(text) ?? string.Empty;
}
