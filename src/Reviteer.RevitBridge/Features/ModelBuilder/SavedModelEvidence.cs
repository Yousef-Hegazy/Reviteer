#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

internal sealed partial class LiveModelBuildDocument
{
    public (string? Family, string? Type) ReadFamilyAndType(long id)
    {
        var element = _doc.GetElement(new ElementId(id));
        if (element is null) return (null, null);
        return _doc.GetElement(element.GetTypeId()) is ElementType type ? (type.FamilyName, type.Name) : (null, null);
    }

    public IReadOnlySet<long> VerifySavedElements(string outputPath, IEnumerable<long> ids)
    {
        var application = _doc.Application;
        if (!_doc.Close(false)) throw new InvalidOperationException("Could not close the built document for verification.");
        using var saved = application.OpenDocumentFile(outputPath);
        try
        {
            return ids.Distinct().Where(id => saved.GetElement(new ElementId(id)) is not null).ToHashSet();
        }
        finally
        {
            saved.Close(false);
        }
    }
}
#endif
