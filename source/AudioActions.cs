using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

internal static class AudioActions
{
    private static readonly Guid DeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid PolicyClient = new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    private static readonly Guid FriendlyName = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0");

    internal sealed class Output
    {
        internal string Id;
        internal string Name;
    }

    private static void Check(int code) { if (code < 0) Marshal.ThrowExceptionForHR(code); }
    private static void Release(object value) { if (value != null) Marshal.ReleaseComObject(value); }
    private static Enumerator Open() { return (Enumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(DeviceEnumerator, true)); }

    internal static string ApplicationName(string executable)
    {
        string name = Path.GetFileName(executable);
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
    }

    internal static AudioLevel?[] ReadMeters(string[] sources)
    {
        var levels = new Dictionary<string, AudioLevel>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(sources.Where(name => name != null && name != DeckSnapshot.SystemVolume && name != DeckSnapshot.SpotifyVolume),
                                        StringComparer.OrdinalIgnoreCase);
        if (sources.Contains(DeckSnapshot.SystemVolume))
        {
            try
            {
                AudioLevel? volume = ReadSystemVolume();
                if (volume.HasValue) levels.Add(DeckSnapshot.SystemVolume, volume.Value);
            }
            catch (COMException) { }
        }
        if (names.Count != 0)
        {
            try
            {
                var targets = new Dictionary<int, string>();
                foreach (string name in names)
                    foreach (Process process in Process.GetProcessesByName(name))
                        using (process) targets[process.Id] = name;
                if (targets.Count != 0) WithEndpoints(device => ReadSessions(device, (pid, volume) => {
                    string name;
                    if (!targets.TryGetValue(pid, out name)) return false;
                    float level;
                    bool muted;
                    if (volume.GetMasterVolume(out level) < 0 || volume.GetMute(out muted) < 0) return false;
                    var candidate = new AudioLevel(level, muted);
                    AudioLevel prior;
                    if (!levels.TryGetValue(name, out prior) || (prior.Muted && !muted)
                        || (prior.Muted == muted && candidate.Percent > prior.Percent))
                        levels[name] = candidate;
                    return false;
                }));
            }
            catch (COMException) { }
        }
        return sources.Select(name => {
            AudioLevel level;
            return name != null && levels.TryGetValue(name, out level) ? (AudioLevel?)level : null;
        }).ToArray();
    }

    internal static AudioLevel? ReadSystemVolume()
    {
        return WithSystemVolume<AudioLevel?>(endpoint => {
            float level;
            bool muted;
            if (endpoint.GetMasterVolumeLevelScalar(out level) < 0 || endpoint.GetMute(out muted) < 0) return null;
            return new AudioLevel(level, muted);
        });
    }

    internal static void AdjustSystem(int step)
    {
        bool applied = WithSystemVolume(endpoint => {
            Guid context = Guid.Empty;
            if (step == 0)
            {
                bool muted;
                Check(endpoint.GetMute(out muted));
                Check(endpoint.SetMute(!muted, ref context));
            }
            else
            {
                float level;
                Check(endpoint.GetMasterVolumeLevelScalar(out level));
                Check(endpoint.SetMasterVolumeLevelScalar(Math.Max(0f, Math.Min(1f, level + step / 100f)), ref context));
            }
            return true;
        });
        if (!applied) throw new InvalidOperationException("Windowsの既定の出力を取得できません。");
    }

    private static T WithSystemVolume<T>(Func<EndpointVolume,T> operation)
    {
        Enumerator enumerator = Open();
        try
        {
            Device device;
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) < 0) return default(T);
            try
            {
                object api;
                Guid iid = typeof(EndpointVolume).GUID;
                if (device.Activate(ref iid, 23, IntPtr.Zero, out api) < 0) return default(T);
                try { return operation((EndpointVolume)api); }
                finally { Release(api); }
            }
            finally { Release(device); }
        }
        finally { Release(enumerator); }
    }

    internal static List<Output> Outputs()
    {
        var result = new List<Output>();
        WithEndpoints(device => {
            string id;
            Check(device.GetId(out id));
            PropertyStore store;
            Check(device.OpenPropertyStore(0, out store));
            try
            {
                var key = new PropertyKey { Format = FriendlyName, Id = 14 };
                PropVariant value;
                Check(store.GetValue(ref key, out value));
                try
                {
                    string name = value.Type == 31 ? Marshal.PtrToStringUni(value.Value) : id;
                    result.Add(new Output { Id = id, Name = string.IsNullOrEmpty(name) ? id : name });
                }
                finally { PropVariantClear(ref value); }
            }
            finally { Release(store); }
        });
        return result.OrderBy(output => output.Name, StringComparer.CurrentCultureIgnoreCase)
                     .ThenBy(output => output.Id, StringComparer.Ordinal).ToList();
    }

    internal static string DefaultOutput()
    {
        Enumerator enumerator = Open();
        try
        {
            Device device;
            if (enumerator.GetDefaultAudioEndpoint(0,1,out device) < 0) return null;
            try { string id; Check(device.GetId(out id)); return id; }
            finally { Release(device); }
        }
        finally { Release(enumerator); }
    }

    internal static void SwitchOutput(string target,string other = null)
    {
        var outputs = Outputs();
        if (outputs.Count == 0) throw new InvalidOperationException("接続中の音声出力がありません。");
        var previous = new string[3];
        Enumerator enumerator = Open();
        try
        {
            for (int role = 0; role < previous.Length; role++)
            {
                Device device;
                if (enumerator.GetDefaultAudioEndpoint(0, role, out device) < 0) continue;
                try { Check(device.GetId(out previous[role])); }
                finally { Release(device); }
            }
        }
        finally { Release(enumerator); }
        if (target == "@next")
            target = outputs[(outputs.FindIndex(output => output.Id == previous[1]) + 1) % outputs.Count].Id;
        else target = DeckFeatures.NextOutput(previous[1],target,other);
        if (!outputs.Any(output => output.Id == target))
            throw new InvalidOperationException("指定された音声出力は接続されていません。");

        var policy = (AudioPolicy)Activator.CreateInstance(Type.GetTypeFromCLSID(PolicyClient, true));
        int changed = 0;
        try
        {
            for (; changed < previous.Length; changed++) Check(policy.SetDefaultEndpoint(target, changed));
        }
        catch (COMException)
        {
            for (int role = 0; role < changed; role++)
                if (previous[role] != null) policy.SetDefaultEndpoint(previous[role], role);
            throw;
        }
        finally { Release(policy); }
    }

    internal static void AdjustApplication(string executable, int step)
    {
        string name = ApplicationName(executable);
        WithVolumes(process => string.Equals(process, name, StringComparison.OrdinalIgnoreCase), volumes => {
            if (step == 0) { ToggleMute(volumes); return; }
            foreach (Volume volume in volumes)
            {
                float level;
                Check(volume.GetMasterVolume(out level));
                Guid context = Guid.Empty;
                Check(volume.SetMasterVolume(Math.Max(0f, Math.Min(1f, level + step / 100f)), ref context));
            }
        });
    }

    private static void ToggleMute(List<Volume> volumes)
    {
        bool anyUnmuted = volumes.Any(volume => {
            bool muted;
            Check(volume.GetMute(out muted));
            return !muted;
        });
        foreach (Volume volume in volumes)
        {
            Guid context = Guid.Empty;
            Check(volume.SetMute(anyUnmuted, ref context));
        }
    }

    private static void WithEndpoints(Action<Device> visit)
    {
        Enumerator enumerator = Open();
        try
        {
            DeviceCollection endpoints;
            Check(enumerator.EnumAudioEndpoints(0, 1, out endpoints));
            try
            {
                uint count;
                Check(endpoints.GetCount(out count));
                for (uint i = 0; i < count; i++)
                {
                    Device device;
                    Check(endpoints.Item(i, out device));
                    try { visit(device); }
                    finally { Release(device); }
                }
            }
            finally { Release(endpoints); }
        }
        finally { Release(enumerator); }
    }

    internal static IEnumerable<string> SessionExecutables()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            WithEndpoints(device => ReadSessions(device,(pid,volume) => {
                try { using (var process = Process.GetProcessById(pid)) names.Add(process.ProcessName + ".exe"); }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                return false;
            }));
        }
        catch (ExternalException) { }
        return names;
    }

    private static void WithVolumes(Func<string, bool> matches, Action<List<Volume>> apply)
    {
        var selected = new List<Volume>();
        try
        {
            WithEndpoints(device => ReadSessions(device, (pid, volume) => {
                try
                {
                    using (Process process = Process.GetProcessById(pid))
                    {
                        if (!matches(process.ProcessName)) return false;
                        selected.Add(volume);
                        return true;
                    }
                }
                catch (ArgumentException) { return false; }
                catch (InvalidOperationException) { return false; }
                catch (System.ComponentModel.Win32Exception) { return false; }
            }));
            if (selected.Count == 0) throw new InvalidOperationException("対象アプリの音声セッションがありません。");
            apply(selected);
        }
        finally { foreach (Volume volume in selected) Release(volume); }
    }

    private static void ReadSessions(Device device, Func<int, Volume, bool> visit)
    {
        object api;
        Guid iid = typeof(SessionManager).GUID;
        if (device.Activate(ref iid, 23, IntPtr.Zero, out api) < 0) return;
        try
        {
            Sessions sessions;
            Check(((SessionManager)api).GetSessionEnumerator(out sessions));
            try
            {
                int count;
                Check(sessions.GetCount(out count));
                for (int i = 0; i < count; i++)
                {
                    object instance;
                    if (sessions.GetSession(i, out instance) < 0) continue;
                    bool keep = false;
                    try
                    {
                        var session = instance as Session;
                        var volume = instance as Volume;
                        uint pid;
                        int state;
                        if (session == null || volume == null || session.GetState(out state) < 0 || state == 2
                            || session.GetProcessId(out pid) < 0 || pid == 0 || pid > int.MaxValue) continue;
                        keep = visit((int)pid, volume);
                    }
                    finally { if (!keep) Release(instance); }
                }
            }
            finally { Release(sessions); }
        }
        finally { Release(api); }
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface EndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr callback);
        void UnregisterControlChangeNotify(IntPtr callback);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float level, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float level, ref Guid context);
        void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        void GetChannelVolumeLevel(uint channel, out float level);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey
    {
        internal Guid Format;
        internal uint Id;
    }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVariant
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal IntPtr Value;
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Enumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint state, out DeviceCollection collection);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out Device device);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface DeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out Device device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Device
    {
        [PreserveSig] int Activate(ref Guid iid, uint cls, IntPtr activation, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(int mode, out PropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface PropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface SessionManager
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr guid, uint flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, uint flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out Sessions sessions);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Sessions
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Session
    {
        [PreserveSig] int GetState(out int state);
        // Unused methods occupy their native vtable positions.
        void GetDisplayName(); void SetDisplayName(); void GetIconPath(); void SetIconPath();
        void GetGroupingParam(); void SetGroupingParam(); void RegisterAudioSessionNotification();
        void UnregisterAudioSessionNotification(); void GetSessionIdentifier(); void GetSessionInstanceIdentifier();
        [PreserveSig] int GetProcessId(out uint id);
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Volume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface AudioPolicy
    {
        // Only the endpoint setter is used. Keep the preceding methods in vtable order.
        void GetMixFormat(); void GetDeviceFormat(); void ResetDeviceFormat(); void SetDeviceFormat();
        void GetProcessingPeriod(); void SetProcessingPeriod(); void GetShareMode(); void SetShareMode();
        void GetPropertyValue(); void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string device, int role);
    }
}
