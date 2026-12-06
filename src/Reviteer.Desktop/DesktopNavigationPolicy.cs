namespace Reviteer.Desktop;

internal sealed class DesktopNavigationPolicy(Uri applicationPage, Uri? devOrigin = null)
{
    public bool IsApplicationPage(Uri? uri) =>
        uri is { IsAbsoluteUri: true, IsFile: true, IsUnc: false }
        && string.IsNullOrEmpty(uri.Query)
        && string.Equals(uri.LocalPath, applicationPage.LocalPath, StringComparison.OrdinalIgnoreCase);

    public bool CanNavigate(Uri? uri) =>
        IsApplicationPage(uri) || string.Equals(uri?.OriginalString, "about:blank", StringComparison.Ordinal);

    /// <summary>Debug builds accept web messages only from the configured REVITEER_DEV_URL origin.</summary>
    public bool IsDevOrigin(Uri? uri) =>
        devOrigin is not null
        && uri is { IsAbsoluteUri: true }
        && string.Equals(uri.Scheme, devOrigin.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(uri.Host, devOrigin.Host, StringComparison.OrdinalIgnoreCase)
        && uri.Port == devOrigin.Port;
}
