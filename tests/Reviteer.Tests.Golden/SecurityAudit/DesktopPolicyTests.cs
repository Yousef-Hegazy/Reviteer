using System.Text.RegularExpressions;
using Reviteer.Desktop;
using Xunit;

namespace Reviteer.Tests.Golden.SecurityAudit;

public sealed class DesktopPolicyTests
{
    [Fact]
    public async Task ViteInjectsStrictScriptPolicyInProduction()
    {
        var config = await ReadSourceAsync("src/Reviteer.Desktop.UI/vite.config.ts");
        Assert.Contains("apply: 'build'", config, StringComparison.Ordinal);
        Assert.Contains("'http-equiv': 'Content-Security-Policy'", config, StringComparison.Ordinal);
        Assert.Contains("content: STRICT_CSP", config, StringComparison.Ordinal);
        Assert.Contains("injectTo: 'head-prepend'", config, StringComparison.Ordinal);

        var policy = Regex.Match(config, "const STRICT_CSP =\\s*\"([^\"]+)\"").Groups[1].Value;
        var directives = policy.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var name in new[] { "default-src", "script-src", "object-src" })
        {
            var directive = Assert.Single(directives, item => item.StartsWith(name + " ", StringComparison.Ordinal));
            Assert.Equal(name + (name == "object-src" ? " 'none'" : " 'self'"), directive);
        }

        Assert.DoesNotContain(directives, item => item.StartsWith("script-src-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DesktopDispatchesOffTheUiThreadAndGeometryWorkerTransfersBuffers()
    {
        var host = await ReadSourceAsync("src/Reviteer.Desktop/Program.cs");
        Assert.Contains("window.SetDevToolsEnabled(false)", host, StringComparison.Ordinal);
        Assert.Contains("navigation.Cancel = !policy.CanNavigate(navigation.Uri)", host, StringComparison.Ordinal);
        Assert.Matches(@"if \(policy\.IsApplicationPage\(message\.Uri\)\)\s*dispatcher\.EnqueueRawMessage\(message\.Message\);", host);
        Assert.Matches(@"var dispatchTask = Task\.Run\(async \(\) =>\s*\{\s*try\s*\{\s*await dispatcher\.RunAsync", host);

        var worker = await ReadSourceAsync("src/Reviteer.Desktop.UI/src/features/viewport-3d/workers/geometryWorker.ts");
        Assert.Contains("positions.buffer, batch.indices.buffer", worker, StringComparison.Ordinal);
        Assert.Contains("transfer:", worker, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseNavigationAndIpcAreRestrictedToTheApplicationPage()
    {
        var page = new Uri(Path.Combine(Path.GetTempPath(), "Reviteer app", "index.html"));
        var policy = new DesktopNavigationPolicy(page);

        Assert.True(policy.CanNavigate(page));
        Assert.True(policy.IsApplicationPage(new Uri(page.AbsoluteUri + "#workspace")));
        Assert.True(policy.CanNavigate(new Uri("about:blank")));
        Assert.False(policy.IsApplicationPage(new Uri("about:blank")));
        Assert.False(policy.CanNavigate(new Uri(page, "another.html")));
        Assert.False(policy.CanNavigate(new Uri("https://example.invalid")));
        Assert.False(policy.CanNavigate(new Uri("file://remote/share/index.html")));
        Assert.False(policy.CanNavigate(null));
    }

    private static Task<string> ReadSourceAsync(string path)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Reviteer.sln")))
            root = root.Parent;

        Assert.NotNull(root);
        return File.ReadAllTextAsync(Path.Combine(root.FullName, path), TestContext.Current.CancellationToken);
    }
}
