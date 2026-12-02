using MimeKit;

namespace Daksh.Api.Modules;

/// <summary>A file the person attached to a message they are writing, sent as base64 in the JSON request.</summary>
public sealed record OutgoingAttachment(string? FileName, string? MimeType, string? Data);

/// <summary>An attachment that passed the checks and is ready to be put in the message.</summary>
public sealed record ReadyAttachment(string FileName, string MimeType, byte[] Bytes);

/// <summary>Checks and assembles the attachments on mail Daksha sends: a few files, a size cap, and the same unsafe-file rules as incoming mail.</summary>
public static class GmailOutgoing
{
    public const int MaxFiles = 10;
    public const long MaxTotalBytes = 18L * 1024 * 1024; // base64 adds a third, and Gmail refuses a whole message over about 35 MB

    /// <summary>Decodes and checks each attachment. Returns the error to show the person, or null when all are fine.</summary>
    public static (List<ReadyAttachment> Files, string? Error) Prepare(IEnumerable<OutgoingAttachment>? items)
    {
        var files = new List<ReadyAttachment>();
        var list = items?.ToList() ?? [];
        if (list.Count == 0) return (files, null);
        if (list.Count > MaxFiles) return (files, $"Attach at most {MaxFiles} files.");
        long total = 0;
        foreach (var a in list)
        {
            var name = GmailAttachmentSafety.SafeFileName(a.FileName);
            var text = a.Data ?? "";
            var comma = text.IndexOf(',');
            if (text.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0) text = text[(comma + 1)..];
            byte[] bytes;
            try { bytes = Convert.FromBase64String(text); }
            catch (FormatException) { return (files, $"\"{name}\" could not be read."); }
            if (bytes.Length == 0) return (files, $"\"{name}\" is empty.");
            total += bytes.Length;
            if (total > MaxTotalBytes) return (files, $"Attachments can be at most {MaxTotalBytes / 1024 / 1024} MB in total.");
            var check = GmailAttachmentSafety.Inspect(name, bytes.AsSpan(0, Math.Min(bytes.Length, 512)), null, bytes.Length);
            if (check.Blocked) return (files, $"\"{name}\": {check.Reason}");
            var mime = ContentType.TryParse(a.MimeType ?? "", out var ct) && !string.IsNullOrWhiteSpace(ct.MimeType) ? ct.MimeType : "application/octet-stream";
            files.Add(new ReadyAttachment(check.SafeFileName, mime, bytes));
        }
        return (files, null);
    }

    /// <summary>A plain-text body, or text plus the files when there are any.</summary>
    public static MimeEntity Body(string text, IReadOnlyList<ReadyAttachment>? files)
    {
        var textPart = new TextPart("plain") { Text = text };
        if (files is null || files.Count == 0) return textPart;
        var multipart = new Multipart("mixed") { textPart };
        foreach (var f in files)
        {
            var type = ContentType.Parse(f.MimeType);
            multipart.Add(new MimePart(type)
            {
                Content = new MimeContent(new MemoryStream(f.Bytes)),
                ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
                ContentTransferEncoding = ContentEncoding.Base64,
                FileName = f.FileName,
            });
        }
        return multipart;
    }
}
