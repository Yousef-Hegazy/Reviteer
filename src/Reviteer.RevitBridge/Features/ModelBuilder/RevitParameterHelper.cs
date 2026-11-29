#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

/// <summary>
/// Safe Revit parameter and element-name mutation helpers that validate writability,
/// <see cref="StorageType"/>, and <see cref="NamingUtils"/> rules, logging non-fatal warnings
/// instead of throwing on read-only or mismatched parameters.
/// </summary>
internal static class RevitParameterHelper
{
    public static bool TrySetElementId(
        Element element,
        BuiltInParameter builtin,
        ElementId value,
        string elementLabel,
        ICollection<string> warnings,
        string? fallbackName = null)
    {
        if (!element.IsValidObject)
        {
            warnings.Add($"{elementLabel}: element is no longer valid; skipped {builtin}.");
            return false;
        }

        var param = FindParameter(element, builtin, fallbackName);
        if (param is null || param.IsReadOnly || param.StorageType != StorageType.ElementId)
        {
            warnings.Add($"{elementLabel}: parameter {builtin} unavailable, read-only, or incompatible StorageType.");
            return false;
        }

        try
        {
            if (!param.Set(value))
            {
                warnings.Add($"{elementLabel}: failed to set {builtin} to ElementId {value.Value}.");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            warnings.Add($"{elementLabel}: failed to set {builtin}: {ex.Message}");
            return false;
        }
    }

    public static bool TrySetDouble(
        Element element,
        BuiltInParameter builtin,
        double value,
        string elementLabel,
        ICollection<string> warnings,
        string? fallbackName = null)
    {
        if (!double.IsFinite(value))
        {
            warnings.Add($"{elementLabel}: skipped non-finite value for {builtin}.");
            return false;
        }

        if (!element.IsValidObject)
        {
            warnings.Add($"{elementLabel}: element is no longer valid; skipped {builtin}.");
            return false;
        }

        var param = FindParameter(element, builtin, fallbackName);
        if (param is null || param.IsReadOnly || param.StorageType != StorageType.Double)
        {
            warnings.Add($"{elementLabel}: parameter {fallbackName ?? builtin.ToString()} unavailable, read-only, or incompatible StorageType.");
            return false;
        }

        try
        {
            if (!param.Set(value))
            {
                warnings.Add($"{elementLabel}: failed to set {fallbackName ?? builtin.ToString()}.");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            warnings.Add($"{elementLabel}: failed to set {fallbackName ?? builtin.ToString()}: {ex.Message}");
            return false;
        }
    }

    public static bool TrySetString(
        Element element,
        BuiltInParameter builtin,
        string value,
        string elementLabel,
        ICollection<string> warnings,
        string? fallbackName = null)
    {
        if (!element.IsValidObject)
        {
            warnings.Add($"{elementLabel}: element is no longer valid; skipped {builtin}.");
            return false;
        }

        var param = FindParameter(element, builtin, fallbackName);
        if (param is null || param.IsReadOnly || param.StorageType != StorageType.String)
        {
            warnings.Add($"{elementLabel}: parameter {fallbackName ?? builtin.ToString()} unavailable, read-only, or incompatible StorageType.");
            return false;
        }

        try
        {
            if (!param.Set(value))
            {
                warnings.Add($"{elementLabel}: failed to set {fallbackName ?? builtin.ToString()}.");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            warnings.Add($"{elementLabel}: failed to set {fallbackName ?? builtin.ToString()}: {ex.Message}");
            return false;
        }
    }

    public static bool TrySetName(
        Element element,
        string desiredName,
        string fallbackPrefix,
        string elementLabel,
        ICollection<string> warnings)
    {
        if (!element.IsValidObject)
        {
            warnings.Add($"{elementLabel}: element is no longer valid; skipped rename.");
            return false;
        }

        var safeName = ElementNameResolver.SanitizeRevitName(desiredName, fallbackPrefix);
        if (!NamingUtils.IsValidName(safeName))
        {
            safeName = ElementNameResolver.SanitizeRevitName(fallbackPrefix, "Item");
        }

        try
        {
            element.Name = safeName;
            return true;
        }
        catch (Exception ex)
        {
            warnings.Add($"{elementLabel}: could not set name '{safeName}': {ex.Message}");
            return false;
        }
    }

    public static Parameter? FindParameter(Element element, BuiltInParameter builtin, string? name = null)
    {
        var param = element.get_Parameter(builtin);
        if (param is not null || string.IsNullOrWhiteSpace(name))
        {
            return param;
        }

        return element.Parameters
            .Cast<Parameter>()
            .FirstOrDefault(p => string.Equals(p.Definition?.Name, name, StringComparison.OrdinalIgnoreCase));
    }
}
#endif
