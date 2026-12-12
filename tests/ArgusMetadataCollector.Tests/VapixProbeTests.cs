using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using RMTecnologia.ArgusMetadataCollector.Core.Vapix;
using RMTecnologia.ArgusMetadataCollector.Tests.Fakes;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class VapixProbeTests
{
    private static VapixProbe Probe(bool allowBasic = false) => new(
        Options.Create(new CaptureSettings { ConnectTimeoutSeconds = 3, ResponseTimeoutSeconds = 5, AllowBasicAuthentication = allowBasic }),
        NullLogger<VapixProbe>.Instance);

    private static Camera Camera(int port, string? pem = null, bool ignore = false) => new()
    {
        Id = 1, Name = "Doca", Host = "127.0.0.1", HttpsPort = port, TrustedCertificatePem = pem, IgnoreCertificateValidation = ignore
    };

    [Fact]
    public async Task Self_signed_certificate_is_rejected_by_default_and_nothing_else_is_marked_ok()
    {
        using var cert = TestCertificates.CreateServer(ip: IPAddress.Loopback);
        await using var camera = await FakeAxisHttpsCamera.StartAsync(cert);

        var result = await Probe().ProbeAsync(Camera(camera.Port), FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);

        Assert.Equal(TestStepStatus.Ok, result.Network);
        Assert.Equal(TestStepStatus.Failed, result.Certificate);
        Assert.Equal(TestStepStatus.NotTested, result.Authentication);
        Assert.Equal(TestStepStatus.NotTested, result.Api);
        Assert.Equal(0, camera.DigestAttempts);
        Assert.StartsWith("Certificado rejeitado", result.Message);
        Assert.NotNull(result.PresentedCertificate);
        Assert.Contains("IP:127.0.0.1", result.PresentedCertificate!.SubjectAlternativeNames);
        Assert.NotEmpty(result.PresentedCertificate.ValidationErrors);
        Assert.DoesNotContain(FakeAxisHttpsCamera.Password, result.Message);
    }

    [Fact]
    public async Task Pinned_certificate_passes_and_digest_authentication_lists_apis()
    {
        using var cert = TestCertificates.CreateServer(ip: IPAddress.Loopback);
        await using var camera = await FakeAxisHttpsCamera.StartAsync(cert);
        var first = await Probe().ProbeAsync(Camera(camera.Port), null, null);

        var result = await Probe().ProbeAsync(Camera(camera.Port, first.PresentedCertificate!.Pem), FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);

        Assert.Equal(TestStepStatus.Ok, result.Certificate);
        Assert.Equal(TestStepStatus.Ok, result.Authentication);
        Assert.Equal(TestStepStatus.Ok, result.Api);
        Assert.Empty(result.PresentedCertificate!.ValidationErrors);
        Assert.Equal("AXIS P3285-LVE Dome Camera", result.Model);
        Assert.Equal("11.11.73", result.Firmware);
        Assert.Contains("object-analytics 1.6", result.Apis);
    }

    [Fact]
    public async Task Wrong_password_fails_only_authentication()
    {
        using var cert = TestCertificates.CreateServer(ip: IPAddress.Loopback);
        await using var camera = await FakeAxisHttpsCamera.StartAsync(cert);
        var pem = (await Probe().ProbeAsync(Camera(camera.Port), null, null)).PresentedCertificate!.Pem;

        var result = await Probe().ProbeAsync(Camera(camera.Port, pem), FakeAxisHttpsCamera.UserName, "errada");

        Assert.Equal(TestStepStatus.Ok, result.Network);
        Assert.Equal(TestStepStatus.Ok, result.Certificate);
        Assert.Equal(TestStepStatus.Failed, result.Authentication);
        Assert.Equal(TestStepStatus.NotTested, result.Api);
    }

    [Fact]
    public async Task Trusted_authority_requires_matching_name_but_pinned_leaf_does_not()
    {
        using var ca = TestCertificates.CreateAuthority();
        using var good = TestCertificates.CreateServer(ca, ip: IPAddress.Loopback);
        using var wrongName = TestCertificates.CreateServer(ca, dns: "outra-camera.local");
        var caPem = ca.ExportCertificatePem();

        await using (var camera = await FakeAxisHttpsCamera.StartAsync(good))
            Assert.Equal(TestStepStatus.Ok, (await Probe().ProbeAsync(Camera(camera.Port, caPem), null, null)).Certificate);

        await using (var camera = await FakeAxisHttpsCamera.StartAsync(wrongName))
        {
            var byCa = await Probe().ProbeAsync(Camera(camera.Port, caPem), null, null);
            Assert.Equal(TestStepStatus.Failed, byCa.Certificate);
            Assert.Contains(byCa.PresentedCertificate!.ValidationErrors, e => e.Contains("nome/IP"));

            var pinned = await Probe().ProbeAsync(Camera(camera.Port, wrongName.ExportCertificatePem()), null, null);
            Assert.Equal(TestStepStatus.Ok, pinned.Certificate);
        }
    }

    [Fact]
    public async Task Ignored_validation_is_reported_as_ignored_with_errors_kept()
    {
        using var cert = TestCertificates.CreateServer(ip: IPAddress.Loopback);
        await using var camera = await FakeAxisHttpsCamera.StartAsync(cert);

        var result = await Probe().ProbeAsync(Camera(camera.Port, ignore: true), FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);

        Assert.Equal(TestStepStatus.Ignored, result.Certificate);
        Assert.Equal(TestStepStatus.Ok, result.Authentication);
        Assert.NotEmpty(result.PresentedCertificate!.ValidationErrors);
        Assert.Contains("IGNORADA", result.Message);
    }

    [Fact]
    public async Task Missing_api_and_basic_only_camera_are_distinguished()
    {
        using var cert = TestCertificates.CreateServer(ip: IPAddress.Loopback);
        await using (var noApi = await FakeAxisHttpsCamera.StartAsync(cert, apiDiscoverySupported: false))
        {
            var result = await Probe().ProbeAsync(Camera(noApi.Port, ignore: true), FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);
            Assert.Equal(TestStepStatus.Failed, result.Api);
            Assert.StartsWith("API não suportada", result.Message);
        }

        await using (var basicOnly = await FakeAxisHttpsCamera.StartAsync(cert, digest: false))
        {
            var result = await Probe().ProbeAsync(Camera(basicOnly.Port, ignore: true), FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);
            Assert.Equal(TestStepStatus.Failed, result.Authentication);
            Assert.Contains("apenas Basic e o certificado apresentado não foi validado", result.Message);
            Assert.Equal(0, basicOnly.BasicAttempts);

            basicOnly.AnonymousApiDiscovery = true;
            var anonymous = await Probe().ProbeAsync(Camera(basicOnly.Port, ignore: true), FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);
            Assert.Equal(TestStepStatus.NotTested, anonymous.Authentication);
            Assert.Equal(TestStepStatus.Ok, anonymous.Api);
            Assert.Contains("sem pedir autenticação", anonymous.Message);
        }
    }

    [Fact]
    public async Task Basic_only_camera_authenticates_when_certificate_is_validated()
    {
        using var cert = TestCertificates.CreateServer(ip: IPAddress.Loopback);
        await using var camera = await FakeAxisHttpsCamera.StartAsync(cert, digest: false);

        var result = await Probe().ProbeAsync(Camera(camera.Port, cert.ExportCertificatePem()), FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);

        Assert.Equal(TestStepStatus.Ok, result.Certificate);
        Assert.Equal(TestStepStatus.Ok, result.Authentication);
        Assert.Equal(1, camera.BasicAttempts);

        var pinnedWithIgnore = await Probe().ProbeAsync(Camera(camera.Port, cert.ExportCertificatePem(), ignore: true), FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);
        Assert.Equal(TestStepStatus.Ok, pinnedWithIgnore.Certificate);
        Assert.Equal(TestStepStatus.Ok, pinnedWithIgnore.Authentication);
        Assert.Equal(2, camera.BasicAttempts);

        var wrong = await Probe().ProbeAsync(Camera(camera.Port, cert.ExportCertificatePem()), FakeAxisHttpsCamera.UserName, "errada");
        Assert.Equal(TestStepStatus.Failed, wrong.Authentication);
        Assert.Contains("Credencial recusada", wrong.Message);
        Assert.Contains("Basic", wrong.Message);
    }

    [Fact]
    public async Task Closed_port_fails_network_without_certificate_result()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var result = await Probe().ProbeAsync(Camera(port), FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);

        Assert.Equal(TestStepStatus.Failed, result.Network);
        Assert.Equal(TestStepStatus.NotTested, result.Certificate);
        Assert.Null(result.PresentedCertificate);
    }

    [Fact]
    public void Released_basic_password_locks_out_unvalidated_certificates()
    {
        using var trusted = TestCertificates.CreateServer(ip: IPAddress.Loopback);
        using var other = TestCertificates.CreateServer(ip: IPAddress.Loopback);
        var validator = new CertificateValidator(Camera(443, trusted.ExportCertificatePem(), ignore: true));
        var credentials = new GuardedCredentials(new NetworkCredential("root", "x"), validator, allowUnvalidatedBasic: false);
        var uri = new Uri("https://127.0.0.1/");
        const System.Net.Security.SslPolicyErrors untrusted = System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors;

        Assert.True(validator.Validate(this, other, null, untrusted));
        Assert.Equal(TestStepStatus.Ignored, validator.Status);
        Assert.Null(credentials.GetCredential(uri, "Basic"));
        Assert.NotNull(credentials.GetCredential(uri, "Digest"));

        Assert.True(validator.Validate(this, trusted, null, untrusted));
        Assert.Equal(TestStepStatus.Ok, validator.Status);
        Assert.NotNull(credentials.GetCredential(uri, "Basic"));

        Assert.False(validator.Validate(this, other, null, untrusted));
        Assert.Equal(TestStepStatus.Failed, validator.Status);
        Assert.Null(credentials.GetCredential(uri, "Basic"));
    }
}
