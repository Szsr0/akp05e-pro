using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

internal sealed class ActionLibrary : ListBox
{
    private sealed class Row
    {
        internal readonly string Text;
        internal readonly ActionKind? Kind;
        internal Row(string text, ActionKind? kind = null) { Text = text; Kind = kind; }
        public override string ToString() { return Text; }
    }

    private static readonly ActionKind[][] Groups = {
        new[] { ActionKind.Key, ActionKind.Shortcut, ActionKind.LaunchApp, ActionKind.LaunchFolder, ActionKind.LaunchFile, ActionKind.OpenUrl },
        new[] { ActionKind.Profile, ActionKind.Page },
        new[] { ActionKind.Media, ActionKind.SystemVolume, ActionKind.AppVolume, ActionKind.SpotifyVolume, ActionKind.AudioOutput },
        new[] { ActionKind.DiscordRpcMic, ActionKind.DiscordRpcDeafen, ActionKind.ObsReplay, ActionKind.ObsScreenshot }
    };
    private static readonly string[] GroupLabels = { "基本操作", "切替", "音声", "Discord・OBS" };
    private HashSet<ActionKind> available = new HashSet<ActionKind>();
    private string[] titles;
    private string search = "";
    private bool rebuilding;

    internal ActionKind Current { get; private set; }
    internal event EventHandler ActionSelected;

    internal ActionLibrary()
    {
        AccessibleName = "割り当てる機能";
        BackColor = Palette.Surface;
        ForeColor = Palette.Foreground;
        BorderStyle = BorderStyle.None;
        DrawMode = DrawMode.OwnerDrawFixed;
        IntegralHeight = false;
        ItemHeight = 19;
    }

    internal void SetActions(IEnumerable<ActionKind> options, string[] names, ActionKind active)
    {
        available = new HashSet<ActionKind>(options);
        titles = names;
        Current = active;
        Rebuild();
    }

    internal void Filter(string value)
    {
        search = value.Trim();
        Rebuild();
    }

    private void Rebuild()
    {
        if (titles == null) return;
        rebuilding = true;
        BeginUpdate();
        try
        {
            int first = TopIndex;
            Items.Clear();
            int active = -1;
            for (int group = 0; group < Groups.Length; group++)
            {
                bool header = false;
                foreach (ActionKind kind in Groups[group])
                {
                    string name = titles[(int)kind];
                    if (!available.Contains(kind) || (search.Length != 0
                        && name.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) < 0
                        && !string.Equals(GroupLabels[group], search, StringComparison.CurrentCultureIgnoreCase))) continue;
                    if (!header) { Items.Add(new Row(GroupLabels[group])); header = true; }
                    int index = Items.Add(new Row(name, kind));
                    if (kind == Current) active = index;
                }
            }
            if (Items.Count == 0) Items.Add(new Row("該当する機能がありません"));
            SelectedIndex = active;
            if (search.Length != 0 || active < 0) TopIndex = search.Length == 0 ? Math.Min(first, Items.Count - 1) : 0;
        }
        finally { EndUpdate(); rebuilding = false; }
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        var row = SelectedItem as Row;
        if (rebuilding || row == null || !row.Kind.HasValue || Current == row.Kind.Value) return;
        Current = row.Kind.Value;
        if (ActionSelected != null) ActionSelected(this, EventArgs.Empty);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var row = (Row)Items[e.Index];
        bool active = row.Kind.HasValue && row.Kind == Current;
        using (var background = new SolidBrush(Palette.Surface)) e.Graphics.FillRectangle(background, e.Bounds);
        if (active) Palette.PaintRounded(e.Graphics,Rectangle.Inflate(e.Bounds,-1,0),7,Palette.Selected,Palette.Border);
        Rectangle text = e.Bounds;
        int pad = row.Kind.HasValue ? 30 : 8;
        text.X += pad;
        text.Width = Math.Max(1, text.Width - pad - 6);
        if (row.Kind.HasValue)
        {
            var size = Math.Min(15,e.Bounds.Height-4);
            ActionIcons.DrawGlyph(e.Graphics,row.Kind.Value,null,
                new RectangleF(e.Bounds.Left+8,e.Bounds.Top+(e.Bounds.Height-size)/2f,size,size),ActionIcons.Accent(row.Kind.Value));
        }
        TextRenderer.DrawText(e.Graphics, row.Text, Font, text, row.Kind.HasValue ? Palette.Foreground : Palette.Muted,
                              TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}
