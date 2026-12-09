using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class ObsActions
{
    internal static string ProtectPassword(string password)
    {
        if (string.IsNullOrEmpty(password)) return null;
        byte[] value = Encoding.UTF8.GetBytes(password);
        try { return Convert.ToBase64String(ProtectedData.Protect(value, null, DataProtectionScope.CurrentUser)); }
        finally { Array.Clear(value, 0, value.Length); }
    }

    private static string ReadPassword(string cipher)
    {
        if (string.IsNullOrEmpty(cipher)) return "";
        try
        {
            byte[] value = ProtectedData.Unprotect(Convert.FromBase64String(cipher), null, DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(value); }
            finally { Array.Clear(value, 0, value.Length); }
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException("OBSのパスワードを設定で再入力してください。");
        }
    }

    internal static void Execute(IntegrationSettings settings, bool screenshot, CancellationToken stop)
    {
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            timeout.CancelAfter(5500);
            try { Perform(settings, screenshot, timeout.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException)
            {
                if (stop.IsCancellationRequested) throw;
                throw new IOException("OBSの応答がタイムアウトしました。");
            }
            catch (WebSocketException e)
            {
                throw new IOException("OBS WebSocketに接続できません。ポートとパスワードを確認してください。", e);
            }
        }
    }

    private static async Task Perform(IntegrationSettings settings, bool screenshot, CancellationToken stop)
    {
        int port = settings.ObsPort >= 1 && settings.ObsPort <= 65535 ? settings.ObsPort : 4455;
        using (var socket = new ClientWebSocket())
        {
            socket.Options.Proxy = new WebProxy();
            await socket.ConnectAsync(new Uri("ws://127.0.0.1:" + port), stop).ConfigureAwait(false);
            await Exchange(socket, settings, screenshot, stop).ConfigureAwait(false);
        }
    }

    internal static async Task Exchange(WebSocket socket, IntegrationSettings settings, bool screenshot, CancellationToken stop)
    {
            var json = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024 };
            var hello = await Receive(socket, json, stop).ConfigureAwait(false);
            if (Number(hello, "op") != 0) throw new IOException("OBS WebSocket v5の応答を確認できませんでした。");
            var identity = new Dictionary<string, object> { { "rpcVersion", 1 }, { "eventSubscriptions", 0 } };
            object challenge;
            if (Body(hello, "d").TryGetValue("authentication", out challenge))
            {
                var auth = challenge as Dictionary<string, object>;
                string password = ReadPassword(settings.ObsPassword);
                if (auth == null || password.Length == 0) throw new InvalidOperationException("OBSのパスワードを設定してください。");
                identity["authentication"] = Authenticate(password, (string)auth["salt"], (string)auth["challenge"]);
            }
            await Send(socket, json, 1, identity, stop).ConfigureAwait(false);
            if (Number(await Receive(socket, json, stop).ConfigureAwait(false), "op") != 2)
                throw new IOException("OBS WebSocketの認証に失敗しました。");

            if (!screenshot)
            {
                await Request(socket, json, "SaveReplayBuffer", null, stop).ConfigureAwait(false);
                return;
            }
            var scene = await Request(socket, json, "GetCurrentProgramScene", null, stop).ConfigureAwait(false);
            object name;
            if (!scene.TryGetValue("currentProgramSceneName", out name) || !(name is string) || string.IsNullOrEmpty((string)name))
                throw new IOException("OBSの現在のシーンを取得できません。");
            string folder = settings.ScreenshotFolder;
            if (string.IsNullOrWhiteSpace(folder))
                folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AKP05E Pro");
            folder = Path.GetFullPath(folder);
            Directory.CreateDirectory(folder);
            string file = "OBS-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)
                        + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".png";
            await Request(socket, json, "SaveSourceScreenshot", new Dictionary<string, object> {
                { "sourceName", name }, { "imageFormat", "png" }, { "imageFilePath", Path.Combine(folder, file) }
            }, stop).ConfigureAwait(false);
    }

    internal static string Authenticate(string password, string salt, string challenge)
    {
        using (var sha = SHA256.Create())
        {
            string secret = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(password + salt)));
            return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(secret + challenge)));
        }
    }

    private static async Task<Dictionary<string, object>> Request(WebSocket socket, JavaScriptSerializer json,
                         string type, Dictionary<string, object> data, CancellationToken stop)
    {
        string id = Guid.NewGuid().ToString("N");
        var request = new Dictionary<string, object> { { "requestType", type }, { "requestId", id } };
        if (data != null) request["requestData"] = data;
        await Send(socket, json, 6, request, stop).ConfigureAwait(false);
        while (true)
        {
            var message = await Receive(socket, json, stop).ConfigureAwait(false);
            if (Number(message, "op") != 7) continue;
            var response = Body(message, "d");
            object responseId;
            if (!response.TryGetValue("requestId", out responseId) || !id.Equals(responseId)) continue;
            var status = Body(response, "requestStatus");
            object result;
            if (!status.TryGetValue("result", out result) || !true.Equals(result))
            {
                object comment;
                status.TryGetValue("comment", out comment);
                if (type == "SaveReplayBuffer" && Number(status, "code") == 501)
                    throw new IOException("OBSのリプレイバッファを開始してください。");
                throw new IOException("OBS: " + (comment ?? (object)type));
            }
            return Body(response, "responseData");
        }
    }

    private static Task Send(WebSocket socket, JavaScriptSerializer json, int op, Dictionary<string, object> body,
                             CancellationToken stop)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json.Serialize(new Dictionary<string, object> { { "op", op }, { "d", body } }));
        return socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, stop);
    }

    private static async Task<Dictionary<string, object>> Receive(WebSocket socket, JavaScriptSerializer json,
                                                                   CancellationToken stop)
    {
        var bytes = new byte[4096];
        using (var buffer = new MemoryStream())
        {
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(bytes), stop).ConfigureAwait(false);
                if (result.MessageType != WebSocketMessageType.Text) throw new IOException("OBS WebSocketの接続が終了しました。");
                if (buffer.Length + result.Count > 1024 * 1024) throw new IOException("OBSの応答が大きすぎます。");
                buffer.Write(bytes, 0, result.Count);
            } while (!result.EndOfMessage);
            return json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(buffer.ToArray()));
        }
    }

    private static Dictionary<string, object> Body(Dictionary<string, object> obj, string name)
    {
        object value;
        return obj.TryGetValue(name, out value) && value is Dictionary<string, object>
            ? (Dictionary<string, object>)value : new Dictionary<string, object>();
    }

    private static int Number(Dictionary<string, object> obj, string name)
    {
        object value;
        return obj.TryGetValue(name, out value) && value is int ? (int)value : -1;
    }
}
