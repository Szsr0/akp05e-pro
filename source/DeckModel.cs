using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Json;
using System.Threading;

public enum ActionKind
{
    None, Key, Shortcut, Media, LaunchApp, LaunchFolder, LaunchFile, Profile, Page,
    AudioOutput, RemovedDiscordShortcut, RemovedDiscordPlayback, ObsReplay, ObsScreenshot, AppVolume, SystemVolume, SpotifyVolume,
    DiscordRpcMic, DiscordRpcDeafen, OpenUrl
}

public sealed class Binding
{
    public ActionKind Kind { get; set; }
    public string Value { get; set; }
    public int Step { get; set; }
    public string VolumeGroup { get; set; }
    public string OtherValue { get; set; }
    public string DirectionGroup { get; set; }
    public string LabelA { get; set; }
    public string LabelB { get; set; }
    public string SiteIcon { get; set; }

    internal Binding Copy(Dictionary<string,string> pages,string sourceProfile,string newProfile)
    {
        var copy = (Binding)MemberwiseClone();
        string target;
        if (Kind == ActionKind.Page && Value != null && pages.TryGetValue(Value,out target)) copy.Value = target;
        if (Kind == ActionKind.Profile && sourceProfile != null && Value == sourceProfile) copy.Value = newProfile;
        return copy;
    }
}

public sealed class Slot
{
    public int Id { get; set; }
    public Binding Action { get; set; }
    public string Image { get; set; }
    public bool ShowLabel { get; set; }

    internal Slot Copy(Dictionary<string,string> pages,string sourceProfile,string newProfile)
    {
        var copy = (Slot)MemberwiseClone();
        if (Action != null) copy.Action = Action.Copy(pages,sourceProfile,newProfile);
        return copy;
    }
}

public sealed class Page
{
    public string Id { get; set; }
    public string Name { get; set; }
    public List<Slot> Slots { get; set; }
    public List<StripMeterMode> StripMeters { get; set; }
    public List<string> KnobIcons { get; set; }

    internal Page Duplicate(string name)
    {
        return Copy(name,new Dictionary<string,string> { { Id,Guid.NewGuid().ToString("N") } });
    }

    internal Page Copy(string name,Dictionary<string,string> pages,string sourceProfile = null,string newProfile = null)
    {
        return new Page {
            Id = pages[Id], Name = name,
            Slots = Slots.Select(slot => slot.Copy(pages,sourceProfile,newProfile)).ToList(),
            StripMeters = StripMeters == null ? null : new List<StripMeterMode>(StripMeters),
            KnobIcons = KnobIcons == null ? null : new List<string>(KnobIcons)
        };
    }

    internal Slot Get(int id) { return Slots.Find(x => x.Id == id); }
    internal StripMeterMode MeterAt(int index)
    {
        return StripMeters != null && index < StripMeters.Count ? StripMeters[index] : StripMeterMode.Auto;
    }
    internal void SetMeter(int index, StripMeterMode mode)
    {
        if (StripMeters == null) StripMeters = new List<StripMeterMode>();
        while (StripMeters.Count <= index) StripMeters.Add(StripMeterMode.Auto);
        StripMeters[index] = mode;
    }
    internal string KnobIconAt(int index)
    {
        return KnobIcons != null && index < KnobIcons.Count ? KnobIcons[index] : null;
    }
    internal void SetKnobIcon(int index,string icon)
    {
        if (KnobIcons == null) KnobIcons = new List<string>();
        while (KnobIcons.Count <= index) KnobIcons.Add(null);
        KnobIcons[index] = icon;
    }
    internal void Put(int id, Binding action, string image)
    {
        Slot old = Get(id);
        bool label = old != null && old.ShowLabel;
        Slots.RemoveAll(slot => slot.Id == id);
        if (action != null || image != null || label) Slots.Add(new Slot { Id = id, Action = action, Image = image, ShowLabel = label });
    }

    internal void SetLabel(int id, bool visible)
    {
        Slot slot = Get(id);
        if (slot == null)
        {
            if (visible) Slots.Add(new Slot { Id = id, ShowLabel = true });
            return;
        }
        Slots.Remove(slot);
        if (visible || slot.Action != null || slot.Image != null)
            Slots.Add(new Slot { Id = id, Action = slot.Action, Image = slot.Image, ShowLabel = visible });
    }
}

public sealed class Profile
{
    public string Id { get; set; }
    public string Name { get; set; }
    public string SelectedPage { get; set; }
    public List<Page> Pages { get; set; }
    public List<Slot> Navigation { get; set; }
    public KnobLighting Lighting { get; set; }
    internal Page Current { get { return Pages.Find(page => page.Id == SelectedPage) ?? Pages[0]; } }
    internal Slot Get(int id) { return Current.Get(id) ?? Navigation.Find(slot => slot.Id == id); }

    internal Profile Duplicate(string name)
    {
        string id = Guid.NewGuid().ToString("N");
        var pages = Pages.ToDictionary(page => page.Id,page => Guid.NewGuid().ToString("N"));
        return new Profile {
            Id = id, Name = name, SelectedPage = pages[Current.Id], Lighting = Lighting == null ? null : Lighting.Copy(),
            Pages = Pages.Select(page => page.Copy(page.Name,pages,Id,id)).ToList(),
            Navigation = Navigation.Select(slot => slot.Copy(pages,Id,id)).ToList()
        };
    }
}

public sealed class IntegrationSettings
{
    public int ObsPort { get; set; }
    public string ObsPassword { get; set; }
    public string ScreenshotFolder { get; set; }
    public bool? StartWithWindows { get; set; }
    public SpotifyTarget Spotify { get; set; }
    public DiscordOptions Discord { get; set; }
    public KnobLighting Lighting { get; set; }

    internal IntegrationSettings WithDiscord(DiscordOptions target)
    {
        var copy = (IntegrationSettings)MemberwiseClone();
        copy.Discord = target;
        return copy;
    }

    internal IntegrationSettings WithSpotify(SpotifyTarget target)
    {
        var copy = (IntegrationSettings)MemberwiseClone();
        copy.Spotify = target;
        return copy;
    }
}

public sealed class Workspace
{
    public List<Profile> Profiles { get; set; }
    public string SelectedProfile { get; set; }
    public IntegrationSettings Settings { get; set; }
    public List<int> ImageSlots { get; set; }
    public List<Slot> GlobalActions { get; set; }
    internal Profile Current { get { return Profiles.Find(profile => profile.Id == SelectedProfile) ?? Profiles[0]; } }

    internal static Page NewPage(string name)
    {
        return new Page { Id = Guid.NewGuid().ToString("N"), Name = name, Slots = new List<Slot>() };
    }

    internal static Profile NewProfile(string name)
    {
        var page = NewPage("ページ 1");
        return new Profile { Id = Guid.NewGuid().ToString("N"), Name = name,
                             SelectedPage = page.Id, Pages = new List<Page> { page }, Navigation = new List<Slot>() };
    }

    internal static Workspace Load(string path, string previousBindings)
    {
        if (File.Exists(path))
        {
            Workspace result;
            using (var file = File.OpenRead(path))
                result = (Workspace)new DataContractJsonSerializer(typeof(Workspace)).ReadObject(file);
            if (result == null || result.Profiles == null || result.Profiles.Count == 0
                || result.Profiles.Any(p => p == null || string.IsNullOrEmpty(p.Id) || p.Pages == null || p.Pages.Count == 0
                    || p.Pages.Any(s => s == null || string.IsNullOrEmpty(s.Id) || s.Slots == null || s.Slots.Any(x => x == null))))
                throw new InvalidDataException("プロファイルの形式が正しくありません。");
            if (result.Settings == null) result.Settings = new IntegrationSettings();
            if (result.ImageSlots == null) result.ImageSlots = new List<int>();
            if (result.GlobalActions == null) result.GlobalActions = new List<Slot>();
            if (result.Settings.Lighting != null)
            {
                foreach (Profile saved in result.Profiles)
                    if (saved.Lighting == null) saved.Lighting = result.Settings.Lighting.Copy();
                result.Settings.Lighting = null;
            }
            result.RemoveOldDiscordActions();
            return result;
        }
        var profile = NewProfile("メイン");
        var workspace = new Workspace { Profiles = new List<Profile> { profile }, SelectedProfile = profile.Id,
                                        Settings = new IntegrationSettings { ObsPort = 4455 }, ImageSlots = new List<int>(),
                                        GlobalActions = new List<Slot>() };
        if (File.Exists(previousBindings)) workspace.Import(previousBindings);
        return workspace;
    }

    internal static bool RemovedAction(ActionKind kind)
    {
        return kind == ActionKind.RemovedDiscordShortcut || kind == ActionKind.RemovedDiscordPlayback;
    }

    private void RemoveOldDiscordActions()
    {
        GlobalActions.RemoveAll(slot => slot == null || (slot.Action != null && RemovedAction(slot.Action.Kind)));
        foreach (var profile in Profiles)
        {
            if (profile.Navigation == null) profile.Navigation = new List<Slot>();
            profile.Navigation.RemoveAll(slot => slot == null || (slot.Action != null && RemovedAction(slot.Action.Kind)));
            foreach (var page in profile.Pages)
                foreach (var old in page.Slots.Where(slot => slot.Action != null && RemovedAction(slot.Action.Kind)).ToArray())
                {
                    for (int group = 0;group < 2;group++)
                        for (int index = 0;index < (group == 0 ? 10 : 4);index++)
                            if (old.Id == DeckLayout.Id(group,index,1))
                            {
                                int wire = DeckLayout.WireImage(group,index);
                                if (!ImageSlots.Contains(wire)) ImageSlots.Add(wire);
                            }
                    page.Put(old.Id,null,old.Image);
                }
        }
    }

    internal void Import(string path)
    {
        var previous = Program.ReadBindingTokens(path);
        foreach (var entry in previous)
        {
            Slot existing = Current.Current.Get(entry.Key);
            Current.Current.Put(entry.Key, new Binding {
                Kind = entry.Value.Length == 1 ? ActionKind.Key : ActionKind.Shortcut,
                Value = string.Join(" + ", entry.Value)
            }, existing == null ? null : existing.Image);
        }
    }

    internal void Save(string path)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                new DataContractJsonSerializer(typeof(Workspace)).WriteObject(file, this);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void Navigate(Binding action)
    {
        if (action.Kind == ActionKind.Profile)
        {
            if (action.Value == "@next") SelectedProfile = Profiles[(Profiles.IndexOf(Current) + 1) % Profiles.Count].Id;
            else if (Profiles.Any(profile => profile.Id == action.Value)) SelectedProfile = action.Value;
            return;
        }
        Profile current = Current;
        if (action.Value == "@previous" || action.Value == "@next")
        {
            int offset = action.Value == "@previous" ? -1 : 1;
            int index = current.Pages.IndexOf(current.Current);
            current.SelectedPage = current.Pages[(index + offset + current.Pages.Count) % current.Pages.Count].Id;
        }
        else if (action.Value == "@first") current.SelectedPage = current.Pages[0].Id;
        else if (current.Pages.Any(page => page.Id == action.Value)) current.SelectedPage = action.Value;
    }

    internal Binding Resolve(int id)
    {
        Slot universal = GlobalActions.Find(slot => slot.Id == id);
        if (universal != null) return universal.Action;
        Slot local = Current.Current.Get(id);
        if (local != null && local.Action != null) return local.Action;
        Slot navigation = Current.Navigation.Find(slot => slot.Id == id);
        return navigation == null ? null : navigation.Action;
    }

    internal void SwapButtons(int first,int second)
    {
        if (first == second) return;
        SwapSlots(Current.Current.Slots,first,second);
        SwapSlots(GlobalActions,first,second);
    }

    private static void SwapSlots(List<Slot> slots,int first,int second)
    {
        Slot a = slots.Find(slot => slot.Id == first), b = slots.Find(slot => slot.Id == second);
        slots.RemoveAll(slot => slot.Id == first || slot.Id == second);
        if (a != null) slots.Add(new Slot { Id = second, Action = a.Action, Image = a.Image, ShowLabel = a.ShowLabel });
        if (b != null) slots.Add(new Slot { Id = first, Action = b.Action, Image = b.Image, ShowLabel = b.ShowLabel });
    }
}

internal static class DeckLayout
{
    internal static readonly int[,] Knobs = { { 0xA0, 0x37, 0xA1 }, { 0x50, 0x35, 0x51 },
                                              { 0x90, 0x33, 0x91 }, { 0x70, 0x36, 0x71 } };
    internal static int Id(int group, int index, int turn)
    {
        if (group == 0) return (index + 1) * 256 + 1;
        if (group == 1) return (0x40 + index) * 256;
        return Knobs[index, turn] * 256 + (turn == 1 ? 1 : 0);
    }

    internal static int WireImage(int group, int index)
    {
        return group == 0 ? (index < 5 ? 11 + index : 1 + index) : 1 + index;
    }

    internal static bool IsStrip(int wire) { return wire >= 1 && wire <= 4; }
}

internal static class KnobVolume
{
    internal static bool IsKind(ActionKind kind)
    {
        return kind == ActionKind.AppVolume || kind == ActionKind.SystemVolume || kind == ActionKind.SpotifyVolume;
    }

    internal static void Assign(Page page, int knob, Binding binding)
    {
        string group = Guid.NewGuid().ToString("N");
        int step = Math.Abs(binding.Step);
        for (int direction = 0; direction < 3; direction++)
        {
            int id = DeckLayout.Id(2, knob, direction);
            Slot previous = page.Get(id);
            page.Put(id, new Binding { Kind = binding.Kind, Value = binding.Value, VolumeGroup = group,
                                      Step = direction == 0 ? -step : direction == 2 ? step : 0 },
                     previous == null ? null : previous.Image);
        }
    }

    internal static int StepAt(Page page, int knob, Binding binding)
    {
        if (binding == null) return 5;
        if (binding.Step != 0) return Math.Abs(binding.Step);
        if (binding.VolumeGroup != null)
        {
            Slot right = page.Get(DeckLayout.Id(2, knob, 2));
            if (right != null && right.Action != null && right.Action.VolumeGroup == binding.VolumeGroup)
                return Math.Max(1, Math.Abs(right.Action.Step));
        }
        return 5;
    }
}

internal static class Artwork
{
    internal static string Import(string path, bool strip)
    {
        using (var file = File.OpenRead(path))
        {
            if (file.Length > 32 * 1024 * 1024) throw new InvalidDataException("画像は32 MB以下にしてください。");
            using (var asset = Image.FromStream(file, false, true))
            {
                if (asset.Width > 8192 || asset.Height > 8192)
                    throw new InvalidDataException("画像は8192 × 8192ピクセル以下にしてください。");
                return Convert.ToBase64String(Jpeg(asset, strip, false));
            }
        }
    }

    internal static Bitmap Preview(string data)
    {
        if (data == null) return null;
        using (var bytes = new MemoryStream(Convert.FromBase64String(data)))
        using (var image = Image.FromStream(bytes, false, true))
            return new Bitmap(image);
    }

    internal static byte[] ToWire(string data, bool strip)
    {
        using (var image = Preview(data)) return Jpeg(image, strip, true);
    }

    private static byte[] Jpeg(Image image, bool strip, bool rotate)
    {
        int width = strip ? 176 : 112;
        const int Height = 112;
        using (var output = new Bitmap(width, Height, PixelFormat.Format24bppRgb))
        {
            using (Graphics canvas = Graphics.FromImage(output))
            {
                canvas.Clear(Color.Black);
                if (image != null)
                {
                    double scale = Math.Min((double)width / image.Width, (double)Height / image.Height);
                    int w = (int)Math.Round(image.Width * scale), h = (int)Math.Round(image.Height * scale);
                    canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    canvas.DrawImage(image, (width - w) / 2, (Height - h) / 2, Math.Max(1, w), Math.Max(1, h));
                }
            }
            if (rotate) output.RotateFlip(RotateFlipType.Rotate180FlipNone);
            using (var result = new MemoryStream())
            {
                output.Save(result, ImageFormat.Jpeg);
                return result.ToArray();
            }
        }
    }
}

internal sealed class DeckSnapshot
{
    internal const string SystemVolume = "@system";
    internal const string SpotifyVolume = "@spotify";
    internal readonly Dictionary<int, Binding> Actions = new Dictionary<int, Binding>();
    internal readonly string[] Images = new string[16];
    internal readonly string[] KnobPictures = new string[4];
    internal readonly IconSpec[] Icons = new IconSpec[16];
    internal readonly Binding[] PictureActions = new Binding[16];
    internal readonly bool[] PictureLabels = new bool[16];
    internal readonly bool[] ManagedImages = new bool[16];
    internal readonly string[] MeterSources = new string[4];
    internal readonly bool[] PageSections = new bool[4];
    internal readonly bool[] MediaSections = new bool[4];
    internal readonly string ProfileName, PageName;
    internal readonly int ProfileNumber, PageNumber, PageCount;
    internal readonly bool NeedsMedia, NeedsOutput, NeedsDiscord, NeedsWindowsLevel;
    internal readonly bool HasMeters;
    internal readonly IntegrationSettings Settings;
    internal readonly KnobLighting Lighting;

    internal DeckSnapshot(Workspace workspace)
    {
        Page page = workspace.Current.Current;
        Settings = workspace.Settings;
        Lighting = workspace.Current.Lighting;
        ProfileName = workspace.Current.Name;
        ProfileNumber = workspace.Profiles.IndexOf(workspace.Current) + 1;
        PageName = page.Name;
        PageNumber = workspace.Current.Pages.IndexOf(page) + 1;
        PageCount = workspace.Current.Pages.Count;
        foreach (int wire in workspace.ImageSlots)
            if ((wire >= 1 && wire <= 4) || (wire >= 6 && wire <= 15)) ManagedImages[wire] = true;
        foreach (Slot slot in workspace.Current.Navigation) if (slot != null && slot.Action != null) Actions[slot.Id] = slot.Action;
        foreach (Slot slot in page.Slots) if (slot.Action != null) Actions[slot.Id] = slot.Action;
        foreach (Slot slot in workspace.GlobalActions) if (slot != null && slot.Action != null) Actions[slot.Id] = slot.Action;
        for (int i=0;i<KnobPictures.Length;i++)
            KnobPictures[i] = SampleIcons.ImageData(SampleIcons.Find(page.KnobIconAt(i)),false);
        bool hasApplicationMeter = false;
        for (int i = 0; i < MeterSources.Length; i++)
        {
            StripMeterMode mode = page.MeterAt(i);
            if (mode == StripMeterMode.Off) continue;
            if (mode == StripMeterMode.Windows) { MeterSources[i] = SystemVolume; continue; }
            if (mode == StripMeterMode.Media) { MediaSections[i] = true; continue; }
            if (mode == StripMeterMode.Page) { PageSections[i] = true; continue; }
            var related = new[] { DeckLayout.Id(2,i,0), DeckLayout.Id(2,i,1), DeckLayout.Id(2,i,2), DeckLayout.Id(1,i,1) }
                .Where(id => Actions.ContainsKey(id)).Select(id => Actions[id]).ToArray();
            if (related.Any(binding => binding.Kind == ActionKind.Page && binding.DirectionGroup != null))
            { PageSections[i] = true; continue; }
            if (related.Any(binding => binding.Kind == ActionKind.Media && IsPlayback(binding.Value)))
            { MediaSections[i] = true; continue; }
            foreach (int turn in new[] { 2, 0 })
            {
                Binding binding;
                if (!Actions.TryGetValue(DeckLayout.Id(2, i, turn), out binding) || !KnobVolume.IsKind(binding.Kind)) continue;
                if (binding.Kind == ActionKind.AppVolume && string.IsNullOrWhiteSpace(binding.Value)) continue;
                MeterSources[i] = binding.Kind == ActionKind.SystemVolume ? SystemVolume
                    : binding.Kind == ActionKind.SpotifyVolume ? SpotifyVolume : AudioActions.ApplicationName(binding.Value);
                hasApplicationMeter = true;
                break;
            }
        }
        if (Actions.Values.Any(a => a.Kind == ActionKind.Media && IsPlayback(a.Value)) && !MediaSections.Any(value => value))
        {
            for (int i = 0; i < MediaSections.Length; i++)
                if (page.MeterAt(i) == StripMeterMode.Auto && !PageSections[i] && MeterSources[i] == null && KnobPictures[i] == null)
                { MediaSections[i] = true; break; }
        }
        if (!hasApplicationMeter && !MeterSources.Contains(SystemVolume) && page.MeterAt(0) == StripMeterMode.Auto
            && !PageSections[0] && !MediaSections[0] && KnobPictures[0] == null)
            MeterSources[0] = SystemVolume;
        HasMeters = MeterSources.Any(name => name != null);
        for (int group = 0; group < 2; group++)
            for (int i = 0; i < (group == 0 ? 10 : 4); i++)
            {
                Slot slot = page.Get(DeckLayout.Id(group, i, 1));
                int wire = DeckLayout.WireImage(group, i);
                Images[wire] = slot == null ? null : slot.Image;
                PictureLabels[wire] = slot != null && slot.ShowLabel;
                Binding binding;
                Actions.TryGetValue(DeckLayout.Id(group,i,1),out binding);
                if (group == 1 && Images[wire] == null && binding == null && page.MeterAt(i) == StripMeterMode.Auto)
                    Images[wire] = SampleIcons.ImageData(SampleIcons.Find(page.KnobIconAt(i)),true);
                PictureActions[wire] = binding;
                if (Images[wire] == null || PictureLabels[wire] || HasStateBadge(binding))
                    Icons[wire] = IconSpec.For(binding);
                if (Images[wire] != null || Icons[wire] != null) ManagedImages[wire] = true;
            }
        NeedsMedia = MediaSections.Any(value => value) || Actions.Values.Any(a => a.Kind == ActionKind.Media && a.Value == "PLAY_PAUSE");
        NeedsOutput = Actions.Values.Any(a => a.Kind == ActionKind.AudioOutput);
        NeedsDiscord = Actions.Values.Any(a => a.Kind == ActionKind.DiscordRpcMic || a.Kind == ActionKind.DiscordRpcDeafen);
        NeedsWindowsLevel = Actions.Values.Any(a => a.Kind == ActionKind.Media && a.Value == "MUTE");
    }

    internal bool NeedsStatus { get { return HasMeters || NeedsMedia || NeedsOutput || NeedsDiscord || NeedsWindowsLevel; } }
    private static bool IsPlayback(string value) { return value == "PLAY_PAUSE" || value == "PREV_TRACK" || value == "NEXT_TRACK"; }
    private static bool HasStateBadge(Binding binding)
    {
        if (binding == null) return false;
        switch (binding.Kind)
        {
            case ActionKind.AudioOutput: return !string.IsNullOrEmpty(binding.OtherValue);
            case ActionKind.Media: return binding.Value == "MUTE" || binding.Value == "PLAY_PAUSE";
            case ActionKind.Page:
            case ActionKind.Profile:
            case ActionKind.DiscordRpcMic:
            case ActionKind.DiscordRpcDeafen: return true;
            default: return false;
        }
    }
}

internal static partial class Program
{
    internal static ushort[] ShortcutCodes(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new FormatException("キーを入力してください。");
        var keys = value.Split('+').Select(key => KeyCode(key.Trim())).ToArray();
        if (keys.Length > 5 || keys.Any(key => key == 0) || keys.Distinct().Count() != keys.Length)
            throw new FormatException("キーの組み合わせを確認してください。");
        return keys;
    }

    internal static void RunDeck(Func<DeckSnapshot> snapshot, Func<MeterSample> meters, WaitHandle stop, WaitHandle refresh,
                                 Action<Binding, IntegrationSettings> execute, Action<bool, string> status)
    {
        while (!stop.WaitOne(0))
        {
            try
            {
                Dock dock = Enumerate(false);
                if (dock != null)
                {
                    using (var device = Connect(dock, true))
                    {
                        Wake(dock, device, stop);
                        var clock = Stopwatch.StartNew();
                        long ping = 0;
                        KeepAlive(dock, device, clock, ref ping, stop);
                        status(true, null);
                        var report = new byte[dock.InputSize];
                        var output = new DisplayState();
                        KnobLighting appliedLighting = null;
                        DeckSnapshot applied = null;
                        MeterSample appliedMeters = null;
                        while (!stop.WaitOne(0))
                        {
                            KeepAlive(dock, device, clock, ref ping, stop);
                            DeckSnapshot current = snapshot();
                            MeterSample volume = meters();
                            if (current != applied || volume != appliedMeters)
                            {
                                KnobLighting lighting = current.Lighting;
                                if (lighting != appliedLighting)
                                {
                                    if (lighting != null && lighting.Enabled)
                                    {
                                        Write(device,DeckFeatures.LightingPacket(dock.OutputSize,lighting,true),stop);
                                        Write(device,DeckFeatures.LightingPacket(dock.OutputSize,lighting,false),stop);
                                    }
                                    else
                                        Write(device,DeckFeatures.LightingPacket(dock.OutputSize,KnobLighting.Off,false),stop);
                                    appliedLighting = lighting;
                                }
                                for (int i = 1; i < 16; i++)
                                {
                                    if (stop.WaitOne(0) || current != snapshot()) break;
                                    if (!output.NeedsUpdate(current, volume, i)) continue;
                                    WriteImage(dock, device, i, output.Build(current, volume, i), stop);
                                    output.DidUpdate(current, volume, i);
                                }
                                applied = current;
                                appliedMeters = volume;
                                if (current != snapshot()) continue;
                            }
                            int count = Transfer(device, report, false, (int)Math.Max(0, ping - clock.ElapsedMilliseconds), stop, refresh);
                            Binding action;
                            if (!stop.WaitOne(0) && current.Actions.TryGetValue(BindingReportId(report, count), out action))
                                execute(action, current.Settings);
                        }
                    }
                }
            }
            catch (IOException e) { if (!stop.WaitOne(0)) status(false, e.Message); }
            stop.WaitOne(RetryMs);
        }
    }
}

internal sealed class DeckSession
{
    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private readonly AutoResetEvent refresh = new AutoResetEvent(false);
    private readonly BlockingCollection<Action> work = new BlockingCollection<Action>(64);
    private readonly Func<DeckSnapshot> snapshot;
    private readonly Action<Binding> navigate;
    private readonly Action<bool, string> status;
    private readonly Action<string> error;
    private readonly Action finished;
    private readonly Action metersChanged;
    private readonly SpotifyClient spotify;
    private readonly DiscordClient discord;
    private readonly MediaPlayback media = new MediaPlayback();
    private readonly object spotifyPending = new object();
    private readonly List<int> spotifySteps = new List<int>();
    private bool spotifyWorkQueued;
    private SpotifyTarget pendingSpotifyTarget;
    private volatile MeterSample meterSample;
    private volatile bool connected;
    private int meterWakeQueued;

    internal DeckSession(Func<DeckSnapshot> snapshot, Action<Binding> navigate, Action<bool, string> status,
                         Action<string> error, Action finished, Action metersChanged, SpotifyClient spotify, DiscordClient discord)
    {
        this.snapshot = snapshot;
        this.navigate = navigate;
        this.status = status;
        this.error = error;
        this.finished = finished;
        this.metersChanged = metersChanged;
        this.spotify = spotify;
        this.discord = discord;
    }

    internal void Start()
    {
        var commands = new Thread(ProcessActions) { IsBackground = true, Name = "AKP05E Actions" };
        var device = new Thread(() => {
            try { Program.RunDeck(snapshot, () => meterSample, stop.Token.WaitHandle, refresh, Dispatch, OnStatus); }
            catch (Exception e) { error(e.Message); }
            finally
            {
                stop.Cancel();
                commands.Join();
                discord.Disconnect();
                finished();
            }
        }) { IsBackground = true, Name = "AKP05E HID" };
        commands.Start();
        device.Start();
    }

    internal MeterSample Meters { get { return meterSample; } }
    internal void Refresh() { refresh.Set(); WakeMeterWorker(); }
    internal void Stop() { stop.Cancel(); }
    internal void Release() { refresh.Dispose(); work.Dispose(); stop.Dispose(); }

    private void OnStatus(bool active, string detail)
    {
        connected = active;
        WakeMeterWorker();
        status(active, detail);
    }

    private void WakeMeterWorker()
    {
        if (Interlocked.Exchange(ref meterWakeQueued, 1) == 0
            && !work.TryAdd(() => Interlocked.Exchange(ref meterWakeQueued, 0)))
            Interlocked.Exchange(ref meterWakeQueued, 0);
    }

    private void Dispatch(Binding action, IntegrationSettings settings)
    {
        try
        {
            switch (action.Kind)
            {
                case ActionKind.Key:
                case ActionKind.Shortcut:
                case ActionKind.Media:
                    Program.Press(Program.ShortcutCodes(action.Value));
                    break;
                case ActionKind.Page:
                case ActionKind.Profile:
                    navigate(action);
                    break;
                case ActionKind.SpotifyVolume:
                    QueueSpotify(action.Step, settings.Spotify);
                    break;
                default:
                    if (!work.TryAdd(() => ExecuteBackground(action, settings)))
                        error("操作が混み合っています。");
                    break;
            }
        }
        catch (Exception e) { error(e.Message); }
    }

    private void ProcessActions()
    {
        try
        {
            var clock = Stopwatch.StartNew();
            long nextSample = 0;
            DeckSnapshot last = null;
            while (!stop.IsCancellationRequested)
            {
                DeckSnapshot current = snapshot();
                bool sample = connected && current.NeedsStatus;
                if (sample && (last != current || clock.ElapsedMilliseconds >= nextSample))
                {
                    AudioLevel?[] levels;
                    try { levels = AudioActions.ReadMeters(current.MeterSources); }
                    catch (Exception e)
                    {
                        if (!(e is InvalidCastException || e is ExternalException || e is ArgumentException
                                                       || e is InvalidOperationException)) throw;
                        levels = new AudioLevel?[current.MeterSources.Length];
                    }
                    if (current.MeterSources.Contains(DeckSnapshot.SpotifyVolume) && current.Settings.Spotify != null)
                    {
                        AudioLevel? level = null;
                        try { level = spotify.Read(current.Settings.Spotify, stop.Token); }
                        catch (IOException) { }
                        catch (InvalidOperationException) { }
                        for (int i = 0; i < levels.Length; i++)
                            if (current.MeterSources[i] == DeckSnapshot.SpotifyVolume) levels[i] = level;
                    }
                    SetMeters(new MeterSample(current, levels,ReadStatus(current)));
                    last = current;
                    nextSample = clock.ElapsedMilliseconds + 900;
                }
                else if (!sample)
                {
                    SetMeters(null);
                    last = null;
                }
                int wait = sample ? (int)Math.Max(0, nextSample - clock.ElapsedMilliseconds) : Timeout.Infinite;
                Action action;
                if (work.TryTake(out action, wait, stop.Token))
                {
                    try { action(); }
                    catch (Exception e) { if (!stop.IsCancellationRequested) error(e.Message); }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private LiveStatus ReadStatus(DeckSnapshot current)
    {
        var state = new LiveStatus();
        if (current.NeedsMedia) state.Media = media.Read(stop.Token);
        if (current.NeedsOutput || current.NeedsWindowsLevel)
        {
            try
            {
                if (current.NeedsOutput) state.Output = AudioActions.DefaultOutput();
                if (current.NeedsWindowsLevel)
                {
                    AudioLevel? level = AudioActions.ReadSystemVolume();
                    if (level.HasValue) state.WindowsMute = level.Value.Muted;
                }
            }
            catch (ExternalException) { }
            catch (InvalidOperationException) { }
        }
        if (current.NeedsDiscord)
        {
            DiscordClient.Voice voice = discord.Read(current.Settings.Discord,stop.Token);
            if (voice != null) { state.DiscordMute = voice.Mute; state.DiscordDeafen = voice.Deaf; }
        }
        return state;
    }

    private void SetMeters(MeterSample value)
    {
        MeterSample previous = meterSample;
        if (value == previous || (value != null && value.Matches(previous))) return;
        meterSample = value;
        refresh.Set();
        metersChanged();
    }

    private void QueueSpotify(int step, SpotifyTarget target)
    {
        if (target == null) throw new InvalidOperationException("Spotifyの接続先を設定してください。");
        lock (spotifyPending)
        {
            if (pendingSpotifyTarget != target)
            {
                spotifySteps.Clear();
                pendingSpotifyTarget = target;
            }
            int count = spotifySteps.Count;
            if (count > 0 && step != 0 && Math.Sign(spotifySteps[count - 1]) == Math.Sign(step))
            {
                spotifySteps[count - 1] = Math.Max(-1000,Math.Min(1000,spotifySteps[count - 1] + step));
                return;
            }
            if (count >= 32) return;
            spotifySteps.Add(step);
            if (spotifyWorkQueued) return;
            spotifyWorkQueued = true;
            if (!work.TryAdd(() => {
                if (stop.Token.WaitHandle.WaitOne(85)) return;
                int[] batch;
                SpotifyTarget destination;
                lock (spotifyPending)
                {
                    batch = spotifySteps.ToArray();
                    spotifySteps.Clear();
                    spotifyWorkQueued = false;
                    destination = pendingSpotifyTarget;
                }
                if (batch.Length != 0) spotify.Adjust(destination,batch,stop.Token);
            }))
            {
                spotifySteps.Clear();
                spotifyWorkQueued = false;
                error("操作が混み合っています。");
            }
        }
    }

    private void ExecuteBackground(Binding action, IntegrationSettings settings)
    {
        switch (action.Kind)
        {
            case ActionKind.OpenUrl:
                using (Process.Start(new ProcessStartInfo(SiteIcons.WebAddress(action.Value).AbsoluteUri) { UseShellExecute = true })) { }
                break;
            case ActionKind.LaunchApp:
            case ActionKind.LaunchFolder:
            case ActionKind.LaunchFile:
                if ((action.Kind != ActionKind.LaunchApp || !ShellApps.IsAppLink(action.Value))
                    && !File.Exists(action.Value) && !Directory.Exists(action.Value))
                    throw new FileNotFoundException("指定されたファイルまたはフォルダーがありません。");
                using (Process.Start(new ProcessStartInfo(action.Value) { UseShellExecute = true })) { }
                break;
            case ActionKind.AudioOutput:
                AudioActions.SwitchOutput(action.Value,action.OtherValue);
                break;
            case ActionKind.DiscordRpcMic:
            case ActionKind.DiscordRpcDeafen:
                discord.Toggle(settings.Discord,action.Kind == ActionKind.DiscordRpcDeafen,stop.Token);
                break;
            case ActionKind.AppVolume:
                AudioActions.AdjustApplication(action.Value, action.Step);
                break;
            case ActionKind.SystemVolume:
                AudioActions.AdjustSystem(action.Step);
                break;
            case ActionKind.ObsReplay:
            case ActionKind.ObsScreenshot:
                ObsActions.Execute(settings, action.Kind == ActionKind.ObsScreenshot, stop.Token);
                break;
        }
    }
}
