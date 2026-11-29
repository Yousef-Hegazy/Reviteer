# PDF/OCR benchmark

This spike extracts digital text and approximate positioned word rows with PdfPig. For pages without digital text it runs RapidOcrNet on decodable embedded images; it does not render the complete page. The report includes per-page and total `UnsupportedOrUndecodableImageCount`, and flags missing or incomplete image coverage. Rows are candidates, not a table-to-profile importer (#32). Latency is measured wall-clock time and naturally varies between runs.

## Local benchmark

Place partner PDFs, page transcriptions and optional model files under a local folder named `pdf-benchmark.local/` at the repository root. The existing `*.local` ignore rule excludes this folder. Do not commit partner documents or model files. Page transcriptions should be supplied as a dictionary keyed by one-based page number; absent references yield null accuracy. Accuracy is script-specific character similarity, and confidence comes from the OCR recognizer rather than ground truth.

To run, call the API below from a local console project referencing `src/Reviteer.Standards/Reviteer.Standards.csproj` (for example, create it inside `pdf-benchmark.local/` using `dotnet new console` and `dotnet add reference` with the project path). Replace paths and references with local inputs:

```csharp
using System.Text.Json;
using Reviteer.Standards.Features.PdfOcrBenchmark;

var modelDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    ".nuget", "packages", "rapidocrnet", "4.2.0", "models", "v5");
var models = new OcrModelPaths(
    Path.Combine(modelDir, "ch_PP-OCRv5_mobile_det.onnx"),
    Path.Combine(modelDir, "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"),
    Path.Combine(modelDir, "latin_PP-OCRv5_rec_mobile_infer.onnx"),
    Path.Combine(modelDir, "ppocrv5_latin_dict.txt"), "PP-OCRv5 Latin", false);
var reference = new Dictionary<int, string> { [1] = "reference transcription" };
var result = await new PdfOcrBenchmark(new RapidOcrBenchmark(models))
    .RunAsync("../office.pdf", reference);
Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
```

Run the console project from its directory so `../office.pdf` resolves to the local folder. If `NUGET_PACKAGES` changes the package cache location, adjust `modelDir`. The default bundled model is Latin-only. For an Arabic validation pass, substitute compatible detection, classification, Arabic recognition and matching dictionary paths, set a descriptive `OcrModelProfile` and set `SupportsArabic` to true. These fields are caller declarations, not automatic model detection or proof of accuracy. Compare the results with the supplied reference transcription; if the local Arabic model fails the required accuracy, evaluate the conditional cloud OCR proxy in #32.

Verify the spike with `dotnet test tests/Reviteer.Tests.Golden --filter FullyQualifiedName~PdfOcr` and `powershell -ExecutionPolicy Bypass -File scripts/hygiene-changed.ps1` from the repository root. The OCR smoke test uses the restored RapidOcrNet package cache and its bundled Latin model.
