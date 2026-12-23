using System.Text;
using Escapade.Core;

namespace Escapade.Tests;

public class RemoteUrlTests
{
    [Theory]
    [InlineData("https://github.com/o/r.git", "https://github.com/o/r/blob/main/a.txt")]
    [InlineData("https://user:secret@github.com/o/r", "https://github.com/o/r/blob/main/a.txt")]
    [InlineData("git@github.com:o/r.git", "https://github.com/o/r/blob/main/a.txt")]
    [InlineData("ssh://git@ssh.github.com:443/o/r.git", "https://github.com/o/r/blob/main/a.txt")]
    [InlineData("git@gitlab.com:group/sub/r.git", "https://gitlab.com/group/sub/r/-/blob/main/a.txt")]
    [InlineData("https://gitlab.corp.example:8443/g/r.git", "https://gitlab.corp.example:8443/g/r/-/blob/main/a.txt")]
    public void Makes_page_addresses(string remote, string expected) =>
        Assert.Equal(expected, RemoteUrl.Parse(remote)!.Page("main", "a.txt", isFile: true));

    [Theory]
    [InlineData("https://example.com/o/r.git")]
    [InlineData("https://notgithub.com/o/r.git")]
    [InlineData("https://github.com/")]
    [InlineData("file:///C:/repos/r")]
    [InlineData(@"C:\repos\r")]
    [InlineData("../r")]
    [InlineData("")]
    public void Leaves_other_remotes_alone(string remote) => Assert.Null(RemoteUrl.Parse(remote));

    [Fact]
    public void Escapes_names_but_keeps_slashes()
    {
        var site = RemoteUrl.Parse("git@github.com:o/r.git")!;
        Assert.Equal("https://github.com/o/r/tree/feat/x%231/a%20b/c%3F", site.Page("feat/x#1", "a b/c?", isFile: false));
        Assert.Equal("https://github.com/o/r/tree/main", site.Page("main", "", isFile: false));
    }
}

public class GitNavigationTests
{
    [Fact]
    public async Task Lists_changes_across_the_repo_from_any_folder()
    {
        using var repo = new TempRepo();
        foreach (var name in new[] { "edit.txt", "gone.txt", "sub/old.txt", "both.txt" })
            repo.Write(name, $"some text in {name}\nand more\n");
        repo.Commit();
        repo.Write("edit.txt", "changed");
        File.Delete(repo.PathTo("gone.txt"));
        repo.Git("mv", "sub/old.txt", "sub/new name.txt");
        repo.Write("both.txt", "one");
        repo.Git("add", "both.txt");
        repo.Write("both.txt", "two");
        repo.Write("fresh/deep/n.txt");

        var (root, changes) = (await GitRunner.ChangesAsync(repo.PathTo("sub")))!.Value;
        Assert.Equal(repo.Root, root, ignoreCase: true);
        Assert.Equal(
        [
            "both.txt: Modified, partly staged", "edit.txt: Modified", "fresh/deep/n.txt: Untracked",
            "gone.txt: Deleted", "sub/new name.txt: Renamed, staged",
        ], changes.Select(c => $"{c.Path}: {c.Description}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Reads_the_committed_version_exactly()
    {
        using var repo = new TempRepo();
        var file = repo.Write("a [1] é.txt", "before é\n");
        repo.Commit();
        File.WriteAllText(file, "after");
        Assert.Equal("before é\n", Encoding.UTF8.GetString((await GitRunner.CommittedAsync(file))!));
        Assert.Null(await GitRunner.CommittedAsync(repo.Write("new.txt")));
    }

    [Fact]
    public async Task Links_only_to_what_has_been_pushed()
    {
        using var repo = new TempRepo();
        var file = repo.Write("src/a b.txt", "x");
        repo.Commit();
        Assert.Contains("hasn't been pushed", (await GitRunner.WebLinkAsync(file)).Problem);

        // As if pushed, under another name.
        repo.Git("remote", "add", "origin", "git@github.com:o/r.git");
        repo.Git("update-ref", "refs/remotes/origin/feat/x", "HEAD");
        repo.Git("config", "branch.main.remote", "origin");
        repo.Git("config", "branch.main.merge", "refs/heads/feat/x");
        Assert.Equal("https://github.com/o/r/blob/feat/x/src/a%20b.txt", (await GitRunner.WebLinkAsync(file)).Url);
        Assert.Equal("https://github.com/o/r/tree/feat/x/src", (await GitRunner.WebLinkAsync(repo.PathTo("src"))).Url);
        Assert.Equal("https://github.com/o/r/tree/feat/x", (await GitRunner.WebLinkAsync(repo.Root)).Url);

        var later = repo.Write("later.txt");
        repo.Commit();
        Assert.Contains("isn't in the pushed version", (await GitRunner.WebLinkAsync(later)).Problem);
    }

    [Fact]
    public async Task Knows_when_the_whole_folder_is_ignored()
    {
        using var repo = new TempRepo();
        repo.Write(".gitignore", "bin/\n");
        repo.Write("bin/Debug/x.dll");
        Assert.False((await GitRunner.StatusAsync(repo.Root, default))!.FolderIgnored);
        Assert.True((await GitRunner.StatusAsync(repo.PathTo("bin/Debug"), default))!.FolderIgnored);
    }
}
