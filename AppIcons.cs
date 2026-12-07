using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vigie;

/// <summary>Chemin, nom lisible et icône des exécutables, mis en cache (thread UI).</summary>
static class AppIcons
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);
    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr h);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon; public int iIcon; public uint attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string displayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string typeName;
    }

    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, SHGFI_ICON = 0x100, SHGFI_SMALLICON = 0x1, SHGFI_USEFILEATTRIBUTES = 0x10;

    static readonly Dictionary<string, ImageSource> _icons = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Chemin complet de l'exécutable, ou null (processus protégés : System, Registry...).</summary>
    public static string? PathOf(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Nom affiché : la description du fichier (comme le Gestionnaire des tâches), sinon le nom sans « .exe ».</summary>
    public static string NameOf(string exeName, string? path)
    {
        var plain = exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exeName[..^4] : exeName;
        if (path == null) return plain;
        if (_names.TryGetValue(path, out var n)) return n;
        string? desc = null;
        try { desc = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return _names[path] = string.IsNullOrEmpty(desc) || desc.Length > 60 ? plain : desc;
    }

    public static ImageSource Icon(string? path, bool large = false)
    {
        var key = (path ?? ".exe") + (large ? "|32" : "");
        if (_icons.TryGetValue(key, out var img)) return img;
        var info = new SHFILEINFO();
        // Sans chemin : icône générique des programmes
        uint flags = SHGFI_ICON | (large ? 0 : SHGFI_SMALLICON) | (path == null ? SHGFI_USEFILEATTRIBUTES : 0);
        SHGetFileInfo(path ?? ".exe", 0x80, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
        if (info.hIcon == IntPtr.Zero) return path == null ? new DrawingImage() : Icon(null, large);
        try
        {
            img = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            img.Freeze();
        }
        finally { DestroyIcon(info.hIcon); }
        return _icons[key] = img;
    }
}
