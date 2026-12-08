using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ClashAgDoctor
{
    public class AgCheckItem
    {
        public string Name;
        public bool Ok;
        public bool Warn;
        public string Detail;
    }

    public class AgLiveReport
    {
        public bool Ok;
        public bool AntigravityOk;
        public bool OpenAiOk;
        public string Level; // "ok", "warn", "bad"
        public string CheckedAt;
        public string Mode;
        public bool TunEnabled;
        public string MainGroup;
        public string ActiveNode;
        public string ExitIp;
        public string GoogleCountry;
        public string IpsbCountry;
        public string Summary;
        public List<string> Reasons;
        public List<AgCheckItem> Checks;

        public AgLiveReport()
        {
            Reasons = new List<string>();
            Checks = new List<AgCheckItem>();
        }
    }

    public class AgFixResult
    {
        public bool Ok;
        public List<string> Actions;
        public AgLiveReport Report;

        public AgFixResult()
        {
            Actions = new List<string>();
        }
    }

    public class LanguageServerConnItem
    {
        public string Id;
        public string Process;
        public string Host;
        public string OutboundNode;
        public string ChainText;
        public string AgeText;
        public bool IsStale;
    }

    public class LanguageServerStatus
    {
        public string CheckedAt;
        public string ActiveNode;
        public int TotalCount;
        public int StaleCount;
        public string Level; // "ok", "bad"
        public string Summary;
        public string DetailLine;
        public List<LanguageServerConnItem> Connections;

        public LanguageServerStatus()
        {
            Connections = new List<LanguageServerConnItem>();
        }
    }

    public class NodeScanRow
    {
        public int Index;
        public string Node;
        public string Ip;
        public string IpApi;
        public string IpSb;
        public string IpInfo;
        public string ThirdSrc;
        public string Agree; // "YES", "NO", "PARTIAL", "NO-DATA", ""
        public string City;
        public string Isp;
        public string Error;
    }

    public static class AgDoctorAndScanner
    {
        private static readonly HashSet<string> BlockedRegions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CN", "HK", "MO", "RU", "BY", "IR", "KP", "SY", "CU"
        };

        private static bool IsHkMoCnRuNode(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            return Regex.IsMatch(name, @"香港|\bHK\b|HKT|HKG|Hong\s*Kong|澳门|\bMO\b|Macau|中国|大陆|\bCN\b|俄罗斯|\bRU\b|Russia", RegexOptions.IgnoreCase);
        }

        private static bool IsJpNode(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            return Regex.IsMatch(name, @"日本|\bJP\b|Japan|Tokyo|Osaka|东京|大阪", RegexOptions.IgnoreCase);
        }

        private static bool IsRegionDenied(int code, string body)
        {
            if (code < 400 || code >= 500 || string.IsNullOrWhiteSpace(body)) return false;
            const string pattern = @"(?:location|country|region)\s+(?:is\s+)?(?:not\s+supported|unsupported|not\s+allowed)|not\s+available\s+in\s+(?:your|this)\s+(?:location|country|region)|(?:unsupported|blocked)[_\s-]+(?:location|country|region)|(?:location|country|region)[_\s-]+not[_\s-]+supported";
            return Regex.IsMatch(body, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static bool IsCloudCodeReachable(int code, string body)
        {
            if (IsRegionDenied(code, body)) return false;
            if (code == 401 || code == 200 || code == 400) return true;
            if (code == 403 && !Regex.IsMatch(body ?? "", @"location|country|region", RegexOptions.IgnoreCase)) return true;
            return false;
        }

        private static bool IsOpenAiHealthy(int code, string body)
        {
            if (code == 401 || code == 200 || code == 301 || code == 302 || code == 400) return true;
            if (code == 403 && !Regex.IsMatch(body ?? "", @"unsupported_country|country_not_supported|region_not_supported", RegexOptions.IgnoreCase))
            {
                return true;
            }
            return false;
        }

        private static void ParseGoogleSwGeo(string rawBody, out string country, out string ip)
        {
            country = "";
            ip = "";
            if (string.IsNullOrEmpty(rawBody)) return;
            Match m = Regex.Match(rawBody, @"\[""[a-z]{2}(?:-[A-Za-z0-9]+)?"",""([A-Z]{2})"",null,""([0-9a-fA-F.:]+)""");
            if (m.Success)
            {
                country = m.Groups[1].Value.ToUpperInvariant();
                ip = m.Groups[2].Value;
            }
        }

        private static async Task<Tuple<bool, string, long>> LookupIpv4Async(string host, int timeoutMs = 3500)
        {
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                Task<IPAddress[]> t = Dns.GetHostAddressesAsync(host);
                if (await Task.WhenAny(t, Task.Delay(timeoutMs)).ConfigureAwait(false) != t)
                {
                    return Tuple.Create(false, "解析超时", sw.ElapsedMilliseconds);
                }
                IPAddress[] addrs = await t.ConfigureAwait(false);
                IPAddress v4 = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (v4 == null) return Tuple.Create(false, "无IPv4结果", sw.ElapsedMilliseconds);
                return Tuple.Create(true, v4.ToString(), sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                Exception inner = ex.InnerException ?? ex;
                return Tuple.Create(false, inner.Message, sw.ElapsedMilliseconds);
            }
        }

        private static bool FlushWindowsDns()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("ipconfig", "/flushdns");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                using (Process p = Process.Start(psi))
                {
                    p.WaitForExit(3500);
                    return p.ExitCode == 0;
                }
            }
            catch
            {
                return false;
            }
        }

        public static async Task<AgLiveReport> TestAntigravityLiveAsync()
        {
            AgLiveReport rep = new AgLiveReport();
            rep.CheckedAt = DateTime.Now.ToString("HH:mm:ss");

            CoreInfo info;
            Dictionary<string, object> cfg;
            Dictionary<string, object> proxies;
            try
            {
                info = MihomoClient.ReadCoreInfo();
                Task<ApiResponse> cfgTask = MihomoClient.ApiAsync("GET", "/configs");
                Task<ApiResponse> pTask = MihomoClient.ApiAsync("GET", "/proxies");
                await Task.WhenAll(cfgTask, pTask).ConfigureAwait(false);
                cfg = cfgTask.Result.Body ?? new Dictionary<string, object>();
                proxies = MihomoClient.GetDict(pTask.Result.Body, "proxies") ?? new Dictionary<string, object>();
            }
            catch (Exception ex)
            {
                rep.Ok = false;
                rep.Level = "bad";
                rep.Summary = "无法连接 Clash 内核，请确认 Clash Verge 已打开运行 (" + ex.Message + ")";
                rep.Reasons.Add(rep.Summary);
                return rep;
            }

            string mode = MihomoClient.GetStr(cfg, "mode").ToLowerInvariant();
            if (string.IsNullOrEmpty(mode)) mode = "rule";
            Dictionary<string, object> tunDict = MihomoClient.GetDict(cfg, "tun");
            bool tunEnabled = MihomoClient.GetBool(tunDict, "enable");

            int mixedPort = 7897;
            int.TryParse(MihomoClient.GetStr(cfg, "mixed-port"), out mixedPort);
            if (mixedPort <= 0) mixedPort = 7897;

            Dictionary<string, object> dnsDict = MihomoClient.GetDict(cfg, "dns");
            string enhancedMode = MihomoClient.GetStr(dnsDict, "enhanced-mode").ToLowerInvariant();

            string mainGroup = string.IsNullOrEmpty(info.MainGroup) ? "节点选择" : info.MainGroup;
            string activeNode = "";
            if (mode == "global")
            {
                activeNode = MihomoClient.GetStr(MihomoClient.GetDict(proxies, "GLOBAL"), "now");
            }
            else
            {
                activeNode = MihomoClient.GetStr(MihomoClient.GetDict(proxies, mainGroup), "now");
            }

            // 1. 系统原生 DNS 解析校验
            Task<Tuple<bool, string, long>> dns1Task = LookupIpv4Async("daily-cloudcode-pa.googleapis.com");
            Task<Tuple<bool, string, long>> dns2Task = LookupIpv4Async("aicode.googleapis.com");
            await Task.WhenAll(dns1Task, dns2Task).ConfigureAwait(false);
            Tuple<bool, string, long> dns1 = dns1Task.Result;
            Tuple<bool, string, long> dns2 = dns2Task.Result;

            bool expectFakeIp = (enhancedMode == "fake-ip") && tunEnabled;
            Func<string, bool> isFakeIp = ip => ip != null && (ip.StartsWith("198.18.") || ip.StartsWith("198.19."));
            bool dnsOk = dns1.Item1 && dns2.Item1 && (!expectFakeIp || (isFakeIp(dns1.Item2) && isFakeIp(dns2.Item2)));

            // 2. 使用无账号凭据的请求探测系统链路和本地代理端口。
            string ccJson = "{\"metadata\":{\"pluginType\":\"GEMINI\"}}";
            Task<HttpProbeResult> ccTunTask = MihomoClient.RawDirectRequestAsync(
                "https://daily-cloudcode-pa.googleapis.com/v1internal:loadCodeAssist", "POST", ccJson, 7500, true);
            Task<HttpProbeResult> aiTunTask = MihomoClient.RawDirectRequestAsync(
                "https://aicode.googleapis.com/", "GET", null, 7500, false);
            Task<HttpProbeResult> ccSysTask = MihomoClient.ProxyRequestAsync(
                "https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist", mixedPort, "POST", ccJson, 7000);
            Task<HttpProbeResult> ytTask = MihomoClient.RawDirectRequestAsync(
                "https://www.youtube.com/sw.js_data", "GET", null, 6500, false);
            Task<HttpProbeResult> sbTask = MihomoClient.RawDirectRequestAsync(
                "https://api.ip.sb/geoip", "GET", null, 6500, false);
            Task<HttpProbeResult> gptTunTask = MihomoClient.RawDirectRequestAsync(
                "https://chatgpt.com/backend-api/me", "GET", null, 6500, false);
            Task<HttpProbeResult> oaiCdnTask = MihomoClient.RawDirectRequestAsync(
                "https://cdn.oaistatic.com/", "GET", null, 6500, false);

            await Task.WhenAll(ccTunTask, aiTunTask, ccSysTask, ytTask, sbTask, gptTunTask, oaiCdnTask).ConfigureAwait(false);

            HttpProbeResult ccTun = ccTunTask.Result;
            HttpProbeResult aiTun = aiTunTask.Result;
            HttpProbeResult ccSys = ccSysTask.Result;
            HttpProbeResult ytRes = ytTask.Result;
            HttpProbeResult sbRes = sbTask.Result;
            HttpProbeResult gptTun = gptTunTask.Result;
            HttpProbeResult oaiCdn = oaiCdnTask.Result;

            string googleCountry = "";
            string googleIp = "";
            if (ytRes.Code == 200) ParseGoogleSwGeo(ytRes.Body, out googleCountry, out googleIp);

            Dictionary<string, object> sbJson = sbRes.Code == 200 ? MihomoClient.ParseJsonObj(sbRes.Body) : null;
            string ipsbCountry = MihomoClient.GetStr(sbJson, "country_code").ToUpperInvariant();
            if (ipsbCountry.Length > 2) ipsbCountry = ipsbCountry.Substring(0, 2);
            string exitIp = MihomoClient.GetStr(sbJson, "ip");
            if (string.IsNullOrEmpty(exitIp)) exitIp = googleIp;

            bool ccTunDenied = IsRegionDenied(ccTun.Code, ccTun.Body);
            bool aiTunDenied = IsRegionDenied(aiTun.Code, aiTun.Body);
            bool ccSysDenied = IsRegionDenied(ccSys.Code, ccSys.Body);
            bool ccTunOk = IsCloudCodeReachable(ccTun.Code, ccTun.Body);
            bool aiTunOk = aiTun.Code > 0 && aiTun.Code < 500 && !aiTunDenied;
            bool tunInboundOk = string.IsNullOrEmpty(ccTun.KernelInboundType) ||
                                ccTun.KernelInboundType.IndexOf("tun", StringComparison.OrdinalIgnoreCase) >= 0;
            bool tunEngineOk = ccTunOk && aiTunOk && tunEnabled && mode != "direct";
            bool sysProxyOk = IsCloudCodeReachable(ccSys.Code, ccSys.Body) && mode != "direct";
            bool openAiApiOk = IsOpenAiHealthy(gptTun.Code, gptTun.Body);
            bool openAiCdnOk = oaiCdn.Code > 0 && oaiCdn.Code < 500;
            bool openAiOk = openAiApiOk && openAiCdnOk && tunEnabled && mode != "direct";

            bool googleBlocked = !string.IsNullOrEmpty(googleCountry) && BlockedRegions.Contains(googleCountry);
            bool ipsbBlocked = !string.IsNullOrEmpty(ipsbCountry) && BlockedRegions.Contains(ipsbCountry);
            bool regionMissing = string.IsNullOrEmpty(googleCountry) && string.IsNullOrEmpty(ipsbCountry);
            bool regionWarning = googleBlocked || ipsbBlocked || regionMissing;

            string tunDenial = ccTunDenied ? "Cloud Code HTTP " + ccTun.Code :
                               aiTunDenied ? "AI Code HTTP " + aiTun.Code : "";
            string proxyDenial = ccSysDenied ? "Cloud Code HTTP " + ccSys.Code : "";
            if (tunDenial.Length > 0 || proxyDenial.Length > 0)
            {
                rep.Reasons.Add("Google API 返回地区不受支持（" +
                    string.Join(" / ", new[] { tunDenial.Length > 0 ? "系统链路 " + tunDenial : "",
                        proxyDenial.Length > 0 ? "代理端口 " + proxyDenial : "" }.Where(s => s.Length > 0).ToArray()) + "）");
            }
            if (mode == "direct") rep.Reasons.Add("Clash 当前处于「直连 (Direct)」模式，代理未介入");
            if (!tunEnabled) rep.Reasons.Add("TUN 虚拟网卡未开启，反重力与桌面 AI 客户端无法走虚拟网卡隧道");
            if (!dnsOk)
            {
                rep.Reasons.Add((!dns1.Item1 || !dns2.Item1)
                    ? ("系统 DNS 解析失败 (" + dns1.Item2 + ")")
                    : ("系统 DNS 未命中 Fake-IP (" + dns1.Item2 + ")，残留了旧缓存或污染记录"));
            }
            if ((!ccTunOk || !aiTunOk) && tunDenial.Length == 0)
            {
                rep.Reasons.Add(string.Format("反重力底层模型通道连接失败 (cloudcode: {0}, aicode: {1})",
                    ccTun.Code > 0 ? ccTun.Code.ToString() : ccTun.Error,
                    aiTun.Code > 0 ? aiTun.Code.ToString() : aiTun.Error));
            }
            if (!sysProxyOk && proxyDenial.Length == 0)
            {
                rep.Reasons.Add(string.Format("系统代理端口 (127.0.0.1:{0}) 隧道不通 ({1})",
                    mixedPort, ccSys.Code > 0 ? ccSys.Code.ToString() : ccSys.Error));
            }
            if (!openAiOk && mode != "direct" && tunEnabled)
            {
                string oaiErr = !openAiApiOk
                    ? (gptTun.Code > 0 ? ("API HTTP " + gptTun.Code) : ("API " + gptTun.Error))
                    : (oaiCdn.Code > 0 ? ("静态资源 HTTP " + oaiCdn.Code) : ("静态资源 " + oaiCdn.Error));
                rep.Reasons.Add(string.Format("当前节点「{0}」无法接通 ChatGPT/OpenAI 客户端 ({1})",
                    string.IsNullOrEmpty(activeNode) ? "-" : activeNode, oaiErr));
            }
            if (googleBlocked) rep.Reasons.Add("YouTube 出口查询命中地区风险标记「" + googleCountry + "」");
            else if (string.IsNullOrEmpty(googleCountry) && ipsbBlocked) rep.Reasons.Add("ip.sb 出口查询命中地区风险标记「" + ipsbCountry + "」");
            else if (string.IsNullOrEmpty(googleCountry) && string.IsNullOrEmpty(ipsbCountry)) rep.Reasons.Add("无法获取境外出口地区判定");

            bool agHardOk = mode != "direct" && tunEnabled && dnsOk && tunEngineOk && sysProxyOk && !googleBlocked;
            rep.AntigravityOk = agHardOk;
            rep.OpenAiOk = openAiOk;
            rep.Ok = agHardOk;
            rep.Level = !agHardOk ? "bad" : ((!openAiOk || regionWarning) ? "warn" : "ok");
            rep.Mode = mode;
            rep.TunEnabled = tunEnabled;
            rep.MainGroup = mainGroup;
            rep.ActiveNode = activeNode;
            rep.ExitIp = exitIp;
            rep.GoogleCountry = googleCountry;
            rep.IpsbCountry = ipsbCountry;

            if (agHardOk)
            {
                rep.Summary = string.Format("「{0}」反重力接口可达，账号内模型对话待验证。", activeNode);
                if (!openAiOk) rep.Summary += "ChatGPT 连通性探测未通过。";
                if (regionMissing) rep.Summary += "未查到出口地区。";
                else if (regionWarning) rep.Summary += "出口地区查询有风险提示。";
            }
            else
            {
                rep.Summary = "探测未通过：" + (rep.Reasons.Count > 0 ? rep.Reasons[0] : "当前网络探测异常，请查看下方结果");
            }

            string chainDesc;
            if (ccTun.KernelChains != null && ccTun.KernelChains.Count > 0)
            {
                List<string> rev = new List<string>(ccTun.KernelChains);
                rev.Reverse();
                chainDesc = (string.IsNullOrEmpty(ccTun.KernelInboundType) ? "Tun" : ccTun.KernelInboundType) + " → " + string.Join(" → ", rev.ToArray());
            }
            else
            {
                chainDesc = tunEnabled ? ("TUN → " + activeNode) : "未走 TUN";
            }

            rep.Checks.Add(new AgCheckItem
            {
                Name = "1. 内核模式与虚拟网卡",
                Ok = mode != "direct" && tunEnabled,
                Detail = string.Format("{0} 模式 · TUN {1} · 当前节点：{2}", mode.ToUpperInvariant(), tunEnabled ? "已开启" : "未开启", string.IsNullOrEmpty(activeNode) ? "-" : activeNode)
            });
            rep.Checks.Add(new AgCheckItem
            {
                Name = "2. 系统原生 DNS 劫持",
                Ok = dnsOk,
                Detail = dnsOk
                    ? string.Format("正常命中 Fake-IP ({0} / {1} · {2}ms)", dns1.Item2, dns2.Item2, dns1.Item3)
                    : string.Format("异常 ({0} / {1})", dns1.Item2, dns2.Item2)
            });
            rep.Checks.Add(new AgCheckItem
            {
                Name = "3. 反重力接口（系统链路）",
                Ok = tunEngineOk && tunInboundOk,
                Detail = tunDenial.Length > 0 ? "地区不受支持（" + tunDenial + "）" : (ccTunOk && aiTunOk)
                    ? string.Format("接口响应 ({0} · Cloud Code HTTP {1} / AI Code HTTP {2})", chainDesc, ccTun.Code, aiTun.Code)
                    : string.Format("失败 (cloudcode: {0} / aicode: {1})", ccTun.Code > 0 ? ccTun.Code.ToString() : ccTun.Error, aiTun.Code > 0 ? aiTun.Code.ToString() : aiTun.Error)
            });
            rep.Checks.Add(new AgCheckItem
            {
                Name = "4. 反重力接口（本地代理端口）",
                Ok = sysProxyOk,
                Detail = proxyDenial.Length > 0 ? "地区不受支持（" + proxyDenial + "）" : sysProxyOk
                    ? string.Format("接口响应 (127.0.0.1:{0} CONNECT → HTTP {1} · {2}ms)", mixedPort, ccSys.Code, ccSys.ElapsedMs)
                    : string.Format("失败 (127.0.0.1:{0} → {1})", mixedPort, ccSys.Code > 0 ? ccSys.Code.ToString() : ccSys.Error)
            });
            rep.Checks.Add(new AgCheckItem
            {
                Name = "5. 出口地区查询（供参考）",
                Ok = !googleBlocked && !regionWarning,
                Warn = !googleBlocked && regionWarning,
                Detail = !string.IsNullOrEmpty(exitIp)
                    ? string.Format("出口 {0} · YouTube: {1} · ip.sb: {2} {3}",
                        exitIp,
                        string.IsNullOrEmpty(googleCountry) ? "?" : googleCountry,
                        string.IsNullOrEmpty(ipsbCountry) ? "?" : ipsbCountry,
                        googleBlocked ? "[YouTube 判禁区/易锁区]" : (ipsbBlocked ? "[命中地区风险标记]" : ""))
                    : "无法获取境外出口 IP"
            });
            rep.Checks.Add(new AgCheckItem
            {
                Name = "6. ChatGPT / OpenAI 接口探测",
                Ok = openAiOk,
                Detail = openAiOk
                    ? string.Format("畅通 (API HTTP {0} · {1}ms / 静态资源 {2}ms)", gptTun.Code, gptTun.ElapsedMs, oaiCdn.ElapsedMs)
                    : string.Format("失败 (API: {0} / 静态资源: {1})",
                        gptTun.Code > 0 ? ("HTTP " + gptTun.Code) : gptTun.Error,
                        oaiCdn.Code > 0 ? ("HTTP " + oaiCdn.Code) : oaiCdn.Error)
            });

            return rep;
        }

        private static double ScoreCandidateOrder(string nodeName)
        {
            double score = 100;
            if (IsJpNode(nodeName)) score = 300;
            else if (Regex.IsMatch(nodeName, @"新加坡|\bSG\b|Singapore", RegexOptions.IgnoreCase)) score = 260;
            else if (Regex.IsMatch(nodeName, @"美国|\bUS\b|America|Los\s*Angeles|San\s*Jose|Seattle", RegexOptions.IgnoreCase)) score = 240;
            else if (Regex.IsMatch(nodeName, @"韩国|\bKR\b|Korea|台湾|\bTW\b|Taiwan", RegexOptions.IgnoreCase)) score = 200;

            // 仅作为同地区内部的微调加权，绝不允许其他地区的 AI 标签压过日本节点
            if (Regex.IsMatch(nodeName, @"\bAI\b|GPT|OpenAI|家宽", RegexOptions.IgnoreCase))
            {
                score += 5;
            }

            Match m = Regex.Match(nodeName, @"[xX×]\s*(\d+(?:\.\d+)?)|(\d+(?:\.\d+)?)\s*倍");
            if (m.Success)
            {
                string val = !string.IsNullOrEmpty(m.Groups[1].Value) ? m.Groups[1].Value : m.Groups[2].Value;
                double mult;
                if (double.TryParse(val, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out mult))
                {
                    score -= mult * 15.0;
                }
            }
            return score;
        }

        private class CandidateProbeHit
        {
            public string Node;
            public long Ms;
            public string Country;
            public bool ExactMatch;
        }

        private static async Task<CandidateProbeHit> ProbeCandidateForAgAsync(ProbeWorkerDef worker, string node, bool requireOpenAi = true)
        {
            ApiResponse sw = await MihomoClient.ApiAsync("PUT", "/proxies/" + Uri.EscapeDataString(worker.Group),
                new Dictionary<string, object> { { "name", node } }).ConfigureAwait(false);
            if (sw.Status != 204) return null;
            await Task.Delay(40).ConfigureAwait(false);

            string ccJson = "{\"metadata\":{\"pluginType\":\"GEMINI\"}}";
            Task<HttpProbeResult> ccTask = MihomoClient.ProxyRequestAsync(
                "https://daily-cloudcode-pa.googleapis.com/v1internal:loadCodeAssist", worker.Port, "POST", ccJson, 5500);
            Task<HttpProbeResult> ytTask = MihomoClient.ProxyRequestAsync(
                "https://www.youtube.com/sw.js_data", worker.Port, "GET", null, 5500);
            Task<HttpProbeResult> sbTask = MihomoClient.ProxyRequestAsync(
                "https://api.ip.sb/geoip", worker.Port, "GET", null, 5500);
            Task<HttpProbeResult> gptTask = requireOpenAi
                ? MihomoClient.ProxyRequestAsync("https://chatgpt.com/backend-api/me", worker.Port, "GET", null, 5000)
                : Task.FromResult(new HttpProbeResult { Code = 401 });
            Task<HttpProbeResult> oaiCdnTask = requireOpenAi
                ? MihomoClient.ProxyRequestAsync("https://cdn.oaistatic.com/", worker.Port, "GET", null, 5000)
                : Task.FromResult(new HttpProbeResult { Code = 404 });
            await Task.WhenAll(ccTask, ytTask, sbTask, gptTask, oaiCdnTask).ConfigureAwait(false);

            if (!IsCloudCodeReachable(ccTask.Result.Code, ccTask.Result.Body)) return null;
            if (requireOpenAi)
            {
                if (!IsOpenAiHealthy(gptTask.Result.Code, gptTask.Result.Body)) return null;
                if (oaiCdnTask.Result.Code <= 0 || oaiCdnTask.Result.Code >= 500) return null;
            }

            string gCountry, gIp;
            ParseGoogleSwGeo(ytTask.Result.Code == 200 ? ytTask.Result.Body : "", out gCountry, out gIp);
            Dictionary<string, object> sbObj = sbTask.Result.Code == 200 ? MihomoClient.ParseJsonObj(sbTask.Result.Body) : null;
            string sbCountry = MihomoClient.GetStr(sbObj, "country_code").ToUpperInvariant();
            if (sbCountry.Length > 2) sbCountry = sbCountry.Substring(0, 2);

            if (string.IsNullOrEmpty(gCountry) || BlockedRegions.Contains(gCountry)) return null;
            if (string.IsNullOrEmpty(sbCountry) || BlockedRegions.Contains(sbCountry)) return null;

            return new CandidateProbeHit
            {
                Node = node,
                Ms = ccTask.Result.ElapsedMs + (requireOpenAi ? (gptTask.Result.ElapsedMs / 2) : 0),
                Country = gCountry,
                ExactMatch = (gCountry == sbCountry)
            };
        }

        public static async Task<AgFixResult> FixAntigravityLiveAsync(bool preserveActiveAg = false, bool jpOnly = true)
        {
            AgFixResult res = new AgFixResult();
            CoreInfo info = MihomoClient.ReadCoreInfo();
            string mainGroup = string.IsNullOrEmpty(info.MainGroup) ? "节点选择" : info.MainGroup;

            ApiResponse cfgRes = await MihomoClient.ApiAsync("GET", "/configs").ConfigureAwait(false);
            Dictionary<string, object> cfg = cfgRes.Body ?? new Dictionary<string, object>();

            Dictionary<string, object> patch = new Dictionary<string, object>();
            string curMode = MihomoClient.GetStr(cfg, "mode").ToLowerInvariant();
            if (curMode == "direct")
            {
                patch["mode"] = "rule";
                curMode = "rule";
                res.Actions.Add("将运行模式从「直连」恢复为「规则」模式");
            }

            Dictionary<string, object> tunDict = MihomoClient.GetDict(cfg, "tun");
            if (!MihomoClient.GetBool(tunDict, "enable"))
            {
                patch["tun"] = new Dictionary<string, object> { { "enable", true } };
                res.Actions.Add("重新唤醒开启了 TUN 虚拟网卡");
            }

            try
            {
                string rawCfg = File.ReadAllText(info.CfgPath, Encoding.UTF8);
                if (!Regex.IsMatch(rawCfg, @"override-destination:\s*true", RegexOptions.IgnoreCase))
                {
                    patch["sniffer"] = new Dictionary<string, object> { { "enable", true }, { "override-destination", true } };
                    res.Actions.Add("启用了 TLS 域名嗅探防污染覆写");
                }
            }
            catch { }

            if (patch.Count > 0)
            {
                await MihomoClient.ApiAsync("PATCH", "/configs", patch).ConfigureAwait(false);
                await Task.Delay(patch.ContainsKey("tun") ? 900 : 200).ConfigureAwait(false);
            }

            // 对齐关联分组至主卡片
            ApiResponse pRes = await MihomoClient.ApiAsync("GET", "/proxies").ConfigureAwait(false);
            Dictionary<string, object> proxies = MihomoClient.GetDict(pRes.Body, "proxies") ?? new Dictionary<string, object>();
            string[] alignTargets = new string[] { "Google", "YouTube", "OpenAI", "ClaudeAI", "Bing", "全球代理", "漏网之鱼" };
            List<string> aligned = new List<string>();
            foreach (string gName in alignTargets)
            {
                Dictionary<string, object> gObj = MihomoClient.GetDict(proxies, gName);
                if (gObj != null && string.Equals(MihomoClient.GetStr(gObj, "type"), "Selector", StringComparison.OrdinalIgnoreCase))
                {
                    List<string> all = MihomoClient.GetStrList(gObj, "all");
                    if (all.Contains(mainGroup) && MihomoClient.GetStr(gObj, "now") != mainGroup)
                    {
                        ApiResponse r = await MihomoClient.ApiAsync("PUT", "/proxies/" + Uri.EscapeDataString(gName),
                            new Dictionary<string, object> { { "name", mainGroup } }).ConfigureAwait(false);
                        if (r.Status == 204) aligned.Add(gName);
                    }
                }
            }
            if (aligned.Count > 0)
            {
                res.Actions.Add("已将子分组 (" + string.Join("、", aligned.ToArray()) + ") 对齐回主卡「" + mainGroup + "」");
            }

            if (FlushWindowsDns())
            {
                res.Actions.Add("已刷新系统 DNS 缓存，清除陈旧解析记录");
            }

            string controlGroup = (curMode == "global") ? "GLOBAL" : mainGroup;
            Dictionary<string, object> gMain = MihomoClient.GetDict(proxies, mainGroup) ?? MihomoClient.GetDict(proxies, controlGroup);
            string oldNode = MihomoClient.GetStr(MihomoClient.GetDict(proxies, controlGroup), "now");

            bool needSwitch = string.IsNullOrEmpty(oldNode) || MihomoClient.IsFakeNode(oldNode) ||
                              IsHkMoCnRuNode(oldNode) || oldNode == "DIRECT" || oldNode == "REJECT";
            AgLiveReport pre = null;
            if (!needSwitch)
            {
                pre = await TestAntigravityLiveAsync().ConfigureAwait(false);
                if (!pre.AntigravityOk || !pre.OpenAiOk || pre.Level != "ok")
                {
                    needSwitch = true;
                }
            }

            CandidateProbeHit switchedTo = null;
            if (needSwitch && gMain != null)
            {
                List<string> allMembers = MihomoClient.GetStrList(gMain, "all");
                List<string> allConcreteNonHk = allMembers
                    .Where(n =>
                    {
                        if (MihomoClient.IsFakeNode(n) || MihomoClient.IsInternalGroupName(n) || IsHkMoCnRuNode(n) || n == "DIRECT" || n == "REJECT")
                            return false;
                        Dictionary<string, object> pItem = MihomoClient.GetDict(proxies, n);
                        string pType = MihomoClient.GetStr(pItem, "type");
                        if (pType == "Selector" || pType == "URLTest" || pType == "Fallback" || pType == "LoadBalance" || pType == "Relay")
                            return false;
                        return true;
                    })
                    .ToList();

                bool hasJpNodes = allConcreteNonHk.Any(IsJpNode);
                bool enforceJp = jpOnly && hasJpNodes;
                if (jpOnly && !hasJpNodes && allConcreteNonHk.Count > 0)
                {
                    res.Actions.Add("当前订阅无日本节点，自动放宽至全部非港澳节点优选");
                }

                List<string> candidates = allConcreteNonHk
                    .Where(n => (!enforceJp || IsJpNode(n)) && n != oldNode)
                    .OrderByDescending(ScoreCandidateOrder)
                    .ToList();

                if (candidates.Count == 0 && !string.IsNullOrEmpty(oldNode) && !IsHkMoCnRuNode(oldNode) && (!enforceJp || IsJpNode(oldNode)))
                {
                    candidates.Add(oldNode);
                }

                bool currentAlreadyUsableAg = pre != null && pre.AntigravityOk &&
                                              !string.IsNullOrEmpty(oldNode) &&
                                              (!enforceJp || IsJpNode(oldNode)) &&
                                              !( !string.IsNullOrEmpty(pre.GoogleCountry) && BlockedRegions.Contains(pre.GoogleCountry) ) &&
                                              !( !string.IsNullOrEmpty(pre.IpsbCountry) && BlockedRegions.Contains(pre.IpsbCountry) );

                if (candidates.Count > 0)
                {
                    List<ProbeWorkerDef> workers = await MihomoClient.EnsureProbeWorkersAsync().ConfigureAwait(false);
                    bool[] passModes = currentAlreadyUsableAg ? new bool[] { true } : new bool[] { true, false };
                    foreach (bool mustPassOpenAi in passModes)
                    {
                        for (int offset = 0; offset < candidates.Count && switchedTo == null; offset += workers.Count)
                        {
                            List<Task<CandidateProbeHit>> batchTasks = new List<Task<CandidateProbeHit>>();
                            int count = Math.Min(workers.Count, candidates.Count - offset);
                            for (int i = 0; i < count; i++)
                            {
                                batchTasks.Add(ProbeCandidateForAgAsync(workers[i], candidates[offset + i], mustPassOpenAi));
                            }
                            CandidateProbeHit[] hits = await Task.WhenAll(batchTasks).ConfigureAwait(false);
                            List<CandidateProbeHit> valid = hits.Where(h => h != null)
                                .OrderByDescending(h => h.ExactMatch)
                                .ThenBy(h => h.Ms)
                                .ToList();
                            if (valid.Count > 0)
                            {
                                switchedTo = valid[0];
                                break;
                            }
                        }
                        if (switchedTo != null) break;
                    }

                    if (switchedTo != null)
                    {
                        await MihomoClient.ApiAsync("PUT", "/proxies/" + Uri.EscapeDataString(mainGroup),
                            new Dictionary<string, object> { { "name", switchedTo.Node } }).ConfigureAwait(false);
                        if (curMode == "global")
                        {
                            await MihomoClient.ApiAsync("PUT", "/proxies/GLOBAL",
                                new Dictionary<string, object> { { "name", switchedTo.Node } }).ConfigureAwait(false);
                        }
                        res.Actions.Add(string.Format("已自动优选切换至「{0}」({1} · {2}ms)",
                            switchedTo.Node, switchedTo.Country, switchedTo.Ms));
                    }
                    else if (enforceJp && currentAlreadyUsableAg)
                    {
                        res.Actions.Add("当前订阅内其余日本节点均无法纯净接通 ChatGPT/OpenAI，已按「仅限日本节点」约束保持当前节点「" + oldNode + "」不变（未跨区切换）");
                    }
                    else if (enforceJp)
                    {
                        res.Actions.Add("当前订阅内暂无可用的纯净日本节点，已按「仅限日本节点」约束未自动跨区切往其他国家");
                    }
                }
            }
            else
            {
                res.Actions.Add("当前主节点「" + oldNode + "」的接口探测通过，继续使用该节点");
            }

            if (!preserveActiveAg)
            {
                try
                {
                    if (switchedTo != null)
                    {
                        await MihomoClient.ApiAsync("DELETE", "/connections").ConfigureAwait(false);
                        res.Actions.Add("已断开旧节点全部存量长连接，强制立即迁移");
                    }
                    else
                    {
                        ApiResponse cRes = await MihomoClient.ApiAsync("GET", "/connections").ConfigureAwait(false);
                        IEnumerable list = (cRes.Body != null && cRes.Body.ContainsKey("connections")) ? cRes.Body["connections"] as IEnumerable : null;
                        int closed = 0;
                        if (list != null)
                        {
                            foreach (object item in list)
                            {
                                Dictionary<string, object> c = item as Dictionary<string, object>;
                                Dictionary<string, object> m = MihomoClient.GetDict(c, "metadata");
                                string host = MihomoClient.GetStr(m, "host") + " " + MihomoClient.GetStr(m, "sniffHost");
                                string proc = MihomoClient.GetStr(m, "process") + " " + MihomoClient.GetStr(m, "processPath");
                                if (Regex.IsMatch(host, @"googleapis\.com|google\.com|antigravity|gstatic\.com|chatgpt\.com|openai\.com|oaistatic\.com|oaiusercontent\.com", RegexOptions.IgnoreCase) ||
                                    Regex.IsMatch(proc, @"Antigravity|language_server|agy\.exe|ChatGPT\.exe|codex", RegexOptions.IgnoreCase))
                                {
                                    string id = MihomoClient.GetStr(c, "id");
                                    if (!string.IsNullOrEmpty(id))
                                    {
                                        await MihomoClient.ApiAsync("DELETE", "/connections/" + Uri.EscapeDataString(id)).ConfigureAwait(false);
                                        closed++;
                                    }
                                }
                            }
                        }
                        if (closed > 0) res.Actions.Add("已重置 " + closed + " 条陈旧 Google/反重力长连接，消除长时间闲置假死");
                        else res.Actions.Add("已完成通道唤醒与新握手预热");
                    }
                }
                catch { }
            }

            await Task.Delay(250).ConfigureAwait(false);
            res.Report = await TestAntigravityLiveAsync().ConfigureAwait(false);
            res.Ok = res.Report.Ok;
            return res;
        }

        private static bool IsLanguageServerConnection(Dictionary<string, object> metadata)
        {
            string host = MihomoClient.GetStr(metadata, "host") + " " + MihomoClient.GetStr(metadata, "sniffHost");
            string proc = MihomoClient.GetStr(metadata, "process") + " " + MihomoClient.GetStr(metadata, "processPath");
            return Regex.IsMatch(proc, @"language_server|Antigravity|agy\.exe", RegexOptions.IgnoreCase) ||
                   Regex.IsMatch(host, @"cloudcode-pa\.googleapis\.com|aicode\.googleapis\.com|generativelanguage\.googleapis\.com|antigravity\.google", RegexOptions.IgnoreCase);
        }

        private static string FormatConnAge(string isoStart)
        {
            if (string.IsNullOrEmpty(isoStart)) return "-";
            DateTimeOffset dt;
            if (!DateTimeOffset.TryParse(isoStart, out dt)) return "-";
            TimeSpan span = DateTimeOffset.Now - dt;
            if (span.TotalSeconds < 0) span = TimeSpan.Zero;
            if (span.TotalHours >= 1) return string.Format("{0}时{1}分", (int)span.TotalHours, span.Minutes);
            if (span.TotalMinutes >= 1) return string.Format("{0}分{1}秒", (int)span.TotalMinutes, span.Seconds);
            return string.Format("{0}秒", Math.Max(0, (int)span.TotalSeconds));
        }

        public static async Task<LanguageServerStatus> InspectLanguageServerAsync()
        {
            LanguageServerStatus st = new LanguageServerStatus();
            st.CheckedAt = DateTime.Now.ToString("HH:mm:ss");
            CoreInfo info = MihomoClient.ReadCoreInfo();
            string mainGroup = string.IsNullOrEmpty(info.MainGroup) ? "节点选择" : info.MainGroup;

            Task<ApiResponse> cfgTask = MihomoClient.ApiAsync("GET", "/configs");
            Task<ApiResponse> proxyTask = MihomoClient.ApiAsync("GET", "/proxies");
            Task<ApiResponse> connTask = MihomoClient.ApiAsync("GET", "/connections");
            await Task.WhenAll(cfgTask, proxyTask, connTask).ConfigureAwait(false);

            string mode = MihomoClient.GetStr(cfgTask.Result.Body, "mode").ToLowerInvariant();
            Dictionary<string, object> proxies = MihomoClient.GetDict(proxyTask.Result.Body, "proxies") ?? new Dictionary<string, object>();
            string controlGroup = (mode == "global") ? "GLOBAL" : mainGroup;
            string activeNode = MihomoClient.GetStr(MihomoClient.GetDict(proxies, controlGroup), "now");
            if (string.IsNullOrEmpty(activeNode)) activeNode = MihomoClient.GetStr(MihomoClient.GetDict(proxies, mainGroup), "now");
            st.ActiveNode = activeNode;

            IEnumerable list = (connTask.Result.Body != null && connTask.Result.Body.ContainsKey("connections"))
                ? connTask.Result.Body["connections"] as IEnumerable
                : null;

            HashSet<string> staleNodes = new HashSet<string>();
            if (list != null)
            {
                foreach (object item in list)
                {
                    Dictionary<string, object> c = item as Dictionary<string, object>;
                    if (c == null) continue;
                    Dictionary<string, object> m = MihomoClient.GetDict(c, "metadata");
                    if (!IsLanguageServerConnection(m)) continue;

                    List<string> chains = MihomoClient.GetStrList(c, "chains");
                    string outbound = chains.Count > 0 ? chains[0] : "-";
                    List<string> rev = new List<string>(chains);
                    rev.Reverse();
                    string host = MihomoClient.GetStr(m, "host");
                    if (string.IsNullOrEmpty(host)) host = MihomoClient.GetStr(m, "sniffHost");
                    if (string.IsNullOrEmpty(host)) host = MihomoClient.GetStr(m, "destinationIP");

                    bool isStale = string.Equals(outbound, "DIRECT", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(outbound, "REJECT", StringComparison.OrdinalIgnoreCase) ||
                                   (!string.IsNullOrEmpty(activeNode) && !string.Equals(outbound, activeNode, StringComparison.OrdinalIgnoreCase));

                    LanguageServerConnItem ci = new LanguageServerConnItem
                    {
                        Id = MihomoClient.GetStr(c, "id"),
                        Process = MihomoClient.GetStr(m, "process"),
                        Host = host,
                        OutboundNode = outbound,
                        ChainText = rev.Count > 0 ? string.Join(" → ", rev.ToArray()) : outbound,
                        AgeText = FormatConnAge(MihomoClient.GetStr(c, "start")),
                        IsStale = isStale
                    };
                    st.Connections.Add(ci);
                    if (isStale)
                    {
                        st.StaleCount++;
                        staleNodes.Add(outbound);
                    }
                }
            }

            st.TotalCount = st.Connections.Count;
            string activeLabel = string.IsNullOrEmpty(activeNode) ? "-" : activeNode;
            if (st.StaleCount > 0)
            {
                st.Level = "bad";
                st.Summary = string.Format("检测到 {0}/{1} 条 language_server 旧节点残留（仍绑在「{2}」，与当前节点「{3}」不一致）— 建议点右侧更新连接",
                    st.StaleCount, st.TotalCount, string.Join("、", staleNodes.ToArray()), activeLabel);
            }
            else if (st.TotalCount > 0)
            {
                st.Level = "ok";
                st.Summary = string.Format("正常：{0} 条 language_server 活跃连接均已绑定当前节点「{1}」（无旧节点残留）",
                    st.TotalCount, activeLabel);
            }
            else
            {
                st.Level = "ok";
                st.Summary = string.Format("干净：当前无 language_server 存量连接（下次对话将直接新建连接至「{0}」）", activeLabel);
            }

            if (st.Connections.Count > 0)
            {
                List<string> parts = new List<string>();
                int shown = Math.Min(3, st.Connections.Count);
                for (int i = 0; i < shown; i++)
                {
                    LanguageServerConnItem ci = st.Connections[i];
                    string tag = ci.IsStale ? ("旧残留:" + ci.OutboundNode) : ci.OutboundNode;
                    parts.Add(string.Format("{0} [{1} · {2}]", ci.Host, tag, ci.AgeText));
                }
                if (st.Connections.Count > shown)
                {
                    parts.Add("等共 " + st.Connections.Count + " 条");
                }
                st.DetailLine = "活跃通道：" + string.Join("  |  ", parts.ToArray()) + "  （检查于 " + st.CheckedAt + "）";
            }
            else
            {
                st.DetailLine = "当前 Mihomo 连接表中无挂起的 language_server / Google AI 长连接  （检查于 " + st.CheckedAt + "）";
            }

            return st;
        }

        public static async Task<Tuple<int, bool, LanguageServerStatus>> ResetLanguageServerConnectionsAsync()
        {
            bool dnsOk = FlushWindowsDns();
            int closed = 0;
            try
            {
                ApiResponse cRes = await MihomoClient.ApiAsync("GET", "/connections").ConfigureAwait(false);
                IEnumerable list = (cRes.Body != null && cRes.Body.ContainsKey("connections"))
                    ? cRes.Body["connections"] as IEnumerable
                    : null;
                if (list != null)
                {
                    foreach (object item in list)
                    {
                        Dictionary<string, object> c = item as Dictionary<string, object>;
                        if (c == null) continue;
                        Dictionary<string, object> m = MihomoClient.GetDict(c, "metadata");
                        if (IsLanguageServerConnection(m))
                        {
                            string id = MihomoClient.GetStr(c, "id");
                            if (!string.IsNullOrEmpty(id))
                            {
                                ApiResponse del = await MihomoClient.ApiAsync("DELETE", "/connections/" + Uri.EscapeDataString(id)).ConfigureAwait(false);
                                if (del.Status == 204 || del.Status == 200) closed++;
                            }
                        }
                    }
                }
            }
            catch { }

            await Task.Delay(150).ConfigureAwait(false);
            LanguageServerStatus fresh = await InspectLanguageServerAsync().ConfigureAwait(false);
            return Tuple.Create(closed, dnsOk, fresh);
        }

        private class GeoInfo
        {
            public string IpSb;
            public string IpInfo;
            public string ThirdSrc;
        }

        private static async Task<GeoInfo> LookupThreeGeoAsync(string ip, string presetIpsb)
        {
            GeoInfo g = new GeoInfo { IpSb = presetIpsb ?? "", IpInfo = "", ThirdSrc = "" };

            for (int attempt = 0; attempt < 2 && string.IsNullOrEmpty(g.IpSb); attempt++)
            {
                HttpProbeResult sb = await MihomoClient.RawDirectRequestAsync("https://api.ip.sb/geoip/" + ip, "GET", null, 8000, false).ConfigureAwait(false);
                if (sb.Code == 200)
                {
                    Dictionary<string, object> j = MihomoClient.ParseJsonObj(sb.Body);
                    string cc = MihomoClient.GetStr(j, "country_code");
                    if (string.IsNullOrEmpty(cc)) cc = MihomoClient.GetStr(j, "country");
                    if (!string.IsNullOrEmpty(cc))
                    {
                        g.IpSb = cc.ToUpperInvariant().Substring(0, Math.Min(2, cc.Length));
                        break;
                    }
                }
                await Task.Delay(300).ConfigureAwait(false);
            }

            HttpProbeResult info = await MihomoClient.RawDirectRequestAsync("https://ipinfo.io/" + ip + "/json", "GET", null, 8000, false).ConfigureAwait(false);
            if (info.Code == 200)
            {
                Dictionary<string, object> j = MihomoClient.ParseJsonObj(info.Body);
                string cc = MihomoClient.GetStr(j, "country");
                if (!string.IsNullOrEmpty(cc))
                {
                    g.IpInfo = cc.ToUpperInvariant().Substring(0, Math.Min(2, cc.Length));
                    g.ThirdSrc = "ipinfo";
                }
            }

            if (string.IsNullOrEmpty(g.IpInfo))
            {
                HttpProbeResult who = await MihomoClient.RawDirectRequestAsync("https://ipwho.is/" + ip, "GET", null, 8000, false).ConfigureAwait(false);
                if (who.Code == 200)
                {
                    Dictionary<string, object> j = MihomoClient.ParseJsonObj(who.Body);
                    string cc = MihomoClient.GetStr(j, "country_code");
                    if (!string.IsNullOrEmpty(cc))
                    {
                        g.IpInfo = cc.ToUpperInvariant().Substring(0, Math.Min(2, cc.Length));
                        g.ThirdSrc = "ipwho";
                    }
                }
            }
            return g;
        }

        private static async Task<NodeScanRow> ProbeSingleNodeAsync(
            ProbeWorkerDef worker,
            int index,
            string node,
            ConcurrentDictionary<string, Task<GeoInfo>> geoCache,
            ConcurrentDictionary<string, Task<Dictionary<string, object>>> ipApiCache)
        {
            NodeScanRow row = new NodeScanRow { Index = index, Node = node, Ip = "", IpApi = "", IpSb = "", IpInfo = "", ThirdSrc = "", Agree = "NO-DATA", City = "", Isp = "", Error = "" };

            ApiResponse sw = await MihomoClient.ApiAsync("PUT", "/proxies/" + Uri.EscapeDataString(worker.Group),
                new Dictionary<string, object> { { "name", node } }).ConfigureAwait(false);
            if (sw.Status != 204)
            {
                row.Error = "switch_" + sw.Status;
                return row;
            }
            await Task.Delay(40).ConfigureAwait(false);

            string ipApiUrl = "http://ip-api.com/json/?fields=status,message,query,country,countryCode,city,isp";
            HttpProbeResult r = await MihomoClient.ProxyRequestAsync(ipApiUrl, worker.Port, "GET", null, 8500).ConfigureAwait(false);
            Dictionary<string, object> j = MihomoClient.ParseJsonObj(r.Body) ?? new Dictionary<string, object>();

            if (MihomoClient.GetStr(j, "status") != "success" || string.IsNullOrEmpty(MihomoClient.GetStr(j, "query")))
            {
                await Task.Delay(250).ConfigureAwait(false);
                HttpProbeResult r2 = await MihomoClient.ProxyRequestAsync(ipApiUrl, worker.Port, "GET", null, 9000).ConfigureAwait(false);
                Dictionary<string, object> j2 = MihomoClient.ParseJsonObj(r2.Body) ?? new Dictionary<string, object>();
                if (MihomoClient.GetStr(j2, "status") == "success" && !string.IsNullOrEmpty(MihomoClient.GetStr(j2, "query")))
                {
                    r = r2;
                    j = j2;
                }
            }

            string exitIp = MihomoClient.GetStr(j, "query");
            string presetIpsb = null;

            if (string.IsNullOrEmpty(exitIp))
            {
                HttpProbeResult sbProbe = await MihomoClient.ProxyRequestAsync("https://api.ip.sb/geoip", worker.Port, "GET", null, 8500).ConfigureAwait(false);
                Dictionary<string, object> sbJson = MihomoClient.ParseJsonObj(sbProbe.Body);
                string sbIp = MihomoClient.GetStr(sbJson, "ip");
                if (!string.IsNullOrEmpty(sbIp))
                {
                    exitIp = sbIp.Trim();
                    string sbCc = MihomoClient.GetStr(sbJson, "country_code");
                    if (!string.IsNullOrEmpty(sbCc)) presetIpsb = sbCc.ToUpperInvariant().Substring(0, Math.Min(2, sbCc.Length));

                    Task<Dictionary<string, object>> metaTask = ipApiCache.GetOrAdd(exitIp, key => Task.Run(async delegate
                    {
                        HttpProbeResult mr = await MihomoClient.RawDirectRequestAsync(
                            "http://ip-api.com/json/" + Uri.EscapeDataString(key) + "?fields=status,message,query,country,countryCode,city,isp",
                            "GET", null, 8000, false).ConfigureAwait(false);
                        return MihomoClient.ParseJsonObj(mr.Body) ?? new Dictionary<string, object>();
                    }));
                    Dictionary<string, object> meta = await metaTask.ConfigureAwait(false);
                    if (MihomoClient.GetStr(meta, "status") == "success") j = meta;
                }
            }

            if (string.IsNullOrEmpty(exitIp))
            {
                row.IpApi = MihomoClient.GetStr(j, "status") == "fail" ? "FAIL" : "";
                row.Error = !string.IsNullOrEmpty(MihomoClient.GetStr(j, "message")) ? MihomoClient.GetStr(j, "message") : (r.Error ?? "连不通");
                row.Agree = "NO-DATA";
                return row;
            }

            Task<GeoInfo> geoTask = geoCache.GetOrAdd(exitIp, key => LookupThreeGeoAsync(key, presetIpsb));
            GeoInfo geo = await geoTask.ConfigureAwait(false);
            string finalIpsb = !string.IsNullOrEmpty(geo.IpSb) ? geo.IpSb : (presetIpsb ?? "");

            string ipapiCode = MihomoClient.GetStr(j, "countryCode").ToUpperInvariant();
            if (string.IsNullOrEmpty(ipapiCode) && MihomoClient.GetStr(j, "status") == "fail") ipapiCode = "FAIL";

            bool haveAll = !string.IsNullOrEmpty(ipapiCode) && ipapiCode != "FAIL" &&
                           !string.IsNullOrEmpty(finalIpsb) && !string.IsNullOrEmpty(geo.IpInfo);
            string agree = !haveAll ? "PARTIAL" : ((ipapiCode == finalIpsb && finalIpsb == geo.IpInfo) ? "YES" : "NO");

            row.Ip = exitIp;
            row.IpApi = ipapiCode;
            row.IpSb = finalIpsb;
            row.IpInfo = geo.IpInfo;
            row.ThirdSrc = geo.ThirdSrc;
            row.City = MihomoClient.GetStr(j, "city");
            row.Isp = MihomoClient.GetStr(j, "isp");
            row.Agree = agree;
            row.Error = "";
            return row;
        }

        public static async Task<List<NodeScanRow>> RunNodeScanAsync(
            List<string> nodes,
            Action<NodeScanRow, int, string> onRowFinished,
            CancellationToken ct)
        {
            List<ProbeWorkerDef> workers = await MihomoClient.EnsureProbeWorkersAsync().ConfigureAwait(false);
            NodeScanRow[] results = new NodeScanRow[nodes.Count];
            ConcurrentDictionary<string, Task<GeoInfo>> geoCache = new ConcurrentDictionary<string, Task<GeoInfo>>();
            ConcurrentDictionary<string, Task<Dictionary<string, object>>> ipApiCache = new ConcurrentDictionary<string, Task<Dictionary<string, object>>>();
            ConcurrentDictionary<int, string> activeMap = new ConcurrentDictionary<int, string>();

            int cursor = -1;
            int doneCount = 0;
            int workerCount = Math.Max(1, Math.Min(workers.Count, nodes.Count));

            List<Task> tasks = new List<Task>();
            for (int wIdx = 0; wIdx < workerCount; wIdx++)
            {
                ProbeWorkerDef worker = workers[wIdx];
                tasks.Add(Task.Run(async delegate
                {
                    while (!ct.IsCancellationRequested)
                    {
                        int idx = Interlocked.Increment(ref cursor);
                        if (idx >= nodes.Count) break;

                        string nodeName = nodes[idx];
                        activeMap[worker.Id] = nodeName;

                        NodeScanRow row;
                        try
                        {
                            row = await ProbeSingleNodeAsync(worker, idx, nodeName, geoCache, ipApiCache).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            row = new NodeScanRow
                            {
                                Index = idx,
                                Node = nodeName,
                                Agree = "NO-DATA",
                                Error = ex.Message
                            };
                        }

                        string dummy;
                        activeMap.TryRemove(worker.Id, out dummy);
                        results[idx] = row;
                        int finishedNow = Interlocked.Increment(ref doneCount);
                        string activeDesc = string.Join(" · ", activeMap.Values.ToArray());
                        if (onRowFinished != null)
                        {
                            onRowFinished(row, finishedNow, activeDesc);
                        }
                    }
                }));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
            return results.Where(r => r != null).ToList();
        }

        public static string SaveCsvReport(List<NodeScanRow> rows, string outputFilePath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputFilePath));
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("node,exit_ip,ip_api,ip_sb,ipinfo,agree,city,isp,error");
            foreach (NodeScanRow r in rows)
            {
                string[] cols = new string[]
                {
                    r.Node ?? "", r.Ip ?? "", r.IpApi ?? "", r.IpSb ?? "", r.IpInfo ?? "",
                    r.Agree ?? "", r.City ?? "", r.Isp ?? "", r.Error ?? ""
                };
                for (int i = 0; i < cols.Length; i++)
                {
                    cols[i] = "\"" + cols[i].Replace("\"", "\"\"") + "\"";
                }
                sb.AppendLine(string.Join(",", cols));
            }
            File.WriteAllText(outputFilePath, sb.ToString(), new UTF8Encoding(true)); // UTF-8 BOM 方便 Excel 直接双击打开不乱码！
            return outputFilePath;
        }
    }
}
