using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ClashAgDoctor
{
    public class SourceCardReport
    {
        public string SourceName;
        public string RoleHint;
        public string HeadlineScore;
        public string Level; // "ok", "warn", "bad", "neutral"
        public List<KeyValuePair<string, string>> Fields;

        public SourceCardReport()
        {
            Fields = new List<KeyValuePair<string, string>>();
            Level = "neutral";
        }

        public void Add(string k, string v)
        {
            Fields.Add(new KeyValuePair<string, string>(k, string.IsNullOrWhiteSpace(v) ? "-" : v));
        }
    }

    public class CurrentNodeFullReport
    {
        public string CheckedAt;
        public string Mode;
        public string MainGroup;
        public string ActiveNode;
        public string ExitIp;
        public string SummaryLine;
        public bool DnsLeakDetected;
        public string DnsSummary;
        public List<SourceCardReport> Cards;

        public CurrentNodeFullReport()
        {
            Cards = new List<SourceCardReport>();
        }

        public string ToPlainText()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("========================================");
            sb.AppendFormat("当前节点多源纯净度与链路客观汇总报告 ({0})\r\n", CheckedAt);
            sb.AppendFormat("节点: {0} ({1} 模式) | 出口 IP: {2}\r\n", ActiveNode, (Mode ?? "").ToUpperInvariant(), ExitIp);
            sb.AppendFormat("DNS 防泄漏实测: {0}\r\n", DnsSummary);
            sb.AppendLine("========================================");
            foreach (SourceCardReport c in Cards)
            {
                sb.AppendLine();
                sb.AppendFormat("【{0}】  核心指标: {1}\r\n", c.SourceName, c.HeadlineScore);
                sb.AppendFormat("  倾向说明: {0}\r\n", c.RoleHint);
                foreach (KeyValuePair<string, string> kv in c.Fields)
                {
                    sb.AppendFormat("  - {0}: {1}\r\n", kv.Key, kv.Value);
                }
            }
            return sb.ToString();
        }
    }

    public static class NodePurityInspector
    {
        private static string ScoreToLevel(int score)
        {
            if (score < 0) return "neutral";
            if (score <= 35) return "ok";
            if (score <= 70) return "warn";
            return "bad";
        }

        public static async Task<CurrentNodeFullReport> InspectCurrentNodeAsync()
        {
            CurrentNodeFullReport rep = new CurrentNodeFullReport();
            rep.CheckedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            int mixedPort = 7897;
            try
            {
                CoreInfo info = MihomoClient.ReadCoreInfo();
                Task<ApiResponse> cfgTask = MihomoClient.ApiAsync("GET", "/configs");
                Task<ApiResponse> pTask = MihomoClient.ApiAsync("GET", "/proxies");
                await Task.WhenAll(cfgTask, pTask).ConfigureAwait(false);

                Dictionary<string, object> cfg = cfgTask.Result.Body ?? new Dictionary<string, object>();
                Dictionary<string, object> proxies = MihomoClient.GetDict(pTask.Result.Body, "proxies") ?? new Dictionary<string, object>();

                rep.Mode = MihomoClient.GetStr(cfg, "mode").ToLowerInvariant();
                if (string.IsNullOrEmpty(rep.Mode)) rep.Mode = "rule";
                int.TryParse(MihomoClient.GetStr(cfg, "mixed-port"), out mixedPort);
                if (mixedPort <= 0) mixedPort = 7897;

                rep.MainGroup = string.IsNullOrEmpty(info.MainGroup) ? "节点选择" : info.MainGroup;
                rep.ActiveNode = rep.Mode == "global"
                    ? MihomoClient.GetStr(MihomoClient.GetDict(proxies, "GLOBAL"), "now")
                    : MihomoClient.GetStr(MihomoClient.GetDict(proxies, rep.MainGroup), "now");
            }
            catch
            {
                rep.Mode = "?";
                rep.MainGroup = "-";
                rep.ActiveNode = "-";
            }

            // 第 1 阶段：先通过当前实时网络拿真实出口 IP（并发请求 IPPure 与 ip-api，同时发起双通道 EDNS 泄漏探针与 Google 地区探针）
            string randTun = Guid.NewGuid().ToString("N");
            string randSys = Guid.NewGuid().ToString("N");

            Task<HttpProbeResult> ippureTask = MihomoClient.RawDirectRequestAsync("https://my.ippure.com/v1/info", "GET", null, 7500, false);
            Task<HttpProbeResult> ipapiTask = MihomoClient.RawDirectRequestAsync(
                "http://ip-api.com/json/?fields=status,message,query,country,countryCode,regionName,city,timezone,isp,org,as,asname,mobile,proxy,hosting",
                "GET", null, 7500, false);
            Task<HttpProbeResult> ednsTunTask = MihomoClient.RawDirectRequestAsync(
                "http://" + randTun + ".edns.ip-api.com/json", "GET", null, 7000, false);
            Task<HttpProbeResult> ednsSysTask = MihomoClient.ProxyRequestAsync(
                "http://" + randSys + ".edns.ip-api.com/json", mixedPort, "GET", null, 7000);
            Task<HttpProbeResult> googleSwTask = MihomoClient.RawDirectRequestAsync(
                "https://www.youtube.com/sw.js_data", "GET", null, 6500, false);

            await Task.WhenAll(ippureTask, ipapiTask, ednsTunTask, ednsSysTask, googleSwTask).ConfigureAwait(false);

            Dictionary<string, object> ippureObj = ippureTask.Result.Code == 200 ? MihomoClient.ParseJsonObj(ippureTask.Result.Body) : null;
            Dictionary<string, object> ipapiObj = ipapiTask.Result.Code == 200 ? MihomoClient.ParseJsonObj(ipapiTask.Result.Body) : null;

            string exitIp = MihomoClient.GetStr(ippureObj, "ip");
            if (string.IsNullOrEmpty(exitIp)) exitIp = MihomoClient.GetStr(ipapiObj, "query");
            rep.ExitIp = string.IsNullOrEmpty(exitIp) ? "" : exitIp.Trim();

            // 第 2 阶段：拿到当前真实出口 IP 后，并发拉取 Scamalytics、ProxyCheck.io、GetIPIntel、StopForumSpam 四家外部风控/评分库
            Task<HttpProbeResult> scamTask = string.IsNullOrEmpty(rep.ExitIp)
                ? Task.FromResult(new HttpProbeResult { Error = "未获取出口IP" })
                : MihomoClient.RawDirectRequestAsync("https://scamalytics.com/ip/" + Uri.EscapeDataString(rep.ExitIp), "GET", null, 8000, false);

            Task<HttpProbeResult> pcheckTask = string.IsNullOrEmpty(rep.ExitIp)
                ? Task.FromResult(new HttpProbeResult { Error = "未获取出口IP" })
                : MihomoClient.RawDirectRequestAsync("https://proxycheck.io/v2/" + Uri.EscapeDataString(rep.ExitIp) + "?vpn=1&asn=1&risk=1", "GET", null, 7500, false);

            Task<HttpProbeResult> intelTask = string.IsNullOrEmpty(rep.ExitIp)
                ? Task.FromResult(new HttpProbeResult { Error = "未获取出口IP" })
                : MihomoClient.RawDirectRequestAsync("https://check.getipintel.net/check.php?ip=" + Uri.EscapeDataString(rep.ExitIp) + "&contact=clashcheck@outlook.com&format=json&flags=b", "GET", null, 7500, false);

            Task<HttpProbeResult> sfsTask = string.IsNullOrEmpty(rep.ExitIp)
                ? Task.FromResult(new HttpProbeResult { Error = "未获取出口IP" })
                : MihomoClient.RawDirectRequestAsync("https://api.stopforumspam.org/api?ip=" + Uri.EscapeDataString(rep.ExitIp) + "&json", "GET", null, 7000, false);

            await Task.WhenAll(scamTask, pcheckTask, intelTask, sfsTask).ConfigureAwait(false);

            // ---------------- 组装卡片 1：IPPure 官方源 ----------------
            SourceCardReport card1 = new SourceCardReport
            {
                SourceName = "1. IPPure 纯净度库 (my.ippure.com)",
                RoleHint = "侧重机房/广播属性扣分：只要非家庭宽带或属广播IP，基础风险分就会偏高"
            };
            if (ippureObj != null && !string.IsNullOrEmpty(MihomoClient.GetStr(ippureObj, "ip")))
            {
                int fScore = -1;
                int.TryParse(MihomoClient.GetStr(ippureObj, "fraudScore"), out fScore);
                bool isRes = MihomoClient.GetBool(ippureObj, "isResidential");
                bool isBc = MihomoClient.GetBool(ippureObj, "isBroadcast");

                card1.HeadlineScore = fScore >= 0 ? string.Format("风险分 {0} / 100", fScore) : "已获取属性";
                card1.Level = ScoreToLevel(fScore);
                card1.Add("风险评分 (Fraud Score)", fScore >= 0 ? (fScore + " / 100（越低越纯净）") : "-");
                card1.Add("网络性质", isRes ? "原生住宅宽带 (Residential)" : "机房 / 托管商业网 (IDC/Hosting)");
                card1.Add("IP 宣告方式", isBc ? "广播 IP (Broadcast · 注册地与机房不同)" : "原生 IP (Native)");
                card1.Add("归属地区", string.Format("{0} ({1}) · {2}", MihomoClient.GetStr(ippureObj, "country"), MihomoClient.GetStr(ippureObj, "countryCode"), MihomoClient.GetStr(ippureObj, "city")));
                card1.Add("ASN 机构", "AS" + MihomoClient.GetStr(ippureObj, "asn") + " · " + MihomoClient.GetStr(ippureObj, "asOrganization"));
                card1.Add("出口时区", MihomoClient.GetStr(ippureObj, "timezone"));
            }
            else
            {
                card1.HeadlineScore = "拉取失败";
                card1.Level = "neutral";
                card1.Add("状态", string.IsNullOrEmpty(ippureTask.Result.Error) ? ("HTTP " + ippureTask.Result.Code) : ippureTask.Result.Error);
            }
            rep.Cards.Add(card1);

            // ---------------- 组装卡片 2：Scamalytics 国际反欺诈源 ----------------
            SourceCardReport card2 = new SourceCardReport
            {
                SourceName = "2. Scamalytics 反欺诈风控库 (scamalytics.com)",
                RoleHint = "海外大厂常用反欺诈源：主要看真实黑客/垃圾邮件案底，不因机房身份一刀切"
            };
            string scamBody = scamTask.Result.Body ?? "";
            Match scamScoreM = Regex.Match(scamBody, @"""score""\s*:\s*""(\d+)""", RegexOptions.IgnoreCase);
            if (!scamScoreM.Success) scamScoreM = Regex.Match(scamBody, @"Fraud\s+Score:\s*(\d+)", RegexOptions.IgnoreCase);
            Match scamRiskM = Regex.Match(scamBody, @"""risk""\s*:\s*""([^""]+)""", RegexOptions.IgnoreCase);
            Match scamBlkM = Regex.Match(scamBody, @"""is_blacklisted_external""\s*:\s*(true|false)", RegexOptions.IgnoreCase);

            if (scamTask.Result.Code == 200 && scamScoreM.Success)
            {
                int sScore = int.Parse(scamScoreM.Groups[1].Value);
                string riskWord = scamRiskM.Success ? scamRiskM.Groups[1].Value.ToUpperInvariant() : (sScore <= 25 ? "LOW" : sScore <= 60 ? "MEDIUM" : "HIGH");
                string extBlk = scamBlkM.Success ? (string.Equals(scamBlkM.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase) ? "已命中外部黑名单" : "未命中 (干净)") : "-";

                card2.HeadlineScore = string.Format("欺诈分 {0} / 100 ({1})", sScore, riskWord);
                card2.Level = ScoreToLevel(sScore);
                card2.Add("欺诈评分 (Fraud Score)", string.Format("{0} / 100（等级: {1}）", sScore, riskWord));
                card2.Add("外部黑名单收录", extBlk);
                card2.Add("参考解读", sScore < 50 ? "无明显恶意黑历史，主流 AI 与常规网站放行顺畅" : "近期同 IP 滥用较多，易触发 Cloudflare 验证码");
            }
            else
            {
                card2.HeadlineScore = "拉取受限/超时";
                card2.Level = "neutral";
                card2.Add("状态", string.IsNullOrEmpty(scamTask.Result.Error) ? ("HTTP " + scamTask.Result.Code) : scamTask.Result.Error);
            }
            rep.Cards.Add(card2);

            // ---------------- 组装卡片 3：ProxyCheck.io 协议与风险库 ----------------
            SourceCardReport card3 = new SourceCardReport
            {
                SourceName = "3. ProxyCheck.io 代理识别库 (proxycheck.io)",
                RoleHint = "侧重 VPN/代理协议特征识别与同一子网活跃共享密度评估"
            };
            Dictionary<string, object> pcRoot = pcheckTask.Result.Code == 200 ? MihomoClient.ParseJsonObj(pcheckTask.Result.Body) : null;
            Dictionary<string, object> pcNode = (pcRoot != null && !string.IsNullOrEmpty(rep.ExitIp)) ? MihomoClient.GetDict(pcRoot, rep.ExitIp) : null;
            if (pcNode != null)
            {
                int pRisk = -1;
                int.TryParse(MihomoClient.GetStr(pcNode, "risk"), out pRisk);
                string pProxy = MihomoClient.GetStr(pcNode, "proxy");
                string pType = MihomoClient.GetStr(pcNode, "type");
                Dictionary<string, object> devObj = MihomoClient.GetDict(pcNode, "devices");
                string devDesc = devObj != null
                    ? string.Format("单IP检出 {0} · 同/24子网 {1}", MihomoClient.GetStr(devObj, "address"), MihomoClient.GetStr(devObj, "subnet"))
                    : "-";

                card3.HeadlineScore = pRisk >= 0 ? string.Format("风险分 {0} / 100 ({1})", pRisk, string.IsNullOrEmpty(pType) ? "-" : pType) : "已识别";
                card3.Level = ScoreToLevel(pRisk);
                card3.Add("风险评分 (Risk Score)", pRisk >= 0 ? (pRisk + " / 100") : "-");
                card3.Add("代理/VPN 特征", string.Equals(pProxy, "yes", StringComparison.OrdinalIgnoreCase) ? ("检出 (" + pType + ")") : ("未检出 (" + pType + ")"));
                card3.Add("运营商与网段", MihomoClient.GetStr(pcNode, "provider") + " (" + MihomoClient.GetStr(pcNode, "range") + ")");
                card3.Add("地理定位", MihomoClient.GetStr(pcNode, "country") + " · " + MihomoClient.GetStr(pcNode, "city"));
                card3.Add("特征活跃记录", devDesc);
            }
            else
            {
                card3.HeadlineScore = "拉取失败";
                card3.Level = "neutral";
                card3.Add("状态", string.IsNullOrEmpty(pcheckTask.Result.Error) ? ("HTTP " + pcheckTask.Result.Code) : pcheckTask.Result.Error);
            }
            rep.Cards.Add(card3);

            // ---------------- 组装卡片 4：GetIPIntel 机器学习概率库 ----------------
            SourceCardReport card4 = new SourceCardReport
            {
                SourceName = "4. GetIPIntel 机器学习网段库 (getipintel.net)",
                RoleHint = "学术/风控界经典的 BGP 网段机器学习模型：衡量该 IP 属于商用机房/代理段的概率"
            };
            Dictionary<string, object> intelObj = intelTask.Result.Code == 200 ? MihomoClient.ParseJsonObj(intelTask.Result.Body) : null;
            double probVal;
            if (intelObj != null &&
                string.Equals(MihomoClient.GetStr(intelObj, "status"), "success", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(MihomoClient.GetStr(intelObj, "result"), NumberStyles.Any, CultureInfo.InvariantCulture, out probVal) &&
                probVal >= 0)
            {
                int pct = (int)Math.Round(probVal * 100.0);
                card4.HeadlineScore = string.Format("机房/代理概率 {0}%", pct);
                card4.Level = pct <= 30 ? "ok" : (pct <= 80 ? "warn" : "neutral");
                card4.Add("模型概率输出", string.Format("{0:F2}（即 {1}% 概率属于机房/代理段）", probVal, pct));
                card4.Add("判读标准", pct >= 90
                    ? "明确属于商业云服务器网段（普通机场节点常态，非居民家宽）"
                    : (pct <= 20 ? "高度接近当地原生家庭/企业宽带特征" : "混合商业网段特征"));
            }
            else
            {
                card4.HeadlineScore = "拉取限流/失败";
                card4.Level = "neutral";
                card4.Add("状态", string.IsNullOrEmpty(intelTask.Result.Error) ? "公共额度限流或无数据" : intelTask.Result.Error);
            }
            rep.Cards.Add(card4);

            // ---------------- 组装卡片 5：StopForumSpam 恶意案底 + Google 官方地区库 ----------------
            SourceCardReport card5 = new SourceCardReport
            {
                SourceName = "5. 全球垃圾滥用库 & Google 官方地区核验",
                RoleHint = "交叉核对：这颗 IP 是否有真实黑产垃圾发帖记录，以及 Google 内部把它归为哪国"
            };
            Dictionary<string, object> sfsRoot = sfsTask.Result.Code == 200 ? MihomoClient.ParseJsonObj(sfsTask.Result.Body) : null;
            Dictionary<string, object> sfsIp = MihomoClient.GetDict(sfsRoot, "ip");

            string gCountry = "";
            Match gMatch = Regex.Match(googleSwTask.Result.Body ?? "", @"\[""[a-z]{2}(?:-[A-Za-z0-9]+)?"",""([A-Z]{2})"",null,""([0-9a-fA-F.:]+)""");
            if (gMatch.Success) gCountry = gMatch.Groups[1].Value.ToUpperInvariant();

            if (sfsIp != null || !string.IsNullOrEmpty(gCountry))
            {
                int appears = 0;
                int freq = 0;
                if (sfsIp != null)
                {
                    int.TryParse(MihomoClient.GetStr(sfsIp, "appears"), out appears);
                    int.TryParse(MihomoClient.GetStr(sfsIp, "frequency"), out freq);
                }
                string regCountry = sfsIp != null ? MihomoClient.GetStr(sfsIp, "country").ToUpperInvariant() : "-";

                card5.HeadlineScore = (appears == 0 ? "0 次滥用案底" : ("发现 " + freq + " 次黑记录")) +
                                      (!string.IsNullOrEmpty(gCountry) ? (" · Google识为 " + gCountry) : "");
                card5.Level = (appears == 0 && gCountry != "CN" && gCountry != "HK") ? "ok" : (appears > 0 ? "bad" : "warn");
                card5.Add("StopForumSpam 案底", appears == 0 ? "未检出任何垃圾注册/恶意灌水举报 (0 次)" : string.Format("检出风险记录！累计被举报 {0} 次", freq));
                card5.Add("Google 官方定位", string.IsNullOrEmpty(gCountry) ? "未能读取" : (gCountry + ((gCountry == "CN" || gCountry == "HK") ? "（锁区警告！）" : "（反重力/Gemini 正常支持）")));
                card5.Add("WHOIS 原始注册国", string.IsNullOrEmpty(regCountry) ? "-" : (regCountry + "（若与实际落地国不同，即为广播 IP 的成因）"));
            }
            else
            {
                card5.HeadlineScore = "拉取失败";
                card5.Level = "neutral";
                card5.Add("状态", "未能连接滥用库接口");
            }
            rep.Cards.Add(card5);

            // ---------------- 组装卡片 6：ip-api + EDNS 双通道实时防泄漏报告 ----------------
            SourceCardReport card6 = new SourceCardReport
            {
                SourceName = "6. ip-api 链路属性 & EDNS 实时防泄漏实测",
                RoleHint = "当场发随机一次性域名实测你的浏览器代理与 TUN 后台是否把 DNS 漏给国内运营商"
            };
            Dictionary<string, object> ednsTunObj = ednsTunTask.Result.Code == 200 ? MihomoClient.GetDict(MihomoClient.ParseJsonObj(ednsTunTask.Result.Body), "dns") : null;
            Dictionary<string, object> ednsSysObj = ednsSysTask.Result.Code == 200 ? MihomoClient.GetDict(MihomoClient.ParseJsonObj(ednsSysTask.Result.Body), "dns") : null;

            string tunDnsIp = MihomoClient.GetStr(ednsTunObj, "ip");
            string tunDnsGeo = MihomoClient.GetStr(ednsTunObj, "geo");
            string sysDnsIp = MihomoClient.GetStr(ednsSysObj, "ip");
            string sysDnsGeo = MihomoClient.GetStr(ednsSysObj, "geo");

            bool tunLeak = Regex.IsMatch(tunDnsGeo ?? "", @"China|Beijing|Shanghai|Guangdong|Unicom|Telecom|CMCC|Chinanet", RegexOptions.IgnoreCase);
            bool sysLeak = Regex.IsMatch(sysDnsGeo ?? "", @"China|Beijing|Shanghai|Guangdong|Unicom|Telecom|CMCC|Chinanet", RegexOptions.IgnoreCase);
            rep.DnsLeakDetected = tunLeak || sysLeak;

            if (!string.IsNullOrEmpty(tunDnsGeo) || !string.IsNullOrEmpty(sysDnsGeo))
            {
                if (tunLeak && !sysLeak)
                {
                    rep.DnsSummary = "⚠️ 浏览器通道已无泄漏，但 TUN 检出 Windows 无线网卡并发抢答泄漏（去 Clash Verge「设置 → 虚拟网卡右侧齿轮」开启「严格路由」即可根治）";
                }
                else if (rep.DnsLeakDetected)
                {
                    rep.DnsSummary = "⚠️ 检出国内 DNS 抢答泄漏（请在 Clash Verge 订阅页点「刷新」，并在设置中开启虚拟网卡「严格路由」）";
                }
                else
                {
                    rep.DnsSummary = "✅ 双通道均未发现 DNS 泄漏（解析出口: " + (!string.IsNullOrEmpty(tunDnsGeo) ? tunDnsGeo : sysDnsGeo) + "）";
                }
            }
            else
            {
                rep.DnsSummary = "DNS 探针超时，可点击右上角重新实测";
            }

            bool ipapiProxy = MihomoClient.GetBool(ipapiObj, "proxy");
            bool ipapiHost = MihomoClient.GetBool(ipapiObj, "hosting");
            bool ipapiMob = MihomoClient.GetBool(ipapiObj, "mobile");

            card6.HeadlineScore = rep.DnsLeakDetected ? "疑似 DNS 泄漏" : (ipapiProxy ? "检出公开代理标记" : "DNS 无泄漏 · 公开代理未检出");
            card6.Level = (rep.DnsLeakDetected || ipapiProxy) ? "warn" : "ok";
            card6.Add("TUN 通道 DNS 解析器", !string.IsNullOrEmpty(tunDnsIp) ? string.Format("{0} · {1}{2}", tunDnsIp, tunDnsGeo, tunLeak ? " [国内泄漏!]" : " [境外安全]") : "探测超时");
            card6.Add("7897 浏览器通道 DNS", !string.IsNullOrEmpty(sysDnsIp) ? string.Format("{0} · {1}{2}", sysDnsIp, sysDnsGeo, sysLeak ? " [国内泄漏!]" : " [境外安全]") : "探测超时");
            card6.Add("ip-api 公开代理黑名单", ipapiProxy ? "检出 (proxy: true)" : "未检出 (proxy: false)");
            card6.Add("ip-api 机房 / 蜂窝网", string.Format("机房托管: {0}  |  移动蜂窝网: {1}", ipapiHost ? "是" : "否", ipapiMob ? "是" : "否"));
            card6.Add("ip-api 登记运营商", MihomoClient.GetStr(ipapiObj, "as") + " (" + MihomoClient.GetStr(ipapiObj, "isp") + ")");
            rep.Cards.Add(card6);

            rep.SummaryLine = string.Format("当前节点「{0}」  |  真实出口 IP：{1}  |  {2}",
                string.IsNullOrEmpty(rep.ActiveNode) ? "-" : rep.ActiveNode,
                string.IsNullOrEmpty(rep.ExitIp) ? "未获取" : rep.ExitIp,
                rep.DnsSummary);

            return rep;
        }
    }
}
