using System.IO.Enumeration;
using System.Text;

namespace Escapade.Core;

/// <summary>
/// Which items a tree includes, from text like <c>*.cs *.md !bin !*.g.cs</c>. Plain terms say what to
/// look for: a wildcard pattern for the whole name, or else any part of it. Terms starting with !
/// leave out what they name, and folders left out aren't looked into. Case doesn't matter.
/// </summary>
public sealed class TreeFilter
{
    private readonly List<string> _find = [];
    private readonly List<string> _exclude = [];

    public TreeFilter(string text = "")
    {
        foreach (var term in text.Split([' ', ',', ';', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!term.StartsWith('!'))
                _find.Add(HasWildcard(term) ? term : $"*{term}*");
            else if (term.Length > 1)
                _exclude.Add(term[1..].TrimEnd('/', '\\')); // exact, or "!bin" would drop "cabinet" too
        }
    }

    public bool IsSearching => _find.Count > 0;

    public bool Finds(string name) => _find.Any(p => FileSystemName.MatchesSimpleExpression(p, name));

    public bool Excludes(string name) => _exclude.Any(p => FileSystemName.MatchesSimpleExpression(p, name));

    private static bool HasWildcard(string term) => term.AsSpan().ContainsAny('*', '?');
}

/// <param name="Depth">How many levels to show below the folder; 0 for all.</param>
/// <param name="Ignored">Relative paths, with forward slashes, to leave out along with what's in them.</param>
public sealed record TreeOptions(int Depth, bool Files, bool Hidden, TreeFilter Filter, IReadOnlySet<string>? Ignored = null);

/// <param name="Truncated">Whether it stopped early, at <see cref="DirectoryTree.MaxItems"/>.</param>
public sealed record TreeResult(string Text, int Folders, int Files, bool Truncated);

/// <summary>Draws a folder's contents as a text tree, as <c>tree</c> does.</summary>
public static class DirectoryTree
{
    public const int MaxItems = 20_000;

    private sealed record Node(string Name, bool IsFolder, List<Node> Children, string? Note = null);

    private sealed class Scan(TreeOptions options, CancellationToken token)
    {
        private int _items;
        public bool Truncated { get; private set; }

        /// <param name="finding">Whether the filter's search terms still apply. Not below a folder they matched.</param>
        public (List<Node> Nodes, string? Note) Read(string folder, string relative, int level, bool finding)
        {
            var nodes = new List<Node>();
            List<FileEntry> entries;
            try
            {
                entries = List(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (nodes, "can't be read");
            }
            entries.Sort(EntryComparer.Default);

            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                if (Truncated)
                    break;
                var path = relative + entry.Name;
                if ((!options.Hidden && entry.IsHidden) || options.Filter.Excludes(entry.Name) || options.Ignored?.Contains(path) == true)
                    continue;

                bool found = !finding || options.Filter.Finds(entry.Name);
                if (!entry.IsContainer)
                {
                    if (options.Files && found)
                        Add(new Node(entry.Name, false, []));
                    continue;
                }

                // A link's target is shown elsewhere, or is a folder further up: following it could go on forever.
                bool link = (entry.Attributes & FileAttributes.ReparsePoint) != 0
                    && new DirectoryInfo(Path.Join(folder, entry.Name)).LinkTarget is not null;
                bool deeper = !link && (options.Depth == 0 || level < options.Depth);
                var (children, note) = deeper ? Read(Path.Join(folder, entry.Name), path + "/", level + 1, !found) : ([], null);
                if (found || children.Count > 0)
                    Add(new Node(entry.Name, true, children, link ? "link" : note));
            }
            return (nodes, null);

            void Add(Node node)
            {
                nodes.Add(node);
                Truncated |= ++_items >= MaxItems;
            }
        }

        private List<FileEntry> List(string folder)
        {
            var entries = new List<FileEntry>();
            var all = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
            foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", all))
            {
                token.ThrowIfCancellationRequested();
                entries.Add(new FileEntry(info.Name, info is DirectoryInfo ? EntryKind.Directory : EntryKind.File, info.Attributes));
            }
            return entries;
        }
    }

    /// <summary>Reads the disk, so call it off the UI thread.</summary>
    public static TreeResult Build(string folder, TreeOptions options, CancellationToken token = default)
    {
        var scan = new Scan(options, token);
        var (nodes, note) = scan.Read(folder, "", 1, options.Filter.IsSearching);
        var text = new StringBuilder(PathUtil.GetNameInParent(folder).TrimEnd('\\')).Append('/');
        if (note is not null)
            text.Append($"  ({note})");
        int folders = 0, files = 0;
        Draw(nodes, "");
        return new TreeResult(text.ToString(), folders, files, scan.Truncated);

        void Draw(List<Node> siblings, string indent)
        {
            for (int i = 0; i < siblings.Count; i++)
            {
                var node = siblings[i];
                bool last = i == siblings.Count - 1;
                text.AppendLine().Append(indent).Append(last ? "└── " : "├── ").Append(node.Name);
                if (node.IsFolder)
                {
                    folders++;
                    text.Append('/');
                }
                else
                {
                    files++;
                }
                if (node.Note is not null)
                    text.Append($"  ({node.Note})");
                Draw(node.Children, indent + (last ? "    " : "│   "));
            }
        }
    }
}
