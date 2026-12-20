using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace AetherRGB.App;

/// <summary>Richtet den inpoutx64-Port-Treiber ein, ohne Zusatzsoftware: Die Treiber-DLL steckt als
/// Ressource in der ohnehin mitgelieferten LibreHardwareMonitorLib (dieselbe, die die Kühlung nutzt).
/// <c>IsInpOutDriverOpen()</c> der DLL installiert/startet den eingebetteten Treiber selbst
/// (Adminrechte nötig — AetherRGB läuft für Mainboard-Zugriff ohnehin erhöht).</summary>
internal static class InpOutDriverLoader
{
    private const string ResourceName = "LibreHardwareMonitor.Resources.inpoutx64.gz";

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int IsInpOutDriverOpenFn();

    private static IntPtr _module;

    public static bool EnsureDriver()
    {
        if (_module == IntPtr.Zero)
        {
            var dll = Extract();
            if (dll is null) return false;
            _module = NativeLibrary.Load(dll);
        }
        var fn = Marshal.GetDelegateForFunctionPointer<IsInpOutDriverOpenFn>(NativeLibrary.GetExport(_module, "IsInpOutDriverOpen"));
        return fn() != 0;
    }

    private static string? Extract()
    {
        var asm = typeof(LibreHardwareMonitor.Hardware.Computer).Assembly;
        using var res = asm.GetManifestResourceStream(ResourceName);
        if (res is null) return null;
        using var raw = new MemoryStream();
        res.CopyTo(raw);
        var bytes = raw.ToArray();

        // Die Ressource beginnt nicht immer direkt mit der GZip-Kennung (1F 8B) — erst dort einsteigen.
        int start = -1;
        for (int i = 0; i < Math.Min(16, bytes.Length - 1); i++)
            if (bytes[i] == 0x1F && bytes[i + 1] == 0x8B) { start = i; break; }
        if (start < 0) return null;

        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AetherRGB");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "inpoutx64.dll");
        using var gz = new GZipStream(new MemoryStream(bytes, start, bytes.Length - start), CompressionMode.Decompress);
        using var dllBytes = new MemoryStream();
        gz.CopyTo(dllBytes);
        var data = dllBytes.ToArray();
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(data))
            File.WriteAllBytes(path, data);
        return path;
    }
}
