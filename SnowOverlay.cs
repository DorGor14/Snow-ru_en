using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SnowDesktopApp
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new OverlayForm());
        }
    }

    internal sealed class DibSurface : IDisposable
    {
        public IntPtr MemDc { get; private set; }
        public IntPtr Bits { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }

        private IntPtr _screenDc;
        private IntPtr _hBitmap;
        private IntPtr _oldBitmap;

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateDIBSection(
            IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint iUsage,
            out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

        public DibSurface(int width, int height)
        {
            Width = Math.Max(1, width);
            Height = Math.Max(1, height);

            _screenDc = GetDC(IntPtr.Zero);
            MemDc = CreateCompatibleDC(_screenDc);

            BITMAPINFOHEADER bmi = new BITMAPINFOHEADER();
            bmi.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bmi.biWidth = Width;
            bmi.biHeight = -Height;
            bmi.biPlanes = 1;
            bmi.biBitCount = 32;
            bmi.biCompression = 0;

            IntPtr bits;
            _hBitmap = CreateDIBSection(MemDc, ref bmi, 0, out bits, IntPtr.Zero, 0);
            Bits = bits;
            _oldBitmap = SelectObject(MemDc, _hBitmap);
        }

        public Bitmap CreateWrappingBitmap()
        {
            return new Bitmap(Width, Height, Width * 4, PixelFormat.Format32bppPArgb, Bits);
        }

        [DllImport("kernel32.dll", EntryPoint = "RtlZeroMemory")]
        private static extern void ZeroMemory(IntPtr destination, IntPtr length);

        public void Clear()
        {
            if (Bits == IntPtr.Zero) return;
            ZeroMemory(Bits, new IntPtr((long)Width * Height * 4));
        }

        public void Dispose()
        {
            if (_oldBitmap != IntPtr.Zero) { SelectObject(MemDc, _oldBitmap); _oldBitmap = IntPtr.Zero; }
            if (_hBitmap != IntPtr.Zero) { DeleteObject(_hBitmap); _hBitmap = IntPtr.Zero; }
            if (MemDc != IntPtr.Zero) { DeleteDC(MemDc); MemDc = IntPtr.Zero; }
            if (_screenDc != IntPtr.Zero) { ReleaseDC(IntPtr.Zero, _screenDc); _screenDc = IntPtr.Zero; }
        }
    }

    internal sealed class CleanButtonForm : Form
    {
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;
        private const int ULW_ALPHA = 0x02;

        private bool _hover = false;
        private bool _pressed = false;
        private Bitmap _sprite;
        private DibSurface _dib;

        public event EventHandler GlassClick;
        public event EventHandler GlassRightClick;
        public ContextMenuStrip GlassMenu { get; set; }

        public Size SpriteSize
        {
            get { return _sprite != null ? _sprite.Size : Size.Empty; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; public SIZE(int x, int y) { cx = x; cy = y; } }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pprSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        public CleanButtonForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            Size = new Size(124, 32);

            string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "clean.png");
            if (File.Exists(p))
            {
                try { using (Bitmap raw = new Bitmap(p)) _sprite = TrimTransparent(raw); }
                catch { _sprite = null; }
            }
        }

        internal static Bitmap TrimTransparent(Bitmap raw)
        {
            int minX = raw.Width, minY = raw.Height, maxX = -1, maxY = -1;
            for (int y = 0; y < raw.Height; y++)
                for (int x = 0; x < raw.Width; x++)
                    if (raw.GetPixel(x, y).A > 10)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
            if (maxX < 0) return new Bitmap(raw);
            return raw.Clone(Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1), PixelFormat.Format32bppArgb);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_sprite != null) _sprite.Dispose();
            if (_dib != null) _dib.Dispose();
            base.OnFormClosed(e);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Render(); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if (IsHandleCreated) Render(); }
        protected override void OnLocationChanged(EventArgs e) { base.OnLocationChanged(e); if (IsHandleCreated) Render(); }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Render(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _pressed = false; Render(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _pressed = true;
                Render();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool inside = ClientRectangle.Contains(e.Location);

            if (e.Button == MouseButtons.Left)
            {
                bool click = _pressed && inside;
                _pressed = false;
                Render();
                if (click && GlassClick != null) GlassClick(this, EventArgs.Empty);
            }
            else if (e.Button == MouseButtons.Right && inside)
            {
                _pressed = false;
                Render();
                if (GlassRightClick != null) GlassRightClick(this, EventArgs.Empty);
                if (GlassMenu != null)
                {
                    Capture = false;
                    SetForegroundWindow(Handle);
                    GlassMenu.Show(new Point(Right, Top - 2), ToolStripDropDownDirection.AboveLeft);
                }
            }
        }

        public void Render()
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0) return;

            if (_dib == null || _dib.Width != Width || _dib.Height != Height)
            {
                if (_dib != null) _dib.Dispose();
                _dib = new DibSurface(Width, Height);
            }

            _dib.Clear();
            using (Bitmap wrap = _dib.CreateWrappingBitmap())
            using (Graphics g = Graphics.FromImage(wrap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;

                if (_sprite != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;

                    float k = Math.Min((float)Width / _sprite.Width, (float)Height / _sprite.Height);
                    int w = Math.Max(1, (int)Math.Round(_sprite.Width * k));
                    int h = Math.Max(1, (int)Math.Round(_sprite.Height * k));
                    Rectangle dest = new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);

                    float light = _pressed ? 0.75f : (_hover ? 1.12f : 1f);
                    ColorMatrix cm = new ColorMatrix();
                    cm.Matrix00 = cm.Matrix11 = cm.Matrix22 = light;
                    using (ImageAttributes ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(cm);
                        g.DrawImage(_sprite, dest, 0, 0, _sprite.Width, _sprite.Height, GraphicsUnit.Pixel, ia);
                    }
                }
                else
                {
                    byte a = _pressed ? (byte)235 : (_hover ? (byte)250 : (byte)225);
                    using (SolidBrush bg = new SolidBrush(Color.FromArgb(a, 255, 255, 255)))
                    using (Pen border = new Pen(Color.FromArgb(255, 205, 228, 248), 1.4f))
                    using (GraphicsPath path = new GraphicsPath())
                    {
                        float d = Height - 2f;
                        path.AddArc(1f, 1f, d, d, 90, 180);
                        path.AddArc(Width - 1f - d, 1f, d, d, 270, 180);
                        path.CloseFigure();
                        g.FillPath(bg, path);
                        g.DrawPath(border, path);
                    }

                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    using (Font f = new Font("Segoe UI", Height * 0.45f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    using (SolidBrush fg = new SolidBrush(Color.FromArgb(255, 20, 40, 65)))
                    {
                        g.DrawString("Clean", f, fg, new RectangleF(0, 0, Width, Height), sf);
                    }
                }
            }

            IntPtr screenDc = GetDC(IntPtr.Zero);
            POINT dst = new POINT(Left, Top);
            SIZE sz = new SIZE(Width, Height);
            POINT src = new POINT(0, 0);
            BLENDFUNCTION blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
            UpdateLayeredWindow(Handle, screenDc, ref dst, ref sz, _dib.MemDc, ref src, 0, ref blend, ULW_ALPHA);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public partial class OverlayForm : Form
    {
        private enum SpawnSide { Left, Center, Right }

        private struct Flake
        {
            public int ZoneIndex;
            public float X, Y, SpeedY, Drift, Phase, Angle, Spin, Size;
        }

        private sealed class StandingSnowman
        {
            public float X;
            public float HeightPx;
            public float Alpha;
            public bool FlipHorizontal;
            public bool Held;
            public bool Torn;            // оторван от панели
            public float Lift;           // насколько приподнят над панелью
            public float Angle, Omega;   // угол и скорость раскачивания (радианы)
            public float PivotX, PivotY; // за какую точку держим оторванного
            public float GrabY, LastX, LastY, Vx, Vy, PrevDx, PrevDy;
            public DateTime Born = DateTime.MinValue; // для анимации появления
        }

        private sealed class MonitorZone
        {
            public Rectangle Bounds;
            public Rectangle TaskbarRect;
            public float[] Heights = new float[0];
            public float[] Caps = new float[0];
            public readonly List<StandingSnowman> Snowmen = new List<StandingSnowman>();
            public bool SnowmanSpawnedForCurrentDrift = false;
            public bool HintActiveCycle = false;
            public DateTime HintVisibleUntil = DateTime.MinValue;
            public DateTime NextHintAllowedAt = DateTime.MinValue;
            public bool ShowHint = false;
        }

        private readonly List<MonitorZone> _zones = new List<MonitorZone>();
        private readonly List<Flake> _flakes = new List<Flake>();
        private Bitmap _snowmanSprite;
        private DibSurface _dib;

        private readonly Random _rng = new Random(17);
        private readonly Random _moundRng = new Random();
        private readonly Timer _frameTimer = new Timer();
        private readonly Timer _layoutTimer = new Timer();
        private readonly Timer _restartTimer = new Timer();

        private readonly CleanButtonForm _cleanForm = new CleanButtonForm();
        private readonly ContextMenuStrip _menu = new ContextMenuStrip();
        private TrackBar _snowSlider;

        private const int DriftStep = 16;
        private float MaxTaskbarSnow = 46f;
        private const float SnowmanSpawnThreshold = 0.65f;
        private const float HintThreshold = 0.45f;

        private bool _snowPaused = false;
        private bool _melting = false;
        private float _snowAlpha = 1f;
        private bool _hintEnabled = true;
        private int _density = 120;
        private DateTime _startupHintUntil = DateTime.MinValue;

        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;
        private const int ULW_ALPHA = 0x02;

        private const uint SWP_NOACTIVATE = 0x0010;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; public SIZE(int x, int y) { cx = x; cy = y; } }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pprSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr FindWindowEx(IntPtr hWndParent, IntPtr hWndChildAfter, string lpszClass, string lpszWindow);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        public OverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            Bounds = GetVirtualScreenBounds();

            _settings.Load();
            LoadSnowmanSprite();
            InitMenu();
            RebuildZones();
            ApplySettings();
            InitCleanButton();

            _startupHintUntil = DateTime.UtcNow.AddSeconds(10);

            _frameTimer.Interval = 16;
            _frameTimer.Tick += OnFrameTick;
            _frameTimer.Start();

            _layoutTimer.Interval = 2000;
            _layoutTimer.Tick += delegate { RebuildZones(); };
            _layoutTimer.Start();

            _restartTimer.Interval = 1200;
            _restartTimer.Tick += delegate { _restartTimer.Stop(); _snowPaused = false; };
        }

        private static Rectangle GetVirtualScreenBounds()
        {
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            foreach (Screen s in Screen.AllScreens)
            {
                minX = Math.Min(minX, s.Bounds.Left);
                minY = Math.Min(minY, s.Bounds.Top);
                maxX = Math.Max(maxX, s.Bounds.Right);
                maxY = Math.Max(maxY, s.Bounds.Bottom);
            }
            if (minX == int.MaxValue) return Screen.PrimaryScreen.Bounds;
            return Rectangle.FromLTRB(minX, minY, maxX, maxY);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_snowmanSprite != null) _snowmanSprite.Dispose();
            if (_dib != null) _dib.Dispose();
            base.OnFormClosed(e);
        }

        private void LoadSnowmanSprite()
        {
            string sp = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "snowman.png");
            if (File.Exists(sp))
            {
                try { using (Bitmap raw = new Bitmap(sp)) _snowmanSprite = CleanButtonForm.TrimTransparent(raw); }
                catch { _snowmanSprite = null; }
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        private void InitMenu()
        {
            _menu.AutoClose = true;
            _menu.Items.Add(new ToolStripMenuItem("SnowMan (Random)", null, delegate
            {
                for (int i = 0; i < _zones.Count; i++)
                    SpawnRandomSnowman(_zones[i]);
            }));

            ToolStripMenuItem hintItem = new ToolStripMenuItem("Clean Hint");
            hintItem.CheckOnClick = true;
            hintItem.Checked = _hintEnabled;
            hintItem.CheckedChanged += delegate
            {
                // Не сбрасываем таймер при переключении, чтобы после включения логика не залипала
                _hintEnabled = hintItem.Checked;
                if (!_hintEnabled)
                    for (int i = 0; i < _zones.Count; i++)
                        _zones[i].ShowHint = false;
            };
            _menu.Items.Add(hintItem);
            _menu.Items.Add(new ToolStripMenuItem("Snowball", null, delegate { SpawnBallFromMenu(); }));
            _menu.Items.Add(new ToolStripMenuItem("Shake Off Windows", null, delegate
            {
                foreach (WindowSnow w in _windows.Values) ShakeOff(w);
            }));

            _menu.Items.Add(new ToolStripSeparator());

            ToolStripLabel sliderLabel = new ToolStripLabel("Snow Density:");
            _menu.Items.Add(sliderLabel);

            _snowSlider = new TrackBar();
            _snowSlider.Minimum = 0;
            _snowSlider.Maximum = 300;
            _snowSlider.TickFrequency = 50;
            _snowSlider.SmallChange = 10;
            _snowSlider.LargeChange = 30;
            _snowSlider.Value = _density;
            _snowSlider.Width = 180;
            _snowSlider.Height = 36;
            _snowSlider.ValueChanged += delegate { InitFlakes(_snowSlider.Value); };

            ToolStripControlHost sliderHost = new ToolStripControlHost(_snowSlider);
            sliderHost.AutoSize = false;
            sliderHost.Size = new Size(188, 42);
            sliderHost.Margin = new Padding(4, 2, 4, 2);
            _menu.Items.Add(sliderHost);

            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(new ToolStripMenuItem("More Settings...", null, delegate { OpenSettings(); }));
            ToolStripMenuItem language = new ToolStripMenuItem("EN / RU", null, delegate
            {
                Lang.Russian = !Lang.Russian;
                ApplyLanguage();
                _settings.Save();
            });
            _menu.Items.Add(language);
            _menu.Items.Add(new ToolStripMenuItem("Exit", null, delegate { Application.Exit(); }));
            _menu.Opened += delegate { _startupHintUntil = DateTime.MinValue; };
            _cleanForm.GlassMenu = _menu;
        }

        private void InitCleanButton()
        {
            _cleanForm.GlassClick += delegate
            {
                _startupHintUntil = DateTime.MinValue;
                _snowPaused = true;
                _melting = true;
                ClearWindowSnow();
                for (int i = 0; i < _zones.Count; i++)
                {
                    MonitorZone z = _zones[i];
                    z.SnowmanSpawnedForCurrentDrift = false;
                    z.HintActiveCycle = false;
                    z.HintVisibleUntil = DateTime.MinValue;
                    z.NextHintAllowedAt = DateTime.MinValue;
                    z.ShowHint = false;
                }
                _restartTimer.Stop();
                _restartTimer.Start();
            };
            PositionCleanButton();
            _cleanForm.Show();
        }

        private List<Rectangle> GetAllTaskbars()
        {
            List<Rectangle> list = new List<Rectangle>();
            RECT r;

            IntPtr primary = FindWindow("Shell_TrayWnd", null);
            if (primary != IntPtr.Zero && GetWindowRect(primary, out r))
                list.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));

            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder(64);
                GetClassName(hWnd, sb, sb.Capacity);
                if (sb.ToString() == "Shell_SecondaryTrayWnd" && GetWindowRect(hWnd, out r))
                    list.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
                return true;
            }, IntPtr.Zero);

            return list;
        }

        private void RebuildZones()
        {
            Rectangle virtBounds = GetVirtualScreenBounds();
            if (Bounds != virtBounds)
                Bounds = virtBounds;

            List<Rectangle> taskbars = GetAllTaskbars();
            Screen[] screens = Screen.AllScreens;

            if (_zones.Count != screens.Length)
            {
                _zones.Clear();
                for (int i = 0; i < screens.Length; i++)
                {
                    MonitorZone z = new MonitorZone();
                    z.Bounds = screens[i].Bounds;
                    z.TaskbarRect = FindTaskbarForScreen(screens[i].Bounds, taskbars);
                    InitZoneBins(z);
                    _zones.Add(z);
                }
            }
            else
            {
                for (int i = 0; i < screens.Length; i++)
                {
                    MonitorZone z = _zones[i];
                    Rectangle nextTb = FindTaskbarForScreen(screens[i].Bounds, taskbars);
                    if (z.Bounds != screens[i].Bounds || z.TaskbarRect != nextTb)
                    {
                        z.Bounds = screens[i].Bounds;
                        z.TaskbarRect = nextTb;
                        InitZoneBins(z);
                    }
                }
            }

            PositionCleanButton();
        }

        private static Rectangle FindTaskbarForScreen(Rectangle screenBounds, List<Rectangle> taskbars)
        {
            for (int i = 0; i < taskbars.Count; i++)
            {
                Rectangle tb = taskbars[i];
                Point center = new Point(tb.Left + tb.Width / 2, tb.Top + tb.Height / 2);
                if (screenBounds.Contains(center))
                    return tb;
            }
            return new Rectangle(screenBounds.Left, screenBounds.Bottom - 40, screenBounds.Width, 40);
        }

        private void InitZoneBins(MonitorZone z)
        {
            int bins = Math.Max(2, z.TaskbarRect.Width / DriftStep);
            float[] nextHeights = new float[bins];
            if (z.Heights.Length > 0)
                Array.Copy(z.Heights, nextHeights, Math.Min(z.Heights.Length, nextHeights.Length));
            z.Heights = nextHeights;
            BuildMounds(z);
        }

        private void BuildMounds(MonitorZone z)
        {
            z.Caps = new float[z.Heights.Length];
            int i = 0;
            while (i < z.Caps.Length)
            {
                int len = _moundRng.Next(6, 13);
                float peak = MaxTaskbarSnow * (0.7f + (float)_moundRng.NextDouble() * 0.3f);
                for (int k = 0; k < len && i + k < z.Caps.Length; k++)
                    z.Caps[i + k] = peak * (0.45f + 0.55f * (float)Math.Sin(Math.PI * (k + 0.5) / len));
                i += len;
            }
        }

        private int FindThinnestBin(MonitorZone z, int bin)
        {
            int best = bin;
            int from = Math.Max(0, bin - 4);
            int to = Math.Min(z.Heights.Length - 1, bin + 4);
            for (int i = from; i <= to; i++)
                if (z.Heights[i] / z.Caps[i] < z.Heights[best] / z.Caps[best]) best = i;
            return best;
        }

        private void FillThinnest(MonitorZone z, float amount)
        {
            int best = _rng.Next(0, z.Heights.Length);
            for (int i = 0; i < z.Heights.Length; i++)
                if (z.Heights[i] / z.Caps[i] < z.Heights[best] / z.Caps[best]) best = i;
            AddSnow(z, best - 1, amount * 0.5f);
            AddSnow(z, best, amount);
            AddSnow(z, best + 1, amount * 0.5f);
        }

        private void AddSnow(MonitorZone z, int bin, float amount)
        {
            if (bin < 0 || bin >= z.Heights.Length) return;
            float grown = z.Heights[bin] + amount * (z.Caps[bin] / MaxTaskbarSnow);
            z.Heights[bin] = Math.Max(z.Heights[bin], Math.Min(z.Caps[bin], grown));
        }

        private void PositionCleanButton()
        {
            if (_menu.Visible) return;

            IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
            RECT tb;
            if (taskbar != IntPtr.Zero && GetWindowRect(taskbar, out tb))
            {
                int tbHeight = Math.Max(24, tb.Bottom - tb.Top);
                int btnHeight = Math.Max(24, Math.Min(tbHeight - 6, 32));
                Size sp = _cleanForm.SpriteSize;
                float aspect = 2.3f;
                if (sp.Width > 0 && sp.Height > 0)
                    aspect = Math.Max(1f, Math.Min(2.5f, (float)sp.Width / sp.Height));
                int btnWidth = (int)Math.Round(btnHeight * aspect);

                _cleanForm.Size = new Size(btnWidth, btnHeight);

                IntPtr trayNotify = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
                IntPtr chevron = trayNotify != IntPtr.Zero ? FindWindowEx(trayNotify, IntPtr.Zero, "Button", null) : IntPtr.Zero;
                RECT anchor;
                int x;
                int y = tb.Top + Math.Max(1, (tbHeight - btnHeight) / 2);

                if (chevron != IntPtr.Zero && GetWindowRect(chevron, out anchor) && anchor.Left > tb.Left)
                    x = anchor.Left - btnWidth - 6;
                else if (trayNotify != IntPtr.Zero && GetWindowRect(trayNotify, out anchor) && anchor.Left > tb.Left)
                    x = anchor.Left - btnWidth - 6;
                else
                    x = tb.Right - 240;

                _cleanForm.Location = new Point(x, y);
                _cleanForm.Render();
            }

            if (_cleanForm.IsHandleCreated)
                SetWindowPos(_cleanForm.Handle, HWND_TOPMOST, _cleanForm.Left, _cleanForm.Top, _cleanForm.Width, _cleanForm.Height, SWP_NOACTIVATE);
        }

        private void SpawnRandomSnowman(MonitorZone z)
        {
            SpawnSide side = (SpawnSide)_rng.Next(0, 3);
            SpawnSnowman(z, side);
        }

        private void SpawnSnowman(MonitorZone z, SpawnSide side)
        {
            if (z.TaskbarRect.Width <= 0) return;

            StandingSnowman man = new StandingSnowman();
            man.HeightPx = Math.Max(110f, z.TaskbarRect.Height * 3.2f) * _settings.SnowmanSize / 100f;
            man.Alpha = 1f;

            if (side == SpawnSide.Right)
            {
                man.X = z.TaskbarRect.Right - 150;
                man.FlipHorizontal = true;
            }
            else if (side == SpawnSide.Center)
            {
                man.X = z.TaskbarRect.Left + z.TaskbarRect.Width * 0.5f;
                man.FlipHorizontal = false;
            }
            else
            {
                man.X = z.TaskbarRect.Left + 120;
                man.FlipHorizontal = false;
            }

            z.Snowmen.Clear();
            z.Snowmen.Add(man);
            Appear(z, man);
        }

        private void InitFlakes(int count)
        {
            _density = Math.Max(0, count);
            int total = _density + (_settings.Blizzard ? BlizzardFlakes : 0);
            if (_flakes.Count > total)
                _flakes.RemoveRange(total, _flakes.Count - total);
            while (_flakes.Count < total)
                _flakes.Add(CreateFlake(true));
        }

        private Flake CreateFlake(bool fromStart)
        {
            int zoneIdx = _zones.Count > 0 ? _rng.Next(0, _zones.Count) : 0;
            Rectangle zBounds = _zones.Count > 0 ? _zones[zoneIdx].Bounds : Bounds;
            return new Flake
            {
                ZoneIndex = zoneIdx,
                X = _rng.Next(zBounds.Left, Math.Max(zBounds.Left + 1, zBounds.Right)),
                Y = fromStart ? zBounds.Top - _rng.Next(8, Math.Max(9, zBounds.Height)) : zBounds.Top - _rng.Next(8, 50),
                SpeedY = 1.4f + (float)_rng.NextDouble() * 2.2f,
                Drift = 0.4f + (float)_rng.NextDouble() * 0.9f,
                Phase = (float)(_rng.NextDouble() * Math.PI * 2.0),
                Angle = (float)(_rng.NextDouble() * Math.PI * 2.0),
                Spin = ((float)_rng.NextDouble() - 0.5f) * 0.08f,
                Size = 3.0f + (float)_rng.NextDouble() * 3.5f
            };
        }

        private void OnFrameTick(object sender, EventArgs e)
        {
            if (_melting)
            {
                bool any = false;
                for (int zi = 0; zi < _zones.Count; zi++)
                {
                    MonitorZone z = _zones[zi];
                    for (int i = 0; i < z.Heights.Length; i++)
                        if (z.Heights[i] > 0.05f) { z.Heights[i] = Math.Max(0f, z.Heights[i] - 0.9f); any = true; }
                    for (int m = z.Snowmen.Count - 1; m >= 0; m--)
                    {
                        z.Snowmen[m].Alpha -= 0.1f;
                        if (z.Snowmen[m].Alpha <= 0f) z.Snowmen.RemoveAt(m);
                    }
                }
                if (!any)
                {
                    _melting = false;
                    for (int zi = 0; zi < _zones.Count; zi++)
                        BuildMounds(_zones[zi]);
                }
            }

            if (_snowPaused)
            {
                _snowAlpha = Math.Max(0f, _snowAlpha - 0.1f);
            }
            else
            {
                _snowAlpha = Math.Min(1f, _snowAlpha + 0.06f);
                for (int i = 0; i < _flakes.Count; i++)
                {
                    Flake f = _flakes[i];
                    if (f.ZoneIndex < 0 || f.ZoneIndex >= _zones.Count)
                    {
                        f = CreateFlake(false);
                        _flakes[i] = f;
                        continue;
                    }

                    MonitorZone z = _zones[f.ZoneIndex];
                    f.Phase += 0.06f;
                    f.Angle += f.Spin;
                    float oldY = f.Y;
                    f.Y += f.SpeedY * (_settings.Blizzard ? 2.2f : 1f);
                    f.X += (float)Math.Sin(f.Phase) * f.Drift + (_settings.Blizzard ? f.SpeedY : 0f); // в метель сносит ветром
                    if (f.X < z.Bounds.Left) f.X += z.Bounds.Width;
                    if (f.X >= z.Bounds.Right) f.X -= z.Bounds.Width;

                    if (!_melting && LandOnWindow(f.X, oldY, f.Y))
                    {
                        _flakes[i] = CreateFlake(false);
                        continue;
                    }

                    if (z.Heights.Length > 0 && f.X >= z.TaskbarRect.Left && f.X <= z.TaskbarRect.Right)
                    {
                        int bin = Math.Max(0, Math.Min(z.Heights.Length - 1, (int)((f.X - z.TaskbarRect.Left) / DriftStep)));
                        float topY = z.TaskbarRect.Top - z.Heights[bin];
                        if (f.Y >= topY && f.Y <= z.TaskbarRect.Top + 4)
                        {
                            int target = FindThinnestBin(z, bin);
                            AddSnow(z, target, 0.65f);
                            AddSnow(z, target - 1, 0.25f);
                            AddSnow(z, target + 1, 0.25f);
                            FillThinnest(z, 0.6f); // подсыпаем самое пустое место панели
                            f = CreateFlake(false);
                        }
                    }

                    if (f.Y > z.Bounds.Bottom + 16) f = CreateFlake(false);
                    _flakes[i] = f;
                }
            }

            UpdateWindowSnow();

            DateTime now = DateTime.UtcNow;
            for (int zi = 0; zi < _zones.Count; zi++)
            {
                MonitorZone z = _zones[zi];
                float sum = 0f, cap = 0f;
                for (int i = 0; i < z.Heights.Length; i++) { sum += z.Heights[i]; cap += z.Caps[i]; }
                float fill = cap > 0f ? sum / cap : 0f;

                if (_melting)
                {
                    z.HintActiveCycle = false;
                    z.HintVisibleUntil = DateTime.MinValue;
                    z.NextHintAllowedAt = DateTime.MinValue;
                    z.ShowHint = false;
                }
                else if (z.HintActiveCycle)
                {
                    if (now >= z.HintVisibleUntil)
                    {
                        z.HintActiveCycle = false;
                        z.ShowHint = false;
                        z.NextHintAllowedAt = now.AddMinutes(2);
                    }
                    else
                    {
                        z.ShowHint = _hintEnabled;
                    }
                }
                else if (_hintEnabled && fill >= HintThreshold && now >= z.NextHintAllowedAt)
                {
                    z.HintActiveCycle = true;
                    z.HintVisibleUntil = now.AddSeconds(60);
                    z.ShowHint = true;
                }
                else
                {
                    z.ShowHint = false;
                }

                if (!_melting && !z.SnowmanSpawnedForCurrentDrift && fill >= SnowmanSpawnThreshold)
                {
                    z.SnowmanSpawnedForCurrentDrift = true;
                    SpawnRandomSnowman(z);
                }
            }

            RenderLayered();
        }

        private void RenderLayered()
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0) return;

            if (_dib == null || _dib.Width != Width || _dib.Height != Height)
            {
                if (_dib != null) _dib.Dispose();
                _dib = new DibSurface(Width, Height);
            }

            _dib.Clear();
            using (Bitmap wrap = _dib.CreateWrappingBitmap())
            using (Graphics g = Graphics.FromImage(wrap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;

                int alphaByte = (int)(235 * _snowAlpha);
                if (alphaByte > 4 && _flakes.Count > 0)
                {
                    using (Pen snowPen = new Pen(Shade(alphaByte, 1f), 1.1f))
                    {
                        for (int i = 0; i < _flakes.Count; i++)
                        {
                            // дополнительные снежинки метели рисуем точками, чтобы не тормозило
                            if (i < _density) DrawFlake(g, snowPen, _flakes[i]);
                            else DrawDot(g, _flakes[i].X - Left, _flakes[i].Y - Top, _flakes[i].Size * 0.4f);
                        }
                    }
                }

                for (int zi = 0; zi < _zones.Count; zi++)
                {
                    MonitorZone z = _zones[zi];

                    for (int m = 0; m < z.Snowmen.Count; m++)
                        DrawStandingSnowman(g, z, z.Snowmen[m]);

                    if (z.Heights.Length > 2 && z.TaskbarRect.Width > 0)
                        DrawSmoothDrifts(g, z);

                    if (z.ShowHint)
                        DrawCleanHint(g, z, Lang.T("Time to clean the snow!"));
                }

                DrawWindowSnow(g);

                if (DateTime.UtcNow < _startupHintUntil && _zones.Count > 0)
                    DrawStartupHint(g, _zones[0]);
            }

            IntPtr screenDc = GetDC(IntPtr.Zero);
            POINT dst = new POINT(Left, Top);
            SIZE sz = new SIZE(Width, Height);
            POINT src = new POINT(0, 0);
            BLENDFUNCTION blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
            UpdateLayeredWindow(Handle, screenDc, ref dst, ref sz, _dib.MemDc, ref src, 0, ref blend, ULW_ALPHA);
            ReleaseDC(IntPtr.Zero, screenDc);
        }

        private void DrawSmoothDrifts(Graphics g, MonitorZone z)
        {
            float baseY = z.TaskbarRect.Top - Top;
            float leftX = z.TaskbarRect.Left - Left;
            int n = z.Heights.Length;

            int b = 0;
            while (b < n)
            {
                if (z.Heights[b] < 0.5f) { b++; continue; }

                List<PointF> crest = new List<PointF>();
                crest.Add(new PointF(leftX + b * DriftStep, baseY));
                for (; b < n && z.Heights[b] >= 0.5f; b++)
                {
                    float prev = b > 0 ? z.Heights[b - 1] : 0f;
                    float next = b < n - 1 ? z.Heights[b + 1] : 0f;
                    float h = (prev + z.Heights[b] * 2f + next) * 0.25f;
                    crest.Add(new PointF(leftX + (b + 0.5f) * DriftStep, baseY - h));
                }
                crest.Add(new PointF(leftX + b * DriftStep, baseY));
                DrawMound(g, crest.ToArray());
            }
        }

        private void DrawMound(Graphics g, PointF[] crest)
        {
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddCurve(crest, 0.45f);
                path.CloseFigure();

                RectangleF bounds = path.GetBounds();
                using (LinearGradientBrush grad = new LinearGradientBrush(
                    new PointF(0, bounds.Top - 1f),
                    new PointF(0, bounds.Bottom + 1f),
                    Shade(225, 1f),
                    Shade(195, 1f)))
                {
                    g.FillPath(grad, path);
                }

                using (Pen rim = new Pen(Shade(235, 1f), 1.2f))
                    g.DrawCurve(rim, crest, 0.45f);
            }
        }

        private void DrawCleanHint(Graphics g, MonitorZone z, string text)
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            using (Font f = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                SizeF size = g.MeasureString(text, f);
                float w = size.Width + 16f;
                float h = size.Height + 8f;
                float anchorCenter = (z.Bounds.Contains(_cleanForm.Bounds)
                    ? (_cleanForm.Left + _cleanForm.Width / 2f)
                    : (z.TaskbarRect.Right - 140f)) - Left;
                float x = Math.Max(z.Bounds.Left - Left + 4f, Math.Min(z.Bounds.Right - Left - w - 4f, anchorCenter - w / 2f));
                float y = z.TaskbarRect.Top - Top - MaxTaskbarSnow - h - 12f;
                float tail = Math.Max(x + 16f, Math.Min(x + w - 16f, anchorCenter));
                DrawBubble(g, text, f, x, y, w, h, tail);
            }
        }

        private void DrawStartupHint(Graphics g, MonitorZone primaryZone)
        {
            string text = Lang.T("Right-click the Clean button to open the context menu with additional settings.");
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            using (Font f = new Font("Segoe UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                SizeF size = g.MeasureString(text, f);
                float w = size.Width + 18f;
                float h = size.Height + 8f;
                float buttonCenter = _cleanForm.Left + _cleanForm.Width / 2f - Left;
                float x = Math.Max(primaryZone.Bounds.Left - Left + 6f, Math.Min(primaryZone.Bounds.Right - Left - w - 6f, buttonCenter - w / 2f));
                float y = primaryZone.TaskbarRect.Top - Top - MaxTaskbarSnow - h - 14f;
                float tail = Math.Max(x + 16f, Math.Min(x + w - 16f, buttonCenter));
                DrawBubble(g, text, f, x, y, w, h, tail);
            }
        }

        private static void DrawBubble(Graphics g, string text, Font f, float x, float y, float w, float h, float tail)
        {
            const float d = 16f;
            using (GraphicsPath bubble = new GraphicsPath())
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(245, 255, 255, 255)))
            using (SolidBrush fg = new SolidBrush(Color.FromArgb(255, 20, 40, 65)))
            using (Pen border = new Pen(Color.FromArgb(255, 120, 175, 225), 1.4f))
            {
                bubble.AddArc(x, y, d, d, 180, 90);
                bubble.AddArc(x + w - d, y, d, d, 270, 90);
                bubble.AddArc(x + w - d, y + h - d, d, d, 0, 90);
                bubble.AddLine(tail + 6f, y + h, tail, y + h + 8f);
                bubble.AddLine(tail, y + h + 8f, tail - 6f, y + h);
                bubble.AddArc(x, y + h - d, d, d, 90, 90);
                bubble.CloseFigure();

                g.FillPath(bg, bubble);
                g.DrawPath(border, bubble);
                g.DrawString(text, f, fg, x + 9f, y + 4f);
            }
        }

        private void DrawVectorSnowflake(Graphics g, Pen pen, Flake f)
        {
            float cx = f.X - Left;
            float cy = f.Y - Top;
            float r = f.Size;
            float branch = r * 0.35f;

            for (int k = 0; k < 3; k++)
            {
                double ang = k * Math.PI / 3.0 + f.Angle;
                float cos = (float)Math.Cos(ang);
                float sin = (float)Math.Sin(ang);
                float dx = cos * r;
                float dy = sin * r;
                g.DrawLine(pen, cx - dx, cy - dy, cx + dx, cy + dy);

                float bx = cx + cos * r * 0.55f;
                float by = cy + sin * r * 0.55f;
                double a1 = ang + Math.PI / 3.0;
                double a2 = ang - Math.PI / 3.0;
                g.DrawLine(pen, bx, by, bx + (float)Math.Cos(a1) * branch, by + (float)Math.Sin(a1) * branch);
                g.DrawLine(pen, bx, by, bx + (float)Math.Cos(a2) * branch, by + (float)Math.Sin(a2) * branch);
            }
        }

        private void DrawStandingSnowman(Graphics g, MonitorZone z, StandingSnowman man)
        {
            GraphicsState st = g.Save();
            float degrees = man.Angle * 180f / (float)Math.PI;
            if (man.Torn)
            {
                g.TranslateTransform(man.PivotX - Left, man.PivotY - Top);
                g.RotateTransform(degrees);
                g.TranslateTransform(0f, man.HeightPx * 0.75f);
            }
            else
            {
                g.TranslateTransform(man.X - Left, z.TaskbarRect.Top - Top + 1f - EdgeDrop(man)); // при наклоне чуть приподнимаем
                g.RotateTransform(degrees);
            }
            DrawSnowmanBody(g, man);
            g.Restore(st);
        }

        // насколько нижний край уходит вниз при наклоне
        private float EdgeDrop(StandingSnowman man)
        {
            float aspect = _snowmanSprite != null
                ? (float)_snowmanSprite.Width / Math.Max(1, _snowmanSprite.Height) : 0.56f;
            return man.HeightPx * aspect * 0.5f * (float)Math.Abs(Math.Sin(man.Angle));
        }

        // рисует снеговика так, что его основание в точке (0, 0)
        private void DrawSnowmanBody(Graphics g, StandingSnowman man)
        {
            float cx = 0f, groundY = 0f;

            // вырастает за 0.8 секунды с лёгким подпрыгиванием
            double t = (DateTime.UtcNow - man.Born).TotalSeconds / 0.8;
            if (t < 1.0)
            {
                double u = Math.Max(0.0, t) - 1.0;
                float k = (float)Math.Max(0.05, 1.0 + 2.7 * u * u * u + 1.7 * u * u);
                g.ScaleTransform(k, k);
            }

            if (_snowmanSprite != null)
            {
                float h = man.HeightPx;
                float w = h * ((float)_snowmanSprite.Width / Math.Max(1, _snowmanSprite.Height));
                if (man.FlipHorizontal) g.ScaleTransform(-1f, 1f);
                g.DrawImage(_snowmanSprite, new Rectangle((int)(-w / 2f), (int)(-h), (int)w, (int)h));
                return;
            }

            float r1 = man.HeightPx * 0.28f;
            float r2 = r1 * 0.68f;
            using (SolidBrush body = new SolidBrush(Color.FromArgb(245, 248, 252, 255)))
            using (SolidBrush carrot = new SolidBrush(Color.FromArgb(245, 235, 115, 25)))
            {
                g.FillEllipse(body, cx - r1, groundY - r1 * 2f, r1 * 2f, r1 * 2f);
                g.FillEllipse(body, cx - r2, groundY - r1 * 2f - r2 * 2f + 6f, r2 * 2f, r2 * 2f);
                float dir = man.FlipHorizontal ? -1f : 1f;
                g.FillPolygon(carrot, new PointF[]
                {
                    new PointF(cx + dir * r2 * 0.5f, groundY - r1 * 2f - r2 - 2f),
                    new PointF(cx + dir * (r2 + 12f), groundY - r1 * 2f - r2 + 2f),
                    new PointF(cx + dir * r2 * 0.5f, groundY - r1 * 2f - r2 + 6f)
                });
            }
        }
    }

    // Комок снега: отдельное маленькое окно, чтобы его можно было хватать мышкой
    internal sealed class SnowballForm : Form
    {
        public float X, Y, Vx, Vy, R;
        public bool Held;
        public IntPtr OnWindow = IntPtr.Zero; // на каком окне лежит
        public float WindowOffset;            // положение относительно левого края окна
        public bool OnGround;                 // лежит на панели задач
        public SnowballForm Under;            // на каком комке лежит
        public float UnderDx;
        private Point _grab;
        private DibSurface _dib;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll")]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pprSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);
        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        public SnowballForm(float x, float y, float r)
        {
            X = x; Y = y; R = r;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Cursor = Cursors.Hand;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000008 | 0x00000080 | 0x08000000;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Point p = Cursor.Position;
            _grab = new Point((int)X - p.X, (int)Y - p.Y);
            Held = true;
            Capture = true;
            Vx = Vy = 0f;
            OnWindow = IntPtr.Zero;
            OnGround = false;
            Under = null;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left) Held = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) Held = false;
        }

        public PointF Target
        {
            get { Point p = Cursor.Position; return new PointF(p.X + _grab.X, p.Y + _grab.Y); }
        }

        private static Color Tint(int alpha, float k)
        {
            Color c = SnowSettings.SnowColor;
            return Color.FromArgb(alpha, (int)(c.R * k), (int)(c.G * k), (int)(c.B * k));
        }

        public void Repaint()
        {
            if (_dib != null) { _dib.Dispose(); _dib = null; }
            Render();
        }

        public void Render()
        {
            if (!IsHandleCreated || IsDisposed) return;
            int size = (int)Math.Ceiling(R * 2f) + 2;

            if (_dib == null || _dib.Width != size)
            {
                if (_dib != null) _dib.Dispose();
                _dib = new DibSurface(size, size);
                _dib.Clear();
                using (Bitmap wrap = _dib.CreateWrappingBitmap())
                using (Graphics g = Graphics.FromImage(wrap))
                using (LinearGradientBrush body = new LinearGradientBrush(new Point(0, 0), new Point(size, size),
                    Tint(230, 1f), Tint(215, 0.95f)))
                using (Pen rim = new Pen(Tint(220, 0.88f), 1f))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillEllipse(body, 1f, 1f, R * 2f - 1f, R * 2f - 1f);
                    g.DrawEllipse(rim, 1f, 1f, R * 2f - 1f, R * 2f - 1f);
                }
                Size = new Size(size, size);
            }

            Location = new Point((int)(X - R), (int)(Y - R));
            IntPtr screenDc = GetDC(IntPtr.Zero);
            POINT dst = new POINT { X = Left, Y = Top };
            SIZE sz = new SIZE { cx = size, cy = size };
            POINT src = new POINT();
            BLENDFUNCTION blend = new BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screenDc, ref dst, ref sz, _dib.MemDc, ref src, 0, ref blend, 2);
            ReleaseDC(IntPtr.Zero, screenDc);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_dib != null) _dib.Dispose();
            base.OnFormClosed(e);
        }
    }

    // Снег на обычных (не развёрнутых) окнах и комки
    public partial class OverlayForm
    {
        private const int WindowStep = 8;           // ширина столбика снега на окне
        private float MaxWindowSnow = 24f;    // максимум снега на окне
        private const float MaxPileSnow = 80f;      // максимум горбика от разбитых комков
        private const int WindowInset = 8;          // невидимые края окон Windows
        private const int MaxBalls = 10;
        private const float BreakSpeed = 11f;       // быстрее этого комок разбивается о панель
        private const float MaxBallRadius = 85f;    // такой огромный комок разваливается под своим весом
        private const float MaxSwing = 0.785f;      // предел раскачивания: 45 градусов

        private sealed class WindowSnow
        {
            public IntPtr Handle;
            public Rectangle Rect;
            public float[] Heights = new float[0];
            public bool[] Visible = new bool[0];
            public bool Active;
            public bool BallSpawned;
            public int LastX, LastY, DirX, DirY;
            public readonly Queue<DateTime> Turns = new Queue<DateTime>(); // смены направления (тряска)
        }

        private struct Clump
        {
            public float X, Y, Vx, Vy, R;
            public float MaxFall; // больше 0: лёгкая снежная пыль, падает медленно
        }

        private readonly Dictionary<IntPtr, WindowSnow> _windows = new Dictionary<IntPtr, WindowSnow>();
        private readonly List<SnowballForm> _balls = new List<SnowballForm>();
        private readonly List<Clump> _clumps = new List<Clump>();

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);

        private readonly uint _ownPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        // Список окон сверху вниз: кто виден и кто кого закрывает
        private void ScanWindows()
        {
            List<Rectangle> above = new List<Rectangle>();
            uint ownPid = _ownPid;
            foreach (WindowSnow w in _windows.Values) w.Active = false;

            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pid == ownPid)
                {
                    RECT own;
                    if (_settingsForm != null && !_settingsForm.IsDisposed && hWnd == _settingsForm.Handle && GetWindowRect(hWnd, out own))
                        above.Add(Rectangle.FromLTRB(own.Left, own.Top, own.Right, own.Bottom));
                    return true;
                }

                int cloaked;
                try { if (DwmGetWindowAttribute(hWnd, 14, out cloaked, 4) == 0 && cloaked != 0) return true; }
                catch (DllNotFoundException) { }

                int ex = GetWindowLong(hWnd, -20);
                if ((ex & WS_EX_TRANSPARENT) != 0) return true; // прозрачные оверлеи

                System.Text.StringBuilder sb = new System.Text.StringBuilder(64);
                GetClassName(hWnd, sb, sb.Capacity);
                string cls = sb.ToString();
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return true;

                RECT r;
                if (!GetWindowRect(hWnd, out r)) return true;
                Rectangle rect = Rectangle.FromLTRB(r.Left + WindowInset, r.Top, r.Right - WindowInset, r.Bottom - WindowInset);
                if (rect.Width <= 0 || rect.Height <= 0) return true;

                bool hasTitle = (GetWindowLong(hWnd, -16) & 0x00C00000) == 0x00C00000;
                bool resizable = (GetWindowLong(hWnd, -16) & 0x00040000) != 0;
                if ((hasTitle || resizable) && !IsZoomed(hWnd) && (ex & WS_EX_TOOLWINDOW) == 0
                    && rect.Width >= 160 && rect.Height >= 80)
                    TrackWindow(hWnd, rect, above);

                above.Add(rect);
                return true;
            }, IntPtr.Zero);

            List<IntPtr> closed = new List<IntPtr>();
            foreach (IntPtr h in _windows.Keys)
                if (!IsWindow(h)) closed.Add(h);
            foreach (IntPtr h in closed) _windows.Remove(h);
        }

        private void TrackWindow(IntPtr hWnd, Rectangle rect, List<Rectangle> above)
        {
            WindowSnow w;
            if (!_windows.TryGetValue(hWnd, out w))
            {
                w = new WindowSnow();
                w.Handle = hWnd;
                w.LastX = rect.Left;
                w.LastY = rect.Top;
                _windows.Add(hWnd, w);
            }

            bool sameSize = w.Rect.Size == rect.Size;
            w.Rect = rect;
            w.Active = true;

            int bins = Math.Max(1, rect.Width / WindowStep);
            if (w.Heights.Length != bins) Array.Resize(ref w.Heights, bins);
            if (w.Visible.Length != bins) w.Visible = new bool[bins];

            Screen screen = Screen.FromRectangle(rect);
            for (int i = 0; i < bins; i++)
            {
                Point p = new Point(rect.Left + i * WindowStep + WindowStep / 2, rect.Top - 2);
                bool visible = p.Y - screen.Bounds.Top > 12 && screen.Bounds.Contains(p);
                for (int k = 0; visible && k < above.Count; k++)
                    if (above[k].Contains(p)) visible = false;
                w.Visible[i] = visible;
            }

            if (sameSize) DetectShake(w);
            w.LastX = rect.Left;
            w.LastY = rect.Top;
        }

        private void DetectShake(WindowSnow w)
        {
            DateTime now = DateTime.UtcNow;
            int dx = w.Rect.Left - w.LastX;
            int dy = w.Rect.Top - w.LastY;

            if (Math.Abs(dx) > 6)
            {
                int dir = Math.Sign(dx);
                if (w.DirX != 0 && dir != w.DirX) w.Turns.Enqueue(now);
                w.DirX = dir;
            }
            if (Math.Abs(dy) > 6)
            {
                int dir = Math.Sign(dy);
                if (w.DirY != 0 && dir != w.DirY) w.Turns.Enqueue(now);
                w.DirY = dir;
            }
            while (w.Turns.Count > 0 && (now - w.Turns.Peek()).TotalSeconds > 1.0) w.Turns.Dequeue();

            if (w.Turns.Count >= 3)
            {
                w.Turns.Clear();
                ShakeOff(w);
            }
        }

        private void ShakeOff(WindowSnow w)
        {
            for (int i = 0; i < w.Heights.Length; i++)
            {
                float h = w.Heights[i];
                w.Heights[i] = 0f;
                if (h < 0.5f || !w.Visible[i]) continue;

                // каждый столбик снега рассыпается на много мелких крупинок
                int count = 1 + (int)(h / 9f);
                for (int n = 0; n < count && _clumps.Count < 600; n++)
                {
                    Clump c = new Clump();
                    c.X = w.Rect.Left + (i + (float)_rng.NextDouble()) * WindowStep;
                    c.Y = w.Rect.Top - (float)_rng.NextDouble() * h;
                    c.Vx = (float)(_rng.NextDouble() * 2.4 - 1.2);
                    c.Vy = -(float)(_rng.NextDouble() * 1.5);
                    c.R = 1.5f + (float)_rng.NextDouble() * 2.5f;
                    if (_rng.Next(12) == 0) c.R += 2f; // редкие комочки покрупнее
                    c.MaxFall = 1.2f + c.R * 0.8f + (float)_rng.NextDouble();
                    _clumps.Add(c);
                }
            }
            w.BallSpawned = false;

            foreach (SnowballForm b in _balls)
                if (b.OnWindow == w.Handle)
                {
                    b.OnWindow = IntPtr.Zero;
                    b.Vx = (float)(_rng.NextDouble() * 10.0 - 5.0);
                    b.Vy = -4f;
                }
        }

        // снежинка упала на верх окна?
        private bool LandOnWindow(float x, float oldY, float newY)
        {
            foreach (WindowSnow w in _windows.Values)
            {
                if (!w.Active || x < w.Rect.Left || x >= w.Rect.Right) continue;
                int bin = Math.Min(w.Heights.Length - 1, (int)((x - w.Rect.Left) / WindowStep));
                if (!w.Visible[bin] || w.Heights[bin] >= MaxWindowSnow) continue;
                float top = w.Rect.Top - w.Heights[bin];
                if (oldY > top + 2f || newY < top) continue;

                for (int k = -2; k <= 2; k++)
                {
                    int i = bin + k;
                    if (i >= 0 && i < w.Heights.Length)
                        w.Heights[i] = Math.Min(MaxWindowSnow, w.Heights[i] + 1.4f / (1 + Math.Abs(k)));
                }
                return true;
            }
            return false;
        }

        private MonitorZone ZoneAt(float x, float y)
        {
            foreach (MonitorZone z in _zones)
                if (x >= z.Bounds.Left && x < z.Bounds.Right && y >= z.Bounds.Top - 2000 && y <= z.Bounds.Bottom + 100)
                    return z;
            return null;
        }

        // горбик на панели задач от разбитого комка
        private void AddPile(MonitorZone z, float x, float r)
        {
            int center = (int)((x - z.TaskbarRect.Left) / DriftStep);
            int half = Math.Max(1, (int)(r * 2f / DriftStep));
            for (int k = -half; k <= half; k++)
            {
                int i = center + k;
                if (i < 0 || i >= z.Heights.Length) continue;
                float add = r * 1.2f * (float)Math.Cos(Math.PI / 2.0 * k / (half + 1));
                z.Heights[i] = Math.Max(z.Heights[i], Math.Min(Math.Max(MaxPileSnow, MaxTaskbarSnow), z.Heights[i] + add));
                z.Caps[i] = Math.Max(z.Caps[i], z.Heights[i]);
            }
        }

        private void Burst(float x, float y, float r)
        {
            for (int i = 0; i < 14 && _clumps.Count < 300; i++)
            {
                Clump c = new Clump();
                c.X = x;
                c.Y = y - 4f;
                c.Vx = (float)(_rng.NextDouble() * 10.0 - 5.0);
                c.Vy = -(float)(_rng.NextDouble() * 6.0 + 1.0);
                c.R = 1.5f + r * 0.1f;
                _clumps.Add(c);
            }
        }

        private void SpawnBall(float x, float y, float r)
        {
            if (_balls.Count >= MaxBalls) return;
            SnowballForm b = new SnowballForm(x, y, r);
            _balls.Add(b);
            b.Show();
            b.Render();
        }

        // пункт меню: комок падает на самое верхнее окно с открытым краем
        private void SpawnBallFromMenu()
        {
            foreach (WindowSnow w in _windows.Values)
                if (w.Active && Array.IndexOf(w.Visible, true) >= 0)
                {
                    int i = Array.IndexOf(w.Visible, true);
                    SpawnBall(w.Rect.Left + i * WindowStep + 30f, w.Rect.Top - 60f, 16f);
                    return;
                }
            Rectangle s = Screen.PrimaryScreen.Bounds;
            SpawnBall(s.Left + s.Width / 2f, s.Top + s.Height / 2f, 16f);
        }

        private void RemoveBall(int index)
        {
            SnowballForm b = _balls[index];
            _balls.RemoveAt(index);
            foreach (SnowballForm other in _balls)
                if (other.Under == b) other.Under = null;
            b.Close();
            b.Dispose();
        }

        private void ClearWindowSnow()
        {
            while (_balls.Count > 0) RemoveBall(_balls.Count - 1);
            _clumps.Clear();
            foreach (WindowSnow w in _windows.Values) w.BallSpawned = false;
        }

        private void UpdateWindowSnow()
        {
            if (_frames % 2 == 0) ScanWindows();
            TryBuildSnowman();
            UpdateSnowmanGrips();

            if (++_frames % 30 == 0 && !_menu.Visible)
                foreach (SnowballForm b in _balls)
                    SetWindowPos(b.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE | 0x0001 | 0x0002);

            foreach (WindowSnow w in _windows.Values)
            {
                float sum = 0f;
                for (int i = 0; i < w.Heights.Length; i++)
                {
                    if (_melting) w.Heights[i] = Math.Max(0f, w.Heights[i] - 0.9f);
                    sum += w.Heights[i];
                }

                // когда на окне накопилось достаточно снега, появляется комок
                if (!_melting && w.Active && !w.BallSpawned && sum / w.Heights.Length > MaxWindowSnow * 0.5f)
                {
                    int i = _rng.Next(0, w.Heights.Length);
                    if (w.Visible[i])
                    {
                        w.BallSpawned = true;
                        SpawnBall(w.Rect.Left + i * WindowStep, w.Rect.Top - MaxWindowSnow - 20f, 14f);
                    }
                }
            }

            for (int i = _balls.Count - 1; i >= 0; i--)
                UpdateBall(i);

            for (int i = _clumps.Count - 1; i >= 0; i--)
            {
                Clump c = _clumps[i];
                if (c.MaxFall > 0f)
                {
                    c.Vy = Math.Min(c.MaxFall, c.Vy + 0.12f);
                    c.Vx = c.Vx * 0.97f + (float)(_rng.NextDouble() - 0.5) * 0.3f; // покачивается в воздухе
                }
                else c.Vy += 0.5f;
                c.X += c.Vx;
                c.Y += c.Vy;
                MonitorZone z = ZoneAt(c.X, c.Y);
                if (z == null) { _clumps.RemoveAt(i); continue; }
                if (c.Vy > 0 && c.Y >= z.TaskbarRect.Top)
                {
                    int bin = (int)((c.X - z.TaskbarRect.Left) / DriftStep);
                    if (bin >= 0 && bin < z.Heights.Length) AddSnow(z, bin, c.R * (c.MaxFall > 0f ? 0.12f : 0.5f));
                    _clumps.RemoveAt(i);
                    continue;
                }
                _clumps[i] = c;
            }
        }

        // Невидимое окошко над верхом снеговика, за которое его можно схватить
        private sealed class SnowmanGrip : Form
        {
            public StandingSnowman Man;
            public MonitorZone Zone;

            public SnowmanGrip()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
                BackColor = Color.White;
                Opacity = 0.01;
                Cursor = Cursors.Hand;
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= 0x00000008 | 0x00000080 | 0x08000000;
                    return cp;
                }
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                Point p = Cursor.Position;
                Man.Held = true;
                Man.PrevDx = Man.PrevDy = 0f;
                Man.GrabY = p.Y;
                Man.LastX = p.X;
                Man.LastY = p.Y;
                Man.Vx = Man.Vy = 0f;
                Capture = true;
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (e.Button == MouseButtons.Left) Man.Held = false;
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                if (!Capture && Man != null) Man.Held = false;
            }
        }

        private readonly List<SnowmanGrip> _grips = new List<SnowmanGrip>();
        private int _frames = 0;

        private void Appear(MonitorZone z, StandingSnowman man)
        {
            man.Born = DateTime.UtcNow;
            for (int i = -1; i <= 1; i++)
                Burst(man.X + i * 25f, z.TaskbarRect.Top, 20f); // снежные брызги
        }

        // большой внизу, средний посередине, маленький сверху: получается снеговик
        private void TryBuildSnowman()
        {
            if (_melting) return;
            foreach (SnowballForm head in _balls)
            {
                SnowballForm middle = head.Under;
                if (middle == null || middle.Under == null) continue;
                SnowballForm bottom = middle.Under;
                if (!bottom.OnGround || head.Held || middle.Held || bottom.Held) continue;

                if (bottom.R < 20f) continue;                  // низ: средний или большой
                if (middle.R < 13f || head.R < 13f) continue;  // остальные: любые, кроме мелких

                MonitorZone z = ZoneAt(bottom.X, bottom.Y);
                if (z == null) continue;

                StandingSnowman man = new StandingSnowman();
                man.X = bottom.X;
                // размер снеговика зависит от комков, из которых его слепили
                man.HeightPx = Math.Max(90f, Math.Min(420f, (bottom.R + middle.R + head.R) * 2f)) * _settings.SnowmanSize / 100f;
                man.Alpha = 1f;
                z.Snowmen.Add(man);
                Appear(z, man);

                RemoveBall(_balls.IndexOf(head));
                RemoveBall(_balls.IndexOf(middle));
                RemoveBall(_balls.IndexOf(bottom));
                return; // список изменился, остальное в следующем кадре
            }
        }

        private void UpdateSnowmanGrips()
        {
            // убираем ручки снеговиков, которых уже нет
            for (int i = _grips.Count - 1; i >= 0; i--)
            {
                SnowmanGrip old = _grips[i];
                if (_melting || !_zones.Contains(old.Zone) || !old.Zone.Snowmen.Contains(old.Man))
                {
                    _grips.RemoveAt(i);
                    old.Close();
                    old.Dispose();
                }
            }
            if (_melting) return;

            foreach (MonitorZone z in _zones)
                foreach (StandingSnowman man in z.Snowmen)
                    if (!_grips.Exists(delegate(SnowmanGrip g) { return g.Man == man; }))
                    {
                        SnowmanGrip grip = new SnowmanGrip();
                        grip.Man = man;
                        grip.Zone = z;
                        _grips.Add(grip);
                        grip.Show();
                    }

            for (int i = _grips.Count - 1; i >= 0; i--)
            {
                SnowmanGrip grip = _grips[i];
                StandingSnowman man = grip.Man;
                MonitorZone z = grip.Zone;

                float arm = man.HeightPx * 0.75f; // от основания до места хвата
                float groundTop = z.TaskbarRect.Top;

                if (man.Held)
                {
                    Point p = Cursor.Position;
                    float dx = p.X - man.LastX, dy = p.Y - man.LastY;
                    man.LastX = p.X;
                    man.LastY = p.Y;
                    man.Vx = man.Vx * 0.5f + dx * 0.5f;
                    man.Vy = man.Vy * 0.5f + dy * 0.5f;

                    if (!man.Torn)
                    {
                        // маятник: рука только толкает его, а назад тянет «гравитация»
                        man.Omega = (man.Omega + dx * 0.0014f - (float)Math.Sin(man.Angle) * 0.011f) * 0.988f;
                        man.Angle += man.Omega;
                        if (Math.Abs(man.Angle) > MaxSwing)
                        {
                            man.Angle = Math.Sign(man.Angle) * MaxSwing;
                            man.Omega *= -0.4f;
                        }

                        // оторвать можно только сильным рывком
                        bool pullUp = man.GrabY - p.Y > 70f && -dy > 35f;
                        bool yank = Math.Sqrt(dx * dx + dy * dy) > 90f;
                        if (pullUp || yank)
                        {
                            man.Torn = true;
                            man.Angle = 0f;
                            man.Omega = 0f;
                            dx = dy = 0f;
                        }
                        man.PrevDx = dx;
                        man.PrevDy = dy;
                    }

                    if (man.Torn)
                    {
                        // настоящий маятник: точка подвеса под курсором, качается от её ускорения
                        float len = Math.Max(60f, man.HeightPx * 0.45f);
                        float ax = dx - man.PrevDx, ay = dy - man.PrevDy;
                        man.PrevDx = dx;
                        man.PrevDy = dy;
                        float sin = (float)Math.Sin(man.Angle), cos = (float)Math.Cos(man.Angle);
                        float g = Math.Max(0f, 0.8f + Math.Max(-20f, Math.Min(20f, ay)) * 0.3f);
                        man.Omega += (-g * sin + Math.Max(-40f, Math.Min(40f, ax)) * cos * 0.6f) / len;
                        man.Omega *= 0.99f;
                        man.Angle += man.Omega;
                        if (Math.Abs(man.Angle) > MaxSwing)
                        {
                            man.Angle = Math.Sign(man.Angle) * MaxSwing;
                            man.Omega *= -0.4f;
                        }
                        man.PivotX = p.X;
                        float lowest = arm * (float)Math.Cos(man.Angle) + EdgeDrop(man);
                        man.PivotY = Math.Min(p.Y, groundTop - lowest);
                        man.X = Math.Max(z.Bounds.Left, Math.Min(z.Bounds.Right, (float)p.X));
                        man.Lift = Math.Max(0f, groundTop - (man.PivotY + arm));
                    }
                }
                else if (man.Torn)
                {
                    // отпустили оторванного: бросок разбивает, иначе встаёт на панель
                    if (Math.Sqrt(man.Vx * man.Vx + man.Vy * man.Vy) > BreakSpeed) { BreakSnowman(grip); continue; }
                    man.Torn = false;
                    man.Lift = 0f;
                    man.Vx = man.Vy = 0f;
                }
                else
                {
                    // качается сам, пока не успокоится
                    man.Omega = (man.Omega - (float)Math.Sin(man.Angle) * 0.011f) * 0.988f;
                    man.Angle += man.Omega;
                }

                float headX = man.Torn ? man.PivotX : man.X + (float)Math.Sin(man.Angle) * arm;
                float headY = man.Torn ? man.PivotY : groundTop - (float)Math.Cos(man.Angle) * arm;
                int w = (int)(man.HeightPx * 0.5f);
                Rectangle area = new Rectangle((int)(headX - w / 2f), (int)(headY - w / 2f), w, w);
                if (grip.Bounds != area) grip.Bounds = area;
            }
        }

        private void BreakSnowman(SnowmanGrip grip)
        {
            StandingSnowman man = grip.Man;
            float ground = grip.Zone.TaskbarRect.Top - man.Lift;
            float[] size = { 0.20f, 0.16f, 0.12f };   // нижний, средний, голова
            float[] height = { 0.20f, 0.56f, 0.84f };
            for (int i = 0; i < 3; i++)
            {
                float r = Math.Max(10f, Math.Min(80f, man.HeightPx * size[i]));
                if (_balls.Count >= MaxBalls) RemoveBall(0);
                SpawnBall(man.X + (i - 1) * 25f, ground - man.HeightPx * height[i], r);
                SnowballForm b = _balls[_balls.Count - 1];
                b.Vx = man.Vx * 0.4f + (i - 1) * 4f;
                b.Vy = -10f - i * 2f; // подлетают вверх, чтобы их можно было поймать
            }

            grip.Zone.Snowmen.Remove(man);
            _grips.Remove(grip);
            grip.Close();
            grip.Dispose();
        }

        // где лежал бы комок на этом окне; false, если под ним нет открытого края
        private bool WindowSurface(WindowSnow w, float x, float r, out float y)
        {
            y = 0f;
            if (!w.Active || x < w.Rect.Left || x >= w.Rect.Right) return false;
            int bin = Math.Min(w.Heights.Length - 1, (int)((x - w.Rect.Left) / WindowStep));
            if (!w.Visible[bin]) return false;
            y = w.Rect.Top - w.Heights[bin] * 0.5f - r;
            return true;
        }

        // где лежал бы комок на панели задач
        private float GroundSurface(MonitorZone z, float x, float r)
        {
            float h = 0f;
            int bin = (int)((x - z.TaskbarRect.Left) / DriftStep);
            if (bin >= 0 && bin < z.Heights.Length) h = z.Heights[bin];
            return z.TaskbarRect.Top - h * 0.5f - r;
        }

        // брошенный комок попал в снеговика: оба рассыпаются
        private bool HitSnowman(int index)
        {
            SnowballForm b = _balls[index];
            if (Math.Sqrt(b.Vx * b.Vx + b.Vy * b.Vy) < 9f) return false; // медленный не разбивает

            foreach (SnowmanGrip grip in _grips)
            {
                StandingSnowman man = grip.Man;
                float ground = grip.Zone.TaskbarRect.Top - man.Lift;
                if (man.Held || Math.Abs(b.X - man.X) > man.HeightPx * 0.25f + b.R
                    || b.Y + b.R < ground - man.HeightPx || b.Y - b.R > ground) continue;

                Burst(b.X, b.Y, b.R);
                man.Vx = b.Vx;
                RemoveBall(index);
                BreakSnowman(grip);
                return true;
            }
            return false;
        }

        // комок разваливается: снежная пыль и небольшой горбик (меньше самого комка)
        private void Collapse(int index)
        {
            SnowballForm b = _balls[index];
            for (int i = 0; i < 70 && _clumps.Count < 600; i++)
            {
                double angle = _rng.NextDouble() * Math.PI * 2.0;
                double dist = Math.Sqrt(_rng.NextDouble()) * b.R;
                Clump c = new Clump();
                c.X = b.X + (float)(Math.Cos(angle) * dist);
                c.Y = b.Y + (float)(Math.Sin(angle) * dist);
                c.Vx = (float)(Math.Cos(angle) * 2.5);
                c.Vy = -(float)(_rng.NextDouble() * 2.0);
                c.R = 2f + (float)_rng.NextDouble() * 4f;
                c.MaxFall = 3f + (float)_rng.NextDouble() * 3f;
                _clumps.Add(c);
            }

            // горбик только если комок развалился прямо на панели задач
            MonitorZone z = ZoneAt(b.X, b.Y);
            if (z != null && b.Y + b.R >= z.TaskbarRect.Top - MaxPileSnow)
                AddPile(z, b.X, 24f);

            RemoveBall(index);
        }

        private void UpdateBall(int index)
        {
            SnowballForm b = _balls[index];
            float surface;
            WindowSnow w;

            if (b.R >= MaxBallRadius)
            {
                Collapse(index);
                return;
            }

            if (b.Held)
            {
                PointF t = b.Target;
                float tx = t.X, ty = t.Y;

                // катаем комок по снегу на окне: он растёт и собирает снег
                foreach (WindowSnow win in _windows.Values)
                {
                    if (!WindowSurface(win, tx, b.R, out surface) || ty < surface - 6f || ty > surface + b.R * 2f) continue;
                    ty = surface;
                    int bin = Math.Min(win.Heights.Length - 1, (int)((tx - win.Rect.Left) / WindowStep));
                    float moved = Math.Abs(tx - b.X);
                    if (moved > 0.5f && win.Heights[bin] > 1f)
                    {
                        b.R = Math.Min(MaxBallRadius, b.R + moved * 0.015f);
                        win.Heights[bin] = Math.Max(0f, win.Heights[bin] - moved);
                    }
                    break;
                }

                // то же самое на панели задач
                MonitorZone ground = ZoneAt(tx, ty);
                if (ground != null)
                {
                    float floor = GroundSurface(ground, tx, b.R);
                    if (ty >= floor - 6f)
                    {
                        ty = floor;
                        int bin = (int)((tx - ground.TaskbarRect.Left) / DriftStep);
                        float moved = Math.Abs(tx - b.X);
                        if (bin >= 0 && bin < ground.Heights.Length && moved > 0.5f && ground.Heights[bin] > 1f)
                        {
                            b.R = Math.Min(MaxBallRadius, b.R + moved * 0.015f);
                            ground.Heights[bin] = Math.Max(0f, ground.Heights[bin] - moved * 0.5f);
                        }
                    }
                }

                b.Vx = Math.Max(-30f, Math.Min(30f, b.Vx * 0.5f + (tx - b.X) * 0.5f));
                b.Vy = Math.Max(-30f, Math.Min(30f, b.Vy * 0.5f + (ty - b.Y) * 0.5f));
                b.X = tx;
                b.Y = ty;
            }
            else if (b.Under != null)
            {
                SnowballForm u = b.Under;
                if (u.Held || u.IsDisposed) b.Under = null;
                else
                {
                    float sum = u.R + b.R;
                    b.X = u.X + b.UnderDx;
                    b.Y = u.Y - (float)Math.Sqrt(Math.Max(0f, sum * sum - b.UnderDx * b.UnderDx)) + 3f;
                }
            }
            else if (b.OnWindow != IntPtr.Zero)
            {
                if (_windows.TryGetValue(b.OnWindow, out w) && WindowSurface(w, w.Rect.Left + b.WindowOffset, b.R, out surface))
                {
                    b.X = w.Rect.Left + b.WindowOffset;
                    b.Y = surface;
                }
                else b.OnWindow = IntPtr.Zero; // окно закрыли, свернули или перекрыли
            }
            else if (b.OnGround)
            {
                MonitorZone ground = ZoneAt(b.X, b.Y);
                if (ground == null) { RemoveBall(index); return; }
                b.Y = GroundSurface(ground, b.X, b.R);
            }
            else
            {
                float oldY = b.Y;
                b.Vy = Math.Min(24f, b.Vy + 0.8f);
                b.Vx *= 0.99f;
                b.X += b.Vx;
                b.Y += b.Vy;

                if (HitSnowman(index)) return;

                if (b.Vy > 0)
                {
                    // на другой комок
                    foreach (SnowballForm u in _balls)
                    {
                        if (u == b || u.Held || u.Y <= oldY) continue;
                        float dx = b.X - u.X, dy = b.Y - u.Y, sum = u.R + b.R;
                        if (dx * dx + dy * dy > sum * sum) continue;
                        if (Math.Abs(dx) < sum * 0.7f && (u.Under != null || u.OnWindow != IntPtr.Zero || u.OnGround))
                        {
                            b.Under = u;
                            b.UnderDx = dx;
                            b.Vx = b.Vy = 0f;
                        }
                        else b.Vx += dx >= 0 ? 1.5f : -1.5f;
                        break;
                    }

                    // на окно
                    if (b.Under == null)
                        foreach (WindowSnow win in _windows.Values)
                            if (WindowSurface(win, b.X, b.R, out surface) && oldY <= surface + 8f && b.Y >= surface)
                            {
                                b.OnWindow = win.Handle;
                                b.WindowOffset = b.X - win.Rect.Left;
                                b.Y = surface;
                                b.Vx = b.Vy = 0f;
                                break;
                            }
                }

                // на панель задач: быстрый комок разбивается, аккуратно положенный остаётся
                MonitorZone z = ZoneAt(b.X, b.Y);
                if (z == null) { RemoveBall(index); return; }
                if (b.OnWindow == IntPtr.Zero && b.Under == null && b.Y >= GroundSurface(z, b.X, b.R))
                {
                    if (Math.Sqrt(b.Vx * b.Vx + b.Vy * b.Vy) > BreakSpeed)
                    {
                        AddPile(z, b.X, b.R);
                        Burst(b.X, z.TaskbarRect.Top, b.R);
                        RemoveBall(index);
                        return;
                    }
                    b.OnGround = true;
                    b.Y = GroundSurface(z, b.X, b.R);
                    b.Vx = b.Vy = 0f;
                }
            }

            b.Render();
        }

        private void DrawWindowSnow(Graphics g)
        {
            foreach (WindowSnow w in _windows.Values)
            {
                if (!w.Active) continue;
                float baseY = w.Rect.Top - Top + 1f;
                float left = w.Rect.Left - Left;
                int n = w.Heights.Length;
                int b = 0;
                while (b < n)
                {
                    if (!w.Visible[b] || w.Heights[b] < 0.5f) { b++; continue; }
                    List<PointF> crest = new List<PointF>();
                    crest.Add(new PointF(left + b * WindowStep, baseY));
                    for (; b < n && w.Visible[b] && w.Heights[b] >= 0.5f; b++)
                    {
                        float prev = b > 0 ? w.Heights[b - 1] : 0f;
                        float next = b < n - 1 ? w.Heights[b + 1] : 0f;
                        crest.Add(new PointF(left + (b + 0.5f) * WindowStep, baseY - (prev + w.Heights[b] * 2f + next) * 0.25f));
                    }
                    crest.Add(new PointF(left + b * WindowStep, baseY));
                    DrawMound(g, crest.ToArray());
                }
            }

            foreach (Clump c in _clumps)
            {
                Bitmap dot = GetDot(c.R);
                g.DrawImageUnscaled(dot, (int)(c.X - Left) - dot.Width / 2, (int)(c.Y - Top) - dot.Height / 2);
            }
        }

        private readonly Bitmap[] _dots = new Bitmap[10];

        private Bitmap GetDot(float radius)
        {
            int r = Math.Max(1, Math.Min(_dots.Length - 1, (int)Math.Round(radius)));
            if (_dots[r] == null)
            {
                _dots[r] = new Bitmap(r * 2 + 2, r * 2 + 2, PixelFormat.Format32bppPArgb);
                using (Graphics g = Graphics.FromImage(_dots[r]))
                using (SolidBrush white = new SolidBrush(Shade(240, 1f)))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillEllipse(white, 1, 1, r * 2, r * 2);
                }
            }
            return _dots[r];
        }
    }
}

namespace SnowDesktopApp
{
    // Настройки снега, сохраняются в settings.txt рядом с программой
    internal sealed class SnowSettings
    {
        public static Color SnowColor = Color.White; // общий цвет для всего снега

        public int SnowmanSize = 100;   // проценты
        public int FlakeStyle = 0;      // 0 классика, 1 точки, 2 звёзды, 3 кристаллы
        public bool Blizzard = false;
        public int TaskbarMax = 46;
        public int WindowMax = 24;

        private static string FilePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.txt"); }
        }

        public void Reset()
        {
            SnowColor = Color.White;
            SnowmanSize = 100; FlakeStyle = 0; Blizzard = false; TaskbarMax = 46; WindowMax = 24;
            Lang.Russian = false;
        }

        public void Save()
        {
            try
            {
                File.WriteAllLines(FilePath, new string[] {
                    SnowColor.ToArgb().ToString(), SnowmanSize.ToString(), FlakeStyle.ToString(),
                    Blizzard.ToString(), TaskbarMax.ToString(), WindowMax.ToString(), Lang.Russian.ToString() });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                string[] s = File.ReadAllLines(FilePath);
                SnowColor = Color.FromArgb(int.Parse(s[0]));
                SnowmanSize = Math.Max(60, Math.Min(200, int.Parse(s[1])));
                FlakeStyle = Math.Max(0, Math.Min(3, int.Parse(s[2])));
                Blizzard = bool.Parse(s[3]);
                TaskbarMax = Math.Max(20, Math.Min(120, int.Parse(s[4])));
                WindowMax = Math.Max(8, Math.Min(60, int.Parse(s[5])));
                Lang.Russian = s.Length > 6 && bool.Parse(s[6]);
            }
            catch (Exception) { Reset(); } // повреждённый файл: берём стандартные
        }
    }

    // перевод: по английскому тексту находим русский
    internal static class Lang
    {
        public static bool Russian = false;

        private static readonly Dictionary<string, string> Ru = new Dictionary<string, string>
        {
            { "SnowMan (Random)", "Снеговик (случайный)" },
            { "Clean Hint", "Напоминание об уборке" },
            { "Snowball", "Снежный комок" },
            { "Shake Off Windows", "Стряхнуть снег с окон" },
            { "Snow Density:", "Плотность снега:" },
            { "More Settings...", "Другие настройки..." },
            { "Exit", "Выход" },
            { "Time to clean the snow!", "Пора убрать снег!" },
            { "Right-click the Clean button to open the context menu with additional settings.", "Нажмите правой кнопкой на Clean, чтобы открыть меню с настройками." },
            { "Snow settings", "Настройки снега" },
            { "Snow color", "Цвет снега" },
            { "Other color…", "Другой цвет…" },
            { "Snowflakes", "Снежинки" },
            { "Classic", "Классика" },
            { "Dots", "Точки" },
            { "Stars", "Звёзды" },
            { "Crystals", "Кристаллы" },
            { "Blizzard (heavy snowfall)", "Метель (сильный снегопад)" },
            { "Snowman size", "Размер снеговика" },
            { "Max snow on taskbar", "Максимум снега на панели задач" },
            { "Max snow on windows", "Максимум снега на окнах" },
            { "Reset", "Сбросить" },
            { "Done", "Готово" },
        };

        public static string T(string english)
        {
            string result;
            return Russian && Ru.TryGetValue(english, out result) ? result : english;
        }
    }

    internal static class Ui
    {
        public static readonly Color Back = Color.FromArgb(32, 33, 36);
        public static readonly Color Field = Color.FromArgb(52, 54, 58);
        public static readonly Color Text = Color.FromArgb(232, 234, 237);
        public static readonly Color Muted = Color.FromArgb(154, 160, 166);
        public static readonly Color Accent = Color.FromArgb(92, 157, 230);
    }

    internal sealed class FlatSlider : Control
    {
        private readonly int _min, _max;
        private int _value;
        public event EventHandler ValueChanged;

        public FlatSlider(int min, int max, int value)
        {
            _min = min; _max = max; _value = value;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
        }

        public int Value
        {
            get { return _value; }
            set
            {
                int v = Math.Max(_min, Math.Min(_max, value));
                if (v == _value) return;
                _value = v;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        private void FromMouse(int x) { Value = _min + (int)Math.Round((x - 8f) / Math.Max(1, Width - 16) * (_max - _min)); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) FromMouse(e.X); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (e.Button == MouseButtons.Left) FromMouse(e.X); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float x = 8f + (Width - 16f) * (_value - _min) / (_max - _min);
            float y = Height / 2f;
            using (SolidBrush track = new SolidBrush(Ui.Field))
            using (SolidBrush fill = new SolidBrush(Ui.Accent))
            using (SolidBrush knob = new SolidBrush(Ui.Text))
            {
                g.FillRectangle(track, 8f, y - 2f, Width - 16f, 4f);
                g.FillRectangle(fill, 8f, y - 2f, x - 8f, 4f);
                g.FillEllipse(knob, x - 7f, y - 7f, 14f, 14f);
            }
        }
    }

    // большая палитра: ряд серых и 9 оттенков каждого из 24 цветов
    internal sealed class PalettePanel : Control
    {
        public const int Cols = 24, Rows = 10, Cell = 15;
        public event EventHandler Picked;
        public Color Selected;

        public PalettePanel()
        {
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            Size = new Size(Cols * Cell, Rows * Cell);
        }

        private static Color At(int col, int row)
        {
            if (row == 0)
            {
                int v = 255 - col * 255 / (Cols - 1);
                return Color.FromArgb(v, v, v);
            }
            double light = 0.93 - (row - 1) * 0.095;
            double h = col / (double)Cols;
            double q = light < 0.5 ? light * 1.9 : light + 0.9 - light * 0.9;
            double p = 2 * light - q;
            return Color.FromArgb(Channel(p, q, h + 1.0 / 3), Channel(p, q, h), Channel(p, q, h - 1.0 / 3));
        }

        private static int Channel(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            double v = t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
            return (int)Math.Round(Math.Max(0, Math.Min(1, v)) * 255);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            for (int r = 0; r < Rows; r++)
                for (int c = 0; c < Cols; c++)
                {
                    Color color = At(c, r);
                    using (SolidBrush b = new SolidBrush(color))
                        e.Graphics.FillRectangle(b, c * Cell, r * Cell, Cell - 1, Cell - 1);
                    if (color.ToArgb() == Selected.ToArgb())
                        using (Pen mark = new Pen(Ui.Accent, 2f))
                            e.Graphics.DrawRectangle(mark, c * Cell + 1, r * Cell + 1, Cell - 3, Cell - 3);
                }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int c = e.X / Cell, r = e.Y / Cell;
            if (c < 0 || c >= Cols || r < 0 || r >= Rows) return;
            Selected = At(c, r);
            Invalidate();
            if (Picked != null) Picked(this, EventArgs.Empty);
        }
    }

    internal sealed class SettingsForm : Form
    {
        private readonly SnowSettings _s;
        private readonly Action _apply;
        private int _y = 18;
        private const int Pad = 22;
        private const int Inner = PalettePanel.Cols * PalettePanel.Cell;

        public SettingsForm(SnowSettings settings, Action apply)
        {
            _s = settings;
            _apply = apply;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Ui.Back;
            ForeColor = Ui.Text;
            Font = new Font("Segoe UI", 9f);
            Build();
        }

        public bool Russian;

        public void Build()
        {
            Russian = Lang.Russian;
            Text = Lang.T("Snow settings");
            Controls.Clear();
            _y = 18;

            Title(Lang.T("Snow color"));
            PalettePanel palette = new PalettePanel();
            palette.Selected = SnowSettings.SnowColor;
            palette.Location = new Point(Pad, _y);
            palette.Picked += delegate { SnowSettings.SnowColor = palette.Selected; _apply(); };
            Controls.Add(palette);
            _y += palette.Height + 8;

            Button more = MakeButton(Lang.T("Other color…"), Pad, 120);
            more.Click += delegate
            {
                using (ColorDialog d = new ColorDialog())
                {
                    d.FullOpen = true;
                    d.Color = SnowSettings.SnowColor;
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    SnowSettings.SnowColor = d.Color;
                    palette.Selected = d.Color;
                    palette.Invalidate();
                    _apply();
                }
            };
            _y += 44;

            Title(Lang.T("Snowflakes"));
            string[] names = { "Classic", "Dots", "Stars", "Crystals" };
            Button[] styles = new Button[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                styles[i] = MakeButton(Lang.T(names[i]), Pad + i * (Inner / 4), Inner / 4 - 4);
                styles[i].Click += delegate
                {
                    _s.FlakeStyle = index;
                    for (int k = 0; k < styles.Length; k++) styles[k].BackColor = k == index ? Ui.Accent : Ui.Field;
                    _apply();
                };
                styles[i].BackColor = i == _s.FlakeStyle ? Ui.Accent : Ui.Field;
            }
            _y += 44;

            CheckBox storm = new CheckBox();
            storm.Text = Lang.T("Blizzard (heavy snowfall)");
            storm.Checked = _s.Blizzard;
            storm.AutoSize = true;
            storm.Location = new Point(Pad, _y);
            storm.CheckedChanged += delegate { _s.Blizzard = storm.Checked; _apply(); };
            Controls.Add(storm);
            _y += 36;

            Slider(Lang.T("Snowman size"), 60, 200, _s.SnowmanSize, "%", delegate(int v) { _s.SnowmanSize = v; });
            Slider(Lang.T("Max snow on taskbar"), 20, 120, _s.TaskbarMax, " px", delegate(int v) { _s.TaskbarMax = v; });
            Slider(Lang.T("Max snow on windows"), 8, 60, _s.WindowMax, " px", delegate(int v) { _s.WindowMax = v; });

            Button reset = MakeButton(Lang.T("Reset"), Pad, 90);
            reset.Click += delegate
            {
                _s.Reset();
                _apply();
                BeginInvoke((Action)Build);
            };
            Button close = MakeButton(Lang.T("Done"), Pad + Inner - 90, 90);
            close.BackColor = Ui.Accent;
            close.Click += delegate { Close(); };
            _y += 50;

            ClientSize = new Size(Inner + Pad * 2, _y);
        }

        private void Title(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.ForeColor = Ui.Muted;
            l.AutoSize = true;
            l.Location = new Point(Pad - 3, _y);
            Controls.Add(l);
            _y += 24;
        }

        private Button MakeButton(string text, int x, int width)
        {
            Button b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = Ui.Field;
            b.ForeColor = Ui.Text;
            b.Cursor = Cursors.Hand;
            b.SetBounds(x, _y, width, 30);
            Controls.Add(b);
            return b;
        }

        private void Slider(string name, int min, int max, int value, string unit, Action<int> set)
        {
            Label l = new Label();
            l.Text = name;
            l.ForeColor = Ui.Muted;
            l.AutoSize = true;
            l.Location = new Point(Pad - 3, _y);
            Label number = new Label();
            number.Text = value + unit;
            number.TextAlign = ContentAlignment.TopRight;
            number.SetBounds(Pad + Inner - 70, _y, 70, 18);
            FlatSlider slider = new FlatSlider(min, max, value);
            slider.SetBounds(Pad - 8, _y + 22, Inner + 16, 22);
            slider.ValueChanged += delegate { number.Text = slider.Value + unit; set(slider.Value); _apply(); };
            Controls.Add(number);
            Controls.Add(l);
            Controls.Add(slider);
            _y += 56;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _s.Save();
            base.OnFormClosed(e);
        }
    }

    public partial class OverlayForm
    {
        private const int BlizzardFlakes = 450;
        private readonly SnowSettings _settings = new SnowSettings();
        private SettingsForm _settingsForm;
        private int _appliedSnowmanSize = 100;
        private Color _appliedColor = Color.White;

        private void ApplyLanguage()
        {
            foreach (ToolStripItem item in _menu.Items)
            {
                if (string.IsNullOrEmpty(item.Text)) continue;
                if (item.Tag == null) item.Tag = item.Text; // запоминаем английское название
                item.Text = Lang.T((string)item.Tag);
            }
            if (_settingsForm != null && !_settingsForm.IsDisposed && _settingsForm.Russian != Lang.Russian)
                _settingsForm.BeginInvoke((Action)_settingsForm.Build);
        }

        private void OpenSettings()
        {
            if (_settingsForm == null || _settingsForm.IsDisposed)
                _settingsForm = new SettingsForm(_settings, ApplySettings);
            _settingsForm.Show();
            _settingsForm.Activate();
        }

        private void ApplySettings()
        {
            // максимум снега: перестраиваем горбики и срезаем лишнее
            if (MaxTaskbarSnow != _settings.TaskbarMax)
            {
                MaxTaskbarSnow = _settings.TaskbarMax;
                foreach (MonitorZone z in _zones)
                {
                    BuildMounds(z);
                    for (int i = 0; i < z.Heights.Length; i++) z.Heights[i] = Math.Min(z.Heights[i], z.Caps[i]);
                }
            }
            if (MaxWindowSnow != _settings.WindowMax)
            {
                MaxWindowSnow = _settings.WindowMax;
                foreach (WindowSnow w in _windows.Values)
                    for (int i = 0; i < w.Heights.Length; i++) w.Heights[i] = Math.Min(w.Heights[i], MaxWindowSnow);
            }

            if (_appliedSnowmanSize != _settings.SnowmanSize)
            {
                foreach (MonitorZone z in _zones)
                    foreach (StandingSnowman man in z.Snowmen)
                        man.HeightPx = man.HeightPx * _settings.SnowmanSize / _appliedSnowmanSize;
                _appliedSnowmanSize = _settings.SnowmanSize;
            }

            if (_appliedColor != SnowSettings.SnowColor)
            {
                _appliedColor = SnowSettings.SnowColor;
                for (int i = 0; i < _dots.Length; i++)
                    if (_dots[i] != null) { _dots[i].Dispose(); _dots[i] = null; }
                foreach (SnowballForm b in _balls) b.Repaint();
            }

            InitFlakes(_density); // метель добавляет или убирает снежинки
            ApplyLanguage();
        }

        private static Color Shade(int alpha, float k)
        {
            Color c = SnowSettings.SnowColor;
            return Color.FromArgb(alpha, (int)(c.R * k), (int)(c.G * k), (int)(c.B * k));
        }

        private void DrawFlake(Graphics g, Pen pen, Flake f)
        {
            float cx = f.X - Left, cy = f.Y - Top, r = f.Size;
            if (_settings.FlakeStyle == 1)
            {
                DrawDot(g, cx, cy, r * 0.55f);
            }
            else if (_settings.FlakeStyle == 2)
            {
                for (int k = 0; k < 4; k++)
                {
                    double a = k * Math.PI / 4.0 + f.Angle;
                    float len = k % 2 == 0 ? r : r * 0.5f; // длинные и короткие лучи
                    float dx = (float)Math.Cos(a) * len, dy = (float)Math.Sin(a) * len;
                    g.DrawLine(pen, cx - dx, cy - dy, cx + dx, cy + dy);
                }
            }
            else if (_settings.FlakeStyle == 3)
            {
                PointF[] hex = new PointF[6];
                for (int k = 0; k < 6; k++)
                {
                    double a = k * Math.PI / 3.0 + f.Angle;
                    float cos = (float)Math.Cos(a), sin = (float)Math.Sin(a);
                    hex[k] = new PointF(cx + cos * r * 0.55f, cy + sin * r * 0.55f);
                    g.DrawLine(pen, cx, cy, cx + cos * r, cy + sin * r);
                }
                g.DrawPolygon(pen, hex);
            }
            else DrawVectorSnowflake(g, pen, f);
        }

        private void DrawDot(Graphics g, float x, float y, float radius)
        {
            Bitmap dot = GetDot(radius);
            g.DrawImageUnscaled(dot, (int)x - dot.Width / 2, (int)y - dot.Height / 2);
        }
    }
}