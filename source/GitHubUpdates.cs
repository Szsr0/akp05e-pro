using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class GitHubUpdates
{
    internal const string Repository = "Szsr0/akp05e-pro";
    internal const string ReleasesUrl = "https://github.com/" + Repository + "/releases";
    private const string AssetName = "akp05e-pro-windows-x64.zip";
    private const string AppName = "AKP05E-Pro.exe";
    private const string InstallArgument = "--install-update";
    private const long MaxArchive = 16 * 1024 * 1024, MaxExecutable = 8 * 1024 * 1024;
    internal static readonly Version Current = typeof(GitHubUpdates).Assembly.GetName().Version;

    internal sealed class Release
    {
        internal readonly Version Version;
        internal readonly Uri Asset;
        internal readonly string Hash;
        internal readonly long Length;
        internal Release(Version version, Uri asset, string hash, long length)
        { Version = version; Asset = asset; Hash = hash; Length = length; }
    }

    internal static Release Check(CancellationToken stop)
    {
        using (var bytes = new MemoryStream())
        {
            var url = new Uri("https://api.github.com/repos/" + Repository + "/releases/latest");
            Fetch(url,"application/vnd.github+json",bytes,1024*1024,false,stop);
            return ParseRelease(Encoding.UTF8.GetString(bytes.ToArray()),Current);
        }
    }

    internal static Release ParseRelease(string json,Version current)
    {
        var metadata = new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);
        string tag = Text(metadata,"tag_name");
        Version version;
        if (tag == null || !Regex.IsMatch(tag,@"\Av(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\z") ||
            !Version.TryParse(tag.Substring(1)+".0",out version) || Flag(metadata,"draft") || Flag(metadata,"prerelease"))
            throw new InvalidDataException("GitHub Releasesから正式版を確認できません。");
        if (version <= current) return null;
        object assets;
        if (metadata.TryGetValue("assets",out assets) && assets is System.Collections.IEnumerable)
            foreach (object item in (System.Collections.IEnumerable)assets)
            {
                var asset = item as Dictionary<string,object>;
                if (Text(asset,"name") != AssetName) continue;
                var url = new Uri(ReleasesUrl + "/download/" + tag + "/" + AssetName);
                string hash = Text(asset,"digest");
                object raw;
                long length;
                if (Text(asset,"browser_download_url") == url.AbsoluteUri && hash != null &&
                    Regex.IsMatch(hash,@"\Asha256:[a-fA-F0-9]{64}\z") && asset.TryGetValue("size",out raw) &&
                    long.TryParse(Convert.ToString(raw,CultureInfo.InvariantCulture),out length) && length > 0 && length <= MaxArchive)
                    return new Release(version,url,hash.Substring(7),length);
            }
        throw new InvalidDataException("検証できるWindows用の配布ファイルが見つかりません。");
    }

    private static string Text(Dictionary<string,object> data,string key)
    {
        object value;
        return data != null && data.TryGetValue(key,out value) ? value as string : null;
    }

    private static bool Flag(Dictionary<string,object> data,string key)
    {
        object value;
        return data.TryGetValue(key,out value) && value is bool && (bool)value;
    }

    private static void Fetch(Uri url,string accept,Stream output,long maximum,bool asset,CancellationToken stop)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        for (int hops=0;hops<5;hops++)
        {
            stop.ThrowIfCancellationRequested();
            if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || !string.IsNullOrEmpty(url.UserInfo)
                || (!asset ? url.Host != "api.github.com" : !IsAssetHost(url.Host)))
                throw new IOException("GitHubのダウンロード先を確認できません。");
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "AKP05E-Pro-Windows/" + Current.ToString(3);
            request.Accept = accept;
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 12000;
            using (stop.Register(request.Abort))
            {
                try
                {
                    using (var reply = (HttpWebResponse)request.GetResponse())
                    {
                        int status = (int)reply.StatusCode;
                        if (asset && status >= 300 && status < 400 && reply.Headers["Location"] != null)
                        { url = new Uri(url,reply.Headers["Location"]); continue; }
                        if (status != 200) throw new IOException("GitHubの応答を確認できません。");
                        using (var body = reply.GetResponseStream()) Copy(body,output,maximum,stop);
                        return;
                    }
                }
                catch (WebException e)
                {
                    stop.ThrowIfCancellationRequested();
                    using (var failure = e.Response as HttpWebResponse)
                    {
                        string code = failure == null ? "" : " (HTTP " + (int)failure.StatusCode + ")";
                        throw new IOException("GitHubから更新情報を取得できませんでした。" + code,e);
                    }
                }
            }
        }
        throw new IOException("GitHubの転送先を確認できません。");
    }

    private static bool IsAssetHost(string host)
    {
        return host == "github.com" || host == "release-assets.githubusercontent.com" || host == "objects.githubusercontent.com";
    }

    private static void Copy(Stream source,Stream target,long maximum,CancellationToken stop)
    {
        byte[] buffer = new byte[32768];
        long total = 0;
        int count;
        while ((count = source.Read(buffer,0,buffer.Length)) != 0)
        {
            stop.ThrowIfCancellationRequested();
            total += count;
            if (total > maximum) throw new InvalidDataException("更新ファイルのサイズが範囲外です。");
            target.Write(buffer,0,count);
        }
    }

    internal static string Stage(Release release,string installedExe,CancellationToken stop)
    {
        string folder = Path.Combine(Path.GetDirectoryName(installedExe),".update-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            using (var archive = new MemoryStream())
            {
                Fetch(release.Asset,"application/octet-stream",archive,release.Length,true,stop);
                StageArchive(archive,release,Path.Combine(folder,AppName),stop);
            }
            File.Copy(installedExe,Path.Combine(folder,"UpdateWorker.exe"));
            return folder;
        }
        catch { Discard(folder); throw; }
    }

    internal static void StageArchive(Stream archive,Release release,string output,CancellationToken stop)
    {
        if (archive.Length != release.Length) throw new InvalidDataException("更新ファイルのサイズが一致しません。");
        archive.Position = 0;
        string hash;
        using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(archive)).Replace("-","");
        if (!string.Equals(hash,release.Hash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新ファイルのSHA-256が一致しません。");
        archive.Position = 0;
        using (var zip = new ZipArchive(archive,ZipArchiveMode.Read,true))
        {
            var entries = zip.Entries.Where(entry=>entry.FullName == AppName).ToArray();
            if (entries.Length != 1 || entries[0].Length <= 0 || entries[0].Length > MaxExecutable)
                throw new InvalidDataException("更新に必要なWindows用EXEを確認できません。");
            bool created = false;
            try
            {
                using (var source = entries[0].Open())
                using (var target = new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created = true;
                    Copy(source,target,MaxExecutable,stop);
                }
                VerifyExecutable(output,release.Version);
            }
            catch { if (created) Delete(output); throw; }
        }
    }

    private static void VerifyExecutable(string file,Version expected)
    {
        var assembly = AssemblyName.GetAssemblyName(file);
        if (assembly.Name != "AKP05E-Pro" || assembly.Version != expected || assembly.ProcessorArchitecture != ProcessorArchitecture.Amd64)
            throw new InvalidDataException("更新先のEXEの種類またはバージョンが一致しません。");
    }

    internal static void StartWorker(string stage,string installedExe,Version version)
    {
        using (Process parent = Process.GetCurrentProcess())
        {
            var worker = new ProcessStartInfo(Path.Combine(stage,"UpdateWorker.exe")) {
                UseShellExecute = false, CreateNoWindow = true,
                Arguments = InstallArgument+" "+parent.Id+" "+parent.StartTime.ToUniversalTime().Ticks+
                            " "+version+" \""+Path.GetFileName(installedExe)+"\""
            };
            using (var started = Process.Start(worker))
                if (started == null) throw new IOException("更新処理を開始できませんでした。");
        }
    }

    internal static bool TryInstall(string[] args)
    {
        if (args.Length == 0 || args[0] != InstallArgument) return false;
        try
        {
            int pid;
            long started;
            Version version;
            string worker = typeof(GitHubUpdates).Assembly.Location;
            string folder = Path.GetDirectoryName(worker);
            if (args.Length != 5 || !int.TryParse(args[1],out pid) || !long.TryParse(args[2],out started)
                || !Version.TryParse(args[3],out version) || version <= Current || Path.GetFileName(args[4]) != args[4]
                || !Path.GetExtension(args[4]).Equals(".exe",StringComparison.OrdinalIgnoreCase)
                || !Regex.IsMatch(Path.GetFileName(folder),@"\A\.update-[a-f0-9]{32}\z") || Path.GetFileName(worker) != "UpdateWorker.exe")
                throw new IOException("更新処理の引き継ぎ情報を確認できません。");
            string installed = Path.Combine(Path.GetDirectoryName(folder),args[4]);
            string payload = Path.Combine(folder,AppName);
            string backup = Path.Combine(folder,"previous.exe");
            VerifyExecutable(payload,version);
            try
            {
                using (var parent = Process.GetProcessById(pid))
                    if (parent.StartTime.ToUniversalTime().Ticks == started && !parent.WaitForExit(30000))
                        throw new IOException("元のアプリが終了しなかったため、更新を適用できません。");
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            if (AssemblyName.GetAssemblyName(installed).Version != Current)
                throw new IOException("起動元のバージョンが変わったため、更新をやり直してください。");
            Apply(payload,installed,backup,() => Launch(installed));
        }
        catch (Exception e) { MessageBox.Show(e.Message,"AKP05E Pro 更新",MessageBoxButtons.OK,MessageBoxIcon.Error); }
        return true;
    }

    internal static void Apply(string payload,string installed,string backup,Action launch)
    {
        File.Replace(payload,installed,backup);
        try { launch(); }
        catch
        {
            File.Replace(backup,installed,null);
            throw;
        }
    }

    private static void Launch(string path)
    {
        using (var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true,WorkingDirectory = Path.GetDirectoryName(path) }))
            if (process == null) throw new IOException("更新後のアプリを起動できませんでした。");
    }

    internal static void Discard(string stage)
    {
        Delete(Path.Combine(stage,AppName));
        Delete(Path.Combine(stage,"UpdateWorker.exe"));
        try { Directory.Delete(stage); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
