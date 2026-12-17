using System.Windows.Forms;
using Escapade.Core;

namespace Escapade.Tests;

public class FileClipboardTests
{
    [Theory]
    [InlineData(true, 2)]  // cut: move
    [InlineData(false, 5)] // copy: copy|link, as Explorer writes it
    public void EncodesTheDropEffectLikeExplorer(bool cut, int expected) =>
        Assert.Equal(BitConverter.GetBytes(expected), FileClipboard.EncodeDropEffect(cut));

    [Theory]
    [InlineData(2, true)]
    [InlineData(2 | 4, true)]  // move|link
    [InlineData(5, false)]
    [InlineData(1, false)]
    [InlineData(7, false)]     // copy, move or link: ambiguous, so the harmless copy
    [InlineData(0, false)]
    public void ReadsCutOnlyFromAPlainMove(int effect, bool cut) =>
        Assert.Equal(cut, FileClipboard.IsCut(BitConverter.GetBytes(effect)));

    [Fact]
    public void AMissingOrShortEffectMeansCopy()
    {
        Assert.False(FileClipboard.IsCut([]));
        Assert.False(FileClipboard.IsCut([2, 0]));
    }

    [Fact]
    public void RoundTripsThroughTheEncoding()
    {
        Assert.True(FileClipboard.IsCut(FileClipboard.EncodeDropEffect(cut: true)));
        Assert.False(FileClipboard.IsCut(FileClipboard.EncodeDropEffect(cut: false)));
    }

    [Fact]
    public void CopyIntoAnotherFolderIsAPlainCopy()
    {
        var plan = FileClipboard.Plan([@"C:\a\one.txt", @"C:\a\two"], @"C:\b", cut: false);

        var action = Assert.IsType<FileAction>(plan.Action);
        Assert.Equal(ActionKind.Copy, action.Kind);
        Assert.Equal(@"C:\b", action.Target);
        Assert.Equal([@"C:\a\one.txt", @"C:\a\two"], action.Sources);
        Assert.False(action.RenameOnCollision); // a clash there asks Replace or Skip, as in Explorer
    }

    [Fact]
    public void CopyIntoItsOwnFolderMakesDuplicates()
    {
        var plan = FileClipboard.Plan([@"C:\a\one.txt"], @"C:\A\", cut: false);

        var action = Assert.IsType<FileAction>(plan.Action);
        Assert.Equal(ActionKind.Copy, action.Kind);
        Assert.True(action.RenameOnCollision); // "one - Copy.txt", not a conflict dialog
    }

    [Fact]
    public void CutIntoAnotherFolderIsAMove()
    {
        var plan = FileClipboard.Plan([@"C:\a\one.txt"], @"D:\b", cut: true);

        var action = Assert.IsType<FileAction>(plan.Action);
        Assert.Equal(ActionKind.Move, action.Kind);
        Assert.Equal(@"D:\b", action.Target);
    }

    [Fact]
    public void CutBackIntoItsOwnFolderDoesNothing()
    {
        var plan = FileClipboard.Plan([@"C:\a\one.txt", @"C:\a\two"], @"c:\a", cut: true);

        Assert.Null(plan.Action);
        Assert.False(plan.IsError);
        Assert.NotNull(plan.Message);
    }

    [Fact]
    public void CutFromSeveralFoldersMovesOnlyWhatIsElsewhere()
    {
        var plan = FileClipboard.Plan([@"C:\a\one.txt", @"C:\b\two.txt"], @"C:\a", cut: true);

        var action = Assert.IsType<FileAction>(plan.Action);
        Assert.Equal([@"C:\b\two.txt"], action.Sources);
    }

    [Theory]
    [InlineData(@"C:\a\folder", @"C:\a\folder")]
    [InlineData(@"C:\a\folder", @"C:\a\folder\inner")]
    [InlineData(@"C:\a\folder", @"C:\A\FOLDER\inner\deeper")]
    public void RefusesToPasteAFolderIntoItself(string source, string destination)
    {
        foreach (bool cut in new[] { false, true })
        {
            var plan = FileClipboard.Plan([source], destination, cut);
            Assert.Null(plan.Action);
            Assert.True(plan.IsError);
            Assert.Contains("into itself", plan.Message);
        }
    }

    [Fact]
    public void AFolderWithAPrefixOfTheNameIsNotInside()
    {
        // C:\a\folder2 is not inside C:\a\folder.
        var plan = FileClipboard.Plan([@"C:\a\folder"], @"C:\a\folder2", cut: false);
        Assert.NotNull(plan.Action);
    }

    [Fact]
    public void NothingToPasteIntoThisPC()
    {
        var plan = FileClipboard.Plan([@"C:\a\one.txt"], PathUtil.ComputerRoot, cut: false);
        Assert.Null(plan.Action);
        Assert.True(plan.IsError);
    }

    [Fact]
    public void ClipboardKeysAreFileListCommands()
    {
        // In the path bar, Ctrl+C / Ctrl+V must keep copying and pasting text.
        var keymap = Keymap.Defaults(CommandCatalog.All);
        foreach (var (keys, id) in new[]
        {
            (Keys.Control | Keys.C, CommandCatalog.Copy),
            (Keys.Control | Keys.X, CommandCatalog.Cut),
            (Keys.Control | Keys.V, CommandCatalog.Paste),
            (Keys.Control | Keys.Insert, CommandCatalog.Copy),
            (Keys.Shift | Keys.Insert, CommandCatalog.Paste),
        })
        {
            Assert.True(keymap.TryGetCommand(keys, out var command));
            Assert.Equal(id, command);
            Assert.Equal(CommandContext.FileList, CommandCatalog.All.Single(c => c.Id == id).Context);
        }
    }
}

public class IsSameOrInsideTests
{
    [Theory]
    [InlineData(@"C:\a", @"C:\a", true)]
    [InlineData(@"C:\a\", @"C:\A", true)]
    [InlineData(@"C:\a\b", @"C:\a", true)]
    [InlineData(@"C:\a\b\c", @"c:\A\", true)]
    [InlineData(@"C:\ab", @"C:\a", false)]
    [InlineData(@"C:\a", @"C:\a\b", false)]
    [InlineData(@"D:\a", @"C:\a", false)]
    [InlineData(@"C:\a", @"C:\", true)]
    public void Works(string path, string folder, bool expected) =>
        Assert.Equal(expected, PathUtil.IsSameOrInside(path, folder));
}
