using System.Buffers.Binary;
using System.Text;

namespace Escapade.Core;

/// <summary>One hit from Everything: a full path, and whether it's a folder (or drive) rather than a file.</summary>
public sealed record EverythingResult(string FullPath, bool IsFolder);

/// <summary>
/// The byte layouts of voidtools Everything's WM_COPYDATA "QUERY2" IPC (everything_ipc.h in the
/// Everything SDK), supported by Everything 1.4 and 1.5. Only the full path is requested, so the
/// per-item data is a single string and its field order can't be got wrong.
/// </summary>
public static class EverythingProtocol
{
    /// <summary>COPYDATASTRUCT.dwData for a Unicode QUERY2 request (EVERYTHING_IPC_COPYDATA_QUERY2W).</summary>
    public const int CopyDataQuery2W = 18;

    public const uint RequestName = 0x00000001;            // EVERYTHING_IPC_QUERY2_REQUEST_NAME
    public const uint RequestPath = 0x00000002;            // EVERYTHING_IPC_QUERY2_REQUEST_PATH
    public const uint RequestFullPathAndName = 0x00000004; // EVERYTHING_IPC_QUERY2_REQUEST_FULL_PATH_AND_NAME
    public const uint SortNameAscending = 1;               // EVERYTHING_IPC_SORT_NAME_ASCENDING
    public const uint SortDateModifiedDescending = 14;     // EVERYTHING_IPC_SORT_DATE_MODIFIED_DESCENDING

    private const uint ItemFolder = 0x00000001; // EVERYTHING_IPC_FOLDER
    private const uint ItemDrive = 0x00000002;  // EVERYTHING_IPC_DRIVE

    private const int QueryHeaderSize = 7 * sizeof(uint); // EVERYTHING_IPC_QUERY2 before search_string
    private const int ListHeaderSize = 5 * sizeof(uint);  // EVERYTHING_IPC_LIST2 before items
    private const int ItemSize = 2 * sizeof(uint);        // EVERYTHING_IPC_ITEM2

    /// <summary>
    /// An EVERYTHING_IPC_QUERY2 followed by the null-terminated UTF-16 search, ready to be the
    /// COPYDATASTRUCT's data. Window handles fit in 32 bits even on x64, as the header notes.
    /// </summary>
    public static byte[] BuildQuery(string search, uint replyWindow, uint replyId, uint maxResults, uint sort)
    {
        var bytes = new byte[QueryHeaderSize + (search.Length + 1) * sizeof(char)];
        var span = bytes.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span[0..], replyWindow);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], replyId);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], 0);  // search_flags: Everything's defaults
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..], 0); // offset
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], maxResults);
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..], RequestFullPathAndName);
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..], sort);
        Encoding.Unicode.GetBytes(search, span[QueryHeaderSize..]); // the trailing null is already zero
        return bytes;
    }

    /// <summary>
    /// Reads an EVERYTHING_IPC_LIST2 reply to <see cref="BuildQuery"/>. Every offset is checked
    /// against the buffer: a malformed or truncated reply gives the items that could be read.
    /// </summary>
    public static List<EverythingResult> ParseReply(ReadOnlySpan<byte> reply)
    {
        var results = new List<EverythingResult>();
        if (reply.Length < ListHeaderSize)
            return results;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(reply[4..]);
        uint requested = BinaryPrimitives.ReadUInt32LittleEndian(reply[12..]);
        // Fields come in flag-bit order, so the full path is first unless NAME (0x1) or PATH (0x2) came back too.
        if ((requested & RequestFullPathAndName) == 0 || (requested & (RequestName | RequestPath)) != 0)
            return results;

        for (uint i = 0; i < count; i++)
        {
            long itemAt = ListHeaderSize + (long)i * ItemSize;
            if (itemAt + ItemSize > reply.Length)
                break;
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(reply[(int)itemAt..]);
            uint dataAt = BinaryPrimitives.ReadUInt32LittleEndian(reply[(int)(itemAt + 4)..]);
            if (dataAt > reply.Length - sizeof(uint))
                continue;
            uint chars = BinaryPrimitives.ReadUInt32LittleEndian(reply[(int)dataAt..]);
            long textAt = dataAt + sizeof(uint);
            if (textAt + (long)chars * sizeof(char) > reply.Length)
                continue;
            var path = Encoding.Unicode.GetString(reply.Slice((int)textAt, (int)chars * sizeof(char)));
            if (path.Length == 0)
                continue;
            if ((flags & ItemDrive) != 0 && path.Length == 2 && path[1] == ':')
                path += '\\';
            results.Add(new EverythingResult(path, (flags & (ItemFolder | ItemDrive)) != 0));
        }
        return results;
    }
}
