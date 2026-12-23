using Escapade.Core;

namespace Escapade.Tests;

public class GitStatusTests
{
    private static string Output(params string[] fields) => string.Join('\0', fields) + "\0";

    [Fact]
    public void Marks_items_and_the_folders_that_contain_changes()
    {
        var status = GitStatus.Parse(Output("## main", " M a.txt", "?? new.txt", "A  added.txt", "!! bin/",
            "A  src/deep/x.cs", "!! lib/obj/", "?? docs/n.md", "UU clash.txt"), "");
        Assert.Equal(GitState.Modified, status.StateOf("A.TXT"));
        Assert.Equal(GitState.Untracked, status.StateOf("new.txt"));
        Assert.Equal(GitState.Added, status.StateOf("added.txt"));
        Assert.Equal(GitState.Ignored, status.StateOf("bin"));
        Assert.Equal(GitState.Modified, status.StateOf("src"));
        Assert.Equal(GitState.None, status.StateOf("lib"));
        Assert.Equal(GitState.Untracked, status.StateOf("docs"));
        Assert.Equal(GitState.Conflicted, status.StateOf("clash.txt"));
        Assert.Equal(GitState.None, status.StateOf("clean.txt"));
    }

    [Fact]
    public void A_rename_uses_the_new_name_and_skips_the_old()
    {
        var status = GitStatus.Parse(Output("## main", "R  src/new.cs", "src/old.cs", "?? src/z.cs"), "src");
        Assert.Equal(GitState.Modified, status.StateOf("new.cs"));
        Assert.Equal(GitState.None, status.StateOf("old.cs"));
        Assert.Equal(GitState.Untracked, status.StateOf("z.cs"));
    }

    [Fact]
    public void Everything_inside_an_ignored_folder_is_ignored() =>
        Assert.Equal(GitState.Ignored, GitStatus.Parse(Output("## main", "!! bin/"), @"bin\Debug").StateOf("x.dll"));

    [Theory]
    [InlineData("## main", "main")]
    [InlineData("## main...origin/main", "main")]
    [InlineData("## feat/x...origin/feat/x [ahead 1, behind 2]", "feat/x ↑1 ↓2")]
    [InlineData("## main...origin/main [behind 3]", "main ↓3")]
    [InlineData("## main...origin/main [gone]", "main")]
    [InlineData("## No commits yet on trunk", "trunk")]
    [InlineData("## HEAD (no branch)", "detached")]
    public void Reads_the_branch(string header, string expected) =>
        Assert.Equal(expected, GitStatus.Parse(Output(header), "").BranchText);

    [Fact]
    public async Task Reads_a_real_repo()
    {
        var root = Directory.CreateTempSubdirectory("escapade-git-").FullName;
        try
        {
            using (var init = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", ["init", "-q", "-b", "trunk", root]) { CreateNoWindow = true })!)
                await init.WaitForExitAsync();
            File.WriteAllText(Path.Join(root, ".gitignore"), "bin/\n");
            Directory.CreateDirectory(Path.Join(root, "bin", "Debug"));
            File.WriteAllText(Path.Join(root, "bin", "Debug", "x.dll"), "");
            File.WriteAllText(Path.Join(root, "é new.txt"), "");

            var top = (await GitRunner.StatusAsync(root, default))!;
            Assert.Equal("trunk", top.Branch);
            Assert.Equal((GitState.Ignored, GitState.Untracked), (top.StateOf("bin"), top.StateOf("é new.txt")));
            var inside = (await GitRunner.StatusAsync(Path.Join(root, "bin", "Debug"), default))!;
            Assert.Equal(GitState.Ignored, inside.StateOf("x.dll"));
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }
}

public class PathCopyTests
{
    [Theory]
    [InlineData(PathStyle.Full, @"E:\repo\a b\c.txt")]
    [InlineData(PathStyle.RepoRelative, "a b/c.txt")]
    [InlineData(PathStyle.ForwardSlashes, "E:/repo/a b/c.txt")]
    [InlineData(PathStyle.Quoted, "\"E:\\repo\\a b\\c.txt\"")]
    public void Formats(PathStyle style, string expected) =>
        Assert.Equal(expected, PathCopy.Format([@"E:\repo\a b\c.txt"], style, @"E:\repo"));
}

public class DropTests
{
    [Theory]
    [InlineData(@"C:\a\f.txt", @"C:\b", false, false, true)]
    [InlineData(@"C:\a\f.txt", @"D:\b", false, false, false)]
    [InlineData(@"C:\a\f.txt", @"D:\b", false, true, true)]
    [InlineData(@"C:\a\f.txt", @"C:\b", true, false, false)]
    [InlineData(@"C:\a\f.txt", @"C:\a", false, false, null)]
    [InlineData(@"C:\a\f.txt", @"C:\a", true, false, false)]
    [InlineData(@"C:\a", @"C:\a\b", true, false, null)]
    [InlineData(@"C:\a", "", false, false, null)]
    public void Follows_explorers_rules(string source, string destination, bool ctrl, bool shift, bool? moves) =>
        Assert.Equal(moves, FileClipboard.DropMoves([source], destination, ctrl, shift));
}
