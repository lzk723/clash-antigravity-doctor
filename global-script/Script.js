// ============================================================
// Clash Verge 全局扩展脚本 · 唯一总开关 + 防直连泄漏 + AI防锁区 + 独立无感体检通道
// ------------------------------------------------------------
// 核心设计目标（实用主义单一主轴）：
//   1. 自动识别订阅真正的「主节点组」（如 节点选择 / 代理选择 / 订阅同名主组），排在第一张卡片；
//   2. 主开关组剔除 DIRECT / REJECT / 流量广告假节点 / 自动测速组，锁死为你选定的固定出口，
//      并将非港澳节点排在前面（新导入订阅默认即落入支持 AI 的地区）；
//   3. 保护本机 127.0.0.1 与局域网直连后，将反重力进程、10 个查 IP 网站及 MATCH 兜底统一指向主开关组；
//   4. 让海外常规组与 AI 组（Google / OpenAI / Claude / Bing / YouTube / 全球代理等）默认统一跟随主开关组，
//      同时清洗所有自动测速组里的假节点与香港/澳门节点，杜绝后台测速偷跳香港锁区；
//   5. 保留国内流量直连（缺失 GEOIP,CN 时自动补齐），国内访问不耗代理流量；
//   6. 内置 4 条仅绑定本机回环（127.0.0.1:17891-17894）的隐藏探测通道（hidden: true），
//      供「Clash节点体检」并发探测各节点真实出口 IP，全程绝不触碰主开关组，杜绝扫描时全局 IP 跳变。
// ============================================================

function main(config, profileName) {
  if (!config || typeof config !== 'object') return config;

  const PROBE_WORKERS = [
    { listener: 'nc-probe-1', group: '__NC_PROBE_1__', port: 17891 },
    { listener: 'nc-probe-2', group: '__NC_PROBE_2__', port: 17892 },
    { listener: 'nc-probe-3', group: '__NC_PROBE_3__', port: 17893 },
    { listener: 'nc-probe-4', group: '__NC_PROBE_4__', port: 17894 }
  ];
  const isProbeGroupName = (n) => /^__NC_PROBE_\d+__$/i.test(String(n || '').trim());
  const isProbeListenerName = (n) => /^nc-probe-\d+$/i.test(String(n || '').trim());

  const rules = (Array.isArray(config.rules) ? config.rules : []).filter(
    (r) => !(typeof r === 'string' && /^IN-NAME\s*,\s*nc-probe-\d+\s*,/i.test(r.trim()))
  );
  const groups = (Array.isArray(config['proxy-groups']) ? config['proxy-groups'] : []).filter(
    (g) => g && !isProbeGroupName(g.name)
  );
  const proxies = Array.isArray(config.proxies) ? config.proxies : [];

  const proxyNames = new Set(
    proxies.map((p) => (p && p.name ? String(p.name).trim() : '')).filter(Boolean)
  );
  const groupMap = new Map();
  for (const g of groups) {
    if (g && g.name) groupMap.set(String(g.name).trim(), g);
  }

  const isDirective = (n) => /^(DIRECT|REJECT|REJECT-DROP|PASS)$/i.test(String(n || '').trim());
  const isInfoNode = (n) =>
    /剩余|到期|官网|套餐|流量|群|通知|公告|防走失|客服|网址|订阅|重置|失联|备用网址|使用说明/i.test(String(n || ''));
  const isHkMoNode = (n) =>
    /香港|\bHK\b|HKT|HKG|Hong\s*Kong|澳门|\bMO\b|Macau/i.test(String(n || ''));
  const isJpNode = (n) => /日本|\bJP\b|Japan|Tokyo|Osaka|东京|大阪/i.test(String(n || ''));
  const orderNonHkFirst = (arr) => {
    const nonHk = arr.filter((n) => !isHkMoNode(n));
    const hk = arr.filter((n) => isHkMoNode(n));
    const jpFirst = nonHk.filter((n) => isJpNode(n));
    const restNonHk = nonHk.filter((n) => !isJpNode(n));
    return [...jpFirst, ...restNonHk, ...hk];
  };
  const isRealProxy = (n) => proxyNames.has(String(n || '').trim());
  const isAutoGroupObj = (g) =>
    !!g && (g.type === 'url-test' || g.type === 'fallback' || g.type === 'load-balance');
  const isAutoGroup = (n) => isAutoGroupObj(groupMap.get(String(n || '').trim()));

  // 判断是否为国内/直连属性分组（不应改写为默认走代理）
  const isDomesticGroupName = (name) =>
    /直连|国内|本土|大陆|中国|\bCN\b|Direct|广告|拦截|Reject|哔哩|Bilibili|抖音|Douyin|网易|NetEase|Apple|苹果|微软|Microsoft|Steam|磁力|Download/i.test(
      String(name || '')
    );
  // 判断是否为明确需要防锁区的 AI 业务分组
  const isAiGroupName = (name) =>
    /OpenAI|ChatGPT|Claude|Gemini|Copilot|Bing|\bAI\b|Anthropic/i.test(String(name || ''));
  // 判断是否为兜底性质的附属分组
  const isFallbackWrapperName = (name) =>
    /漏网之鱼|Final|兜底|Fallback|Match/i.test(String(name || ''));

  // ---------- 1. 统计各分组被其他分组引用的次数，识别真正的「主开关组」 ----------
  const refCount = new Map();
  for (const g of groups) {
    if (!g || !Array.isArray(g.proxies)) continue;
    for (const item of g.proxies) {
      const target = String(item || '').trim();
      if (groupMap.has(target) && target !== g.name) {
        refCount.set(target, (refCount.get(target) || 0) + 1);
      }
    }
  }

  const hasConcreteNodes = (g) =>
    ((g.proxies || []).some((n) => isRealProxy(n) && !isInfoNode(n))) ||
    (Array.isArray(g.use) && g.use.length > 0);

  const selectCandidates = groups.filter(
    (g) =>
      g &&
      g.type === 'select' &&
      !isDomesticGroupName(g.name) &&
      hasConcreteNodes(g)
  );

  const scoreCandidate = (g) => {
    let score = (refCount.get(g.name) || 0) * 100;
    if (/^(节点选择|选择节点|代理选择|手动切换|手动选择|Default Proxy|Proxy|PROXY|总出口)$/i.test(g.name)) {
      score += 50;
    }
    if (profileName && String(g.name).trim() === String(profileName).trim()) {
      score += 60;
    }
    if (isFallbackWrapperName(g.name)) {
      score -= 80; // 漏网之鱼等属于下游消费组，有真正主组时不喧宾夺主
    }
    score += Math.min((g.proxies || []).filter(isRealProxy).length, 40);
    return score;
  };

  selectCandidates.sort((a, b) => scoreCandidate(b) - scoreCandidate(a));

  let mainGroup = selectCandidates[0] || null;
  if (!mainGroup) {
    const cleanAll = [...proxyNames].filter((n) => !isInfoNode(n));
    const ordered = orderNonHkFirst(cleanAll);
    mainGroup = {
      name: '节点选择',
      type: 'select',
      proxies: ordered.length ? ordered : ['DIRECT']
    };
    groups.unshift(mainGroup);
    groupMap.set(mainGroup.name, mainGroup);
  }

  // ---------- 2. 清洗并固化主开关组（纯真实节点、无自动跳组、非港澳排前面） ----------
  {
    const rawMembers = Array.isArray(mainGroup.proxies) ? mainGroup.proxies : [];
    const seen = new Set();
    const concrete = [];
    for (const raw of rawMembers) {
      const name = String(raw || '').trim();
      if (!name || seen.has(name)) continue;
      if (isDirective(name) || isInfoNode(name) || groupMap.has(name)) continue;
      if (!isRealProxy(name)) continue;
      seen.add(name);
      concrete.push(name);
    }
    if (!concrete.length && !(Array.isArray(mainGroup.use) && mainGroup.use.length > 0)) {
      for (const n of proxyNames) {
        if (!isInfoNode(n) && !seen.has(n)) {
          seen.add(n);
          concrete.push(n);
        }
      }
    }
    const ordered = orderNonHkFirst(concrete);
    if (ordered.length > 0) {
      mainGroup.proxies = ordered;
    } else if (!(Array.isArray(mainGroup.use) && mainGroup.use.length > 0)) {
      mainGroup.proxies = ['DIRECT'];
    }
  }

  // ---------- 3. 清洗自动测速/故障转移组（去假节点 + 去港澳防后台偷跳锁区） ----------
  for (const g of groups) {
    if (!g || g === mainGroup || !Array.isArray(g.proxies)) continue;
    if (!isAutoGroupObj(g)) continue;

    const clean = g.proxies
      .map((n) => String(n || '').trim())
      .filter((n) => n && !isInfoNode(n) && !isDirective(n) && (isRealProxy(n) || groupMap.has(n)));

    const explicitlyHkGroup = /香港|\bHK\b|澳门|\bMO\b/i.test(g.name);
    const nonHk = explicitlyHkGroup ? clean : clean.filter((n) => !isHkMoNode(n));
    const finalList = nonHk.length > 0 ? nonHk : clean;
    if (finalList.length > 0) {
      g.proxies = [...new Set(finalList)];
    } else if (!(Array.isArray(g.use) && g.use.length > 0)) {
      g.proxies = [mainGroup.name];
    }
  }

  // ---------- 4. 规范其余手动分组：去假节点，海外与 AI 组默认统一跟随主开关组 ----------
  const chainsToMain = (groupName, depth = 0) => {
    if (depth > 4) return false;
    if (groupName === mainGroup.name) return true;
    const target = groupMap.get(groupName);
    if (!target || target.type !== 'select' || !Array.isArray(target.proxies) || !target.proxies.length) {
      return false;
    }
    return chainsToMain(String(target.proxies[0] || '').trim(), depth + 1);
  };

  // 先处理被其它组引用的中间层分组（如「流媒体」「全球代理」），再处理叶节点分组
  const otherSelectGroups = groups
    .filter((g) => g && g !== mainGroup && g.type === 'select' && Array.isArray(g.proxies))
    .sort((a, b) => (refCount.get(b.name) || 0) - (refCount.get(a.name) || 0));

  for (const g of otherSelectGroups) {
    const domestic =
      isDomesticGroupName(g.name) ||
      (String((g.proxies || [])[0] || '').trim() === 'DIRECT' &&
        !isFallbackWrapperName(g.name) &&
        !isAiGroupName(g.name));

    let list = g.proxies
      .map((n) => String(n || '').trim())
      .filter((n) => n && !isInfoNode(n) && (isDirective(n) || isRealProxy(n) || groupMap.has(n)));

    if (domestic) {
      g.proxies = list.length ? [...new Set(list)] : ['DIRECT'];
      continue;
    }

    // 海外组 / AI 组 / 漏网之鱼组
    if (isFallbackWrapperName(g.name)) {
      list = list.filter((n) => !isDirective(n) && !isAutoGroup(n));
    } else if (isAiGroupName(g.name)) {
      list = list.filter((n) => !isDirective(n) && !isHkMoNode(n));
    }

    const first = list[0] || '';
    if (!chainsToMain(first)) {
      list = [mainGroup.name, ...list.filter((n) => n !== mainGroup.name)];
    }
    g.proxies = list.length ? [...new Set(list)] : [mainGroup.name];
  }

  // ---------- 5. 主开关组排到第一张卡片；冗余的漏网之鱼移到末尾避免误点 ----------
  const mainIdx = groups.indexOf(mainGroup);
  if (mainIdx > 0) {
    groups.splice(mainIdx, 1);
    groups.unshift(mainGroup);
  }
  for (let i = groups.length - 1; i >= 1; i--) {
    if (groups[i] && isFallbackWrapperName(groups[i].name)) {
      const [fg] = groups.splice(i, 1);
      groups.push(fg);
    }
  }

  // ---------- 6. 注入 4 条独立隐藏节点体检通道（仅监听 127.0.0.1，UI 隐藏，不触碰主开关组） ----------
  const hasAnySource =
    proxyNames.size > 0 ||
    (config['proxy-providers'] && Object.keys(config['proxy-providers']).length > 0);
  for (const w of PROBE_WORKERS) {
    if (hasAnySource) {
      groups.push({
        name: w.group,
        type: 'select',
        hidden: true,
        'include-all': true
      });
    } else {
      groups.push({
        name: w.group,
        type: 'select',
        hidden: true,
        proxies: ['DIRECT']
      });
    }
  }

  const existingListeners = (Array.isArray(config.listeners) ? config.listeners : []).filter(
    (l) => l && !isProbeListenerName(l.name)
  );
  config.listeners = [
    ...existingListeners,
    ...PROBE_WORKERS.map((w) => ({
      name: w.listener,
      type: 'mixed',
      port: w.port,
      listen: '127.0.0.1',
      proxy: w.group
    }))
  ];

  // ---------- 7. 规则整编：探针专道 -> 本地回环保护 -> 反重力与查 IP 走主组 -> 国内直连 -> MATCH 走主组 ----------
  let matchFound = false;
  for (let i = 0; i < rules.length; i++) {
    if (typeof rules[i] !== 'string') continue;
    if (/^MATCH\s*,/i.test(rules[i].trim())) {
      rules[i] = 'MATCH,' + mainGroup.name;
      matchFound = true;
    }
  }
  if (!matchFound) {
    rules.push('MATCH,' + mainGroup.name);
  }

  const hasCnGeo = rules.some(
    (r) => typeof r === 'string' && /^GEOIP\s*,\s*CN\s*,/i.test(r.trim())
  );
  if (!hasCnGeo) {
    const mi = rules.findIndex((r) => typeof r === 'string' && /^MATCH\s*,/i.test(r.trim()));
    rules.splice(mi >= 0 ? mi : rules.length, 0, 'GEOIP,CN,DIRECT');
  }

  const prependRules = [
    // 第零层：节点体检专用本地入站强制绑定各自隐藏探针组（不影响本机任何正常流量）
    ...PROBE_WORKERS.map((w) => `IN-NAME,${w.listener},${w.group}`),

    // 第一层：本机回环与局域网强制直连（保护反重力内部 IPC 与本地服务绝不被代理误拦）
    'IP-CIDR,127.0.0.0/8,DIRECT,no-resolve',
    'IP-CIDR,10.0.0.0/8,DIRECT,no-resolve',
    'IP-CIDR,172.16.0.0/12,DIRECT,no-resolve',
    'IP-CIDR,192.168.0.0/16,DIRECT,no-resolve',
    'IP-CIDR6,::1/128,DIRECT,no-resolve',
    'GEOIP,lan,DIRECT,no-resolve',

    // 第二层：反重力与桌面 AI 客户端进程及全部核心域名统一跟随主开关组（防漏配规则集或分流跑偏）
    'PROCESS-NAME,Antigravity.exe,' + mainGroup.name,
    'PROCESS-NAME,language_server.exe,' + mainGroup.name,
    'PROCESS-NAME,language_server_windows_x64.exe,' + mainGroup.name,
    'PROCESS-NAME,agy.exe,' + mainGroup.name,
    'PROCESS-NAME,ChatGPT.exe,' + mainGroup.name,
    'PROCESS-NAME,codex.exe,' + mainGroup.name,
    'DOMAIN-SUFFIX,antigravity.google,' + mainGroup.name,
    'DOMAIN,aicode.googleapis.com,' + mainGroup.name,
    'DOMAIN,daily-cloudcode-pa.googleapis.com,' + mainGroup.name,
    'DOMAIN,cloudcode-pa.googleapis.com,' + mainGroup.name,
    'DOMAIN-SUFFIX,googleapis.com,' + mainGroup.name,
    'DOMAIN-SUFFIX,chatgpt.com,' + mainGroup.name,
    'DOMAIN-SUFFIX,openai.com,' + mainGroup.name,
    'DOMAIN-SUFFIX,oaistatic.com,' + mainGroup.name,
    'DOMAIN-SUFFIX,oaiusercontent.com,' + mainGroup.name,
    'DOMAIN-SUFFIX,claude.ai,' + mainGroup.name,
    'DOMAIN-SUFFIX,anthropic.com,' + mainGroup.name,

    // 第三层：境外加密 DoH 解析器与常见查 IP / 纯净度检测网站强制走主开关组（根治 DNS 泄漏）
    'IP-CIDR,1.1.1.1/32,' + mainGroup.name + ',no-resolve',
    'IP-CIDR,1.0.0.1/32,' + mainGroup.name + ',no-resolve',
    'IP-CIDR,8.8.8.8/32,' + mainGroup.name + ',no-resolve',
    'IP-CIDR,8.8.4.4/32,' + mainGroup.name + ',no-resolve',
    'DOMAIN-SUFFIX,ip.sb,' + mainGroup.name,
    'DOMAIN-SUFFIX,ipinfo.io,' + mainGroup.name,
    'DOMAIN-SUFFIX,ip-api.com,' + mainGroup.name,
    'DOMAIN-SUFFIX,ipify.org,' + mainGroup.name,
    'DOMAIN-SUFFIX,ipapi.co,' + mainGroup.name,
    'DOMAIN-SUFFIX,ipwho.is,' + mainGroup.name,
    'DOMAIN-SUFFIX,ippure.com,' + mainGroup.name,
    'DOMAIN-SUFFIX,ping0.cc,' + mainGroup.name,
    'DOMAIN-SUFFIX,scamalytics.com,' + mainGroup.name,
    'DOMAIN-SUFFIX,proxycheck.io,' + mainGroup.name,
    'DOMAIN-SUFFIX,getipintel.net,' + mainGroup.name,
    'DOMAIN-SUFFIX,stopforumspam.org,' + mainGroup.name,
    'DOMAIN-SUFFIX,browserleaks.com,' + mainGroup.name,
    'DOMAIN-SUFFIX,ipleak.net,' + mainGroup.name,
    'DOMAIN-SUFFIX,whatismyipaddress.com,' + mainGroup.name,
    'DOMAIN-SUFFIX,ifconfig.me,' + mainGroup.name,
    'DOMAIN-SUFFIX,icanhazip.com,' + mainGroup.name,
    'DOMAIN-SUFFIX,myip.com,' + mainGroup.name
  ];

  // ---------- 8. 开启域名嗅探目标覆写（防先开软件/短暂断网期间缓存国内污染 IP 导致重开代理后仍连不上） ----------
  const prevSniffer = config.sniffer && typeof config.sniffer === 'object' ? config.sniffer : {};
  const prevSkip = Array.isArray(prevSniffer['skip-domain']) ? prevSniffer['skip-domain'] : [];
  config.sniffer = {
    ...prevSniffer,
    enable: true,
    'override-destination': true,
    sniff: prevSniffer.sniff || {
      HTTP: { ports: [80, '8080-8880'], 'override-destination': true },
      TLS: { ports: [443, 8443] },
      QUIC: { ports: [443, 8443] }
    },
    'skip-domain': [...new Set([...prevSkip, 'Mijia Cloud', '+.push.apple.com', 'mtalk.google.com'])]
  };

  // ---------- 9. 防 DNS 泄漏加固：剔除易被国内运营商劫持的明文 53，境外 DoH 强制走代理隧道 ----------
  const prevDns = config.dns && typeof config.dns === 'object' ? config.dns : {};
  const prevPolicy =
    prevDns['nameserver-policy'] && typeof prevDns['nameserver-policy'] === 'object'
      ? { ...prevDns['nameserver-policy'] }
      : {};
  const cnDoh = ['https://223.5.5.5/dns-query', 'https://doh.pub/dns-query'];
  if (!prevPolicy['geosite:cn,private'] && !prevPolicy['geosite:cn']) {
    prevPolicy['geosite:cn,private'] = cnDoh;
  }
  config.dns = {
    ...prevDns,
    enable: true,
    ipv6: false,
    'enhanced-mode': prevDns['enhanced-mode'] || 'fake-ip',
    'respect-rules': true,
    'default-nameserver':
      Array.isArray(prevDns['default-nameserver']) && prevDns['default-nameserver'].length
        ? prevDns['default-nameserver']
        : ['223.5.5.5', '119.29.29.29'],
    'proxy-server-nameserver':
      Array.isArray(prevDns['proxy-server-nameserver']) && prevDns['proxy-server-nameserver'].length
        ? prevDns['proxy-server-nameserver']
        : cnDoh,
    'nameserver-policy': prevPolicy,
    nameserver: ['https://1.1.1.1/dns-query', 'https://8.8.8.8/dns-query']
  };

  const prependSet = new Set(prependRules);
  const cleanTailRules = rules.filter(
    (r) => !(typeof r === 'string' && prependSet.has(r.trim()))
  );
  config.rules = [...prependRules, ...cleanTailRules];
  config['proxy-groups'] = groups;
  return config;
}
