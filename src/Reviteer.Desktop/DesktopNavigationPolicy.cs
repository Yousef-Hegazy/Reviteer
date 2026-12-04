namespace Reviteer.Desktop;

internal sealed class DesktopNavigationPolicy(Uri applicationPage)
{
    public bool IsApplicationPage(Uri? uri) =>
        uri is { IsAbsoluteUri: true, IsFile: true, IsUnc: false }
        && string.IsNullOrEmpty(uri.Query)
        && string.Equals(uri.LocalPath, applicationPage.LocalPath, StringComparison.OrdinalIgnoreCase);

    public bool CanNavigate(Uri? uri) =>
        IsApplicationPage(uri) || string.Equals(uri?.OriginalString, "about:blank", StringComparison.Ordinal);
}
