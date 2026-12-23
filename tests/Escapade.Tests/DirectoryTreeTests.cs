using System.Diagnostics;
using Escapade.Core;

namespace Escapade.Tests;

public sealed class DirectoryTreeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("escapade-tree-").FullName;

    public DirectoryTreeTests()
    {
        foreach (var file in new[] { "readme.md", "src/app.cs", "src/ui/form.cs", "src/ui/form.resx", "bin/app.dll", "cabin/log.txt", "tests/data/x.json" })
        {
            var path = Path.Join(_root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
        }
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    private string[] Lines(int depth = 0, bool files = true, string filter = "", IReadOnlySet<string>? ignored = null, bool hidden = false) =>
        DirectoryTree.Build(_root, new TreeOptions(depth, files, hidden, new TreeFilter(filter), ignored)).Text
            .Split(Environment.NewLine)[1..];

    [Fact]
    public void Draws_folders_first_with_connecting_lines()
    {
        Assert.Equal(
        [
            "├── bin/", "│   └── app.dll",
            "├── cabin/", "│   └── log.txt",
            "├── src/", "│   ├── ui/", "│   │   ├── form.cs", "│   │   └── form.resx", "│   └── app.cs",
            "├── tests/", "│   └── data/", "│       └── x.json",
            "└── readme.md",
        ], Lines());
    }

    [Fact]
    public void Depth_limits_the_levels() =>
        Assert.Equal(["├── bin/", "├── cabin/", "├── src/", "├── tests/", "└── readme.md"], Lines(depth: 1));

    [Fact]
    public void Searching_keeps_only_the_folders_that_lead_to_a_match() =>
        Assert.Equal(["└── src/", "    ├── ui/", "    │   └── form.cs", "    └── app.cs"], Lines(filter: "*.CS"));

    [Fact]
    public void A_matching_folder_keeps_its_contents() =>
        Assert.Equal(["└── tests/", "    └── data/", "        └── x.json"], Lines(filter: "test"));

    [Theory]
    [InlineData("*Web*/*.pdf", true)]
    [InlineData(@"help\**\*.pdf", true)]
    [InlineData("Documents/**/*.pdf", true)]
    [InlineData("WebContent/**/*.pdf", true)] // ** can be no folders at all
    [InlineData("/Help/**", true)]
    [InlineData("Help/*.pdf", false)]         // not directly in it
    [InlineData("/WebContent/*.pdf", false)]  // not at the top
    [InlineData("Web/*.pdf", false)]          // whole names, once there's a slash
    [InlineData("*Web*/", false)]             // the folder itself, not the file
    public void Slashes_match_folder_by_folder(string filter, bool found) =>
        Assert.Equal(found, new TreeFilter(filter).Finds("Documents/Help/boxinstaller/WebContent/Manual.pdf"));

    [Fact]
    public void Paths_work_for_finding_and_leaving_out()
    {
        Assert.Equal(["└── src/", "    └── ui/", "        └── form.cs"], Lines(filter: "u*/*.cs"));
        Assert.Equal(["└── src/", "    └── app.cs"], Lines(filter: "*.cs !src/ui"));
    }

    [Fact]
    public void Exclusions_match_whole_names() =>
        Assert.Equal(["├── cabin/", "├── src/", "│   └── ui/", "└── tests/", "    └── data/"], Lines(files: false, filter: "!bin"));

    [Fact]
    public void Exclusions_apply_within_a_search() =>
        Assert.Equal(["└── src/", "    └── app.cs"], Lines(filter: "*.cs, !ui"));

    [Fact]
    public void Hidden_items_are_optional()
    {
        File.SetAttributes(Path.Join(_root, "readme.md"), FileAttributes.Hidden);
        Assert.DoesNotContain("└── readme.md", Lines(depth: 1));
        Assert.Contains("└── readme.md", Lines(depth: 1, hidden: true));
    }

    [Fact]
    public async Task Leaves_out_what_git_ignores()
    {
        using (var init = Process.Start(new ProcessStartInfo("git", ["init", "-q", _root]) { CreateNoWindow = true })!)
            await init.WaitForExitAsync();
        File.WriteAllText(Path.Join(_root, ".gitignore"), "bin/\n*.resx\n");

        var ignored = await GitRunner.IgnoredAsync(_root, default);
        Assert.Equal(["bin", "src/ui/form.resx"], ignored!.Order());
        var lines = Lines(ignored: ignored);
        Assert.DoesNotContain("├── bin/", lines);
        Assert.Contains("│   │   └── form.cs", lines);

        // Asked for by name, an ignored folder still shows what's in it.
        var inside = await GitRunner.IgnoredAsync(Path.Join(_root, "bin"), default);
        var tree = DirectoryTree.Build(Path.Join(_root, "bin"), new TreeOptions(0, true, false, new TreeFilter(), inside));
        Assert.Contains("app.dll", tree.Text);
    }
}
