using System.Text.RegularExpressions;

namespace Escapade.Core;

/// <summary>An item's state in git. In order of importance: a folder shows the highest of what's inside it.</summary>
public enum GitState
{
    None,
    Ignored,
    Untracked,
    Added,
    Modified,
    Conflicted,
}

/// <summary>One changed file, as <c>git status</c> lists it.</summary>
/// <param name="Path">From the repo root, with forward slashes. Ends with one if it's a folder (a repo inside this one).</param>
/// <param name="OldPath">Where it was, if it was renamed.</param>
/// <param name="Index">Git's letter for what's staged, or a space.</param>
/// <param name="WorkTree">Git's letter for what isn't staged yet, or a space.</param>
public sealed record GitChange(string Path, string? OldPath, char Index, char WorkTree)
{
    public GitState State => (Index, WorkTree) switch
    {
        ('!', _) => GitState.Ignored,
        ('?', _) => GitState.Untracked,
        ('U', _) or (_, 'U') or ('A', 'A') or ('D', 'D') => GitState.Conflicted,
        ('A', _) => GitState.Added,
        _ => GitState.Modified,
    };

    /// <summary>"Modified, staged"</summary>
    public string Description
    {
        get
        {
            if (State is GitState.Conflicted)
                return "Conflict";
            if (State is GitState.Untracked or GitState.Ignored)
                return State.ToString();
            var what = OldPath is not null ? "Renamed"
                : Index == 'D' || WorkTree == 'D' ? "Deleted"
                : State.ToString();
            return Index == ' ' ? what : WorkTree == ' ' ? $"{what}, staged" : $"{what}, partly staged";
        }
    }
}

/// <summary>What git says about one folder's items, and the branch. Parsed from <c>git status</c>.</summary>
public sealed partial class GitStatus
{
    private readonly Dictionary<string, GitState> _states = new(StringComparer.OrdinalIgnoreCase);
    private GitState _whole; // the folder is itself inside something untracked or ignored

    /// <summary>The branch, or "detached" when no branch is checked out.</summary>
    public string Branch { get; private set; } = "";
    public int Ahead { get; private set; }
    public int Behind { get; private set; }

    /// <summary>"main ↑1 ↓2"</summary>
    public string BranchText => Branch + (Ahead > 0 ? $" ↑{Ahead}" : "") + (Behind > 0 ? $" ↓{Behind}" : "");

    /// <summary>The folder is itself inside something ignored, so everything in it is.</summary>
    public bool FolderIgnored => _whole == GitState.Ignored;

    public GitState StateOf(string name) => _states.TryGetValue(name, out var state) ? state : _whole;

    [GeneratedRegex(@"\[(?:ahead (?<ahead>\d+))?(?:, )?(?:behind (?<behind>\d+))?\]$")]
    private static partial Regex Tracking();

    /// <summary>Reads the output of <c>git status --porcelain=v1 -z --branch --ignored</c>.</summary>
    /// <param name="folder">The folder shown, relative to the repo root. Empty for the root itself.</param>
    public static GitStatus Parse(string output, string folder)
    {
        var status = new GitStatus();
        var prefix = folder.Replace('\\', '/').Trim('/');
        if (prefix.Length > 0)
            prefix += "/";

        foreach (var field in output.Split('\0'))
        {
            if (field.StartsWith("## ", StringComparison.Ordinal))
            {
                status.ReadBranch(field[3..]);
                break;
            }
        }
        foreach (var change in ParseChanges(output))
            status.Add(change.Path, change.State, prefix);
        return status;
    }

    /// <summary>Every item in the output of <c>git status --porcelain=v1 -z</c>, in git's order.</summary>
    public static List<GitChange> ParseChanges(string output)
    {
        var changes = new List<GitChange>();
        var fields = output.Split('\0');
        for (int i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            if (field.Length < 4 || field.StartsWith("## ", StringComparison.Ordinal))
                continue;
            char x = field[0], y = field[1];
            string? old = null;
            if ((x is 'R' or 'C' || y is 'R' or 'C') && i + 1 < fields.Length)
                old = fields[++i]; // the next field is the old name
            changes.Add(new GitChange(field[3..], old, x, y));
        }
        return changes;
    }

    private void Add(string path, GitState state, string prefix)
    {
        // An untracked or ignored folder is listed as "dir/", without what's in it.
        if (prefix.Length > 0 && path.EndsWith('/') && prefix.StartsWith(path, StringComparison.OrdinalIgnoreCase))
        {
            _whole = state;
            return;
        }
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return;

        var rest = path[prefix.Length..].TrimEnd('/');
        int slash = rest.IndexOf('/');
        if (slash >= 0)
        {
            // Something deeper: it marks the folder it's in, unless it's merely ignored.
            if (state == GitState.Ignored)
                return;
            if (state == GitState.Added)
                state = GitState.Modified;
            rest = rest[..slash];
        }
        if (!_states.TryGetValue(rest, out var known) || state > known)
            _states[rest] = state;
    }

    private void ReadBranch(string header)
    {
        const string Unborn = "No commits yet on ";
        if (header.StartsWith(Unborn, StringComparison.Ordinal))
            header = header[Unborn.Length..];
        if (header.StartsWith("HEAD (no branch)", StringComparison.Ordinal))
        {
            Branch = "detached";
            return;
        }
        if (Tracking().Match(header) is { Success: true } match)
        {
            Ahead = match.Groups["ahead"].Success ? int.Parse(match.Groups["ahead"].Value) : 0;
            Behind = match.Groups["behind"].Success ? int.Parse(match.Groups["behind"].Value) : 0;
        }
        int upstream = header.IndexOf("...", StringComparison.Ordinal); // not allowed in a branch name
        Branch = upstream >= 0 ? header[..upstream] : header;
    }
}
