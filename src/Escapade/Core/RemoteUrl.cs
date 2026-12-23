namespace Escapade.Core;

/// <summary>The website behind a git remote, for the hosts whose page addresses are known.</summary>
public sealed class RemoteUrl
{
    private readonly string _base;
    private readonly bool _gitLab;

    private RemoteUrl(string address, bool gitLab) => (_base, _gitLab) = (address, gitLab);

    /// <summary>
    /// Reads a remote's address: https, ssh:// or git@host:owner/repo. Null if it isn't GitHub or
    /// GitLab (their own sites, or a company's at github.* or gitlab.*). User names and passwords are dropped.
    /// </summary>
    public static RemoteUrl? Parse(string remote)
    {
        remote = remote.Trim();
        string host, path;
        if (remote.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(remote, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http" or "ssh"))
                return null;
            host = uri.Scheme == "https" && !uri.IsDefaultPort ? uri.Authority : uri.Host; // no user info in either
            path = Uri.UnescapeDataString(uri.AbsolutePath);
        }
        else
        {
            int colon = remote.IndexOf(':');
            if (colon < 0)
                return null;
            host = remote[(remote.LastIndexOf('@', colon) + 1)..colon];
            path = remote[(colon + 1)..];
        }

        host = host.ToLowerInvariant();
        if (host == "ssh.github.com")
            host = "github.com"; // GitHub's ssh over port 443
        bool gitLab = host.StartsWith("gitlab.", StringComparison.Ordinal);
        if (!gitLab && !host.StartsWith("github.", StringComparison.Ordinal))
            return null;
        if (Uri.CheckHostName(host.Split(':')[0]) != UriHostNameType.Dns)
            return null;

        path = path.Trim('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            path = path[..^4];
        return path.Contains('/') ? new RemoteUrl($"https://{host}/{Escape(path)}", gitLab) : null;
    }

    /// <param name="path">From the repo root, with forward slashes. Empty for the root.</param>
    public string Page(string branch, string path, bool isFile)
    {
        var page = $"{_base}{(_gitLab ? "/-" : "")}/{(isFile ? "blob" : "tree")}/{Escape(branch)}";
        return path.Length > 0 ? $"{page}/{Escape(path)}" : page;
    }

    private static string Escape(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
}
