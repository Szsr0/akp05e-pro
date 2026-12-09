using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

internal static class Palette
{
    internal static readonly Color Background = Color.FromArgb(17, 19, 25);
    internal static readonly Color Surface = Color.FromArgb(25, 28, 37);
    internal static readonly Color Inset = Color.FromArgb(20, 23, 31);
    internal static readonly Color Control = Color.FromArgb(33, 37, 49);
    internal static readonly Color Hover = Color.FromArgb(47, 51, 67);
    internal static readonly Color Border = Color.FromArgb(57, 62, 79);
    internal static readonly Color Foreground = Color.FromArgb(242, 241, 248);
    internal static readonly Color Muted = Color.FromArgb(168, 175, 196);
    internal static readonly Color Subtle = Color.FromArgb(115, 123, 147);
    internal static readonly Color Accent = Color.FromArgb(183, 171, 255);
    internal static readonly Color AccentHover = Color.FromArgb(204, 196, 255);
    internal static readonly Color AccentText = Color.FromArgb(33, 23, 68);
    internal static readonly Color Selected = Color.FromArgb(52, 48, 79);
    internal static readonly Color Ready = Color.FromArgb(126, 218, 179);
    internal static readonly Color Error = Color.FromArgb(255, 153, 168);

    internal static GraphicsPath Rounded(RectangleF rect, float radius)
    {
        var shape = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        if (d <= 0) return shape;
        shape.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        shape.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        shape.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        shape.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        shape.CloseFigure();
        return shape;
    }

    internal static void PaintBackground(Control control,PaintEventArgs e)
    {
        var surface = control.Parent as Surface;
        Color color = surface != null ? surface.FillColor : control.Parent == null ? Background : control.Parent.BackColor;
        using (var brush = new SolidBrush(color)) e.Graphics.FillRectangle(brush,e.ClipRectangle);
    }

    internal static void PaintRounded(Graphics g,Rectangle bounds,float radius,Color fill,Color border)
    {
        var outer = new RectangleF(bounds.X+1,bounds.Y+1,bounds.Width-2,bounds.Height-2);
        if (outer.Width <= 0 || outer.Height <= 0) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Rounded(outer,radius))
        using (var brush = new SolidBrush(border)) g.FillPath(brush,path);
        if (fill == border) return;
        float thickness = Math.Max(1,g.DpiX/96f);
        var inner = RectangleF.Inflate(outer,-thickness,-thickness);
        if (inner.Width <= 0 || inner.Height <= 0) return;
        using (var path = Rounded(inner,Math.Max(0,radius-thickness)))
        using (var brush = new SolidBrush(fill)) g.FillPath(brush,path);
    }
}

internal sealed class Surface : Panel
{
    private readonly Color fill, outline;
    private readonly int radius;
    internal Color FillColor { get { return fill; } }

    internal Surface(Color fill, Color outline, int radius)
    {
        this.fill = fill;
        this.outline = outline;
        this.radius = radius;
        BackColor = fill;
        SetStyle(ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw,true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Palette.PaintBackground(this,e);
        base.OnPaint(e);
        float scale = e.Graphics.DpiX / 96f;
        Palette.PaintRounded(e.Graphics,ClientRectangle,radius*scale,fill,outline);
    }
}

internal class Tile : Button
{
    private bool hover, down, selected, dropTarget;

    internal bool Primary { get; set; }
    internal bool Selected
    {
        get { return selected; }
        set { if (selected != value) { selected = value; Invalidate(); } }
    }
    internal bool DropTarget
    {
        get { return dropTarget; }
        set { if (dropTarget != value) { dropTarget = value; Invalidate(); } }
    }

    internal Tile()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint
                  | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw,true);
        BackColor = Palette.Background;
    }

    protected virtual float Radius { get { return 8; } }
    protected virtual Color BaseFill { get { return Palette.Control; } }

    protected override void OnPaint(PaintEventArgs e)
    {
        Palette.PaintBackground(this,e);
        Color fill = BaseFill;
        Color ink = Palette.Foreground;
        Color stroke = Palette.Border;
        if (Enabled)
        {
            if (hover || down) fill = Palette.Hover;
            if (Selected || DropTarget) { fill = Palette.Selected; stroke = Palette.Accent; }
            if (Primary)
            {
                fill = hover ? Palette.AccentHover : Palette.Accent;
                ink = Palette.AccentText;
                stroke = fill;
            }
            if (Focused && ShowFocusCues) stroke = Palette.AccentHover;
        }
        else { fill = Palette.Inset; ink = Palette.Subtle; }
        float scale = e.Graphics.DpiX / 96f;
        Palette.PaintRounded(e.Graphics,ClientRectangle,Radius*scale,fill,stroke);
        DrawLabel(e.Graphics, ink, scale);
    }

    protected virtual void DrawLabel(Graphics g, Color ink, float scale)
    {
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding
            | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
}

internal sealed class BindButton : Tile
{
    private static readonly Font IndexFont = new Font("Segoe UI", 13, FontStyle.Bold);
    private static readonly Font CaptionFont = new Font("Segoe UI", 8);
    private readonly bool dial;
    private Bitmap artwork;
    private string lastArtwork;
    private IconSpec defaultIcon;
    private bool showCaption;
    private StripCard stripCard;
    private Bitmap stripCover;
    private string meterSource;
    private AudioLevel? meterLevel;

    internal string Caption { get; set; }
    internal bool Assigned { get; set; }
    internal void SetIcon(IconSpec icon,bool caption)
    {
        if (showCaption == caption && (defaultIcon == null ? icon == null : defaultIcon.Equals(icon))) return;
        defaultIcon = icon;
        showCaption = caption;
        Invalidate();
    }
    internal void SetCard(StripCard card)
    {
        if (stripCard == null ? card == null : stripCard.Equals(card)) return;
        if ((stripCard == null ? null : stripCard.Cover) != (card == null ? null : card.Cover))
        {
            if (stripCover != null) stripCover.Dispose();
            stripCover = null;
            if (card != null && card.Cover != null)
            {
                try { stripCover = Artwork.Preview(card.Cover); }
                catch (ArgumentException) { }
                catch (FormatException) { }
            }
        }
        stripCard = card;
        AccessibleDescription = card == null ? Caption : card.Title + " " + card.Detail;
        Invalidate();
    }
    internal void SetMeter(string source, AudioLevel? level)
    {
        if (source == meterSource && Nullable.Equals(level, meterLevel)) return;
        meterSource = source;
        meterLevel = level;
        AccessibleDescription = source == null ? Caption : VolumeDisplay.Title(source) + " " + VolumeDisplay.Value(level);
        Invalidate();
    }
    internal void SetArtwork(string value)
    {
        if (value == lastArtwork) return;
        lastArtwork = value;
        if (artwork != null) artwork.Dispose();
        artwork = null;
        if (value != null)
        {
            try { artwork = Artwork.Preview(value); }
            catch (ArgumentException) { }
            catch (FormatException) { }
        }
        Invalidate();
    }

    internal BindButton(string index, bool dial)
    {
        Text = index;
        this.dial = dial;
    }

    protected override float Radius { get { return dial ? 60 : 9; } }
    protected override Color BaseFill { get { return Palette.Inset; } }

    protected override void DrawLabel(Graphics g, Color ink, float scale)
    {
        const TextFormatFlags middle = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                                     | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        if (stripCard != null)
        {
            int left = (int)(7 * scale);
            if (!stripCard.Page)
            {
                var box = new Rectangle(left,4,Height-8,Height-8);
                if (stripCover != null) g.DrawImage(stripCover,box);
                else ActionIcons.DrawIcon(g,IconSpec.For(new Binding { Kind = ActionKind.Media, Value = "PLAY_PAUSE" }),box);
                left += Height - 3;
            }
            TextRenderer.DrawText(g,stripCard.Title,CaptionFont,new Rectangle(left,1,Width-left-4,Height/2+3),ink,
                middle | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g,stripCard.Detail,CaptionFont,new Rectangle(left,Height/2-1,Width-left-4,Height/2),Palette.Muted,
                middle | TextFormatFlags.SingleLine);
            return;
        }
        if (artwork != null)
        {
            var box = Rectangle.Inflate(ClientRectangle, -(int)(5 * scale), -(int)(5 * scale));
            float fit = Math.Min((float)box.Width / artwork.Width, (float)box.Height / artwork.Height);
            int w = (int)(artwork.Width * fit), h = (int)(artwork.Height * fit);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var imageBox = new Rectangle((Width-w)/2,(Height-h)/2,w,h);
            if (dial)
            {
                using (var brush = new TextureBrush(artwork,WrapMode.Clamp))
                using (var transform = new Matrix(fit,0,0,fit,imageBox.X,imageBox.Y))
                {
                    brush.Transform = transform;
                    g.FillEllipse(brush,imageBox);
                }
            }
            else g.DrawImage(artwork,imageBox);
            if (defaultIcon != null)
            {
                float size = 17 * scale;
                ActionIcons.DrawBadge(g,defaultIcon,new RectangleF(Width-size-5*scale,
                    showCaption ? 5*scale : Height-size-5*scale,size,size));
            }
        }
        if (meterSource != null)
        {
            DrawMeter(g, scale);
            return;
        }
        if (defaultIcon != null)
        {
            if (!showCaption)
            {
                float glyph = Math.Min(Width,Height) - 8 * scale;
                if (artwork == null) ActionIcons.DrawIcon(g,defaultIcon,new RectangleF((Width-glyph)/2f,(Height-glyph)/2f,glyph,glyph));
                return;
            }
            if (artwork == null)
            {
                float glyph = Math.Min(25 * scale, Height * .48f);
                ActionIcons.DrawIcon(g,defaultIcon,new RectangleF(7 * scale,(Height-glyph)/2f,glyph,glyph));
                int left = (int)(11 * scale + glyph);
                TextRenderer.DrawText(g,defaultIcon.Caption,CaptionFont,new Rectangle(left,0,Width-left-3,Height),ink,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
            else
            {
                int band = (int)(17 * scale);
                using (var shade = new SolidBrush(Color.FromArgb(208,Palette.Inset))) g.FillRectangle(shade,4,Height-band-3,Width-8,band);
                TextRenderer.DrawText(g,defaultIcon.Caption,CaptionFont,new Rectangle(4,Height-band-3,Width-8,band),ink,middle);
            }
            return;
        }
        if (artwork != null) return;
        bool withCaption = !string.IsNullOrEmpty(Caption);
        if (withCaption)
        {
            bool tall = Height / scale >= 50;
            int titleHeight = (int)((tall ? 26 : 18) * scale);
            int top = (int)((tall ? 8 : 3) * scale);
            int padding = (int)(6 * scale);
            TextRenderer.DrawText(g, Text, tall ? IndexFont : CaptionFont,
                new Rectangle(0, top, Width, titleHeight), ink, middle);
            TextRenderer.DrawText(g, Caption, CaptionFont,
                new Rectangle(padding, top + titleHeight, Width - 2 * padding, (int)(18 * scale)), Palette.Muted, middle);
        }
        else TextRenderer.DrawText(g, Text, IndexFont, ClientRectangle, ink, middle);

        if (dial)
        {
            Color mark = Assigned || Selected ? Palette.Accent : Palette.Subtle;
            using (var pen = new Pen(mark, 2 * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(pen, Width / 2f, 9 * scale, Width / 2f, 14 * scale);
        }
    }

    private void DrawMeter(Graphics g, float scale)
    {
        int pad = (int)(8 * scale);
        int inner = Width - pad * 2;
        int y = Height - pad;
        int valueWidth = (int)(40 * scale);
        if (artwork != null)
        {
            using (var shade = new SolidBrush(Color.FromArgb(202, Palette.Inset)))
                g.FillRectangle(shade, pad - 2, pad - 1, inner + 4, Height - pad * 2 + 2);
        }
        const TextFormatFlags common = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, VolumeDisplay.Title(meterSource), CaptionFont,
            new Rectangle(pad - 2, pad, inner - valueWidth + 2, Height - pad * 2), Palette.Muted, common);
        TextRenderer.DrawText(g, VolumeDisplay.Value(meterLevel), CaptionFont,
            new Rectangle(Width - pad - valueWidth, pad, valueWidth + 2, Height - pad * 2), Palette.Foreground, common | TextFormatFlags.Right);
        using (var track = new SolidBrush(Palette.Border)) g.FillRectangle(track, pad, y, inner, 3 * scale);
        if (meterLevel.HasValue && !meterLevel.Value.Muted)
            using (var fill = new SolidBrush(Palette.Ready))
                g.FillRectangle(fill, pad, y, inner * meterLevel.Value.Percent / 100f, 3 * scale);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && stripCover != null) stripCover.Dispose();
        if (disposing && artwork != null) { artwork.Dispose(); artwork = null; }
        base.Dispose(disposing);
    }
}

internal sealed class ScopeList : ListBox
{
    internal ScopeList(string name)
    {
        AccessibleName = name;
        BackColor = Palette.Surface;
        ForeColor = Palette.Foreground;
        BorderStyle = BorderStyle.None;
        DrawMode = DrawMode.OwnerDrawFixed;
        IntegralHeight = false;
        ItemHeight = 29;
    }

    internal void SetOptions(string[] names,int selected)
    {
        if (!Items.Cast<string>().SequenceEqual(names))
        {
            BeginUpdate();
            Items.Clear();
            Items.AddRange(names);
            EndUpdate();
        }
        SelectedIndex = selected;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count) return;
        using (var brush = new SolidBrush(Palette.Surface)) e.Graphics.FillRectangle(brush,e.Bounds);
        if ((e.State & DrawItemState.Selected) != 0)
            Palette.PaintRounded(e.Graphics,e.Bounds,7,Palette.Selected,Palette.Border);
        var label = Rectangle.Inflate(e.Bounds,-9,0);
        TextRenderer.DrawText(e.Graphics,(string)Items[e.Index],Font,label,Palette.Foreground,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        e.DrawFocusRectangle();
    }
}

internal sealed class Choice : Tile
{
    private string[] labels;
    private readonly ContextMenuStrip menu;
    private int selectedIndex = -1;

    internal event EventHandler SelectedIndexChanged;

    internal int SelectedIndex
    {
        get { return selectedIndex; }
        set
        {
            if (value == selectedIndex) return;
            selectedIndex = value;
            Text = value >= 0 ? labels[value] : "";
            AccessibleDescription = Text;
            if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
        }
    }

    internal Choice(string[] labels)
    {
        AccessibleRole = AccessibleRole.DropList;
        menu = new DeckMenu();
        SetOptions(labels, -1);
    }

    internal void SetOptions(string[] options, int indexToSelect)
    {
        if (labels != null && labels.SequenceEqual(options))
        {
            SelectedIndex = indexToSelect;
            return;
        }
        labels = options;
        selectedIndex = -1;
        Text = "";
        while (menu.Items.Count != 0)
        {
            ToolStripItem item = menu.Items[0];
            menu.Items.RemoveAt(0);
            item.Dispose();
        }
        for (int index = 0; index < labels.Length; index++)
        {
            int option = index;
            var item = new ToolStripMenuItem(labels[index])
            {
                ForeColor = Palette.Foreground, AutoSize = false,
                Padding = new Padding(8, 4, 8, 4)
            };
            item.Click += delegate { SelectedIndex = option; };
            menu.Items.Add(item);
        }
        SelectedIndex = indexToSelect;
    }

    protected override Color BaseFill { get { return Palette.Inset; } }

    protected override void OnClick(EventArgs e)
    {
        float scale;
        using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
        foreach (ToolStripMenuItem item in menu.Items)
            item.Size = new Size(Width - (int)(3 * scale), (int)(31 * scale));
        menu.Show(this, 0, Height + 4);
        if (selectedIndex >= 0) menu.Items[selectedIndex].Select();
        base.OnClick(e);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (keyData == Keys.Down || keyData == Keys.F4)
        {
            OnClick(EventArgs.Empty);
            return true;
        }
        return base.ProcessCmdKey(ref message, keyData);
    }

    protected override void DrawLabel(Graphics g, Color ink, float scale)
    {
        int padding = (int)(12 * scale);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(padding, 0, Width - 4 * padding, Height), ink,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        float x = Width - 17 * scale;
        float y = Height / 2f - 1.5f * scale;
        using (var pen = new Pen(Palette.Muted, 1.6f * scale))
            g.DrawLines(pen, new[] { new PointF(x - 4 * scale, y), new PointF(x, y + 4 * scale), new PointF(x + 4 * scale, y) });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) menu.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class DeckMenu : ContextMenuStrip
{
    private static readonly Font MenuFont = new Font("Segoe UI",10);
    private static readonly ToolStripRenderer Dark = new MenuRenderer();

    internal DeckMenu()
    {
        ShowImageMargin = false;
        ShowCheckMargin = false;
        BackColor = Palette.Inset;
        ForeColor = Palette.Foreground;
        Renderer = Dark;
        Font = MenuFont;
    }

    private sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        internal MenuRenderer() : base(new ActionColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Palette.Foreground : Palette.Subtle;
            base.OnRenderItemText(e);
        }
    }

    private sealed class ActionColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Palette.Inset; } }
        public override Color MenuBorder { get { return Palette.Border; } }
        public override Color MenuItemBorder { get { return Palette.Selected; } }
        public override Color MenuItemSelected { get { return Palette.Selected; } }
        public override Color MenuItemSelectedGradientBegin { get { return Palette.Selected; } }
        public override Color MenuItemSelectedGradientEnd { get { return Palette.Selected; } }
    }
}
