using System.Text;
using Daksh.Api.Modules;
using MimeKit;

namespace Daksh.Api.Tests;

public class GmailOutgoingTests
{
    private static OutgoingAttachment File(string name, byte[] bytes, string mime = "application/pdf") => new(name, mime, Convert.ToBase64String(bytes));
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4 hello");

    [Fact]
    public void No_attachments_is_fine_and_the_body_stays_plain_text()
    {
        var (files, error) = GmailOutgoing.Prepare(null);
        Assert.Empty(files); Assert.Null(error);
        Assert.IsType<TextPart>(GmailOutgoing.Body("hi", files));
    }

    [Fact]
    public void A_good_file_is_kept_with_a_safe_name_and_built_into_a_multipart_message()
    {
        var (files, error) = GmailOutgoing.Prepare([File("../../etc/report.pdf", Pdf)]);
        Assert.Null(error);
        var f = Assert.Single(files);
        Assert.Equal("report.pdf", f.FileName);
        Assert.Equal(Pdf, f.Bytes);
        var body = Assert.IsType<Multipart>(GmailOutgoing.Body("see attached", files));
        Assert.Equal(2, body.Count);
        Assert.Equal("report.pdf", ((MimePart)body[1]).FileName);
    }

    [Fact]
    public void The_whole_message_round_trips_through_MIME_with_the_attachment_intact()
    {
        var raw = GmailServices.BuildMime("me@example.com", "you@example.com", null, "Plan", "see attached", attachments: GmailOutgoing.Prepare([File("plan.pdf", Pdf)]).Files);
        var padded = raw.Replace('-', '+').Replace('_', '/'); padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
        using var stream = new MemoryStream(Convert.FromBase64String(padded));
        var message = MimeMessage.Load(stream);
        var attachment = Assert.Single(message.Attachments.OfType<MimePart>());
        using var content = new MemoryStream(); attachment.Content!.DecodeTo(content);
        Assert.Equal(Pdf, content.ToArray());
        Assert.Equal("see attached", (message.TextBody ?? "").Trim());
    }

    [Theory]
    [InlineData("setup.exe")]
    [InlineData("run.bat")]
    [InlineData("shortcut.lnk")]
    public void Programs_are_refused(string name)
    {
        var (_, error) = GmailOutgoing.Prepare([File(name, Encoding.ASCII.GetBytes("hello"), "application/octet-stream")]);
        Assert.NotNull(error);
    }

    [Fact]
    public void A_file_whose_contents_do_not_match_its_extension_is_refused()
    {
        var (_, error) = GmailOutgoing.Prepare([File("photo.png", Pdf, "image/png")]);
        Assert.Contains("match", error ?? "");
    }

    [Fact]
    public void Too_many_files_too_big_empty_or_unreadable_are_refused()
    {
        Assert.NotNull(GmailOutgoing.Prepare(Enumerable.Range(0, GmailOutgoing.MaxFiles + 1).Select(i => File($"a{i}.txt", Encoding.ASCII.GetBytes("x"), "text/plain"))).Error);
        Assert.NotNull(GmailOutgoing.Prepare([File("big.txt", new byte[(int)GmailOutgoing.MaxTotalBytes + 1], "text/plain")]).Error);
        Assert.NotNull(GmailOutgoing.Prepare([File("empty.txt", [], "text/plain")]).Error);
        Assert.NotNull(GmailOutgoing.Prepare([new OutgoingAttachment("a.txt", "text/plain", "!!!not base64!!!")]).Error);
    }

    [Fact]
    public void A_data_url_prefix_is_accepted()
    {
        var (files, error) = GmailOutgoing.Prepare([new OutgoingAttachment("a.pdf", "application/pdf", "data:application/pdf;base64," + Convert.ToBase64String(Pdf))]);
        Assert.Null(error); Assert.Single(files);
    }

    [Fact]
    public void A_made_up_content_type_falls_back_to_binary()
    {
        var (files, _) = GmailOutgoing.Prepare([File("a.pdf", Pdf, "not a mime type")]);
        Assert.Equal("application/octet-stream", files.Single().MimeType);
    }
}
