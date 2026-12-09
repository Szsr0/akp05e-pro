using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

internal static class OAuthLoopback
{
    internal static string Receive(string authorizationUrl, int port, string state, string service, CancellationToken stop)
    {
        var listener = new TcpListener(IPAddress.Loopback,port)
        { ExclusiveAddressUse = true };
        try
        {
            listener.Start(2);
            using (Process.Start(new ProcessStartInfo(authorizationUrl) { UseShellExecute = true })) { }
            var deadline = Stopwatch.StartNew();
            while (deadline.ElapsedMilliseconds < 120000)
            {
                IAsyncResult accept = listener.BeginAcceptTcpClient(null,null);
                using (WaitHandle ready = accept.AsyncWaitHandle)
                {
                    int index = WaitHandle.WaitAny(new[] { stop.WaitHandle,ready }, (int)Math.Max(0,120000 - deadline.ElapsedMilliseconds));
                    stop.ThrowIfCancellationRequested();
                    if (index != 1) break;
                    using (TcpClient request = listener.EndAcceptTcpClient(accept))
                    using (NetworkStream stream = request.GetStream())
                    {
                        request.ReceiveTimeout = 1800;
                        request.SendTimeout = 1800;
                        string line;
                        try { line = ReadRequest(stream); }
                        catch (IOException) { continue; }
                        bool denied;
                        string code = Parse(line,state,out denied);
                        string page = code != null ? service + "の認可を受け取りました。このタブを閉じてください。"
                                                   : service + "の認可を確認できませんでした。";
                        byte[] body = Encoding.UTF8.GetBytes(page);
                        byte[] headers = Encoding.ASCII.GetBytes("HTTP/1.1 " + (code != null ? "200 OK" : "400 Bad Request")
                            + "\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: "
                            + body.Length + "\r\n\r\n");
                        try { stream.Write(headers,0,headers.Length); stream.Write(body,0,body.Length); }
                        catch (IOException) { }
                        if (code != null) return code;
                        if (denied) throw new InvalidOperationException(service + "の認可が取り消されました。");
                    }
                }
            }
            throw new IOException(service + "の認可がタイムアウトしました。");
        }
        catch (SocketException e)
        {
            if (e.SocketErrorCode != SocketError.AddressAlreadyInUse && e.SocketErrorCode != SocketError.AccessDenied) throw;
            throw new IOException(service + "認証用のポート " + port + " を開けません。",e);
        }
        finally { listener.Stop(); }
    }

    private static string ReadRequest(Stream stream)
    {
        using (var reader = new StreamReader(stream,Encoding.ASCII,false,256,true))
        {
            var header = new StringBuilder();
            int ch;
            while (header.Length < 8192 && (ch = reader.Read()) >= 0 && ch != '\n') header.Append((char)ch);
            int remaining = 16384, rowLength = 0;
            while (remaining-- > 0 && (ch = reader.Read()) >= 0)
            {
                if (ch == '\n')
                {
                    if (rowLength == 0) break;
                    rowLength = 0;
                }
                else if (ch != '\r') rowLength++;
            }
            return header.ToString();
        }
    }

    internal static string Parse(string line,string state,out bool denied)
    {
        denied = false;
        string[] parts = line.Split(' ');
        if (parts.Length != 3 || parts[0] != "GET" || !parts[1].StartsWith("/callback?",StringComparison.Ordinal)) return null;
        var fields = new Dictionary<string,string>();
        foreach (string field in parts[1].Substring(10).Split('&'))
        {
            int index = field.IndexOf('=');
            if (index > 0) fields[field.Substring(0,index)] = WebUtility.UrlDecode(field.Substring(index + 1));
        }
        string actual, code, error;
        if (!fields.TryGetValue("state",out actual) || actual != state) return null;
        denied = fields.TryGetValue("error",out error) && error == "access_denied";
        return fields.TryGetValue("code",out code) && !string.IsNullOrWhiteSpace(code) ? code : null;
    }

    internal static string Form(IEnumerable<KeyValuePair<string,string>> fields)
    {
        return string.Join("&",fields.Select(pair => Uri.EscapeDataString(pair.Key)+"="+Uri.EscapeDataString(pair.Value)));
    }
    private static string Base64Url(byte[] value) { return Convert.ToBase64String(value).TrimEnd('=').Replace('+','-').Replace('/','_'); }
    internal static string RandomToken(int bytes)
    {
        var buffer = new byte[bytes];
        using (var generator = RandomNumberGenerator.Create()) generator.GetBytes(buffer);
        return Base64Url(buffer);
    }
    internal static string Challenge(string verifier)
    {
        using (var sha = SHA256.Create())
            return Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
    }
}
