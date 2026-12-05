using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reviteer.Desktop.Features.AiProviders;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.Health;
using Reviteer.Standards.Features.KsaPresets;
using Reviteer.Standards.Features.PdfImporter;
using Reviteer.Standards.Features.PdfOcrBenchmark;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Desktop.Features.StandardsIpc;

public static class StandardsIpcRegistration
{
    public static IServiceCollection AddStandardsIpc(
        this IServiceCollection services,
        string? userProfilesDirectory = null)
    {
        services.AddKsaPresets();
        services.AddSingleton<IBenchmarkOcr>(_ =>
        {
            var models = TryResolveBundledOcrModels();
            return models is not null
                ? new RapidOcrBenchmark(models)
                : new UnavailableLocalOcr();
        });
        if (OperatingSystem.IsWindows())
            services.TryAddSingleton<ICloudOcrProxy, ManagedCloudOcrProxy>();

        services.AddSingleton(sp => new PdfStandardsImporter(
            sp.GetRequiredService<IBenchmarkOcr>(),
            sp.GetService<ICloudOcrProxy>()));

        services.AddSingleton(sp => new StandardsProfileStore(
            sp.GetRequiredService<IKsaPresetCatalog>(),
            sp.GetRequiredService<IFirmProfileLoader>(),
            sp.GetRequiredService<TrustedPathGuard>(),
            userProfilesDirectory));

        services.AddSingleton<IIpcRequestHandler, ListStandardsProfilesHandler>();
        services.AddSingleton<IIpcRequestHandler, ListKsaPresetsHandler>();
        services.AddSingleton<SaveStandardsProfileHandler>();
        services.AddSingleton<IIpcRequestHandler>(sp => sp.GetRequiredService<SaveStandardsProfileHandler>());
        services.AddSingleton<IIpcRequestHandler, SaveProfileAliasHandler>();
        services.AddSingleton<IIpcRequestHandler, DeleteStandardsProfileHandler>();
        services.AddSingleton<IIpcRequestHandler, ImportPdfStandardsHandler>();
        services.AddSingleton<IIpcRequestHandler, RecheckCloudOcrHandler>();
        services.AddSingleton<IIpcRequestHandler, ConfirmPdfRulesHandler>();
        if (OperatingSystem.IsWindows())
            services.AddSingleton<IIpcRequestHandler, CrossCheckPdfRulesHandler>();
        return services;
    }

    private static OcrModelPaths? TryResolveBundledOcrModels()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "models");
        var det = Path.Combine(dir, "ch_PP-OCRv4_det_infer.onnx");
        var cls = Path.Combine(dir, "ch_ppocr_mobile_v2.0_cls_infer.onnx");
        var arabicRec = Path.Combine(dir, "arabic", "recognition.onnx");
        var arabicKeys = Path.Combine(dir, "arabic", "dictionary.txt");
        if (File.Exists(det) && File.Exists(cls) && File.Exists(arabicRec) && File.Exists(arabicKeys))
            return new OcrModelPaths(det, cls, arabicRec, arabicKeys, "RapidOcrNet Arabic", true);

        var rec = Path.Combine(dir, "ch_PP-OCRv4_rec_infer.onnx");
        var keys = Path.Combine(dir, "ppocr_keys_v1.txt");
        if (File.Exists(det) && File.Exists(cls) && File.Exists(rec) && File.Exists(keys))
        {
            return new OcrModelPaths(det, cls, rec, keys, "RapidOcrNet", false);
        }
        return null;
    }

    private sealed class UnavailableLocalOcr : IBenchmarkOcr
    {
        public string OcrModelProfile => "Unavailable";
        public bool SupportsArabic => false;
        public Task<OcrText> RecognizeAsync(byte[] png, CancellationToken cancellationToken) =>
            Task.FromResult(new OcrText(string.Empty, null));
    }
}
