using System.Runtime.InteropServices;
using System.Text;
using Escapade.Core;

namespace Escapade.UI;

/// <summary>
/// A folder's directory tree as text, to copy or save. Reads nothing until there's a filter, or Enter
/// is pressed to go without one, as the folder may be huge. After that it follows the options.
/// The options are remembered until Escapade closes.
/// </summary>
internal sealed class TreeWindow : Form
{
    private const int TypingPauseMs = 250;

    private static decimal s_depth = 3;
    private static string s_filter = "";
    private static bool s_files = true;
    private static bool s_hidden;
    private static bool s_gitignore = true;

    private readonly string _folder;
    private readonly NumericUpDown _depth;
    private readonly TextBox _filter;
    private readonly CheckBox _files;
    private readonly CheckBox _hidden;
    private readonly CheckBox _gitignore;
    private readonly TextBox _tree;
    private readonly Label _status;
    private readonly Button _build;
    private readonly Button _copy;
    private readonly Button _save;
    private readonly Font _mono;
    private readonly ToolTip _toolTip = new();
    private readonly System.Windows.Forms.Timer _pause = new() { Interval = TypingPauseMs };
    private CancellationTokenSource? _building;
    private bool _started; // a filter has been typed, or the tree asked for without one

    public TreeWindow(string folder, Font font)
    {
        _folder = folder;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = font;
        Text = $"Directory tree: {folder}";
        ShowInTaskbar = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(720, 560);
        MinimumSize = new Size(480, 300);
        BackColor = Theme.Surface;
        ForeColor = Theme.ChromeText;
        KeyPreview = true;

        _mono = new Font(FontFamily.GenericMonospace, font.Size);
        _depth = new NumericUpDown { Minimum = 0, Maximum = 99, Value = s_depth, Width = 55, BackColor = Theme.Content, ForeColor = Theme.Text };
        _filter = new TextBox
        {
            Width = 330,
            Text = s_filter,
            PlaceholderText = "*.cs readme !bin !*.g.cs",
            BackColor = Theme.Content,
            ForeColor = Theme.Text,
        };
        _build = new Button { Text = "Build", AutoSize = true };
        _toolTip.SetToolTip(_build, "Build the tree now (Enter), even without a filter");
        _files = Check("Files", s_files);
        _hidden = Check("Hidden items", s_hidden);
        _gitignore = Check("Skip what .gitignore does", s_gitignore);
        _toolTip.SetToolTip(_depth, "How many levels to show. 0 shows all of them.");
        _toolTip.SetToolTip(_filter,
            "What to look for: a pattern like *.cs, or part of a name.\n"
            + "Use slashes for folders: src/*.cs, or src/**/*.cs at any depth below src.\n"
            + "!name leaves something out, and folders left out aren't searched.\n"
            + "Matches below the chosen depth aren't found.");

        var options = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 8, 8, 4) };
        options.Controls.AddRange([Caption("Depth"), _depth, Caption("Filter"), _filter, _build]);
        options.SetFlowBreak(_build, true);
        options.Controls.AddRange([_files, _hidden, _gitignore]);

        _tree = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            WordWrap = false,
            ScrollBars = ScrollBars.Both,
            MaxLength = 0,
            Font = _mono,
            BackColor = Theme.Content,
            ForeColor = Theme.Text,
        };

        _copy = new Button { Text = "Copy", AutoSize = true };
        _save = new Button { Text = "Save…", AutoSize = true };
        _status = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(8, 0, 3, 0) };
        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3, RowCount = 1, Padding = new Padding(4) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(_status, 0, 0);
        bottom.Controls.Add(_copy, 1, 0);
        bottom.Controls.Add(_save, 2, 0);

        // Docking runs in reverse order of adding: the tree fills what the others leave.
        Controls.Add(_tree);
        Controls.Add(bottom);
        Controls.Add(options);

        _pause.Tick += (_, _) => Rebuild();
        _filter.TextChanged += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_filter.Text))
            {
                Wait();
                return;
            }
            _started = true;
            RebuildSoon();
        };
        _depth.ValueChanged += (_, _) => RebuildSoon();
        _files.CheckedChanged += (_, _) => RebuildSoon();
        _hidden.CheckedChanged += (_, _) => RebuildSoon();
        _gitignore.CheckedChanged += (_, _) => RebuildSoon();
        _build.Click += (_, _) => Rebuild();
        _copy.Click += (_, _) => CopyTree();
        _save.Click += (_, _) => SaveTree();
    }

    private static CheckBox Check(string text, bool on) => new() { Text = text, Checked = on, AutoSize = true };

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 7, 0, 0) };

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _filter.Focus();
        _filter.SelectAll(); // last time's filter: Enter uses it again, typing replaces it
        Wait();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Close();
            return true;
        }
        if (keyData == Keys.Enter && (_filter.Focused || _depth.ContainsFocus))
        {
            Rebuild();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>Stops, and shows nothing until there's a filter or the tree is asked for.</summary>
    private void Wait()
    {
        _started = false;
        _pause.Stop();
        _building?.Cancel();
        _building = null;
        _tree.Text = "";
        _copy.Enabled = _save.Enabled = false;
        _status.Text = _filter.TextLength > 0 ? "Press Enter to use this filter, or type another." : "Type a filter, or press Enter to show everything.";
    }

    /// <summary>Rebuilds once the options stop changing, if the tree has been started.</summary>
    private void RebuildSoon()
    {
        if (!_started)
            return;
        _pause.Stop();
        _pause.Start();
    }

    private async void Rebuild()
    {
        _started = true;
        _pause.Stop();
        (s_depth, s_filter, s_files, s_hidden, s_gitignore) =
            (_depth.Value, _filter.Text, _files.Checked, _hidden.Checked, _gitignore.Checked);

        _building?.Cancel();
        var building = _building = new CancellationTokenSource();
        var token = building.Token;
        var options = new TreeOptions((int)_depth.Value, _files.Checked, _hidden.Checked, new TreeFilter(_filter.Text));
        bool gitignore = _gitignore.Checked;
        // What's on screen no longer matches the options, so it can't be copied until the new tree is in.
        _copy.Enabled = _save.Enabled = false;
        _status.Text = "Reading…";

        TreeResult result;
        try
        {
            if (gitignore && await GitRunner.IgnoredAsync(_folder, token) is { } ignored)
            {
                ignored.Add(".git");
                options = options with { Ignored = ignored };
            }
            result = await Task.Run(() => DirectoryTree.Build(_folder, options, token), token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (IsDisposed || building != _building)
            return;

        _tree.Text = result.Text;
        _tree.Select(0, 0);
        _copy.Enabled = _save.Enabled = true;
        _status.Text = $"{result.Folders:N0} folders, {result.Files:N0} files"
            + (result.Truncated ? $". Stopped at {DirectoryTree.MaxItems:N0} items: lower the depth or filter more." : "");
    }

    private void CopyTree()
    {
        try
        {
            Clipboard.SetText(_tree.Text);
            _status.Text = "Copied.";
        }
        catch (ExternalException ex)
        {
            _status.Text = $"Couldn't use the clipboard: {ex.Message}";
        }
    }

    private void SaveTree()
    {
        using var dialog = new SaveFileDialog
        {
            FileName = "tree.txt",
            Filter = "Text files|*.txt|Markdown|*.md|All files|*.*",
            InitialDirectory = _folder,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        bool markdown = Path.GetExtension(dialog.FileName).Equals(".md", StringComparison.OrdinalIgnoreCase);
        try
        {
            File.WriteAllText(dialog.FileName, markdown ? $"```text\r\n{_tree.Text}\r\n```\r\n" : _tree.Text + "\r\n", new UTF8Encoding(false));
            _status.Text = $"Saved {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Text = $"Couldn't save: {ex.Message}";
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _building?.Cancel();
            _pause.Dispose();
            _toolTip.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
            _mono.Dispose();
    }
}
