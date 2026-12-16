using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Services;

namespace RMTecnologia.ArgusMetadataCollector.Cli;

/// <summary>
/// Comandos administrativos executados pelo mesmo executável do serviço.
/// </summary>
/// <remarks>
/// Gravam no banco; o serviço em execução aplica as mudanças (iniciar/encerrar coleta) em poucos segundos.
/// Senhas são lidas do console sem eco e nunca aceitas por argumento.
/// </remarks>
public static class CommandLine
{
    private static readonly string[] Commands = { "camera", "session", "import", "help" };

    public static bool IsCommand(string[] args) =>
        args.Length > 0 && Commands.Contains(args[0], StringComparer.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(string[] args, IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var options = ParseOptions(args.Skip(2).ToArray());

        try
        {
            return (args[0].ToLowerInvariant(), args.Length > 1 ? args[1].ToLowerInvariant() : "") switch
            {
                ("camera", "add") => await CameraAddAsync(sp, options, cancellationToken),
                ("camera", "credential") => await CameraCredentialAsync(sp, options, cancellationToken),
                ("camera", "list") => await CameraListAsync(sp, cancellationToken),
                ("camera", "test") => await CameraTestAsync(sp, options, cancellationToken),
                ("session", "start") => await SessionStartAsync(sp, options, cancellationToken),
                ("session", "stop") => await SessionStopAsync(sp, options, cancellationToken),
                ("session", "list") => await SessionListAsync(sp, cancellationToken),
                ("import", "xml") => await ImportXmlAsync(sp, args, options, cancellationToken),
                ("import", "config") => await ImportConfigAsync(sp, args, options, cancellationToken),
                _ => Help()
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException or FileNotFoundException)
        {
            Console.Error.WriteLine($"Erro: {ex.Message}");
            return 2;
        }
    }

    private static int Help()
    {
        Console.WriteLine("""
            Uso: ArgusMetadataCollector <comando>

              camera add --name <nome> --host <ip> [--rtsp-port 554] [--https-port 443]
              camera credential --name <nome> --user <usuário>        (pede a senha)
              camera list
              camera test --name <nome>

              session start --camera <nome> (--duration 10m | --until "2026-12-11 18:00" | --continuous)
                            [--retention-days 30 | --no-retention] [--profile Operacional]
                            [--analytics] [--topic <expressão>]... [--include-xinternal]
              session stop --id <n>
              session list

              import xml <arquivo> [--camera <nome>]
              import config <arquivo> [--camera <nome>]

            Durações: 90s, 15m, 2h, 1d. --until sem fuso é interpretado em America/Sao_Paulo.
            Sem argumentos, o executável roda como serviço.
            """);
        return 1;
    }

    private static async Task<int> CameraAddAsync(IServiceProvider sp, Dictionary<string, List<string>> o, CancellationToken ct)
    {
        var camera = await sp.GetRequiredService<ICameraService>().CreateAsync(
            Required(o, "name"), Required(o, "host"),
            Int(o, "rtsp-port") ?? 554, Int(o, "https-port") ?? 443, cancellationToken: ct);
        Console.WriteLine($"Câmera {camera.Id} cadastrada: {camera.Name} ({camera.Host}, RTSP {camera.RtspPort}).");
        Console.WriteLine($"Próximo passo: camera credential --name \"{camera.Name}\" --user <usuário>");
        return 0;
    }

    private static async Task<int> CameraCredentialAsync(IServiceProvider sp, Dictionary<string, List<string>> o, CancellationToken ct)
    {
        var camera = await FindCameraAsync(sp, Required(o, "name"), ct);
        var user = Required(o, "user");
        var password = ReadPassword($"Senha de {user} em {camera.Name}: ");
        if (password.Length == 0)
            throw new ArgumentException("Senha vazia.");

        await sp.GetRequiredService<ICredentialStore>().SetAsync(camera.Id, user, password, ct);
        Console.WriteLine("Credencial gravada (cifrada).");
        return 0;
    }

    private static async Task<int> CameraListAsync(IServiceProvider sp, CancellationToken ct)
    {
        foreach (var c in await sp.GetRequiredService<ICameraService>().ListAsync(ct))
            Console.WriteLine($"{c.Id,4}  {c.Name,-25} {c.Host}:{c.RtspPort}  última comunicação: {Local(c.LastConfirmedContactUtc)}");
        return 0;
    }

    private static async Task<int> CameraTestAsync(IServiceProvider sp, Dictionary<string, List<string>> o, CancellationToken ct)
    {
        var camera = await FindCameraAsync(sp, Required(o, "name"), ct);
        var result = await sp.GetRequiredService<ICameraService>().TestRtspAsync(camera.Id, ct);

        Console.WriteLine($"URL:               {result.RtspUri}");
        Console.WriteLine($"Rede:              {Step(result.Network)}");
        Console.WriteLine($"Autenticação:      {Step(result.Authentication)}");
        Console.WriteLine($"Track metadados:   {Step(result.MetadataTrack)}");
        Console.WriteLine($"Mensagem:          {result.Message}");
        foreach (var track in result.Tracks)
            Console.WriteLine($"  track: {track}");

        var https = await sp.GetRequiredService<ICameraService>().TestHttpsAsync(camera.Id, ct);
        Console.WriteLine($"HTTPS:             {https.Url}");
        Console.WriteLine($"  Rede:            {Step(https.Network)}");
        Console.WriteLine($"  Certificado:     {Step(https.Certificate)}");
        Console.WriteLine($"  Autenticação:    {Step(https.Authentication)}");
        Console.WriteLine($"  API VAPIX:       {Step(https.Api)}");
        Console.WriteLine($"  Mensagem:        {https.Message}");
        if (https.PresentedCertificate is { } cert)
        {
            Console.WriteLine($"  Certificado:     {cert.Subject} (emissor {cert.Issuer}), válido até {Local(cert.NotAfterUtc)}");
            Console.WriteLine($"  SHA-256:         {cert.Sha256Fingerprint}");
        }
        return result.MetadataTrack == TestStepStatus.Ok ? 0 : 3;
    }

    private static async Task<int> SessionStartAsync(IServiceProvider sp, Dictionary<string, List<string>> o, CancellationToken ct)
    {
        var camera = await FindCameraAsync(sp, Required(o, "camera"), ct);

        CaptureDurationMode mode;
        TimeSpan? duration = null;
        DateTime? until = null;
        if (o.ContainsKey("duration")) { mode = CaptureDurationMode.Duration; duration = ParseDuration(Required(o, "duration")); }
        else if (o.ContainsKey("until")) { mode = CaptureDurationMode.UntilTime; until = ParseUntil(Required(o, "until")); }
        else if (o.ContainsKey("continuous")) mode = CaptureDurationMode.Continuous;
        else throw new ArgumentException("Informe --duration, --until ou --continuous.");

        int? retention = o.ContainsKey("no-retention") ? null : Int(o, "retention-days") ?? 30;

        var options = new CaptureOptions
        {
            IncludeAnalyticsPolygon = o.ContainsKey("analytics"),
            EventTopicFilters = o.TryGetValue("topic", out var topics) ? topics : new List<string>(),
            IncludeXInternalData = o.ContainsKey("include-xinternal")
        };

        Console.WriteLine("Política da coleta:");
        Console.WriteLine($"  Câmera:     {camera.Name} ({camera.Host})");
        Console.WriteLine($"  Duração:    {mode switch { CaptureDurationMode.Duration => duration!.Value.ToString(), CaptureDurationMode.UntilTime => "até " + Local(until), _ => "contínua até encerrar" }}");
        Console.WriteLine($"  Retenção:   {(retention is null ? "sem exclusão automática" : $"{retention} dias pelo horário de recebimento")}");
        Console.WriteLine($"  Tópicos:    {(options.AllTopics ? "TODOS os eventos da câmera (sem filtro)" : string.Join(" | ", options.EventTopicFilters))}");
        Console.WriteLine($"  Analytics:  {(options.IncludeAnalyticsPolygon ? "frames de cena (analytics=polygon)" : "não")}");
        Console.WriteLine($"  xinternal_data (SVG): {(options.IncludeXInternalData ? "incluído" : "EXCLUÍDO (mensagens só com SVG não são gravadas)")}");

        var session = await sp.GetRequiredService<ICaptureSessionService>().StartAsync(new StartCaptureRequest
        {
            CameraId = camera.Id,
            Profile = o.TryGetValue("profile", out var p) && p.Count > 0 ? p[0] : "Operacional",
            Options = options,
            DurationMode = mode,
            Duration = duration,
            UntilUtc = until,
            RetentionDays = retention
        }, ct);

        Console.WriteLine($"Sessão {session.Id} iniciada em {Local(session.StartedAtUtc)}; término: {(session.EndsAtUtc is null ? "manual" : Local(session.EndsAtUtc))}.");
        Console.WriteLine("O serviço precisa estar em execução para capturar.");
        return 0;
    }

    private static async Task<int> SessionStopAsync(IServiceProvider sp, Dictionary<string, List<string>> o, CancellationToken ct)
    {
        var id = Int(o, "id") ?? throw new ArgumentException("Informe --id.");
        await sp.GetRequiredService<ICaptureSessionService>().RequestStopAsync(id, ct);
        Console.WriteLine($"Encerramento da sessão {id} solicitado. Os dados coletados são mantidos.");
        return 0;
    }

    private static async Task<int> SessionListAsync(IServiceProvider sp, CancellationToken ct)
    {
        foreach (var s in await sp.GetRequiredService<ICaptureSessionService>().ListAsync(ct))
        {
            Console.WriteLine($"{s.Id,4}  {s.Camera?.Name,-20} {s.State,-11} {s.Health,-8} início {Local(s.StartedAtUtc)}  fim {Local(s.EndsAtUtc ?? s.FinishedAtUtc)}");
            Console.WriteLine($"      recebidas {s.MessagesReceived}  gravadas {s.MessagesPersisted}  eventos {s.EventsNormalized}  excluídas {s.MessagesExcluded}  perdidas {s.MessagesLost}  falhas parsing {s.ParseFailures}  reconexões {s.Reconnections}");
            if (!string.IsNullOrEmpty(s.HealthMessage)) Console.WriteLine($"      saúde: {s.HealthMessage}");
            if (!string.IsNullOrEmpty(s.StateReason)) Console.WriteLine($"      motivo: {s.StateReason}");
        }
        return 0;
    }

    private static async Task<int> ImportXmlAsync(IServiceProvider sp, string[] args, Dictionary<string, List<string>> o, CancellationToken ct)
    {
        var path = args.Length > 2 && !args[2].StartsWith("--", StringComparison.Ordinal) ? args[2] : throw new ArgumentException("Informe o arquivo.");
        int? cameraId = o.ContainsKey("camera") ? (await FindCameraAsync(sp, Required(o, "camera"), ct)).Id : null;
        await using var file = File.OpenRead(path);
        var r = await sp.GetRequiredService<IMetadataImportService>().ImportXmlAsync(path, file, cameraId, ct);
        Console.WriteLine(r.AlreadyImported ? "Arquivo já importado anteriormente." : "Arquivo importado.");
        Console.WriteLine($"Notificações: {r.Notifications}  Frames: {r.SceneFrames}  Parsing: {(r.ParseSucceeded ? "OK" : "FALHOU — " + r.ParseError)}");
        return r.ParseSucceeded ? 0 : 3;
    }

    private static async Task<int> ImportConfigAsync(IServiceProvider sp, string[] args, Dictionary<string, List<string>> o, CancellationToken ct)
    {
        var path = args.Length > 2 && !args[2].StartsWith("--", StringComparison.Ordinal) ? args[2] : throw new ArgumentException("Informe o arquivo.");
        int? cameraId = o.ContainsKey("camera") ? (await FindCameraAsync(sp, Required(o, "camera"), ct)).Id : null;
        await using var file = File.OpenRead(path);
        var r = await sp.GetRequiredService<IMetadataImportService>().ImportConfigurationAsync(path, file, cameraId, ct);
        Console.WriteLine(r.IsNewVersion ? $"Configuração gravada como versão {r.SnapshotId} (apiVersion {r.ApiVersion})." : $"Idêntica à versão {r.SnapshotId}; nada alterado.");
        return 0;
    }

    private static async Task<Camera> FindCameraAsync(IServiceProvider sp, string name, CancellationToken ct) =>
        await sp.GetRequiredService<ICameraService>().FindByNameAsync(name, ct)
            ?? throw new KeyNotFoundException($"Câmera \"{name}\" não cadastrada.");

    internal static Dictionary<string, List<string>> ParseOptions(string[] args)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
                continue;
            var key = args[i][2..];
            if (!result.TryGetValue(key, out var values))
                result[key] = values = new List<string>();
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                values.Add(args[++i]);
        }
        return result;
    }

    internal static TimeSpan ParseDuration(string text)
    {
        if (text.Length >= 2 && int.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0)
        {
            switch (char.ToLowerInvariant(text[^1]))
            {
                case 's': return TimeSpan.FromSeconds(n);
                case 'm': return TimeSpan.FromMinutes(n);
                case 'h': return TimeSpan.FromHours(n);
                case 'd': return TimeSpan.FromDays(n);
            }
        }
        throw new FormatException($"Duração inválida: {text}. Use 90s, 15m, 2h ou 1d.");
    }

    internal static DateTime ParseUntil(string text) =>
        BrazilTime.TryParseToUtc(text, out var utc) ? utc : throw new FormatException($"Horário inválido: {text}. Exemplo: \"2026-12-11 18:00\".");

    private static string Required(Dictionary<string, List<string>> o, string key) =>
        o.TryGetValue(key, out var v) && v.Count > 0 && !string.IsNullOrWhiteSpace(v[0]) ? v[0] : throw new ArgumentException($"Informe --{key}.");

    private static int? Int(Dictionary<string, List<string>> o, string key) =>
        o.TryGetValue(key, out var v) && v.Count > 0
            ? int.TryParse(v[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new FormatException($"--{key} deve ser numérico.")
            : null;

    private static string Step(TestStepStatus s) => s switch
    {
        TestStepStatus.Ok => "OK",
        TestStepStatus.Failed => "FALHOU",
        TestStepStatus.Ignored => "IGNORADO (opção desta câmera)",
        _ => "não testado"
    };

    private static string Local(DateTime? utc) => BrazilTime.Format(utc);

    private static string ReadPassword(string prompt)
    {
        Console.Write(prompt);
        if (Console.IsInputRedirected)
            return Console.ReadLine() ?? string.Empty;

        var sb = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
            if (!char.IsControl(key.KeyChar)) sb.Append(key.KeyChar);
        }
        Console.WriteLine();
        return sb.ToString();
    }
}
