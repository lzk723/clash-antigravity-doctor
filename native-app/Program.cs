using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Clash 节点体检 & 反重力连通预检")]
[assembly: AssemblyDescription("Clash 节点三库交叉无感体检与反重力真实链路预检唤醒工具")]
[assembly: AssemblyProduct("ClashAgDoctor")]
[assembly: AssemblyVersion("2.2.0.0")]
[assembly: AssemblyFileVersion("2.2.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace ClashAgDoctor
{
    static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        public static Icon CreateRuntimeIcon()
        {
            using (Bitmap bmp = new Bitmap(64, 64))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (LinearGradientBrush bg = new LinearGradientBrush(
                    new Rectangle(4, 4, 56, 56),
                    Color.FromArgb(37, 99, 235),
                    Color.FromArgb(16, 185, 129),
                    45f))
                {
                    g.FillEllipse(bg, 4, 4, 56, 56);
                }

                using (Pen ring = new Pen(Color.FromArgb(220, 255, 255, 255), 3.5f))
                {
                    g.DrawEllipse(ring, 14, 14, 36, 36);
                }

                using (Pen checkPen = new Pen(Color.White, 5.5f))
                {
                    checkPen.StartCap = LineCap.Round;
                    checkPen.EndCap = LineCap.Round;
                    checkPen.LineJoin = LineJoin.Round;
                    g.DrawLines(checkPen, new Point[]
                    {
                        new Point(21, 33),
                        new Point(29, 41),
                        new Point(44, 24)
                    });
                }

                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)3072;
            }
            catch { }

            // 支持命令行无界面自动化自检验收模式 (--self-test)
            if (args != null && args.Length > 0 && args[0] == "--self-test")
            {
                try
                {
                    AgLiveReport rep = AgDoctorAndScanner.TestAntigravityLiveAsync().GetAwaiter().GetResult();
                    System.Text.StringBuilder sb = new System.Text.StringBuilder();
                    sb.AppendLine("SELF_TEST_OK=" + rep.Ok + " | LEVEL=" + rep.Level);
                    sb.AppendLine("SUMMARY=" + rep.Summary);
                    foreach (AgCheckItem c in rep.Checks)
                    {
                        sb.AppendLine("  [" + (c.Ok ? "OK" : "FAIL") + "] " + c.Name + " -> " + c.Detail);
                    }
                    if (args.Length > 1 && args[1] == "--with-scan")
                    {
                        CoreInfo ci = MihomoClient.ReadCoreInfo();
                        ApiResponse pr = MihomoClient.ApiAsync("GET", "/proxies").GetAwaiter().GetResult();
                        System.Collections.Generic.Dictionary<string, object> pMap = MihomoClient.GetDict(pr.Body, "proxies");
                        System.Collections.Generic.List<string> allN = MihomoClient.GetStrList(MihomoClient.GetDict(pMap, ci.MainGroup), "all");
                        System.Collections.Generic.List<string> testNodes = new System.Collections.Generic.List<string>();
                        foreach (string item in allN)
                        {
                            if (!MihomoClient.IsFakeNode(item) && !MihomoClient.IsInternalGroupName(item) && testNodes.Count < 2)
                                testNodes.Add(item);
                        }
                        System.Collections.Generic.List<NodeScanRow> rows = AgDoctorAndScanner.RunNodeScanAsync(testNodes, null, CancellationToken.None).GetAwaiter().GetResult();
                        foreach (NodeScanRow r in rows)
                        {
                            sb.AppendLine("  [SCAN] " + r.Node + " => " + r.Ip + " (" + r.IpApi + "/" + r.IpSb + "/" + r.IpInfo + " => " + r.Agree + ")");
                        }
                    }
                    if (args.Length > 1 && args[1] == "--with-report")
                    {
                        CurrentNodeFullReport nr = NodePurityInspector.InspectCurrentNodeAsync().GetAwaiter().GetResult();
                        sb.AppendLine();
                        sb.AppendLine(nr.ToPlainText());
                    }
                    if (args.Length > 2)
                    {
                        System.IO.File.WriteAllText(args[2], sb.ToString(), System.Text.Encoding.UTF8);
                    }
                    else
                    {
                        Console.OutputEncoding = System.Text.Encoding.UTF8;
                        Console.Write(sb.ToString());
                    }
                    return rep.Ok ? 0 : 2;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("SELF_TEST_ERR=" + ex.ToString());
                    return 1;
                }
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\ClashAgDoctor_NativeSingleInstance_v2", out createdNew))
            {
                if (!createdNew)
                {
                    try
                    {
                        Process cur = Process.GetCurrentProcess();
                        foreach (Process p in Process.GetProcessesByName(cur.ProcessName))
                        {
                            if (p.Id != cur.Id && p.MainWindowHandle != IntPtr.Zero)
                            {
                                ShowWindow(p.MainWindowHandle, 9); // SW_RESTORE
                                SetForegroundWindow(p.MainWindowHandle);
                                break;
                            }
                        }
                    }
                    catch { }
                    return 0;
                }

                try { SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(CreateRuntimeIcon()));
                return 0;
            }
        }
    }
}
