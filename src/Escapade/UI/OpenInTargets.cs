using System.ComponentModel;
using System.Diagnostics;

namespace Escapade.UI;

/// <summary>A program a folder can be opened in: a terminal, an editor, Explorer.</summary>
internal sealed record OpenInTarget(string Name, string Executable, Func<string, string> Arguments, bool RunInFolder = true);

/// <summary>The programs "Open Current Location In…" offers, limited to those installed.</summary>
internal static class OpenInTargets
{
    private static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static IReadOnlyList<OpenInTarget> Available()
    {
        var found = new List<OpenInTarget>();
        void Add(string name, string? exe, Func<string, string> args, bool runInFolder = true)
        {
            if (exe is not null)
                found.Add(new OpenInTarget(name, exe, args, runInFolder));
        }

        Add("Windows Terminal", Find("wt.exe", Path.Combine(LocalAppData, "Microsoft", "WindowsApps", "wt.exe")),
            folder => $"-d {Quote(folder)}");
        Add("PowerShell", Find("pwsh.exe", Path.Combine(ProgramFiles, "PowerShell", "7", "pwsh.exe")), _ => "");
        Add("Windows PowerShell", Find("powershell.exe"), _ => "");
        Add("Command Prompt", Find("cmd.exe"), _ => "");
        Add("Git Bash", Find("git-bash.exe", Path.Combine(ProgramFiles, "Git", "git-bash.exe")),
            folder => $"--cd={Quote(folder)}");
        Add("Visual Studio Code", FindVsCode(), Quote, runInFolder: false);
        Add("Visual Studio Code Insiders", FindVsCodeInsiders(), Quote, runInFolder: false);
        Add("File Explorer", Find("explorer.exe"), Quote, runInFolder: false);
        return found;
    }

    private static string? FindVsCode() => Find("Code.exe",
        Path.Combine(LocalAppData, "Programs", "Microsoft VS Code", "Code.exe"),
        Path.Combine(ProgramFiles, "Microsoft VS Code", "Code.exe"));

    private static string? FindVsCodeInsiders() => Find("Code - Insiders.exe",
        Path.Combine(LocalAppData, "Programs", "Microsoft VS Code Insiders", "Code - Insiders.exe"),
        Path.Combine(ProgramFiles, "Microsoft VS Code Insiders", "Code - Insiders.exe"));

    /// <summary>Shows two files side by side in VS Code. Returns an error message, or null on success.</summary>
    public static string? Compare(string before, string after)
    {
        if ((FindVsCodeInsiders() ?? FindVsCode()) is not { } code)
            return "Comparing needs VS Code, or a diff tool set in your git settings (diff.tool).";
        try
        {
            Process.Start(new ProcessStartInfo(code, ["--diff", before, after]) { UseShellExecute = false })?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return $"Couldn't open VS Code: {ex.Message}";
        }
    }

    /// <summary>Starts the target on the folder. Returns an error message, or null on success.</summary>
    public static string? Open(OpenInTarget target, string folder)
    {
        try
        {
            var info = new ProcessStartInfo(target.Executable, target.Arguments(folder))
            {
                UseShellExecute = false,
                WorkingDirectory = target.RunInFolder ? folder : "",
            };
            Process.Start(info)?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return $"Couldn't open {target.Name}: {ex.Message}";
        }
    }

    private static string Quote(string path) => $"\"{path.TrimEnd('\\')}\"";

    /// <summary>The first of the known install locations that exists, else the name's place on the PATH.</summary>
    private static string? Find(string exe, params string[] candidates)
    {
        foreach (var candidate in candidates)
            if (File.Exists(candidate))
                return candidate;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var path = Path.Combine(dir.Trim().Trim('"'), exe);
                if (File.Exists(path))
                    return path;
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry; skip it.
            }
        }
        var system = Path.Combine(Environment.SystemDirectory, exe);
        if (File.Exists(system))
            return system;
        var windows = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), exe);
        return File.Exists(windows) ? windows : null;
    }
}
