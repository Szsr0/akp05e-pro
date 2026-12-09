using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

public sealed class SpotifyTarget
{
    public string ClientId { get; set; }
    public string DeviceId { get; set; }
    public string DeviceName { get; set; }
}

internal sealed class SpotifyClient
{
    internal const string RedirectUri = "http://127.0.0.1:43821/callback";
    private const string TokenUrl = "https://accounts.spotify.com/api/token";
    private const string PlayerUrl = "https://api.spotify.com/v1/me/player";
    private readonly string directory;
    private readonly object gate = new object();
    private readonly Dictionary<string,int> previousVolume = new Dictionary<string,int>();
    private string client, access;
    private DateTime expires, retry;
    private string deviceClient;
    private DateTime deviceExpiry;
    private string unavailableClient;
    private DateTime probeAfter;
    private List<Device> cached = new List<Device>();

    internal sealed class Device
    {
        internal string Id;
        internal string Name;
        internal int Volume;
    }

    internal SpotifyClient(string directory) { this.directory = directory; }

    internal List<Device> Authorize(string clientId, CancellationToken stop)
    {
        CheckClientId(clientId);
        string verifier = OAuthLoopback.RandomToken(48), state = OAuthLoopback.RandomToken(24);
        string challenge = OAuthLoopback.Challenge(verifier);
        var fields = new Dictionary<string,string> { { "response_type", "code" }, { "client_id", clientId },
            { "redirect_uri", RedirectUri }, { "state", state }, { "code_challenge_method","S256" },
            { "code_challenge", challenge }, { "scope", "user-read-playback-state user-modify-playback-state" } };
        string code = OAuthLoopback.Receive("https://accounts.spotify.com/authorize?" + OAuthLoopback.Form(fields),43821,state,"Spotify",stop);
        lock (gate)
        {
            UpdateToken(clientId, new Dictionary<string,string> { {"grant_type","authorization_code"}, {"code", code},
                {"redirect_uri",RedirectUri}, {"client_id",clientId}, {"code_verifier",verifier} }, null, stop);
            return QueryDevices(clientId, true, stop);
        }
    }

    internal List<Device> Devices(string clientId, CancellationToken stop)
    {
        CheckClientId(clientId);
        lock (gate) return QueryDevices(clientId, true, stop);
    }

    internal AudioLevel? Read(SpotifyTarget target, CancellationToken stop)
    {
        if (target == null) return null;
        lock (gate)
        {
            if (unavailableClient == target.ClientId && DateTime.UtcNow < probeAfter) return null;
            try
            {
                Device device = ResolveDevice(QueryDevices(target.ClientId, false, stop), target);
                return new AudioLevel(device.Volume / 100f, device.Volume == 0);
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is InvalidOperationException || e is FormatException)) throw;
                unavailableClient = target.ClientId;
                probeAfter = DateTime.UtcNow.AddSeconds(8);
                return null;
            }
        }
    }

    internal void Adjust(SpotifyTarget target, IEnumerable<int> steps, CancellationToken stop)
    {
        if (target == null) throw new InvalidOperationException("Spotifyの接続先を設定してください。");
        lock (gate)
        {
            Device device = ResolveDevice(QueryDevices(target.ClientId, false, stop), target);
            int last;
            if (!previousVolume.TryGetValue(device.Id, out last)) last = 30;
            int next = PlanVolume(device.Volume, steps, ref last);
            if (next != device.Volume)
            {
                string url = PlayerUrl + "/volume?volume_percent=" + next.ToString(CultureInfo.InvariantCulture)
                           + "&device_id=" + Uri.EscapeDataString(device.Id);
                Call(target.ClientId, "PUT", url, stop);
                device.Volume = next;
            }
            previousVolume[device.Id] = last;
        }
    }

    internal static int PlanVolume(int initial, IEnumerable<int> steps, ref int lastNonzero)
    {
        int volume = initial;
        if (volume > 0) lastNonzero = volume;
        foreach (int delta in steps)
        {
            volume = delta == 0 ? (volume == 0 ? Math.Max(1, lastNonzero) : 0) : Math.Max(0, Math.Min(100, volume + delta));
            if (volume > 0) lastNonzero = volume;
        }
        return volume;
    }

    internal static Device ResolveDevice(List<Device> devices, SpotifyTarget target)
    {
        Device exact = devices.FirstOrDefault(device => device.Id == target.DeviceId);
        if (exact != null) return exact;
        Device[] sameName = devices.Where(device => string.Equals(device.Name, target.DeviceName, StringComparison.Ordinal)).ToArray();
        if (sameName.Length == 1) return sameName[0];
        throw new InvalidOperationException("選択したSpotifyデスクトップが見つかりません。再生してから接続先を確認してください。");
    }

    private List<Device> QueryDevices(string clientId, bool force, CancellationToken stop)
    {
        if (!force && deviceClient == clientId && DateTime.UtcNow < deviceExpiry) return cached;
        var reply = Call(clientId, "GET", PlayerUrl + "/devices", stop);
        var result = new List<Device>();
        object values;
        if (reply.TryGetValue("devices", out values) && values is IEnumerable)
        {
            foreach (var item in (IEnumerable)values)
            {
                var info = item as Dictionary<string,object>;
                if (info == null || !string.Equals(Field(info,"type"),"Computer",StringComparison.OrdinalIgnoreCase)
                    || !Flag(info,"supports_volume") || Flag(info,"is_restricted")) continue;
                string id = Field(info,"id");
                object level;
                if (string.IsNullOrWhiteSpace(id) || !info.TryGetValue("volume_percent", out level) || !(level is int)) continue;
                result.Add(new Device { Id = id, Name = Field(info,"name") ?? id, Volume = Math.Max(0,Math.Min(100,(int)level)) });
            }
        }
        cached = result;
        deviceClient = clientId;
        deviceExpiry = DateTime.UtcNow.AddSeconds(8);
        unavailableClient = null;
        return result;
    }

    private Dictionary<string,object> Call(string clientId, string method, string url, CancellationToken stop)
    {
        EnsureToken(clientId, stop);
        try { return Request(method, url, null, access, stop); }
        catch (SpotifyError e)
        {
            if (e.Status != HttpStatusCode.Unauthorized) throw;
            expires = DateTime.MinValue;
            EnsureToken(clientId, stop);
            return Request(method, url, null, access, stop);
        }
    }

    private void EnsureToken(string clientId, CancellationToken stop)
    {
        CheckClientId(clientId);
        if (client == clientId && access != null && DateTime.UtcNow < expires) return;
        string path = SecretPath(clientId);
        if (!File.Exists(path)) throw new InvalidOperationException("Spotifyの接続を設定してください。");
        string refresh;
        try { refresh = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser)); }
        catch (CryptographicException) { throw new InvalidOperationException("このWindowsユーザーでSpotifyに再接続してください。"); }
        UpdateToken(clientId, new Dictionary<string,string> { {"grant_type","refresh_token"},{"refresh_token",refresh},
            {"client_id",clientId} }, refresh, stop);
    }

    private void UpdateToken(string clientId, Dictionary<string,string> fields, string oldRefresh, CancellationToken stop)
    {
        var reply = Request("POST",TokenUrl,OAuthLoopback.Form(fields),null,stop);
        stop.ThrowIfCancellationRequested();
        string token = Field(reply,"access_token"), refresh = Field(reply,"refresh_token") ?? oldRefresh;
        object seconds;
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(refresh))
            throw new InvalidOperationException("Spotifyの認可を完了できませんでした。");
        if (refresh != oldRefresh)
        {
            Directory.CreateDirectory(directory);
            string path = SecretPath(clientId), temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temp, ProtectedData.Protect(Encoding.UTF8.GetBytes(refresh),null,DataProtectionScope.CurrentUser));
                if (File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        client = clientId;
        access = token;
        expires = DateTime.UtcNow.AddSeconds(reply.TryGetValue("expires_in",out seconds) && seconds is int ? Math.Max(0,(int)seconds - 45) : 300);
    }

    private Dictionary<string,object> Request(string method, string url, string form, string token, CancellationToken stop)
    {
        if (DateTime.UtcNow < retry) throw new InvalidOperationException("Spotifyの操作回数制限中です。少し待ってください。");
        stop.ThrowIfCancellationRequested();
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Method = method;
        req.AllowAutoRedirect = false;
        req.Timeout = req.ReadWriteTimeout = 5000;
        if (token != null) req.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
        using (stop.Register(req.Abort))
        {
            try
            {
                if (form != null)
                {
                    byte[] body = Encoding.UTF8.GetBytes(form);
                    req.ContentType = "application/x-www-form-urlencoded";
                    req.ContentLength = body.Length;
                    using (Stream data = req.GetRequestStream()) data.Write(body,0,body.Length);
                }
                else if (method == "PUT") req.ContentLength = 0;
                using (var response = (HttpWebResponse)req.GetResponse())
                using (Stream data = response.GetResponseStream())
                {
                    if (data == null) return new Dictionary<string,object>();
                    using (var reader = new StreamReader(data))
                    {
                        string result = reader.ReadToEnd();
                        try
                        {
                            return result.Length == 0 ? new Dictionary<string,object>()
                                : new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(result)
                                  ?? new Dictionary<string,object>();
                        }
                        catch (ArgumentException e) { throw new IOException("Spotifyの応答を読み取れません。",e); }
                        catch (InvalidOperationException e) { throw new IOException("Spotifyの応答を読み取れません。",e); }
                    }
                }
            }
            catch (WebException e)
            {
                stop.ThrowIfCancellationRequested();
                using (var response = e.Response as HttpWebResponse)
                {
                    if (response == null) throw new IOException("Spotifyに接続できません。",e);
                    if ((int)response.StatusCode == 429)
                    {
                        int wait;
                        retry = DateTime.UtcNow.AddSeconds(int.TryParse(response.Headers["Retry-After"],out wait)
                                                          ? Math.Max(1,Math.Min(600,wait)) : 10);
                        throw new SpotifyError(response.StatusCode,"Spotifyの操作回数制限中です。少し待ってください。");
                    }
                    string hint = response.StatusCode == HttpStatusCode.Forbidden
                        ? "Spotify Premium、開発者アプリの利用ユーザー設定、接続先を確認してください。"
                        : "Spotifyの接続先・認可設定を確認してください。";
                    throw new SpotifyError(response.StatusCode,"Spotify ("+(int)response.StatusCode+")  "+hint);
                }
            }
        }
    }

    internal static string ParseGrant(string line,string state)
    {
        bool denied;
        return OAuthLoopback.Parse(line,state,out denied);
    }

    internal static void CheckClientId(string value)
    {
        if (value == null || value.Length != 32 || value.Any(ch => !Uri.IsHexDigit(ch)))
            throw new FormatException("Spotify Developer DashboardのClient IDを入力してください。");
    }
    private string SecretPath(string id) { return Path.Combine(directory,id.ToLowerInvariant() + ".dat"); }
    private static string Field(Dictionary<string,object> data, string field)
    {
        object value;
        return data.TryGetValue(field,out value) ? value as string : null;
    }
    private static bool Flag(Dictionary<string,object> data, string field)
    {
        object value;
        return data.TryGetValue(field,out value) && true.Equals(value);
    }
    private sealed class SpotifyError : IOException
    {
        internal readonly HttpStatusCode Status;
        internal SpotifyError(HttpStatusCode status,string message) : base(message) { Status = status; }
    }
}
