using System.Net;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Events;
using RMTecnologia.ArgusMetadataCollector.Core.Parsing;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using RMTecnologia.ArgusMetadataCollector.Tests.Fakes;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class EventDiscoveryTests
{
    internal const string EventInstances = """
        <?xml version="1.0" encoding="UTF-8"?>
        <SOAP-ENV:Envelope xmlns:SOAP-ENV="http://www.w3.org/2003/05/soap-envelope"
            xmlns:wstop="http://docs.oasis-open.org/wsn/t-1" xmlns:aev="http://www.axis.com/vapix/ws/event1"
            xmlns:tns1="http://www.onvif.org/ver10/topics" xmlns:tnsaxis="http://www.axis.com/2009/event/topics">
          <SOAP-ENV:Body>
            <aev:GetEventInstancesResponse>
              <wstop:TopicSet>
                <tns1:Device>
                  <tnsaxis:IO>
                    <VirtualInput wstop:topic="true" aev:NiceName="Virtual input">
                      <aev:MessageInstance aev:isProperty="true">
                        <aev:SourceInstance>
                          <aev:SimpleItemInstance Type="xsd:int" Name="port">
                            <aev:Value>1</aev:Value><aev:Value>2</aev:Value>
                          </aev:SimpleItemInstance>
                        </aev:SourceInstance>
                        <aev:DataInstance>
                          <aev:SimpleItemInstance Type="xsd:boolean" Name="active" isPropertyState="true" aev:NiceName="Active"/>
                        </aev:DataInstance>
                      </aev:MessageInstance>
                    </VirtualInput>
                  </tnsaxis:IO>
                </tns1:Device>
                <tnsaxis:CameraApplicationPlatform>
                  <ObjectAnalytics aev:NiceName="Object Analytics">
                    <Device1Scenario1 wstop:topic="true" aev:NiceName="Object Analytics: Verde Fixo">
                      <aev:MessageInstance aev:isProperty="true">
                        <aev:DataInstance>
                          <aev:SimpleItemInstance Type="xsd:boolean" Name="active" isPropertyState="true"/>
                        </aev:DataInstance>
                      </aev:MessageInstance>
                    </Device1Scenario1>
                    <Device1Scenario1EventInterval wstop:topic="true">
                      <aev:MessageInstance>
                        <aev:DataInstance>
                          <aev:SimpleItemInstance Type="xsd:int" Name="maxTruck"/>
                        </aev:DataInstance>
                      </aev:MessageInstance>
                    </Device1Scenario1EventInterval>
                  </ObjectAnalytics>
                </tnsaxis:CameraApplicationPlatform>
              </wstop:TopicSet>
            </aev:GetEventInstancesResponse>
          </SOAP-ENV:Body>
        </SOAP-ENV:Envelope>
        """;

    [Fact]
    public void Parser_reads_declared_topics_with_items_and_filter_expression()
    {
        var declarations = EventDeclarationParser.Parse(Samples.Utf8(EventInstances));

        Assert.Equal(3, declarations.Count);
        var io = declarations.Single(d => d.Topic == "tns1:Device/tnsaxis:IO/VirtualInput");
        Assert.Equal("onvif:Device/axis:IO/VirtualInput", io.FilterExpression);
        Assert.True(io.IsProperty);
        Assert.Equal(new[] { "1", "2" }, io.Source.Single().Values.Select(v => v.Value));
        Assert.True(io.Data.Single().IsPropertyState);

        var interval = declarations.Single(d => d.Topic.EndsWith("Device1Scenario1EventInterval"));
        Assert.False(interval.IsProperty);
        Assert.Null(interval.NiceName);
        Assert.DoesNotContain(declarations, d => d.Topic.EndsWith("/ObjectAnalytics"));
    }

    [Fact]
    public void Parser_rejects_dtd_and_reports_soap_fault()
    {
        var dtd = "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><x>&e;</x>";
        Assert.Throws<MetadataParseException>(() => EventDeclarationParser.Parse(Samples.Utf8(dtd)));

        var fault = """<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><s:Fault><s:Reason><s:Text>Action not supported</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>""";
        var ex = Assert.Throws<MetadataParseException>(() => EventDeclarationParser.Parse(Samples.Utf8(fault)));
        Assert.Contains("Action not supported", ex.Message);
    }

    [Theory]
    [InlineData("tnsaxis:CameraApplicationPlatform/ObjectAnalytics//.", "axis:CameraApplicationPlatform/ObjectAnalytics//.")]
    [InlineData("tns1:Device/tnsaxis:IO/VirtualInput", "onvif:Device/axis:IO/VirtualInput")]
    [InlineData(" onvif:Device//. | axis:CameraApplicationPlatform//. ", "onvif:Device//.|axis:CameraApplicationPlatform//.")]
    public void Filters_are_converted_to_eventtopic_syntax(string input, string expected) =>
        Assert.Equal(expected, EventTopicFilter.Normalize(input));

    [Theory]
    [InlineData("Device/IO")]
    [InlineData("foo:Device")]
    [InlineData("axis:A//B")]
    [InlineData("axis:A b")]
    [InlineData("axis:A&event=off")]
    public void Invalid_filters_are_rejected(string input) =>
        Assert.Throws<ArgumentException>(() => EventTopicFilter.Normalize(input));

    [Fact]
    public void Subtree_and_exact_filters_match_declared_topics()
    {
        const string topic = "tnsaxis:CameraApplicationPlatform/ObjectAnalytics/Device1Scenario1";
        Assert.True(EventTopicFilter.Matches("axis:CameraApplicationPlatform/ObjectAnalytics//.", topic));
        Assert.True(EventTopicFilter.Matches("axis:CameraApplicationPlatform/ObjectAnalytics/Device1Scenario1", topic));
        Assert.False(EventTopicFilter.Matches("axis:CameraApplicationPlatform/ObjectAnalytics", topic));
        Assert.False(EventTopicFilter.Matches("axis:CameraApplicationPlatform/ObjectAnalytics/Device1Scenario1EventInterval", topic));
    }

    private static async Task<(TestDatabase Db, FakeAxisHttpsCamera Camera, int CameraId)> SetupAsync(bool trustCertificate = true, bool digest = true)
    {
        var cert = TestCertificates.CreateServer(ip: IPAddress.Loopback);
        var fake = await FakeAxisHttpsCamera.StartAsync(cert, digest: digest);
        var db = await TestDatabase.CreateAsync();
        await using var scope = db.Scope();
        var cameras = scope.ServiceProvider.GetRequiredService<ICameraService>();
        var camera = await cameras.CreateAsync("Doca", "127.0.0.1", 554, fake.Port);
        if (trustCertificate)
            await cameras.ConfigureTlsAsync(camera.Id, cert.ExportCertificatePem(), false, false);
        await scope.ServiceProvider.GetRequiredService<ICredentialStore>().SetAsync(camera.Id, FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);
        return (db, fake, camera.Id);
    }

    [Fact]
    public async Task Basic_only_camera_is_discovered_only_with_validated_certificate()
    {
        var (db, fake, cameraId) = await SetupAsync(digest: false);
        await using var _db = db;
        await using var _fake = fake;
        fake.EventInstancesXml = EventInstances;
        await using var scope = db.Scope();
        var discovery = scope.ServiceProvider.GetRequiredService<IEventDiscoveryService>();

        Assert.Equal(DiscoveryOutcome.Ok, (await discovery.DiscoverAsync(cameraId)).Outcome);
        Assert.Contains("GetEventInstances", fake.LastSoapContentType);

        var cameras = scope.ServiceProvider.GetRequiredService<ICameraService>();
        await cameras.ConfigureTlsAsync(cameraId, null, false, true);
        Assert.Equal(DiscoveryOutcome.Ok, (await discovery.DiscoverAsync(cameraId)).Outcome);

        await cameras.ConfigureTlsAsync(cameraId, null, true, true);
        var attempts = fake.BasicAttempts;
        var refused = await discovery.DiscoverAsync(cameraId);
        Assert.Equal(DiscoveryOutcome.AuthenticationFailure, refused.Outcome);
        Assert.Contains("certificado apresentado não foi validado", refused.Message);
        Assert.Equal(attempts, fake.BasicAttempts);
    }

    [Fact]
    public async Task Discovery_stores_original_response_and_versions_only_on_change()
    {
        var (db, fake, cameraId) = await SetupAsync();
        await using var _db = db;
        await using var _fake = fake;
        fake.EventInstancesXml = EventInstances;

        await using var scope = db.Scope();
        var discovery = scope.ServiceProvider.GetRequiredService<IEventDiscoveryService>();

        var first = await discovery.DiscoverAsync(cameraId);
        Assert.Equal(DiscoveryOutcome.Ok, first.Outcome);
        Assert.True(first.IsNewVersion);
        Assert.Equal(3, first.Declarations!.Declarations.Count);
        Assert.Contains("GetEventInstances", fake.LastSoapContentType);
        Assert.Contains("application/soap+xml", fake.LastSoapContentType);

        var second = await discovery.DiscoverAsync(cameraId);
        Assert.False(second.IsNewVersion);
        Assert.Equal(first.Declarations.SnapshotId, second.Declarations!.SnapshotId);

        fake.EventInstancesXml = EventInstances.Replace("Virtual input", "Entrada virtual");
        var third = await discovery.DiscoverAsync(cameraId);
        Assert.True(third.IsNewVersion);

        var stored = scope.ServiceProvider.GetRequiredService<CollectorDbContext>().EventDeclarationSnapshots.OrderBy(x => x.Id).ToList();
        Assert.Equal(2, stored.Count);
        Assert.Equal(Samples.Utf8(EventInstances), stored[0].RawResponse);
    }

    [Fact]
    public async Task Discovery_failures_are_classified_and_keep_previous_declarations()
    {
        var (db, fake, cameraId) = await SetupAsync(trustCertificate: false);
        await using var _db = db;
        await using var _fake = fake;
        fake.EventInstancesXml = EventInstances;
        await using var scope = db.Scope();
        var discovery = scope.ServiceProvider.GetRequiredService<IEventDiscoveryService>();
        var cameras = scope.ServiceProvider.GetRequiredService<ICameraService>();

        Assert.Equal(DiscoveryOutcome.CertificateRejected, (await discovery.DiscoverAsync(cameraId)).Outcome);

        await cameras.ConfigureTlsAsync(cameraId, null, false, true);
        Assert.Equal(DiscoveryOutcome.Ok, (await discovery.DiscoverAsync(cameraId)).Outcome);

        fake.EventInstancesXml = null;
        Assert.Equal(DiscoveryOutcome.ApiNotSupported, (await discovery.DiscoverAsync(cameraId)).Outcome);

        fake.EventInstancesXml = "<isto não é xml";
        Assert.Equal(DiscoveryOutcome.InvalidResponse, (await discovery.DiscoverAsync(cameraId)).Outcome);

        await scope.ServiceProvider.GetRequiredService<ICredentialStore>().SetAsync(cameraId, FakeAxisHttpsCamera.UserName, "errada");
        fake.EventInstancesXml = EventInstances;
        var denied = await discovery.DiscoverAsync(cameraId);
        Assert.Equal(DiscoveryOutcome.AuthenticationFailure, denied.Outcome);
        Assert.Contains("Esquemas oferecidos: Digest (MD5)", denied.Message);
        Assert.DoesNotContain("errada", denied.Message);

        Assert.Equal(3, (await discovery.GetLatestAsync(cameraId))!.Declarations.Count);
    }

    [Fact]
    public async Task Filter_check_reports_unmatched_and_invalid_filters()
    {
        var (db, fake, cameraId) = await SetupAsync();
        await using var _db = db;
        await using var _fake = fake;
        fake.EventInstancesXml = EventInstances;
        await using var scope = db.Scope();
        var discovery = scope.ServiceProvider.GetRequiredService<IEventDiscoveryService>();

        var before = await discovery.CheckFiltersAsync(cameraId, new[] { "tnsaxis:CameraApplicationPlatform/ObjectAnalytics//." });
        Assert.Null(before.SnapshotId);
        Assert.Equal("axis:CameraApplicationPlatform/ObjectAnalytics//.", before.Filters.Single().Normalized);

        await discovery.DiscoverAsync(cameraId);
        var check = await discovery.CheckFiltersAsync(cameraId, new[]
        {
            "tnsaxis:CameraApplicationPlatform/ObjectAnalytics//.",
            "onvif:VideoAnalytics/axis:MotionDetection//.",
            "Device/IO"
        });

        Assert.NotNull(check.SnapshotId);
        Assert.Equal(2, check.Filters[0].MatchedTopics.Count);
        Assert.Empty(check.Filters[1].MatchedTopics);
        Assert.Null(check.Filters[1].Error);
        Assert.NotNull(check.Filters[2].Error);
    }
}
