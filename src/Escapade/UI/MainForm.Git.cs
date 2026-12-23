using System.Runtime.InteropServices;
using Escapade.Core;
using C = Escapade.Core.CommandCatalog;

namespace Escapade.UI;

// Git commands. The git work itself is in GitRunner.
internal sealed partial class MainForm
{
    private const int ChangedFilesLimit = 200;

    private static readonly string CompareFolder = Path.Join(Path.GetTempPath(), "Escapade", "compare");

    private void RunGitCommand(string id) => RunGitCommand(_active, id, _active.GitTargets());

    private void RunGitCommand(FilePane pane, string id, IReadOnlyList<string> paths)
    {
        if (PathUtil.IsComputerRoot(pane.CurrentPath))
        {
            pane.ShowInfo("Go into a folder in a git repository first.");
            return;
        }
        switch (id)
        {
            case C.GitChangedFiles:
                ShowChangedFiles(pane);
                break;
            case C.GitOpenOnWeb:
                UseWebLink(pane, paths, copy: false);
                break;
            case C.GitCopyWebLink:
                UseWebLink(pane, paths, copy: true);
                break;
            case C.GitCompare:
                CompareWithLastCommit(pane, paths);
                break;
        }
    }

    /// <summary>Lists the repo's changed files in the palette, to go to one.</summary>
    private async void ShowChangedFiles(FilePane pane)
    {
        (string Root, List<GitChange> Changes)? found = null;
        bool asking = true;
        ShowPalette(Results, "");
        var palette = _palette;

        found = await GitRunner.ChangesAsync(pane.CurrentPath);
        asking = false;
        if (!IsDisposed && _palette == palette)
            palette?.Requery();

        PaletteResults Results(string query)
        {
            if (asking)
                return new PaletteResults([new PaletteItem("Asking git…", null, null, [], [], _ => { })], "");
            if (found is not var (root, changes))
                return new PaletteResults([], "This folder isn't in a git repository, or git couldn't read it.");
            if (changes.Count == 0)
                return new PaletteResults([], $"Nothing has changed in {PathUtil.ShortName(root)}.");

            var words = Fuzzy.Words(query);
            var items = changes
                .Select(c => ChangeItem(words, root, c))
                .OfType<(int Score, PaletteItem Item)>()
                .OrderByDescending(i => words.Length > 0 ? i.Score : 0) // stable: otherwise git's order, by path
                .Take(ChangedFilesLimit)
                .Select(i => i.Item)
                .ToList();
            var count = changes.Count == 1 ? "1 changed file" : $"{changes.Count:N0} changed files";
            return new PaletteResults(items, $"{count} in {PathUtil.ShortName(root)}   ·   Enter goes to the file");
        }
    }

    private (int Score, PaletteItem Item)? ChangeItem(string[] words, string root, GitChange change)
    {
        var path = change.Path.TrimEnd('/');
        int nameStart = path.LastIndexOf('/') + 1;
        if (Fuzzy.Match(words, path, nameStart) is not { } match)
            return null;
        var folder = path[..Math.Max(0, nameStart - 1)];
        return (match.Score, new PaletteItem(path[nameStart..], folder, change.Description,
            match.Positions.Where(p => p >= nameStart).Select(p => p - nameStart).ToArray(),
            match.Positions.Where(p => p < folder.Length).ToArray(),
            target => GoToChange(Path.Join(root, path.Replace('/', '\\')), target)));
    }

    /// <summary>Goes to a changed file, or if it's gone, the nearest folder above it that's still there.</summary>
    private void GoToChange(string path, PaletteTarget target)
    {
        if (File.Exists(path))
        {
            GoToFile(Path.GetDirectoryName(path)!, Path.GetFileName(path), target);
            return;
        }
        var folder = path;
        while (!PathUtil.IsComputerRoot(folder) && !Directory.Exists(folder))
            folder = PathUtil.GetParent(folder) ?? PathUtil.ComputerRoot;
        JumpTo(folder, target);
        if (folder != path)
            _active.ShowInfo($"“{Path.GetFileName(path)}” has been deleted. This is where it was.");
    }

    private async void UseWebLink(FilePane pane, IReadOnlyList<string> paths, bool copy)
    {
        if (paths.Count != 1)
        {
            pane.ShowInfo("Select one file or folder to link to.");
            return;
        }
        var (url, problem) = await GitRunner.WebLinkAsync(paths[0]);
        if (IsDisposed)
            return;
        if (url is null)
        {
            pane.ShowInfo(problem!);
            return;
        }
        if (!copy)
        {
            if (ShellLauncher.Open(url, this) is { } error)
                pane.ShowError(error);
            return;
        }
        try
        {
            Clipboard.SetText(url);
            pane.ShowInfo($"Copied {url}");
        }
        catch (ExternalException ex)
        {
            pane.ShowError($"Couldn't use the clipboard: {ex.Message}");
        }
    }

    private async void CompareWithLastCommit(FilePane pane, IReadOnlyList<string> paths)
    {
        if (paths.Count != 1 || !File.Exists(paths[0]))
        {
            pane.ShowInfo("Select one file to compare.");
            return;
        }
        var file = paths[0];
        var name = Path.GetFileName(file);
        try
        {
            if (await GitRunner.CommittedAsync(file) is not { } committed)
            {
                if (!IsDisposed)
                    pane.ShowInfo($"“{name}” isn't in the last commit, so there's nothing to compare it with.");
                return;
            }
            string? error;
            if (await GitRunner.UserDiffToolAsync(Path.GetDirectoryName(file)!) is { } tool)
            {
                error = GitRunner.StartDiffTool(file, tool);
            }
            else
            {
                var folder = Directory.CreateDirectory(Path.Join(CompareFolder, Guid.NewGuid().ToString("N")[..8])).FullName;
                var before = Path.Join(folder, $"{Path.GetFileNameWithoutExtension(name)} (last commit){Path.GetExtension(name)}");
                await File.WriteAllBytesAsync(before, committed);
                File.SetAttributes(before, FileAttributes.ReadOnly); // so edits aren't made to the wrong side
                error = OpenInTargets.Compare(before, file);
            }
            if (error is not null && !IsDisposed)
                pane.ShowError(error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!IsDisposed)
                pane.ShowError($"Couldn't compare “{name}”: {ex.Message}");
        }
    }

    /// <summary>Deletes the copies made for comparing, once they're a day old.</summary>
    private static void ForgetOldComparisons()
    {
        try
        {
            if (!Directory.Exists(CompareFolder))
                return;
            foreach (var folder in new DirectoryInfo(CompareFolder).EnumerateDirectories())
            {
                if (folder.CreationTimeUtc > DateTime.UtcNow.AddDays(-1))
                    continue;
                foreach (var file in folder.EnumerateFiles())
                    file.Attributes = FileAttributes.Normal;
                folder.Delete(recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still open somewhere: next time.
        }
    }
}
