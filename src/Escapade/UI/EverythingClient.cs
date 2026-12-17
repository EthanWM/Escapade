using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Escapade.Core;

namespace Escapade.UI;

/// <summary>
/// Talks to a running voidtools Everything (1.5a or 1.4) over its WM_COPYDATA IPC. A hidden
/// message-only window receives the replies; only the latest query's reply is delivered, on the
/// UI thread. Also finds the installed Everything to start it or open a search window.
/// </summary>
internal sealed partial class EverythingClient : NativeWindow, IDisposable
{
    private const string WindowClassPrefix = "EVERYTHING_TASKBAR_NOTIFICATION";
    private const int WM_COPYDATA = 0x004A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint SendTimeoutMs = 1000;
    private const uint MSGFLT_ALLOW = 1;
    private static readonly nint HWND_MESSAGE = -3;

    private readonly Control _sync;
    private uint _latestId;
    private Action<List<EverythingResult>>? _pending;

    /// <param name="sync">Replies are handed over on this control's thread, after the message that carried them.</param>
    public EverythingClient(Control sync)
    {
        _sync = sync;
        CreateHandle(new CreateParams { Parent = HWND_MESSAGE });
        // If Escapade runs elevated and Everything doesn't, let its replies in anyway.
        ChangeWindowMessageFilterEx(Handle, WM_COPYDATA, MSGFLT_ALLOW, 0);
    }

    /// <summary>
    /// Starts a search, replacing any still in progress (whose reply is then dropped). Returns
    /// false if no Everything is running or it refused the query; <paramref name="done"/> is then never called.
    /// </summary>
    public bool Search(string query, uint maxResults, Action<List<EverythingResult>> done)
    {
        _pending = null;
        if (FindEverythingWindow() is not { } everything)
            return false;

        uint id = ++_latestId;
        if (id == 0)
            id = _latestId = 1;
        var data = EverythingProtocol.BuildQuery(query, (uint)Handle, id, maxResults,
            EverythingProtocol.SortDateModifiedDescending);
        _pending = done;

        var buffer = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data, 0, buffer, data.Length);
            var cds = new COPYDATASTRUCT
            {
                dwData = EverythingProtocol.CopyDataQuery2W,
                cbData = (uint)data.Length,
                lpData = buffer,
            };
            // The reply can arrive while this waits (Everything sends it to our window), so the
            // handler below never touches the caller's state directly.
            bool sent = SendMessageTimeout(everything, WM_COPYDATA, Handle, ref cds, SMTO_ABORTIFHUNG, SendTimeoutMs, out nint accepted) != 0;
            if (sent && accepted != 0)
                return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        if (_latestId == id)
            _pending = null;
        return false;
    }

    /// <summary>Forgets the query in progress: its reply, if it comes, is ignored.</summary>
    public void Cancel() => _pending = null;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_COPYDATA)
        {
            var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(m.LParam);
            if (cds.dwData == _latestId && _pending is { } done && cds.lpData != 0)
            {
                // lpData is only valid during this message: copy it now, read it afterwards.
                var bytes = new byte[cds.cbData];
                Marshal.Copy(cds.lpData, bytes, 0, bytes.Length);
                uint id = _latestId;
                _sync.BeginInvoke(() =>
                {
                    if (id != _latestId || !ReferenceEquals(_pending, done))
                        return;
                    _pending = null;
                    done(EverythingProtocol.ParseReply(bytes));
                });
            }
            m.Result = 1;
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>Whether an Everything that answers queries is running now.</summary>
    public static bool IsRunning => FindEverythingWindow() is not null;

    /// <summary>
    /// Everything's IPC window: class EVERYTHING_TASKBAR_NOTIFICATION, with an instance suffix
    /// such as "_(1.5a)" for the 1.5 alpha. A 1.5a instance wins over a plain one.
    /// </summary>
    private static nint? FindEverythingWindow()
    {
        nint plain = 0, suffixed = 0, preferred = 0;
        EnumWindows((hwnd, _) =>
        {
            var className = ClassNameOf(hwnd);
            if (className == WindowClassPrefix + "_(1.5a)")
            {
                preferred = hwnd;
                return false;
            }
            if (className == WindowClassPrefix)
                plain = hwnd;
            else if (suffixed == 0 && className.StartsWith(WindowClassPrefix + "_", StringComparison.Ordinal))
                suffixed = hwnd;
            return true;
        }, 0);
        var found = preferred != 0 ? preferred : suffixed != 0 ? suffixed : plain;
        return found != 0 ? found : null;
    }

    private static unsafe string ClassNameOf(nint hwnd)
    {
        char* name = stackalloc char[256];
        int length = GetClassName(hwnd, name, 256);
        return length > 0 ? new string(name, 0, length) : "";
    }

    // ------------------------------------------------------------------
    // The installed program
    // ------------------------------------------------------------------

    private static readonly Lazy<string?> Executable = new(FindExecutable);

    /// <summary>Everything's program file, 1.5a preferred, or null if it isn't installed in a usual place.</summary>
    public static string? InstalledPath => Executable.Value;

    private static string? FindExecutable()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        };
        foreach (var folder in new[] { "Everything 1.5a", "Everything" })
        {
            foreach (var root in roots)
            {
                if (root.Length == 0)
                    continue;
                foreach (var exe in new[] { "Everything64.exe", "Everything.exe" })
                {
                    var path = Path.Combine(root, folder, exe);
                    if (File.Exists(path))
                        return path;
                }
            }
        }
        return null;
    }

    /// <summary>Starts Everything without showing a window. Returns an error message, or null.</summary>
    public static string? StartInBackground() => Run("-startup");

    /// <summary>Opens an Everything search window limited to <paramref name="folder"/>. Returns an error message, or null.</summary>
    public static string? SearchIn(string folder)
    {
        // A trailing backslash would escape the closing quote ("C:\" → C:"), so double it.
        var arg = folder.EndsWith('\\') ? folder + "\\" : folder;
        return Run($"-path \"{arg}\"");
    }

    private static string? Run(string arguments)
    {
        if (InstalledPath is not { } exe)
            return "Everything isn't installed (looked in Program Files for “Everything 1.5a” and “Everything”).";
        try
        {
            Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false })?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return $"Couldn't start Everything: {ex.Message}";
        }
    }

    public void Dispose()
    {
        _pending = null;
        DestroyHandle();
    }

    // ------------------------------------------------------------------
    // Interop
    // ------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT
    {
        public nuint dwData;
        public uint cbData;
        public nint lpData;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    // DllImport, not LibraryImport: the source generator doesn't marshal delegates.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static unsafe partial int GetClassName(nint hwnd, char* className, int maxCount);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static partial nint SendMessageTimeout(nint hwnd, int msg, nint wParam, ref COPYDATASTRUCT lParam,
        uint flags, uint timeoutMs, out nint result);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ChangeWindowMessageFilterEx(nint hwnd, int msg, uint action, nint changeFilterStruct);
}
