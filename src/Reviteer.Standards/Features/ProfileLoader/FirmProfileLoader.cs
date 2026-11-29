using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;

namespace Reviteer.Standards.Features.ProfileLoader;

public interface IFirmProfileLoader
{
    Task<FirmProfile> LoadAsync(Stream json, CancellationToken cancellationToken = default);
}

public sealed class FirmProfileLoader : IFirmProfileLoader
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public async Task<FirmProfile> LoadAsync(Stream json, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = await JsonDocument.ParseAsync(json, cancellationToken: cancellationToken).ConfigureAwait(false);
        ValidateJson(document.RootElement);
        var profile = document.RootElement.Deserialize<FirmProfile>(Options)
            ?? throw new JsonException("Profile must be an object.");
        FirmProfileValidator.Validate(profile);
        return profile;
    }

    private static void ValidateJson(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Null)
        {
            throw new JsonException("Null values are not allowed in profiles.");
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                {
                    throw new JsonException($"Duplicate property: {property.Name}.");
                }
                ValidateJson(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                ValidateJson(item);
            }
        }
    }
}

public static class ProfileLoaderRegistration
{
    public static IServiceCollection AddProfileLoader(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddSingleton<IFirmProfileLoader, FirmProfileLoader>();
    }
}
