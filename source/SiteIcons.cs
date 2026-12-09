using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

internal static class SiteIcons
{
    internal static Uri WebAddress(string value)
    {
        Uri url;
        if (!Uri.TryCreate((value ?? "").Trim(),UriKind.Absolute,out url) || !IsWeb(url))
            throw new FormatException("http:// または https:// で始まるURLを入力してください。");
        return url;
    }

    private static bool IsWeb(Uri url)
    {
        return (url.Scheme == "https" || url.Scheme == "http") &&
            !string.IsNullOrEmpty(url.Host) && string.IsNullOrEmpty(url.UserInfo);
    }

    internal static string Download(Uri address)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        using (var timeout = new CancellationTokenSource(9000))
        {
            var page = new Uri(address.GetLeftPart(UriPartial.Path));
            Uri actual;
            byte[] html = Fetch(page,196608,false,timeout.Token,out actual);
            var candidates = html == null ? Enumerable.Empty<Uri>() : Links(actual,Encoding.UTF8.GetString(html));
            foreach (Uri icon in candidates.Take(3).Concat(new[] { new Uri(actual,"/favicon.ico") }).Distinct())
            {
                if (timeout.IsCancellationRequested) break;
                Uri ignored;
                byte[] bytes = Fetch(icon,262144,true,timeout.Token,out ignored);
                string data = Normalize(bytes);
                if (data != null) return data;
            }
        }
        return null;
    }

    internal static IEnumerable<Uri> Links(Uri page,string html)
    {
        var links = new List<Uri>();
        foreach (Match link in Regex.Matches(html,@"<link\b(?:[^""'>]|""[^""]*""|'[^']*')*>",RegexOptions.IgnoreCase))
        {
            var fields = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match field in Regex.Matches(link.Value,@"\s([\w:-]+)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))"))
                fields[field.Groups[1].Value] = WebUtility.HtmlDecode(field.Groups.Cast<Group>().Skip(2).First(group => group.Success).Value);
            string rel, href;
            Uri uri;
            if (fields.TryGetValue("rel",out rel) && fields.TryGetValue("href",out href) &&
                rel.Split((char[])null,StringSplitOptions.RemoveEmptyEntries).Any(word => word.Equals("icon",StringComparison.OrdinalIgnoreCase)
                    || word.Equals("apple-touch-icon",StringComparison.OrdinalIgnoreCase)) && Uri.TryCreate(page,href,out uri) && IsWeb(uri))
                links.Add(uri);
        }
        return links;
    }

    private static byte[] Fetch(Uri url,int maximum,bool icon,CancellationToken stop,out Uri actual)
    {
        actual = url;
        try
        {
            if (stop.IsCancellationRequested) return null;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "AKP05E-Pro/11";
            request.Accept = icon ? "image/*,*/*;q=0.5" : "text/html";
            request.Timeout = request.ReadWriteTimeout = 2400;
            request.MaximumAutomaticRedirections = 4;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (stop.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var input = response.GetResponseStream())
            using (var bytes = new MemoryStream())
            {
                if (!IsWeb(response.ResponseUri)) return null;
                actual = response.ResponseUri;
                if (input == null || (!icon && response.ContentType.IndexOf("html",StringComparison.OrdinalIgnoreCase) < 0))
                    return null;
                byte[] buffer = new byte[4096];
                while (bytes.Length < maximum)
                {
                    int count = input.Read(buffer,0,(int)Math.Min(maximum-bytes.Length,buffer.Length));
                    if (count == 0) break;
                    bytes.Write(buffer,0,count);
                }
                return bytes.ToArray();
            }
        }
        catch (WebException) { return null; }
        catch (IOException) { return null; }
    }

    private static string Normalize(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0) return null;
        using (var input = new MemoryStream(bytes))
        {
            try { using (var image = Image.FromStream(input,false,true)) return Encode(image); }
            catch (ArgumentException) { }
            catch (OutOfMemoryException) { }
            try
            {
                input.Position = 0;
                using (var ico = new Icon(input,64,64))
                using (var image = ico.ToBitmap()) return Encode(image);
            }
            catch (ArgumentException) { return null; }
            catch (System.Runtime.InteropServices.ExternalException) { return null; }
        }
    }

    private static string Encode(Image image)
    {
        if (image.Width > 2048 || image.Height > 2048) return null;
        using (var canvas = new Bitmap(64,64,PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(canvas))
        using (var bytes = new MemoryStream())
        {
            float scale = Math.Min(64f/image.Width,64f/image.Height);
            float w=image.Width*scale,h=image.Height*scale;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(image,(64-w)/2,(64-h)/2,w,h);
            canvas.Save(bytes,ImageFormat.Png);
            return Convert.ToBase64String(bytes.ToArray());
        }
    }
}
