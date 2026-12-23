using System.Runtime.InteropServices;

namespace Escapade.UI;

/// <summary>
/// Keeps shell extensions that hang this process from ever loading into it. For each blocked
/// CLSID, Escapade registers its own class object, which refuses to create anything. COM looks in
/// the process's registered class objects before it loads a DLL, so the extension's DLL is never
/// loaded here. Explorer and every other process still load the extension as usual.
/// </summary>
internal static class ShellExtensionBlocklist
{
    /// <summary>
    /// Autodesk Inventor's DtBridge.dll. Creating any of its classes loads DT.dll, whose DllMain
    /// (via WinSupport.dll and ODISSDK.dll) waits for worker threads that cannot start while
    /// DllMain holds the loader lock. That deadlock is permanent and freezes the whole process,
    /// because any later LoadLibrary (the UI thread's, the JIT's) waits on the same lock. Seen on
    /// "Show more options" for a file. These CLSIDs have been the same since Inventor 6.
    /// </summary>
    public static readonly Guid[] Known =
    [
        new("6FDE7A70-351B-11d6-988B-0010B57A8BB7"), // Autodesk Inventor Part
        new("6FDE7A71-351B-11d6-988B-0010B57A8BB7"), // Autodesk Inventor Assembly
        new("6FDE7A72-351B-11d6-988B-0010B57A8BB7"), // Autodesk Inventor Drawing
        new("6FDE7A73-351B-11d6-988B-0010B57A8BB7"), // Autodesk Inventor iFeature
        new("6FDE7A74-351B-11d6-988B-0010B57A8BB7"), // Autodesk Inventor Presentation
        new("C92F8F8C-8B2C-11d4-B872-0060B0EC020B"), // ThExtractor Class (thumbnails)
        new("DA1F437C-9BD9-11d4-B87C-0060B0EC020B"), // InfoTip Class
    ];

    private const uint CLSCTX_INPROC_SERVER = 0x1;
    private const uint REGCLS_MULTIPLEUSE = 0x1;
    private const uint REGCLS_AGILE = 0x10; // visible to every apartment in the process, not just this one
    private const uint COINIT_APARTMENTTHREADED = 0x2;

    private static readonly Refuser Factory = new();

    /// <summary>
    /// Blocks <paramref name="clsids"/> for the life of the calling thread's apartment: call it on
    /// the UI thread, before any shell UI is built. Failures are ignored: the block is a safeguard.
    /// </summary>
    public static void Block(IEnumerable<Guid> clsids)
    {
        // Already initialised on an [STAThread] UI thread (S_FALSE); this only makes sure.
        _ = CoInitializeEx(0, COINIT_APARTMENTTHREADED);
        foreach (var clsid in clsids)
            _ = CoRegisterClassObject(clsid, Factory, CLSCTX_INPROC_SERVER, REGCLS_MULTIPLEUSE | REGCLS_AGILE, out _);
    }

    [ComImport]
    [Guid("00000001-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        [PreserveSig]
        int CreateInstance(nint outer, in Guid iid, out nint obj);

        [PreserveSig]
        int LockServer([MarshalAs(UnmanagedType.Bool)] bool lockServer);
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class Refuser : IClassFactory
    {
        private const int CLASS_E_CLASSNOTAVAILABLE = unchecked((int)0x80040111);

        public int CreateInstance(nint outer, in Guid iid, out nint obj)
        {
            obj = 0;
            return CLASS_E_CLASSNOTAVAILABLE;
        }

        public int LockServer(bool lockServer) => 0;
    }

    // DllImport, not LibraryImport: the source generator doesn't marshal a managed object as IUnknown.
    [DllImport("ole32.dll")]
    private static extern int CoRegisterClassObject(in Guid clsid, [MarshalAs(UnmanagedType.IUnknown)] object unknown,
        uint context, uint flags, out uint cookie);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint coInit);
}
