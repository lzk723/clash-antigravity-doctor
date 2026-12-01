using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ClashAgDoctor
{
    public class NodeReportForm : Form
    {
        private float _dpiScale = 1.0f;
        private Font _fontBase;
        private Font _fontBold;
        private Font _fontTitle;
        private Font _fontCardTitle;
        private Font _fontSmall;
        private Font _fontMono;

        private Label _lblTime;
        private Button _btnRefresh;
        private Button _btnCopy;
        private CardPanel _pnlSummary;
        private Label _lblSummary;
        private Panel _scrollHost;
        private TableLayoutPanel _cardsGrid;

        private CurrentNodeFullReport _lastReport;
        private bool _busy = false;

        public NodeReportForm(Icon appIcon)
        {
            using (Graphics g = this.CreateGraphics())
            {
                _dpiScale = g.DpiX / 96f;
                if (_dpiScale < 1f) _dpiScale = 1f;
            }

            _fontBase = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Regular);
            _fontBold = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Bold);
            _fontTitle = new Font("Microsoft YaHei UI", 12.2f, FontStyle.Bold);
            _fontCardTitle = new Font("Microsoft YaHei UI", 9.8f, FontStyle.Bold);
            _fontSmall = new Font("Microsoft YaHei UI", 8.3f, FontStyle.Regular);
            _fontMono = new Font("Consolas", 9.2f, FontStyle.Bold);

            this.Text = "当前节点 · 多源纯净度评分与 DNS 防泄漏汇总报告";
            if (appIcon != null) this.Icon = appIcon;
            this.Font = _fontBase;
            this.BackColor = Color.FromArgb(244, 246, 249);
            this.ForeColor = Color.FromArgb(31, 35, 40);
            this.StartPosition = FormStartPosition.CenterParent;
            this.MinimumSize = new Size(S(940), S(640));
            this.Size = new Size(S(1120), S(780));
            this.DoubleBuffered = true;

            BuildUi();

            this.Shown += async delegate
            {
                await RunInspectAsync();
            };
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        private Button MakeBtn(string text, bool primary)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.FlatStyle = FlatStyle.Flat;
            b.Cursor = Cursors.Hand;
            b.Padding = new Padding(S(10), S(3), S(10), S(3));
            b.MinimumSize = new Size(S(80), S(31));
            if (primary)
            {
                b.BackColor = Color.FromArgb(37, 99, 235);
                b.ForeColor = Color.White;
                b.FlatAppearance.BorderColor = Color.FromArgb(37, 99, 235);
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(29, 78, 216);
                b.Font = _fontBold;
            }
            else
            {
                b.BackColor = Color.White;
                b.ForeColor = Color.FromArgb(31, 35, 40);
                b.FlatAppearance.BorderColor = Color.FromArgb(209, 213, 219);
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(249, 250, 251);
                b.Font = _fontBase;
            }
            return b;
        }

        private void BuildUi()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(S(16), S(12), S(16), S(12));
            root.ColumnCount = 1;
            root.RowCount = 4;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Header
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Summary Banner
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // 6 Cards Scroll
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Footer Web Links

            // 0. Header
            TableLayoutPanel head = new TableLayoutPanel();
            head.Dock = DockStyle.Fill;
            head.AutoSize = true;
            head.ColumnCount = 2;
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            FlowLayoutPanel titleStack = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                AutoSize = true,
                Margin = new Padding(0)
            };
            FlowLayoutPanel titleLine = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            Label lblTitle = new Label { Text = "当前节点 · 多源纯净度与链路客观汇总报告", Font = _fontTitle, AutoSize = true, Margin = new Padding(0, 0, S(10), 0) };
            _lblTime = new Label { Text = "正在实时拉取…", Font = _fontSmall, ForeColor = Color.FromArgb(107, 114, 128), AutoSize = true, Margin = new Padding(0, S(5), 0, 0) };
            titleLine.Controls.Add(lblTitle);
            titleLine.Controls.Add(_lblTime);

            Label lblSub = new Label
            {
                Text = "软件自身不编造任何主观综合分，直接并发拉取 6 家不同侧重点的权威评分源/风控库与 EDNS 防泄漏探针原始结果供横向比对。",
                Font = _fontSmall,
                ForeColor = Color.FromArgb(107, 114, 128),
                AutoSize = true,
                Margin = new Padding(0, S(2), 0, 0)
            };
            titleStack.Controls.Add(titleLine);
            titleStack.Controls.Add(lblSub);

            FlowLayoutPanel topBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, S(4), 0, 0) };
            _btnRefresh = MakeBtn("重新实测当前节点", true);
            _btnRefresh.Margin = new Padding(0, 0, S(8), 0);
            _btnCopy = MakeBtn("复制文本报告", false);
            _btnCopy.Margin = new Padding(0);

            _btnRefresh.Click += async delegate { await RunInspectAsync(); };
            _btnCopy.Click += delegate
            {
                if (_lastReport != null)
                {
                    Clipboard.SetText(_lastReport.ToPlainText());
                    MessageBox.Show(this, "完整六源对照报告已复制到剪贴板！", "已复制", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
            topBtns.Controls.Add(_btnRefresh);
            topBtns.Controls.Add(_btnCopy);

            head.Controls.Add(titleStack, 0, 0);
            head.Controls.Add(topBtns, 1, 0);
            root.Controls.Add(head, 0, 0);

            // 1. Summary Strip
            _pnlSummary = new CardPanel();
            _pnlSummary.Dock = DockStyle.Fill;
            _pnlSummary.AutoSize = true;
            _pnlSummary.Padding = new Padding(S(12), S(9), S(12), S(9));
            _pnlSummary.Margin = new Padding(0, S(8), 0, S(10));
            _pnlSummary.BackColor = Color.FromArgb(238, 244, 255);
            _pnlSummary.BorderColor = Color.FromArgb(191, 219, 254);

            _lblSummary = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                Font = _fontBold,
                ForeColor = Color.FromArgb(30, 64, 175),
                Text = "正在通过当前真实网络并发查询 IPPure、Scamalytics、ProxyCheck.io、GetIPIntel、StopForumSpam 与 EDNS 防泄漏接口…"
            };
            _pnlSummary.Controls.Add(_lblSummary);
            root.Controls.Add(_pnlSummary, 0, 1);

            // 2. Scrollable 2x3 Cards Container
            _scrollHost = new Panel();
            _scrollHost.Dock = DockStyle.Fill;
            _scrollHost.AutoScroll = true;
            _scrollHost.Margin = new Padding(0);

            _cardsGrid = new TableLayoutPanel();
            _cardsGrid.Dock = DockStyle.Top;
            _cardsGrid.AutoSize = true;
            _cardsGrid.ColumnCount = 2;
            _cardsGrid.RowCount = 3;
            _cardsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            _cardsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            _scrollHost.Controls.Add(_cardsGrid);
            root.Controls.Add(_scrollHost, 0, 2);

            // 3. Footer Web Shortcut Bar
            CardPanel footCard = new CardPanel();
            footCard.Dock = DockStyle.Fill;
            footCard.AutoSize = true;
            footCard.Padding = new Padding(S(12), S(7), S(12), S(7));
            footCard.Margin = new Padding(0, S(10), 0, 0);

            FlowLayoutPanel footFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            Label lblWeb = new Label
            {
                Text = "在浏览器打开原网站对照（可测 WebRTC / 浏览器指纹）：",
                AutoSize = true,
                ForeColor = Color.FromArgb(107, 114, 128),
                Margin = new Padding(0, S(6), S(8), 0)
            };
            footFlow.Controls.Add(lblWeb);
            footFlow.Controls.Add(MakeWebLinkBtn("IPPure 纯净度网页", "https://ippure.com/"));
            footFlow.Controls.Add(MakeWebLinkBtn("Ping0.cc 风险网页", "https://ping0.cc/"));
            footFlow.Controls.Add(MakeWebLinkBtn("Scamalytics 原网页", null));
            footFlow.Controls.Add(MakeWebLinkBtn("BrowserLeaks DNS检测", "https://browserleaks.com/dns"));
            footCard.Controls.Add(footFlow);
            root.Controls.Add(footCard, 0, 3);

            this.Controls.Add(root);
        }

        private Button MakeWebLinkBtn(string title, string fixedUrl)
        {
            Button b = new Button();
            b.Text = title + " ↗";
            b.AutoSize = true;
            b.FlatStyle = FlatStyle.Flat;
            b.Cursor = Cursors.Hand;
            b.Font = _fontSmall;
            b.BackColor = Color.FromArgb(248, 250, 252);
            b.ForeColor = Color.FromArgb(37, 99, 235);
            b.FlatAppearance.BorderColor = Color.FromArgb(226, 232, 240);
            b.Padding = new Padding(S(6), S(2), S(6), S(2));
            b.Margin = new Padding(0, 0, S(8), 0);
            b.Click += delegate
            {
                string u = fixedUrl;
                if (string.IsNullOrEmpty(u))
                {
                    string ip = (_lastReport != null && !string.IsNullOrEmpty(_lastReport.ExitIp)) ? _lastReport.ExitIp : "";
                    u = "https://scamalytics.com/ip/" + ip;
                }
                try { Process.Start(new ProcessStartInfo(u) { UseShellExecute = true }); } catch { }
            };
            return b;
        }

        private Control BuildSourceCardControl(SourceCardReport card, bool isRightCol)
        {
            CardPanel pnl = new CardPanel();
            pnl.Dock = DockStyle.Fill;
            pnl.AutoSize = true;
            pnl.Padding = new Padding(S(12), S(10), S(12), S(10));
            pnl.Margin = new Padding(0, 0, isRightCol ? 0 : S(10), S(10));

            TableLayoutPanel stack = new TableLayoutPanel();
            stack.Dock = DockStyle.Fill;
            stack.AutoSize = true;
            stack.ColumnCount = 1;
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            // Top Line: Name + Badge
            TableLayoutPanel topBar = new TableLayoutPanel();
            topBar.Dock = DockStyle.Fill;
            topBar.AutoSize = true;
            topBar.ColumnCount = 2;
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Label lblName = new Label { Text = card.SourceName, Font = _fontCardTitle, AutoSize = true, Margin = new Padding(0, S(2), 0, 0) };
            Label lblBadge = new Label
            {
                Text = card.HeadlineScore ?? "-",
                Font = _fontBold,
                AutoSize = true,
                Padding = new Padding(S(8), S(2), S(8), S(2)),
                Margin = new Padding(0)
            };

            if (card.Level == "ok")
            {
                lblBadge.BackColor = Color.FromArgb(232, 247, 238);
                lblBadge.ForeColor = Color.FromArgb(21, 128, 61);
            }
            else if (card.Level == "warn")
            {
                lblBadge.BackColor = Color.FromArgb(255, 244, 229);
                lblBadge.ForeColor = Color.FromArgb(180, 83, 9);
            }
            else if (card.Level == "bad")
            {
                lblBadge.BackColor = Color.FromArgb(253, 236, 236);
                lblBadge.ForeColor = Color.FromArgb(185, 28, 28);
            }
            else
            {
                lblBadge.BackColor = Color.FromArgb(241, 245, 249);
                lblBadge.ForeColor = Color.FromArgb(71, 85, 105);
            }

            topBar.Controls.Add(lblName, 0, 0);
            topBar.Controls.Add(lblBadge, 1, 0);
            stack.Controls.Add(topBar, 0, 0);

            // Hint
            Label lblHint = new Label
            {
                Text = card.RoleHint ?? "",
                Font = _fontSmall,
                ForeColor = Color.FromArgb(107, 114, 128),
                AutoSize = true,
                Margin = new Padding(0, S(4), 0, S(6))
            };
            stack.Controls.Add(lblHint, 0, 1);

            // Divider
            Panel line = new Panel { Height = 1, Dock = DockStyle.Fill, BackColor = Color.FromArgb(235, 238, 243), Margin = new Padding(0, 0, 0, S(6)) };
            stack.Controls.Add(line, 0, 2);

            // KV table
            TableLayoutPanel kvTbl = new TableLayoutPanel();
            kvTbl.Dock = DockStyle.Fill;
            kvTbl.AutoSize = true;
            kvTbl.ColumnCount = 2;
            kvTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(138)));
            kvTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            int rIdx = 0;
            foreach (KeyValuePair<string, string> kv in card.Fields)
            {
                Label lk = new Label
                {
                    Text = kv.Key,
                    Font = _fontSmall,
                    ForeColor = Color.FromArgb(100, 116, 139),
                    AutoSize = true,
                    Margin = new Padding(0, S(2), S(6), S(3))
                };
                Label lv = new Label
                {
                    Text = kv.Value,
                    Font = _fontBase,
                    ForeColor = Color.FromArgb(30, 41, 59),
                    AutoSize = true,
                    Margin = new Padding(0, S(2), 0, S(3))
                };
                if (kv.Value.Contains("[国内泄漏!]") || kv.Value.Contains("锁区警告"))
                {
                    lv.ForeColor = Color.FromArgb(185, 28, 28);
                    lv.Font = _fontBold;
                }
                else if (kv.Value.Contains("[境外安全]") || kv.Value.Contains("未检出") || kv.Value.Contains("正常支持"))
                {
                    lv.ForeColor = Color.FromArgb(21, 128, 61);
                }
                kvTbl.Controls.Add(lk, 0, rIdx);
                kvTbl.Controls.Add(lv, 1, rIdx);
                rIdx++;
            }

            stack.Controls.Add(kvTbl, 0, 3);
            pnl.Controls.Add(stack);
            return pnl;
        }

        private async Task RunInspectAsync()
        {
            if (_busy) return;
            _busy = true;
            _btnRefresh.Enabled = false;
            _btnCopy.Enabled = false;
            string oldTxt = _btnRefresh.Text;
            _btnRefresh.Text = "正在拉取六源数据…";
            _lblSummary.Text = "正在通过本机当前真实网络并发拉取 6 家数据源与双路 DNS 泄漏检测，请稍候（约 1~2 秒）…";

            try
            {
                CurrentNodeFullReport rep = await NodePurityInspector.InspectCurrentNodeAsync();
                _lastReport = rep;
                _lblTime.Text = "实测于 " + rep.CheckedAt;
                _lblSummary.Text = rep.SummaryLine;

                if (rep.DnsLeakDetected)
                {
                    _pnlSummary.BackColor = Color.FromArgb(255, 244, 229);
                    _pnlSummary.BorderColor = Color.FromArgb(253, 230, 138);
                    _lblSummary.ForeColor = Color.FromArgb(146, 64, 14);
                }
                else
                {
                    _pnlSummary.BackColor = Color.FromArgb(232, 247, 238);
                    _pnlSummary.BorderColor = Color.FromArgb(187, 247, 208);
                    _lblSummary.ForeColor = Color.FromArgb(21, 128, 61);
                }
                _pnlSummary.Invalidate();

                _cardsGrid.SuspendLayout();
                _cardsGrid.Controls.Clear();
                for (int i = 0; i < rep.Cards.Count; i++)
                {
                    Control cardCtrl = BuildSourceCardControl(rep.Cards[i], (i % 2) == 1);
                    _cardsGrid.Controls.Add(cardCtrl, i % 2, i / 2);
                }
                _cardsGrid.ResumeLayout(true);
            }
            catch (Exception ex)
            {
                _lblSummary.Text = "拉取报告异常: " + ex.Message;
            }
            finally
            {
                _btnRefresh.Text = oldTxt;
                _btnRefresh.Enabled = true;
                _btnCopy.Enabled = (_lastReport != null);
                _busy = false;
            }
        }
    }
}
