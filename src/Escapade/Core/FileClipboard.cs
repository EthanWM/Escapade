namespace Escapade.Core;

/// <summary>What pasting should do: run <see cref="Action"/>, or show <see cref="Message"/> instead.</summary>
internal sealed record PastePlan(FileAction? Action, string? Message, bool IsError);

/// <summary>
/// Explorer's file clipboard, minus the clipboard itself (that lives in the UI layer). Explorer puts
/// two formats on the clipboard: the file list (CF_HDROP) and a "Preferred DropEffect" DWORD that
/// says whether the files were copied (copy|link, 5) or cut (move, 2).
/// </summary>
internal static class FileClipboard
{
    public const string PreferredDropEffectFormat = "Preferred DropEffect";

    private const int DropEffectCopy = 1;
    private const int DropEffectMove = 2;
    private const int DropEffectLink = 4;

    /// <summary>The "Preferred DropEffect" bytes, as Explorer writes them.</summary>
    public static byte[] EncodeDropEffect(bool cut) =>
        BitConverter.GetBytes(cut ? DropEffectMove : DropEffectCopy | DropEffectLink);

    /// <summary>
    /// Whether the files on the clipboard were cut. Only a move with no copy counts: an effect that
    /// allows either is read as a copy, so a sloppy source app can't make files vanish from their folder.
    /// </summary>
    public static bool IsCut(ReadOnlySpan<byte> effect)
    {
        if (effect.Length < sizeof(int))
            return false;
        int value = BitConverter.ToInt32(effect);
        return (value & DropEffectMove) != 0 && (value & DropEffectCopy) == 0;
    }

    /// <summary>What pasting <paramref name="sources"/> into <paramref name="destination"/> should do.</summary>
    public static PastePlan Plan(IReadOnlyList<string> sources, string destination, bool cut)
    {
        if (PathUtil.IsComputerRoot(destination))
            return Error("Open a folder to paste into.");
        if (sources.Count == 0)
            return Info("There are no files on the clipboard to paste.");

        // Copying or moving a folder into itself (or below itself) would recurse forever.
        if (sources.FirstOrDefault(s => PathUtil.IsSameOrInside(destination, s)) is { } outer)
            return Error($"Can't put “{PathUtil.GetNameInParent(outer)}” into itself.");

        if (cut)
        {
            // Cut and pasted back where they came from: nothing to move (Explorer does nothing too).
            var moving = sources.Where(s => !InFolder(s, destination)).ToList();
            if (moving.Count == 0)
                return Info(sources.Count == 1 ? "It's already in this folder." : "They're already in this folder.");
            return new PastePlan(FileAction.Move(moving, destination), null, false);
        }

        // Copied and pasted into their own folder: duplicates, "Name - Copy", as in Explorer.
        bool duplicate = sources.Any(s => InFolder(s, destination));
        return new PastePlan(FileAction.Copy(sources, destination, renameOnCollision: duplicate), null, false);

        static PastePlan Error(string message) => new(null, message, true);
        static PastePlan Info(string message) => new(null, message, false);
    }

    /// <summary>
    /// What dropping <paramref name="sources"/> on <paramref name="destination"/> does, by Explorer's
    /// rules: Ctrl copies, Shift moves, and otherwise it's a move within a drive and a copy between
    /// drives. True to move, false to copy, null if they can't go there.
    /// </summary>
    public static bool? DropMoves(IReadOnlyList<string> sources, string destination, bool ctrl, bool shift)
    {
        if (sources.Count == 0 || PathUtil.IsComputerRoot(destination)
            || sources.Any(s => PathUtil.IsSameOrInside(destination, s)))
        {
            return null;
        }
        var root = Path.GetPathRoot(destination);
        bool move = shift ? !ctrl : !ctrl && sources.All(s => PathUtil.SameLocation(Path.GetPathRoot(s), root));
        if (move && sources.All(s => InFolder(s, destination)))
            return null; // already there: a drag that ends where it began shouldn't do anything
        return move;
    }

    private static bool InFolder(string path, string folder) =>
        PathUtil.GetParent(Path.TrimEndingDirectorySeparator(path)) is { } parent
        && PathUtil.SameLocation(Path.TrimEndingDirectorySeparator(parent), Path.TrimEndingDirectorySeparator(folder));
}
