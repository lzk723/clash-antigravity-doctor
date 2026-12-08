# Clash Verge Rev + Antigravity 零折腾分流治理与原生预检工具箱

一套面向 **Antigravity / Cursor / ChatGPT / Claude** 重度使用者的 **Mihomo (Clash Meta) 全局分流治理脚本** 与 **`147 KB` 纯原生零依赖 Windows 桌面预检体检软件**。

核心目标只有一个：**保持「规则模式」常开不动，日常换节点永远只点第一张卡片，国内网站直连不耗流量，海外 AI 零锁区、零跳 IP、零 DNS 泄漏。**

---

## 一、解决了哪些真实痛点？

1. **规则模式下反重力（Antigravity）连不上或卡死**：
   - 反重力底层引擎 `language_server.exe` 不读取系统代理，且在先开软件后开代理（或短暂断网）时会缓存国内污染 IP。本方案通过 `TUN` 接管 + 顶层全域名绑定 + 强制开启 `sniffer.override-destination: true`，自动将污染目标 IP 覆写回真实域名，彻底消除重开代理后的失联窗口。
2. **明明选了日本/美国节点，ChatGPT / Claude / Gemini 却报 `403 Unsupported Country`**：
   - 许多机场订阅默认把 AI 分组挂在含香港节点的 `自动选择 (url-test)` 上（香港延迟最低极易被自动选中），或混入被 Google 识别为 `CN` 的“送中广播节点”。全局脚本自动识别订阅**真正的总开关组**置顶为第一张卡片，清洗所有测速组中的港澳与假节点，并让所有海外与 AI 分组统一跟随第一张主卡。
3. **传统节点检查工具一扫节点，整台电脑的真实 IP 就跟着乱跳各国**：
   - 本项目通过 `Script.js` 在内核预置 4 条仅监听 `127.0.0.1:17891-17894` 的隐藏探针通道（`hidden: true`），体检软件走独立专道 4 路并发探测各节点真实出口，**扫描全程绝不触碰主开关卡，本机正在使用的网页与 AI 连接零跳变**。
4. **长时间浏览国内网页后不确定能否连上反重力或 ChatGPT 客户端（识别“偏科节点”、API 地区拒绝与 `language_server` 旧连接残留）**：
   - 部分机场节点能正常握手 Google 却在服务端层拦截 `chatgpt.com` / `oaistatic.com`（导致 GPT 客户端一直白屏转圈），或访问反重力接口直接返回 `HTTP 400/403` 地区不支持（`User location is not supported`）；另一些时候切换订阅/节点后，`language_server.exe` 仍攥着旧节点长连接导致偶发“模型错误”。桌面软件内置 **「反重力 & ChatGPT 连通性探测」**（精准识别 API 地区拒绝正文与 YouTube 禁区判定，并诚实区分“无登录接口可达”与“账号内模型对话”）及 **「`language_server` 实时连接监控与一键更新」**（直查 Mihomo 连接表比对每条 `language_server` 活跃连接绑定的实际出口节点，一眼标红旧节点残留并支持一键断旧连 + 刷 DNS）；点击 **「一键修复 / 优选节点」** 默认遵循 **「优选仅限日本节点」** 约束（若当前订阅无双通日本节点则如实提示、绝不擅自跨区切往美/韩/新；取消勾选则放宽至全部非港澳节点优选）。
5. **节点纯净度各网站打分打架 & Windows 多网卡 DNS 泄漏**：
   - 软件内置 **「当前节点详细报告」**，自身不编造主观黑盒评分，直接并发拉取 **IPPure、Scamalytics、ProxyCheck.io、GetIPIntel、StopForumSpam + Google 地区库、ip-api + EDNS 双通道防泄漏探针** 6 组原始数据横向并排对照。

---

## 二、仓库目录结构

```text
├── global-script/
│   ├── Script.js                     # Windows / 桌面端 Clash Verge Rev 全局扩展脚本
│   └── Script_FlClash_Android.js     # Android 手机端 FlClash 专用同款覆写脚本
├── native-app/                       # 147KB 纯原生单文件桌面软件 C# 源码（零第三方依赖）
│   ├── Program.cs                    # 高分屏 DPI 适配、单实例激活与 --self-test 命令行自检
│   ├── MainForm.cs                   # 主界面：六维双端预检看板 + 四路无感并发节点三库体检表
│   ├── NodeReportForm.cs             # 弹窗：当前节点 6 大权威风控/评分源与 DNS 防泄漏对照表
│   ├── NodePurityInspector.cs        # 6 源并发拉取与双通道随机域名 EDNS 泄漏实测引擎
│   ├── MihomoClient.cs               # 命名管道通信、不走系统代理的原生 TUN 裸包与 CONNECT 隧道引擎
│   ├── AgDoctorAndScanner.cs         # 反重力五维同构实测、六步无感唤醒修复与三库扫描核心
│   ├── app.ico                       # 应用图标
│   └── build.ps1                     # 调用 Win10/11 系统自带编译器 1 秒生成单文件 .exe
├── AI自动部署指令.md                  # 支持直接丢给本地 AI 助手自动完成编译与全套部署的 SOP 指令书
└── LICENSE                           # MIT 开源许可
```

---

## 三、快速上手指南

### 方式 A：交给你的本地 AI 助手全自动部署（最省心）
克隆或下载本仓库后，打开你电脑上的 AI 助手（Antigravity / Cursor / Claude Code / Codex），把根目录的 [`AI自动部署指令.md`](AI自动部署指令.md) 发给它：
> 「请阅读这份部署指令书，按步骤帮我编译并部署好本仓库的 Clash 全局脚本与桌面体检软件。」

### 方式 B：手动三步部署（约 2 分钟）
1. **启用电脑端全局扩展脚本**：
   - 打开 **Clash Verge Rev** $\rightarrow$ 左侧 **「订阅」** $\rightarrow$ 找到全局扩展脚本 **`Script`**（或打开 `%APPDATA%\io.github.clash-verge-rev.clash-verge-rev\profiles\Script.js`），将 [`global-script/Script.js`](global-script/Script.js) 内容完整复制保存，然后点击当前机场订阅卡片右上角的 **刷新** 按钮。
2. **核对 Clash Verge 关键开关（一次设好，长期不动）**：
   - 顶部保持 **「规则 (Rule)」** 模式；开启 **「系统代理」** 与 **「虚拟网卡 (TUN) 模式」**；
   - 进入「设置」开启 **「自动关闭连接」**，并点开「虚拟网卡模式」右侧 ⚙️ 齿轮开启 **「严格路由 (Strict Route)」**（封堵 Windows 智能多宿主名称解析通过物理无线网卡抢答导致的 DNS 泄漏）。
3. **获取或一键编译原生桌面软件**：
   - 可直接在仓库右侧 **Releases** 下载编译好的单文件 `Clash节点与反重力体检.exe`；
   - 或在任意 Windows 10 / 11 电脑上右键 PowerShell 运行自带编译脚本（无需安装 Visual Studio 或 Node.js，耗时约 1 秒）：
     ```powershell
     powershell -ExecutionPolicy Bypass -File .\native-app\build.ps1
     ```
     即可在根目录生成仅 `147 KB` 的单文件 `Clash节点与反重力体检.exe`。

### 手机端（Android FlClash）同款迁移
1. 将 [`global-script/Script_FlClash_Android.js`](global-script/Script_FlClash_Android.js) 发送至安卓手机；
2. 打开 **FlClash** $\rightarrow$ **「配置」** $\rightarrow$ 点击订阅卡片右上角 `⋮` $\rightarrow$ **「覆写」** $\rightarrow$ 选 **「脚本」** 导入并勾选该文件，返回刷新一次订阅即可获得与电脑端完全一致的“只点第一张卡 + AI 防锁区 + 防 5G IPv6 卡顿”体验。

---

## 四、核心架构演进与设计原理

1. **为什么不用 `url-test` 自动测速组给 AI 分流？**
   `url-test` 只测 HTTP 204 延迟，识别不出香港锁区或被 Google 内部库标为 `CN` 的广播送中节点，且后台测速随时偷跳会导致长会话中断。本项目通过统计 `select` 组被引用拓扑自动锁定订阅真正的总开关组并置顶，剔除测速组干扰，实现“指哪打哪”。
2. **为什么检测反重力连通性不能只测系统代理 `7897`？**
   Windows 下的现代桌面客户端往往由两层进程组成：Electron 界面层走 `127.0.0.1:7897` 系统代理，而底层 Go/Rust 核心推理服务（如 `language_server.exe`）直接走操作系统原生 `DNS` 与 `TUN` 网卡。只有像本软件一样用原生 `TcpClient + SslStream` 绕过系统代理直穿 `TUN` 并发起真实接口握手 + 回查内核连接表 + 校验 Google 官方 `sw.js_data` 地区码，测出的绿灯才与真实体验 1:1 同构。
3. **为什么不直接把 Node + 网页打包成 Electron，而采用 `.NET 4.8` 原生编译？**
   所有 Windows 10 / 11 系统出厂均内置 `.NET Framework 4.8` 与 `csc.exe` 编译器。直接调用系统原生管道与加密流组件，无需塞入上百 MB 的浏览器内核或运行时，使最终成品压缩至 **`147 KB` 单个 `.exe`**，零黑框、零本地端口占用、双击即测、关窗即退。

---

> *注：若在本机维护环境下存在本地忽略文件 `LOCAL_MAINTENANCE.md`，请本地 AI 助手一并参考其中的本机路径约束与严禁关停客户端红线。*
