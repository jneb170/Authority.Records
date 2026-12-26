using System.Text;
using Modules.Records.Application.Attachments;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Attachments;

/// <summary>
/// What plain text is (roadmap 1.8, D9, PR 2b): UTF-8 from start to end, without control characters, and not opening as
/// markup, a script, RTF, PostScript or a web archive. What a sheet exports as CSV is text like any other.
/// </summary>
public sealed class TextFileCheckTests
{
    [Theory]
    [InlineData("Plain text statement of the witness.")]
    [InlineData("\uFEFFSaved by Notepad with a byte-order mark.\r\n\tIndented.\r\n\f")]
    [InlineData("name,plate\r\n\"Mu\u00F1oz, Ana\",ABC1234\r\n")]
    [InlineData("\u65E5\u672C\u8A9E \U0001F697 5 < 6 and <b>this</b>")]
    [InlineData("a")]
    [InlineData(" \r\n ")]
    [InlineData("# A heading, not a script")]
    public async Task Plain_utf8_text_is_taken(string text)
    {
        var check = await CheckAsync(Encoding.UTF8.GetBytes(text));

        Assert.True(check.IsAccepted, check.Refusal.ToString());
        Assert.Equal((RecordFileKinds.Text, "text/plain", "txt"),
            (check.Kind, check.ContentType, RecordFileKinds.DownloadExtension(check.ContentType!)));
    }

    [Theory]
    [InlineData("<html><script>alert(1)</script></html>")]
    [InlineData("\uFEFF\r\n  <!DOCTYPE html><html/>")]
    [InlineData("\u200B<svg xmlns=\"http://www.w3.org/2000/svg\"/>")]
    [InlineData("<?xml version=\"1.0\"?><a/>")]
    [InlineData("<?php echo 1;")]
    [InlineData("#!/usr/bin/env python\n")]
    [InlineData("  {\\rtf1\\ansi Statement}")]
    [InlineData("%!PS-Adobe-3.0\n")]
    [InlineData("\r\nMime-Version: 1.0\r\nContent-Type: multipart/related")]
    [InlineData("Statement\0of the witness")]
    [InlineData("Statement \u001B[31mof the witness")]
    [InlineData("Statement\u007F")]
    public async Task Text_that_opens_as_another_kind_or_holds_control_characters_is_not(string text)
    {
        var check = await CheckAsync(Encoding.UTF8.GetBytes(text));

        Assert.Equal((RecordFileRefusal.NotARecordFile, (string?)null), (check.Refusal, check.Kind));
    }

    [Fact]
    public async Task Text_in_another_encoding_is_told_what_to_do()
    {
        foreach (var bytes in new byte[][]
                 {
                     [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Statement")],
                     [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("Statement")],
                     Encoding.Latin1.GetBytes("Mu\u00F1oz said"),
                     // Cut in the middle of a character.
                     [.. "Statement "u8, 0xC3],
                 })
        {
            var check = await CheckAsync(bytes);

            Assert.Equal((RecordFileRefusal.TextOtherEncoding, RecordFileKinds.Text), (check.Refusal, check.Kind));
        }
    }

    [Fact]
    public async Task The_whole_file_is_read_across_every_piece()
    {
        // Two-byte characters after one single byte, so that a piece ends in the middle of one.
        var text = "a" + new string('\u00E9', 100_000);
        var bytes = Encoding.UTF8.GetBytes(text);

        Assert.True((await CheckAsync(bytes)).IsAccepted);
        Assert.Equal(RecordFileRefusal.NotARecordFile, (await CheckAsync([.. bytes, 0])).Refusal);
        Assert.Equal(RecordFileRefusal.TextOtherEncoding, (await CheckAsync([.. bytes, 0xE9, (byte)' '])).Refusal);
        // A control character is what is said, even after a byte that is not UTF-8: this is no text in any encoding.
        Assert.Equal(RecordFileRefusal.NotARecordFile, (await CheckAsync([0xE9, .. bytes, 0])).Refusal);
        // Markup after more blank lines than one piece holds.
        Assert.Equal(RecordFileRefusal.NotARecordFile,
            (await CheckAsync([.. Enumerable.Repeat((byte)'\n', 200_000), .. "<html/>"u8])).Refusal);
    }

    private static Task<RecordFileCheck> CheckAsync(byte[] content) =>
        RecordFileTypes.CheckAsync(new MemoryStream(content, writable: false), RecordFileKinds.All, CancellationToken.None);
}
