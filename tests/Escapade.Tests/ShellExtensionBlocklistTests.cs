using System.Runtime.InteropServices;
using Escapade.UI;

namespace Escapade.Tests;

public class ShellExtensionBlocklistTests
{
    private const int CLASS_E_CLASSNOTAVAILABLE = unchecked((int)0x80040111);
    private const int REGDB_E_CLASSNOTREG = unchecked((int)0x80040154);
    private const uint CLSCTX_INPROC_SERVER = 1;

    [Fact]
    public void ABlockedClassIsRefusedInEveryApartmentInsteadOfLoaded()
    {
        // A made-up class, so a failure here can never load a real (possibly hanging) extension.
        var clsid = Guid.NewGuid();
        Assert.Equal(REGDB_E_CLASSNOTREG, CreateOnNewThread(clsid, ApartmentState.MTA));

        int fromOtherApartment = 0;
        var sta = new Thread(() =>
        {
            ShellExtensionBlocklist.Block([clsid]);
            // Escapade blocks on its UI thread (an STA); shell code may ask from any apartment.
            fromOtherApartment = CreateOnNewThread(clsid, ApartmentState.MTA);
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        Assert.Equal(CLASS_E_CLASSNOTAVAILABLE, fromOtherApartment);
    }

    private static int CreateOnNewThread(Guid clsid, ApartmentState apartment)
    {
        int hr = 0;
        var thread = new Thread(() =>
        {
            var iid = new Guid("00000000-0000-0000-C000-000000000046"); // IUnknown
            hr = CoCreateInstance(clsid, 0, CLSCTX_INPROC_SERVER, iid, out var obj);
            if (obj != 0)
                Marshal.Release(obj);
        });
        thread.SetApartmentState(apartment);
        thread.Start();
        thread.Join();
        return hr;
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint obj);
}
