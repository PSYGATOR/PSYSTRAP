using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.InteropServices;

using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace Bloxstrap.Integrations.Shaders
{
    /// <summary>
    /// PSYstrap shaders. Windows hands us a copy of the Roblox window (the same way OBS records one), a look is drawn on
    /// it, and the result goes in a window of ours right above Roblox that lets every click through. Nothing is loaded
    /// into Roblox and nothing of it is changed. Everything happens on its own thread.
    /// </summary>
    public sealed unsafe class ShaderOverlay : IDisposable
    {
        private const string LOG_IDENT = "ShaderOverlay";

        private const long FastInterval = 10_000;   // 1 ms: every frame Windows shows
        private const long SlowInterval = 330_000;  // about 30 a second, for when Roblox isn't in front

        private readonly IntPtr _roblox;
        private readonly Thread _thread;
        private readonly AutoResetEvent _wake = new(false);
        private volatile ShaderLook _look;
        private volatile bool _stop, _slow, _hideFromCapture, _makeFrames;
        private readonly bool _stretch;
        private volatile float _robloxRate;
        private volatile FrameStats _stats = new(0, 0, 0, false, 0);

        /// <summary>It can't run on this PC, or kept breaking. Raised on the shader thread.</summary>
        public event Action<string>? Failed;

        /// <summary>Is this version of Windows able to do it at all?</summary>
        public static bool Supported
        {
            get
            {
                try { return Environment.OSVersion.Version.Build >= 19041 && GraphicsCaptureSession.IsSupported(); }
                catch { return false; }
            }
        }

        public ShaderLook Look
        {
            get => _look;
            set { _look = value; _wake.Set(); }
        }

        /// <summary>Draws less often. For when nobody's really looking at it.</summary>
        public bool Slow { get => _slow; set => _slow = value; }

        /// <summary>
        /// Leaves the shader out of screen captures, so smart macros look at the real colours.
        /// (It also disappears from screenshots and recordings meanwhile.)
        /// </summary>
        public bool HiddenFromCapture { get => _hideFromCapture; set => _hideFromCapture = value; }

        /// <summary>Draws extra frames in between the real ones, up to what the screen can show.</summary>
        public bool MakeFrames { get => _makeFrames; set { _makeFrames = value; _wake.Set(); } }

        /// <summary>Fills the whole screen with Roblox's picture, however small its window is.</summary>
        public bool Stretch => _stretch;

        /// <summary>Roblox's FPS from the counter, 0 if there's none.</summary>
        public double RobloxRate { set => _robloxRate = (float)value; }

        /// <summary>What the frame generator is doing right now.</summary>
        public FrameStats Frames => _stats;

        /// <param name="Real">Frames a second Roblox gets on the screen.</param>
        /// <param name="Shown">Frames a second you see, with the made ones.</param>
        /// <param name="Screen">The most your screen can show.</param>
        /// <param name="Working">False when there's nothing to add.</param>
        /// <param name="Before">Frames a second Roblox made right before it started, 0 if nobody knows.</param>
        public record FrameStats(double Real, double Shown, double Screen, bool Working, double Before);

        public ShaderOverlay(IntPtr robloxWindow, ShaderLook look, bool makeFrames, bool stretch)
        {
            _stretch = stretch;
            _roblox = robloxWindow;
            _look = look;
            _makeFrames = makeFrames;
            _thread = new Thread(Run) { IsBackground = true, Name = "PSYstrap shaders", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        private void Run()
        {
            for (int attempt = 1; !_stop; attempt++)
            {
                var ran = Stopwatch.StartNew();

                try
                {
                    using var session = new Session(this);
                    session.Loop();
                    return;
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine(LOG_IDENT, $"Stopped (attempt {attempt})");
                    App.Logger.WriteException(LOG_IDENT, ex);

                    if (_stop || !IsWindow(_roblox))
                        return;

                    // a driver update or a sleeping laptop takes the graphics device away: a new one usually works
                    if (ran.Elapsed > TimeSpan.FromMinutes(1))
                        attempt = 1;

                    if (attempt >= 3)
                    {
                        _stats = new FrameStats(0, 0, 0, false, 0);
                        Failed?.Invoke("Shaders don't work on this PC right now, so they're off");
                        return;
                    }

                    _wake.WaitOne(1000);
                }
            }
        }

        public void Dispose()
        {
            _stop = true;
            _wake.Set();

            if (_thread.Join(2000))
                _wake.Dispose();
        }

        /// <summary>One graphics device, capture and window. Lives completely on the shader thread.</summary>
        private sealed class Session : IDisposable
        {
            private readonly ShaderOverlay _owner;
            private readonly IntPtr _roblox;
            private readonly AutoResetEvent _wake;

            private readonly ID3D11Device _device;
            private readonly ID3D11DeviceContext _context;
            private readonly IDirect3DDevice _captureDevice;
            private readonly LookRenderer _renderer;
            private GraphicsCaptureItem _item;
            private Direct3D11CaptureFramePool _pool;
            private GraphicsCaptureSession _capture;
            private readonly IntPtr _window;
            private readonly IDXGISwapChain1 _swapChain;
            private ID3D11RenderTargetView? _target;

            private Windows.Graphics.SizeInt32 _captureSize;
            private POINT _origin;
            private int _width, _height;
            private readonly bool _skipQueue;
            private RECT _placed;
            private long _interval;
            private readonly FramePacer _pacer = new();
            private readonly ScreenClock _screen;
            private FrameGenerator? _generator;
            private double _shownUntil, _countedFrom;
            private int _made, _lastPresent;
            private bool _shown, _hidden, _maximized;
            private double _captureAgainAt, _checked;

            public Session(ShaderOverlay owner)
            {
                _owner = owner;
                _roblox = owner._roblox;
                _wake = owner._wake;

                SetThreadDpiAwarenessContext(new IntPtr(-4)); // real pixels, whatever the scaling is

                D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, new[] { FeatureLevel.Level_11_0 }, out _device!, out _context!).CheckError();

                using var dxgi = _device.QueryInterface<IDXGIDevice1>();
                dxgi.MaximumFrameLatency = 2;

                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out IntPtr captureDevice));

                try { _captureDevice = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(captureDevice); }
                finally { Marshal.Release(captureDevice); }

                _renderer = new LookRenderer(_device, _context, LoadSource("Looks"));

                bool noBorder = StartCapture();

                _maximized = IsZoomed(_roblox);
                Measure(out _origin, out _width, out _height);
                (_width, _height) = (Math.Max(_width, 8), Math.Max(_height, 8));
                _window = CreateOverlayWindow(_origin, _width, _height, owner._stretch);

                _screen = new ScreenClock(_roblox); // ours doesn't move along while it's hidden
                using var adapter = dxgi.GetAdapter();
                using var factory = adapter.GetParent<IDXGIFactory2>();

                // Windows treats a picture over the whole screen like a game and lines its frames up, which made it 25 ms late. Like
                // this it takes the newest one right away
                using (var newer = factory.QueryInterfaceOrNull<IDXGIFactory5>())
                    _skipQueue = owner._stretch && newer is not null && newer.PresentAllowTearing;

                _swapChain = factory.CreateSwapChainForHwnd(_device, _window, new SwapChainDescription1(_width, _height, Format.B8G8R8A8_UNorm)
                {
                    BufferCount = 3,
                    SwapEffect = SwapEffect.FlipDiscard,
                    BufferUsage = Usage.RenderTargetOutput,
                    AlphaMode = AlphaMode.Ignore,
                    Scaling = Scaling.Stretch,
                    Flags = Flags
                });

                App.Logger.WriteLine(LOG_IDENT, $"Started on {adapter.Description.Description.TrimEnd('\0')} at {_width}x{_height} (border {(noBorder ? "off" : "on")})");
            }

            private SwapChainFlags Flags => _skipQueue ? SwapChainFlags.AllowTearing : SwapChainFlags.None;

            [MemberNotNull(nameof(_item), nameof(_pool), nameof(_capture))]
            private bool StartCapture()
            {
                _item = CaptureItemFor(_roblox);
                _captureSize = _item.Size;
                _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_captureDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _captureSize);
                _pool.FrameArrived += OnFrameArrived;
                _capture = _pool.CreateCaptureSession(_item);
                _capture.IsCursorCaptureEnabled = false; // the real one is drawn on top anyway
                _interval = 0;
                bool noBorder = SetOption(new Guid("f2cdd966-22ae-5ea1-9596-3a289344c3be"), 0); // Windows 11: no yellow line around Roblox
                _capture.StartCapture();
                return noBorder;
            }

            private void StopCapture()
            {
                _pool.FrameArrived -= OnFrameArrived;
                _capture.Dispose();
                _pool.Dispose();
            }

            /// <summary>
            /// After Roblox goes from a normal window to a maximized one, Windows sometimes keeps giving us a picture that's a few
            /// pixels off. It doesn't tell, and only a new capture gets it right.
            /// </summary>
            private void CaptureAgainAfterMaximize()
            {
                bool maximized = IsZoomed(_roblox);

                if (maximized != _maximized)
                {
                    _maximized = maximized;
                    _captureAgainAt = Now + .5; // when the animation is over
                }

                if (_captureAgainAt == 0 || Now < _captureAgainAt || IsIconic(_roblox))
                    return;

                _captureAgainAt = 0;
                StopCapture();
                StartCapture();
            }

            private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
            {
                try { _wake.Set(); }
                catch (ObjectDisposedException) { }
            }

            public void Loop()
            {
                var clock = Stopwatch.StartNew();
                var current = ShaderLook.None;

                while (!_owner._stop && IsWindow(_roblox))
                {
                    while (PeekMessageW(out var message, IntPtr.Zero, 0, 0, 1))
                        DispatchMessageW(ref message);

                    var look = _owner._look;

                    if (look != current && look != ShaderLook.None)
                    {
                        _renderer.Prepare(look);
                        current = look;
                        App.Logger.WriteLine(LOG_IDENT, $"Look: {look}");
                    }

                    // looking where Roblox is costs a bit too, and 144 times a second is more than anyone can see
                    if (_pacer.Working && _shown && Now - _checked < .03 && _owner._makeFrames && !_owner._slow)
                    {
                        DrawInBetween(look, (float)clock.Elapsed.TotalSeconds);
                        continue;
                    }

                    _checked = Now;
                    CaptureAgainAfterMaximize();
                    ApplyOptions();
                    bool makeFrames = _owner._makeFrames && !_owner._slow;
                    bool stretch = _owner._stretch && !_owner._slow && RobloxInFront(); // it covers everything, so it has to be gone right away
                    bool visible = (stretch || !_owner._stretch && (look != ShaderLook.None || makeFrames)) && IsWindowVisible(_roblox) && !IsIconic(_roblox) && Measure(out _, out _, out _);

                    if (!visible)
                        Show(false);
                    else if (_shown)
                        StayAboveRoblox();

                    if (makeFrames && visible)
                    {
                        _screen.FindScreen();
                        _pacer.Refresh = _screen.Refresh;
                        _pacer.Counted = _owner._robloxRate;

                        if (_pacer.Working)
                        {
                            FollowRoblox();
                            DrawInBetween(look, (float)clock.Elapsed.TotalSeconds);
                            continue;
                        }
                    }

                    Report(false);
                    _shownUntil = 0;
                    _generator?.Forget();

                    if (look == ShaderLook.None && !stretch)
                        Show(false); // Roblox by itself is faster

                    bool woke = _wake.WaitOne(50);

                    if (_owner._stop)
                        return;

                    if (!woke)
                    {
                        if (visible)
                            FollowRoblox(); // it can be dragged around without drawing anything new

                        continue;
                    }

                    using var frame = LatestFrame();

                    if (frame is null || !visible || look == ShaderLook.None && !stretch)
                        continue;

                    if (Resized(frame))
                        continue;

                    Draw(frame, look, (float)clock.Elapsed.TotalSeconds);

                    if (!_shown)
                    {
                        Show(true);
                        StayAboveRoblox();
                    }
                }
            }

            /// <summary>The window has another size now, so the frames have to as well.</summary>
            private bool Resized(Direct3D11CaptureFrame frame)
            {
                if (frame.ContentSize.Width == _captureSize.Width && frame.ContentSize.Height == _captureSize.Height)
                    return false;

                _captureSize = frame.ContentSize;

                if (_captureSize.Width > 0 && _captureSize.Height > 0)
                    _pool.Recreate(_captureDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _captureSize);

                return true;
            }

            /// <summary>Skips ahead to the newest one; showing older ones would only add delay.</summary>
            private Direct3D11CaptureFrame? LatestFrame()
            {
                Direct3D11CaptureFrame? latest = null;

                while (_pool.TryGetNextFrame() is Direct3D11CaptureFrame next)
                {
                    _pacer.Add(next.SystemRelativeTime.TotalSeconds, Now);
                    latest?.Dispose();
                    latest = next;
                }

                return latest;
            }

            /// <summary>Same clock as the time of a captured frame.</summary>
            private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

            /// <summary>One screen refresh with the frame generator on.</summary>
            private void DrawInBetween(ShaderLook look, float time)
            {
                double now = _screen.Wait();

                if (_owner._stop)
                    return;

                if (_generator is null)
                    _generator = new FrameGenerator(_device, _context, LoadSource("Frames"));

                CountShown();
                double moment = Math.Min(_pacer.Moment(now), _generator.Range is (double, double) range ? range.To : 0);

                // Drawing goes first. Taking in a new frame is the slow part, and then this one would miss its turn.
                if (moment > _shownUntil && _generator.Range is not null)
                {
                    PrepareTarget();

                    if (look == ShaderLook.None)
                        _generator.Draw(moment, _target!);
                    else
                        _renderer.Draw(look, _generator.At(moment)!, _target!, _width, _height, (0, 0), (1, 1), time);

                    // one per refresh: with 0, Windows throws a frame away if the next one is there before it was shown
                    _swapChain.Present(1, PresentFlags.None).CheckError();
                    _shownUntil = moment;

                    if (!_shown)
                    {
                        Show(true);
                        StayAboveRoblox();
                    }
                }

                while (_pool.TryGetNextFrame() is Direct3D11CaptureFrame next)
                {
                    using var frame = next;

                    if (Resized(frame))
                        return;

                    var (left, top) = GameInside();
                    double shown = _pacer.Add(frame.SystemRelativeTime.TotalSeconds, Now);

                    if (left < 0 || top < 0 || left + _width > _captureSize.Width || top + _height > _captureSize.Height)
                        continue; // it's being resized right now

                    if (_pacer.AfterHang)
                        _generator.Forget();

                    using var texture = TextureOf(frame);
                    _generator.Add(texture, left, top, _width, _height, shown);
                }

                Report(true);
            }

            /// <summary>Counts what Windows says it put on the screen, not what we gave it.</summary>
            private void CountShown()
            {
                if (_swapChain.GetFrameStatistics(out var statistics).Failure)
                    return;

                int shown = statistics.PresentCount - _lastPresent;
                _lastPresent = statistics.PresentCount;

                if (shown is > 0 and < 10) // more than that: it was off for a while
                    _made += shown;
            }

            private void Report(bool working)
            {
                double now = Now, passed = now - _countedFrom;

                if (working == _owner._stats.Working && passed < .5)
                    return;

                double shown = working && _owner._stats.Working ? _made / passed : _pacer.Rate;
                _owner._stats = new FrameStats(_pacer.Rate, shown, 1 / _screen.Refresh, working, _pacer.Before);
                (_countedFrom, _made) = (now, 0);
            }

            private void PrepareTarget()
            {
                if (_target is not null)
                    return;

                using var buffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
                _target = _device.CreateRenderTargetView(buffer);
            }

            /// <summary>The capture has the title bar and edges too: where the game starts inside it.</summary>
            private (int Left, int Top) GameInside()
            {
                if (DwmGetWindowAttribute(_roblox, DWMWA_EXTENDED_FRAME_BOUNDS, out var bounds, sizeof(RECT)) != 0)
                    GetWindowRect(_roblox, out bounds);

                return (_origin.X - bounds.Left, _origin.Y - bounds.Top);
            }

            private void Draw(Direct3D11CaptureFrame frame, ShaderLook look, float time)
            {
                FollowRoblox();

                if (look == ShaderLook.None)
                {
                    Copy(frame);
                    return;
                }

                PrepareTarget();

                var (left, top) = GameInside();
                var origin = ((float)left / _captureSize.Width, (float)top / _captureSize.Height);
                var scale = ((float)_width / _captureSize.Width, (float)_height / _captureSize.Height);

                using var texture = TextureOf(frame);
                using var picture = _device.CreateShaderResourceView(texture);
                _renderer.Draw(look, picture, _target!, _width, _height, origin, scale, time);

                // no waiting for the screen: Windows takes the newest picture, which keeps the delay down
                _swapChain.Present(0, _skipQueue ? PresentFlags.AllowTearing : PresentFlags.None).CheckError();
            }

            /// <summary>Just the picture. Windows stretches it to the size of our window.</summary>
            private void Copy(Direct3D11CaptureFrame frame)
            {
                var (left, top) = GameInside();

                if (left < 0 || top < 0 || left + _width > _captureSize.Width || top + _height > _captureSize.Height)
                    return;

                using var texture = TextureOf(frame);
                using var buffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
                _context.CopySubresourceRegion(buffer, 0, 0, 0, 0, texture, 0, new Vortice.Mathematics.Box(left, top, 0, left + _width, top + _height, 1));
                _swapChain.Present(0, _skipQueue ? PresentFlags.AllowTearing : PresentFlags.None).CheckError();
            }

            /// <summary>Or our menu.</summary>
            private bool RobloxInFront()
            {
                IntPtr front = GetForegroundWindow();

                if (front == _roblox || front == IntPtr.Zero) // nobody, for a moment, while it changes
                    return true;

                GetWindowThreadProcessId(front, out int process);
                return process == Environment.ProcessId;
            }

            /// <summary>Where our window belongs: on top of Roblox's picture, or all over the screen.</summary>
            private RECT Place()
            {
                if (_owner._stretch && !_owner._slow && ScreenOf(_roblox) is { } screen)
                    return screen;

                return new RECT { Left = _origin.X, Top = _origin.Y, Right = _origin.X + _width, Bottom = _origin.Y + _height };
            }

            private void FollowRoblox()
            {
                if (!Measure(out var origin, out int width, out int height))
                    return;

                bool resized = width != _width || height != _height;

                (_origin, _width, _height) = (origin, width, height);
                var place = Place();

                if (!place.Equals(_placed))
                {
                    _placed = place;
                    SetWindowPos(_window, IntPtr.Zero, place.Left, place.Top, place.Right - place.Left, place.Bottom - place.Top, SWP_NOZORDER | SWP_NOACTIVATE);
                }

                if (!resized)
                    return;

                _context.ClearState();
                _target?.Dispose();
                _target = null;
                _context.Flush();
                _swapChain.ResizeBuffers(3, width, height, Format.B8G8R8A8_UNorm, Flags).CheckError();
            }

            /// <summary>
            /// Right above Roblox but under everything else: other windows can cover it, and the counters and the menu
            /// stay on top.
            /// </summary>
            private void StayAboveRoblox()
            {
                if (_owner._stretch)
                    return; // over everything already, the taskbar too

                IntPtr above = GetWindow(_roblox, GW_HWNDPREV);

                if (above != _window)
                    SetWindowPos(_window, above, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }

            private void Show(bool show)
            {
                if (show == _shown)
                    return;

                _shown = show;
                ShowWindow(_window, show ? SW_SHOWNOACTIVATE : SW_HIDE);
            }

            private void ApplyOptions()
            {
                long interval = _owner._slow || _owner._look == ShaderLook.None && !_owner._makeFrames && !_owner._stretch ? SlowInterval : FastInterval;

                if (interval != _interval)
                {
                    _interval = interval;
                    SetOption(new Guid("67c0ea62-1f85-5061-925a-239be0ac09cb"), interval); // needs a newer Windows 11, otherwise it stays near 50 a second
                }

                if (_owner._hideFromCapture != _hidden)
                {
                    _hidden = _owner._hideFromCapture;
                    SetWindowDisplayAffinity(_window, _hidden ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
                }
            }

            /// <summary>
            /// Sets an option newer than the Windows version we build for. All of these are "get, set" in that order after
            /// the six methods every WinRT object has. False if this Windows doesn't have it.
            /// </summary>
            private bool SetOption(Guid iid, long value)
            {
                IntPtr session = ((WinRT.IWinRTObject)_capture).NativeObject.ThisPtr;

                if (Marshal.QueryInterface(session, ref iid, out IntPtr option) != 0)
                    return false;

                try { return ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)(*(void***)option)[7])(option, value) >= 0; }
                finally { Marshal.Release(option); }
            }

            private bool Measure(out POINT origin, out int width, out int height)
            {
                origin = default;
                GetClientRect(_roblox, out var client);
                ClientToScreen(_roblox, ref origin);
                (width, height) = (client.Right, client.Bottom);
                return width >= 8 && height >= 8;
            }

            public void Dispose()
            {
                StopCapture();
                _context.ClearState();
                _target?.Dispose();
                _swapChain.Dispose();
                DestroyWindow(_window);
                _generator?.Dispose();
                _screen.Dispose();
                _renderer.Dispose();
                _captureDevice.Dispose();
                _context.Flush();
                _context.Dispose();
                _device.Dispose();
                App.Logger.WriteLine(LOG_IDENT, "Stopped");
            }
        }

        private static RECT? ScreenOf(IntPtr window)
        {
            var info = new MONITORINFO { Size = sizeof(MONITORINFO) };
            return GetMonitorInfoW(MonitorFromWindow(window, 2), ref info) ? info.Monitor : null;
        }

        private const string CaptureSignal = "PSYstrap-ShadersAway";

        /// <summary>
        /// Any PSYstrap window that's about to take a picture of Roblox (like the smart macro editor) holds on to this, so
        /// the picture has the game's real colours. Takes up to half a second to work.
        /// </summary>
        public static IDisposable HideForCapture() => new EventWaitHandle(false, EventResetMode.ManualReset, CaptureSignal);

        public static bool CaptureWanted
        {
            get
            {
                try
                {
                    if (!EventWaitHandle.TryOpenExisting(CaptureSignal, out var signal))
                        return false;

                    signal.Dispose();
                    return true;
                }
                catch { return false; }
            }
        }

        private static string LoadSource(string name)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"PSYstrap.{name}.hlsl")!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        #region Windows capture plumbing
        private static GraphicsCaptureItem CaptureItemFor(IntPtr window)
        {
            const string name = "Windows.Graphics.Capture.GraphicsCaptureItem";
            var interop = new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
            var item = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");

            Marshal.ThrowExceptionForHR(WindowsCreateString(name, name.Length, out IntPtr text));

            try
            {
                Marshal.ThrowExceptionForHR(RoGetActivationFactory(text, ref interop, out IntPtr factory));

                try
                {
                    IntPtr result;
                    Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(void***)factory)[3])(factory, window, &item, &result));

                    try { return GraphicsCaptureItem.FromAbi(result); }
                    finally { Marshal.Release(result); }
                }
                finally { Marshal.Release(factory); }
            }
            finally { WindowsDeleteString(text); }
        }

        private static ID3D11Texture2D TextureOf(Direct3D11CaptureFrame frame)
        {
            using var surface = frame.Surface;
            var access = new Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"); // IDirect3DDxgiInterfaceAccess
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(((WinRT.IWinRTObject)surface).NativeObject.ThisPtr, ref access, out IntPtr pointer));

            try
            {
                var wanted = typeof(ID3D11Texture2D).GUID;
                IntPtr texture;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)pointer)[3])(pointer, &wanted, &texture));
                return new ID3D11Texture2D(texture);
            }
            finally { Marshal.Release(pointer); }
        }

        // kept in a field so it's never cleaned up while a window still uses it
        private static readonly WndProc Procedure = (window, message, wParam, lParam) => message switch
        {
            WM_NCHITTEST => new IntPtr(HTTRANSPARENT),
            WM_CLOSE => IntPtr.Zero, // only we close it
            _ => DefWindowProcW(window, message, wParam, lParam)
        };

        private static readonly Lazy<ushort> WindowClass = new(() =>
        {
            var info = new WNDCLASS { Procedure = Marshal.GetFunctionPointerForDelegate(Procedure), Instance = GetModuleHandleW(null), ClassName = "PSYstrapShaders" };
            return RegisterClassW(ref info);
        });

        private static IntPtr CreateOverlayWindow(POINT origin, int width, int height, bool onTop)
        {
            if (WindowClass.Value == 0)
                throw new InvalidOperationException("Couldn't register the shader window");

            // see-through to the mouse, never takes the focus, not in the taskbar or Alt+Tab
            IntPtr window = CreateWindowExW((onTop ? WS_EX_TOPMOST : 0) | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, "PSYstrapShaders", "PSYstrap shaders", WS_POPUP,
                origin.X, origin.Y, width, height, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);

            if (window == IntPtr.Zero)
                throw new System.ComponentModel.Win32Exception();

            SetLayeredWindowAttributes(window, 0, 255, LWA_ALPHA);
            return window;
        }
        #endregion

        #region Native
        private const uint WS_POPUP = 0x80000000, WS_EX_TOPMOST = 8, WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOOLWINDOW = 0x80;
        private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
        private const uint WM_NCHITTEST = 0x84, WM_CLOSE = 0x10, LWA_ALPHA = 2, GW_HWNDPREV = 3, WDA_NONE = 0, WDA_EXCLUDEFROMCAPTURE = 0x11;
        private const int HTTRANSPARENT = -1, SW_HIDE = 0, SW_SHOWNOACTIVATE = 4, DWMWA_EXTENDED_FRAME_BOUNDS = 9;

        private delegate IntPtr WndProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }

        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG { public IntPtr Window; public uint Message; public IntPtr WParam, LParam; public uint Time; public POINT Point; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASS { public uint Style; public IntPtr Procedure; public int ClassExtra, WindowExtra; public IntPtr Instance, Icon, Cursor, Background; public string? MenuName; public string ClassName; }

        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int process);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out RECT rect);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out RECT rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref POINT point);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint which);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] private static extern bool PeekMessageW(out MSG message, IntPtr window, uint first, uint last, uint remove);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG message);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassW(ref WNDCLASS info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out RECT value, int size);
        [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
        [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string text, int length, out IntPtr handle);
        [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr handle);
        [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr name, ref Guid iid, out IntPtr factory);
        #endregion
    }
}
