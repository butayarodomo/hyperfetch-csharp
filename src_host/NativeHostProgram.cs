using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

[assembly: System.Reflection.AssemblyProduct("Hyperfetch Native Host")]
[assembly: System.Reflection.AssemblyVersion("1.3.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.3.1.0")]

namespace HyperFetchHost
{
    static class NativeHostProgram
    {
        private const int DefaultPort = 10014;
        private const int MaxResponseBytes = 1024 * 1024;

        private static readonly JavaScriptSerializer Json = CreateSerializer();
        private static readonly object PortCacheLock = new object();
        private static int _cachedPort = DefaultPort;
        private static string _cachedToken = "";
        private static DateTime _cachedConfigMtimeUtc = DateTime.MinValue;
        private static bool _cachedConfigExists;

        private static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            return ser;
        }

        static void Main(string[] args)
        {
            using (Stream stdin = Console.OpenStandardInput())
            using (Stream stdout = Console.OpenStandardOutput())
            {
                while (true)
                {
                    string rawMsg = ReadNativeMessage(stdin);
                    if (rawMsg == null) break;

                    try
                    {
                        Dictionary<string, object> msg = Json.Deserialize<Dictionary<string, object>>(rawMsg);
                        if (msg == null) continue;

                        object typeObj;
                        object urlObj;
                        string type = msg.TryGetValue("type", out typeObj) && typeObj != null ? typeObj.ToString() : "";
                        string url = msg.TryGetValue("url", out urlObj) && urlObj != null ? urlObj.ToString() : "";

                        if (type == "ping" || type == "handshake")
                        {
                            int port = GetConfiguredPort();
                            string tok = GetConfiguredToken();
                            WriteNativeMessage(stdout, Json.Serialize(new
                            {
                                ok = true,
                                type = "pong",
                                host = "HyperFetchHost.exe",
                                version = "1.3.1",
                                port = port,
                                token = tok,
                                daemonAlive = IsDaemonAlive()
                            }));
                        }
                        else if (type == "batch")
                        {
                            EnsureDaemonRunning();
                            bool forwarded = ForwardToDaemonEndpoint("/api/batch", rawMsg);
                            WriteNativeMessage(stdout, Json.Serialize(new
                            {
                                ok = forwarded,
                                type = "batch_ack",
                                status = forwarded ? "captured" : "daemon_unreachable"
                            }));
                        }
                        else if (type == "download" || !string.IsNullOrEmpty(url))
                        {
                            EnsureDaemonRunning();
                            bool forwarded = ForwardToDaemon(rawMsg);
                            WriteNativeMessage(stdout, Json.Serialize(new
                            {
                                ok = forwarded,
                                type = "download_ack",
                                status = forwarded ? "captured" : "daemon_unreachable"
                            }));
                        }
                        else
                        {
                            WriteNativeMessage(stdout, "{\"ok\":true}");
                        }
                    }
                    catch (IOException)
                    {
                        break;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (!WriteNativeMessage(stdout, Json.Serialize(new { ok = false, error = ex.Message ?? "error" })))
                        {
                            break;
                        }
                    }
                }
            }
        }

        private static string ReadNativeMessage(Stream stdin)
        {
            byte[] lenBytes = new byte[4];
            int totalRead = 0;
            while (totalRead < 4)
            {
                int r = stdin.Read(lenBytes, totalRead, 4 - totalRead);
                if (r <= 0) return null;
                totalRead += r;
            }

            int length = BitConverter.ToInt32(lenBytes, 0);
            if (length <= 0 || length > 16 * 1024 * 1024) return null;

            byte[] payload = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int r = stdin.Read(payload, offset, length - offset);
                if (r <= 0) return null;
                offset += r;
            }

            return Encoding.UTF8.GetString(payload);
        }

        private static bool WriteNativeMessage(Stream stdout, string json)
        {
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(json ?? "{}");
                if (data.Length > MaxResponseBytes)
                {
                    data = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Response exceeded native host limit\"}");
                }
                byte[] lenBytes = BitConverter.GetBytes(data.Length);
                stdout.Write(lenBytes, 0, 4);
                stdout.Write(data, 0, data.Length);
                stdout.Flush();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void RefreshConfigCache()
        {
            try
            {
                string cfgPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
                bool exists = File.Exists(cfgPath);
                DateTime mtime = exists ? File.GetLastWriteTimeUtc(cfgPath) : DateTime.MinValue;

                lock (PortCacheLock)
                {
                    if (exists == _cachedConfigExists && mtime == _cachedConfigMtimeUtc)
                        return;

                    int resolved = DefaultPort;
                    string resolvedTok = "";
                    if (exists)
                    {
                        Dictionary<string, object> d = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(cfgPath));
                        object portObj;
                        if (d != null && d.TryGetValue("ServerPort", out portObj) && portObj != null)
                        {
                            int candidate = Convert.ToInt32(portObj);
                            if (candidate > 0 && candidate <= 65535)
                                resolved = candidate;
                        }
                        object tokObj;
                        if (d != null && d.TryGetValue("BridgeAuthToken", out tokObj) && tokObj != null)
                        {
                            resolvedTok = tokObj.ToString().Trim();
                        }
                    }

                    _cachedConfigExists = exists;
                    _cachedConfigMtimeUtc = mtime;
                    _cachedPort = resolved;
                    _cachedToken = resolvedTok;
                }
            }
            catch { }
        }

        private static int GetConfiguredPort()
        {
            RefreshConfigCache();
            lock (PortCacheLock) { return _cachedPort; }
        }

        private static string GetConfiguredToken()
        {
            RefreshConfigCache();
            lock (PortCacheLock) { return _cachedToken ?? ""; }
        }

        private static HttpWebRequest CreateLoopbackRequest(string url, string method, int timeoutMs)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Proxy = null;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.ServicePoint.Expect100Continue = false;
            return req;
        }

        private static bool IsDaemonAlive()
        {
            try
            {
                int port = GetConfiguredPort();
                HttpWebRequest req = CreateLoopbackRequest("http://127.0.0.1:" + port + "/api/ping", "GET", 1000);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    return resp.StatusCode == HttpStatusCode.OK;
                }
            }
            catch (WebException wex)
            {
                if (wex.Response != null)
                {
                    try { wex.Response.Close(); } catch { }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static void EnsureDaemonRunning()
        {
            if (IsDaemonAlive()) return;
            try
            {
                string exePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HyperFetch.exe");
                if (File.Exists(exePath))
                {
                    using (Process started = Process.Start(new ProcessStartInfo(exePath)
                    {
                        WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                        UseShellExecute = true
                    }))
                    {
                    }

                    for (int i = 0; i < 22; i++)
                    {
                        Thread.Sleep(i < 4 ? 60 : 150);
                        if (IsDaemonAlive()) break;
                    }
                }
            }
            catch { }
        }

        private static bool ForwardToDaemon(string rawJson)
        {
            return ForwardToDaemonEndpoint("/api/downloads", rawJson);
        }

        private static bool ForwardToDaemonEndpoint(string endpoint, string rawJson)
        {
            try
            {
                int port = GetConfiguredPort();
                string token = GetConfiguredToken();
                byte[] body = Encoding.UTF8.GetBytes(rawJson);
                HttpWebRequest req = CreateLoopbackRequest("http://127.0.0.1:" + port + endpoint, "POST", 4000);
                req.ContentType = "application/json; charset=utf-8";
                req.ContentLength = body.Length;
                if (!string.IsNullOrEmpty(token))
                    req.Headers["X-Hyperfetch-Token"] = token;
                using (Stream s = req.GetRequestStream())
                {
                    s.Write(body, 0, body.Length);
                }
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    return resp.StatusCode == HttpStatusCode.OK;
                }
            }
            catch (WebException wex)
            {
                if (wex.Response != null)
                {
                    try { wex.Response.Close(); } catch { }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }
    }
}
