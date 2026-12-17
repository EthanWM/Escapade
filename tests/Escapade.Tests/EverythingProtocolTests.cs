using System.Buffers.Binary;
using System.Text;
using Escapade.Core;

namespace Escapade.Tests;

public class EverythingProtocolTests
{
    [Fact]
    public void Query_has_the_QUERY2_header_then_the_null_terminated_search()
    {
        var bytes = EverythingProtocol.BuildQuery("abc", replyWindow: 0x1234, replyId: 7, maxResults: 100,
            sort: EverythingProtocol.SortDateModifiedDescending);

        Assert.Equal(7 * 4 + (3 + 1) * 2, bytes.Length);
        uint At(int index) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(index * 4));
        Assert.Equal(0x1234u, At(0));                                     // reply_hwnd
        Assert.Equal(7u, At(1));                                          // reply_copydata_message
        Assert.Equal(0u, At(2));                                          // search_flags
        Assert.Equal(0u, At(3));                                          // offset
        Assert.Equal(100u, At(4));                                        // max_results
        Assert.Equal(EverythingProtocol.RequestFullPathAndName, At(5));   // request_flags
        Assert.Equal(14u, At(6));                                         // sort_type
        Assert.Equal("abc\0", Encoding.Unicode.GetString(bytes, 28, 8));
    }

    [Fact]
    public void Reply_items_are_read_with_their_folder_flags()
    {
        var reply = Reply(
            (0x1, @"C:\repos\Escapade"),
            (0x0, @"C:\repos\Escapade\Plan.md"),
            (0x3, "D:"));

        var results = EverythingProtocol.ParseReply(reply);

        Assert.Equal(
            [
                new EverythingResult(@"C:\repos\Escapade", true),
                new EverythingResult(@"C:\repos\Escapade\Plan.md", false),
                new EverythingResult(@"D:\", true),
            ],
            results);
    }

    [Fact]
    public void Empty_reply_has_no_items() =>
        Assert.Empty(EverythingProtocol.ParseReply(Reply()));

    [Fact]
    public void Truncated_reply_gives_the_items_that_fit()
    {
        var reply = Reply((0x0, @"C:\a.txt"), (0x0, @"C:\b-with-a-longer-name.txt"));
        // Cut into the second item's text.
        var cut = reply.AsSpan(0, reply.Length - 10);

        var results = EverythingProtocol.ParseReply(cut);

        Assert.Equal([new EverythingResult(@"C:\a.txt", false)], results);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(19)]
    public void Too_short_for_a_header_is_empty(int length) =>
        Assert.Empty(EverythingProtocol.ParseReply(new byte[length]));

    [Fact]
    public void Item_count_beyond_the_buffer_is_not_trusted()
    {
        var reply = Reply((0x0, @"C:\a.txt"));
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(4), uint.MaxValue); // numitems

        var results = EverythingProtocol.ParseReply(reply);

        Assert.True(results.Count <= 1);
    }

    [Fact]
    public void Data_offset_outside_the_buffer_skips_the_item()
    {
        var reply = Reply((0x0, @"C:\a.txt"), (0x0, @"C:\b.txt"));
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(20 + 4), 0xFFFF_FFF0); // first item's data_offset

        var results = EverythingProtocol.ParseReply(reply);

        Assert.Equal([new EverythingResult(@"C:\b.txt", false)], results);
    }

    [Theory]
    [InlineData(0x4 | 0x1)] // + name: the name would come first
    [InlineData(0x4 | 0x2)] // + path: likewise
    [InlineData(0x10)]      // no full path at all
    public void Reply_whose_first_field_isnt_the_full_path_is_not_misread(uint requestFlags)
    {
        var reply = Reply((0x0, @"C:\a.txt"));
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(12), requestFlags);

        Assert.Empty(EverythingProtocol.ParseReply(reply));
    }

    [Fact]
    public void Extra_fields_after_the_full_path_are_tolerated()
    {
        var reply = Reply((0x0, @"C:\a.txt"));
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(12), 0x4 | 0x10); // + size, which follows the path

        Assert.Equal([new EverythingResult(@"C:\a.txt", false)], EverythingProtocol.ParseReply(reply));
    }

    /// <summary>
    /// An EVERYTHING_IPC_LIST2 as Everything sends it for a FULL_PATH_AND_NAME request: header,
    /// ITEM2 array, then per item a DWORD length and the text with its null terminator.
    /// </summary>
    private static byte[] Reply(params (uint Flags, string Path)[] items)
    {
        int header = 5 * 4;
        int table = items.Length * 8;
        int data = items.Sum(i => 4 + (i.Path.Length + 1) * 2);
        var bytes = new byte[header + table + data];
        var span = bytes.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span[0..], (uint)items.Length); // totitems
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)items.Length); // numitems
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], 0);                  // offset
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..], EverythingProtocol.RequestFullPathAndName);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], EverythingProtocol.SortDateModifiedDescending);

        int at = header + table;
        for (int i = 0; i < items.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[(header + i * 8)..], items[i].Flags);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(header + i * 8 + 4)..], (uint)at);
            BinaryPrimitives.WriteUInt32LittleEndian(span[at..], (uint)items[i].Path.Length);
            Encoding.Unicode.GetBytes(items[i].Path, span[(at + 4)..]);
            at += 4 + (items[i].Path.Length + 1) * 2;
        }
        return bytes;
    }
}
