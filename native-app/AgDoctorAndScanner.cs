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

        private static bool IsCloudCodeHealthy(int code, string body)
        {
            if (code == 401 || code == 200 || code == 400) return true;
            if (code == 403 && !Regex.IsMatch(body ?? "", @"location|country|region", RegexOptions.IgnoreCase)) return true;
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

            // 2. 并发真实链路实测（绝不走旁路探针，100% 复刻反重力当前实时网络）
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

            await Task.WhenAll(ccTunTask, aiTunTask, ccSysTask, ytTask, sbTask).ConfigureAwait(false);

            HttpProbeResult ccTun = ccTunTask.Result;
            HttpProbeResult aiTun = aiTunTask.Result;
            HttpProbeResult ccSys = ccSysTask.Result;
            HttpProbeResult ytRes = ytTask.Result;
            HttpProbeResult sbRes = sbTask.Result;

            string googleCountry = "";
            string googleIp = "";
            if (ytRes.Code == 200) ParseGoogleSwGeo(ytRes.Body, out googleCountry, out googleIp);

            Dictionary<string, object> sbJson = sbRes.Code == 200 ? MihomoClient.ParseJsonObj(sbRes.Body) : null;
            string ipsbCountry = MihomoClient.GetStr(sbJson, "country_code").ToUpperInvariant();
            if (ipsbCountry.Length > 2) ipsbCountry = ipsbCountry.Substring(0, 2);
            string exitIp = MihomoClient.GetStr(sbJson, "ip");
            if (string.IsNullOrEmpty(exitIp)) exitIp = googleIp;

            bool ccTunOk = IsCloudCodeHealthy(ccTun.Code, ccTun.Body);
            bool aiTunOk = aiTun.Code > 0 && aiTun.Code < 500;
            bool tunInboundOk = string.IsNullOrEmpty(ccTun.KernelInboundType) ||
                                ccTun.KernelInboundType.IndexOf("tun", StringComparison.OrdinalIgnoreCase) >= 0;
            bool tunEngineOk = ccTunOk && aiTunOk && tunEnabled && mode != "direct";
            bool sysProxyOk = IsCloudCodeHealthy(ccSys.Code, ccSys.Body) && mode != "direct";

            bool googleBlocked = !string.IsNullOrEmpty(googleCountry) && BlockedRegions.Contains(googleCountry);
            bool ipsbBlocked = !string.IsNullOrEmpty(ipsbCountry) && BlockedRegions.Contains(ipsbCountry);
            bool regionHardFail = googleBlocked || (string.IsNullOrEmpty(googleCountry) && ipsbBlocked) ||
                                  (string.IsNullOrEmpty(googleCountry) && string.IsNullOrEmpty(ipsbCountry));
            bool regionSplitWarn = !regionHardFail && ipsbBlocked;

            if (mode == "direct") rep.Reasons.Add("Clash 当前处于「直连 (Direct)」模式，代理未介入");
            if (!tunEnabled) rep.Reasons.Add("TUN 虚拟网卡未开启，反重力底层引擎 (language_server.exe) 无法走代理");
            if (!dnsOk)
            {
                rep.Reasons.Add((!dns1.Item1 || !dns2.Item1)
                    ? ("系统 DNS 解析失败 (" + dns1.Item2 + ")")
                    : ("系统 DNS 未命中 Fake-IP (" + dns1.Item2 + ")，残留了旧缓存或污染记录"));
            }
            if (!ccTunOk || !aiTunOk)
            {
                rep.Reasons.Add(string.Format("底层模型通道连接失败 (cloudcode: {0}, aicode: {1})",
                    ccTun.Code > 0 ? ccTun.Code.ToString() : ccTun.Error,
                    aiTun.Code > 0 ? aiTun.Code.ToString() : aiTun.Error));
            }
            if (!sysProxyOk)
            {
                rep.Reasons.Add(string.Format("系统代理端口 (127.0.0.1:{0}) 隧道不通 ({1})",
                    mixedPort, ccSys.Code > 0 ? ccSys.Code.ToString() : ccSys.Error));
            }
            if (googleBlocked) rep.Reasons.Add("Google 官方将当前出口判定为不支持地区「" + googleCountry + "」（必触发 403 锁区）");
            else if (string.IsNullOrEmpty(googleCountry) && ipsbBlocked) rep.Reasons.Add("当前出口位于不支持地区「" + ipsbCountry + "」");
            else if (string.IsNullOrEmpty(googleCountry) && string.IsNullOrEmpty(ipsbCountry)) rep.Reasons.Add("无法获取境外出口地区判定");

            bool allHardOk = mode != "direct" && tunEnabled && dnsOk && tunEngineOk && sysProxyOk && !regionHardFail;
            rep.Ok = allHardOk;
            rep.Level = !allHardOk ? "bad" : (regionSplitWarn ? "warn" : "ok");
            rep.Mode = mode;
            rep.TunEnabled = tunEnabled;
            rep.MainGroup = mainGroup;
            rep.ActiveNode = activeNode;
            rep.ExitIp = exitIp;
            rep.GoogleCountry = googleCountry;
            rep.IpsbCountry = ipsbCountry;

            string regionTag = !string.IsNullOrEmpty(googleCountry) ? ("Google 判定 " + googleCountry) : ("出口地区 " + ipsbCountry);
            if (rep.Level == "ok")
            {
                rep.Summary = string.Format("实测通过！当前主节点「{0}」({1} · {2}) 双通道畅通，可直接顺畅使用反重力模型",
                    activeNode, exitIp, regionTag);
            }
            else if (rep.Level == "warn")
            {
                rep.Summary = string.Format("当前可连上反重力，但出口 ({0}) 在 ip.sb 被标为 {1}（Google 当前识为 {2}），建议点右侧一键优选纯净节点",
                    exitIp, ipsbCountry, googleCountry);
            }
            else
            {
                rep.Summary = "实测未通过：" + (rep.Reasons.Count > 0 ? rep.Reasons[0] : "当前网络无法连接反重力") + "（点右侧「一键调整至可用状态」自动修复）";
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
                Name = "3. 模型引擎直通 (同 language_server)",
                Ok = tunEngineOk && tunInboundOk,
                Detail = (ccTunOk && aiTunOk)
                    ? string.Format("畅通 ({0} · 控制面 {1}ms / 推理面 {2}ms)", chainDesc, ccTun.ElapsedMs, aiTun.ElapsedMs)
                    : string.Format("失败 (cloudcode: {0} / aicode: {1})", ccTun.Code > 0 ? ccTun.Code.ToString() : ccTun.Error, aiTun.Code > 0 ? aiTun.Code.ToString() : aiTun.Error)
            });
            rep.Checks.Add(new AgCheckItem
            {
                Name = "4. 界面代理隧道 (同 Antigravity 窗口)",
                Ok = sysProxyOk,
                Detail = sysProxyOk
                    ? string.Format("畅通 (127.0.0.1:{0} CONNECT → HTTP {1} · {2}ms)", mixedPort, ccSys.Code, ccSys.ElapsedMs)
                    : string.Format("失败 (127.0.0.1:{0} → {1})", mixedPort, ccSys.Code > 0 ? ccSys.Code.ToString() : ccSys.Error)
            });
            rep.Checks.Add(new AgCheckItem
            {
                Name = "5. Google 官方地区防锁区判定",
                Ok = !regionHardFail && !regionSplitWarn,
                Warn = regionSplitWarn,
                Detail = !string.IsNullOrEmpty(exitIp)
                    ? string.Format("出口 {0} · Google 判定: {1} · ip.sb: {2} {3}",
                        exitIp,
                        string.IsNullOrEmpty(googleCountry) ? "?" : googleCountry,
                        string.IsNullOrEmpty(ipsbCountry) ? "?" : ipsbCountry,
                        googleBlocked ? "[锁区拦截]" : (regionSplitWarn ? "[库间有分歧]" : "[地区受支持]"))
                    : "无法获取境外出口 IP"
            });

            return rep;
        }

        private static double ScoreCandidateOrder(string nodeName)
        {
            double score = 100;
            if (Regex.IsMatch(nodeName, @"日本|\bJP\b|Tokyo|Osaka", RegexOptions.IgnoreCase)) score = 300;
            else if (Regex.IsMatch(nodeName, @"新加坡|\bSG\b|Singapore", RegexOptions.IgnoreCase)) score = 260;
            else if (Regex.IsMatch(nodeName, @"美国|\bUS\b|America|Los\s*Angeles|San\s*Jose|Seattle", RegexOptions.IgnoreCase)) score = 240;
            else if (Regex.IsMatch(nodeName, @"韩国|\bKR\b|Korea|台湾|\bTW\b|Taiwan", RegexOptions.IgnoreCase)) score = 200;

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

        private static async Task<CandidateProbeHit> ProbeCandidateForAgAsync(ProbeWorkerDef worker, string node)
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
            await Task.WhenAll(ccTask, ytTask, sbTask).ConfigureAwait(false);

            if (!IsCloudCodeHealthy(ccTask.Result.Code, ccTask.Result.Body)) return null;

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
                Ms = ccTask.Result.ElapsedMs,
                Country = gCountry,
                ExactMatch = (gCountry == sbCountry)
            };
        }

        public static async Task<AgFixResult> FixAntigravityLiveAsync(bool preserveActiveAg = false)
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
            if (!needSwitch)
            {
                AgLiveReport pre = await TestAntigravityLiveAsync().ConfigureAwait(false);
                if (!pre.Ok || pre.Level != "ok")
                {
                    needSwitch = true;
                }
            }

            CandidateProbeHit switchedTo = null;
            if (needSwitch && gMain != null)
            {
                List<string> allMembers = MihomoClient.GetStrList(gMain, "all");
                List<string> candidates = allMembers
                    .Where(n =>
                    {
                        if (MihomoClient.IsFakeNode(n) || MihomoClient.IsInternalGroupName(n) || IsHkMoCnRuNode(n) || n == "DIRECT" || n == "REJECT")
                            return false;
                        Dictionary<string, object> pItem = MihomoClient.GetDict(proxies, n);
                        string pType = MihomoClient.GetStr(pItem, "type");
                        if (pType == "Selector" || pType == "URLTest" || pType == "Fallback" || pType == "LoadBalance" || pType == "Relay")
                            return false;
                        return n != oldNode;
                    })
                    .OrderByDescending(ScoreCandidateOrder)
                    .ToList();

                if (candidates.Count == 0 && !string.IsNullOrEmpty(oldNode) && !IsHkMoCnRuNode(oldNode))
                {
                    candidates.Add(oldNode);
                }

                if (candidates.Count > 0)
                {
                    List<ProbeWorkerDef> workers = await MihomoClient.EnsureProbeWorkersAsync().ConfigureAwait(false);
                    for (int offset = 0; offset < candidates.Count && switchedTo == null; offset += workers.Count)
                    {
                        List<Task<CandidateProbeHit>> batchTasks = new List<Task<CandidateProbeHit>>();
                        int count = Math.Min(workers.Count, candidates.Count - offset);
                        for (int i = 0; i < count; i++)
                        {
                            batchTasks.Add(ProbeCandidateForAgAsync(workers[i], candidates[offset + i]));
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

                    if (switchedTo != null)
                    {
                        await MihomoClient.ApiAsync("PUT", "/proxies/" + Uri.EscapeDataString(mainGroup),
                            new Dictionary<string, object> { { "name", switchedTo.Node } }).ConfigureAwait(false);
                        if (curMode == "global")
                        {
                            await MihomoClient.ApiAsync("PUT", "/proxies/GLOBAL",
                                new Dictionary<string, object> { { "name", switchedTo.Node } }).ConfigureAwait(false);
                        }
                        res.Actions.Add(string.Format("原节点「{0}」不可用或地区受限，已自动优选切换至「{1}」({2} · {3}ms)",
                            string.IsNullOrEmpty(oldNode) ? "-" : oldNode, switchedTo.Node, switchedTo.Country, switchedTo.Ms));
                    }
                }
            }
            else
            {
                res.Actions.Add("确认当前主节点「" + oldNode + "」健康可用，保持原节点不变");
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
                                if (Regex.IsMatch(host, @"googleapis\.com|google\.com|antigravity|gstatic\.com", RegexOptions.IgnoreCase) ||
                                    Regex.IsMatch(proc, @"Antigravity|language_server|agy\.exe", RegexOptions.IgnoreCase))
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
