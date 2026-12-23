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
        private byte[] _zeroBuffer;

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

        public void Clear()
        {
            if (Bits == IntPtr.Zero) return;
            int bytes = Width * Height * 4;
            if (_zeroBuffer == null || _zeroBuffer.Length != bytes)
                _zeroBuffer = new byte[bytes];
            Marshal.Copy(_zeroBuffer, 0, Bits, bytes);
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

    public class OverlayForm : Form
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
        private const float MaxTaskbarSnow = 34f;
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

            LoadSnowmanSprite();
            InitMenu();
            RebuildZones();
            InitFlakes(_density);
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
            man.HeightPx = Math.Max(110f, z.TaskbarRect.Height * 3.2f);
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
        }

        private void InitFlakes(int count)
        {
            _density = Math.Max(0, count);
            if (_flakes.Count > _density)
                _flakes.RemoveRange(_density, _flakes.Count - _density);
            while (_flakes.Count < _density)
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
                    f.Y += f.SpeedY;
                    f.X += (float)Math.Sin(f.Phase) * f.Drift;
                    if (f.X < z.Bounds.Left) f.X += z.Bounds.Width;
                    if (f.X >= z.Bounds.Right) f.X -= z.Bounds.Width;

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
                            f = CreateFlake(false);
                        }
                    }

                    if (f.Y > z.Bounds.Bottom + 16) f = CreateFlake(false);
                    _flakes[i] = f;
                }
            }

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
                    using (Pen snowPen = new Pen(Color.FromArgb(alphaByte, 255, 255, 255), 1.1f))
                    {
                        for (int i = 0; i < _flakes.Count; i++)
                            DrawVectorSnowflake(g, snowPen, _flakes[i]);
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
                        DrawCleanHint(g, z, "Time to clean the snow!");
                }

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
                    Color.FromArgb(245, 255, 255, 255),
                    Color.FromArgb(170, 198, 224, 245)))
                {
                    g.FillPath(grad, path);
                }

                using (Pen rim = new Pen(Color.FromArgb(230, 255, 255, 255), 1.2f))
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
            const string text = "Right-click the Clean button to open the context menu with additional settings.";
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
            float groundY = z.TaskbarRect.Top - Top + 1f;
            float cx = man.X - Left;

            if (_snowmanSprite != null)
            {
                float h = man.HeightPx;
                float w = h * ((float)_snowmanSprite.Width / Math.Max(1, _snowmanSprite.Height));
                GraphicsState st = g.Save();
                g.TranslateTransform(cx, groundY);
                if (man.FlipHorizontal) g.ScaleTransform(-1f, 1f);
                g.DrawImage(_snowmanSprite, new Rectangle((int)(-w / 2f), (int)(-h), (int)w, (int)h));
                g.Restore(st);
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
}
