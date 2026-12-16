using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace TempGuard
{
    // ============ PawnIO 驱动：检测 / 询问 / 自动下载安装 ============
    public static class PawnIoBoot
    {
        private const string SvcKey = @"SYSTEM\CurrentControlSet\Services\PawnIO";
        private const string SetupName = "PawnIO_setup.exe";

        private static readonly string[] Mirrors = new string[]
        {
            "https://gh-proxy.com/https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe",
            "https://ghproxy.net/https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe",
            "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe"
        };

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec,
            uint disposition, uint flags, IntPtr templ);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);

        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint OPEN_EXISTING = 3;

        // .NET Framework 的 FileStream 拒绝打开 Win32 设备路径，只能用 CreateFile。
        // 该驱动只接受“零权限 + 不共享”打开，带访问位或共享位都会返回 87。
        private static int DeviceOpenError(string path)
        {
            IntPtr h = CreateFile(path, 0, 0, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == IntPtr.Zero || h.ToInt64() == -1) return System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            CloseHandle(h);
            return 0;
        }

        public static bool IsInstalled()
        {
            try
            {
                if (Environment.GetEnvironmentVariable("TEMPGUARD_FORCE_NO_PAWNIO") == "1") return false;
                // 能打开 = 驱动已加载；32=被占用、5=无权限，同样说明设备存在
                int err = DeviceOpenError(@"\\.\PawnIO");
                if (err == 0 || err == 32 || err == 5) return true;
                Log("设备探测失败 err=" + err);
                return false;
            }
            catch (Exception ex) { Log("探测异常: " + ex.Message); return false; }
        }

        private static void Log(string msg)
        {
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "TempGuard-pawnio.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + Environment.NewLine);
            }
            catch { }
        }

        // 返回 false 表示用户选择退出程序
        public static bool Ensure()
        {
            // TEMPGUARD_FAKE_NO_PAWNIO=1 仅用于开发期测试安装链路
            bool forced = Environment.GetEnvironmentVariable("TEMPGUARD_FAKE_NO_PAWNIO") == "1";
            if (!forced && IsInstalled()) return true;

            DialogResult r = MessageBox.Show(
                "没有检测到 PawnIO 驱动。\n\n" +
                "CPU 温度需要这个开源签名驱动才能读取（GPU 温度不受影响）。\n" +
                "是否现在自动下载并安装？",
                "温度哨兵 · 缺少驱动",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button1);

            if (r != DialogResult.Yes) return false;

            string setup = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, SetupName);
            if (!File.Exists(setup))
            {
                setup = Path.Combine(Path.GetTempPath(), SetupName);
                if (!Download(setup))
                {
                    MessageBox.Show("驱动下载失败（网络不通或被拦截）。\n程序会继续运行，CPU 温度将使用 ACPI 估算值。",
                        "温度哨兵", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return true;
                }
            }

            if (!Install(setup))
            {
                MessageBox.Show("驱动安装没有完成。\n程序会继续运行，CPU 温度将使用 ACPI 估算值。",
                    "温度哨兵", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return true;
            }
            return true;
        }

        private static bool Download(string dest)
        {
            try
            {
                // .NET Framework 默认只开 TLS 1.0，GitHub 会拒绝握手
                try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288; }
                catch { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; }
                using (DownloadForm f = new DownloadForm(Mirrors, dest))
                {
                    f.ShowDialog();
                    return f.Success;
                }
            }
            catch { return false; }
        }

        private static bool Install(string setup)
        {
            try
            {
                Log("开始安装: " + setup + " 存在=" + File.Exists(setup));
                // 先清掉可能残留的旧注册，避免安装器报“已有安装”
                RunSetup(setup, "-uninstall -silent", 60000);
                Log("卸载步骤返回");
                RunSetup(setup, "-install -silent", 180000);
                Log("安装步骤返回");
                // 驱动设备节点要过一会儿才就绪，轮询最多 20 秒
                for (int i = 0; i < 40; i++)
                {
                    if (IsInstalled()) { Log("复验成功，用时 " + (i * 0.5) + "s"); return true; }
                    Thread.Sleep(500);
                }
                Log("复验超时，判定失败");
                return IsInstalled();
            }
            catch (Exception ex) { Log("安装异常: " + ex.Message); return false; }
        }

        private static void RunSetup(string setup, string args, int timeoutMs)
        {
            try
            {
                Process p = new Process();
                p.StartInfo.FileName = setup;
                p.StartInfo.Arguments = args;
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.CreateNoWindow = true;
                p.Start();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } }
                Log(args + " 退出码=" + p.ExitCode + " 主进程退出");
                WaitSetupIdle(timeoutMs);
                Log(args + " 子进程全部结束");
            }
            catch (Exception ex) { Log("启动安装器失败: " + ex.Message); }
        }

        // 安装器可能是引导壳，会再拉起子进程，等它彻底安静
        private static void WaitSetupIdle(int timeoutMs)
        {
            int waited = 0;
            while (waited < timeoutMs)
            {
                bool any = false;
                foreach (Process q in Process.GetProcessesByName("PawnIO_setup")) { any = true; break; }
                if (!any) return;
                Thread.Sleep(500);
                waited += 500;
            }
        }

        // 下载进度窗口
        private class DownloadForm : Form
        {
            public bool Success;
            private string[] _urls;
            private string _dest;
            private Label _lb;
            private ProgressBar _bar;
            private System.Windows.Forms.Timer _tm;
            private volatile int _pct;
            private volatile bool _done;
            private volatile string _msg = "正在连接下载服务器…";

            public DownloadForm(string[] urls, string dest)
            {
                _urls = urls;
                _dest = dest;

                Text = "正在获取 PawnIO 驱动";
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = false;
                MinimizeBox = false;
                ControlBox = false;
                StartPosition = FormStartPosition.CenterScreen;
                ClientSize = new Size(380, 104);
                TopMost = true;
                BackColor = Color.White;

                _lb = new Label();
                _lb.Text = _msg;
                _lb.AutoSize = false;
                _lb.Location = new Point(18, 18);
                _lb.Size = new Size(344, 20);
                Controls.Add(_lb);

                _bar = new ProgressBar();
                _bar.Location = new Point(18, 48);
                _bar.Size = new Size(344, 18);
                _bar.Minimum = 0;
                _bar.Maximum = 100;
                Controls.Add(_bar);

                _tm = new System.Windows.Forms.Timer();
                _tm.Interval = 120;
                _tm.Tick += delegate { OnTick(); };
            }

            protected override void OnShown(EventArgs e)
            {
                base.OnShown(e);
                _tm.Start();
                ThreadPool.QueueUserWorkItem(delegate { Work(); });
            }

            private void OnTick()
            {
                _lb.Text = _msg;
                if (_pct > 0 && _pct <= 100) _bar.Value = _pct;
                if (_done)
                {
                    _tm.Stop();
                    DialogResult = Success ? DialogResult.OK : DialogResult.Cancel;
                    Close();
                }
            }

            private void Work()
            {
                foreach (string url in _urls)
                {
                    try
                    {
                        _msg = "正在下载 PawnIO 驱动…";
                        _pct = 0;
                        HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                        req.UserAgent = "TempGuard";
                        req.Timeout = 20000;
                        req.ReadWriteTimeout = 30000;
                        using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                        using (Stream rs = resp.GetResponseStream())
                        using (FileStream fs = new FileStream(_dest, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            long total = resp.ContentLength;
                            long got = 0;
                            byte[] buf = new byte[8192];
                            int n;
                            while ((n = rs.Read(buf, 0, buf.Length)) > 0)
                            {
                                fs.Write(buf, 0, n);
                                got += n;
                                if (total > 0) _pct = (int)(got * 100L / total);
                            }
                        }
                        if (new FileInfo(_dest).Length > 1024 * 1024)
                        {
                            _msg = "下载完成，正在安装…";
                            Success = true;
                            _done = true;
                            return;
                        }
                    }
                    catch { }
                }
                _msg = "下载失败";
                Success = false;
                _done = true;
            }
        }
    }
}
