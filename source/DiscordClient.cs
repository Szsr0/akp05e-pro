using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

public sealed class DiscordOptions
{
    public string ClientId { get; set; }
}

internal sealed class DiscordClient
{
    internal const int CallbackPort = 43822;
    internal const string RedirectUri = "http://127.0.0.1:43822/callback";
    private static readonly string[] Scopes = { "rpc", "rpc.voice.read", "rpc.voice.write" };
    internal sealed class Voice
    {
        internal readonly bool Mute, Deaf;
        internal Voice(bool mute,bool deaf) { Mute = mute; Deaf = deaf; }
    }

    private const int AuthReplyMs = 12000, VoiceReplyMs = 8000;
    private readonly string directory;
    private readonly Func<int,Stream> openPipe;
    private readonly object gate = new object();
    private RpcPipe active;
    private string activeId, retryId;
    private DateTime retryAt;

    internal DiscordClient(string directory,Func<int,Stream> openPipe = null)
    {
        this.directory = directory;
        this.openPipe = openPipe;
    }

    internal DiscordOptions Authorize(string id,string secret,bool desktop,CancellationToken stop,IProgress<string> progress)
    {
        CheckId(id);
        if (string.IsNullOrWhiteSpace(secret)) return Resume(id,stop,progress);
        string verifier = OAuthLoopback.RandomToken(48);
        if (desktop)
        {
            try
            {
                progress.Report("Discordデスクトップの許可を待っています…");
                Dictionary<string,object> result;
                using (var pipe = RpcPipe.Connect(id,stop,openPipe))
                    result = pipe.Command("AUTHORIZE",AuthorizeArgs(id,verifier),90000,stop);
                SaveGrant(id,secret,Text(result,"code"),verifier,stop,progress);
                return Resume(id,stop,progress);
            }
            catch (RpcException e)
            {
                if (e.Operation != "AUTHORIZE" || !e.RedirectRejected) throw;
            }
        }
        progress.Report("ブラウザーでDiscordの認可を許可してください…");
        string state = OAuthLoopback.RandomToken(24);
        string url = BrowserAuthorizeUrl(id,verifier,state);
        string code;
        try { code = OAuthLoopback.Receive(url,CallbackPort,state,"Discord",stop); }
        catch (IOException e) { throw new IOException("[OAuth2 コールバック] " + e.Message,e); }
        SaveGrant(id,secret,code,verifier,stop,progress);
        return Resume(id,stop,progress);
    }

    private void SaveGrant(string id,string secret,string code,string verifier,CancellationToken stop,IProgress<string> progress)
    {
        if (string.IsNullOrWhiteSpace(code)) throw new IOException("[OAuth2] Discordの認可コードが返されませんでした。");
        progress.Report("Discordからトークンを取得しています…");
        Dictionary<string,object> authorized;
        try { authorized = Exchange(id,secret,"authorization_code","code",code,verifier,stop); }
        catch (IOException e) { throw new IOException("[OAuth2 トークン交換] " + e.Message,e); }
        SaveAuthorization(id,secret,authorized,stop);
    }

    internal void SaveAuthorization(string id,string secret,Dictionary<string,object> token,CancellationToken stop)
    {
        CheckId(id);
        string scope = Text(token,"scope");
        if (scope != null) CheckScopes(scope.Split(new[] { ' ' },StringSplitOptions.RemoveEmptyEntries));
        lock (gate)
        {
            stop.ThrowIfCancellationRequested();
            WriteToken(id,secret,token,null);
            if (activeId == id) CloseActive();
            retryAt = DateTime.MinValue;
        }
    }

    internal bool HasAuthorization(string id)
    {
        try { CheckId(id); return File.Exists(FileAt(id)); }
        catch (IOException) { return false; }
    }

    internal DiscordOptions Resume(string id,CancellationToken stop,IProgress<string> progress)
    {
        CheckId(id);
        lock (gate)
        {
            CloseActive();
            string[] token = LoadCurrentToken(id,stop);
            try
            {
                active = ConnectSession(id,token[1],true,stop,progress);
                activeId = id;
                retryAt = DateTime.MinValue;
            }
            catch (RpcException e)
            {
                retryId = id;
                retryAt = DateTime.UtcNow.AddSeconds(6);
                throw new IOException(e.Message + (e.Transient ? "\n認可は保存済みです。「接続」で再試行できます。" : ""),e);
            }
            return new DiscordOptions { ClientId = id };
        }
    }

    internal static Dictionary<string,object> AuthorizeArgs(string id,string verifier)
    {
        return new Dictionary<string,object> { { "client_id",id }, { "scopes",Scopes }, { "response_type","code" },
            { "redirect_uri",RedirectUri }, { "code_challenge_method","S256" }, { "code_challenge",OAuthLoopback.Challenge(verifier) } };
    }

    internal static string BrowserAuthorizeUrl(string id,string verifier,string state)
    {
        return "https://discord.com/oauth2/authorize?" + OAuthLoopback.Form(new Dictionary<string,string> {
            { "client_id",id }, { "response_type","code" }, { "redirect_uri",RedirectUri }, { "scope",string.Join(" ",Scopes) },
            { "state",state }, { "code_challenge_method","S256" }, { "code_challenge",OAuthLoopback.Challenge(verifier) }
        });
    }

    private static bool IsRedirectError(string message)
    {
        return message.IndexOf("redirect_uri",StringComparison.OrdinalIgnoreCase) >= 0
            || message.IndexOf("redirect URI",StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static void Authenticate(RpcPipe pipe,string access,CancellationToken stop)
    {
        var auth = pipe.Command("AUTHENTICATE",new Dictionary<string,object> { { "access_token",access } },AuthReplyMs,stop);
        object scopes;
        if (!auth.TryGetValue("scopes",out scopes)) scopes = null;
        try { CheckScopes(scopes as IEnumerable); }
        catch (IOException e) { throw pipe.Error("AUTHENTICATE",e.Message,false); }
    }

    private static void CheckScopes(IEnumerable scope)
    {
        var granted = new HashSet<string>(StringComparer.Ordinal);
        if (scope != null)
            foreach (object item in scope) if (item is string) granted.Add((string)item);
        if (!granted.IsSupersetOf(Scopes))
            throw new IOException("Discordの音声RPC権限が不足しています。承認済みアプリ、またはテスターに登録したアカウントで認可してください。");
    }

    private RpcPipe ConnectSession(string id,string access,bool confirmVoice,CancellationToken stop,IProgress<string> progress)
    {
        if (progress != null) progress.Report("認可を保存しました。Discordデスクトップの接続を待っています…");
        return RpcPipe.Connect(id,stop,openPipe,pipe => {
            if (progress != null) progress.Report("DiscordデスクトップでRPCを認証しています…");
            Authenticate(pipe,access,stop);
            if (!confirmVoice) return;
            if (progress != null) progress.Report("Discordの音声設定を取得しています…");
            ReadVoice(pipe,stop);
        });
    }

    internal Voice Read(DiscordOptions settings,CancellationToken stop)
    {
        if (settings == null || string.IsNullOrEmpty(settings.ClientId)) return null;
        lock (gate)
        {
            if (retryId == settings.ClientId && DateTime.UtcNow < retryAt) return null;
            try { return ReadVoice(Ensure(settings.ClientId,stop),stop); }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException)) throw;
                CloseActive();
                retryId = settings.ClientId;
                retryAt = DateTime.UtcNow.AddSeconds(6);
                return null;
            }
        }
    }

    internal void Toggle(DiscordOptions settings,bool speakers,CancellationToken stop)
    {
        if (settings == null || string.IsNullOrWhiteSpace(settings.ClientId))
            throw new InvalidOperationException("Discord連携の設定から認可してください。");
        lock (gate)
        {
            try
            {
                RpcPipe pipe = Ensure(settings.ClientId,stop);
                Voice current = ReadVoice(pipe,stop);
                var requested = new Dictionary<string,object> {
                    { speakers ? "deaf" : "mute", speakers ? !current.Deaf : !current.Mute }
                };
                pipe.Command("SET_VOICE_SETTINGS",requested,4500,stop);
                retryAt = DateTime.MinValue;
            }
            catch (IOException) { CloseActive(); throw; }
        }
    }

    internal void Disconnect() { lock (gate) CloseActive(); }

    private void CloseActive()
    {
        if (active != null) active.Dispose();
        active = null;
        activeId = null;
    }

    private RpcPipe Ensure(string id,CancellationToken stop)
    {
        CheckId(id);
        if (active != null && id == activeId) return active;
        CloseActive();
        string[] token = LoadCurrentToken(id,stop);
        active = ConnectSession(id,token[1],false,stop,null);
        activeId = id;
        return active;
    }

    private string[] LoadCurrentToken(string id,CancellationToken stop)
    {
        string[] token = ReadToken(id);
        long expiry;
        if (long.TryParse(token[3],NumberStyles.Integer,CultureInfo.InvariantCulture,out expiry) && DateTime.UtcNow.Ticks < expiry)
            return token;
        var refreshed = Exchange(id,token[0],"refresh_token","refresh_token",token[2],null,stop);
        return WriteToken(id,token[0],refreshed,token[2]);
    }

    private static Voice ReadVoice(RpcPipe connection,CancellationToken stop)
    {
        var data = connection.Command("GET_VOICE_SETTINGS",null,VoiceReplyMs,stop);
        object mute,deaf;
        if (!data.TryGetValue("mute",out mute) || !(mute is bool) || !data.TryGetValue("deaf",out deaf) || !(deaf is bool))
            throw connection.Error("GET_VOICE_SETTINGS","応答にマイクとスピーカーの状態がありません。",false);
        return new Voice((bool)mute,(bool)deaf);
    }

    private string FileAt(string id) { return Path.Combine(directory,id + ".dat"); }
    private string[] ReadToken(string id)
    {
        string file = FileAt(id);
        if (!File.Exists(file)) throw new IOException("Application IDとClient Secretを入力してDiscordを認可してください。");
        try
        {
            var parts = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser)).Split('\n');
            if (parts.Length == 4) return parts;
        }
        catch (CryptographicException) { }
        throw new IOException("このWindowsユーザーでDiscord連携を再認可してください。");
    }

    private string[] WriteToken(string id,string secret,Dictionary<string,object> data,string previousRefresh)
    {
        string access = Text(data,"access_token"), refresh = Text(data,"refresh_token") ?? previousRefresh;
        object value;
        int seconds = data.TryGetValue("expires_in",out value) && value is int ? (int)value : 300;
        if (string.IsNullOrEmpty(access) || string.IsNullOrEmpty(refresh))
            throw new IOException("Discordの音声操作権限を認可できませんでした。");
        string[] token = { secret, access, refresh, DateTime.UtcNow.AddSeconds(Math.Max(0,seconds-45)).Ticks.ToString(CultureInfo.InvariantCulture) };
        Directory.CreateDirectory(directory);
        string path = FileAt(id), temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp,ProtectedData.Protect(Encoding.UTF8.GetBytes(string.Join("\n",token)),null,DataProtectionScope.CurrentUser));
            if (File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return token;
    }

    internal static string TokenForm(string id,string secret,string grant,string field,string value,string verifier)
    {
        var fields = new Dictionary<string,string> { { "client_id",id }, { "client_secret",secret }, { "grant_type",grant }, { field,value } };
        if (grant == "authorization_code")
        {
            fields.Add("redirect_uri",RedirectUri);
            fields.Add("code_verifier",verifier);
        }
        return OAuthLoopback.Form(fields);
    }

    private static Dictionary<string,object> Exchange(string id,string secret,string grant,string field,string value,string verifier,CancellationToken stop)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var req = (HttpWebRequest)WebRequest.Create("https://discord.com/api/v10/oauth2/token");
        req.Method = "POST"; req.AllowAutoRedirect = false; req.Timeout = req.ReadWriteTimeout = 5500;
        byte[] bytes = Encoding.UTF8.GetBytes(TokenForm(id,secret,grant,field,value,verifier));
        req.ContentType = "application/x-www-form-urlencoded";
        req.ContentLength = bytes.Length;
        using (stop.Register(req.Abort))
        {
            try
            {
                using (Stream body = req.GetRequestStream()) body.Write(bytes,0,bytes.Length);
                using (WebResponse response = req.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                    return ParseResponse(reader);
            }
            catch (WebException e)
            {
                stop.ThrowIfCancellationRequested();
                using (var response = e.Response as HttpWebResponse)
                {
                    if (response == null) throw new IOException("Discordの認証サーバーに接続できません。",e);
                    using (var reader = new StreamReader(response.GetResponseStream()))
                    {
                        var error = ParseResponse(reader);
                        string name = Text(error,"error"), detail = Text(error,"error_description") ?? "";
                        if (IsRedirectError(detail))
                            throw new IOException("Discord Developer Portal の OAuth2 → Redirects に " + RedirectUri + " を登録してください。 (redirect_uri)");
                        if (name == "invalid_client") throw new IOException("DiscordのApplication IDとClient Secretを確認してください。");
                        if (name == "invalid_scope") throw new IOException("Discordの音声RPC権限を認可できませんでした。");
                        if (name == "invalid_grant") throw new IOException("認可コードまたは保存済みトークンが失効しました。Client Secretを入力して再認証してください。");
                        throw new IOException("Discordの認可に失敗しました。新しく接続してください。 (HTTP " + (int)response.StatusCode + ")");
                    }
                }
            }
        }
    }

    private static Dictionary<string,object> ParseResponse(StreamReader reader)
    {
        try { return new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(reader.ReadToEnd()) ?? new Dictionary<string,object>(); }
        catch (ArgumentException e) { throw new IOException("Discordの認証応答を読み取れません。",e); }
        catch (InvalidOperationException e) { throw new IOException("Discordの認証応答を読み取れません。",e); }
    }

    private static void CheckId(string id)
    {
        ulong snowflake;
        if (string.IsNullOrEmpty(id) || !ulong.TryParse(id,NumberStyles.None,CultureInfo.InvariantCulture,out snowflake) || snowflake == 0)
            throw new IOException("Discord Developer PortalのApplication IDを入力してください。");
    }
    private static string Text(Dictionary<string,object> data,string key)
    { object value; return data != null && data.TryGetValue(key,out value) ? value as string : null; }

    internal sealed class RpcException : IOException
    {
        internal readonly string Operation;
        internal readonly bool Transient, RedirectRejected;

        internal RpcException(string operation,string channel,string reason,bool transient,bool redirectRejected = false)
            : base("Discord [" + operation + (channel == null ? "" : " / " + channel) + "] " + reason)
        { Operation = operation; Transient = transient; RedirectRejected = redirectRejected; }
    }

    internal sealed class RpcPipe : IDisposable
    {
        private readonly Stream pipe;
        private readonly string channel;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer();

        internal RpcPipe(Stream pipe,string channel = null) { this.pipe = pipe; this.channel = channel; }
        internal RpcException Error(string stage,string reason,bool transient) { return new RpcException(stage,channel,reason,transient); }

        private static Stream Open(int index)
        {
            var stream = new NamedPipeClientStream(".","discord-ipc-"+index,PipeDirection.InOut,PipeOptions.Asynchronous);
            try { stream.Connect(140); return stream; }
            catch { stream.Dispose(); throw; }
        }

        internal static RpcPipe Connect(string id,CancellationToken stop,Func<int,Stream> opener = null,
                                        Action<RpcPipe> validate = null,int readyTimeout = 5000)
        {
            RpcException unanswered = null;
            RpcException connected = null;
            bool denied = false;
            if (opener == null) opener = Open;
            for (int i=0;i<10;i++)
            {
                stop.ThrowIfCancellationRequested();
                Stream stream;
                try { stream = opener(i); }
                catch (TimeoutException) { continue; }
                catch (UnauthorizedAccessException) { denied = true; continue; }
                catch (IOException) { continue; }
                var connection = new RpcPipe(stream,"discord-ipc-"+i);
                try
                {
                    connection.Handshake(id,readyTimeout,stop);
                    if (validate != null) validate(connection);
                    return connection;
                }
                catch (RpcException e)
                {
                    connection.Dispose();
                    if (!e.Transient) throw;
                    if (e.Operation == "HANDSHAKE/READY") unanswered = e;
                    else connected = e;
                }
                catch { connection.Dispose(); throw; }
            }
            if (connected != null) throw connected;
            if (unanswered != null) throw unanswered;
            throw new RpcException("IPC接続",null,denied ? "DiscordのIPCパイプへのアクセスが拒否されました。"
                : "Windows版Discordを起動し、ログインした状態で接続してください。",true);
        }

        internal void Handshake(string id,int timeout,CancellationToken stop)
        {
            const string stage = "HANDSHAKE/READY";
            var clock = Stopwatch.StartNew();
            Send(0,new Dictionary<string,object> {{"v",1},{"client_id",id}},clock,timeout,stop,stage);
            while (true)
            {
                var message = Message(clock,timeout,stop,stage);
                string evt = Text(message,"evt");
                if (evt == "READY") return;
                if (evt == "ERROR") throw ServerError(stage,Payload(message));
            }
        }

        internal Dictionary<string,object> Command(string name,Dictionary<string,object> args,int timeout,CancellationToken stop)
        {
            string nonce = Guid.NewGuid().ToString("N");
            var clock = Stopwatch.StartNew();
            var request = new Dictionary<string,object> {{"cmd",name},{"nonce",nonce}};
            if (args != null) request.Add("args",args);
            Send(1,request,clock,timeout,stop,name);
            while (true)
            {
                var result = Message(clock,timeout,stop,name);
                if (Text(result,"nonce") != nonce) continue;
                var data = Payload(result);
                if (Text(result,"evt") == "ERROR") throw ServerError(name,data);
                return data ?? new Dictionary<string,object>();
            }
        }

        private static Dictionary<string,object> Payload(Dictionary<string,object> message)
        {
            object raw;
            return message.TryGetValue("data",out raw) ? raw as Dictionary<string,object> : null;
        }

        private RpcException ServerError(string stage,Dictionary<string,object> data)
        {
            object raw;
            string code = data != null && data.TryGetValue("code",out raw) && raw is int ? " (RPC " + raw + ")" : "";
            bool redirect = IsRedirectError(Text(data,"message") ?? "");
            string reason = redirect ? "リダイレクトURLが拒否されました。" : stage == "AUTHENTICATE" || stage == "AUTHORIZE"
                ? "認証が拒否されました。Discordの音声RPC権限とテスター登録を確認してください。"
                : "Discordがこの操作を拒否しました。";
            return new RpcException(stage,channel,reason+code,false,redirect);
        }

        private Dictionary<string,object> Message(Stopwatch clock,int timeout,CancellationToken stop,string stage)
        {
            while (true)
            {
                byte[] header = ReadExact(8,clock,timeout,stop,stage);
                int opcode = BitConverter.ToInt32(header,0), length = BitConverter.ToInt32(header,4);
                if (length < 0 || length > 1024 * 1024) throw Error(stage,"RPCフレームの長さが無効です。",true);
                byte[] body = ReadExact(length,clock,timeout,stop,stage);
                if (opcode == 3) { WriteFrame(4,body,clock,timeout,stop,stage); continue; }
                if (opcode == 4) continue;
                if (opcode != 1 && opcode != 2) throw Error(stage,"RPCフレームの種類が無効です。",true);
                Dictionary<string,object> result;
                try { result = json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(body)); }
                catch (ArgumentException) { throw Error(stage,"RPCの応答を読み取れません。",true); }
                catch (InvalidOperationException) { throw Error(stage,"RPCの応答を読み取れません。",true); }
                if (result == null) throw Error(stage,"RPCの応答が無効です。",true);
                if (opcode == 2)
                {
                    if (stage == "HANDSHAKE/READY" || stage == "AUTHENTICATE" || stage == "AUTHORIZE") throw ServerError(stage,result);
                    throw Error(stage,"Discordが接続を終了しました。",true);
                }
                return result;
            }
        }

        private void Send(int opcode,Dictionary<string,object> fields,Stopwatch clock,int timeout,CancellationToken stop,string stage)
        { WriteFrame(opcode,Encoding.UTF8.GetBytes(json.Serialize(fields)),clock,timeout,stop,stage); }

        private void WriteFrame(int opcode,byte[] payload,Stopwatch clock,int timeout,CancellationToken stop,string stage)
        {
            var frame = new byte[8+payload.Length];
            BitConverter.GetBytes(opcode).CopyTo(frame,0);
            BitConverter.GetBytes(payload.Length).CopyTo(frame,4);
            payload.CopyTo(frame,8);
            try { Await(pipe.WriteAsync(frame,0,frame.Length,stop),clock,timeout,stop,stage); }
            catch (IOException e) { if (e is RpcException) throw; throw Error(stage,"Discordとの接続が切れました。",true); }
        }

        private byte[] ReadExact(int size,Stopwatch clock,int timeout,CancellationToken stop,string stage)
        {
            var result = new byte[size];
            int offset = 0;
            while (offset < size)
            {
                if (clock.ElapsedMilliseconds >= timeout) throw Timeout(stage,timeout);
                Task<int> pending;
                try { pending = pipe.ReadAsync(result,offset,size-offset,stop); }
                catch (IOException) { throw Error(stage,"Discordとの接続が切れました。",true); }
                Await(pending,clock,timeout,stop,stage);
                int read = pending.Result;
                if (read == 0) throw Error(stage,"Discordとの接続が切れました。",true);
                offset += read;
            }
            return result;
        }

        private RpcException Timeout(string stage,int timeout)
        { return Error(stage,"応答がタイムアウトしました ("+(timeout/1000.0).ToString("0.#",CultureInfo.InvariantCulture)+"秒)。",true); }

        private void Await(Task pending,Stopwatch clock,int timeout,CancellationToken stop,string stage)
        {
            try
            {
                if (!pending.Wait((int)Math.Max(0,timeout-clock.ElapsedMilliseconds),stop)) throw Timeout(stage,timeout);
            }
            catch (AggregateException)
            {
                stop.ThrowIfCancellationRequested();
                throw Error(stage,"Discordとの接続が切れました。",true);
            }
        }

        public void Dispose() { pipe.Dispose(); }
    }
}
