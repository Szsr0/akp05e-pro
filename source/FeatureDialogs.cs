using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class FeatureDialogs
{
    internal static SampleIcons.Entry ChooseIcon(Form owner,bool dial,out bool remove)
    {
        SampleIcons.Entry result = null;
        bool cleared = false;
        using (var form = Dialogs.Window("サンプルアイコン",564,455))
        {
            var groups = new[] { "すべて", "フォルダー", "After Effects", "ノブ", "汎用" };
            var category = new Choice(groups) { Font = form.Font, AccessibleName = "カテゴリ" };
            BindingsWindow.Place(form,category,18,15,194,34);
            category.SelectedIndex = dial ? 3 : 0;
            var grid = new FlowLayoutPanel { AutoScroll = true, BackColor = Palette.Background,
                FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
            BindingsWindow.Place(form,grid,18,60,528,328);
            Action refresh = () => {
                grid.SuspendLayout();
                try
                {
                    while (grid.Controls.Count > 0) grid.Controls[0].Dispose();
                    foreach (var icon in SampleIcons.All)
                    {
                        if (category.SelectedIndex != 0 && icon.Group != category.Text) continue;
                        var tile = new SampleTile(icon) { Size = new Size(118,95), Margin = new Padding(2,2,4,5) };
                        tile.Click += delegate { result = icon; form.DialogResult = DialogResult.OK; };
                        grid.Controls.Add(tile);
                    }
                }
                finally { grid.ResumeLayout(); }
            };
            category.SelectedIndexChanged += delegate { refresh(); };
            refresh();
            BindingsWindow.ButtonAt(form,"画像を外す",18,403,106,34,() => { cleared = true; form.DialogResult = DialogResult.OK; });
            form.CancelButton = BindingsWindow.ButtonAt(form,"閉じる",446,403,100,34,() => form.Close());
            form.ShowDialog(owner);
        }
        remove = cleared;
        return result;
    }

    private sealed class SampleTile : Tile
    {
        private static readonly Font LabelFont = new Font("Segoe UI",8);
        private readonly SampleIcons.Entry icon;

        internal SampleTile(SampleIcons.Entry icon)
        {
            this.icon = icon;
            AccessibleName = icon.Name;
        }

        protected override void DrawLabel(Graphics g,Color ink,float scale)
        {
            float size = Math.Min(48*scale,Height*.53f);
            SampleIcons.Draw(g,icon,new RectangleF((Width-size)/2,5*scale,size,size));
            int top = (int)(size+8*scale);
            string label = icon.Name.Length >= 11 && icon.Name.StartsWith("AE ",StringComparison.Ordinal)
                ? "AE\n" + icon.Name.Substring(3) : icon.Name;
            TextRenderer.DrawText(g,label,LabelFont,new Rectangle(4,top,Width-8,Height-top-2),ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }

    internal static ShellApps.Entry ChooseApp(Form owner,bool volume = false)
    {
        using (var form = Dialogs.Window(volume ? "音量を調整するアプリ" : "起動アプリ",438,365))
        {
            TextBox search;
            BindingsWindow.LabelAt(form,"アプリ名",20,11,398,24,form.Font,Palette.Muted);
            BindingsWindow.FieldAt(form,20,39,398,37,"アプリ名",out search);
            var list = new ListBox { BackColor = Palette.Inset, ForeColor = Palette.Foreground,
                BorderStyle = BorderStyle.None, IntegralHeight = false, AccessibleName = "起動アプリ" };
            BindingsWindow.Place(form,list,20,85,398,204);
            var status = BindingsWindow.LabelAt(form,"読み込み中…",20,289,398,25,form.Font,Palette.Muted);
            List<ShellApps.Entry> entries = null;
            ShellApps.Entry result = null;
            var select = BindingsWindow.ButtonAt(form,"選択",323,315,95,33,() => {
                result = list.SelectedItem as ShellApps.Entry;
                if (result != null) form.DialogResult = DialogResult.OK;
            },true);
            select.Enabled = false;
            BindingsWindow.ButtonAt(form,"ファイルから…",20,315,130,33,() => {
                using (var picker = new OpenFileDialog {
                    Filter = "アプリ (*.exe;*.lnk)|*.exe;*.lnk", RestoreDirectory = true
                })
                    if (picker.ShowDialog(form) == DialogResult.OK)
                    {
                        string path = volume ? ShellApps.VolumeExecutable(picker.FileName) : picker.FileName;
                        if (path == null) { status.Text = "実行ファイル（.exe）を選んでください。"; return; }
                        result = new ShellApps.Entry(Path.GetFileNameWithoutExtension(picker.FileName),path);
                        form.DialogResult = DialogResult.OK;
                    }
            });
            Action filter = () => {
                if (entries == null) return;
                string term = search.Text.Trim();
                list.BeginUpdate();
                list.Items.Clear();
                list.Items.AddRange(entries.Where(app => app.Name.IndexOf(term,StringComparison.CurrentCultureIgnoreCase) >= 0
                    || (volume && app.Path.IndexOf(term,StringComparison.OrdinalIgnoreCase) >= 0)).ToArray());
                list.EndUpdate();
                if (list.Items.Count > 0) list.SelectedIndex = 0;
                status.Text = list.Items.Count == 0 ? "該当するアプリがありません" : "";
            };
            list.SelectedIndexChanged += delegate { select.Enabled = list.SelectedIndex >= 0; };
            list.DoubleClick += delegate { if (select.Enabled) select.PerformClick(); };
            search.TextChanged += delegate { filter(); };
            form.Shown += async delegate {
                try
                {
                    entries = await Task.Run(() => volume ? ShellApps.VolumeApps() : ShellApps.List()).ConfigureAwait(true);
                    if (!form.IsDisposed) filter();
                }
                catch (Exception e) { if (!form.IsDisposed) status.Text = e.Message; }
            };
            form.AcceptButton = select;
            form.ActiveControl = search;
            return form.ShowDialog(owner) == DialogResult.OK ? result : null;
        }
    }

    internal static DiscordOptions ConnectDiscord(Form owner,DiscordClient client,DiscordOptions previous)
    {
        using (var form = Dialogs.Window("Discord RPC",465,391))
        {
            var stop = new CancellationTokenSource();
            CancellationToken token = stop.Token;
            TextBox id, secret, redirect;
            BindingsWindow.LabelAt(form,"Application ID",20,12,425,24,form.Font,Palette.Muted);
            BindingsWindow.FieldAt(form,20,39,425,37,"Application ID",out id);
            BindingsWindow.LabelAt(form,"Client Secret",20,85,425,24,form.Font,Palette.Muted);
            BindingsWindow.FieldAt(form,20,111,425,37,"Client Secret",out secret);
            secret.UseSystemPasswordChar = true;
            id.Text = previous == null ? "" : previous.ClientId;
            BindingsWindow.LabelAt(form,"OAuth2 → Redirects",20,157,425,24,form.Font,Palette.Muted);
            BindingsWindow.FieldAt(form,20,184,425,37,"Redirect URI",out redirect);
            redirect.ReadOnly = true;
            redirect.Text = DiscordClient.RedirectUri;
            var status = BindingsWindow.LabelAt(form,"",20,228,425,103,form.Font,Palette.Muted);
            var cancel = BindingsWindow.ButtonAt(form,"閉じる",237,340,100,36,() => form.Close());
            Tile connect = null, desktop = null;
            DiscordOptions result = null;
            Task<DiscordOptions> attempt = null;
            var progress = new Progress<string>(message => { if (!form.IsDisposed) status.Text = message; });
            Action<bool> start = async desktopConsent => {
                string application = id.Text.Trim(), credential = secret.Text.Trim();
                id.Enabled = secret.Enabled = connect.Enabled = desktop.Enabled = false;
                status.Text = "Discordに接続しています…";
                try
                {
                    attempt = Task.Run(() => client.Authorize(application,credential,desktopConsent,token,progress),token);
                    result = await attempt;
                    if (!form.IsDisposed) form.DialogResult = DialogResult.OK;
                }
                catch (OperationCanceledException) { }
                catch (Exception e)
                {
                    if (form.IsDisposed) return;
                    var rpc = e.InnerException as DiscordClient.RpcException;
                    if (rpc != null && rpc.Transient && client.HasAuthorization(application)) secret.Clear();
                    status.Text = e.Message;
                    id.Enabled = secret.Enabled = connect.Enabled = true;
                    desktop.Enabled = !string.IsNullOrWhiteSpace(secret.Text);
                }
            };
            connect = BindingsWindow.ButtonAt(form,"接続",345,340,100,36,() => start(false),true);
            desktop = BindingsWindow.ButtonAt(form,"Discordで認可",20,340,131,36,() => start(true));
            Action showInputState = () => {
                bool saved = client.HasAuthorization(id.Text.Trim());
                desktop.Enabled = !string.IsNullOrWhiteSpace(secret.Text);
                status.Text = saved && string.IsNullOrWhiteSpace(secret.Text)
                    ? "保存済みの認可で接続できます。"
                    : "初回認証では、Developer Portal の OAuth2 → Redirects にこのURLを登録してください。";
            };
            id.TextChanged += delegate { if (id.Enabled) showInputState(); };
            secret.TextChanged += delegate { if (id.Enabled) showInputState(); };
            showInputState();
            form.FormClosed += delegate {
                stop.Cancel();
                if (attempt == null || attempt.IsCompleted) stop.Dispose();
                else attempt.ContinueWith(_ => stop.Dispose(),TaskScheduler.Default);
            };
            form.AcceptButton = connect;
            form.CancelButton = cancel;
            return form.ShowDialog(owner) == DialogResult.OK ? result : null;
        }
    }

    internal static KnobLighting Lighting(Form owner,KnobLighting previous,string profile)
    {
        using (var form = Dialogs.Window("ノブ照明 · " + profile,397,198))
        {
            var enabled = new CheckBox { Text = "照明を制御", ForeColor = Palette.Foreground,
                Checked = previous != null && previous.Enabled };
            BindingsWindow.Place(form,enabled,20,13,167,30);
            BindingsWindow.LabelAt(form,"明るさ %",208,13,91,30,form.Font,Palette.Muted);
            var brightness = new NumericUpDown { Minimum = 0, Maximum = 100, BackColor = Palette.Inset,
                ForeColor = Palette.Foreground, AccessibleName = "明るさ %",
                Value = previous == null ? 70 : Math.Max(0,Math.Min(100,previous.Brightness)) };
            BindingsWindow.Place(form,brightness,298,15,79,31);
            int[] colors = Enumerable.Range(0,4).Select(i => previous != null && previous.Colors != null
                && i < previous.Colors.Length ? previous.Colors[i] : 0xffffff).ToArray();
            for (int i=0;i<colors.Length;i++)
            {
                int index = i;
                BindingsWindow.LabelAt(form,"ノブ " + (i+1),20+i*92,57,80,23,form.Font,Palette.Muted);
                var swatch = new Button { FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
                    BackColor = Color.FromArgb(colors[i] | unchecked((int)0xff000000)), AccessibleName = "ノブ " + (i+1) };
                BindingsWindow.Place(form,swatch,20+i*92,82,80,36);
                swatch.Click += delegate {
                    using (var picker = new ColorDialog { Color = swatch.BackColor, FullOpen = true })
                        if (picker.ShowDialog(form) == DialogResult.OK)
                        {
                            swatch.BackColor = picker.Color;
                            colors[index] = picker.Color.ToArgb() & 0xffffff;
                        }
                };
            }
            form.CancelButton = BindingsWindow.ButtonAt(form,"キャンセル",162,143,107,36,() => form.Close());
            form.AcceptButton = BindingsWindow.ButtonAt(form,"保存",277,143,100,36,() => form.DialogResult = DialogResult.OK,true);
            return form.ShowDialog(owner) == DialogResult.OK
                ? new KnobLighting { Enabled = enabled.Checked, Brightness = (int)brightness.Value, Colors = colors } : null;
        }
    }
}
