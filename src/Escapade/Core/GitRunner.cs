using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Escapade.Core;

/// <summary>Runs git to find out a folder's status, off the UI thread.</summary>
public static class GitRunner
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static readonly Lazy<string?> Git = new(FindGit);

    /// <summary>The folder's status, or null if it isn't in a repo, git isn't installed, or git reports a problem.</summary>
    public static Task<GitStatus?> StatusAsync(string folder, CancellationToken token) =>
        Task.Run(() => RunAsync(folder, token), token);

    private static async Task<GitStatus?> RunAsync(string folder, CancellationToken token)
    {
        if (PathUtil.IsComputerRoot(folder) || Git.Value is not { } git || GitRepo.FindRoot(folder, Path.Exists) is not { } root)
            return null;

        var start = new ProcessStartInfo(git)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var arg in (string[])
        [
            "--no-optional-locks",        // never write the index: the folder watcher would see it, and the user's own git may want it
            "-c", "core.fsmonitor=false", // a repo's config can name a program here; browsing mustn't run it
            "-C", folder,
            "status", "--porcelain=v1", "-z", "--branch", "--untracked-files=normal", "--ignored=matching", "--", ".",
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
                var output = await process.StandardOutput.ReadToEndAsync(limit.Token);
                await errors;
                await process.WaitForExitAsync(limit.Token);
                var relative = Path.GetRelativePath(root, folder);
                return process.ExitCode == 0 ? GitStatus.Parse(output, relative == "." ? "" : relative) : null;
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
