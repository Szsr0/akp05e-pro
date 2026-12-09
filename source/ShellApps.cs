using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

internal static class ShellApps
{
    private const string AppsFolder = @"shell:AppsFolder\";
    private static readonly ConcurrentDictionary<string,string> Icons = new ConcurrentDictionary<string,string>(StringComparer.OrdinalIgnoreCase);

    internal sealed class Entry
    {
        internal readonly string Name, Path;
        internal Entry(string name,string path) { Name = name; Path = path; }
        public override string ToString() { return Name; }
    }

    internal static bool IsAppLink(string path)
    {
        if (string.IsNullOrEmpty(path) || !path.StartsWith(AppsFolder,StringComparison.OrdinalIgnoreCase)) return false;
        string id = path.Substring(AppsFolder.Length);
        return id.Length != 0 && id.IndexOfAny(new[] { '\\','/','"','\r','\n' }) < 0;
    }

    internal static List<Entry> List()
    {
        var entries = new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (Environment.SpecialFolder scope in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            string root = Environment.GetFolderPath(scope);
            if (root.Length == 0 || !Directory.Exists(root)) continue;
            var folders = new Stack<string>();
            folders.Push(root);
            while (folders.Count != 0)
            {
                string current = folders.Pop();
                try
                {
                    foreach (string path in Directory.GetFiles(current))
                    {
                        string extension = Path.GetExtension(path);
                        if (!extension.Equals(".lnk",StringComparison.OrdinalIgnoreCase)
                            && !extension.Equals(".exe",StringComparison.OrdinalIgnoreCase)) continue;
                        string name = Path.GetFileNameWithoutExtension(path);
                        if (!entries.ContainsKey(name)) entries.Add(name,new Entry(name,path));
                    }
                    foreach (string child in Directory.GetDirectories(current))
                        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) folders.Push(child);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        try { AddPackaged(entries); }
        catch (Exception e) { if (!(e is COMException || e is TargetInvocationException || e is InvalidCastException)) throw; }
        return entries.Values.OrderBy(e => e.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    internal static List<Entry> VolumeApps()
    {
        var result = new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in List())
        {
            string exe = VolumeExecutable(entry.Path);
            if (exe != null && !result.ContainsKey(exe)) result.Add(exe,new Entry(entry.Name,exe));
        }
        foreach (string exe in AudioActions.SessionExecutables())
            if (!result.ContainsKey(exe)) result.Add(exe,new Entry(Path.GetFileNameWithoutExtension(exe),exe));
        return result.Values.OrderBy(entry => entry.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    internal static string VolumeExecutable(string path)
    {
        if (IsAppLink(path)) return null;
        string extension = Path.GetExtension(path);
        if (string.Equals(extension,".lnk",StringComparison.OrdinalIgnoreCase))
        {
            try { path = WithShortcut(path,shortcut => Call(shortcut,"TargetPath",BindingFlags.GetProperty) as string); }
            catch (TargetInvocationException) { return null; }
            catch (COMException) { return null; }
        }
        return string.Equals(Path.GetExtension(path),".exe",StringComparison.OrdinalIgnoreCase) ? Path.GetFileName(path) : null;
    }

    private static object Call(object value,string name,BindingFlags flags,params object[] args)
    { return value.GetType().InvokeMember(name,flags,null,value,args); }

    private static void AddPackaged(Dictionary<string,Entry> entries)
    {
        Type shell = Type.GetTypeFromProgID("Shell.Application");
        if (shell == null) return;
        object app = Activator.CreateInstance(shell), folder = null, items = null;
        try
        {
            folder = Call(app,"NameSpace",BindingFlags.InvokeMethod,"shell:AppsFolder");
            if (folder == null) return;
            items = Call(folder,"Items",BindingFlags.InvokeMethod);
            int count = Convert.ToInt32(Call(items,"Count",BindingFlags.GetProperty));
            for (int i=0;i<count;i++)
            {
                object item = Call(items,"Item",BindingFlags.InvokeMethod,i);
                if (item == null) continue;
                try
                {
                    string id = Call(item,"Path",BindingFlags.GetProperty) as string;
                    string name = Call(item,"Name",BindingFlags.GetProperty) as string;
                    string path = AppsFolder + id;
                    if (!string.IsNullOrWhiteSpace(name) && IsAppLink(path) && !entries.ContainsKey(name))
                        entries.Add(name,new Entry(name,path));
                }
                finally { Release(item); }
            }
        }
        finally { Release(items); Release(folder); Release(app); }
    }

    private static void Release(object value)
    { if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }

    internal static string Icon(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string icon = Icons.GetOrAdd(path, key => {
            try { return Extract(key) ?? ""; }
            catch (Exception) { return ""; }
        });
        return icon.Length == 0 ? null : icon;
    }

    private static string Extract(string path)
    {
        if (Path.GetExtension(path).Equals(".lnk",StringComparison.OrdinalIgnoreCase))
            return ShortcutIcon(path);
        if (IsAppLink(path))
        {
            Factory factory;
            Guid iid = typeof(Factory).GUID;
            if (SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out factory) != 0 || factory == null) return null;
            try
            {
                IntPtr bmp;
                if (factory.GetImage(new Size(64,64),5,out bmp) != 0 || bmp == IntPtr.Zero) return null;
                try { using (var image = Image.FromHbitmap(bmp)) return Encode(image); }
                finally { DeleteObject(bmp); }
            }
            finally { Release(factory); }
        }
        FileInfo info;
        if (SHGetFileInfo(path,0,out info,(uint)Marshal.SizeOf(typeof(FileInfo)),0x100) == IntPtr.Zero
            || info.Icon == IntPtr.Zero) return null;
        try { using (var icon = System.Drawing.Icon.FromHandle(info.Icon)) using (var bitmap = icon.ToBitmap()) return Encode(bitmap); }
        finally { DestroyIcon(info.Icon); }
    }

    private static string ShortcutIcon(string path)
    {
        return WithShortcut(path,shortcut => {
            string custom = Call(shortcut,"IconLocation",BindingFlags.GetProperty) as string;
            string iconFile;
            int index;
            if (ParseIconLocation(custom,out iconFile,out index) && File.Exists(iconFile))
            {
                IntPtr icon;
                if (ExtractIconEx(iconFile,index,out icon,IntPtr.Zero,1) == 1 && icon != IntPtr.Zero)
                {
                    try { using (var view = System.Drawing.Icon.FromHandle(icon)) using (var bitmap = view.ToBitmap()) return Encode(bitmap); }
                    finally { DestroyIcon(icon); }
                }
            }
            string target = Call(shortcut,"TargetPath",BindingFlags.GetProperty) as string;
            if (string.IsNullOrWhiteSpace(target)) return null;
            target = Environment.ExpandEnvironmentVariables(target);
            return Path.GetExtension(target).Equals(".lnk",StringComparison.OrdinalIgnoreCase) ? null : Extract(target);
        });
    }

    private static string WithShortcut(string path,Func<object,string> read)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type == null || !File.Exists(path)) return null;
        object shell = Activator.CreateInstance(type), shortcut = null;
        try
        {
            shortcut = Call(shell,"CreateShortcut",BindingFlags.InvokeMethod,path);
            return read(shortcut);
        }
        finally { Release(shortcut); Release(shell); }
    }

    internal static bool ParseIconLocation(string location,out string path,out int index)
    {
        path = null;
        index = 0;
        if (string.IsNullOrWhiteSpace(location)) return false;
        int separator = location.LastIndexOf(',');
        if (separator >= 0 && int.TryParse(location.Substring(separator+1).Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out index))
            location = location.Substring(0,separator);
        path = Environment.ExpandEnvironmentVariables(location.Trim().Trim('"'));
        return path.Length != 0;
    }

    private static string Encode(Image image)
    {
        using (var stream = new MemoryStream())
        {
            image.Save(stream,ImageFormat.Png);
            return Convert.ToBase64String(stream.ToArray());
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct FileInfo
    {
        internal IntPtr Icon;
        internal int Index;
        internal uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] internal string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)] internal string TypeName;
    }
    [ComImport,Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Factory
    {
        [PreserveSig] int GetImage(Size size,uint flags,out IntPtr bitmap);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr SHGetFileInfo(string path,uint attributes,out FileInfo info,uint size,uint flags);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string path,IntPtr binding,ref Guid iid,out Factory item);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] private static extern uint ExtractIconEx(string file,int index,out IntPtr large,IntPtr small,uint count);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
}
