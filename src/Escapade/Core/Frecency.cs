namespace Escapade.Core;

/// <summary>
/// One remembered folder: how much it's been used directly (visits, and files opened in it), how much
/// credit its subfolders and their files have given it, and when each last happened. Both ranks decay.
/// </summary>
public sealed record FrecencyEntry(string Path, double Rank, DateTime LastVisitUtc, double ChildRank = 0, DateTime LastChildUtc = default);

/// <summary>
/// Folder visit history ranked by "frecency", zoxide's scheme: every visit adds 1 to a folder's
/// rank, the score weights that rank by how recently it was visited, and once the ranks add up
/// past <see cref="MaxTotal"/> they're all scaled down and the faded ones forgotten. So folders
/// you use a lot stay near the top, and a burst of visits to a folder fades once you move on.
/// </summary>
public sealed class Frecency
{
    public const double MaxTotal = 10_000;

    private readonly Dictionary<string, FrecencyEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private double _total;

    public Frecency(IEnumerable<FrecencyEntry>? entries = null)
    {
        foreach (var entry in entries ?? [])
        {
            if (entry.Path.Length > 0 && entry.Rank + entry.ChildRank > 0 && !_entries.ContainsKey(entry.Path))
            {
                _entries[entry.Path] = entry;
                _total += entry.Rank + entry.ChildRank;
            }
        }
    }

    public int Count => _entries.Count;

    public IEnumerable<FrecencyEntry> Entries => _entries.Values;

    /// <summary>What a file opened in a folder counts for, relative to a visit to that folder.</summary>
    private const double FileOpenWeight = 0.5;

    /// <summary>The share of a use that its folder's parent is credited with; it halves for each level further up.</summary>
    private const double ChildCredit = 0.5;

    /// <summary>The folder was visited: it gains a rank, and its ancestors gain a share for having it beneath them.</summary>
    public void Visit(string path, DateTime nowUtc)
    {
        if (PathUtil.IsComputerRoot(path))
            return;
        AddUse(path, 1, nowUtc);
    }

    /// <summary>A file was opened: its folder gains a little, and the folders above it a share of that.</summary>
    public void FileOpened(string filePath, DateTime nowUtc)
    {
        if (Path.GetDirectoryName(filePath) is { Length: > 0 } folder)
            AddUse(folder, FileOpenWeight, nowUtc);
    }

    private void AddUse(string path, double amount, DateTime nowUtc)
    {
        _entries[path] = _entries.TryGetValue(path, out var entry)
            ? entry with { Rank = entry.Rank + amount, LastVisitUtc = nowUtc }
            : new FrecencyEntry(path, amount, nowUtc);
        _total += amount;

        double credit = amount * ChildCredit;
        for (var parent = Path.GetDirectoryName(path); !string.IsNullOrEmpty(parent) && credit >= 0.02; parent = Path.GetDirectoryName(parent))
        {
            _entries[parent] = _entries.TryGetValue(parent, out var up)
                ? up with { ChildRank = up.ChildRank + credit, LastChildUtc = nowUtc }
                : new FrecencyEntry(parent, 0, default, credit, nowUtc);
            _total += credit;
            credit *= 0.5;
        }
        if (_total > MaxTotal)
            Age();
    }

    public bool Remove(string path)
    {
        if (!_entries.Remove(path, out var entry))
            return false;
        _total -= entry.Rank + entry.ChildRank;
        return true;
    }

    public double Score(string path, DateTime nowUtc) =>
        _entries.TryGetValue(path, out var entry) ? Score(entry, nowUtc) : 0;

    public static double Score(FrecencyEntry entry, DateTime nowUtc)
    {
        var age = nowUtc - entry.LastVisitUtc;
        double weight = age < TimeSpan.FromHours(1) ? 4
            : age < TimeSpan.FromDays(1) ? 2
            : age < TimeSpan.FromDays(7) ? 0.5
            : 0.25;
        return entry.Rank * weight;
    }

    /// <summary>Every folder that's been visited or had a file opened in it, best first.</summary>
    public List<(FrecencyEntry Entry, double Score)> Ranked(DateTime nowUtc) =>
        _entries.Values
            .Where(e => e.Rank > 0)
            .Select(e => (e, Score(e, nowUtc)))
            .OrderByDescending(x => x.Item2)
            .ThenByDescending(x => x.e.LastVisitUtc)
            .ToList();

    /// <summary>
    /// Folders worth bookmarking, best first: those used the most, counting visits, files opened in them
    /// and the use of everything beneath them, so a project folder you only ever work inside still counts.
    /// <paramref name="skip"/> drops the ones that make no sense to suggest (already bookmarked, drives…).
    /// </summary>
    public List<FrecencyEntry> Suggest(DateTime nowUtc, Func<string, bool> skip, int count, double minimum = 3) =>
        _entries.Values
            .Where(e => !skip(e.Path))
            .Select(e => (Entry: e, Score: SuggestionScore(e, nowUtc)))
            .Where(x => x.Score >= minimum)
            .OrderByDescending(x => x.Score)
            .Take(count)
            .Select(x => x.Entry)
            .ToList();

    private static double SuggestionScore(FrecencyEntry entry, DateTime nowUtc)
    {
        var last = entry.LastVisitUtc > entry.LastChildUtc ? entry.LastVisitUtc : entry.LastChildUtc;
        return Score(entry with { Rank = entry.Rank + entry.ChildRank, LastVisitUtc = last }, nowUtc);
    }

    private void Age()
    {
        double factor = 0.9 * MaxTotal / _total;
        _total = 0;
        foreach (var entry in _entries.Values.ToList())
        {
            double rank = entry.Rank * factor, child = entry.ChildRank * factor;
            if (rank + child < 1)
            {
                _entries.Remove(entry.Path);
            }
            else
            {
                _entries[entry.Path] = entry with { Rank = rank, ChildRank = child };
                _total += rank + child;
            }
        }
    }
}
