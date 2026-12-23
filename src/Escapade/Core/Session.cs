namespace Escapade.Core;

/// <summary>
/// One tab: a folder with its own back/forward history, plus what was selected and scrolled to
/// when the user last left it, so switching back (or restarting) puts everything where it was.
/// </summary>
public sealed class TabState
{
    public TabState(string location)
    {
        History = new NavigationHistory();
        History.Push(location);
    }

    public TabState(NavigationHistory history) => History = history;

    public NavigationHistory History { get; private set; }

    /// <summary>The folder shown: the history's current entry.</summary>
    public string Location => History.Current?.Location ?? PathUtil.ComputerRoot;

    public List<string> Selected { get; set; } = [];
    public bool SelectedAll { get; set; }
    public string? Focus { get; set; }
    public string? Top { get; set; }

    /// <summary>When this tab was last the one in use, for Ctrl+Tab's most-recent-first order.</summary>
    public DateTime LastActiveUtc { get; set; }

    /// <summary>Only here because a pane can't be empty: tabs moved in replace it, unless it's been used since.</summary>
    public bool IsPlaceholder
    {
        get => field && !History.CanGoBack;
        init;
    }
}

/// <summary>A pane's tabs, which one is showing, and the recently closed ones (for Ctrl+Shift+T).</summary>
public sealed class PaneTabs
{
    private const int ClosedLimit = 25;
    private readonly List<TabState> _tabs = [];
    private readonly List<(TabState Tab, int Index)> _closed = [];
    private readonly HashSet<TabState> _selected = [];
    private int _active;

    public PaneTabs(string location) : this([new TabState(location)], 0)
    {
    }

    public PaneTabs(IEnumerable<TabState> tabs, int active)
    {
        _tabs.AddRange(tabs);
        if (_tabs.Count == 0)
            _tabs.Add(new TabState(PathUtil.ComputerRoot));
        _active = Math.Clamp(active, 0, _tabs.Count - 1);
    }

    public IReadOnlyList<TabState> Tabs => _tabs;
    public int Count => _tabs.Count;
    public TabState Active => _tabs[_active];

    public int ActiveIndex
    {
        get => _active;
        set
        {
            _active = Math.Clamp(value, 0, _tabs.Count - 1);
            _selected.Clear();
        }
    }

    public bool HasClosed => _closed.Count > 0;

    public int IndexOf(TabState tab) => _tabs.IndexOf(tab);

    /// <summary>
    /// Tabs picked with Ctrl or Shift+click to act on together, in tab order. Empty when there's
    /// only the active tab. Going to a tab, or opening one, ends the selection.
    /// </summary>
    public IReadOnlyList<TabState> Selected => _tabs.Where(_selected.Contains).ToList();

    public bool IsSelected(int index) => (uint)index < (uint)_tabs.Count && _selected.Contains(_tabs[index]);

    /// <summary>Ctrl+click: adds or removes a tab. A new selection starts with the active tab in it, as in browsers.</summary>
    public void ToggleSelected(int index)
    {
        if ((uint)index >= (uint)_tabs.Count)
            return;
        if (_selected.Count == 0)
            _selected.Add(Active);
        if (!_selected.Remove(_tabs[index]))
            _selected.Add(_tabs[index]);
        DropTrivialSelection();
    }

    /// <summary>Shift+click: selects everything from the active tab to this one.</summary>
    public void SelectTo(int index)
    {
        if ((uint)index >= (uint)_tabs.Count)
            return;
        _selected.Clear();
        for (int i = Math.Min(index, _active); i <= Math.Max(index, _active); i++)
            _selected.Add(_tabs[i]);
        DropTrivialSelection();
    }

    public void ClearSelection() => _selected.Clear();

    /// <summary>Just the active tab is the same as no selection.</summary>
    private void DropTrivialSelection()
    {
        if (_selected.Count == 1 && _selected.Contains(Active))
            _selected.Clear();
    }

    /// <summary>Adds a tab just after the active one and makes it active.</summary>
    public TabState Add(TabState tab)
    {
        _selected.Clear();
        _active = _tabs.Count == 0 ? 0 : _active + 1;
        _tabs.Insert(_active, tab);
        return tab;
    }

    public TabState Add(string location) => Add(new TabState(location));

    /// <summary>Adds tabs after the active one in input order and activates the last added tab.</summary>
    public int AddRange(IEnumerable<string> locations)
    {
        int added = 0;
        foreach (var location in locations)
        {
            Add(location);
            added++;
        }
        return added;
    }

    /// <summary>
    /// Closes a tab, remembering it for <see cref="ReopenClosed"/>. The last tab can't be closed:
    /// returns null. Closing the active tab activates its right-hand neighbour (else the left).
    /// </summary>
    public TabState? Close(int index) => Remove(index, remember: true);

    /// <summary>Takes a tab out (to move it elsewhere) without remembering it as closed.</summary>
    public TabState? Remove(int index, bool remember = false)
    {
        if (_tabs.Count <= 1 || (uint)index >= (uint)_tabs.Count)
            return null;
        var tab = _tabs[index];
        _tabs.RemoveAt(index);
        if (index < _active || _active >= _tabs.Count)
            _active--;
        _selected.Remove(tab);
        DropTrivialSelection();
        if (remember)
        {
            _closed.Add((tab, index));
            if (_closed.Count > ClosedLimit)
                _closed.RemoveAt(0);
        }
        return tab;
    }

    /// <summary>
    /// Takes out several tabs at once, to move them elsewhere, and returns them in tab order. If
    /// that's all of them, a tab at <paramref name="fallback"/> takes their place, as a pane is never empty.
    /// </summary>
    public List<TabState> Extract(IReadOnlyCollection<TabState> tabs, string fallback)
    {
        var taken = _tabs.Where(tabs.Contains).ToList();
        if (taken.Count == _tabs.Count)
            _tabs.Add(new TabState(fallback) { IsPlaceholder = true }); // last, so it's what's left once the others go
        foreach (var tab in taken)
            Remove(_tabs.IndexOf(tab));
        return taken;
    }

    /// <summary>Puts existing tabs in at <paramref name="index"/>. The active tab stays active, unless it was a placeholder.</summary>
    public void InsertRange(int index, IReadOnlyList<TabState> tabs)
    {
        if (tabs.Count == 0)
            return;
        _selected.Clear();
        index = Math.Clamp(index, 0, _tabs.Count);
        if (_tabs is [{ IsPlaceholder: true }])
        {
            _tabs.Clear();
            index = _active = 0;
        }
        else if (index <= _active)
        {
            _active += tabs.Count;
        }
        _tabs.InsertRange(index, tabs);
    }

    /// <summary>
    /// Moves tabs within the pane so they sit together, in tab order, before the tab now at
    /// <paramref name="index"/> (or last, for the count). The active tab and selection don't change.
    /// </summary>
    public void Reorder(IReadOnlyCollection<TabState> tabs, int index)
    {
        var active = Active;
        var moving = _tabs.Where(tabs.Contains).ToList();
        index = Math.Clamp(index, 0, _tabs.Count);
        index -= _tabs.Take(index).Count(tabs.Contains);
        _tabs.RemoveAll(tabs.Contains);
        _tabs.InsertRange(index, moving);
        _active = _tabs.IndexOf(active);
    }

    /// <summary>Brings back the most recently closed tab, where it was, and activates it.</summary>
    public TabState? ReopenClosed()
    {
        if (_closed.Count == 0)
            return null;
        var (tab, index) = _closed[^1];
        _closed.RemoveAt(_closed.Count - 1);
        index = Math.Min(index, _tabs.Count);
        _tabs.Insert(index, tab);
        _active = index;
        _selected.Clear();
        return tab;
    }
}

public sealed class Workspace(string name, PaneTabs left, PaneTabs right)
{
    public string Name { get; set; } = name;

    /// <summary>The git repository this workspace belongs to, if it was made for one.</summary>
    public string? Root { get; set; }

    public PaneTabs Left { get; } = left;
    public PaneTabs Right { get; } = right;
    public bool LeftCollapsed { get; set; }

    /// <summary>Left pane width as a fraction of the window.</summary>
    public double SplitRatio { get; set; } = 0.5;

    /// <summary>0 for the left pane, 1 for the right.</summary>
    public int ActivePane { get; set; }

    public PaneTabs Pane(int side) => side == 0 ? Left : Right;

    public IEnumerable<(int Pane, int Index, TabState Tab)> AllTabs()
    {
        for (int side = 0; side < 2; side++)
        {
            var pane = Pane(side);
            for (int i = 0; i < pane.Count; i++)
                yield return (side, i, pane.Tabs[i]);
        }
    }

    /// <summary>Takes in tabs moved from another workspace, at the end of the pane that was last in use here.</summary>
    public void Receive(IReadOnlyList<TabState> tabs)
    {
        var pane = LeftCollapsed ? Right : Pane(ActivePane);
        pane.InsertRange(pane.Count, tabs);
    }

    /// <summary>
    /// Moves tabs, from either pane, out into a new workspace: all in its right pane, with the left
    /// one collapsed. They keep their history, selection and scroll position. Null if none are here.
    /// </summary>
    /// <param name="fallback">The folder for a pane left without tabs: here, and the new workspace's hidden left one.</param>
    public Workspace? SplitOff(string name, IReadOnlyCollection<TabState> tabs, string fallback)
    {
        var inUse = Pane(ActivePane).Active;
        var moved = Left.Extract(tabs, fallback);
        moved.AddRange(Right.Extract(tabs, fallback));
        if (moved.Count == 0)
            return null;
        var active = moved.Contains(inUse) ? inUse : moved.MaxBy(t => t.LastActiveUtc)!;
        return new Workspace(name, new PaneTabs(fallback), new PaneTabs(moved, moved.IndexOf(active)))
        {
            LeftCollapsed = true,
            ActivePane = 1,
            SplitRatio = SplitRatio,
        };
    }

    /// <summary>
    /// The tab showing <paramref name="location"/>, for duplicate detection: the most recently
    /// used one if there are several, optionally only within one pane.
    /// </summary>
    public (int Pane, int Index)? FindTab(string location, int? onlyPane = null) =>
        AllTabs()
            .Where(t => (onlyPane is null || t.Pane == onlyPane) && PathUtil.SameLocation(t.Tab.Location, location))
            .OrderByDescending(t => t.Tab.LastActiveUtc)
            .Select(t => ((int, int)?)(t.Pane, t.Index))
            .FirstOrDefault();
}

public sealed record WindowBounds(int X, int Y, int Width, int Height, bool Maximized);

/// <summary>Everything restored on start-up: the workspaces, which one is open, and the window.</summary>
public sealed class Session
{
    private const int DeletedLimit = 10;
    private readonly List<Workspace> _workspaces = [];
    private readonly List<(Workspace Workspace, int Index)> _deleted = [];
    private int _current;

    public Session(IEnumerable<Workspace> workspaces, int current)
    {
        _workspaces.AddRange(workspaces);
        if (_workspaces.Count == 0)
            throw new ArgumentException("A session needs a workspace.", nameof(workspaces));
        _current = Math.Clamp(current, 0, _workspaces.Count - 1);
    }

    public static Session CreateDefault(string left, string right) =>
        new([new Workspace("Main", new PaneTabs(left), new PaneTabs(right))], 0);

    public IReadOnlyList<Workspace> Workspaces => _workspaces;

    public Workspace Current
    {
        get => _workspaces[_current];
        set => _current = _workspaces.IndexOf(value) is >= 0 and var i ? i : throw new ArgumentException("Not in this session.");
    }

    public WindowBounds? Window { get; set; }

    public bool NameTaken(string name, Workspace? except = null) =>
        _workspaces.Any(w => w != except && string.Equals(w.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>"Escapade", then "Escapade (2)"... for a name not already used.</summary>
    public string UniqueName(string baseName) => PathUtil.UniqueName(baseName.Trim(), n => NameTaken(n));

    public Workspace Add(Workspace workspace)
    {
        workspace.Name = UniqueName(workspace.Name);
        _workspaces.Add(workspace);
        return workspace;
    }

    /// <summary>Whether <see cref="ReopenDeleted"/> has anything to bring back. Not kept between runs.</summary>
    public bool HasDeleted => _deleted.Count > 0;

    /// <summary>Brings back the most recently deleted workspace, where it was in the list. Doesn't switch to it.</summary>
    public Workspace? ReopenDeleted()
    {
        if (_deleted.Count == 0)
            return null;
        var (workspace, index) = _deleted[^1];
        _deleted.RemoveAt(_deleted.Count - 1);
        workspace.Name = UniqueName(workspace.Name); // the name may have been reused since
        var current = Current;
        _workspaces.Insert(Math.Min(index, _workspaces.Count), workspace);
        Current = current;
        return workspace;
    }

    /// <summary>Removes a workspace, remembering it for <see cref="ReopenDeleted"/>. The last one can't go. Removing the current one moves to a neighbour.</summary>
    public bool Remove(Workspace workspace)
    {
        int index = _workspaces.IndexOf(workspace);
        if (index < 0 || _workspaces.Count == 1)
            return false;
        var current = Current;
        _workspaces.RemoveAt(index);
        _deleted.Add((workspace, index));
        if (_deleted.Count > DeletedLimit)
            _deleted.RemoveAt(0);
        _current = current == workspace ? Math.Min(index, _workspaces.Count - 1) : _workspaces.IndexOf(current);
        return true;
    }

    public bool Rename(Workspace workspace, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || NameTaken(name, workspace))
            return false;
        workspace.Name = name;
        return true;
    }

    public Workspace? FindByRoot(string root) =>
        _workspaces.FirstOrDefault(w => w.Root is not null && PathUtil.SameLocation(w.Root, root));
}

/// <summary>Finds the git repository a folder is in.</summary>
public static class GitRepo
{
    /// <summary>
    /// The nearest folder at or above <paramref name="folder"/> containing ".git" (a folder, or a
    /// file for worktrees and submodules), or null. <paramref name="exists"/> checks a path; it
    /// touches the disk, so call this off the UI thread.
    /// </summary>
    public static string? FindRoot(string folder, Func<string, bool> exists)
    {
        for (var dir = folder; !PathUtil.IsComputerRoot(dir); dir = PathUtil.GetParent(dir) ?? PathUtil.ComputerRoot)
        {
            if (exists(Path.Join(dir, ".git")))
                return dir;
        }
        return null;
    }
}
