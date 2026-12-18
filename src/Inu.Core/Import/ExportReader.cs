using System.Text.Json;

namespace Inu.Core.Import;

/// <summary>
/// Reads an export of either kind the import takes (M13b, M13c): Postman's collection or Insomnia's
/// export. Both are JSON, so the shape tells them apart, as Bruno's importer tells them apart
/// (<c>getCollectionSpecType</c>). Text that isn't JSON is Postman's error, which names what to export.
/// </summary>
public static class ExportReader
{
    public static ImportReadResult Read(ReadOnlyMemory<byte> utf8)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8, new JsonDocumentOptions { AllowTrailingCommas = false, MaxDepth = 256 });
        }
        catch (JsonException)
        {
            return PostmanExport.Read(utf8);
        }

        using (document)
        {
            return InsomniaExport.Recognises(document.RootElement)
                ? InsomniaExport.Read(document.RootElement)
                : PostmanExport.Read(document.RootElement);
        }
    }
}
