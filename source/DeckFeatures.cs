using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;

public sealed class KnobLighting
{
    public bool Enabled { get; set; }
    public int Brightness { get; set; }
    public int[] Colors { get; set; }
    internal static readonly KnobLighting Off = new KnobLighting();

    internal KnobLighting Copy()
    {
        return new KnobLighting { Enabled = Enabled, Brightness = Brightness, Colors = Colors == null ? null : (int[])Colors.Clone() };
    }
}

internal sealed class LiveStatus : IEquatable<LiveStatus>
{
    internal string Output;
    internal bool? WindowsMute, DiscordMute, DiscordDeafen;
    internal MediaPlayback.State Media;
    public bool Equals(LiveStatus other)
    {
        return other != null && Output == other.Output && WindowsMute == other.WindowsMute
            && DiscordMute == other.DiscordMute
            && DiscordDeafen == other.DiscordDeafen && Media == other.Media;
    }
}

internal static class DeckFeatures
{
    internal static string NextOutput(string active, string first, string second)
    {
        return !string.IsNullOrEmpty(second) && active == first ? second : first;
    }

    internal static void AssignPageKnob(Profile profile, int knob)
    {
        string group = Guid.NewGuid().ToString("N");
        string[] targets = { "@previous", "@first", "@next" };
        for (int turn = 0; turn < targets.Length; turn++)
        {
            int id = DeckLayout.Id(2,knob,turn);
            Slot existing = profile.Current.Get(id);
            profile.Current.Put(id,null,existing == null ? null : existing.Image);
            profile.Navigation.RemoveAll(slot => slot.Id == id);
            profile.Navigation.Add(new Slot { Id = id, Action = new Binding {
                Kind = ActionKind.Page, Value = targets[turn], DirectionGroup = group
            } });
        }
    }

    internal static void AssignMediaKnob(Page page,int knob)
    {
        string group = Guid.NewGuid().ToString("N");
        string[] commands = { "PREV_TRACK", "PLAY_PAUSE", "NEXT_TRACK" };
        for (int direction = 0; direction < commands.Length; direction++)
        {
            int id = DeckLayout.Id(2,knob,direction);
            Slot previous = page.Get(id);
            page.Put(id,new Binding { Kind = ActionKind.Media, Value = commands[direction], DirectionGroup = group },
                previous == null ? null : previous.Image);
        }
    }

    internal static byte[] LightingPacket(int length, KnobLighting lighting, bool colors)
    {
        var buffer = new byte[length];
        buffer[1] = 0x43; buffer[2] = 0x52; buffer[3] = 0x54;
        string operation = colors ? "SETLB" : "LBLIG";
        for (int i=0;i<operation.Length;i++) buffer[i+6] = (byte)operation[i];
        if (!colors) buffer[11] = (byte)Math.Max(0,Math.Min(100,lighting.Brightness));
        else
        {
            for (int i=0;i<4;i++)
            {
                int color = lighting.Colors != null && i < lighting.Colors.Length ? lighting.Colors[i] : 0xffffff;
                buffer[11+3*i] = (byte)((color >> 16) & 255);
                buffer[12+3*i] = (byte)((color >> 8) & 255);
                buffer[13+3*i] = (byte)(color & 255);
            }
        }
        return buffer;
    }

    internal static IconSpec ButtonIcon(DeckSnapshot page, LiveStatus live, int wire)
    {
        IconSpec icon = page.Icons[wire];
        Binding action = page.PictureActions[wire];
        if (icon == null || action == null) return icon;
        switch (action.Kind)
        {
            case ActionKind.Profile:
                return icon.With("profile-" + page.ProfileNumber,page.ProfileName,page.ProfileNumber.ToString());
            case ActionKind.Page:
                return icon.With("page-" + page.PageNumber,page.PageName,page.PageNumber.ToString());
            case ActionKind.AudioOutput:
                if (live != null && !string.IsNullOrEmpty(action.OtherValue))
                {
                    if (live.Output == action.Value)
                        return icon.With("output-a",string.IsNullOrEmpty(action.LabelA) ? "音声出力 A" : action.LabelA,"A");
                    if (live.Output == action.OtherValue)
                        return icon.With("output-b",string.IsNullOrEmpty(action.LabelB) ? "音声出力 B" : action.LabelB,"B");
                }
                break;
            case ActionKind.DiscordRpcMic:
                if (live != null && live.DiscordMute.HasValue)
                    return icon.With(live.DiscordMute.Value ? "muted" : "unmuted",live.DiscordMute.Value ? "マイク OFF" : "マイク ON",
                        live.DiscordMute.Value ? "×" : "✓");
                break;
            case ActionKind.DiscordRpcDeafen:
                bool? muted = live == null ? null : live.DiscordDeafen;
                if (muted.HasValue) return icon.With(muted.Value ? "muted" : "unmuted",muted.Value ? "音声 OFF" : "音声 ON",
                    muted.Value ? "×" : "✓");
                break;
            case ActionKind.Media:
                if (action.Value == "MUTE" && live != null && live.WindowsMute.HasValue)
                    return icon.With(live.WindowsMute.Value ? "MUTE" : "unmuted",live.WindowsMute.Value ? "ミュート中" : "音声 ON",
                        live.WindowsMute.Value ? "×" : "✓");
                if (action.Value == "PLAY_PAUSE" && live != null && live.Media != null)
                    return icon.With(live.Media.Playing ? "PAUSE" : "PLAY",live.Media.Playing ? "一時停止" : "再生",
                        live.Media.Playing ? "Ⅱ" : "▶");
                break;
        }
        return icon;
    }
}
