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

        var fields = output.Split('\0');
        for (int i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            if (field.StartsWith("## ", StringComparison.Ordinal))
            {
                status.ReadBranch(field[3..]);
                continue;
            }
            if (field.Length < 4)
                continue;
            char x = field[0], y = field[1];
            if (x is 'R' or 'C' || y is 'R' or 'C')
                i++; // the next field is the old name
            status.Add(field[3..], StateFor(x, y), prefix);
        }
        return status;
    }

    private static GitState StateFor(char x, char y) => (x, y) switch
    {
        ('!', _) => GitState.Ignored,
        ('?', _) => GitState.Untracked,
        ('U', _) or (_, 'U') or ('A', 'A') or ('D', 'D') => GitState.Conflicted,
        ('A', _) => GitState.Added,
        _ => GitState.Modified,
    };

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
