using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

internal sealed class MediaPlayback
{
    internal sealed class State
    {
        internal readonly string Key, Title, Artwork;
        internal readonly bool Playing;
        internal State(string key, string title, string artwork, bool playing)
        { Key = key; Title = title; Artwork = artwork; Playing = playing; }
    }

    private GlobalSystemMediaTransportControlsSessionManager manager;
    private State cached;

    internal State Read(CancellationToken stop)
    {
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            limit.CancelAfter(1100);
            try
            {
                if (manager == null)
                    manager = Complete(GlobalSystemMediaTransportControlsSessionManager.RequestAsync(),limit.Token);
                var session = manager.GetCurrentSession();
                if (session == null) { cached = null; return null; }
                var playback = session.GetPlaybackInfo();
                bool playing = playback != null && playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                var media = Complete(session.TryGetMediaPropertiesAsync(),limit.Token);
                if (media == null) return null;
                string key = session.SourceAppUserModelId + "\n" + media.Title + "\n" + media.Artist + "\n" + media.AlbumTitle;
                if (cached != null && cached.Key == key)
                {
                    if (cached.Playing != playing) cached = new State(key,cached.Title,cached.Artwork,playing);
                    return cached;
                }
                string thumbnail = ReadThumbnail(media.Thumbnail,limit.Token);
                cached = new State(key,media.Title,thumbnail,playing);
                return cached;
            }
            catch (OperationCanceledException) { stop.ThrowIfCancellationRequested(); return cached; }
            catch (Exception) { manager = null; return null; }
        }
    }

    private static T Complete<T>(IAsyncOperation<T> operation,CancellationToken stop)
    {
        try
        {
            while (operation.Status == AsyncStatus.Started)
            {
                if (stop.WaitHandle.WaitOne(20))
                {
                    operation.Cancel();
                    stop.ThrowIfCancellationRequested();
                }
            }
            return operation.GetResults();
        }
        finally { operation.Close(); }
    }

    private static string ReadThumbnail(IRandomAccessStreamReference reference, CancellationToken stop)
    {
        if (reference == null) return null;
        try
        {
            using (IRandomAccessStreamWithContentType thumbnail = Complete(reference.OpenReadAsync(),stop))
            {
                if (thumbnail.Size == 0 || thumbnail.Size > 12 * 1024 * 1024) return null;
                byte[] bytes;
                using (var reader = new DataReader(thumbnail))
                {
                    bytes = new byte[Complete(reader.LoadAsync((uint)thumbnail.Size),stop)];
                    reader.ReadBytes(bytes);
                    reader.DetachStream();
                }
                using (Stream stream = new MemoryStream(bytes))
                using (var original = Image.FromStream(stream))
                using (var square = new Bitmap(112,112,PixelFormat.Format24bppRgb))
                using (var target = new MemoryStream())
                {
                    using (Graphics g = Graphics.FromImage(square))
                    {
                        g.Clear(Color.Black);
                        float scale = Math.Max(112f / original.Width,112f / original.Height);
                        int w = (int)Math.Ceiling(scale * original.Width), h = (int)Math.Ceiling(scale * original.Height);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(original,(112-w)/2,(112-h)/2,w,h);
                    }
                    square.Save(target,ImageFormat.Jpeg);
                    return Convert.ToBase64String(target.ToArray());
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
    }
}
