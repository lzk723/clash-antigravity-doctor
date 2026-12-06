using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ClashAgDoctor
{
    public class BufferedGrid : DataGridView
    {
        public BufferedGrid()
        {
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }
    }

    public class CardPanel : Panel
    {
        public Color BorderColor = Color.FromArgb(226, 232, 240);

        public CardPanel()
        {
            this.BackColor = Color.White;
            this.DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen pen = new Pen(BorderColor, 1f))
            {
                Rectangle r = new Rectangle(0, 0, this.ClientSize.Width - 1, this.ClientSize.Height - 1);
                e.Graphics.DrawRectangle(pen, r);
            }
        }
    }

    public class SmoothProgressBar : Control
    {
        private int _maximum = 100;
        private int _value = 0;

        public int Maximum
        {
            get { return _maximum; }
            set { _maximum = Math.Max(1, value); Invalidate(); }
        }

        public int Value
        {
            get { return _value; }
            set { _value = Math.Max(0, Math.Min(_maximum, value)); Invalidate(); }
        }

        public SmoothProgressBar()
        {
            this.SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            this.Height = 8;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = this.ClientRectangle;
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(236, 238, 242)))
            {
                e.Graphics.FillRectangle(bg, rect);
            }
            if (_value > 0 && _maximum > 0)
            {
                int w = (int)Math.Round((double)rect.Width * _value / _maximum);
                if (w > 0)
                {
                    using (SolidBrush fg = new SolidBrush(Color.FromArgb(37, 99, 235)))
                    {
                        e.Graphics.FillRectangle(fg, new Rectangle(0, 0, w, rect.Height));
                    }
                }
            }
        }
    }

    public class MainForm : Form
    {
        private float _dpiScale = 1.0f;

        private Label _lblProfile;
        private Label _lblMainGroup;
        private ComboBox _cmbGroup;
        private Label _lblCurrentNode;
        private Label _lblNodeCount;
        private Button _btnReload;

        private Label _lblAgTime;
        private CheckBox _chkJpOnly;
        private Button _btnAgTest;
        private Button _btnAgFix;
        private CardPanel _pnlAgBanner;
        private Label _lblAgBanner;
        private Label _lblAgActions;
        private TableLayoutPanel _tblAgChecks;
        private Panel[] _agCheckDots = new Panel[6];
        private Label[] _agCheckTitles = new Label[6];
        private Label[] _agCheckDetails = new Label[6];
        private CardPanel _pnlLsMonitor;
        private Panel _dotLsStatus;
        private Label _lblLsSummary;
        private Label _lblLsDetail;
        private Button _btnLsCheck;
        private Button _btnLsReset;
        private bool _isLsBusy = false;

        private Button _btnScanAll;
        private Button _btnScanJp;
        private Button _btnStopScan;
        private Button _btnExportCsv;
        private Label _lblScanStatus;
        private Label _lblStatYes;
        private Label _lblStatNo;
        private Label _lblStatPart;
        private Label _lblStatFail;
        private SmoothProgressBar _progressBar;

        private BufferedGrid _grid;
        private System.Windows.Forms.Timer _pollTimer;

        private string _lastStateKey = "";
        private bool _suppressComboEvent = false;
        private bool _isScanning = false;
        private bool _isAgBusy = false;
        private CancellationTokenSource _scanCts;
        private List<string> _currentNodes = new List<string>();
        private List<NodeScanRow> _lastScanRows = new List<NodeScanRow>();
        private string _lastSavedCsvPath = "";

        private Font _fontBase;
        private Font _fontBold;
        private Font _fontTitle;
        private Font _fontSection;
        private Font _fontSmall;
        private Font _fontMono;

        public MainForm(Icon appIcon)
        {
            using (Graphics g = this.CreateGraphics())
            {
                _dpiScale = g.DpiX / 96f;
                if (_dpiScale < 1f) _dpiScale = 1f;
            }

            _fontBase = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Regular);
            _fontBold = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold);
            _fontTitle = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
            _fontSection = new Font("Microsoft YaHei UI", 10.2f, FontStyle.Bold);
            _fontSmall = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
            _fontMono = new Font("Consolas", 9.5f, FontStyle.Regular);

            this.Text = "Clash 节点体检 & 反重力连通预检";
            if (appIcon != null) this.Icon = appIcon;
            this.Font = _fontBase;
            this.BackColor = Color.FromArgb(244, 246, 249);
            this.ForeColor = Color.FromArgb(31, 35, 40);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.MinimumSize = new Size(S(980), S(680));
            this.Size = new Size(S(1180), S(820));
            this.DoubleBuffered = true;

            BuildLayout();

            _pollTimer = new System.Windows.Forms.Timer();
            _pollTimer.Interval = 5000;
            _pollTimer.Tick += async delegate
            {
                if (!_isScanning && !_isAgBusy)
                {
                    await LoadClashStateAsync(true);
                }
            };

            this.Shown += async delegate
            {
                await LoadClashStateAsync(false);
                _pollTimer.Start();
                await RunAgTestAsync(true);
            };

            this.FormClosing += delegate
            {
                _pollTimer.Stop();
                if (_scanCts != null)
                {
                    try { _scanCts.Cancel(); } catch { }
                }
            };
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        private Button CreateStyledButton(string text, string style)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.FlatStyle = FlatStyle.Flat;
            b.Cursor = Cursors.Hand;
            b.Padding = new Padding(S(10), S(3), S(10), S(3));
            b.Margin = new Padding(0, 0, S(8), 0);
            b.MinimumSize = new Size(S(82), S(32));

            if (style == "primary")
            {
                b.BackColor = Color.FromArgb(37, 99, 235);
                b.ForeColor = Color.White;
                b.FlatAppearance.BorderColor = Color.FromArgb(37, 99, 235);
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(29, 78, 216);
                b.Font = _fontBold;
            }
            else if (style == "success")
            {
                b.BackColor = Color.FromArgb(22, 163, 74);
                b.ForeColor = Color.White;
                b.FlatAppearance.BorderColor = Color.FromArgb(22, 163, 74);
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(21, 128, 61);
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

        private Control MakeKvPair(string labelText, out Label valLabel, bool chipStyle = false)
        {
            FlowLayoutPanel fp = new FlowLayoutPanel();
            fp.AutoSize = true;
            fp.FlowDirection = FlowDirection.LeftToRight;
            fp.WrapContents = false;
            fp.Margin = new Padding(0, S(4), S(16), S(2));

            Label k = new Label();
            k.Text = labelText;
            k.AutoSize = true;
            k.ForeColor = Color.FromArgb(107, 114, 128);
            k.Margin = new Padding(0, S(2), S(4), 0);

            valLabel = new Label();
            valLabel.Text = "-";
            valLabel.AutoSize = true;
            valLabel.Font = _fontBold;
            if (chipStyle)
            {
                valLabel.BackColor = Color.FromArgb(238, 244, 255);
                valLabel.ForeColor = Color.FromArgb(37, 99, 235);
                valLabel.Padding = new Padding(S(6), S(2), S(6), S(2));
            }
            else
            {
                valLabel.Margin = new Padding(0, S(2), 0, 0);
            }

            fp.Controls.Add(k);
            fp.Controls.Add(valLabel);
            return fp;
        }

        private void BuildLayout()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(S(16), S(12), S(16), S(14));
            root.ColumnCount = 1;
            root.RowCount = 5;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Title
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Top State Bar
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // AG Doctor Card
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Scan Control Card
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // Grid Card

            // 0. Header
            Panel headerPnl = new Panel();
            headerPnl.Dock = DockStyle.Fill;
            headerPnl.AutoSize = true;
            headerPnl.Margin = new Padding(0, 0, 0, S(8));

            Label lblTitle = new Label();
            lblTitle.Text = "Clash 节点体检 & 反重力连通预检";
            lblTitle.Font = _fontTitle;
            lblTitle.AutoSize = true;
            lblTitle.Location = new Point(0, 0);

            Label lblSub = new Label();
            lblSub.Text = "独立桌面原生版 · 上方用当前真实网络一键实测/唤醒反重力模型，下方走独立隐藏通道无感并发体检节点（扫描不跳本机 IP）";
            lblSub.Font = _fontSmall;
            lblSub.ForeColor = Color.FromArgb(107, 114, 128);
            lblSub.AutoSize = true;
            lblSub.Location = new Point(S(2), S(28));

            headerPnl.Controls.Add(lblTitle);
            headerPnl.Controls.Add(lblSub);
            root.Controls.Add(headerPnl, 0, 0);

            // 1. Top State Card
            CardPanel stateCard = new CardPanel();
            stateCard.Dock = DockStyle.Fill;
            stateCard.AutoSize = true;
            stateCard.Padding = new Padding(S(14), S(10), S(14), S(10));
            stateCard.Margin = new Padding(0, 0, 0, S(10));

            TableLayoutPanel stateRow = new TableLayoutPanel();
            stateRow.Dock = DockStyle.Fill;
            stateRow.AutoSize = true;
            stateRow.ColumnCount = 2;
            stateRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            stateRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            FlowLayoutPanel kvFlow = new FlowLayoutPanel();
            kvFlow.Dock = DockStyle.Fill;
            kvFlow.AutoSize = true;
            kvFlow.WrapContents = true;

            kvFlow.Controls.Add(MakeKvPair("订阅:", out _lblProfile, false));
            kvFlow.Controls.Add(MakeKvPair("总开关组:", out _lblMainGroup, true));

            FlowLayoutPanel grpBox = new FlowLayoutPanel();
            grpBox.AutoSize = true;
            grpBox.WrapContents = false;
            grpBox.Margin = new Padding(0, S(2), S(16), S(2));
            Label lblGrpTag = new Label { Text = "扫描组:", AutoSize = true, ForeColor = Color.FromArgb(107, 114, 128), Margin = new Padding(0, S(4), S(4), 0) };
            _cmbGroup = new ComboBox();
            _cmbGroup.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbGroup.Width = S(170);
            _cmbGroup.SelectedIndexChanged += async delegate
            {
                if (!_suppressComboEvent) await LoadClashStateAsync(false);
            };
            grpBox.Controls.Add(lblGrpTag);
            grpBox.Controls.Add(_cmbGroup);
            kvFlow.Controls.Add(grpBox);

            kvFlow.Controls.Add(MakeKvPair("该组当前:", out _lblCurrentNode, false));
            kvFlow.Controls.Add(MakeKvPair("节点数:", out _lblNodeCount, false));

            FlowLayoutPanel stateRightBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            Button btnNodeReport = CreateStyledButton("当前节点详细报告", "primary");
            btnNodeReport.BackColor = Color.FromArgb(238, 244, 255);
            btnNodeReport.ForeColor = Color.FromArgb(37, 99, 235);
            btnNodeReport.FlatAppearance.BorderColor = Color.FromArgb(147, 197, 253);
            btnNodeReport.FlatAppearance.MouseOverBackColor = Color.FromArgb(219, 234, 254);
            btnNodeReport.Click += delegate
            {
                using (NodeReportForm dlg = new NodeReportForm(this.Icon))
                {
                    dlg.ShowDialog(this);
                }
            };

            _btnReload = CreateStyledButton("重新读取", "default");
            _btnReload.Margin = new Padding(0);
            _btnReload.Click += async delegate { await LoadClashStateAsync(false); };

            stateRightBtns.Controls.Add(btnNodeReport);
            stateRightBtns.Controls.Add(_btnReload);

            stateRow.Controls.Add(kvFlow, 0, 0);
            stateRow.Controls.Add(stateRightBtns, 1, 0);
            stateCard.Controls.Add(stateRow);
            root.Controls.Add(stateCard, 0, 1);

            // 2. Antigravity Live Pre-Flight & Quick Heal Card
            CardPanel agCard = new CardPanel();
            agCard.Dock = DockStyle.Fill;
            agCard.AutoSize = true;
            agCard.Padding = new Padding(S(14), S(12), S(14), S(12));
            agCard.Margin = new Padding(0, 0, 0, S(10));

            TableLayoutPanel agLayout = new TableLayoutPanel();
            agLayout.Dock = DockStyle.Fill;
            agLayout.AutoSize = true;
            agLayout.ColumnCount = 1;
            agLayout.RowCount = 5;
            agLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            TableLayoutPanel agHead = new TableLayoutPanel();
            agHead.Dock = DockStyle.Fill;
            agHead.AutoSize = true;
            agHead.ColumnCount = 2;
            agHead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            agHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            FlowLayoutPanel agTitleBox = new FlowLayoutPanel();
            agTitleBox.Dock = DockStyle.Fill;
            agTitleBox.FlowDirection = FlowDirection.TopDown;
            agTitleBox.AutoSize = true;

            FlowLayoutPanel agTitleLine = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            Label lblAgTitle = new Label { Text = "反重力 (Antigravity) & ChatGPT 当前真实网络实测与秒级唤醒", Font = _fontSection, AutoSize = true, Margin = new Padding(0, 0, S(10), 0) };
            _lblAgTime = new Label { Text = "正在准备首次自动实测…", Font = _fontSmall, ForeColor = Color.FromArgb(107, 114, 128), AutoSize = true, Margin = new Padding(0, S(3), 0, 0) };
            agTitleLine.Controls.Add(lblAgTitle);
            agTitleLine.Controls.Add(_lblAgTime);

            Label lblAgDesc = new Label
            {
                Text = "1:1 复刻真实网络栈（系统原生 DNS + TUN 裸连反重力与 ChatGPT 核心接口 + 7897 代理隧道 + Google 地区库），默认仅在日本节点内优选",
                Font = _fontSmall,
                ForeColor = Color.FromArgb(107, 114, 128),
                AutoSize = true,
                Margin = new Padding(0, S(2), 0, 0)
            };
            agTitleBox.Controls.Add(agTitleLine);
            agTitleBox.Controls.Add(lblAgDesc);

            FlowLayoutPanel agBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            _chkJpOnly = new CheckBox
            {
                Text = "优选仅限日本节点",
                Checked = true,
                AutoSize = true,
                Font = _fontSmall,
                ForeColor = Color.FromArgb(51, 65, 85),
                Margin = new Padding(0, S(7), S(10), 0)
            };
            _btnAgTest = CreateStyledButton("实测当前反重力连通性", "primary");
            _btnAgFix = CreateStyledButton("一键调整至可用状态", "success");
            _btnAgFix.Margin = new Padding(0);
            _btnAgTest.Click += async delegate { await RunAgTestAsync(false); };
            _btnAgFix.Click += async delegate { await RunAgFixAsync(); };
            agBtns.Controls.Add(_chkJpOnly);
            agBtns.Controls.Add(_btnAgTest);
            agBtns.Controls.Add(_btnAgFix);

            agHead.Controls.Add(agTitleBox, 0, 0);
            agHead.Controls.Add(agBtns, 1, 0);

            _pnlAgBanner = new CardPanel();
            _pnlAgBanner.Dock = DockStyle.Fill;
            _pnlAgBanner.AutoSize = true;
            _pnlAgBanner.Padding = new Padding(S(10), S(8), S(10), S(8));
            _pnlAgBanner.Margin = new Padding(0, S(8), 0, 0);
            _pnlAgBanner.BackColor = Color.FromArgb(248, 250, 252);
            _pnlAgBanner.Visible = false;

            _lblAgBanner = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                Font = _fontBold,
                Text = ""
            };
            _pnlAgBanner.Controls.Add(_lblAgBanner);

            _lblAgActions = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                BackColor = Color.FromArgb(248, 250, 252),
                ForeColor = Color.FromArgb(51, 65, 85),
                Font = _fontSmall,
                Padding = new Padding(S(10), S(6), S(10), S(6)),
                Margin = new Padding(0, S(6), 0, 0),
                Visible = false
            };

            _tblAgChecks = new TableLayoutPanel();
            _tblAgChecks.Dock = DockStyle.Fill;
            _tblAgChecks.AutoSize = true;
            _tblAgChecks.ColumnCount = 3;
            _tblAgChecks.RowCount = 2;
            _tblAgChecks.Margin = new Padding(0, S(8), 0, 0);
            _tblAgChecks.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            _tblAgChecks.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            _tblAgChecks.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));
            _tblAgChecks.Visible = false;

            for (int i = 0; i < 6; i++)
            {
                CardPanel tile = new CardPanel();
                tile.Dock = DockStyle.Fill;
                tile.AutoSize = true;
                tile.BackColor = Color.FromArgb(252, 252, 253);
                tile.Padding = new Padding(S(8), S(6), S(8), S(6));
                tile.Margin = new Padding(0, 0, (i % 3 == 2) ? 0 : S(8), S(6));

                TableLayoutPanel tileInner = new TableLayoutPanel();
                tileInner.Dock = DockStyle.Fill;
                tileInner.AutoSize = true;
                tileInner.ColumnCount = 2;
                tileInner.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                tileInner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

                Panel dot = new Panel
                {
                    Size = new Size(S(9), S(9)),
                    BackColor = Color.FromArgb(156, 163, 175),
                    Margin = new Padding(S(2), S(5), S(6), 0)
                };
                dot.Paint += delegate(object sender, PaintEventArgs pe)
                {
                    Panel p = (Panel)sender;
                    pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using (SolidBrush br = new SolidBrush(p.BackColor))
                    {
                        pe.Graphics.Clear(tile.BackColor);
                        pe.Graphics.FillEllipse(br, 0, 0, p.Width - 1, p.Height - 1);
                    }
                };

                FlowLayoutPanel txtStack = new FlowLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    FlowDirection = FlowDirection.TopDown,
                    AutoSize = true,
                    Margin = new Padding(0)
                };
                Label tTitle = new Label { AutoSize = true, Font = _fontBold, Margin = new Padding(0) };
                Label tDetail = new Label { AutoSize = true, Font = _fontSmall, ForeColor = Color.FromArgb(107, 114, 128), Margin = new Padding(0, S(2), 0, 0) };
                txtStack.Controls.Add(tTitle);
                txtStack.Controls.Add(tDetail);

                tileInner.Controls.Add(dot, 0, 0);
                tileInner.Controls.Add(txtStack, 1, 0);
                tile.Controls.Add(tileInner);

                _agCheckDots[i] = dot;
                _agCheckTitles[i] = tTitle;
                _agCheckDetails[i] = tDetail;
                _tblAgChecks.Controls.Add(tile, i % 3, i / 3);
            }

            // language_server 实时连接监控与一键更新条（切节点防旧连接残留）
            _pnlLsMonitor = new CardPanel();
            _pnlLsMonitor.Dock = DockStyle.Fill;
            _pnlLsMonitor.AutoSize = true;
            _pnlLsMonitor.BackColor = Color.FromArgb(248, 250, 252);
            _pnlLsMonitor.BorderColor = Color.FromArgb(226, 232, 240);
            _pnlLsMonitor.Padding = new Padding(S(10), S(8), S(10), S(8));
            _pnlLsMonitor.Margin = new Padding(0, S(6), 0, 0);

            TableLayoutPanel lsLayout = new TableLayoutPanel();
            lsLayout.Dock = DockStyle.Fill;
            lsLayout.AutoSize = true;
            lsLayout.ColumnCount = 3;
            lsLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            lsLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            lsLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _dotLsStatus = new Panel
            {
                Size = new Size(S(10), S(10)),
                BackColor = Color.FromArgb(156, 163, 175),
                Margin = new Padding(S(2), S(6), S(8), 0)
            };
            _dotLsStatus.Paint += delegate(object sender, PaintEventArgs pe)
            {
                Panel p = (Panel)sender;
                pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (SolidBrush br = new SolidBrush(p.BackColor))
                {
                    pe.Graphics.Clear(_pnlLsMonitor.BackColor);
                    pe.Graphics.FillEllipse(br, 0, 0, p.Width - 1, p.Height - 1);
                }
            };

            FlowLayoutPanel lsTxt = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                AutoSize = true,
                Margin = new Padding(0)
            };
            _lblLsSummary = new Label
            {
                Text = "language_server 实时连接：正在检查当前连接绑定节点…",
                Font = _fontBold,
                ForeColor = Color.FromArgb(30, 41, 59),
                AutoSize = true,
                Margin = new Padding(0)
            };
            _lblLsDetail = new Label
            {
                Text = "切订阅或换节点后若提示模型错误，可在此直接查看是否残留旧节点长连接并一键重置",
                Font = _fontSmall,
                ForeColor = Color.FromArgb(100, 116, 139),
                AutoSize = true,
                Margin = new Padding(0, S(2), 0, 0)
            };
            lsTxt.Controls.Add(_lblLsSummary);
            lsTxt.Controls.Add(_lblLsDetail);

            FlowLayoutPanel lsBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(S(8), S(2), 0, 0) };
            _btnLsCheck = CreateStyledButton("检查连接", "default");
            _btnLsReset = CreateStyledButton("更新 language_server 连接", "primary");
            _btnLsReset.Margin = new Padding(0);
            _btnLsCheck.Click += async delegate { await RefreshLanguageServerAsync(false); };
            _btnLsReset.Click += async delegate { await RunResetLanguageServerAsync(); };
            lsBtns.Controls.Add(_btnLsCheck);
            lsBtns.Controls.Add(_btnLsReset);

            lsLayout.Controls.Add(_dotLsStatus, 0, 0);
            lsLayout.Controls.Add(lsTxt, 1, 0);
            lsLayout.Controls.Add(lsBtns, 2, 0);
            _pnlLsMonitor.Controls.Add(lsLayout);

            agLayout.Controls.Add(agHead, 0, 0);
            agLayout.Controls.Add(_pnlAgBanner, 0, 1);
            agLayout.Controls.Add(_lblAgActions, 0, 2);
            agLayout.Controls.Add(_tblAgChecks, 0, 3);
            agLayout.Controls.Add(_pnlLsMonitor, 0, 4);
            agCard.Controls.Add(agLayout);
            root.Controls.Add(agCard, 0, 2);

            // 3. Scan Control Card
            CardPanel scanCard = new CardPanel();
            scanCard.Dock = DockStyle.Fill;
            scanCard.AutoSize = true;
            scanCard.Padding = new Padding(S(14), S(10), S(14), S(10));
            scanCard.Margin = new Padding(0, 0, 0, S(10));

            TableLayoutPanel scanLayout = new TableLayoutPanel();
            scanLayout.Dock = DockStyle.Fill;
            scanLayout.AutoSize = true;
            scanLayout.ColumnCount = 1;
            scanLayout.RowCount = 3;
            scanLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            Label lblScanInfo = new Label
            {
                Text = "无感并发体检：节点扫描走独立隐藏回环通道 (17891-17894)，全程绝不切换主开关组，你的真实出口 IP 与正在使用的网页/反重力不会跳变。",
                AutoSize = true,
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(238, 244, 255),
                ForeColor = Color.FromArgb(30, 64, 175),
                Font = _fontSmall,
                Padding = new Padding(S(10), S(6), S(10), S(6)),
                Margin = new Padding(0, 0, 0, S(8))
            };

            TableLayoutPanel scanCtrlRow = new TableLayoutPanel();
            scanCtrlRow.Dock = DockStyle.Fill;
            scanCtrlRow.AutoSize = true;
            scanCtrlRow.ColumnCount = 2;
            scanCtrlRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            scanCtrlRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            FlowLayoutPanel scanBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            _btnScanAll = CreateStyledButton("扫描该组全部节点", "primary");
            _btnScanJp = CreateStyledButton("只扫日本", "default");
            _btnStopScan = CreateStyledButton("停止", "default");
            _btnStopScan.Enabled = false;
            _btnExportCsv = CreateStyledButton("导出 CSV", "default");
            _lblScanStatus = new Label
            {
                Text = "空闲",
                AutoSize = true,
                ForeColor = Color.FromArgb(107, 114, 128),
                Margin = new Padding(S(4), S(7), 0, 0)
            };

            _btnScanAll.Click += async delegate { await BeginNodeScanAsync(""); };
            _btnScanJp.Click += async delegate { await BeginNodeScanAsync("日本"); };
            _btnStopScan.Click += delegate
            {
                if (_scanCts != null)
                {
                    try { _scanCts.Cancel(); } catch { }
                    _lblScanStatus.Text = "正在停止剩余任务…";
                }
            };
            _btnExportCsv.Click += ExportCsvDialog;

            scanBtns.Controls.Add(_btnScanAll);
            scanBtns.Controls.Add(_btnScanJp);
            scanBtns.Controls.Add(_btnStopScan);
            scanBtns.Controls.Add(_btnExportCsv);
            scanBtns.Controls.Add(_lblScanStatus);

            FlowLayoutPanel statsFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, S(5), 0, 0) };
            statsFlow.Controls.Add(MakeStatBadge("三库一致:", Color.FromArgb(22, 163, 74), out _lblStatYes));
            statsFlow.Controls.Add(MakeStatBadge("有分歧:", Color.FromArgb(220, 38, 38), out _lblStatNo));
            statsFlow.Controls.Add(MakeStatBadge("数据不全:", Color.FromArgb(217, 119, 6), out _lblStatPart));
            statsFlow.Controls.Add(MakeStatBadge("连不通:", Color.FromArgb(107, 114, 128), out _lblStatFail));

            scanCtrlRow.Controls.Add(scanBtns, 0, 0);
            scanCtrlRow.Controls.Add(statsFlow, 1, 0);

            _progressBar = new SmoothProgressBar
            {
                Dock = DockStyle.Fill,
                Height = S(7),
                Margin = new Padding(0, S(8), 0, 0)
            };

            scanLayout.Controls.Add(lblScanInfo, 0, 0);
            scanLayout.Controls.Add(scanCtrlRow, 0, 1);
            scanLayout.Controls.Add(_progressBar, 0, 2);
            scanCard.Controls.Add(scanLayout);
            root.Controls.Add(scanCard, 0, 3);

            // 4. Node Table Card
            CardPanel gridCard = new CardPanel();
            gridCard.Dock = DockStyle.Fill;
            gridCard.Padding = new Padding(S(2));

            _grid = new BufferedGrid();
            _grid.Dock = DockStyle.Fill;
            _grid.BackgroundColor = Color.White;
            _grid.BorderStyle = BorderStyle.None;
            _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            _grid.GridColor = Color.FromArgb(235, 238, 243);
            _grid.EnableHeadersVisualStyles = false;
            _grid.RowHeadersVisible = false;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.AllowUserToResizeRows = false;
            _grid.ReadOnly = true;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.MultiSelect = false;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            _grid.ColumnHeadersHeight = S(36);
            _grid.RowTemplate.Height = S(36);

            _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(249, 250, 251);
            _grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(107, 114, 128);
            _grid.ColumnHeadersDefaultCellStyle.Font = _fontBold;
            _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(249, 250, 251);
            _grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(S(6), 0, S(6), 0);

            _grid.DefaultCellStyle.BackColor = Color.White;
            _grid.DefaultCellStyle.ForeColor = Color.FromArgb(31, 35, 40);
            _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(243, 246, 252);
            _grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(31, 35, 40);
            _grid.DefaultCellStyle.Padding = new Padding(S(6), 0, S(6), 0);

            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Node", HeaderText = "节点名称", FillWeight = 28f });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Ip", HeaderText = "真实出口 IP", FillWeight = 16f, DefaultCellStyle = new DataGridViewCellStyle { Font = _fontMono } });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "IpApi", HeaderText = "ip-api", FillWeight = 8f });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "IpSb", HeaderText = "ip.sb", FillWeight = 8f });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "IpInfo", HeaderText = "ipinfo", FillWeight = 8f });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Agree", HeaderText = "三库结论", FillWeight = 12f });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Isp", HeaderText = "城市 / 运营商", FillWeight = 20f });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Action", HeaderText = "操作", FillWeight = 12f });

            _grid.CellPainting += Grid_CellPainting;
            _grid.CellMouseMove += Grid_CellMouseMove;
            _grid.CellClick += Grid_CellClick;

            gridCard.Controls.Add(_grid);
            root.Controls.Add(gridCard, 0, 4);

            this.Controls.Add(root);
        }

        private Control MakeStatBadge(string label, Color numColor, out Label numLabel)
        {
            FlowLayoutPanel fp = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(S(10), 0, 0, 0) };
            Label k = new Label { Text = label, AutoSize = true, ForeColor = Color.FromArgb(107, 114, 128), Margin = new Padding(0, S(1), S(2), 0) };
            numLabel = new Label { Text = "0", AutoSize = true, Font = _fontBold, ForeColor = numColor, Margin = new Padding(0) };
            fp.Controls.Add(k);
            fp.Controls.Add(numLabel);
            return fp;
        }

        private void Grid_CellPainting(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0) return;

            if (e.ColumnIndex == 5) // Agree badge
            {
                e.PaintBackground(e.CellBounds, true);
                string code = Convert.ToString(e.Value ?? "");
                string text = "未测";
                Color bg = Color.FromArgb(241, 242, 244);
                Color fg = Color.FromArgb(107, 114, 128);

                if (code == "YES") { text = "三库一致"; bg = Color.FromArgb(232, 247, 238); fg = Color.FromArgb(22, 163, 74); }
                else if (code == "NO") { text = "有分歧"; bg = Color.FromArgb(253, 236, 236); fg = Color.FromArgb(220, 38, 38); }
                else if (code == "PARTIAL") { text = "数据不全"; bg = Color.FromArgb(255, 244, 229); fg = Color.FromArgb(217, 119, 6); }
                else if (code == "NO-DATA") { text = "连不通"; bg = Color.FromArgb(253, 236, 236); fg = Color.FromArgb(220, 38, 38); }
                else if (code == "TESTING") { text = "探测中…"; bg = Color.FromArgb(238, 244, 255); fg = Color.FromArgb(37, 99, 235); }

                Size sz = TextRenderer.MeasureText(e.Graphics, text, _fontBold);
                int bw = sz.Width + S(14);
                int bh = S(22);
                int bx = e.CellBounds.X + S(6);
                int by = e.CellBounds.Y + (e.CellBounds.Height - bh) / 2;
                Rectangle pill = new Rectangle(bx, by, bw, bh);

                using (SolidBrush br = new SolidBrush(bg))
                {
                    e.Graphics.FillRectangle(br, pill);
                }
                TextRenderer.DrawText(e.Graphics, text, _fontBold, pill, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                e.Handled = true;
            }
            else if (e.ColumnIndex == 7) // Action button
            {
                e.PaintBackground(e.CellBounds, true);
                string actionTxt = Convert.ToString(e.Value ?? "");
                if (!string.IsNullOrEmpty(actionTxt))
                {
                    int bw = Math.Min(e.CellBounds.Width - S(12), S(86));
                    int bh = S(24);
                    int bx = e.CellBounds.X + (e.CellBounds.Width - bw) / 2;
                    int by = e.CellBounds.Y + (e.CellBounds.Height - bh) / 2;
                    Rectangle btnRect = new Rectangle(bx, by, bw, bh);

                    using (SolidBrush br = new SolidBrush(Color.White))
                    using (Pen pen = new Pen(Color.FromArgb(203, 213, 225)))
                    {
                        e.Graphics.FillRectangle(br, btnRect);
                        e.Graphics.DrawRectangle(pen, btnRect);
                    }
                    TextRenderer.DrawText(e.Graphics, actionTxt, _fontSmall, btnRect, Color.FromArgb(37, 99, 235),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                e.Handled = true;
            }
        }

        private void Grid_CellMouseMove(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == 7)
            {
                string v = Convert.ToString(_grid.Rows[e.RowIndex].Cells[7].Value ?? "");
                _grid.Cursor = string.IsNullOrEmpty(v) ? Cursors.Default : Cursors.Hand;
            }
            else
            {
                _grid.Cursor = Cursors.Default;
            }
        }

        private async void Grid_CellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 7) return;
            string actionTxt = Convert.ToString(_grid.Rows[e.RowIndex].Cells[7].Value ?? "");
            if (string.IsNullOrEmpty(actionTxt)) return;

            string nodeName = Convert.ToString(_grid.Rows[e.RowIndex].Cells[0].Value ?? "");
            string groupName = _cmbGroup.SelectedItem != null ? _cmbGroup.SelectedItem.ToString() : _lblMainGroup.Text;
            if (string.IsNullOrEmpty(nodeName) || string.IsNullOrEmpty(groupName)) return;

            _grid.Rows[e.RowIndex].Cells[7].Value = "切换中…";
            try
            {
                ApiResponse r = await MihomoClient.ApiAsync("PUT", "/proxies/" + Uri.EscapeDataString(groupName),
                    new Dictionary<string, object> { { "name", nodeName } });
                if (r.Status == 204)
                {
                    try { await MihomoClient.ApiAsync("DELETE", "/connections"); } catch { }
                    _lblCurrentNode.Text = nodeName;
                    _lblScanStatus.Text = "已切换「" + groupName + "」→ " + nodeName;
                    await LoadClashStateAsync(true);
                }
                else
                {
                    MessageBox.Show(this, "切换节点失败 (HTTP " + r.Status + ")", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "切换节点异常: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (e.RowIndex < _grid.Rows.Count)
                {
                    _grid.Rows[e.RowIndex].Cells[7].Value = "切到此节点";
                }
            }
        }

        private async Task LoadClashStateAsync(bool silent)
        {
            try
            {
                CoreInfo info = MihomoClient.ReadCoreInfo();
                string profile = MihomoClient.ReadProfileName();
                ApiResponse pRes = await MihomoClient.ApiAsync("GET", "/proxies");
                Dictionary<string, object> proxies = MihomoClient.GetDict(pRes.Body, "proxies") ?? new Dictionary<string, object>();

                List<string> groupNames = new List<string>();
                foreach (KeyValuePair<string, object> kv in proxies)
                {
                    Dictionary<string, object> gObj = kv.Value as Dictionary<string, object>;
                    if (gObj == null) continue;
                    string t = MihomoClient.GetStr(gObj, "type");
                    if ((t == "Selector" || t == "URLTest" || t == "Fallback") &&
                        !MihomoClient.GetBool(gObj, "hidden") &&
                        !MihomoClient.IsInternalGroupName(kv.Key))
                    {
                        groupNames.Add(kv.Key);
                    }
                }

                // 将主开关组固定排在下拉框第一位
                if (groupNames.Contains(info.MainGroup))
                {
                    groupNames.Remove(info.MainGroup);
                    groupNames.Insert(0, info.MainGroup);
                }

                string keepGroup = _cmbGroup.SelectedItem != null ? _cmbGroup.SelectedItem.ToString() : "";
                string selectedGrp = (!string.IsNullOrEmpty(keepGroup) && groupNames.Contains(keepGroup))
                    ? keepGroup
                    : (groupNames.Contains(info.MainGroup) ? info.MainGroup : (groupNames.Count > 0 ? groupNames[0] : ""));

                _suppressComboEvent = true;
                bool listChanged = _cmbGroup.Items.Count != groupNames.Count;
                if (!listChanged)
                {
                    for (int i = 0; i < groupNames.Count; i++)
                    {
                        if (Convert.ToString(_cmbGroup.Items[i]) != groupNames[i]) { listChanged = true; break; }
                    }
                }
                if (listChanged)
                {
                    _cmbGroup.Items.Clear();
                    foreach (string gn in groupNames) _cmbGroup.Items.Add(gn);
                }
                if (!string.IsNullOrEmpty(selectedGrp)) _cmbGroup.SelectedItem = selectedGrp;
                _suppressComboEvent = false;

                Dictionary<string, object> targetGrpObj = MihomoClient.GetDict(proxies, selectedGrp);
                string curNow = MihomoClient.GetStr(targetGrpObj, "now");
                List<string> allMembers = MihomoClient.GetStrList(targetGrpObj, "all");
                List<string> nodes = allMembers.Where(n =>
                {
                    if (MihomoClient.IsFakeNode(n) || MihomoClient.IsInternalGroupName(n) || n == "REJECT") return false;
                    Dictionary<string, object> pItem = MihomoClient.GetDict(proxies, n);
                    string pType = MihomoClient.GetStr(pItem, "type");
                    return !(pType == "Selector" || pType == "URLTest" || pType == "Fallback" || pType == "LoadBalance" || pType == "Relay");
                }).ToList();

                _lblProfile.Text = profile;
                _lblMainGroup.Text = info.MainGroup;
                _lblCurrentNode.Text = string.IsNullOrEmpty(curNow) ? "-" : curNow;
                _lblNodeCount.Text = nodes.Count.ToString();
                _currentNodes = nodes;

                string stateKey = profile + "|" + selectedGrp + "|" + nodes.Count;
                if (!silent || (stateKey != _lastStateKey && !_isScanning))
                {
                    RenderPlaceholderRows(nodes);
                    ResetStats();
                    _progressBar.Value = 0;
                    if (!string.IsNullOrEmpty(_lastStateKey) && stateKey != _lastStateKey)
                    {
                        _lblScanStatus.Text = "检测到订阅或策略组变更，列表已同步更新";
                    }
                }
                _lastStateKey = stateKey;
                await RefreshLanguageServerAsync(true);
            }
            catch (Exception ex)
            {
                if (!silent)
                {
                    _lblScanStatus.Text = "读取 Clash 状态失败: " + ex.Message;
                }
            }
        }

        private void RenderPlaceholderRows(List<string> nodes)
        {
            _grid.Rows.Clear();
            foreach (string n in nodes)
            {
                _grid.Rows.Add(n, "", "", "", "", "", "", "");
            }
        }

        private void ResetStats()
        {
            _lblStatYes.Text = "0";
            _lblStatNo.Text = "0";
            _lblStatPart.Text = "0";
            _lblStatFail.Text = "0";
        }

        private void RenderAgReport(AgLiveReport rep, List<string> actions)
        {
            _lblAgTime.Text = !string.IsNullOrEmpty(rep.CheckedAt) ? ("最新实测于 " + rep.CheckedAt) : "";
            _pnlAgBanner.Visible = true;

            if (rep.Level == "ok")
            {
                _pnlAgBanner.BackColor = Color.FromArgb(232, 247, 238);
                _pnlAgBanner.BorderColor = Color.FromArgb(187, 247, 208);
                _lblAgBanner.ForeColor = Color.FromArgb(21, 128, 61);
                _lblAgBanner.Text = "✅ " + rep.Summary;
            }
            else if (rep.Level == "warn")
            {
                _pnlAgBanner.BackColor = Color.FromArgb(255, 244, 229);
                _pnlAgBanner.BorderColor = Color.FromArgb(253, 230, 138);
                _lblAgBanner.ForeColor = Color.FromArgb(146, 64, 14);
                _lblAgBanner.Text = "⚠️ " + rep.Summary;
            }
            else
            {
                _pnlAgBanner.BackColor = Color.FromArgb(253, 236, 236);
                _pnlAgBanner.BorderColor = Color.FromArgb(254, 202, 202);
                _lblAgBanner.ForeColor = Color.FromArgb(185, 28, 28);
                _lblAgBanner.Text = "❌ " + rep.Summary;
            }
            _pnlAgBanner.Invalidate();

            if (actions != null && actions.Count > 0)
            {
                _lblAgActions.Visible = true;
                _lblAgActions.Text = "已执行调整动作：" + string.Join(" ； ", actions.ToArray());
            }
            else
            {
                _lblAgActions.Visible = false;
            }

            if (rep.Checks != null && rep.Checks.Count > 0)
            {
                _tblAgChecks.Visible = true;
                for (int i = 0; i < 6 && i < rep.Checks.Count; i++)
                {
                    AgCheckItem item = rep.Checks[i];
                    _agCheckTitles[i].Text = item.Name;
                    _agCheckDetails[i].Text = item.Detail;
                    _agCheckDots[i].BackColor = item.Warn
                        ? Color.FromArgb(217, 119, 6)
                        : (item.Ok ? Color.FromArgb(22, 163, 74) : Color.FromArgb(220, 38, 38));
                    _agCheckDots[i].Invalidate();
                }
            }
            else
            {
                _tblAgChecks.Visible = false;
            }
        }

        private async Task RunAgTestAsync(bool silent)
        {
            if (_isAgBusy) return;
            _isAgBusy = true;
            _btnAgTest.Enabled = false;
            _btnAgFix.Enabled = false;
            string oldTxt = _btnAgTest.Text;
            _btnAgTest.Text = "正在实测当前网络…";

            try
            {
                await LoadClashStateAsync(true);
                AgLiveReport rep = await AgDoctorAndScanner.TestAntigravityLiveAsync();
                RenderAgReport(rep, null);
            }
            catch (Exception ex)
            {
                if (!silent)
                {
                    MessageBox.Show(this, "实测异常: " + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                _btnAgTest.Text = oldTxt;
                _btnAgTest.Enabled = true;
                _btnAgFix.Enabled = true;
                _isAgBusy = false;
            }
        }

        private async Task RunAgFixAsync()
        {
            if (_isAgBusy) return;
            _isAgBusy = true;
            _btnAgTest.Enabled = false;
            _btnAgFix.Enabled = false;
            string oldTxt = _btnAgFix.Text;
            _btnAgFix.Text = "正在唤醒修复并复测…";

            try
            {
                bool jpOnly = _chkJpOnly != null && _chkJpOnly.Checked;
                AgFixResult fix = await AgDoctorAndScanner.FixAntigravityLiveAsync(false, jpOnly);
                if (fix.Report != null)
                {
                    RenderAgReport(fix.Report, fix.Actions);
                }
                await LoadClashStateAsync(true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "调整修复出错: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _btnAgFix.Text = oldTxt;
                _btnAgTest.Enabled = true;
                _btnAgFix.Enabled = true;
                _isAgBusy = false;
            }
        }

        private void RenderLanguageServerStatus(LanguageServerStatus st, string overrideDetail)
        {
            if (st == null || _pnlLsMonitor == null) return;
            if (st.Level == "bad")
            {
                _pnlLsMonitor.BackColor = Color.FromArgb(254, 242, 242);
                _pnlLsMonitor.BorderColor = Color.FromArgb(254, 202, 202);
                _dotLsStatus.BackColor = Color.FromArgb(220, 38, 38);
                _lblLsSummary.ForeColor = Color.FromArgb(185, 28, 28);
                _lblLsSummary.Text = "⚠ " + st.Summary;
            }
            else
            {
                _pnlLsMonitor.BackColor = Color.FromArgb(240, 253, 244);
                _pnlLsMonitor.BorderColor = Color.FromArgb(187, 247, 208);
                _dotLsStatus.BackColor = Color.FromArgb(22, 163, 74);
                _lblLsSummary.ForeColor = Color.FromArgb(22, 101, 52);
                _lblLsSummary.Text = "● " + st.Summary;
            }
            _lblLsDetail.Text = string.IsNullOrEmpty(overrideDetail) ? st.DetailLine : overrideDetail;
            _pnlLsMonitor.Invalidate();
            _dotLsStatus.Invalidate();
        }

        private async Task RefreshLanguageServerAsync(bool silent)
        {
            if (_isLsBusy) return;
            _isLsBusy = true;
            if (!silent && _btnLsCheck != null) _btnLsCheck.Enabled = false;
            try
            {
                LanguageServerStatus st = await AgDoctorAndScanner.InspectLanguageServerAsync();
                RenderLanguageServerStatus(st, null);
            }
            catch (Exception ex)
            {
                if (!silent)
                {
                    MessageBox.Show(this, "检查 language_server 连接异常: " + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                if (!silent && _btnLsCheck != null) _btnLsCheck.Enabled = true;
                _isLsBusy = false;
            }
        }

        private async Task RunResetLanguageServerAsync()
        {
            if (_isLsBusy) return;
            _isLsBusy = true;
            _btnLsCheck.Enabled = false;
            _btnLsReset.Enabled = false;
            string oldTxt = _btnLsReset.Text;
            _btnLsReset.Text = "正在重置连接…";

            try
            {
                Tuple<int, bool, LanguageServerStatus> r = await AgDoctorAndScanner.ResetLanguageServerConnectionsAsync();
                string note = string.Format("已完成更新：断开 {0} 条 language_server/Google AI 旧长连接{1}  |  {2}",
                    r.Item1,
                    r.Item2 ? " + 已刷新系统 DNS" : "",
                    r.Item3 != null ? r.Item3.DetailLine : "");
                RenderLanguageServerStatus(r.Item3, note);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "重置 language_server 连接出错: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _btnLsReset.Text = oldTxt;
                _btnLsCheck.Enabled = true;
                _btnLsReset.Enabled = true;
                _isLsBusy = false;
            }
        }

        private async Task BeginNodeScanAsync(string filterKeyword)
        {
            if (_isScanning) return;
            await LoadClashStateAsync(true);

            List<string> targetNodes = string.IsNullOrEmpty(filterKeyword)
                ? new List<string>(_currentNodes)
                : _currentNodes.Where(n => n.IndexOf(filterKeyword, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

            if (targetNodes.Count == 0)
            {
                MessageBox.Show(this, "当前组没有匹配的可用节点", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _isScanning = true;
            _btnScanAll.Enabled = false;
            _btnScanJp.Enabled = false;
            _cmbGroup.Enabled = false;
            _btnStopScan.Enabled = true;

            _grid.Rows.Clear();
            foreach (string n in targetNodes)
            {
                _grid.Rows.Add(n, "", "", "", "", "TESTING", "", "");
            }
            ResetStats();
            _progressBar.Maximum = targetNodes.Count;
            _progressBar.Value = 0;
            _lblScanStatus.Text = "正在初始化独立探测通道…";

            int yesCount = 0, noCount = 0, partCount = 0, failCount = 0;
            _scanCts = new CancellationTokenSource();

            try
            {
                List<NodeScanRow> finalRows = await AgDoctorAndScanner.RunNodeScanAsync(
                    targetNodes,
                    delegate(NodeScanRow row, int doneNow, string activeDesc)
                    {
                        if (this.IsDisposed) return;
                        this.BeginInvoke((MethodInvoker)delegate
                        {
                            if (row.Index >= 0 && row.Index < _grid.Rows.Count)
                            {
                                DataGridViewRow gr = _grid.Rows[row.Index];
                                gr.Cells[1].Value = !string.IsNullOrEmpty(row.Ip) ? row.Ip : "—";
                                gr.Cells[2].Value = row.IpApi;
                                gr.Cells[3].Value = row.IpSb;
                                gr.Cells[4].Value = row.ThirdSrc == "ipwho" ? (row.IpInfo + "°") : row.IpInfo;
                                if (row.ThirdSrc == "ipwho") gr.Cells[4].ToolTipText = "ipinfo 免费额度限流，该列自动采用 ipwho.is 结果";
                                gr.Cells[5].Value = row.Agree;
                                string locIsp = (string.IsNullOrEmpty(row.City) ? "" : (row.City + " · ")) + (row.Isp ?? "");
                                if (string.IsNullOrEmpty(row.Ip) && !string.IsNullOrEmpty(row.Error)) locIsp = row.Error;
                                gr.Cells[6].Value = locIsp.Trim(' ', '·');
                                gr.Cells[7].Value = !string.IsNullOrEmpty(row.Ip) ? "切到此节点" : "";
                            }

                            if (row.Agree == "YES") yesCount++;
                            else if (row.Agree == "NO") noCount++;
                            else if (row.Agree == "PARTIAL") partCount++;
                            else failCount++;

                            _lblStatYes.Text = yesCount.ToString();
                            _lblStatNo.Text = noCount.ToString();
                            _lblStatPart.Text = partCount.ToString();
                            _lblStatFail.Text = failCount.ToString();

                            _progressBar.Value = doneNow;
                            _lblScanStatus.Text = string.Format("无感扫描中 {0}/{1}  {2}", doneNow, targetNodes.Count, activeDesc);
                        });
                    },
                    _scanCts.Token);

                _lastScanRows = finalRows;
                if (finalRows.Count > 0)
                {
                    try
                    {
                        string exeDir = Path.GetDirectoryName(Application.ExecutablePath);
                        string repDir = Directory.Exists(Path.Combine(exeDir, "node-checker"))
                            ? Path.Combine(exeDir, "node-checker", "reports")
                            : Path.Combine(exeDir, "reports");
                        string stamp = DateTime.Now.ToString("yyyy-MM-ddTHH-mm-ss");
                        _lastSavedCsvPath = AgDoctorAndScanner.SaveCsvReport(finalRows, Path.Combine(repDir, "node-scan-" + stamp + ".csv"));
                        _lblScanStatus.Text = string.Format("已完成 {0}/{1} · CSV 已自动归档", finalRows.Count, targetNodes.Count);
                    }
                    catch
                    {
                        _lblScanStatus.Text = string.Format("已完成 {0}/{1}", finalRows.Count, targetNodes.Count);
                    }
                }
            }
            catch (Exception ex)
            {
                _lblScanStatus.Text = "扫描出错: " + ex.Message;
                MessageBox.Show(this, "扫描出错: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _isScanning = false;
                _btnScanAll.Enabled = true;
                _btnScanJp.Enabled = true;
                _cmbGroup.Enabled = true;
                _btnStopScan.Enabled = false;
            }
            await LoadClashStateAsync(true);
        }

        private void ExportCsvDialog(object sender, EventArgs e)
        {
            if (_lastScanRows == null || _lastScanRows.Count == 0)
            {
                MessageBox.Show(this, "还没有可导出的节点扫描结果，请先扫描一次。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Filter = "CSV 表格文件 (*.csv)|*.csv";
                sfd.FileName = "Clash节点体检报告_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv";
                if (sfd.ShowDialog(this) == DialogResult.OK)
                {
                    AgDoctorAndScanner.SaveCsvReport(_lastScanRows, sfd.FileName);
                    _lblScanStatus.Text = "已导出: " + Path.GetFileName(sfd.FileName);
                }
            }
        }
    }
}
