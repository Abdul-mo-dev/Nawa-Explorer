namespace Nawa.Desktop.Views;

/// <summary>A snapshot of the visible document, including unsaved edits, for native printing/export.</summary>
public interface IPdfDocumentEditor
{
    Task<byte[]> GetPdfAsync(CancellationToken cancellationToken = default);
}
