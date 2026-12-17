using System.Collections.Specialized;
using System.Runtime.InteropServices;
using Escapade.Core;

namespace Escapade.UI;

/// <summary>Files on the Windows clipboard, in the formats Explorer reads and writes. UI thread only.</summary>
internal static class ShellClipboard
{
    private const int Retries = 5;
    private const int RetryDelayMs = 50;

    /// <summary>Puts files on the clipboard as Explorer's Copy or Cut would. Returns the error, if any.</summary>
    public static string? SetFiles(IReadOnlyList<string> paths, bool cut)
    {
        var list = new StringCollection();
        foreach (var path in paths)
            list.Add(path);
        var data = new DataObject();
        data.SetFileDropList(list);
        data.SetData(FileClipboard.PreferredDropEffectFormat, new MemoryStream(FileClipboard.EncodeDropEffect(cut)));
        try
        {
            // Another app can hold the clipboard open for a moment; the retries ride that out.
            Clipboard.SetDataObject(data, copy: true, Retries, RetryDelayMs);
            return null;
        }
        catch (ExternalException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Whether the clipboard holds files (cheap: doesn't read them).</summary>
    public static bool HasFiles()
    {
        try
        {
            return Clipboard.ContainsFileDropList();
        }
        catch (ExternalException)
        {
            return false;
        }
    }

    /// <summary>The files on the clipboard and whether they were cut, or null if it holds no files.</summary>
    public static (string[] Paths, bool Cut)? GetFiles()
    {
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null || !data.GetDataPresent(DataFormats.FileDrop))
                return null;
            if (data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths)
                return null;
            bool cut = data.GetData(FileClipboard.PreferredDropEffectFormat) is MemoryStream effect
                && FileClipboard.IsCut(effect.ToArray());
            return (paths, cut);
        }
        catch (ExternalException)
        {
            return null; // the clipboard is busy or holds something unreadable
        }
    }

    /// <summary>
    /// After pasting cut files, clears them off the clipboard (they've moved, so they can't be pasted
    /// again), as Explorer does. Leaves it alone if something else was put there meanwhile.
    /// </summary>
    public static void ForgetCut(IReadOnlyList<string> pasted)
    {
        if (GetFiles() is not ({ } paths, true) || !paths.SequenceEqual(pasted, StringComparer.OrdinalIgnoreCase))
            return;
        try
        {
            Clipboard.Clear();
        }
        catch (ExternalException)
        {
            // Not worth bothering the user about: pasting again just reports the files are gone.
        }
    }
}
