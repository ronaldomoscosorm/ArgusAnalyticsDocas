using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Parsing;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

internal static class Samples
{
    public static string PathOf(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "samples", fileName);
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException($"Amostra {fileName} não encontrada em samples/.");
    }

    public static byte[] Read(string fileName) => File.ReadAllBytes(PathOf(fileName));

    public static OnvifMetadataParser Parser() => new(Options.Create(new ParserSettings()));

    public static byte[] Utf8(string xml) => Encoding.UTF8.GetBytes(xml);

    /// <summary>Envolve notificações em um MetadataStream com prefixos escolhidos pelo teste.</summary>
    public static string Stream(params string[] notifications) =>
        "<tt:MetadataStream xmlns:tt=\"http://www.onvif.org/ver10/schema\">" + string.Concat(notifications) + "</tt:MetadataStream>";

    public static string Notification(string topic, string messageAttributes, string body,
        string topicNs = "xmlns:tns1=\"http://www.onvif.org/ver10/topics\" xmlns:tnsaxis=\"http://www.axis.com/2009/event/topics\"") =>
        $"<tt:Event><wsnt:NotificationMessage {topicNs} xmlns:wsnt=\"http://docs.oasis-open.org/wsn/b-2\" xmlns:wsa5=\"http://www.w3.org/2005/08/addressing\">" +
        $"<wsnt:Topic Dialect=\"http://docs.oasis-open.org/wsn/t-1/TopicExpression/Simple\">{topic}</wsnt:Topic>" +
        "<wsnt:ProducerReference><wsa5:Address>uri://test/ProducerReference</wsa5:Address></wsnt:ProducerReference>" +
        $"<wsnt:Message><tt:Message {messageAttributes}>{body}</tt:Message></wsnt:Message></wsnt:NotificationMessage></tt:Event>";
}

/// <summary>Banco SQLite temporário com migrações reais aplicadas.</summary>
internal sealed class TestDatabase : IAsyncDisposable
{
    private readonly string _directory;

    private TestDatabase(string directory, ServiceProvider provider)
    {
        _directory = directory;
        Provider = provider;
    }

    public ServiceProvider Provider { get; }

    public static async Task<TestDatabase> CreateAsync(IDictionary<string, string?>? settings = null, Action<IServiceCollection>? configure = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "argus-tests-" + Guid.NewGuid().ToString("N"));
        var values = new Dictionary<string, string?> { ["Storage:DatabasePath"] = "collector.db" };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
            values[key] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCollectorCore(configuration, directory);
        services.AddSingleton<Core.Security.ISecretProtector, XorSecretProtector>();
        configure?.Invoke(services);
        var provider = services.BuildServiceProvider();

        await using (var scope = provider.CreateAsyncScope())
            await CollectorDatabase.InitializeAsync(scope.ServiceProvider.GetRequiredService<CollectorDbContext>());

        return new TestDatabase(directory, provider);
    }

    public AsyncServiceScope Scope() => Provider.CreateAsyncScope();

    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }
}

/// <summary>Protetor de teste: altera os bytes para provar que a senha não é gravada em claro.</summary>
internal sealed class XorSecretProtector : Core.Security.ISecretProtector
{
    public byte[] Protect(byte[] plaintext) => plaintext.Select(b => (byte)(b ^ 0x5A)).ToArray();
    public byte[] Unprotect(byte[] protectedData) => Protect(protectedData);
}
