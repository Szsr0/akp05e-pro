using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Dialogs
{
    internal static Form Window(string title, int width, int height)
    {
        return new Form { Text = title, ClientSize = new Size(width, height), FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent,
            BackColor = Palette.Background, ForeColor = Palette.Foreground, Font = BindingsWindow.Body, AutoScaleMode = AutoScaleMode.Dpi };
    }

    internal static string Name(Form owner, string title, string existing)
    {
        using (Form dialog = Window(title, 385, 125))
        {
            TextBox name;
            BindingsWindow.FieldAt(dialog, 20, 19, 345, 39, "名前", out name);
            name.Text = existing;
            name.MaxLength = 40;
            var save = BindingsWindow.ButtonAt(dialog, "保存", 264, 73, 101, 34, () => {
                if (!string.IsNullOrWhiteSpace(name.Text)) dialog.DialogResult = DialogResult.OK;
            }, true);
            var cancel = BindingsWindow.ButtonAt(dialog, "キャンセル", 151, 73, 105, 34, () => dialog.DialogResult = DialogResult.Cancel);
            dialog.AcceptButton = save;
            dialog.CancelButton = cancel;
            dialog.Shown += delegate { name.Focus(); name.SelectAll(); };
            return dialog.ShowDialog(owner) == DialogResult.OK ? name.Text.Trim() : null;
        }
    }

    internal static IntegrationSettings Settings(Form owner, IntegrationSettings previous)
    {
        IntegrationSettings result = null;
        using (Form dialog = Window("設定", 465, 274))
        {
            Font font = BindingsWindow.Body;
            TextBox port, password, folder;
            var startup = new CheckBox {
                Text = "Windowsサインイン時に起動", Checked = previous.StartWithWindows ?? true,
                ForeColor = Palette.Foreground, FlatStyle = FlatStyle.Flat, Font = font
            };
            BindingsWindow.Place(dialog, startup, 20, 18, 425, 28);
            BindingsWindow.LabelAt(dialog, "OBS ポート", 20, 57, 111, 24, font, Palette.Muted);
            BindingsWindow.LabelAt(dialog, "OBS パスワード", 148, 57, 155, 24, font, Palette.Muted);
            BindingsWindow.FieldAt(dialog, 20, 82, 112, 39, "OBS ポート", out port);
            BindingsWindow.FieldAt(dialog, 148, 82, 297, 39, "OBS パスワード", out password);
            password.UseSystemPasswordChar = true;
            const string PasswordMarker = "••••••••";
            if (!string.IsNullOrEmpty(previous.ObsPassword)) password.Text = PasswordMarker;
            password.Enter += delegate { if (password.Text == PasswordMarker) password.SelectAll(); };
            BindingsWindow.LabelAt(dialog, "OBS スクリーンショットの保存先", 20, 130, 425, 24, font, Palette.Muted);
            BindingsWindow.FieldAt(dialog, 20, 155, 330, 39, "スクリーンショットの保存先", out folder);
            BindingsWindow.ButtonAt(dialog, "参照…", 358, 155, 87, 39, () => {
                using (var picker = new FolderBrowserDialog())
                    if (picker.ShowDialog(dialog) == DialogResult.OK) folder.Text = picker.SelectedPath;
            });
            port.Text = (previous.ObsPort == 0 ? 4455 : previous.ObsPort).ToString(CultureInfo.InvariantCulture);
            port.MaxLength = 5;
            folder.Text = previous.ScreenshotFolder ?? "";
            var save = BindingsWindow.ButtonAt(dialog, "保存", 344, 218, 101, 36, () => {
                try
                {
                    int number;
                    if (!int.TryParse(port.Text, out number) || number < 1 || number > 65535)
                        throw new FormatException("OBSポートは1〜65535で指定してください。");
                    string path = folder.Text.Trim();
                    if (!string.IsNullOrEmpty(path)) path = Path.GetFullPath(path);
                    result = new IntegrationSettings {
                        ObsPort = number, ScreenshotFolder = path,
                        ObsPassword = password.Text == PasswordMarker ? previous.ObsPassword : ObsActions.ProtectPassword(password.Text),
                        StartWithWindows = startup.Checked, Spotify = previous.Spotify,
                        Discord = previous.Discord, Lighting = previous.Lighting
                    };
                    dialog.DialogResult = DialogResult.OK;
                }
                catch (Exception e) { MessageBox.Show(dialog, e.Message, dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
            }, true);
            var cancel = BindingsWindow.ButtonAt(dialog, "キャンセル", 229, 218, 107, 36, () => dialog.DialogResult = DialogResult.Cancel);
            dialog.AcceptButton = save;
            dialog.CancelButton = cancel;
            return dialog.ShowDialog(owner) == DialogResult.OK ? result : null;
        }
    }

    internal static SpotifyTarget Spotify(Form owner, SpotifyClient client, SpotifyTarget previous)
    {
        SpotifyTarget result = null;
        using (Form dialog = Window("Spotify接続", 477, 365))
        {
            Font font = BindingsWindow.Body;
            TextBox id, redirect;
            BindingsWindow.LabelAt(dialog,"Client ID",20,14,435,24,font,Palette.Muted);
            BindingsWindow.FieldAt(dialog,20,42,436,39,"Client ID",out id);
            id.Text = previous == null ? "" : previous.ClientId;
            BindingsWindow.LabelAt(dialog,"Redirect URI",20,92,435,24,font,Palette.Muted);
            BindingsWindow.FieldAt(dialog,20,121,436,39,"Redirect URI",out redirect);
            redirect.ReadOnly = true;
            redirect.Text = SpotifyClient.RedirectUri;
            BindingsWindow.LabelAt(dialog,"操作するSpotifyデスクトップ",20,212,435,23,font,Palette.Muted);
            var devices = new Choice(new string[0]) { Font = font, AccessibleName = "Spotifyデスクトップ" };
            BindingsWindow.Place(dialog,devices,20,239,436,38);
            var status = BindingsWindow.LabelAt(dialog,"",20,281,436,32,font,Palette.Muted);
            var found = new System.Collections.Generic.List<SpotifyClient.Device>();
            if (previous != null && !string.IsNullOrEmpty(previous.DeviceId))
                found.Add(new SpotifyClient.Device { Id=previous.DeviceId, Name=previous.DeviceName });
            string loadedClient = previous == null ? null : previous.ClientId;
            if (found.Count != 0) devices.SetOptions(new[] { found[0].Name },0);
            CancellationTokenSource current = null;
            bool closing = false;
            var save = BindingsWindow.ButtonAt(dialog,"保存",358,317,98,34,() => {
                int index = devices.SelectedIndex;
                if (index < 0 || index >= found.Count || id.Text.Trim()!=loadedClient) return;
                result = new SpotifyTarget { ClientId=loadedClient, DeviceId=found[index].Id, DeviceName=found[index].Name };
                dialog.DialogResult = DialogResult.OK;
            },true);
            var cancel = BindingsWindow.ButtonAt(dialog,"キャンセル",244,317,106,34,() => dialog.DialogResult=DialogResult.Cancel);
            Tile connect = null, reload = null;
            Action update = () => {
                save.Enabled = current == null && devices.SelectedIndex >= 0 && id.Text.Trim() == loadedClient;
            };
            Func<bool,Task> load = async authorize => {
                if (current != null) return;
                string app = id.Text.Trim();
                var attempt = new CancellationTokenSource();
                current = attempt;
                id.Enabled = devices.Enabled = connect.Enabled = reload.Enabled = false;
                update();
                status.Text = authorize ? "ブラウザで認可してください。" : "接続先を取得中…";
                try
                {
                    var resultDevices = await Task.Run(() => authorize ? client.Authorize(app,attempt.Token) : client.Devices(app,attempt.Token));
                    if (closing) return;
                    found = resultDevices;
                    loadedClient = app;
                    var labels = new System.Collections.Generic.List<string>();
                    int selected = -1;
                    for (int i=0;i<found.Count;i++)
                    {
                        labels.Add(found[i].Name);
                        if (previous != null && previous.DeviceId==found[i].Id) selected = i;
                    }
                    devices.SetOptions(labels.ToArray(),selected < 0 && found.Count == 1 ? 0 : selected);
                    status.Text = found.Count == 0 ? "Spotifyデスクトップで再生してから一覧を更新してください。" : "";
                }
                catch (Exception e) { if (!closing) status.Text = e.Message; }
                finally
                {
                    current = null;
                    attempt.Dispose();
                    if (!closing) { id.Enabled = devices.Enabled = connect.Enabled = reload.Enabled = true; update(); }
                }
            };
            connect = BindingsWindow.ButtonAt(dialog,"接続…",20,172,112,34,async () => await load(true));
            reload = BindingsWindow.ButtonAt(dialog,"一覧を更新",140,172,118,34,async () => await load(false));
            id.TextChanged += delegate { update(); };
            devices.SelectedIndexChanged += delegate { update(); };
            dialog.AcceptButton = save;
            dialog.CancelButton = cancel;
            dialog.FormClosing += delegate { closing = true; if (current != null) current.Cancel(); };
            update();
            return dialog.ShowDialog(owner) == DialogResult.OK ? result : null;
        }
    }
}
