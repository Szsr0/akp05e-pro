using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class UpdateDialog
{
    internal static Tuple<string,Version> Show(Form owner,string installed)
    {
        using (Form form = Dialogs.Window("更新",436,206))
        {
            var cancel = new CancellationTokenSource();
            CancellationToken stop = cancel.Token;
            string current = "現在 v" + GitHubUpdates.Current.ToString(3);
            var message = BindingsWindow.LabelAt(form,current,20,13,396,31,form.Font,Palette.Foreground);
            var status = BindingsWindow.LabelAt(form,"GitHubで更新を確認しています…",20,51,396,65,form.Font,Palette.Muted);
            GitHubUpdates.Release release = null;
            Tuple<string,Version> result = null;
            Task pending = null;
            Tile install = null;
            install = BindingsWindow.ButtonAt(form,"更新して再起動",270,147,146,36,async () => {
                install.Enabled = false;
                status.Text = "更新ファイルを取得し、検証しています…";
                try
                {
                    var download = Task.Run(() => GitHubUpdates.Stage(release,installed,stop),stop);
                    pending = download;
                    string stage = await download;
                    if (form.IsDisposed || stop.IsCancellationRequested) { GitHubUpdates.Discard(stage); return; }
                    result = Tuple.Create(stage,release.Version);
                    form.DialogResult = DialogResult.OK;
                }
                catch (OperationCanceledException) { }
                catch (Exception e)
                {
                    if (!form.IsDisposed) { status.Text = e.Message; install.Enabled = true; }
                }
            },true);
            install.Enabled = false;
            BindingsWindow.ButtonAt(form,"GitHub Releases",20,147,128,36,() => {
                try { using (Process.Start(new ProcessStartInfo(GitHubUpdates.ReleasesUrl) { UseShellExecute = true })) { } }
                catch (Exception e) { status.Text = e.Message; }
            });
            form.CancelButton = BindingsWindow.ButtonAt(form,"閉じる",176,147,86,36,() => form.Close());
            form.Shown += async delegate {
                try
                {
                    var check = Task.Run(() => GitHubUpdates.Check(stop),stop);
                    pending = check;
                    release = await check;
                    if (form.IsDisposed) return;
                    if (release == null) status.Text = "最新版です。";
                    else
                    {
                        message.Text = current + " → v" + release.Version.ToString(3);
                        status.Text = "更新するとアプリが再起動します。";
                        install.Enabled = true;
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception e) { if (!form.IsDisposed) status.Text = e.Message; }
            };
            form.FormClosed += delegate {
                cancel.Cancel();
                if (pending == null || pending.IsCompleted) cancel.Dispose();
                else pending.ContinueWith(_ => cancel.Dispose(),TaskScheduler.Default);
            };
            form.ShowDialog(owner);
            return result;
        }
    }
}
