using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using LibreHardwareMonitor.Hardware;

namespace TempGuard
{
    // ================= 设置 =================
    public class AppSettings
    {
        public int CpuWarn = 85;
        public int CpuCrit = 95;
        public int GpuWarn = 80;
        public int GpuCrit = 88;
        public int IntervalMs = 2000;
        public bool Sound = true;
        public bool TopMost = true;
        public bool AutoStart = false;
        public bool BadgeOn = true;
        public int BadgeX = 0;
        public int BadgeY = 0;

        private static string Dir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TempGuard");
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                return d;
            }
        }
        public static string FilePath { get { return Path.Combine(Dir, "settings.json"); } }
        public static string AlertCsv { get { return Path.Combine(Dir, "alerts.csv"); } }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    string json = File.ReadAllText(FilePath, Encoding.UTF8);
                    AppSettings s = new JavaScriptSerializer().Deserialize<AppSettings>(json);
                    if (s != null) return s;
                }
            }
            catch { }
            return new AppSettings();
        }

        public void Save()
        {
            try { File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(this), Encoding.UTF8); }
            catch { }
        }
    }

    // ================= 采样快照 =================
    public class Snapshot
    {
        public float CpuTemp = -1f;
        public float CpuLoad = -1f;
        public float GpuTemp = -1f;
        public float GpuLoad = -1f;
        public float GpuMemUsed = -1f;
        public float GpuMemTotal = -1f;
        public float GpuFan = -1f;
        public bool CpuOk;
        public bool GpuOk;
        public float CpuMax = -1f;
        public float GpuMax = -1f;
        public string CpuNote = "";
        public DateTime Stamp = DateTime.Now;
    }

    // ================= 硬件读取 =================
    public class HardwareMonitor : IDisposable
    {
        private Computer _pc;
        private bool _lhmReady;
        private string _lhmError = "";
        private bool _nvmlReady;
        private IntPtr _nvmlDevice = IntPtr.Zero;
        private string _gpuName = "";
        private readonly object _sync = new object();

        // ---- NVML ----
        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlUtilization { public uint Gpu; public uint Memory; }
        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlMemory { public ulong Total; public ulong Free; public ulong Used; }

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlInit_v2();
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlShutdown();
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temp);
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization util);
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory mem);
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint speed);
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        private static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);

        public string CpuSourceName { get { return _lhmReady ? "LibreHardwareMonitor" : "ACPI 估算"; } }
        public string GpuSourceName { get { return _nvmlReady ? _gpuName : "不可用"; } }

        public void Open()
        {
            try
            {
                _pc = new Computer();
                _pc.IsCpuEnabled = true;
                _pc.Open();
                _lhmReady = true;
            }
            catch (Exception ex)
            {
                _lhmReady = false;
                _lhmError = ex.Message;
            }

            try
            {
                if (nvmlInit_v2() == 0)
                {
                    IntPtr dev;
                    if (nvmlDeviceGetHandleByIndex_v2(0, out dev) == 0)
                    {
                        _nvmlDevice = dev;
                        StringBuilder sb = new StringBuilder(96);
                        nvmlDeviceGetName(dev, sb, 96);
                        _gpuName = sb.ToString();
                        _nvmlReady = true;
                    }
                }
            }
            catch { _nvmlReady = false; }
        }

        public Snapshot Read()
        {
            Snapshot s = new Snapshot();
            lock (_sync)
            {
                ReadCpu(s);
                ReadGpu(s);
            }
            s.Stamp = DateTime.Now;
            return s;
        }

        private float _cpuMax = -1f, _gpuMax = -1f;

        private void ReadCpu(Snapshot s)
        {
            if (_lhmReady && _pc != null)
            {
                try
                {
                    float temp = -1f, load = -1f, coreMax = -1f, avgLoad = -1f;
                    int loadCount = 0;
                    float loadSum = 0f;

                    foreach (IHardware hw in _pc.Hardware)
                    {
                        if (hw.HardwareType != HardwareType.Cpu) continue;
                        hw.Update();
                        foreach (ISensor sensor in hw.Sensors)
                        {
                            if (!sensor.Value.HasValue) continue;
                            float v = sensor.Value.Value;
                            if (sensor.SensorType == SensorType.Temperature)
                            {
                                if (sensor.Name == "CPU Package") temp = v;
                                else if (sensor.Name == "Core Max") coreMax = Math.Max(coreMax, v);
                                else if (sensor.Name == "Core Average") coreMax = Math.Max(coreMax, v);
                            }
                            else if (sensor.SensorType == SensorType.Load)
                            {
                                if (sensor.Name == "CPU Total") load = v;
                                else if (sensor.Name.StartsWith("CPU Core #"))
                                {
                                    loadSum += v; loadCount++;
                                }
                            }
                        }
                    }
                    if (temp < 0) temp = coreMax;
                    if (load < 0 && loadCount > 0) avgLoad = loadSum / loadCount;
                    if (load < 0) load = avgLoad;

                    if (temp > 0)
                    {
                        s.CpuOk = true;
                        s.CpuTemp = temp;
                        s.CpuLoad = load;
                        s.CpuNote = "";
                        if (temp > _cpuMax) _cpuMax = temp;
                        s.CpuMax = _cpuMax;
                        return;
                    }
                }
                catch { }
            }

            // 回退：ACPI 热区（精度差，标注出来）
            try
            {
                float best = -1f;
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM MSAcpi_ThermalZoneTemperature"))
                {
                    foreach (ManagementBaseObject mo in searcher.Get())
                    {
                        object raw = mo["CurrentTemperature"];
                        if (raw == null) continue;
                        float c = (Convert.ToSingle(raw) / 10f) - 273.15f;
                        if (c > best) best = c;
                    }
                }
                if (best > 0)
                {
                    s.CpuOk = true;
                    s.CpuTemp = best;
                    s.CpuNote = "ACPI 估算";
                    if (best > _cpuMax) _cpuMax = best;
                    s.CpuMax = _cpuMax;
                    return;
                }
            }
            catch { }

            s.CpuOk = false;
            s.CpuNote = _lhmReady ? "读取失败" : (_lhmError.Length > 0 ? "需管理员权限" : "驱动未就绪");
        }

        private void ReadGpu(Snapshot s)
        {
            if (!_nvmlReady || _nvmlDevice == IntPtr.Zero) return;
            try
            {
                uint t;
                if (nvmlDeviceGetTemperature(_nvmlDevice, 0, out t) == 0 && t > 0 && t < 200)
                {
                    s.GpuTemp = t;
                    s.GpuOk = true;
                    if (t > _gpuMax) _gpuMax = t;
                    s.GpuMax = _gpuMax;
                }
                NvmlUtilization u;
                if (nvmlDeviceGetUtilizationRates(_nvmlDevice, out u) == 0) s.GpuLoad = u.Gpu;
                NvmlMemory m;
                if (nvmlDeviceGetMemoryInfo(_nvmlDevice, out m) == 0 && m.Total > 0)
                {
                    s.GpuMemUsed = m.Used / 1048576f;
                    s.GpuMemTotal = m.Total / 1048576f;
                }
                uint fan;
                if (nvmlDeviceGetFanSpeed(_nvmlDevice, out fan) == 0) s.GpuFan = fan;
            }
            catch { }
        }

        public void Dispose()
        {
            try { if (_nvmlReady) nvmlShutdown(); } catch { }
            try { if (_pc != null) _pc.Close(); } catch { }
        }
    }

    // ================= 托盘图标格定位 =================
    // 找到本程序托盘图标在通知区域里的那一格，温度条要占住它
    public static class TraySlotProbe
    {
        public static Rectangle Find(string namePrefix)
        {
            try
            {
                System.Windows.Automation.AutomationElement root = System.Windows.Automation.AutomationElement.RootElement;
                System.Windows.Automation.AutomationElement bar = root.FindFirst(
                    System.Windows.Automation.TreeScope.Children,
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.ClassNameProperty, "Shell_TrayWnd"));
                if (bar == null) return Rectangle.Empty;

                System.Windows.Automation.AutomationElementCollection all = bar.FindAll(
                    System.Windows.Automation.TreeScope.Descendants,
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.ControlTypeProperty,
                        System.Windows.Automation.ControlType.Button));
                foreach (System.Windows.Automation.AutomationElement b in all)
                {
                    string n = "";
                    try { n = b.Current.Name; } catch { }
                    if (n != null && n.IndexOf(namePrefix) >= 0)
                    {
                        System.Windows.Rect r = b.Current.BoundingRectangle;
                        if (r.Width < 4 || r.Height < 4) continue;
                        return new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height);
                    }
                }
            }
            catch { }
            return Rectangle.Empty;
        }
    }

    // ================= 通知区域温度条 =================
    // 常驻在通知区域上的小横条，直接显示 CPU / GPU 温度，不用悬停看气泡。
    public class TrayBadge : Form
    {
        private int _cpu = -1, _gpu = -1;
        private bool _cok, _gok;
        private Color _cc = Color.FromArgb(74, 222, 128), _gc = Color.FromArgb(96, 165, 250);
        private bool _dragging;
        private Point _downPos;
        private Point _startPos;

        public bool AllowDrag = true;
        public bool Compact = true;   // 竖排两行小块，占托盘图标那一格

        public TrayBadge()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(28, 30, 36);
            Cursor = Cursors.Hand;
            if (Compact)
            {
                ClientSize = new Size(32, 48);
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            }
            else
            {
                ClientSize = new Size(96, 26);
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            }
            SetRounded();
        }

        protected override System.Windows.Forms.CreateParams CreateParams
        {
            get
            {
                System.Windows.Forms.CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE：点了不抢焦点
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW：不进 Alt+Tab
                return cp;
            }
        }

        private void SetRounded()
        {
            using (GraphicsPath p = Round(new Rectangle(0, 0, ClientSize.Width, ClientSize.Height), 12))
            {
                if (Region != null) Region.Dispose();
                Region = new Region(p);
            }
        }

        public static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        // 任务栏重绘时会盖住普通置顶窗口，每次刷新都重新压回最上层
        public void BringToTop()
        {
            try
            {
                SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
            }
            catch { }
        }

        public void SetValues(int cpu, bool cok, int gpu, bool gok, Color cc, Color gc)
        {
            _cpu = cpu; _cok = cok; _gpu = gpu; _gok = gok; _cc = cc; _gc = gc;
            if (Compact)
            {
                Invalidate();
                return;
            }
            int w = Measure();
            if (ClientSize.Width != w)
            {
                ClientSize = new Size(w, 26);
                SetRounded();
            }
            Invalidate();
        }

        private string Txt(int v, bool ok) { return ok ? v.ToString() + "°" : "--"; }

        private int Measure()
        {
            using (Graphics g = CreateGraphics())
            {
                int w1 = TextRenderer.MeasureText(g, Txt(_cpu, _cok), Font, new Size(int.MaxValue, 26), TextFormatFlags.NoPadding).Width;
                int w2 = TextRenderer.MeasureText(g, Txt(_gpu, _gok), Font, new Size(int.MaxValue, 26), TextFormatFlags.NoPadding).Width;
                return 18 + 6 + w1 + 12 + 6 + w2 + 14;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            using (GraphicsPath p = Round(new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1), Compact ? 10 : 12))
            {
                Rectangle fr = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height);
                using (LinearGradientBrush lb = new LinearGradientBrush(fr,
                    Color.FromArgb(36, 39, 48), Color.FromArgb(20, 22, 27), LinearGradientMode.Vertical))
                    g.FillPath(lb, p);
                using (Pen pen = new Pen(Color.FromArgb(62, 69, 84), 1f)) g.DrawPath(pen, p);
                if (Compact)
                {
                    // 顶部一道细高光，做出玻璃质感
                    using (Pen hp = new Pen(Color.FromArgb(70, 255, 255, 255), 1f))
                        g.DrawLine(hp, 7, 1.5f, ClientSize.Width - 8, 1.5f);
                }
            }

            if (Compact)
            {
                int w = ClientSize.Width, h = ClientSize.Height;
                Rectangle top = new Rectangle(0, 3, w, (h - 8) / 2);
                Rectangle bottom = new Rectangle(0, h / 2 + 1, w, (h - 8) / 2);
                TextRenderer.DrawText(g, Txt(_cpu, _cok), Font, top, _cc,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, Txt(_gpu, _gok), Font, bottom, _gc,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                using (Pen sp = new Pen(Color.FromArgb(48, 52, 62), 1f))
                    g.DrawLine(sp, 6, h / 2 - 0.5f, w - 7, h / 2 - 0.5f);
                return;
            }

            int x = 9;
            int cy = ClientSize.Height / 2;
            x = DrawItem(g, x, cy, Txt(_cpu, _cok), _cc);
            x += 8;
            x = DrawItem(g, x, cy, Txt(_gpu, _gok), _gc);
        }

        private int DrawItem(Graphics g, int x, int cy, string text, Color dot)
        {
            using (SolidBrush b = new SolidBrush(dot))
                g.FillEllipse(b, x, cy - 3, 6, 6);
            x += 6 + 4;
            Size sz = TextRenderer.MeasureText(g, text, Font, new Size(int.MaxValue, 26), TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, text, Font, new Point(x, cy - sz.Height / 2),
                Color.FromArgb(236, 240, 246), TextFormatFlags.NoPadding);
            return x + sz.Width;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && AllowDrag)
            {
                _dragging = true;
                _downPos = Cursor.Position;
                _startPos = Location;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging)
            {
                Point d = Cursor.Position;
                Point np = new Point(_startPos.X + (d.X - _downPos.X), _startPos.Y + (d.Y - _downPos.Y));
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                Rectangle sb = Screen.PrimaryScreen.Bounds;
                if (np.X < sb.Left - 20) np.X = sb.Left - 20;
                if (np.X > sb.Right - 30) np.X = sb.Right - 30;
                if (np.Y < sb.Top) np.Y = sb.Top;
                if (np.Y > sb.Bottom - 20) np.Y = sb.Bottom - 20;
                Location = np;
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                if (MovedByUser != null) MovedByUser(this, EventArgs.Empty);
            }
            base.OnMouseUp(e);
        }

        public event EventHandler MovedByUser;

        [StructLayout(LayoutKind.Sequential)]
        private struct BadgeRect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string cls, string title);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr child, string cls, string title);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr h, out BadgeRect r);

        // 固定在任务栏里：通知区域那排图标的正左侧，纵向居中
        public static Point DefaultLocation(int width, int height)
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero)
            {
                BadgeRect r;
                if (GetWindowRect(tray, out r))
                {
                    IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
                    BadgeRect nr;
                    int left = r.Right - 349;
                    if (notify != IntPtr.Zero && GetWindowRect(notify, out nr)) left = nr.Left;
                    int x = left - width - 10;
                    int y = r.Top + (r.Bottom - r.Top - height) / 2;
                    return new Point(x, y);
                }
            }
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            return new Point(wa.Right - 460, wa.Bottom - height - 10);
        }
    }

    // ================= 主窗口 =================
    public class MainForm : Form
    {
        private AppSettings _st;
        private HardwareMonitor _hw;
        private Snapshot _snap = new Snapshot();
        private readonly object _lock = new object();
        private System.Windows.Forms.Timer _uiTimer;
        private System.Threading.Timer _pollTimer;
        private NotifyIcon _tray;
        private TrayBadge _badge;
        private bool _cpuLatched, _gpuLatched;
        private List<float> _cpuHist = new List<float>();
        private List<float> _gpuHist = new List<float>();
        private const int HistMax = 150;

        private Rectangle _rcPin, _rcSet, _rcClose;
        private int _hot = 0; // 0 none 1 pin 2 set 3 close 4 refresh
        private bool _layered;

        public MainForm(bool startHidden)
        {
            _st = AppSettings.Load();
            _hw = new HardwareMonitor();
            _hw.Open();

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(404, 244);
            DoubleBuffered = true;
            BackColor = Color.FromArgb(18, 20, 24);
            TopMost = _st.TopMost;
            ShowInTaskbar = !startHidden;
            Text = "温度哨兵";
            Font = new Font("Microsoft YaHei UI", 9f);

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 16, wa.Top + 16);

            BuildTray();
            BuildBadge();
            HookMouse();
            SetTempIcon(-1, false, Color.FromArgb(74, 222, 128));

            _pollTimer = new System.Threading.Timer(Poll, null, 200, _st.IntervalMs);
            _uiTimer = new System.Windows.Forms.Timer();
            _uiTimer.Interval = 500;
            _uiTimer.Tick += delegate { if (_layered) RenderLayered(); else Invalidate(); };
            _uiTimer.Start();

            if (startHidden) Hide();
        }

        // ---------- 托盘 ----------
        private void BuildTray()
        {
            _tray = new NotifyIcon();
            _tray.Text = "温度哨兵";
            _tray.Icon = MakeTrayTempIcon();
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("显示窗口", null, delegate { ShowFromTray(); });
            ToolStripMenuItem top = new ToolStripMenuItem("保持在最前");
            top.Checked = _st.TopMost;
            top.Click += delegate(object sender, EventArgs e)
            {
                ToolStripMenuItem mi = (ToolStripMenuItem)sender;
                _st.TopMost = !_st.TopMost; mi.Checked = _st.TopMost;
                TopMost = _st.TopMost; _st.Save();
            };
            menu.Items.Add(top);
            menu.Items.Add("报警阈值…", null, delegate { OpenSettings(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { _tray.Visible = false; Close(); });
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += delegate { ShowFromTray(); };
            _tray.Visible = true;
        }

        // ---------- 通知区域温度条 ----------
        // 已改为“直接把温度画进托盘图标”，不再另开浮窗（点任务栏时浮窗会被任务栏压住）
        private void BuildBadge()
        {
        }

        private int _badgeLastWidth;
        private Rectangle _slotRect = Rectangle.Empty;
        private System.Threading.Timer _slotTimer;
        private Icon _blankIcon;

        private void SlotTick(object state)
        {
            try
            {
                Rectangle r = TraySlotProbe.Find("温度哨兵");
                if (r.IsEmpty || r == _slotRect) return;
                _slotRect = r;
                BeginInvoke((MethodInvoker)delegate { ApplyBadgeAnchor(); });
            }
            catch { }
        }

        private void ApplyBadgeAnchor()
        {
            if (_badge == null || _badge.IsDisposed) return;
            if (_badge.InvokeRequired)
            {
                _badge.BeginInvoke((MethodInvoker)ApplyBadgeAnchor);
                return;
            }
            Rectangle r = TraySlotProbe.Find("温度哨兵");
            if (!r.IsEmpty) _slotRect = r;
            if (_slotRect.IsEmpty) return;
            _badge.Location = new Point(
                _slotRect.X + (_slotRect.Width - _badge.Width) / 2,
                _slotRect.Y + (_slotRect.Height - _badge.Height) / 2);
            _badgeLastWidth = _badge.Width;
            if (_badge.Visible) _badge.BringToTop();
            EnsureTopFallback();
        }

        // 任务栏被点亮时会挤到置顶层最上面，把温度块盖住 → 盯着前台窗口变化，立刻抢回
        private IntPtr _fgHook;
        private WinEventProc _fgProc;

        private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObj, int idChild, uint thread, uint time);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc cb, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr h);

        private void HookForeground()
        {
            if (_fgHook != IntPtr.Zero) return;
            _fgProc = new WinEventProc(delegate(IntPtr hook, uint evt, IntPtr hwnd, int idObj, int idChild, uint thread, uint time)
            {
                try
                {
                    if (_badge == null || _badge.IsDisposed || !_badge.Visible) return;
                    _badge.BeginInvoke((MethodInvoker)delegate { if (_badge.Visible) _badge.BringToTop(); });
                }
                catch { }
            });
            _fgHook = SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, _fgProc, 0, 0, 0x0000 | 0x8000); // 前台窗口变化
        }

        private System.Windows.Forms.Timer _zTimer;

        // 兜底：每 300ms 再压一次顶层，点任务栏最多闪 0.3 秒
        private void EnsureTopFallback()
        {
            if (_zTimer != null) return;
            _zTimer = new System.Windows.Forms.Timer();
            _zTimer.Interval = 300;
            _zTimer.Tick += delegate
            {
                if (_badge == null || _badge.IsDisposed) return;
                if (_badge.Visible) _badge.BringToTop();
            };
            _zTimer.Start();
        }

        // 温度条开着时，托盘图标留格但不画东西，由温度条顶替
        private void ApplyBadgeMode()
        {
            try
            {
                if (_tray != null)
                    _tray.Icon = _st.BadgeOn ? MakeBlankIcon() : MakeIcon(Color.FromArgb(74, 222, 128));
            }
            catch { }
        }

        private Icon MakeBlankIcon()
        {
            if (_blankIcon != null) return _blankIcon;
            Bitmap bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
            IntPtr h = bmp.GetHicon();
            bmp.Dispose();
            Icon raw = Icon.FromHandle(h);
            _blankIcon = (Icon)raw.Clone();
            raw.Dispose();
            DestroyIcon(h);
            return _blankIcon;
        }

        private ToolStripMenuItem _badgeHiddenItem;

        private void UpdateBadge()
        {
            if (_badge == null || _badge.IsDisposed) return;
            Color cc = Color.FromArgb(74, 222, 128), gc = Color.FromArgb(96, 165, 250);
            if (_snap.CpuOk && _snap.CpuTemp >= _st.CpuWarn) cc = Color.FromArgb(251, 191, 36);
            if (_snap.CpuOk && _snap.CpuTemp >= _st.CpuCrit) cc = Color.FromArgb(248, 113, 113);
            if (_snap.GpuOk && _snap.GpuTemp >= _st.GpuWarn) gc = Color.FromArgb(251, 191, 36);
            if (_snap.GpuOk && _snap.GpuTemp >= _st.GpuCrit) gc = Color.FromArgb(248, 113, 113);
            int c = _snap.CpuOk ? (int)Math.Round(_snap.CpuTemp) : -1;
            int g = _snap.GpuOk ? (int)Math.Round(_snap.GpuTemp) : -1;
            _badge.SetValues(c, _snap.CpuOk, g, _snap.GpuOk, cc, gc);
            if (_badge.Width != _badgeLastWidth) ApplyBadgeAnchor();
            if (_badge.Visible) _badge.BringToTop();
        }

        private void ShowFromTray()
        {            Show(); ShowInTaskbar = true;
            WindowState = FormWindowState.Normal;
            Activate();
        }

        private string _trayKey = "";

        private Icon MakeIcon(Color c)
        {
            int size = 32;
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                Rectangle box = new Rectangle(1, 1, size - 2, size - 2);
                using (GraphicsPath p = Round(box, 9))
                {
                    using (LinearGradientBrush b = new LinearGradientBrush(
                               new Rectangle(0, 0, size, size),
                               ControlPaint.Light(c, 0.34f), ControlPaint.Dark(c, 0.30f), 90f))
                        g.FillPath(b, p);
                    using (Pen pen = new Pen(Color.FromArgb(58, 255, 255, 255), 1f)) g.DrawPath(pen, p);
                }

                // 顶部高光，做出玻璃质感
                using (GraphicsPath hp = Round(new Rectangle(3, 2, size - 6, 12), 6))
                using (LinearGradientBrush hb = new LinearGradientBrush(
                           new Rectangle(0, 0, size, 16),
                           Color.FromArgb(46, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                    g.FillPath(hb, hp);

                // 温度计：细灯管 + 底部球泡
                float cx = 15.5f;
                Color ink = Color.FromArgb(252, 255, 255, 255);
                using (Pen tube = new Pen(ink, 2.6f))
                using (SolidBrush bulb = new SolidBrush(ink))
                {
                    tube.StartCap = LineCap.Round;
                    tube.EndCap = LineCap.Round;
                    g.DrawLine(tube, cx, 7.4f, cx, 19f);
                    g.FillEllipse(bulb, 11.6f, 17f, 7.9f, 7.9f);
                }
            }
            IntPtr h = bmp.GetHicon();
            bmp.Dispose();
            Icon raw = Icon.FromHandle(h);
            Icon owned = (Icon)raw.Clone();
            raw.Dispose();
            DestroyIcon(h);
            return owned;
        }

        // 4×5 点阵数字（16px 图标下 1:1 清晰，不裁切）
        private static readonly string[][] PIXDIGIT = new string[][]
        {
            new string[] { "1111","1001","1001","1001","1111" }, // 0
            new string[] { "0010","0010","0010","0010","0010" }, // 1
            new string[] { "1111","0001","1111","1000","1111" }, // 2
            new string[] { "1111","0001","1111","0001","1111" }, // 3
            new string[] { "1001","1001","1111","0001","0001" }, // 4
            new string[] { "1111","1000","1111","0001","1111" }, // 5
            new string[] { "1111","1000","1111","1001","1111" }, // 6
            new string[] { "1111","0001","0001","0001","0001" }, // 7
            new string[] { "1111","1001","1111","1001","1111" }, // 8
            new string[] { "1111","1001","1111","0001","1111" }, // 9
        };

        private static int PixTextWidth(string s, int scale)
        {
            if (s.Length == 0) return 0;
            return (4 * s.Length + (s.Length - 1)) * scale;
        }

        private static void DrawPixText(Graphics g, string s, int x, int y, int scale, Color c)
        {
            using (SolidBrush b = new SolidBrush(c))
            {
                int cx = x;
                foreach (char ch in s)
                {
                    if (ch >= '0' && ch <= '9')
                    {
                        string[] rows = PIXDIGIT[ch - '0'];
                        for (int r = 0; r < 5; r++)
                            for (int col = 0; col < 4; col++)
                                if (rows[r][col] == '1')
                                    g.FillRectangle(b, cx + col * scale, y + r * scale, scale, scale);
                    }
                    else
                    {
                        // 非数字（"--"）画成一条短横
                        g.FillRectangle(b, cx, y + 2 * scale, 4 * scale, scale);
                    }
                    cx += (4 + 1) * scale;
                }
            }
        }

        // 托盘图标直接画两行温度（上面 CPU、下面 GPU），按系统实际图标尺寸绘制，1:1 不打折
        private Icon MakeTrayTempIcon()
        {
            int size = Math.Max(16, GetSystemMetrics(49));
            Color cc = Color.FromArgb(74, 222, 128), gc = Color.FromArgb(96, 165, 250);
            if (_snap.CpuOk && _snap.CpuTemp >= _st.CpuWarn) cc = Color.FromArgb(251, 191, 36);
            if (_snap.CpuOk && _snap.CpuTemp >= _st.CpuCrit) cc = Color.FromArgb(248, 113, 113);
            if (_snap.GpuOk && _snap.GpuTemp >= _st.GpuWarn) gc = Color.FromArgb(251, 191, 36);
            if (_snap.GpuOk && _snap.GpuTemp >= _st.GpuCrit) gc = Color.FromArgb(248, 113, 113);

            int scale = Math.Max(1, size / 16);

            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                int inset = scale;
                Rectangle box = new Rectangle(inset, inset, size - inset * 2, size - inset * 2);
                using (GraphicsPath p = TrayBadge.Round(box, 4 * scale))
                {
                    using (LinearGradientBrush b = new LinearGradientBrush(
                               new Rectangle(0, 0, size, size),
                               Color.FromArgb(46, 50, 60), Color.FromArgb(20, 22, 28), 90f))
                        g.FillPath(b, p);
                    using (Pen pen = new Pen(Color.FromArgb(104, 112, 132), 1f)) g.DrawPath(pen, p);
                }

                // 点阵字必须关抗锯齿，否则 1px 的点会被晕成一片
                g.SmoothingMode = SmoothingMode.None;
                g.PixelOffsetMode = PixelOffsetMode.Half;

                using (Pen sp = new Pen(Color.FromArgb(74, 80, 96), 1f))
                    g.DrawLine(sp, 3 * scale, 7.5f * scale, size - 3 * scale, 7.5f * scale);

                string t1 = _snap.CpuOk ? ((int)Math.Round(_snap.CpuTemp)).ToString() : "--";
                string t2 = _snap.GpuOk ? ((int)Math.Round(_snap.GpuTemp)).ToString() : "--";
                int w1 = PixTextWidth(t1, scale), w2 = PixTextWidth(t2, scale);
                DrawPixText(g, t1, (size - w1) / 2, 1 * scale, scale, cc);
                DrawPixText(g, t2, (size - w2) / 2, 9 * scale, scale, gc);
            }
            IntPtr h = bmp.GetHicon();
            bmp.Dispose();
            Icon raw = Icon.FromHandle(h);
            Icon owned = (Icon)raw.Clone();
            raw.Dispose();
            DestroyIcon(h);
            return owned;
        }

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int idx);

        private void UpdateTrayState()
        {
            Color c = Color.FromArgb(74, 222, 128);
            string tip = "温度哨兵";
            if (_snap.CpuOk && _snap.CpuTemp >= _st.CpuWarn) c = Color.FromArgb(251, 191, 36);
            if (_snap.GpuOk && _snap.GpuTemp >= _st.GpuWarn) c = Color.FromArgb(251, 191, 36);
            if (_snap.CpuOk && _snap.CpuTemp >= _st.CpuCrit) c = Color.FromArgb(248, 113, 113);
            if (_snap.GpuOk && _snap.GpuTemp >= _st.GpuCrit) c = Color.FromArgb(248, 113, 113);

            try
            {
                string key = string.Format("{0}|{1}|{2}|{3}|{4}", (int)Math.Round(_snap.CpuTemp), _snap.CpuOk,
                    (int)Math.Round(_snap.GpuTemp), _snap.GpuOk, c.ToArgb());
                if (key != _trayKey)
                {
                    _trayKey = key;
                    Icon old = _tray.Icon;
                    _tray.Icon = MakeTrayTempIcon();
                    if (old != null) old.Dispose();
                }
                tip = string.Format("CPU {0} · GPU {1}",
                    _snap.CpuOk ? ((int)Math.Round(_snap.CpuTemp)) + "°C" : "--",
                    _snap.GpuOk ? ((int)Math.Round(_snap.GpuTemp)) + "°C" : "--");
                _tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            }
            catch { }

            // 任务栏按钮上的温度徽标（取 CPU / GPU 中较高的那个）
            int badge = -1;
            bool bok = false;
            if (_snap.CpuOk && _snap.GpuOk) { badge = (int)Math.Round(Math.Max(_snap.CpuTemp, _snap.GpuTemp)); bok = true; }
            else if (_snap.CpuOk) { badge = (int)Math.Round(_snap.CpuTemp); bok = true; }
            else if (_snap.GpuOk) { badge = (int)Math.Round(_snap.GpuTemp); bok = true; }
            SetTempIcon(badge, bok, c);
            UpdateBadge();
        }

        private Icon _tempIcon;
        private int _tempIconKey = -1;

        // 任务栏按钮图标：只放一个好看的图标，颜色随状态走，不写数字
        private void SetTempIcon(int temp, bool ok, Color c)
        {
            try
            {
                if (c.ToArgb() == _tempIconKey) return;
                _tempIconKey = c.ToArgb();
                Icon ico = MakeIcon(c);
                Icon old = _tempIcon;
                _tempIcon = ico;
                Icon = ico;
                if (old != null) { try { old.Dispose(); } catch { } }
            }
            catch { }
        }

        private Icon MakeTempIcon(int temp, bool ok, Color c)
        {
            int size = 32;
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.Clear(Color.Transparent);

                Rectangle box = new Rectangle(1, 1, size - 2, size - 2);
                using (GraphicsPath p = Round(box, 8))
                {
                    // 主体渐变：上亮下暗，有质感
                    using (LinearGradientBrush b = new LinearGradientBrush(
                               new Rectangle(0, 0, size, size),
                               ControlPaint.Light(c, 0.32f), ControlPaint.Dark(c, 0.26f), 90f))
                        g.FillPath(b, p);

                    // 顶部高光
                    using (GraphicsPath hp = Round(new Rectangle(3, 2, size - 6, 12), 6))
                    using (LinearGradientBrush hb = new LinearGradientBrush(
                               new Rectangle(0, 0, size, 16),
                               Color.FromArgb(70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                        g.FillPath(hb, hp);

                    // 细描边
                    using (Pen pen = new Pen(Color.FromArgb(90, 255, 255, 255), 1f)) g.DrawPath(pen, p);
                }

                string t = ok ? temp.ToString() : "--";
                float fs = t.Length >= 3 ? 11f : (t.Length == 2 ? 15f : 12f);
                using (Font f = new Font("Segoe UI", fs, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    StringFormat sf = new StringFormat();
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    // 阴影让数字在渐变底上更清晰
                    using (SolidBrush sh = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
                        g.DrawString(t, f, sh, new RectangleF(0f, 1.4f, (float)size, (float)size), sf);
                    using (SolidBrush wb = new SolidBrush(Color.White))
                        g.DrawString(t, f, wb, new RectangleF(0f, 0.2f, (float)size, (float)size), sf);
                    sf.Dispose();
                }
            }
            IntPtr h = bmp.GetHicon();
            bmp.Dispose();
            Icon raw = Icon.FromHandle(h);
            Icon owned = (Icon)raw.Clone();
            raw.Dispose();
            DestroyIcon(h);
            return owned;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr h);

        // ---------- 采样与报警 ----------
        private void Poll(object state)
        {
            try
            {
                Snapshot s = _hw.Read();
                lock (_lock)
                {
                    if (s.CpuOk)
                    {
                        _cpuHist.Add(s.CpuTemp);
                        if (_cpuHist.Count > HistMax) _cpuHist.RemoveAt(0);
                    }
                    if (s.GpuOk)
                    {
                        _gpuHist.Add(s.GpuTemp);
                        if (_gpuHist.Count > HistMax) _gpuHist.RemoveAt(0);
                    }
                    _snap = s;
                }

                CheckAlerts(s);

                if (IsHandleCreated)
                {
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate { UpdateTrayState(); });
                    }
                    catch { }
                }
            }
            catch { }
        }

        private void CheckAlerts(Snapshot s)
        {
            if (s.CpuOk)
            {
                if (s.CpuTemp >= _st.CpuCrit)
                {
                    if (!_cpuLatched) { _cpuLatched = true; RaiseAlert("CPU", s.CpuTemp, _st.CpuCrit, s); }
                }
                else if (s.CpuTemp < _st.CpuCrit - 4) _cpuLatched = false;
            }
            if (s.GpuOk)
            {
                if (s.GpuTemp >= _st.GpuCrit)
                {
                    if (!_gpuLatched) { _gpuLatched = true; RaiseAlert("GPU", s.GpuTemp, _st.GpuCrit, s); }
                }
                else if (s.GpuTemp < _st.GpuCrit - 4) _gpuLatched = false;
            }
        }

        private void RaiseAlert(string who, float temp, int limit, Snapshot s)
        {
            string text = string.Format("{0} 温度 {1}°C，已超过危险阈值 {2}°C", who, (int)Math.Round(temp), limit);
            try
            {
                File.AppendAllText(AppSettings.AlertCsv,
                    string.Format("{0:yyyy-MM-dd HH:mm:ss},{1},{2},{3},{4:0.0},{5:0.0}\r\n",
                    DateTime.Now, who, (int)Math.Round(temp), limit, s.CpuTemp, s.GpuTemp),
                    Encoding.UTF8);
            }
            catch { }

            try
            {
                if (IsHandleCreated)
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _tray.ShowBalloonTip(4000, "温度过高", text + "。建议降低负载或检查散热。", ToolTipIcon.Warning);
                    });
                }
            }
            catch { }
            if (_st.Sound) { try { System.Media.SystemSounds.Exclamation.Play(); } catch { } }
        }

        // ---------- 界面 ----------
        protected override void OnPaint(PaintEventArgs e)
        {
            if (_layered) { RenderLayered(); return; }
            DrawAll(e.Graphics);
        }

        private void DrawAll(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            Snapshot s;
            List<float> ch, gh;
            lock (_lock) { s = _snap; ch = new List<float>(_cpuHist); gh = new List<float>(_gpuHist); }

            Color bg = Color.FromArgb(22, 24, 29);
            using (GraphicsPath p = Round(new Rectangle(0, 0, Width - 1, Height - 1), 16))
            using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
            using (GraphicsPath p = Round(new Rectangle(0, 0, Width - 1, Height - 1), 16))
            using (Pen pen = new Pen(Color.FromArgb(48, 52, 62), 1f)) g.DrawPath(pen, p);

            // 标题栏
            using (Font f = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(235, 238, 245)))
                g.DrawString("温度哨兵", f, b, 16, 12);

            _rcPin = new Rectangle(Width - 132, 12, 40, 22);
            _rcSet = new Rectangle(Width - 90, 12, 34, 22);
            _rcClose = new Rectangle(Width - 46, 10, 30, 24);

            DrawChip(g, _rcPin, _st.TopMost ? "置顶" : "悬浮", _st.TopMost, _hot == 1);
            DrawChip(g, _rcSet, "设置", true, _hot == 2);
            using (Font f = new Font("Microsoft YaHei UI", 11f))
            using (SolidBrush b = new SolidBrush(_hot == 3 ? Color.White : Color.FromArgb(150, 156, 168)))
                g.DrawString("✕", f, b, _rcClose.X + 8, _rcClose.Y + 1);

            // 两块温度卡
            DrawTempCard(g, new Rectangle(12, 46, 188, 96), "CPU 处理器", s.CpuOk, s.CpuTemp,
                s.CpuMax, _st.CpuWarn, _st.CpuCrit, s.CpuNote,
                s.CpuLoad >= 0 ? string.Format("占用 {0}%", (int)s.CpuLoad) : "");
            DrawTempCard(g, new Rectangle(206, 46, 186, 96), "GPU 显卡", s.GpuOk, s.GpuTemp,
                s.GpuMax, _st.GpuWarn, _st.GpuCrit, "",
                s.GpuMemTotal > 0 ? string.Format("占用 {0}% · 显存 {1:0.0}/{2:0.0}G", (int)s.GpuLoad, s.GpuMemUsed / 1024f, s.GpuMemTotal / 1024f)
                                  : (s.GpuLoad >= 0 ? string.Format("占用 {0}%", (int)s.GpuLoad) : ""));

            // 曲线卡
            Rectangle rcGraph = new Rectangle(12, 150, 380, 62);
            using (GraphicsPath p = Round(rcGraph, 10))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(28, 31, 38))) g.FillPath(b, p);
            DrawSpark(g, rcGraph, ch, Color.FromArgb(74, 222, 128), "CPU", 0);
            DrawSpark(g, rcGraph, gh, Color.FromArgb(96, 165, 250), "GPU", 1);
            if (ch.Count < 2 && gh.Count < 2)
            {
                using (Font f = new Font("Microsoft YaHei UI", 8f))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(90, 96, 110)))
                    g.DrawString("采集中…", f, b, rcGraph.X + 60, rcGraph.Y + 24);
            }

            // 底部状态
            string status;
            Color statusColor;
            GetStatus(s, out status, out statusColor);
            using (SolidBrush b = new SolidBrush(statusColor))
                g.FillEllipse(b, 16, Height - 24, 7, 7);
            using (Font f = new Font("Microsoft YaHei UI", 9f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(175, 182, 195)))
                g.DrawString(status, f, b, 30, Height - 29);
            using (Font f = new Font("Microsoft YaHei UI", 8.5f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(110, 116, 130)))
                g.DrawString(string.Format("{0:HH:mm:ss} · {1}s", s.Stamp, _st.IntervalMs / 1000), f, b, Width - 96, Height - 29);
        }

        private void GetStatus(Snapshot s, out string text, out Color color)
        {
            color = Color.FromArgb(74, 222, 128);
            text = "温度正常";
            if (!s.CpuOk && !s.GpuOk) { text = "未读取到传感器"; color = Color.FromArgb(150, 156, 168); return; }
            if (s.CpuOk && s.CpuTemp >= _st.CpuCrit) { text = "CPU 温度危险，建议立即降载"; color = Color.FromArgb(248, 113, 113); return; }
            if (s.GpuOk && s.GpuTemp >= _st.GpuCrit) { text = "GPU 温度危险，建议立即降载"; color = Color.FromArgb(248, 113, 113); return; }
            if (s.CpuOk && s.CpuTemp >= _st.CpuWarn) { text = "CPU 温度偏高，注意散热"; color = Color.FromArgb(251, 191, 36); return; }
            if (s.GpuOk && s.GpuTemp >= _st.GpuWarn) { text = "GPU 温度偏高，注意散热"; color = Color.FromArgb(251, 191, 36); return; }
            if (s.CpuNote.Length > 0 && s.CpuOk) { text = "温度正常（" + s.CpuNote + "）"; }
        }

        private void DrawChip(Graphics g, Rectangle r, string text, bool active, bool hot)
        {
            Color fill = active ? (hot ? Color.FromArgb(56, 64, 56) : Color.FromArgb(40, 46, 44)) : (hot ? Color.FromArgb(48, 48, 56) : Color.FromArgb(32, 34, 40));
            using (GraphicsPath p = Round(r, 7))
            using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
            Color fc = active ? Color.FromArgb(74, 222, 128) : Color.FromArgb(150, 156, 168);
            using (Font f = new Font("Microsoft YaHei UI", 8.5f))
            using (SolidBrush b = new SolidBrush(fc))
            {
                StringFormat sf = new StringFormat();
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(text, f, b, r, sf);
                sf.Dispose();
            }
        }

        private void DrawTempCard(Graphics g, Rectangle rc, string title, bool ok, float temp, float max,
                                  int warn, int crit, string note, string sub)
        {
            using (GraphicsPath p = Round(rc, 12))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(28, 31, 38))) g.FillPath(b, p);
            using (GraphicsPath p = Round(rc, 12))
            using (Pen pen = new Pen(Color.FromArgb(44, 48, 58), 1f)) g.DrawPath(pen, p);

            using (Font f = new Font("Microsoft YaHei UI", 8.8f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(150, 156, 168)))
                g.DrawString(title, f, b, rc.X + 14, rc.Y + 10);

            Color tc = Color.FromArgb(74, 222, 128);
            if (ok && temp >= crit) tc = Color.FromArgb(248, 113, 113);
            else if (ok && temp >= warn) tc = Color.FromArgb(251, 191, 36);

            string big = ok ? ((int)Math.Round(temp)).ToString() : "--";
            float numW;
            using (Font f = new Font("Segoe UI", 30f, FontStyle.Bold))
            {
                numW = g.MeasureString(big, f).Width;
                using (SolidBrush b = new SolidBrush(tc))
                    g.DrawString(big, f, b, rc.X + 12, rc.Y + 28);
            }
            using (Font f = new Font("Microsoft YaHei UI", 10f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(190, 196, 210)))
                g.DrawString("°C", f, b, rc.X + 12 + numW - 4, rc.Y + 46);

            if (max > 0)
            {
                using (Font f = new Font("Microsoft YaHei UI", 8f))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(120, 126, 140)))
                    g.DrawString(string.Format("峰值 {0}°C", (int)Math.Round(max)), f, b, rc.Right - 62, rc.Y + 12);
            }

            string line;
            if (ok)
            {
                if (sub.Length > 0 && note.Length > 0) line = sub + "  ·  " + note;
                else if (sub.Length > 0) line = sub;
                else line = note;
            }
            else line = (note.Length > 0 ? note : "无数据");
            using (Font f = new Font("Microsoft YaHei UI", 8.2f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(130, 136, 150)))
                g.DrawString(line, f, b, rc.X + 14, rc.Y + 74);
        }

        private void DrawSpark(Graphics g, Rectangle rc, List<float> data, Color color, string tag, int row)
        {
            Rectangle plot = new Rectangle(rc.X + 46, rc.Y + 8, rc.Width - 58, rc.Height - 16);
            int ly = rc.Y + 11 + row * 17;
            using (Font f = new Font("Microsoft YaHei UI", 7.5f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(140, 146, 160)))
            {
                using (SolidBrush dot = new SolidBrush(color)) g.FillEllipse(dot, rc.X + 12, ly + 2, 5, 5);
                g.DrawString(tag, f, b, rc.X + 22, ly - 1);
            }

            if (data.Count < 2) return;

            float lo = data[0], hi = data[0];
            for (int i = 1; i < data.Count; i++)
            {
                if (data[i] < lo) lo = data[i];
                if (data[i] > hi) hi = data[i];
            }
            lo -= 4f; hi += 4f;
            if (hi - lo < 20f) hi = lo + 20f;

            float step = plot.Width / (float)(HistMax - 1);
            PointF[] pts = new PointF[data.Count];
            for (int i = 0; i < data.Count; i++)
            {
                float v = Math.Max(lo, Math.Min(hi, data[i]));
                float x = plot.Right - (data.Count - 1 - i) * step;
                float y = plot.Bottom - ((v - lo) / (hi - lo)) * plot.Height;
                pts[i] = new PointF(x, y);
            }
            using (Pen pen = new Pen(color, 1.6f)) g.DrawLines(pen, pts);
        }

        // ---------- 逐像素透明：去掉四角的黑边 ----------
        [StructLayout(LayoutKind.Sequential)] private struct LPT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] private struct LSZ { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct LBF { public byte op, flags, alpha, fmt; }

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int idx, int val);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref LSZ psize,
            IntPtr hdcSrc, ref LPT pptSrc, int crKey, ref LBF pblend, int dwFlags);

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00080000; // WS_EX_LAYERED：逐像素透明，四角不做黑块
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_layered) RenderLayered();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _layered = true;
            try
            {
                int ex = GetWindowLong(Handle, -20);
                if ((ex & 0x00080000) == 0) SetWindowLong(Handle, -20, ex | 0x00080000);
            }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential)] private struct BMIH
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BMIH bmi, uint usage, out IntPtr bits, IntPtr sect, uint offset);

        private void RenderLayered()
        {
            if (Width <= 0 || Height <= 0) return;
            IntPtr hScr = IntPtr.Zero, hMem = IntPtr.Zero, hDib = IntPtr.Zero, oldBmp = IntPtr.Zero;
            try
            {
                int ex = GetWindowLong(Handle, -20);
                if ((ex & 0x00080000) == 0)
                {
                    SetWindowLong(Handle, -20, ex | 0x00080000);
                    if ((GetWindowLong(Handle, -20) & 0x00080000) == 0) { _layered = false; Invalidate(); return; }
                }

                hScr = GetDC(IntPtr.Zero);
                hMem = CreateCompatibleDC(hScr);

                BMIH bmi = new BMIH();
                bmi.biSize = 40;
                bmi.biWidth = Width;
                bmi.biHeight = -Height; // 自上而下
                bmi.biPlanes = 1;
                bmi.biBitCount = 32;
                bmi.biCompression = 0; // BI_RGB
                IntPtr bits;
                hDib = CreateDIBSection(hMem, ref bmi, 0, out bits, IntPtr.Zero, 0);
                if (hDib == IntPtr.Zero)
                {
                    _layered = false;
                    Invalidate();
                    return;
                }
                oldBmp = SelectObject(hMem, hDib);

                // 先画到 32 位 ARGB 位图（GDI+ 能正确写 alpha），再按行拷进 DIB 段
                using (Bitmap bmp = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Transparent);
                        DrawAll(g);
                    }
                    BitmapData bd = bmp.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                    try
                    {
                        int rowBytes = Width * 4;
                        byte[] tmp = new byte[rowBytes * Height];
                        Marshal.Copy(bd.Scan0, tmp, 0, tmp.Length);
                        Marshal.Copy(tmp, 0, bits, tmp.Length);
                    }
                    finally { bmp.UnlockBits(bd); }
                }

                LSZ sz = new LSZ(); sz.cx = Width; sz.cy = Height;
                LPT src = new LPT(); src.x = 0; src.y = 0;
                LBF bf = new LBF(); bf.op = 0; bf.flags = 0; bf.alpha = 255; bf.fmt = 1;
                bool ok = UpdateLayeredWindow(Handle, hScr, IntPtr.Zero, ref sz, hMem, ref src, 0, ref bf, 2);
                if (!ok)
                {
                    try { SetWindowLong(Handle, -20, GetWindowLong(Handle, -20) & ~0x00080000); } catch { }
                    _layered = false;
                    Invalidate();
                }
            }
            catch
            {
                try { SetWindowLong(Handle, -20, GetWindowLong(Handle, -20) & ~0x00080000); } catch { }
                _layered = false;
                Invalidate();
            }
            finally
            {
                try
                {
                    if (hMem != IntPtr.Zero && oldBmp != IntPtr.Zero) SelectObject(hMem, oldBmp);
                    if (hDib != IntPtr.Zero) DeleteObject(hDib);
                    if (hMem != IntPtr.Zero) DeleteDC(hMem);
                    if (hScr != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hScr);
                }
                catch { }
            }
        }

        private static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ---------- 鼠标交互 ----------
        private Point _dragStart;
        private bool _dragging;

        private void HookMouse()
        {
            MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                if (_rcClose.Contains(e.Location)) { HideToTray(); return; }
                if (_rcPin.Contains(e.Location))
                {
                    _st.TopMost = !_st.TopMost; TopMost = _st.TopMost; _st.Save();
                    Invalidate(); return;
                }
                if (_rcSet.Contains(e.Location)) { OpenSettings(); return; }
                _dragging = true;
                _dragStart = new Point(e.X, e.Y);
            };
            MouseMove += delegate(object sender, MouseEventArgs e)
            {
                int h = 0;
                if (_rcPin.Contains(e.Location)) h = 1;
                else if (_rcSet.Contains(e.Location)) h = 2;
                else if (_rcClose.Contains(e.Location)) h = 3;
                if (h != _hot) { _hot = h; Invalidate(); }
                if (_dragging)
                {
                    Point p = PointToScreen(new Point(e.X, e.Y));
                    Location = new Point(p.X - _dragStart.X, p.Y - _dragStart.Y);
                }
            };
            MouseUp += delegate { _dragging = false; };
            DoubleClick += delegate { OpenSettings(); };
        }

        private void HideToTray()
        {
            Hide();
            ShowInTaskbar = false;
            _tray.ShowBalloonTip(2000, "温度哨兵", "已最小化到托盘，双击图标可恢复。", ToolTipIcon.Info);
        }

        private void OpenSettings()
        {
            using (SettingsForm f = new SettingsForm(_st))
            {
                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    _st.Save();
                    TopMost = _st.TopMost;
                    _pollTimer.Change(200, _st.IntervalMs);
                    ApplyAutoStart();
                    Invalidate();
                }
            }
        }

        private void ApplyAutoStart()
        {
            try
            {
                Microsoft.Win32.RegistryKey rk = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    "Software\\Microsoft\\Windows\\CurrentVersion\\Run", true);
                if (_st.AutoStart) rk.SetValue("TempGuard", "\"" + Application.ExecutablePath + "\" /tray");
                else rk.DeleteValue("TempGuard", false);
                rk.Close();
            }
            catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            try { _uiTimer.Stop(); _pollTimer.Dispose(); } catch { }
            try { _hw.Dispose(); } catch { }
            try { if (_badge != null) { _badge.Visible = false; _badge.Dispose(); } } catch { }
            try { _tray.Visible = false; _tray.Dispose(); } catch { }
            base.OnFormClosing(e);
        }
    }

    // ================= 设置窗口 =================
    public class SettingsForm : Form
    {
        private AppSettings _st;
        private NumericUpDown _cpuWarn, _cpuCrit, _gpuWarn, _gpuCrit, _interval;
        private CheckBox _sound, _auto;

        public SettingsForm(AppSettings st)
        {
            _st = st;
            Text = "报警与采样设置";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false;
            ClientSize = new Size(340, 300);
            BackColor = Color.FromArgb(248, 249, 251);
            Font = new Font("Microsoft YaHei UI", 9f);

            int y = 18;
            AddLabel("CPU 警告阈值（°C）", 18, y);
            _cpuWarn = AddNum(210, y, st.CpuWarn, 50, 110);
            y += 38;
            AddLabel("CPU 危险阈值（°C）", 18, y);
            _cpuCrit = AddNum(210, y, st.CpuCrit, 55, 115);
            y += 38;
            AddLabel("GPU 警告阈值（°C）", 18, y);
            _gpuWarn = AddNum(210, y, st.GpuWarn, 45, 100);
            y += 38;
            AddLabel("GPU 危险阈值（°C）", 18, y);
            _gpuCrit = AddNum(210, y, st.GpuCrit, 50, 105);
            y += 38;
            AddLabel("采样间隔（秒）", 18, y);
            _interval = AddNum(210, y, st.IntervalMs / 1000, 1, 10);
            y += 42;

            _sound = new CheckBox();
            _sound.Text = "报警时播放提示音";
            _sound.Checked = st.Sound;
            _sound.Location = new Point(18, y);
            _sound.AutoSize = true;
            Controls.Add(_sound);

            _auto = new CheckBox();
            _auto.Text = "开机自动启动（托盘静默）";
            _auto.Checked = st.AutoStart;
            _auto.Location = new Point(18, y + 26);
            _auto.AutoSize = true;
            Controls.Add(_auto);

            Button ok = new Button();
            ok.Text = "保存";
            ok.DialogResult = DialogResult.OK;
            ok.Location = new Point(166, 250);
            ok.Size = new Size(74, 28);
            Controls.Add(ok);

            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Location = new Point(248, 250);
            cancel.Size = new Size(74, 28);
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;

            ok.Click += delegate
            {
                _st.CpuWarn = (int)_cpuWarn.Value;
                _st.CpuCrit = (int)_cpuCrit.Value;
                _st.GpuWarn = (int)_gpuWarn.Value;
                _st.GpuCrit = (int)_gpuCrit.Value;
                _st.IntervalMs = (int)_interval.Value * 1000;
                _st.Sound = _sound.Checked;
                _st.AutoStart = _auto.Checked;
                if (_st.CpuCrit <= _st.CpuWarn) _st.CpuCrit = _st.CpuWarn + 5;
                if (_st.GpuCrit <= _st.GpuWarn) _st.GpuCrit = _st.GpuWarn + 5;
            };
        }

        private void AddLabel(string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text; l.AutoSize = true; l.Location = new Point(x, y + 3);
            Controls.Add(l);
        }

        private NumericUpDown AddNum(int x, int y, int val, int min, int max)
        {
            NumericUpDown n = new NumericUpDown();
            n.Minimum = min; n.Maximum = max; n.Value = val;
            n.Location = new Point(x, y); n.Size = new Size(74, 24);
            Controls.Add(n);
            return n;
        }
    }

    // ================= 入口 =================
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool created;
            using (Mutex mutex = new Mutex(true, "TempGuard_SingleInstance_v1", out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                bool hidden = args.Length > 0 && args[0].ToLower().Contains("tray");
                if (!PawnIoBoot.Ensure()) return;
                Application.Run(new MainForm(hidden));
            }
        }
    }
}
