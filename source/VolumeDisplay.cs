using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;

public enum StripMeterMode { Auto, Windows, Off, Media, Page }

internal struct AudioLevel : IEquatable<AudioLevel>
{
    internal readonly int Percent;
    internal readonly bool Muted;
    internal AudioLevel(float scalar, bool muted)
    {
        Percent = (int)Math.Round(Math.Max(0f, Math.Min(1f, scalar)) * 100f, MidpointRounding.AwayFromZero);
        Muted = muted;
    }
    public bool Equals(AudioLevel other) { return Percent == other.Percent && Muted == other.Muted; }
}

internal sealed class MeterSample
{
    private readonly DeckSnapshot snapshot;
    private readonly AudioLevel?[] levels;
    internal readonly LiveStatus Status;
    internal MeterSample(DeckSnapshot snapshot, AudioLevel?[] levels, LiveStatus status = null)
    {
        this.snapshot = snapshot;
        this.levels = levels;
        Status = status;
    }
    internal AudioLevel? At(DeckSnapshot current, int zone) { return current == snapshot ? levels[zone] : null; }
    internal bool Matches(MeterSample other)
    {
        return other != null && snapshot == other.snapshot && levels.SequenceEqual(other.levels)
            && (Status == null ? other.Status == null : Status.Equals(other.Status));
    }
}

internal sealed class DisplayState
{
    private readonly bool[] known = new bool[16];
    private readonly string[] pictures = new string[16];
    private readonly IconSpec[] icons = new IconSpec[16];
    private readonly string[] meters = new string[16];
    private readonly AudioLevel?[] levels = new AudioLevel?[16];
    private readonly StripCard[] cards = new StripCard[16];
    private readonly bool[] labels = new bool[16];

    private static string Source(DeckSnapshot page, int wire)
    {
        return DeckLayout.IsStrip(wire) ? page.MeterSources[wire - 1] : null;
    }
    private static AudioLevel? Level(DeckSnapshot page, MeterSample sample, int wire, string source)
    {
        return sample == null || source == null ? null : sample.At(page, wire - 1);
    }
    internal bool NeedsUpdate(DeckSnapshot page, MeterSample sample, int wire)
    {
        string source = Source(page, wire);
        StripCard card = StripCard.At(page,sample == null ? null : sample.Status,wire);
        if (!page.ManagedImages[wire] && source == null && card == null && !known[wire]) return false;
        return !known[wire] || pictures[wire] != page.Images[wire] || meters[wire] != source
               || (card == null ? cards[wire] != null : !card.Equals(cards[wire]))
               || (source == null && card == null && (labels[wire] != page.PictureLabels[wire]
                    || !SameIcon(icons[wire],DeckFeatures.ButtonIcon(page,sample == null ? null : sample.Status,wire))))
               || !Nullable.Equals(levels[wire], Level(page, sample, wire, source));
    }
    internal byte[] Build(DeckSnapshot page, MeterSample sample, int wire)
    {
        string source = Source(page, wire);
        LiveStatus live = sample == null ? null : sample.Status;
        StripCard card = StripCard.At(page,live,wire);
        if (card != null) return card.ToWire();
        if (source == null)
        {
            IconSpec icon = DeckFeatures.ButtonIcon(page,live,wire);
            if (icon != null && (page.Images[wire] == null || page.PictureLabels[wire] || icon.Badge != null))
                return ActionIcons.ToWire(icon,DeckLayout.IsStrip(wire),page.PictureLabels[wire],page.Images[wire]);
            return Artwork.ToWire(page.Images[wire], DeckLayout.IsStrip(wire));
        }
        return VolumeDisplay.ToWire(page.Images[wire], source, Level(page, sample, wire, source));
    }
    internal void DidUpdate(DeckSnapshot page, MeterSample sample, int wire)
    {
        known[wire] = true;
        pictures[wire] = page.Images[wire];
        LiveStatus live = sample == null ? null : sample.Status;
        icons[wire] = DeckFeatures.ButtonIcon(page,live,wire);
        cards[wire] = StripCard.At(page,live,wire);
        labels[wire] = page.PictureLabels[wire];
        string source = Source(page, wire);
        meters[wire] = source;
        levels[wire] = Level(page, sample, wire, source);
    }
    private static bool SameIcon(IconSpec a,IconSpec b) { return a == null ? b == null : a.Equals(b); }
}

internal sealed class StripCard : IEquatable<StripCard>
{
    internal readonly bool Page;
    internal readonly string Title, Detail, Cover;
    private StripCard(bool page,string title,string detail,string cover)
    { Page = page; Title = title; Detail = detail; Cover = cover; }

    internal static StripCard At(DeckSnapshot page, LiveStatus live, int wire)
    {
        if (!DeckLayout.IsStrip(wire)) return null;
        if (page.PageSections[wire-1])
            return new StripCard(true,page.PageName,page.PageNumber+" / "+page.PageCount,null);
        if (!page.MediaSections[wire-1]) return null;
        var media = live == null ? null : live.Media;
        return new StripCard(false,media == null || string.IsNullOrWhiteSpace(media.Title) ? "メディア" : media.Title,
                             media == null ? "" : media.Playing ? "再生中" : "一時停止",media == null ? null : media.Artwork);
    }

    public bool Equals(StripCard other)
    { return other != null && Page == other.Page && Title == other.Title && Detail == other.Detail && Cover == other.Cover; }

    internal byte[] ToWire()
    {
        using (var image = new Bitmap(176,112,PixelFormat.Format24bppRgb))
        {
            using (Graphics g = Graphics.FromImage(image))
            using (Bitmap cover = Artwork.Preview(Cover))
            using (var title = new Font("Segoe UI",17,FontStyle.Regular,GraphicsUnit.Pixel))
            using (var large = new Font("Segoe UI",32,FontStyle.Bold,GraphicsUnit.Pixel))
            using (var center = new StringFormat { Alignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap,
                                                  Trimming = StringTrimming.EllipsisCharacter })
            {
                g.Clear(Color.FromArgb(20,28,40));
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                if (Page)
                {
                    g.DrawString(Title,title,Brushes.White,new RectangleF(10,14,156,27),center);
                    g.DrawString(Detail,large,Brushes.White,new RectangleF(10,41,156,41),center);
                    using (var pen = new Pen(Color.FromArgb(131,189,253),2))
                    {
                        g.DrawLines(pen,new[] { new Point(34,85),new Point(26,91),new Point(34,97) });
                        g.DrawLines(pen,new[] { new Point(142,85),new Point(150,91),new Point(142,97) });
                    }
                }
                else
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    if (cover != null) g.DrawImage(cover,10,13,86,86);
                    else ActionIcons.DrawGlyph(g,ActionKind.Media,"PLAY",new RectangleF(27,30,50,50),Color.FromArgb(113,221,198));
                    using (var lines = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
                        g.DrawString(Title,title,Brushes.White,new RectangleF(103,13,67,82),lines);
                }
            }
            image.RotateFlip(RotateFlipType.Rotate180FlipNone);
            using (var bytes = new MemoryStream()) { image.Save(bytes,ImageFormat.Jpeg); return bytes.ToArray(); }
        }
    }
}

internal static class VolumeDisplay
{
    internal static string Title(string source)
    {
        return source == DeckSnapshot.SystemVolume ? "Windows" : source == DeckSnapshot.SpotifyVolume ? "Spotify" : source;
    }
    internal static string Value(AudioLevel? level)
    {
        if (!level.HasValue) return "—";
        return level.Value.Muted ? "MUTE" : level.Value.Percent.ToString(CultureInfo.InvariantCulture) + "%";
    }

    internal static byte[] ToWire(string image, string source, AudioLevel? level)
    {
        const int Width = 176;
        const int Height = 112;
        using (var bitmap = new Bitmap(Width, Height, PixelFormat.Format24bppRgb))
        {
            using (Graphics g = Graphics.FromImage(bitmap))
            using (var art = Artwork.Preview(image))
            using (var label = new Font("Segoe UI", 15, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var number = new Font("Segoe UI", 30, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var text = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.FromArgb(19, 26, 34));
                if (art != null)
                {
                    g.DrawImage(art, 0, 0, Width, Height);
                    using (var dim = new SolidBrush(Color.FromArgb(188, 14, 22, 30)))
                        g.FillRectangle(dim, 6, 7, Width - 12, Height - 14);
                }
                using (var title = new SolidBrush(Color.FromArgb(174, 199, 213)))
                    g.DrawString(Title(source), label, title, new RectangleF(16, 14, 144, 23), text);
                g.DrawString(Value(level), number, Brushes.White, new RectangleF(16, 40, 144, 42), text);
                using (var track = new SolidBrush(Color.FromArgb(69, 83, 94)))
                    g.FillRectangle(track, 16, 89, 144, 6);
                if (level.HasValue && !level.Value.Muted)
                {
                    using (var fill = new SolidBrush(Color.FromArgb(111, 219, 192)))
                        g.FillRectangle(fill, 16, 89, (int)Math.Round(144 * level.Value.Percent / 100d), 6);
                }
            }
            bitmap.RotateFlip(RotateFlipType.Rotate180FlipNone);
            using (var bytes = new MemoryStream())
            {
                bitmap.Save(bytes, ImageFormat.Jpeg);
                return bytes.ToArray();
            }
        }
    }
}
