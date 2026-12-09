using System;
using System.IO;
using Microsoft.Win32;

internal static class WindowsStartup
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string EntryName = "AKP05E-Pro.Bindings";
    internal const string Argument = "--startup";

    internal static string BuildCommand(string executable)
    {
        string path = Path.GetFullPath(executable);
        if (path.IndexOf('"') >= 0) throw new ArgumentException("自動起動のパスが無効です。");
        string command = "\"" + path + "\" " + Argument;
        if (command.Length > 260) throw new IOException("実行ファイルのパスが長すぎます。");
        return command;
    }

    internal static void Apply(bool enabled, string executable)
    {
        string command = enabled ? BuildCommand(executable) : null;
        using (RegistryKey key = enabled ? Registry.CurrentUser.CreateSubKey(RunPath) : Registry.CurrentUser.OpenSubKey(RunPath, true))
        {
            if (key != null) Reconcile(key, command);
            else if (enabled) throw new IOException("Windowsのスタートアップを開けませんでした。");
        }
    }

    internal static void Reconcile(RegistryKey key, string command)
    {
        if (command == null)
        {
            key.DeleteValue(EntryName, false);
            return;
        }
        if (!string.Equals(key.GetValue(EntryName) as string, command, StringComparison.Ordinal))
            key.SetValue(EntryName, command, RegistryValueKind.String);
    }
}
