using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;

namespace Prox.Windows;

internal static class Shortcut
{
    internal const string ApplicationId = "AyushHui.PROX";
    private static PropertyKey ApplicationIdKey => AppModelKey(5);
    private static PropertyKey AppModelKey(uint id) => new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), id);

    public static void SetWindowIdentity(IntPtr window, string executable, string icon)
    {
        var iid = typeof(IPropertyStore).GUID;
        Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(window, in iid, out var store));
        try
        {
            SetText(store, AppModelKey(2), $"\"{executable}\"");
            SetText(store, AppModelKey(3), $"{icon},0");
            SetText(store, AppModelKey(4), "PROX");
            // The Shell reads the relaunch properties when the window's explicit ID is assigned.
            SetText(store, ApplicationIdKey, ApplicationId);
        }
        finally { Marshal.FinalReleaseComObject(store); }
    }

    private static void SetText(IPropertyStore store, PropertyKey key, string text)
    {
        var value = new PropertyValue { Type = 31, Text = Marshal.StringToCoTaskMemUni(text) };
        try { store.SetValue(ref key, ref value); }
        finally { Marshal.FreeCoTaskMem(value.Text); }
    }

    public static string PublishIcon(string executable, Stream icon)
    {
        using var bytes = new MemoryStream();
        icon.CopyTo(bytes);
        var content = bytes.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(content))[..16].ToLowerInvariant();
        // Shell icon caches key by resource path and index. A new icon must get a new path.
        var destination = Path.Combine(Path.GetDirectoryName(executable)!, $"prox-{hash}.ico");
        if (!File.Exists(destination) || !File.ReadAllBytes(destination).AsSpan().SequenceEqual(content))
        {
            var temporary = $"{destination}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(temporary, content);
                File.Move(temporary, destination, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
        return destination;
    }

    public static void EnsureAvailable(string path, string executable)
    {
        if (File.Exists(path) && !PointsTo(path, executable))
            throw new IOException($"A different PROX shortcut already exists at {path}. Rename it before continuing.");
    }

    public static bool PointsTo(string path, string executable)
    {
        if (!File.Exists(path)) return false;
        var link = (IShellLink)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var target = new StringBuilder(32768);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 4); // SLGP_RAWPATH
            return string.Equals(target.ToString(), executable, StringComparison.OrdinalIgnoreCase);
        }
        catch (COMException) { return false; }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    public static void Create(string path, string executable, string icon)
    {
        EnsureAvailable(path, executable);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".prox-shortcut-{Guid.NewGuid():N}.lnk");
        var link = (IShellLink)new ShellLink();
        try
        {
            link.SetPath(executable);
            link.SetWorkingDirectory(Path.GetDirectoryName(executable)!);
            link.SetIconLocation(icon, 0);
            link.SetDescription("PROX desktop dashboard and local proxy");
            var store = (IPropertyStore)link;
            SetText(store, ApplicationIdKey, ApplicationId);
            store.Commit();
            ((IPersistFile)link).Save(temporary, true);
            bool exists = File.Exists(path);
            File.Move(temporary, path, overwrite: exists);
            SHChangeNotify(exists ? 0x00002000u : 0x00000002u, 0x0005, path, IntPtr.Zero);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
            File.Delete(temporary);
        }
    }

    public static void RefreshOwnedLinks(string executable, string icon)
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var legacy = Path.Combine(localData, "PROX", "PROX.exe");
        var start = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var pinned = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");
        var paths = new List<string>();
        if (start.Length > 0) paths.Add(Path.Combine(start, "PROX.lnk"));
        if (desktop.Length > 0) paths.Add(Path.Combine(desktop, "PROX.lnk"));
        try { if (Directory.Exists(pinned)) paths.AddRange(Directory.GetFiles(pinned, "*.lnk")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        foreach (var path in paths.Where(File.Exists)) RefreshExisting(path, executable, legacy, icon);
        SHChangeNotify(0x00002000, 0x0005, executable, IntPtr.Zero); // SHCNE_UPDATEITEM, SHCNF_PATHW
    }

    private static void RefreshExisting(string path, string executable, string legacy, string icon)
    {
        var link = (IShellLink)new ShellLink();
        try
        {
            var file = (IPersistFile)link;
            file.Load(path, 0);
            var buffer = new StringBuilder(32768);
            link.GetPath(buffer, buffer.Capacity, IntPtr.Zero, 4);
            var target = Environment.ExpandEnvironmentVariables(buffer.ToString());
            if (!target.Equals(executable, StringComparison.OrdinalIgnoreCase))
            {
                if (!target.Equals(legacy, StringComparison.OrdinalIgnoreCase) || !HasApplicationId(link)) return;
                link.SetPath(executable);
                link.SetWorkingDirectory(Path.GetDirectoryName(executable)!);
            }
            buffer.Clear();
            link.GetIconLocation(buffer, buffer.Capacity, out var index);
            if (target.Equals(executable, StringComparison.OrdinalIgnoreCase) && index == 0 &&
                buffer.ToString().Equals(icon, StringComparison.OrdinalIgnoreCase)) return;
            link.SetIconLocation(icon, 0);
            file.Save(path, true);
            SHChangeNotify(0x00002000, 0x0005, path, IntPtr.Zero);
        }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException) { }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    private static bool HasApplicationId(IShellLink link)
    {
        var key = ApplicationIdKey;
        ((IPropertyStore)link).GetValue(ref key, out var value);
        try { return value.Type == 31 && Marshal.PtrToStringUni(value.Text) == ApplicationId; }
        finally { PropVariantClear(ref value); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(uint change, uint flags, string path, IntPtr unused);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetPropertyStoreForWindow(IntPtr window, in Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropertyValue value);

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length, IntPtr findData, uint flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription(IntPtr description, int length);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectory(IntPtr directory, int length);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        void GetArguments(IntPtr arguments, int length);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out ushort hotkey);
        void SetHotkey(ushort hotkey);
        void GetShowCmd(out int showCommand);
        void SetShowCmd(int showCommand);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] StringBuilder location, int length, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string location, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropertyValue value);
        void SetValue(ref PropertyKey key, ref PropertyValue value);
        void Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey(Guid format, uint id)
    {
        public Guid Format = format;
        public uint Id = id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropertyValue
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Text;
    }
}
