using OpenMcdf;

namespace Nawa.Documents;

public static partial class EmailReader
{
    private static EmailAttachmentContent ExtractMsgAttachment(RootStorage root, EmailAttachment descriptor, int index, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!descriptor.CanSave) throw new DocumentOperationException("MSG_ATTACHMENT_UNSUPPORTED", "This MSG attachment is an external reference or an OLE object. It is not downloaded or executed.");
        var entries = root.EnumerateEntries().Where(item => item.Type == EntryType.Storage && item.Name.StartsWith("__attach_version1.0_", StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.Name, StringComparer.Ordinal).Take(MaximumAttachments).ToArray();
        if (index < 0 || index >= entries.Length) throw new DocumentOperationException("ATTACHMENT_NOT_FOUND", "The selected attachment no longer exists.");
        var storage = root.OpenStorage(entries[index].Name);
        var method = Property(storage, 0x37050003, 8);
        if (method is null or 1 && storage.TryOpenStream("__substg1.0_37010102", out var binary))
        {
            using (binary)
            using (var output = new LimitedMemoryStream(DocumentEngine.MaximumDocumentBytes))
            {
                CopyBounded(binary, output, ct); var bytes = output.ToArray();
                return new(descriptor with { Size = bytes.Length }, bytes);
            }
        }
        if (method is not (null or 5) || !storage.TryOpenStorage("__substg1.0_3701000D", out var embedded))
            throw new InvalidDataException("The MSG attachment payload is missing or does not match its declared method.");
        using var result = new LimitedMemoryStream(DocumentEngine.MaximumDocumentBytes);
        using (var destination = RootStorage.Create(result, OpenMcdf.Version.V3, StorageModeFlags.LeaveOpen))
        {
            CopyStorage(embedded, destination, ct);
            // Embedded-message properties have a 24-byte header; standalone MSG needs
            // the extra eight reserved bytes of the 32-byte top-level header (MS-OXMSG).
            var properties = StreamBytes(embedded, "__properties_version1.0", MaximumHeaderBytes)
                ?? throw new InvalidDataException("The embedded MSG property stream is missing.");
            if (properties.Length < 24 || (properties.Length - 24) % 16 != 0) throw new InvalidDataException("The embedded MSG property stream is malformed.");
            var topLevel = new byte[properties.Length + 8]; properties.AsSpan(0, 24).CopyTo(topLevel); properties.AsSpan(24).CopyTo(topLevel.AsSpan(32));
            using (var stream = destination.OpenStream("__properties_version1.0")) { stream.SetLength(0); stream.Write(topLevel); }
            // Named property mappings belong to the outer MSG and must accompany an
            // independently saved child message, including its nested attachments.
            if (!destination.ContainsEntry("__nameid_version1.0") && root.TryOpenStorage("__nameid_version1.0", out var names))
                CopyStorage(names, destination.CreateStorage("__nameid_version1.0"), ct);
            destination.Flush(true);
        }
        ct.ThrowIfCancellationRequested(); var saved = result.ToArray(); return new(descriptor with { Size = saved.Length }, saved);
    }

    private static void CopyStorage(Storage source, Storage destination, CancellationToken ct)
    {
        foreach (var entry in source.EnumerateEntries())
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Type == EntryType.Storage) CopyStorage(source.OpenStorage(entry.Name), destination.CreateStorage(entry.Name), ct);
            else if (entry.Type == EntryType.Stream)
            {
                using var input = source.OpenStream(entry.Name); using var output = destination.CreateStream(entry.Name); CopyBounded(input, output, ct);
            }
        }
    }
    private static void CopyBounded(Stream source, Stream destination, CancellationToken ct)
    {
        if (source.Length > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("The MSG attachment exceeds 64 MB.");
        var buffer = new byte[64 * 1024]; int read;
        while ((read = source.Read(buffer)) > 0) { ct.ThrowIfCancellationRequested(); destination.Write(buffer, 0, read); }
    }
    private static long StorageBytes(Storage source, CancellationToken ct)
    {
        long total = 0;
        foreach (var entry in source.EnumerateEntries())
        {
            ct.ThrowIfCancellationRequested(); total += entry.Type == EntryType.Storage ? StorageBytes(source.OpenStorage(entry.Name), ct) : entry.Length;
            if (total > DocumentEngine.MaximumDocumentBytes) throw new InvalidDataException("The embedded MSG attachment exceeds 64 MB.");
        }
        return total;
    }
}
