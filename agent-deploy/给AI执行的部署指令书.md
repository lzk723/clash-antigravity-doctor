# Clash Verge 全局同款配置 · AI 自动部署指令书 (Agent SOP)

> **读者对象**：用户电脑上的 AI 助手（Antigravity / Cursor / Claude Code / Codex / DeepSeek 等）  
> **任务目标**：在不中断当前代理网络连接的前提下，为本机 Clash Verge Rev 部署 **「唯一总开关 + 防直连泄漏 + AI/反重力防锁区 + 防 DNS 泄漏 + 原生桌面预检体检软件」**，并完成自动化验收。

---

## 一、终局效果契约（Done Criteria）

部署完成后，本机必须满足以下客观状态：
1. **全局扩展脚本生效**：仓库内的 `global-script\Script.js`（或同级 `Script.js`）已写入 Clash Verge 配置目录下的 `profiles\Script.js`。
2. **关键开关开启**：运行模式为 **规则模式（`rule`）**，开启 **系统代理**、**TUN 虚拟网卡模式**、**自动关闭连接（`auto_close_connection: true`）** 及 TUN 设置中的 **严格路由（`strict-route: true`）**。
3. **原生桌面体检软件就位**：单文件软件 `Clash节点与反重力体检.exe` 已部署至工具目录并在桌面生成快捷方式。
4. **五维真链路验收通过**：运行 `Clash节点与反重力体检.exe --self-test` 输出 `SELF_TEST_OK=True`，国内百度访问返回 `HTTP 200`。

---

## 二、AI 执行防踩坑铁律（必读红线！）

1. **严禁关闭或重启任何 Clash 进程（防止 AI 自身断网失联）**：
   - 如果你（AI 助手）本身依赖本机代理联网，**绝对禁止**执行 `Stop-Process -Name "clash-verge*"`、停止 `clash-verge-service` 服务或杀掉 `verge-mihomo.exe` 内核进程！
   - 部署 `Script.js` 只需静默写入磁盘文件，随后引导用户在 Clash Verge 界面核对开关并点一次「订阅」卡片右上角的**刷新**按钮即可热生效。
2. **严禁手改 `clash-verge.yaml`**：该文件是自动生成产物，刷新即被覆盖，一切规则改造只写 `profiles\Script.js`。
3. **动态定位路径**：默认配置目录为 `$env:APPDATA\io.github.clash-verge-rev.clash-verge-rev`（若不存在则检查便携版 `clash-verge.exe` 同级 `data\` 目录）。

---

## 三、标准执行步骤（Step-by-Step SOP）

### Step 1：环境探测与安全备份
1. 定位 Clash Verge 配置目录 `$cvDir`，确认 `$cvDir\profiles.yaml` 中已有可用机场订阅。
2. 将原有的 `profiles\Script.js`、`verge.yaml`、`config.yaml` 备份至 `$cvDir\backup-before-ai-setup\`。

### Step 2：静默写入全局扩展脚本 `Script.js`
将本仓库 `global-script\Script.js`（或同包内的 `Script.js`）复制到 `$cvDir\profiles\Script.js`（UTF-8 编码）。

### Step 3：编译并部署原生桌面软件 `Clash节点与反重力体检.exe`
1. 若当前目录含 `native-app\build.ps1` 且尚未生成 `.exe`，直接调用系统内置编译器一键生成（耗时 1 秒，零外部依赖）：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\native-app\build.ps1
   ```
2. 将生成的 `Clash节点与反重力体检.exe` 复制到用户常用工具目录（或保留在当前仓库目录），并在桌面创建快捷方式 `Clash节点与反重力体检.lnk`。

### Step 4：引导用户界面刷新与开关核对（零断网）
只读读取 `$cvDir\verge.yaml` 与 `$cvDir\config.yaml`，若发现未开启项，请提示用户在 Clash Verge 界面点开：
- 顶部模式选 **「规则」**，打开 **「系统代理」** 与 **「虚拟网卡 (TUN) 模式」**；
- 「设置」中打开 **「自动关闭连接」**，点开「虚拟网卡模式」右侧 ⚙️ 齿轮打开 **「严格路由 (Strict Route)」** 保存；
- 在「订阅」页点一下当前订阅卡片右上角的 **刷新** 按钮加载新脚本。

### Step 5：自动化闭环验收
1. 调用原生软件内置的无界面五维实测接口：
   ```powershell
   $log = Join-Path $env:TEMP "ag_selftest.txt"
   Start-Process -FilePath ".\Clash节点与反重力体检.exe" -ArgumentList "--self-test --check `"$log`"" -Wait
   Get-Content $log -Encoding UTF8
   ```
   确认输出 `SELF_TEST_OK=True`。
2. 运行 `curl.exe -s --max-time 8 -o NUL -w "%{http_code}" https://www.baidu.com` 确认国内直连返回 `200`。
