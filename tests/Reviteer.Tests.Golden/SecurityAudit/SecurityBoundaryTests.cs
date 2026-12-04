using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Ingestion.Features.FallbackChain;
using Reviteer.RevitBridge.Features.NamedPipeServer;
using Reviteer.Standards.Features.PdfImporter;
using Xunit;

namespace Reviteer.Tests.Golden.SecurityAudit;

public sealed class SecurityBoundaryTests
{
    [Fact]
    public void PipeAclGrantsExplicitAccessOnlyToCurrentUser()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var identity = WindowsIdentity.GetCurrent();
        var sid = Assert.IsType<SecurityIdentifier>(identity.User);
        var acl = PipeSecurityFactory.CreateCurrentUserPipeSecurity();
        Assert.True(acl.AreAccessRulesProtected);
        Assert.Equal(sid, acl.GetOwner(typeof(SecurityIdentifier)));
        var rule = Assert.Single(acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>());
        Assert.Equal(sid, rule.IdentityReference);
        Assert.False(rule.IsInherited);
        Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
        Assert.Equal(PipeAccessRights.FullControl, rule.PipeAccessRights);
    }

    [Fact]
    public void CachedTokenUsesCurrentUserDpapi()
    {
        if (!OperatingSystem.IsWindows()) return;

        var token = Guid.NewGuid().ToString();
        var protectedToken = OcrSessionTokenProtection.Protect(token);
        Assert.Equal(token, OcrSessionTokenProtection.Unprotect(protectedToken));
        Assert.Equal(token, System.Text.Encoding.UTF8.GetString(
            ProtectedData.Unprotect(protectedToken, null, DataProtectionScope.CurrentUser)));
    }

    [Fact]
    public async Task CadPathsMustStayInTheirRegisteredRootAndHaveAnAllowedExtension()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var trusted = root.CreateSubdirectory("trusted").FullName;
            var sibling = root.CreateSubdirectory("trusted-sibling").FullName;
            var valid = Path.Combine(trusted, "input.DWG");
            await File.WriteAllTextAsync(valid, "", TestContext.Current.CancellationToken);
            var guard = new TrustedPathGuard(new Dictionary<PipelineFileRole, IEnumerable<string>>
            {
                [PipelineFileRole.Cad] = [trusted]
            });

            Assert.Equal(valid, guard.Validate(valid, PipelineFileRole.Cad));
            Assert.Throws<UnauthorizedAccessException>(() => guard.Validate(Path.Combine(sibling, "input.dwg"), PipelineFileRole.Cad));
            Assert.Throws<UnauthorizedAccessException>(() => guard.Validate(Path.Combine(trusted, "..", "trusted-sibling", "input.dwg"), PipelineFileRole.Cad));
            Assert.Throws<UnauthorizedAccessException>(() => guard.Validate(Path.Combine(trusted, "input.pdf"), PipelineFileRole.Cad));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(ConverterKind.AutoCad)]
    [InlineData(ConverterKind.Oda)]
    public async Task ConverterReceivesAnIsolatedWorkspaceAndExplicitDeadline(ConverterKind kind)
    {
        var fixture = Directory.CreateTempSubdirectory();
        try
        {
            var input = Path.Combine(fixture.FullName, "source with spaces.dwg");
            await File.WriteAllTextAsync(input, "fixture", TestContext.Current.CancellationToken);
            var deadline = TimeSpan.FromSeconds(3);
            string? workspace = null;
            var chain = new LocalFallbackChain(new LocalFallbackDetector([new(kind, input)]), deadline,
                (info, timeout, _) =>
                {
                    Assert.False(info.UseShellExecute);
                    Assert.Empty(info.Arguments);
                    Assert.Equal(deadline, timeout);
                    workspace = Path.GetDirectoryName(info.WorkingDirectory);
                    Assert.NotNull(workspace);
                    Assert.NotEqual(fixture.FullName, workspace);
                    Assert.Contains(kind == ConverterKind.AutoCad
                        ? Path.Combine(info.WorkingDirectory, "input.dwg")
                        : info.WorkingDirectory, info.ArgumentList);
                    return Task.FromResult(false);
                });

            Assert.Null(await chain.TryConvertAsync<string>(input, (_, _, _) => throw new InvalidOperationException(), TestContext.Current.CancellationToken));
            Assert.NotNull(workspace);
            Assert.False(Directory.Exists(workspace));
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }
}
