using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

internal sealed class IconSpec : IEquatable<IconSpec>
{
    internal readonly ActionKind Kind;
    internal readonly string Variant;
    internal readonly string Caption;
    internal readonly string Badge, ShellPath, SiteIcon;
    private IconSpec(ActionKind kind, string variant, string caption, string badge = null, string shellPath = null,string siteIcon = null)
    { Kind=kind; Variant=variant; Caption=caption; Badge=badge; ShellPath=shellPath; SiteIcon=siteIcon; }
    internal IconSpec With(string variant,string caption,string badge = null)
    { return new IconSpec(Kind,variant,caption,badge,ShellPath,SiteIcon); }

    internal static IconSpec For(Binding binding)
    {
        if (binding == null || binding.Kind == ActionKind.None) return null;
        string caption, variant = "", shell = null;
        switch (binding.Kind)
        {
            case ActionKind.Key: case ActionKind.Shortcut: caption = (binding.Value ?? "").Replace(" ",""); break;
            case ActionKind.Media:
                variant = binding.Value;
                switch (variant)
                {
                    case "VOLUME_UP": caption = "音量 ＋"; break;
                    case "VOLUME_DOWN": caption = "音量 −"; break;
                    case "MUTE": caption = "ミュート"; break;
                    case "NEXT_TRACK": caption = "次の曲"; break;
                    case "PREV_TRACK": caption = "前の曲"; break;
                    default: caption = "再生 / 停止"; break;
                }
                break;
            case ActionKind.LaunchApp: case ActionKind.LaunchFolder: case ActionKind.LaunchFile:
                shell = binding.Value;
                caption = binding.LabelA ?? (string.IsNullOrWhiteSpace(shell) || ShellApps.IsAppLink(shell)
                    ? "開く" : Path.GetFileName(shell.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)));
                break;
            case ActionKind.Profile: caption = "プロファイル"; break;
            case ActionKind.Page:
                variant = binding.Value == "@previous" ? "previous" : binding.Value == "@next" ? "next" : "";
                caption = variant == "previous" ? "前のページ" : variant == "next" ? "次のページ" : "ページ";
                break;
            case ActionKind.AudioOutput: caption = "出力切替"; break;
            case ActionKind.DiscordRpcMic: caption = "マイク"; break;
            case ActionKind.DiscordRpcDeafen: caption = "Discord 音声"; break;
            case ActionKind.ObsReplay: caption = "リプレイ"; break;
            case ActionKind.ObsScreenshot: caption = "スクリーンショット"; break;
            case ActionKind.AppVolume: caption = "アプリ音量"; break;
            case ActionKind.OpenUrl:
                Uri url;
                caption = Uri.TryCreate(binding.Value,UriKind.Absolute,out url) ? url.Host : "URLを開く";
                break;
            case ActionKind.SystemVolume: caption = "Windows 音量"; break;
            case ActionKind.SpotifyVolume: caption = "Spotify 音量"; break;
            default: caption = ""; break;
        }
        return new IconSpec(binding.Kind,variant,caption,null,shell,binding.Kind == ActionKind.OpenUrl ? binding.SiteIcon : null);
    }

    public bool Equals(IconSpec other)
    {
        return other != null && Kind == other.Kind && Variant == other.Variant && Caption == other.Caption
            && Badge == other.Badge && ShellPath == other.ShellPath && SiteIcon == other.SiteIcon;
    }
}

internal static class ActionIcons
{
    internal static Color Accent(ActionKind kind)
    {
        if (kind == ActionKind.SpotifyVolume) return Color.FromArgb(92,229,147);
        if (kind == ActionKind.Media || kind == ActionKind.AudioOutput || KnobVolume.IsKind(kind))
            return Color.FromArgb(113,221,198);
        if (kind == ActionKind.DiscordRpcMic || kind == ActionKind.DiscordRpcDeafen)
            return Color.FromArgb(178,172,255);
        if (kind == ActionKind.ObsReplay || kind == ActionKind.ObsScreenshot)
            return Color.FromArgb(255,188,151);
        if (kind == ActionKind.Profile || kind == ActionKind.Page)
            return Color.FromArgb(135,189,255);
        return Color.FromArgb(209,200,245);
    }

    internal static Color Accent(IconSpec icon)
    {
        if (icon.Variant == "muted" || icon.Variant == "MUTE") return Color.FromArgb(255,141,157);
        if (icon.Variant == "output-b") return Color.FromArgb(199,174,255);
        int number;
        if (icon.Kind == ActionKind.Profile && int.TryParse(icon.Badge,out number))
        {
            var accents = new[] { Color.FromArgb(135,189,255),Color.FromArgb(197,172,255),Color.FromArgb(113,221,198),Color.FromArgb(255,188,151) };
            return accents[(number - 1) % accents.Length];
        }
        return Accent(icon.Kind);
    }

    internal static byte[] ToWire(IconSpec icon, bool strip, bool label = false, string custom = null)
    {
        int width = strip ? 176 : 112;
        using (var bitmap = new Bitmap(width,112,PixelFormat.Format24bppRgb))
        {
            using (Graphics g = Graphics.FromImage(bitmap))
            using (var font = new Font("Segoe UI", 14, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var text = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter,
                                                  FormatFlags = StringFormatFlags.NoWrap })
            {
                g.Clear(Color.FromArgb(23,27,38));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (var artwork = Artwork.Preview(custom))
                {
                    if (artwork != null)
                    {
                        float scale = Math.Min(width/(float)artwork.Width,112f/artwork.Height);
                        float w = artwork.Width*scale, h = artwork.Height*scale;
                        g.DrawImage(artwork,(width-w)/2,(112-h)/2,w,h);
                        DrawBadge(g,icon,new RectangleF(width-36,label ? 49 : 75,28,28));
                    }
                    else
                    {
                        float size = label ? 60 : 91;
                        DrawIcon(g,icon,new RectangleF((width-size)/2f,label ? 12 : (112-size)/2f,size,size));
                    }
                }
                if (label)
                {
                    if (custom != null)
                        using (var shade = new SolidBrush(Color.FromArgb(200,18,22,31))) g.FillRectangle(shade,0,82,width,30);
                    g.DrawString(icon.Caption,font,Brushes.White,new RectangleF(5,86,width-10,22),text);
                }
            }
            bitmap.RotateFlip(RotateFlipType.Rotate180FlipNone);
            using (var bytes = new MemoryStream()) { bitmap.Save(bytes,ImageFormat.Jpeg); return bytes.ToArray(); }
        }
    }

    internal static void DrawIcon(Graphics g,IconSpec icon,RectangleF box)
    {
        string shell = icon.SiteIcon ?? (icon.ShellPath == null ? null : ShellApps.Icon(icon.ShellPath));
        using (var art = Artwork.Preview(shell))
        {
            if (art != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(art,box);
            }
            else DrawGlyph(g,icon.Kind,icon.Variant,box,Accent(icon));
        }
        if (icon.Kind == ActionKind.Media || icon.Kind == ActionKind.DiscordRpcMic ||
            icon.Kind == ActionKind.DiscordRpcDeafen) return;
        float size = box.Width * .31f;
        DrawBadge(g,icon,new RectangleF(box.Right-size,box.Bottom-size,size,size));
    }

    internal static void DrawBadge(Graphics g,IconSpec icon,RectangleF chip)
    {
        if (string.IsNullOrEmpty(icon.Badge)) return;
        using (var shade = new SolidBrush(Color.FromArgb(237,21,27,38))) g.FillEllipse(shade,chip);
        using (var font = new Font("Segoe UI",Math.Max(7,chip.Width*.72f),FontStyle.Bold,GraphicsUnit.Pixel))
        using (var ink = new SolidBrush(Accent(icon)))
        using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString(icon.Badge,font,ink,chip,fmt);
    }

    internal static void DrawGlyph(Graphics g, ActionKind kind, string variant, RectangleF box, Color color)
    {
        GraphicsState state = g.Save();
        try
        {
            g.TranslateTransform(box.Left,box.Top);
            g.ScaleTransform(box.Width/32f,box.Height/32f);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = new Pen(color,2.1f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (kind)
                {
                    case ActionKind.Key:
                    case ActionKind.Shortcut:
                        Shape(g,p,5,8,22,16,3);
                        for (int i=0;i<4;i++) Path(g,p,9+i*4.5f,13,10+i*4.5f,13);
                        Path(g,p,9,18,12,18); Path(g,p,15,18,23,18);
                        if (kind == ActionKind.Shortcut) Path(g,p,24,5,30,5,27,5,27,2,27,8);
                        break;
                    case ActionKind.LaunchApp:
                        Shape(g,p,5,6,22,20,3); Path(g,p,5,12,27,12);
                        Path(g,p,10,20,19,15,19,21); Path(g,p,19,15,13,15); break;
                    case ActionKind.LaunchFolder:
                        Path(g,p,4,24,4,9,13,9,16,12,27,12,27,24,4,24); break;
                    case ActionKind.OpenUrl:
                        g.DrawEllipse(p,4,4,24,24); g.DrawEllipse(p,11,4,10,24);
                        g.DrawLine(p,5,16,27,16); break;
                    case ActionKind.LaunchFile:
                        Path(g,p,8,4,19,4,25,10,25,28,8,28,8,4); Path(g,p,19,4,19,10,25,10);
                        Path(g,p,12,16,20,16); Path(g,p,12,21,20,21); break;
                    case ActionKind.Profile:
                        Shape(g,p,4,5,24,22,3); g.DrawEllipse(p,10,10,6,6);
                        g.DrawArc(p,8,17,10,7,190,160); Path(g,p,21,12,24,12); Path(g,p,21,17,24,17); break;
                    case ActionKind.Page:
                        Shape(g,p,8,6,15,20,2);
                        if (variant == "previous") Path(g,p,7,12,2,16,7,20);
                        else Path(g,p,25,12,30,16,25,20);
                        Path(g,p,12,12,19,12); Path(g,p,12,17,18,17); break;
                    case ActionKind.DiscordRpcMic:
                        Shape(g,p,12,4,8,14,4); g.DrawArc(p,8,8,16,14,0,180);
                        Path(g,p,16,22,16,28); Path(g,p,11,28,21,28);
                        if (variant == "muted") Path(g,p,5,6,27,27);
                        break;
                    case ActionKind.DiscordRpcDeafen:
                        Headphones(g,p);
                        if (variant == "muted") Path(g,p,5,6,27,27);
                        break;
                    case ActionKind.ObsReplay:
                        g.DrawArc(p,6,6,21,21,-120,308); Path(g,p,6,6,6,13,13,13);
                        Path(g,p,15,12,21,16,15,20,15,12); break;
                    case ActionKind.ObsScreenshot:
                        Shape(g,p,4,9,24,17,3); Path(g,p,10,9,13,5,19,5,22,9);
                        g.DrawEllipse(p,12,13,8,8); break;
                    case ActionKind.Media:
                        if (variant == "PAUSE") { Path(g,p,11,8,11,24); Path(g,p,21,8,21,24); break; }
                        if (variant == "PLAY_PAUSE" || variant == "PLAY" || variant == "NEXT_TRACK" || variant == "PREV_TRACK")
                        {
                            if (variant == "PREV_TRACK") { Path(g,p,23,8,11,16,23,24,23,8); Path(g,p,7,8,7,24); }
                            else { Path(g,p,8,8,22,16,8,24,8,8); if (variant != "PLAY") Path(g,p,25,9,25,23); }
                            break;
                        }
                        Speaker(g,p);
                        if (variant == "VOLUME_UP") { Path(g,p,21,15,29,15); Path(g,p,25,11,25,19); }
                        else if (variant == "VOLUME_DOWN") Path(g,p,21,15,29,15);
                        else if (variant == "MUTE") { Path(g,p,21,12,28,19); Path(g,p,28,12,21,19); }
                        break;
                    case ActionKind.AudioOutput:
                        if (variant == "output-b") { Headphones(g,p); break; }
                        if (variant == "output-a") { Speaker(g,p); g.DrawArc(p,12,9,15,14,-60,120); break; }
                        Speaker(g,p); Path(g,p,20,12,29,12,26,9); Path(g,p,28,21,20,21,23,24); break;
                    case ActionKind.AppVolume:
                    case ActionKind.SystemVolume:
                    case ActionKind.SpotifyVolume:
                        Speaker(g,p); g.DrawArc(p,12,9,15,14,-60,120); g.DrawArc(p,10,5,21,22,-60,120); break;
                }
            }
        }
        finally { g.Restore(state); }
    }

    private static void Speaker(Graphics g,Pen p) { Path(g,p,4,13,9,13,15,8,15,24,9,19,4,19,4,13); }
    private static void Headphones(Graphics g,Pen p) { g.DrawArc(p,5,5,22,23,180,180); Shape(g,p,5,15,6,10,2); Shape(g,p,21,15,6,10,2); }
    internal static void Shape(Graphics g, Pen p, float x, float y, float w, float h, float radius)
    {
        using (var shape = Palette.Rounded(new RectangleF(x,y,w,h),radius)) g.DrawPath(p,shape);
    }
    internal static void Path(Graphics g, Pen p, params float[] xy)
    {
        var points = new PointF[xy.Length/2];
        for (int i=0;i<points.Length;i++) points[i] = new PointF(xy[i*2],xy[i*2+1]);
        g.DrawLines(p,points);
    }
}
