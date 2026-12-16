// 温度哨兵 安装程序：自解压安装，带路径选择、快捷方式、卸载登记
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TempGuardSetup
{
    public class InstallForm : Form
    {
        private const string APPNAME = "温度哨兵";
        private const string REGPATH = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TempGuard";
        private const string PAYLOAD = "payload.zip";

        private readonly bool _uninstallMode;
        private readonly bool _silent;
        private string _silentDir = "";

        private TextBox _txtPath;
        private Button _btnBrowse;
        private CheckBox _cbDesktop, _cbStart, _cbLaunch;
        private Button _btnGo, _btnClose;
        private ProgressBar _bar;
        private Label _lblStatus;
        private Timer _closer;

        private static readonly Color BG = Color.FromArgb(22, 24, 29);
        private static readonly Color CARD = Color.FromArgb(32, 35, 42);
        private static readonly Color TXT = Color.FromArgb(232, 236, 243);
        private static readonly Color DIM = Color.FromArgb(150, 158, 172);
        private static readonly Color ACC = Color.FromArgb(74, 222, 128);

        public InstallForm(string[] args)
        {
            foreach (string a in args)
            {
                string s = a.Trim();
                if (s.Equals("/uninstall", StringComparison.OrdinalIgnoreCase)) _uninstallMode = true;
                else if (s.Equals("/silent", StringComparison.OrdinalIgnoreCase)) _silent = true;
                else if (s.StartsWith("/dir=", StringComparison.OrdinalIgnoreCase)) _silentDir = s.Substring(5).Trim('"');
            }

            Text = _uninstallMode ? APPNAME + " 卸载" : APPNAME + " 安装";
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 406);
            BackColor = BG;
            Font = new Font("Microsoft YaHei UI", 9f);
            ForeColor = TXT;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildUi();
            _closer = new Timer();
            _closer.Interval = 2000;
            _closer.Tick += delegate { _closer.Stop(); Close(); };
            Load += delegate
            {
                DarkTitle();
                if (_silent) { DoSilent(); }
            };
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        private void DarkTitle()
        {
            int on = 1;
            int r = DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));
            if (r != 0) DwmSetWindowAttribute(Handle, 19, ref on, sizeof(int));
            int round = 2;
            DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        }

        private void DragWindow(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(Handle, 0x00A1, new IntPtr(2), IntPtr.Zero);
        }

        private Button MkTitleBtn(string text, int x, bool danger)
        {
            Button b = new Button();
            b.Text = text;
            b.Bounds = new Rectangle(x, 0, 44, 34);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = Color.FromArgb(30, 33, 39);
            b.ForeColor = DIM;
            b.TabStop = false;
            b.Font = new Font("Segoe UI", 10f);
            b.MouseEnter += delegate { b.BackColor = danger ? Color.FromArgb(196, 62, 66) : Color.FromArgb(48, 52, 62); b.ForeColor = TXT; };
            b.MouseLeave += delegate { b.BackColor = Color.FromArgb(30, 33, 39); b.ForeColor = DIM; };
            return b;
        }

        private Label MkLabel(string text, int x, int y, int w, Font f, Color c)
        {
            Label l = new Label();
            l.Text = text; l.Bounds = new Rectangle(x, y, w, 22);
            l.Font = f; l.ForeColor = c; l.BackColor = Color.Transparent;
            l.AutoSize = false;
            Controls.Add(l);
            return l;
        }

        private void BuildUi()
        {
            Panel bar = new Panel();
            bar.Bounds = new Rectangle(0, 0, 560, 34);
            bar.BackColor = Color.FromArgb(30, 33, 39);
            bar.MouseDown += DragWindow;
            Controls.Add(bar);

            Label tl = new Label();
            tl.Text = _uninstallMode ? APPNAME + " · 卸载" : APPNAME + " · 安装程序";
            tl.Bounds = new Rectangle(14, 8, 260, 20);
            tl.ForeColor = TXT;
            tl.BackColor = Color.Transparent;
            tl.Font = new Font("Microsoft YaHei UI", 9f);
            tl.MouseDown += DragWindow;
            bar.Controls.Add(tl);

            Label ver = new Label();
            ver.Text = "v1.0";
            ver.Bounds = new Rectangle(370, 8, 88, 20);
            ver.TextAlign = ContentAlignment.TopRight;
            ver.ForeColor = DIM;
            ver.BackColor = Color.Transparent;
            ver.Font = new Font("Segoe UI", 9f);
            bar.Controls.Add(ver);

            Button bmin = MkTitleBtn("—", 472, false);
            bmin.Click += delegate { WindowState = FormWindowState.Minimized; };
            bar.Controls.Add(bmin);
            Button bclose = MkTitleBtn("✕", 516, true);
            bclose.Click += delegate { Close(); };
            bar.Controls.Add(bclose);

            MkLabel(APPNAME, 22, 50, 200, new Font("Microsoft YaHei UI", 17f, FontStyle.Bold), TXT);
            MkLabel("CPU / GPU 温度监视 · 任务栏常显", 24, 86, 400, new Font("Microsoft YaHei UI", 9f), DIM);

            Panel card = new Panel();
            card.Bounds = new Rectangle(20, 118, 520, 170);
            card.BackColor = CARD;
            Controls.Add(card);

            Label lp = new Label();
            lp.Text = "安装位置"; lp.Bounds = new Rectangle(18, 18, 70, 20);
            lp.ForeColor = DIM; lp.BackColor = Color.Transparent;
            card.Controls.Add(lp);

            _txtPath = new TextBox();
            _txtPath.Bounds = new Rectangle(18, 42, 420, 26);
            _txtPath.BackColor = Color.FromArgb(20, 22, 27);
            _txtPath.ForeColor = TXT;
            _txtPath.BorderStyle = BorderStyle.FixedSingle;
            _txtPath.Text = DefaultDir();
            _txtPath.Enabled = !_uninstallMode;
            card.Controls.Add(_txtPath);

            _btnBrowse = new Button();
            _btnBrowse.Text = "浏览…";
            _btnBrowse.Bounds = new Rectangle(446, 41, 56, 27);
            _btnBrowse.FlatStyle = FlatStyle.Flat;
            _btnBrowse.FlatAppearance.BorderColor = Color.FromArgb(64, 70, 84);
            _btnBrowse.BackColor = Color.FromArgb(44, 48, 58);
            _btnBrowse.ForeColor = TXT;
            _btnBrowse.Enabled = !_uninstallMode;
            _btnBrowse.Click += delegate { PickDir(); };
            card.Controls.Add(_btnBrowse);

            _cbDesktop = MkCheck(card, "创建桌面快捷方式", 18, 82, true);
            _cbStart = MkCheck(card, "添加到开始菜单", 18, 110, true);
            _cbLaunch = MkCheck(card, "安装完成后立即启动", 18, 138, true);
            if (_uninstallMode) { _cbDesktop.Enabled = false; _cbStart.Enabled = false; _cbLaunch.Enabled = false; }

            _bar = new ProgressBar();
            _bar.Bounds = new Rectangle(22, 308, 516, 8);
            _bar.Style = ProgressBarStyle.Continuous;
            Controls.Add(_bar);

            _lblStatus = MkLabel("准备就绪。", 24, 322, 480, new Font("Microsoft YaHei UI", 9f), DIM);

            _btnGo = new Button();
            _btnGo.Text = _uninstallMode ? "卸载" : "开始安装";
            _btnGo.Bounds = new Rectangle(400, 350, 140, 38);
            _btnGo.FlatStyle = FlatStyle.Flat;
            _btnGo.FlatAppearance.BorderSize = 0;
            _btnGo.BackColor = _uninstallMode ? Color.FromArgb(248, 113, 113) : ACC;
            _btnGo.ForeColor = Color.FromArgb(16, 20, 18);
            _btnGo.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            _btnGo.Click += delegate { if (_uninstallMode) DoUninstall(); else DoInstall(); };
            Controls.Add(_btnGo);

            _btnClose = new Button();
            _btnClose.Text = "关闭";
            _btnClose.Bounds = new Rectangle(310, 350, 80, 38);
            _btnClose.FlatStyle = FlatStyle.Flat;
            _btnClose.FlatAppearance.BorderColor = Color.FromArgb(64, 70, 84);
            _btnClose.BackColor = Color.FromArgb(40, 44, 54);
            _btnClose.ForeColor = TXT;
            _btnClose.Click += delegate { Close(); };
            Controls.Add(_btnClose);
        }

        private CheckBox MkCheck(Control parent, string text, int x, int y, bool on)
        {
            CheckBox c = new CheckBox();
            c.Text = text; c.Bounds = new Rectangle(x, y, 230, 24);
            c.Checked = on; c.ForeColor = TXT; c.BackColor = Color.Transparent;
            c.FlatStyle = FlatStyle.System;
            parent.Controls.Add(c);
            return c;
        }

        private static string DefaultDir()
        {
            string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(Path.Combine(lad, "Programs"), "TempGuard");
        }

        private void PickDir()
        {
            FolderBrowserDialog fd = new FolderBrowserDialog();
            fd.Description = "选择安装位置";
            fd.SelectedPath = _txtPath.Text;
            if (fd.ShowDialog(this) == DialogResult.OK) _txtPath.Text = Path.Combine(fd.SelectedPath, "TempGuard");
        }

        private void DoSilent()
        {
            if (_uninstallMode) { Uninstall(true); return; }
            string dir = _silentDir.Length > 0 ? _silentDir : DefaultDir();
            Install(dir, true, true, false);
        }

        // ---------------- 安装 -------------
        private void DoInstall()
        {
            _btnGo.Enabled = false;
            string dir = _txtPath.Text.Trim();
            if (dir.Length == 0) { _btnGo.Enabled = true; return; }
            Install(dir, _cbDesktop.Checked, _cbStart.Checked, _cbLaunch.Checked);
        }

        private void Install(string dir, bool desktop, bool startMenu, bool launch)
        {
            try
            {
                _lblStatus.Text = "正在释放文件…";
                Application.DoEvents();
                Directory.CreateDirectory(dir);

                List<string> errors = ExtractAll(dir);
                _bar.Value = 60;
                _lblStatus.Text = "正在创建快捷方式…";
                Application.DoEvents();

                string exe = Path.Combine(dir, "TempGuard.exe");
                if (desktop) MakeShortcut(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), exe);
                if (startMenu) MakeShortcut(Environment.GetFolderPath(Environment.SpecialFolder.Programs), exe);

                string self = Application.ExecutablePath;
                string unexe = Path.Combine(dir, "uninstall.exe");
                try
                {
                    if (!string.Equals(self, unexe, StringComparison.OrdinalIgnoreCase)) File.Copy(self, unexe, true);
                }
                catch { unexe = self; }
                MakeShortcutArgs(dir, unexe, "/uninstall", "卸载温度哨兵", exe);
                if (startMenu) MakeShortcutArgs(Environment.GetFolderPath(Environment.SpecialFolder.Programs), unexe, "/uninstall", "卸载温度哨兵", exe);
                _bar.Value = 85;

                WriteUninstallInfo(dir, unexe);
                _bar.Value = 100;

                if (errors.Count > 0)
                    _lblStatus.Text = "完成，但有 " + errors.Count + " 个文件未能写入（程序可能正在运行）。";
                else
                    _lblStatus.Text = "安装完成：" + dir + "，窗口即将关闭…";

                if (launch)
                {
                    try { Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = dir }); } catch { }
                }

                if (!_silent)
                {
                    _btnGo.Visible = false;
                    _btnClose.Text = "立即关闭";
                    _closer.Start();
                }
                else Close();
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "安装失败：" + ex.Message;
                _btnGo.Enabled = true;
                _btnGo.Text = "重试";
                if (_silent) Environment.Exit(1);
            }
        }

        private List<string> ExtractAll(string dir)
        {
            List<string> failed = new List<string>();
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(PAYLOAD))
            {
                if (s == null) throw new Exception("找不到内置安装数据");
                using (ZipArchive za = new ZipArchive(s, ZipArchiveMode.Read))
                {
                    int n = 0, total = za.Entries.Count;
                    foreach (ZipArchiveEntry e in za.Entries)
                    {
                        n++;
                        string rel = e.FullName.Replace('/', Path.DirectorySeparatorChar);
                        string dest = Path.Combine(dir, rel);
                        if (rel.EndsWith(Path.DirectorySeparatorChar.ToString()))
                        {
                            Directory.CreateDirectory(dest);
                            continue;
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        try
                        {
                            using (Stream src = e.Open())
                            using (FileStream fs = new FileStream(dest, FileMode.Create, FileAccess.Write))
                                src.CopyTo(fs);
                        }
                        catch { failed.Add(rel); }
                        if (n % 5 == 0)
                        {
                            _bar.Value = Math.Min(55, 5 + (int)(50.0 * n / Math.Max(1, total)));
                            Application.DoEvents();
                        }
                    }
                }
            }
            return failed;
        }

        private void WriteUninstallInfo(string dir, string unexe)
        {
            string self = unexe;
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(REGPATH))
            {
                k.SetValue("DisplayName", APPNAME + " (TempGuard)");
                k.SetValue("DisplayVersion", "1.0");
                k.SetValue("Publisher", "TempGuard");
                k.SetValue("DisplayIcon", Path.Combine(dir, "TempGuard.exe") + ",0");
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", "\"" + self + "\" /uninstall");
                k.SetValue("QuietUninstallString", "\"" + self + "\" /uninstall /silent");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", 7400, RegistryValueKind.DWord);
            }
        }

        // WScript.Shell 建 .lnk，避免依赖 COM 类型库
        private void MakeShortcut(string folder, string target)
        {
            WriteLnk(folder, APPNAME + ".lnk", target, "", APPNAME + " - CPU/GPU 温度监视", target);
        }

        private void MakeShortcutArgs(string folder, string target, string args, string name, string iconSource)
        {
            WriteLnk(folder, name + ".lnk", target, args, name, iconSource);
        }

        private void WriteLnk(string folder, string fileName, string target, string args, string desc, string iconSource)
        {
            try
            {
                string lnk = Path.Combine(folder, fileName);
                object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                Type st = shell.GetType();
                object link = st.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                Type lt = link.GetType();
                lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
                lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(target) });
                if (!string.IsNullOrEmpty(args))
                    lt.InvokeMember("Arguments", BindingFlags.SetProperty, null, link, new object[] { args });
                lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { iconSource + ",0" });
                lt.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { desc });
                lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            }
            catch { }
        }

        // ---------------- 卸载 -------------
        private string InstalledDir()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(REGPATH))
                {
                    if (k != null)
                    {
                        object o = k.GetValue("InstallLocation");
                        if (o != null) return o.ToString();
                    }
                }
            }
            catch { }
            return DefaultDir();
        }

        private void DoUninstall()
        {
            if (!_uninstallMode)
            {
                if (MessageBox.Show(this, "确定要卸载 " + APPNAME + " 吗？", "卸载确认",
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            }
            Uninstall(false);
        }

        // 后台延时删除：等本进程退出后再清空目录，兼容“卸载器就在目录内”的情况
        private void QueueCleanup(string dir)
        {
            try
            {
                string cmd = "/c ping -n 6 127.0.0.1 >nul & rmdir /s /q \"" + dir + "\""
                               + " & ping -n 3 127.0.0.1 >nul & if exist \"" + dir + "\" rmdir /s /q \"" + dir + "\"";
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", cmd);
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.UseShellExecute = false;
                psi.WorkingDirectory = Path.GetTempPath();
                Process.Start(psi);
            }
            catch { }
        }

        private void Uninstall(bool silent)
        {
            string dir = InstalledDir();
            try
            {
                foreach (Process p in Process.GetProcessesByName("TempGuard"))
                {
                    try { p.Kill(); p.WaitForExit(2000); } catch { }
                }
                string selfExe = Application.ExecutablePath;
                // 避免自身工作目录锁住安装目录
                try { Environment.CurrentDirectory = Path.GetTempPath(); } catch { }
                if (Directory.Exists(dir))
                {
                    try { Directory.Delete(dir, true); }
                    catch
                    {
                        // 卸载器自身就在目录里，进程未退出时删不掉，交给后台命令延时重试
                        QueueCleanup(dir);
                    }
                }

                string desk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), APPNAME + ".lnk");
                string prog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), APPNAME + ".lnk");
                string progUn = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "卸载温度哨兵.lnk");
                if (File.Exists(desk)) File.Delete(desk);
                if (File.Exists(prog)) File.Delete(prog);
                if (File.Exists(progUn)) File.Delete(progUn);

                try { Registry.CurrentUser.DeleteSubKeyTree(REGPATH, false); } catch { }

                if (silent) { Close(); return; }
                _lblStatus.Text = "已卸载，窗口即将关闭。设置与报警日志保留在 %APPDATA%\\TempGuard。";
                _btnGo.Visible = false;
                _btnClose.Text = "立即关闭";
                _closer.Start();
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "卸载出错：" + ex.Message;
                if (silent) Environment.Exit(1);
            }
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new InstallForm(args));
        }
    }
}
