using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ClashAgDoctor
{
    public class ProbeWorkerDef
    {
        public int Id;
        public string Listener;
        public string Group;
        public int Port;
    }

    public class CoreInfo
    {
        public string AppDir;
        public string CfgPath;
        public string ProfilesPath;
        public string PipeShortName;
        public string Secret;
        public string MainGroup;
    }

    public class ApiResponse
    {
        public int Status;
        public Dictionary<string, object> Body;
        public string Raw;
    }

    public class HttpProbeResult
    {
        public int Code;
        public string Body;
        public string Error;
        public long ElapsedMs;
        public string KernelInboundType;
        public string KernelRule;
        public List<string> KernelChains;

        public HttpProbeResult()
        {
            Body = "";
            Error = "";
            KernelInboundType = "";
            KernelRule = "";
            KernelChains = new List<string>();
        }
    }

    public static class MihomoClient
    {
        public static readonly ProbeWorkerDef[] ProbeWorkers = new ProbeWorkerDef[]
        {
            new ProbeWorkerDef { Id = 1, Listener = "nc-probe-1", Group = "__NC_PROBE_1__", Port = 17891 },
            new ProbeWorkerDef { Id = 2, Listener = "nc-probe-2", Group = "__NC_PROBE_2__", Port = 17892 },
            new ProbeWorkerDef { Id = 3, Listener = "nc-probe-3", Group = "__NC_PROBE_3__", Port = 17893 },
            new ProbeWorkerDef { Id = 4, Listener = "nc-probe-4", Group = "__NC_PROBE_4__", Port = 17894 }
        };

        public static JavaScriptSerializer CreateJson()
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            js.RecursionLimit = 128;
            return js;
        }

        public static Dictionary<string, object> ParseJsonObj(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                return CreateJson().Deserialize<Dictionary<string, object>>(text);
            }
            catch
            {
                return null;
            }
        }

        public static string GetStr(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return "";
            return Convert.ToString(dict[key]);
        }

        public static bool GetBool(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return false;
            if (dict[key] is bool) return (bool)dict[key];
            string s = Convert.ToString(dict[key]);
            return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
        }

        public static Dictionary<string, object> GetDict(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return null;
            return dict[key] as Dictionary<string, object>;
        }

        public static List<string> GetStrList(Dictionary<string, object> dict, string key)
        {
            List<string> list = new List<string>();
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return list;
            IEnumerable enumerable = dict[key] as IEnumerable;
            if (enumerable != null && !(dict[key] is string))
            {
                foreach (object item in enumerable)
                {
                    if (item != null) list.Add(Convert.ToString(item));
                }
            }
            return list;
        }

        public static bool IsInternalGroupName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            return Regex.IsMatch(name.Trim(), @"^(GLOBAL|DIRECT|__NC_PROBE_\d+__)$", RegexOptions.IgnoreCase);
        }

        public static bool IsFakeNode(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            return Regex.IsMatch(name, @"剩余|到期|官网|套餐|流量|群|通知|公告|防走失|客服|网址|订阅|重置|失联|备用网址|使用说明|Download", RegexOptions.IgnoreCase);
        }

        private static string Unquote(string s)
        {
            if (s == null) return "";
            s = s.Trim();
            if (s.Length >= 2 && ((s.StartsWith("'") && s.EndsWith("'")) || (s.StartsWith("\"") && s.EndsWith("\""))))
            {
                return s.Substring(1, s.Length - 2);
            }
            return s;
        }

        public static string LocateAppDir()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string stdDir = Path.Combine(appData, "io.github.clash-verge-rev.clash-verge-rev");
            if (Directory.Exists(stdDir) && File.Exists(Path.Combine(stdDir, "clash-verge.yaml")))
            {
                return stdDir;
            }
            try
            {
                Process[] procs = Process.GetProcessesByName("clash-verge");
                if (procs.Length > 0)
                {
                    string exePath = procs[0].MainModule.FileName;
                    string exeDir = Path.GetDirectoryName(exePath);
                    string portableDir = Path.Combine(exeDir, "data");
                    if (File.Exists(Path.Combine(portableDir, "clash-verge.yaml")))
                    {
                        return portableDir;
                    }
                }
            }
            catch { }
            return stdDir;
        }

        private static string ResolvePipeShortName(string configured)
        {
            string cfgBase = "";
            if (!string.IsNullOrWhiteSpace(configured))
            {
                int idx = configured.LastIndexOf('\\');
                cfgBase = idx >= 0 ? configured.Substring(idx + 1) : configured;
            }
            try
            {
                string[] allPipes = Directory.GetFiles(@"\\.\pipe\");
                List<string> mihomoPipes = new List<string>();
                foreach (string full in allPipes)
                {
                    string shortName = full.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase)
                        ? full.Substring(9)
                        : Path.GetFileName(full);
                    if (shortName.StartsWith("verge-mihomo", StringComparison.OrdinalIgnoreCase) ||
                        shortName.StartsWith("mihomo", StringComparison.OrdinalIgnoreCase))
                    {
                        mihomoPipes.Add(shortName);
                    }
                }

                if (!string.IsNullOrEmpty(cfgBase))
                {
                    foreach (string p in mihomoPipes)
                    {
                        if (string.Equals(p, cfgBase, StringComparison.OrdinalIgnoreCase)) return p;
                    }
                    Match m = Regex.Match(cfgBase, @"[0-9a-f]{32,}", RegexOptions.IgnoreCase);
                    if (m.Success)
                    {
                        foreach (string p in mihomoPipes)
                        {
                            if (p.IndexOf(m.Value, StringComparison.OrdinalIgnoreCase) >= 0) return p;
                        }
                    }
                }
                if (mihomoPipes.Count > 0) return mihomoPipes[0];
            }
            catch { }
            return cfgBase;
        }

        private static string DetectMainGroup(string yamlText)
        {
            Match pgMatch = Regex.Match(yamlText, @"^proxy-groups:\r?\n([\s\S]*?)(?=\r?\n[a-zA-Z0-9_-]+:)", RegexOptions.Multiline);
            if (pgMatch.Success)
            {
                string[] blocks = Regex.Split(pgMatch.Groups[1].Value, @"\r?\n(?=-\s+name:\s*)");
                foreach (string blk in blocks)
                {
                    Match nameM = Regex.Match(blk, @"^-\s+name:\s*(.+)$", RegexOptions.Multiline);
                    Match typeM = Regex.Match(blk, @"^\s+type:\s*(.+)$", RegexOptions.Multiline);
                    Match hiddenM = Regex.Match(blk, @"^\s+hidden:\s*true\s*$", RegexOptions.Multiline);
                    if (nameM.Success && typeM.Success && !hiddenM.Success)
                    {
                        string t = Unquote(typeM.Groups[1].Value);
                        if (string.Equals(t, "select", StringComparison.OrdinalIgnoreCase))
                        {
                            string name = Unquote(nameM.Groups[1].Value);
                            if (!IsInternalGroupName(name)) return name;
                        }
                    }
                }
            }
            Match matchRule = Regex.Match(yamlText, @"^\s*-\s*['""]?MATCH\s*,\s*([^'""\r\n]+)['""]?$", RegexOptions.Multiline);
            return matchRule.Success ? Unquote(matchRule.Groups[1].Value) : "节点选择";
        }

        public static CoreInfo ReadCoreInfo()
        {
            string appDir = LocateAppDir();
            string cfgPath = Path.Combine(appDir, "clash-verge.yaml");
            string profilesPath = Path.Combine(appDir, "profiles.yaml");
            if (!File.Exists(cfgPath))
            {
                throw new InvalidOperationException("未找到 Clash Verge 配置文件: " + cfgPath);
            }

            string yaml = File.ReadAllText(cfgPath, Encoding.UTF8);
            Match pipeM = Regex.Match(yaml, @"^external-controller-pipe:\s*(.+)$", RegexOptions.Multiline);
            Match secM = Regex.Match(yaml, @"^secret:\s*(.+)$", RegexOptions.Multiline);

            CoreInfo info = new CoreInfo();
            info.AppDir = appDir;
            info.CfgPath = cfgPath;
            info.ProfilesPath = profilesPath;
            info.PipeShortName = ResolvePipeShortName(pipeM.Success ? Unquote(pipeM.Groups[1].Value) : "");
            info.Secret = secM.Success ? Unquote(secM.Groups[1].Value) : "";
            info.MainGroup = DetectMainGroup(yaml);
            return info;
        }

        public static string ReadProfileName()
        {
            try
            {
                CoreInfo info = ReadCoreInfo();
                if (!File.Exists(info.ProfilesPath)) return "-";
                string t = File.ReadAllText(info.ProfilesPath, Encoding.UTF8);
                Match curM = Regex.Match(t, @"^current:\s*(.+)$", RegexOptions.Multiline);
                if (!curM.Success) return "-";
                string cur = Unquote(curM.Groups[1].Value);
                Match nameM = Regex.Match(t, @"- uid:\s*" + Regex.Escape(cur) + @"\s*\r?\n\s*type:\s*[^\r\n]*\r?\n\s*name:\s*(.+)", RegexOptions.Multiline);
                return nameM.Success ? Unquote(nameM.Groups[1].Value) : cur;
            }
            catch
            {
                return "-";
            }
        }

        public static byte[] Dechunk(byte[] buf, int startOffset)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                int i = startOffset;
                while (i < buf.Length)
                {
                    int nl = FindCrLf(buf, i);
                    if (nl < 0) break;
                    string hexLine = Encoding.ASCII.GetString(buf, i, nl - i).Trim();
                    int semi = hexLine.IndexOf(';');
                    if (semi >= 0) hexLine = hexLine.Substring(0, semi).Trim();
                    int size;
                    if (!int.TryParse(hexLine, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out size) || size <= 0)
                    {
                        break;
                    }
                    int dataStart = nl + 2;
                    int copyLen = Math.Min(size, buf.Length - dataStart);
                    if (copyLen > 0) ms.Write(buf, dataStart, copyLen);
                    i = dataStart + size + 2;
                }
                return ms.ToArray();
            }
        }

        public static int FindHeaderEnd(byte[] buf, int len)
        {
            for (int i = 0; i <= len - 4; i++)
            {
                if (buf[i] == 13 && buf[i + 1] == 10 && buf[i + 2] == 13 && buf[i + 3] == 10)
                {
                    return i;
                }
            }
            return -1;
        }

        private static int FindCrLf(byte[] buf, int start)
        {
            for (int i = start; i <= buf.Length - 2; i++)
            {
                if (buf[i] == 13 && buf[i + 1] == 10) return i;
            }
            return -1;
        }

        private static void ParseHttpResponseBytes(byte[] raw, out int statusCode, out string bodyText)
        {
            statusCode = 0;
            bodyText = "";
            if (raw == null || raw.Length == 0) return;

            int sep = FindHeaderEnd(raw, raw.Length);
            if (sep < 0) return;

            string head = Encoding.ASCII.GetString(raw, 0, sep);
            Match m = Regex.Match(head, @"^HTTP/1\.[01]\s+(\d+)");
            if (m.Success) int.TryParse(m.Groups[1].Value, out statusCode);

            byte[] bodyBytes;
            if (Regex.IsMatch(head, @"Transfer-Encoding:\s*chunked", RegexOptions.IgnoreCase))
            {
                bodyBytes = Dechunk(raw, sep + 4);
            }
            else
            {
                int bodyLen = raw.Length - (sep + 4);
                bodyBytes = new byte[Math.Max(0, bodyLen)];
                if (bodyLen > 0) Buffer.BlockCopy(raw, sep + 4, bodyBytes, 0, bodyLen);
            }
            bodyText = Encoding.UTF8.GetString(bodyBytes);
        }

        public static Task<ApiResponse> ApiAsync(string method, string apiPath, object bodyObj = null)
        {
            return Task.Run(delegate
            {
                CoreInfo info = ReadCoreInfo();
                if (string.IsNullOrEmpty(info.PipeShortName))
                {
                    throw new InvalidOperationException("未检测到运行中的 Clash Mihomo 命名管道");
                }

                string payload = bodyObj != null ? CreateJson().Serialize(bodyObj) : "";
                byte[] payloadBytes = Encoding.UTF8.GetBytes(payload);

                StringBuilder reqSb = new StringBuilder();
                reqSb.AppendFormat("{0} {1} HTTP/1.1\r\n", method, apiPath);
                reqSb.Append("Host: localhost\r\n");
                reqSb.AppendFormat("Authorization: Bearer {0}\r\n", info.Secret);
                reqSb.Append("Accept: application/json\r\n");
                reqSb.Append("Connection: close\r\n");
                if (payloadBytes.Length > 0)
                {
                    reqSb.Append("Content-Type: application/json\r\n");
                    reqSb.AppendFormat("Content-Length: {0}\r\n", payloadBytes.Length);
                }
                reqSb.Append("\r\n");
                byte[] headBytes = Encoding.ASCII.GetBytes(reqSb.ToString());

                using (NamedPipeClientStream pipe = new NamedPipeClientStream(".", info.PipeShortName, PipeDirection.InOut, PipeOptions.None))
                {
                    pipe.Connect(3000);
                    pipe.Write(headBytes, 0, headBytes.Length);
                    if (payloadBytes.Length > 0)
                    {
                        pipe.Write(payloadBytes, 0, payloadBytes.Length);
                    }
                    pipe.Flush();

                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[8192];
                        int n;
                        while ((n = pipe.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, n);
                        }
                        int status;
                        string bodyStr;
                        ParseHttpResponseBytes(ms.ToArray(), out status, out bodyStr);
                        ApiResponse resp = new ApiResponse();
                        resp.Status = status;
                        resp.Raw = bodyStr;
                        resp.Body = ParseJsonObj(bodyStr);
                        return resp;
                    }
                }
            });
        }

        public static async Task<bool> CheckLocalPortOpenAsync(int port, int timeoutMs = 450)
        {
            try
            {
                using (TcpClient tcp = new TcpClient())
                {
                    Task connTask = tcp.ConnectAsync("127.0.0.1", port);
                    Task done = await Task.WhenAny(connTask, Task.Delay(timeoutMs)).ConfigureAwait(false);
                    return done == connTask && tcp.Connected;
                }
            }
            catch
            {
                return false;
            }
        }

        private static string BuildPatchedYaml(string yamlText)
        {
            string outYaml = yamlText;
            if (!Regex.IsMatch(outYaml, @"^\s*-\s*name:\s*['""]?nc-probe-1['""]?\s*$", RegexOptions.Multiline))
            {
                StringBuilder lb = new StringBuilder();
                foreach (ProbeWorkerDef w in ProbeWorkers)
                {
                    lb.AppendFormat("- name: {0}\n  type: mixed\n  port: {1}\n  listen: 127.0.0.1\n  proxy: {2}\n", w.Listener, w.Port, w.Group);
                }
                if (Regex.IsMatch(outYaml, @"^listeners:\s*\r?\n", RegexOptions.Multiline))
                {
                    outYaml = Regex.Replace(outYaml, @"^listeners:\s*\r?\n", "listeners:\n" + lb.ToString(), RegexOptions.Multiline);
                }
                else if (Regex.IsMatch(outYaml, @"^proxy-groups:\s*\r?\n", RegexOptions.Multiline))
                {
                    outYaml = Regex.Replace(outYaml, @"^proxy-groups:\s*\r?\n", "listeners:\n" + lb.ToString() + "proxy-groups:\n", RegexOptions.Multiline);
                }
                else
                {
                    outYaml += "\nlisteners:\n" + lb.ToString();
                }
            }

            if (!Regex.IsMatch(outYaml, @"^\s*-\s*name:\s*['""]?__NC_PROBE_1__['""]?\s*$", RegexOptions.Multiline))
            {
                StringBuilder gb = new StringBuilder();
                foreach (ProbeWorkerDef w in ProbeWorkers)
                {
                    gb.AppendFormat("- name: {0}\n  type: select\n  hidden: true\n  include-all: true\n", w.Group);
                }
                if (Regex.IsMatch(outYaml, @"^rules:\s*\r?\n", RegexOptions.Multiline))
                {
                    outYaml = Regex.Replace(outYaml, @"^rules:\s*\r?\n", gb.ToString() + "rules:\n", RegexOptions.Multiline);
                }
                else
                {
                    outYaml += "\n" + gb.ToString();
                }
            }

            if (!Regex.IsMatch(outYaml, @"^\s*-\s*['""]?IN-NAME,nc-probe-1,__NC_PROBE_1__['""]?\s*$", RegexOptions.Multiline))
            {
                StringBuilder rb = new StringBuilder();
                foreach (ProbeWorkerDef w in ProbeWorkers)
                {
                    rb.AppendFormat("- IN-NAME,{0},{1}\n", w.Listener, w.Group);
                }
                outYaml = Regex.Replace(outYaml, @"^rules:\s*\r?\n", "rules:\n" + rb.ToString(), RegexOptions.Multiline);
            }
            return outYaml;
        }

        public static async Task<List<ProbeWorkerDef>> EnsureProbeWorkersAsync()
        {
            ApiResponse pRes = await ApiAsync("GET", "/proxies").ConfigureAwait(false);
            Dictionary<string, object> proxies = GetDict(pRes.Body, "proxies") ?? new Dictionary<string, object>();

            List<ProbeWorkerDef> ready = new List<ProbeWorkerDef>();
            foreach (ProbeWorkerDef w in ProbeWorkers)
            {
                if (proxies.ContainsKey(w.Group) && await CheckLocalPortOpenAsync(w.Port).ConfigureAwait(false))
                {
                    ready.Add(w);
                }
            }
            if (ready.Count > 0) return ready;

            // 若朋友电脑尚未刷新订阅，动态在内存中注入隐藏探针通道，并快照恢复原全部可见组选中项
            List<KeyValuePair<string, string>> savedSelections = new List<KeyValuePair<string, string>>();
            foreach (KeyValuePair<string, object> kv in proxies)
            {
                Dictionary<string, object> gObj = kv.Value as Dictionary<string, object>;
                if (gObj == null) continue;
                if (string.Equals(GetStr(gObj, "type"), "Selector", StringComparison.OrdinalIgnoreCase) &&
                    !GetBool(gObj, "hidden") && !IsInternalGroupName(kv.Key))
                {
                    string now = GetStr(gObj, "now");
                    if (!string.IsNullOrEmpty(now))
                    {
                        savedSelections.Add(new KeyValuePair<string, string>(kv.Key, now));
                    }
                }
            }

            CoreInfo info = ReadCoreInfo();
            string rawYaml = File.ReadAllText(info.CfgPath, Encoding.UTF8);
            string patched = BuildPatchedYaml(rawYaml);
            ApiResponse reloadRes = await ApiAsync("PUT", "/configs?force=true", new Dictionary<string, object> { { "payload", patched } }).ConfigureAwait(false);
            if (reloadRes.Status != 204 && reloadRes.Status != 200)
            {
                throw new InvalidOperationException("初始化独立探测通道失败 (HTTP " + reloadRes.Status + ")");
            }

            await Task.Delay(600).ConfigureAwait(false);
            ApiResponse pRes2 = await ApiAsync("GET", "/proxies").ConfigureAwait(false);
            Dictionary<string, object> proxies2 = GetDict(pRes2.Body, "proxies") ?? new Dictionary<string, object>();

            foreach (KeyValuePair<string, string> sel in savedSelections)
            {
                Dictionary<string, object> gObj = GetDict(proxies2, sel.Key);
                if (gObj != null && GetStr(gObj, "now") != sel.Value)
                {
                    await ApiAsync("PUT", "/proxies/" + Uri.EscapeDataString(sel.Key), new Dictionary<string, object> { { "name", sel.Value } }).ConfigureAwait(false);
                }
            }

            foreach (ProbeWorkerDef w in ProbeWorkers)
            {
                if (proxies2.ContainsKey(w.Group) && await CheckLocalPortOpenAsync(w.Port).ConfigureAwait(false))
                {
                    ready.Add(w);
                }
            }
            if (ready.Count == 0)
            {
                throw new InvalidOperationException("独立探测端口 (127.0.0.1:17891-17894) 未就绪，已拒绝切换主开关组以保护当前网络");
            }
            return ready;
        }

        private static bool IsHttpMessageComplete(byte[] buf, int totalLen)
        {
            int sep = FindHeaderEnd(buf, totalLen);
            if (sep < 0) return false;
            string head = Encoding.ASCII.GetString(buf, 0, sep);
            Match cl = Regex.Match(head, @"Content-Length:\s*(\d+)", RegexOptions.IgnoreCase);
            if (cl.Success)
            {
                int wantBody;
                if (int.TryParse(cl.Groups[1].Value, out wantBody))
                {
                    return (totalLen - (sep + 4)) >= wantBody;
                }
            }
            if (Regex.IsMatch(head, @"Transfer-Encoding:\s*chunked", RegexOptions.IgnoreCase) && totalLen >= sep + 9)
            {
                // Ends with 0\r\n\r\n
                if (buf[totalLen - 5] == (byte)'0' &&
                    buf[totalLen - 4] == 13 && buf[totalLen - 3] == 10 &&
                    buf[totalLen - 2] == 13 && buf[totalLen - 1] == 10)
                {
                    return true;
                }
            }
            if (Regex.IsMatch(head, @"Content-Type:\s*text/html", RegexOptions.IgnoreCase) && totalLen > sep + 512)
            {
                string tail = Encoding.ASCII.GetString(buf, Math.Max(sep + 4, totalLen - 256), Math.Min(256, totalLen - (sep + 4)));
                if (tail.IndexOf("</html>", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static async Task<byte[]> ReadStreamWithTimeoutAsync(Stream stream, int maxBytes, CancellationToken ct)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[8192];
                while (ms.Length < maxBytes && !ct.IsCancellationRequested)
                {
                    int n = await stream.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                    if (n <= 0) break;
                    ms.Write(buf, 0, n);
                    byte[] cur = ms.GetBuffer();
                    if (IsHttpMessageComplete(cur, (int)ms.Length)) break;
                }
                return ms.ToArray();
            }
        }

        /**
         * 1:1 复刻 language_server.exe：绝不使用系统 HTTP 代理，直接调用系统 DNS + 原生 TcpClient + SslStream，
         * 100% 穿透本机当前真实的 TUN 虚拟网卡与 Clash 实时规则。
         */
        public static async Task<HttpProbeResult> RawDirectRequestAsync(
            string url,
            string method = "GET",
            string jsonBody = null,
            int timeoutMs = 7500,
            bool traceKernel = false)
        {
            HttpProbeResult res = new HttpProbeResult();
            Stopwatch sw = Stopwatch.StartNew();
            Uri u = new Uri(url);
            int port = u.Port > 0 ? u.Port : (u.Scheme == "https" ? 443 : 80);

            using (CancellationTokenSource cts = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    Task<IPAddress[]> dnsTask = Dns.GetHostAddressesAsync(u.Host);
                    Task finishedDns = await Task.WhenAny(dnsTask, Task.Delay(timeoutMs, cts.Token)).ConfigureAwait(false);
                    if (finishedDns != dnsTask)
                    {
                        res.Error = "DNS解析超时";
                        res.ElapsedMs = sw.ElapsedMilliseconds;
                        return res;
                    }
                    IPAddress[] addrs = await dnsTask.ConfigureAwait(false);
                    IPAddress ipv4 = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addrs.FirstOrDefault();
                    if (ipv4 == null)
                    {
                        res.Error = "无可用IP";
                        res.ElapsedMs = sw.ElapsedMilliseconds;
                        return res;
                    }

                    using (TcpClient tcp = new TcpClient(ipv4.AddressFamily))
                    {
                        Task connTask = tcp.ConnectAsync(ipv4, port);
                        if (await Task.WhenAny(connTask, Task.Delay(timeoutMs, cts.Token)).ConfigureAwait(false) != connTask)
                        {
                            res.Error = "TCP连接超时";
                            res.ElapsedMs = sw.ElapsedMilliseconds;
                            return res;
                        }
                        await connTask.ConfigureAwait(false);

                        Stream workStream = tcp.GetStream();
                        if (string.Equals(u.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                        {
                            SslStream ssl = new SslStream(workStream, false);
                            Task authTask = ssl.AuthenticateAsClientAsync(u.Host);
                            if (await Task.WhenAny(authTask, Task.Delay(timeoutMs, cts.Token)).ConfigureAwait(false) != authTask)
                            {
                                res.Error = "TLS握手超时";
                                res.ElapsedMs = sw.ElapsedMilliseconds;
                                return res;
                            }
                            await authTask.ConfigureAwait(false);
                            workStream = ssl;
                        }

                        byte[] payloadBytes = string.IsNullOrEmpty(jsonBody) ? new byte[0] : Encoding.UTF8.GetBytes(jsonBody);
                        StringBuilder reqSb = new StringBuilder();
                        reqSb.AppendFormat("{0} {1} HTTP/1.1\r\n", method, u.PathAndQuery);
                        reqSb.AppendFormat("Host: {0}\r\n", u.Host);
                        reqSb.Append("User-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36\r\n");
                        reqSb.Append("Accept: application/json, text/html, */*\r\n");
                        reqSb.Append("Connection: close\r\n");
                        if (payloadBytes.Length > 0)
                        {
                            reqSb.Append("Content-Type: application/json\r\n");
                            reqSb.AppendFormat("Content-Length: {0}\r\n", payloadBytes.Length);
                        }
                        reqSb.Append("\r\n");

                        byte[] headBytes = Encoding.ASCII.GetBytes(reqSb.ToString());
                        await workStream.WriteAsync(headBytes, 0, headBytes.Length, cts.Token).ConfigureAwait(false);
                        if (payloadBytes.Length > 0)
                        {
                            await workStream.WriteAsync(payloadBytes, 0, payloadBytes.Length, cts.Token).ConfigureAwait(false);
                        }
                        await workStream.FlushAsync(cts.Token).ConfigureAwait(false);

                        if (traceKernel)
                        {
                            try
                            {
                                ApiResponse cRes = await ApiAsync("GET", "/connections").ConfigureAwait(false);
                                IEnumerable list = (cRes.Body != null && cRes.Body.ContainsKey("connections")) ? cRes.Body["connections"] as IEnumerable : null;
                                if (list != null)
                                {
                                    foreach (object item in list)
                                    {
                                        Dictionary<string, object> c = item as Dictionary<string, object>;
                                        Dictionary<string, object> meta = GetDict(c, "metadata");
                                        if (meta != null && (GetStr(meta, "host") == u.Host || GetStr(meta, "sniffHost") == u.Host))
                                        {
                                            res.KernelInboundType = GetStr(meta, "type");
                                            string r = GetStr(c, "rule");
                                            string rp = GetStr(c, "rulePayload");
                                            res.KernelRule = string.IsNullOrEmpty(rp) ? r : (r + ":" + rp);
                                            res.KernelChains = GetStrList(c, "chains");
                                        }
                                    }
                                }
                            }
                            catch { }
                        }

                        Task<byte[]> readTask = ReadStreamWithTimeoutAsync(workStream, 262144, cts.Token);
                        if (await Task.WhenAny(readTask, Task.Delay(timeoutMs, cts.Token)).ConfigureAwait(false) != readTask)
                        {
                            res.Error = "读取响应超时";
                            res.ElapsedMs = sw.ElapsedMilliseconds;
                            return res;
                        }

                        int code;
                        string body;
                        ParseHttpResponseBytes(await readTask.ConfigureAwait(false), out code, out body);
                        res.Code = code;
                        res.Body = body;
                        if (code == 0) res.Error = "无有效HTTP响应";
                    }
                }
                catch (Exception ex)
                {
                    Exception inner = ex.InnerException ?? ex;
                    res.Error = inner.Message;
                }
                res.ElapsedMs = sw.ElapsedMilliseconds;
                return res;
            }
        }

        /**
         * 指定通过本机代理端口 (如 7897 系统代理 或 17891-17894 独立隐藏探针端口) 发起 HTTP / HTTPS CONNECT 请求
         */
        public static async Task<HttpProbeResult> ProxyRequestAsync(
            string url,
            int proxyPort,
            string method = "GET",
            string jsonBody = null,
            int timeoutMs = 8000)
        {
            HttpProbeResult res = new HttpProbeResult();
            Stopwatch sw = Stopwatch.StartNew();
            Uri u = new Uri(url);
            int targetPort = u.Port > 0 ? u.Port : (u.Scheme == "https" ? 443 : 80);

            using (CancellationTokenSource cts = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    using (TcpClient tcp = new TcpClient())
                    {
                        Task connTask = tcp.ConnectAsync("127.0.0.1", proxyPort);
                        if (await Task.WhenAny(connTask, Task.Delay(timeoutMs, cts.Token)).ConfigureAwait(false) != connTask)
                        {
                            res.Error = "代理端口连接超时";
                            res.ElapsedMs = sw.ElapsedMilliseconds;
                            return res;
                        }
                        await connTask.ConfigureAwait(false);
                        NetworkStream netStream = tcp.GetStream();

                        if (string.Equals(u.Scheme, "http", StringComparison.OrdinalIgnoreCase))
                        {
                            string req = string.Format(
                                "{0} {1} HTTP/1.1\r\nHost: {2}\r\nUser-Agent: curl/8.5.0\r\nAccept: application/json\r\nConnection: close\r\nProxy-Connection: close\r\n\r\n",
                                method, url, u.Authority);
                            byte[] reqBytes = Encoding.ASCII.GetBytes(req);
                            await netStream.WriteAsync(reqBytes, 0, reqBytes.Length, cts.Token).ConfigureAwait(false);
                            await netStream.FlushAsync(cts.Token).ConfigureAwait(false);

                            Task<byte[]> readHttpTask = ReadStreamWithTimeoutAsync(netStream, 262144, cts.Token);
                            if (await Task.WhenAny(readHttpTask, Task.Delay(timeoutMs, cts.Token)).ConfigureAwait(false) != readHttpTask)
                            {
                                res.Error = "HTTP响应超时";
                                res.ElapsedMs = sw.ElapsedMilliseconds;
                                return res;
                            }
                            int hCode;
                            string hBody;
                            ParseHttpResponseBytes(await readHttpTask.ConfigureAwait(false), out hCode, out hBody);
                            res.Code = hCode;
                            res.Body = hBody;
                            if (hCode == 0) res.Error = "代理关闭连接";
                            res.ElapsedMs = sw.ElapsedMilliseconds;
                            return res;
                        }

                        // HTTPS CONNECT 隧道
                        string connectCmd = string.Format(
                            "CONNECT {0}:{1} HTTP/1.1\r\nHost: {0}:{1}\r\nProxy-Connection: close\r\n\r\n",
                            u.Host, targetPort);
                        byte[] cmdBytes = Encoding.ASCII.GetBytes(connectCmd);
                        await netStream.WriteAsync(cmdBytes, 0, cmdBytes.Length, cts.Token).ConfigureAwait(false);

                        byte[] connBuf = new byte[2048];
                        int connRead = 0;
                        int headerEnd = -1;
                        while (connRead < connBuf.Length && headerEnd < 0)
                        {
                            Task<int> rTask = netStream.ReadAsync(connBuf, connRead, connBuf.Length - connRead, cts.Token);
                            if (await Task.WhenAny(rTask, Task.Delay(timeoutMs, cts.Token)).ConfigureAwait(false) != rTask)
                            {
                                res.Error = "CONNECT隧道超时";
                                res.ElapsedMs = sw.ElapsedMilliseconds;
                                return res;
                            }
                            int n = await rTask.ConfigureAwait(false);
                            if (n <= 0) break;
                            connRead += n;
                            headerEnd = FindHeaderEnd(connBuf, connRead);
                        }

                        string connectHead = headerEnd >= 0 ? Encoding.ASCII.GetString(connBuf, 0, headerEnd) : "";
                        Match cm = Regex.Match(connectHead, @"^HTTP/1\.[01]\s+(\d+)");
                        int cStatus = cm.Success ? int.Parse(cm.Groups[1].Value) : 0;
                        if (cStatus != 200)
                        {
                            res.Code = cStatus;
                            res.Error = cStatus > 0 ? ("CONNECT_" + cStatus) : "节点不可达";
                            res.ElapsedMs = sw.ElapsedMilliseconds;
                            return res;
                        }

                        SslStream ssl = new SslStream(netStream, false);
                        Task authTask = ssl.AuthenticateAsClientAsync(u.Host);
                        if (await Task.WhenAny(authTask, Task.Delay(timeoutMs, cts.Token)).ConfigureAwait(false) != authTask)
                        {
                            res.Error = "节点TLS握手超时";
                            res.ElapsedMs = sw.ElapsedMilliseconds;
                            return res;
                        }
                        await authTask.ConfigureAwait(false);

                        byte[] payloadBytes = string.IsNullOrEmpty(jsonBody) ? new byte[0] : Encoding.UTF8.GetBytes(jsonBody);
                        StringBuilder httpsReq = new StringBuilder();
                        httpsReq.AppendFormat("{0} {1} HTTP/1.1\r\n", method, u.PathAndQuery);
                        httpsReq.AppendFormat("Host: {0}\r\n", u.Host);
                        httpsReq.Append("User-Agent: curl/8.5.0\r\n");
                        httpsReq.Append("Accept: application/json, */*\r\n");
                        httpsReq.Append("Connection: close\r\n");
                        if (payloadBytes.Length > 0)
                        {
                            httpsReq.Append("Content-Type: application/json\r\n");
                            httpsReq.AppendFormat("Content-Length: {0}\r\n", payloadBytes.Length);
                        }
                        httpsReq.Append("\r\n");

                        byte[] reqHeadBytes = Encoding.ASCII.GetBytes(httpsReq.ToString());
                        await ssl.WriteAsync(reqHeadBytes, 0, reqHeadBytes.Length, cts.Token).ConfigureAwait(false);
                        if (payloadBytes.Length > 0)
                        {
                            await ssl.WriteAsync(payloadBytes, 0, payloadBytes.Length, cts.Token).ConfigureAwait(false);
                        }
                        await ssl.FlushAsync(cts.Token).ConfigureAwait(false);

                        Task<byte[]> readTlsTask = ReadStreamWithTimeoutAsync(ssl, 262144, cts.Token);
                        if (await Task.WhenAny(readTlsTask, Task.Delay(timeoutMs, cts.Token)).ConfigureAwait(false) != readTlsTask)
                        {
                            res.Error = "读取HTTPS响应超时";
                            res.ElapsedMs = sw.ElapsedMilliseconds;
                            return res;
                        }

                        int status;
                        string bodyStr;
                        ParseHttpResponseBytes(await readTlsTask.ConfigureAwait(false), out status, out bodyStr);
                        res.Code = status;
                        res.Body = bodyStr;
                        if (status == 0) res.Error = "无有效响应";
                    }
                }
                catch (Exception ex)
                {
                    Exception inner = ex.InnerException ?? ex;
                    res.Error = inner.Message;
                }
                res.ElapsedMs = sw.ElapsedMilliseconds;
                return res;
            }
        }
    }
}
