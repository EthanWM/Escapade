namespace Escapade.Core;

/// <summary>The ways to put a path on the clipboard as text.</summary>
public enum PathStyle
{
    Full,
    /// <summary>From the git repo's root, with forward slashes, as git itself writes paths.</summary>
    RepoRelative,
    ForwardSlashes,
    Quoted,
}

public static class PathCopy
{
    /// <summary>The paths as text, one per line.</summary>
    /// <param name="repoRoot">The repo they're in. Needed only for <see cref="PathStyle.RepoRelative"/>.</param>
    public static string Format(IEnumerable<string> paths, PathStyle style, string? repoRoot = null) =>
        string.Join(Environment.NewLine, paths.Select(p => style switch
        {
            PathStyle.RepoRelative => Path.GetRelativePath(repoRoot ?? throw new ArgumentNullException(nameof(repoRoot)), p).Replace('\\', '/'),
            PathStyle.ForwardSlashes => p.Replace('\\', '/'),
            PathStyle.Quoted => $"\"{p}\"",
            _ => p,
        }));
}
