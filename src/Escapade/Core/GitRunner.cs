using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Escapade.Core;

/// <summary>Asks git about folders, off the UI thread.</summary>
public static class GitRunner
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static readonly Lazy<string?> Git = new(FindGit);

    /// <summary>The folder's status, or null if it isn't in a repo, git isn't installed, or git reports a problem.</summary>
    public static Task<GitStatus?> StatusAsync(string folder, CancellationToken token) =>
        Task.Run(async () =>
        {
            if (await RunAsync(folder, ["status", "--porcelain=v1", "-z", "--branch", "--untracked-files=normal", "--ignored=matching", "--", "."],
                    token) is not var (output, root))
            {
                return null;
            }
            var relative = Path.GetRelativePath(root, folder);
            return GitStatus.Parse(output, relative == "." ? "" : relative);
        }, token);

    /// <summary>
    /// What .gitignore leaves out below a folder: relative paths with forward slashes. An ignored
    /// folder is listed without its contents. Null if git can't say, as in <see cref="StatusAsync"/>.
    /// </summary>
    public static Task<HashSet<string>?> IgnoredAsync(string folder, CancellationToken token) =>
        Task.Run(async () =>
        {
            if (await RunAsync(folder, ["ls-files", "-z", "--others", "--ignored", "--exclude-standard", "--directory"], token) is not var (output, _))
                return null;
            return output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.TrimEnd('/'))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }, token);

    /// <summary>Every changed file in the folder's repo, and the repo's root. Null if git can't say.</summary>
    public static Task<(string Root, List<GitChange> Changes)?> ChangesAsync(string folder, CancellationToken token = default) =>
        Task.Run(async () =>
        {
            if (FindRoot(folder) is not { } root
                || await RunAsync(root, ["status", "--porcelain=v1", "-z", "--untracked-files=all"], token) is not var (output, _))
            {
                return ((string, List<GitChange>)?)null;
            }
            return (root, GitStatus.ParseChanges(output));
        }, token);

    /// <summary>A file's contents in the last commit, with line endings as they'd be on disk. Null if it isn't in it.</summary>
    public static Task<byte[]?> CommittedAsync(string file, CancellationToken token = default) =>
        Task.Run(async () =>
        {
            if (Path.GetDirectoryName(file) is not { } folder || FindRoot(folder) is not { } root)
                return null;
            return (await RunBytesAsync(root, ["cat-file", "--filters", $"HEAD:{RepoPath(root, file)}"], token))?.Output;
        }, token);

    /// <summary>The web page for a file or folder on the branch's upstream, or why there isn't one.</summary>
    public static Task<(string? Url, string? Problem)> WebLinkAsync(string path, CancellationToken token = default) =>
        Task.Run<(string? Url, string? Problem)>(async () =>
        {
            // From the folder it's in, as the path itself may be a file. A repo's root is its own repo, not its parent's.
            var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            if (folder is null || FindRoot(folder) is not { } root)
                return (null, "This isn't in a git repository.");
            if (await RunAsync(root, ["symbolic-ref", "-q", "HEAD"], token) is not var (head, _))
                return (null, "No branch is checked out, so there's nothing to link to.");
            var format = "--format=%(upstream)%00%(upstream:remotename)%00%(upstream:remoteref)";
            if (await RunAsync(root, ["for-each-ref", format, head.Trim()], token) is not var (found, _)
                || found.Trim('\r', '\n').Split('\0') is not [{ Length: > 0 } upstream, var remote, var remoteRef])
            {
                return (null, "This branch hasn't been pushed, so it has no page yet.");
            }
            if (await RunAsync(root, ["remote", "get-url", remote], token) is not var (url, _))
                return (null, $"Git has no address for the remote “{remote}”.");
            if (RemoteUrl.Parse(url) is not { } site)
                return (null, "Only links to GitHub and GitLab are supported.");

            var relative = RepoPath(root, path);
            if (await RunAsync(root, ["cat-file", "-t", $"{upstream}:{relative}"], token) is not var (type, _))
                return (null, $"“{PathUtil.ShortName(path)}” isn't in the pushed version of this branch.");
            const string Heads = "refs/heads/";
            var branch = remoteRef.StartsWith(Heads, StringComparison.Ordinal) ? remoteRef[Heads.Length..] : remoteRef;
            return (site.Page(branch, relative, isFile: type.Trim() == "blob"), null);
        }, token);

    /// <summary>
    /// The diff tool in the user's own git settings. Null if there isn't one, or if the repo sets up
    /// diff tools of its own: those are programs of the repo's choosing.
    /// </summary>
    public static Task<string?> UserDiffToolAsync(string folder, CancellationToken token = default) =>
        Task.Run(async () =>
        {
            if (await RunAsync(folder, ["config", "--global", "--get", "diff.tool"], token) is not var (tool, _) || tool.Trim().Length == 0)
                return null;
            var own = await RunAsync(folder, ["config", "--local", "--includes", "--get-regexp", @"^(difftool|mergetool)\."], token);
            return own is null ? tool.Trim() : null;
        }, token);

    /// <summary>Starts the user's diff tool on a file, against the last commit. Returns the error, if any.</summary>
    public static string? StartDiffTool(string file, string tool)
    {
        if (Git.Value is not { } git || Path.GetDirectoryName(file) is not { } folder)
            return "Git isn't installed.";
        try
        {
            // With a window, as some diff tools run in the console.
            var start = new ProcessStartInfo(git, ["--literal-pathspecs", "-C", folder, "difftool", "--no-prompt", $"--tool={tool}", "HEAD", "--", Path.GetFileName(file)])
            {
                UseShellExecute = false,
            };
            Process.Start(start)?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return ex.Message;
        }
    }

    private static string? FindRoot(string folder) => GitRepo.FindRoot(folder, Path.Exists);

    /// <summary>A path as git writes it: from the repo root, with forward slashes. Empty for the root.</summary>
    private static string RepoPath(string root, string path) =>
        Path.GetRelativePath(root, path) is not "." and var relative ? relative.Replace('\\', '/') : "";

    private static async Task<(string Output, string Root)?> RunAsync(string folder, string[] arguments, CancellationToken token) =>
        await RunBytesAsync(folder, arguments, token) is var (output, root) ? (Encoding.UTF8.GetString(output), root) : null;

    /// <summary>Runs git in a folder. Null if it isn't in a repo, or git is missing, fails or takes too long.</summary>
    private static async Task<(byte[] Output, string Root)?> RunBytesAsync(string folder, string[] arguments, CancellationToken token)
    {
        if (PathUtil.IsComputerRoot(folder) || Git.Value is not { } git || FindRoot(folder) is not { } root)
            return null;

        var start = new ProcessStartInfo(git)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in (string[])
        [
            "--no-optional-locks",        // never write the index: the folder watcher would see it, and the user's own git may want it
            "-c", "core.fsmonitor=false", // a repo's config can name a program here; browsing mustn't run it
            "-C", folder,
            .. arguments,
        ])
        {
            start.ArgumentList.Add(arg);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(Timeout);
        try
        {
            using var process = Process.Start(start);
            if (process is null)
                return null;
            try
            {
                var errors = process.StandardError.ReadToEndAsync(limit.Token);
                using var output = new MemoryStream();
                await process.StandardOutput.BaseStream.CopyToAsync(output, limit.Token);
                await errors;
                await process.WaitForExitAsync(limit.Token);
                return process.ExitCode == 0 ? (output.ToArray(), root) : null;
            }
            catch (OperationCanceledException)
            {
                Kill(process);
                token.ThrowIfCancellationRequested();
                return null; // took too long
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or AggregateException)
        {
            // Already gone.
        }
    }

    /// <summary>git.exe from PATH. Looked up here because Windows would try the current folder first.</summary>
    private static string? FindGit() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .Select(d => Path.Join(d, "git.exe"))
            .FirstOrDefault(File.Exists);
}
