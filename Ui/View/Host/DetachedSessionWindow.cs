using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Lemora.View.Host.ProtocolHosts;
using Shawn.Utils.Wpf;
using Shawn.Utils.WpfResources.Theme.Styles;
using Stylet;

namespace Lemora.View.Host
{
    /// <summary>
    /// Session detached from the main window: a normal Windows window or Picture in picture
    /// (small, always on top, no title bar). The options sit on an auto-hiding bar on the top edge.
    /// The bar lives in a separate transparent window above the remote screen: the VNC/RDP client is a native window
    /// and a normal WPF element would end up beneath it; this way the screen never changes size.
    /// </summary>
    public class DetachedSessionWindow : WindowBase
    {
        public HostBase Host { get; }
        public bool IsPip { get; }

        private readonly Grid _content = new Grid();
        private readonly OverlayWindow? _overlay;   // absent in Picture in picture: there the bar is fixed above the screen
        private const double PIP_BAR_HEIGHT = 26;
        private readonly DispatcherTimer _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        private DateTime _leftAt = DateTime.MinValue;
        private bool _closedByCode;
        private readonly Action _onCloseSession;

        private const double OPEN_ZONE = 56;   // the mouse opens the bar within this distance from the top edge
        private const double KEEP_ZONE = 110;  // the bar stays open while the mouse is within this distance
        private const double CLOSE_DELAY_SEC = 1.2;
        private const double BAR_HEIGHT = 40;

        public DetachedSessionWindow(HostBase host, bool pip, Action onReattach, Action<bool> onSwitchMode, Action onCloseSession)
        {
            Host = host;
            IsPip = pip;
            _onCloseSession = onCloseSession;
            Title = host.ProtocolServer.DisplayName + " - " + Assert.APP_DISPLAY_NAME;
            SetResourceReference(BackgroundProperty, "BackgroundBrush");
            SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
            UseLayoutRounding = true;

            if (pip)
            {
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.CanResize;
                Topmost = true;
                ShowInTaskbar = false;
                Width = 380; Height = 238; MinWidth = 320; MinHeight = 170;
                // the VNC/RDP client is a native window and covers everything beneath it: resizing needs a free frame
                // around the screen (6 px grip), with the 1 px accent line on its inner edge
                WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false });
            }
            else
            {
                Width = 1100; Height = 700; MinWidth = 480; MinHeight = 320;
            }
            WindowStartupLocation = WindowStartupLocation.Manual;

            // the remote screen always fills the whole window
            var root = new Grid();
            _content.SetResourceReference(Panel.BackgroundProperty, "BackgroundBrush");
            if (pip)
            {
                var frame = new Border { Margin = new Thickness(5), BorderThickness = new Thickness(1), Child = _content };
                frame.SetResourceReference(Border.BorderBrushProperty, "AccentMidBrush");
                root.Children.Add(frame);
            }
            else
            {
                root.Children.Add(_content);
            }
            _content.Children.Add(host);
            Content = root;

            var bar = BuildBar(onReattach, onSwitchMode);
            if (pip)
            {
                // thin bar fixed above the remote screen (it does not cover it): no bar that pops up on its own when the mouse goes to the top
                _content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                _content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Grid.SetRow(host, 1);
                bar.VerticalAlignment = VerticalAlignment.Top;
                Grid.SetRow(bar, 0);
                _content.Children.Add(bar);
            }
            else
            {
                _overlay = new OverlayWindow(this, BuildHandle(), bar);
            }

            // the next Picture in picture (same or another connection) opens where and as big as this one was left
            if (pip) Closed += (s, e) => { if (WindowState == WindowState.Normal) SavePipBounds(new Rect(Left, Top, ActualWidth, ActualHeight)); };
            Closing += (s, e) =>
            {
                if (_closedByCode) return;
                e.Cancel = true;            // closing the window closes the session, with the same confirmation as the tab
                _onCloseSession();
            };
            if (_overlay != null)
            {
                Loaded += (s, e) => { _overlay.Owner = this; _overlay.Show(); _overlay.Reposition(); _hoverTimer.Start(); };   // Owner can be set only once the window is shown
                LocationChanged += (s, e) => _overlay.Reposition();
                SizeChanged += (s, e) => _overlay.Reposition();
                StateChanged += (s, e) => { if (WindowState != WindowState.Minimized) _overlay.Reposition(); };
                Closed += (s, e) => { _hoverTimer.Stop(); _overlay.CloseByCode(); };
                _hoverTimer.Tick += (s, e) => HoverTick();
            }
        }

        private const string PIP_BOUNDS_KEY = "pip_bounds";

        private static void SavePipBounds(Rect r)
        {
            if (r.Width < 1 || r.Height < 1 || double.IsNaN(r.Left) || double.IsNaN(r.Top)) return;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            IoC.Get<Lemora.Service.Locality.LocalityService>().SetMisc(PIP_BOUNDS_KEY, string.Join(";", new[] { r.Left, r.Top, r.Width, r.Height }.Select(v => v.ToString("0.#", ci))));
        }

        /// <summary>position and size (DIP) of the last Picture in picture; null if never saved or no longer on any screen (monitor removed)</summary>
        public static Rect? LoadPipBounds()
        {
            try
            {
                var raw = IoC.Get<Lemora.Service.Locality.LocalityService>().GetMisc<string>(PIP_BOUNDS_KEY, "");
                var v = (raw ?? "").Split(';').Select(x => double.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : double.NaN).ToArray();
                if (v.Length != 4 || v.Any(double.IsNaN) || v[2] < 320 || v[3] < 170) return null;
                // the title bar's centre must be on the virtual desktop, otherwise the window could not be reached
                var cx = v[0] + v[2] / 2; var cy = v[1] + 13;
                if (cx < SystemParameters.VirtualScreenLeft || cx > SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth
                    || cy < SystemParameters.VirtualScreenTop || cy > SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight) return null;
                return new Rect(v[0], v[1], v[2], v[3]);
            }
            catch { return null; }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            if (IsPip && System.Windows.PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource src)
                src.AddHook(SizingHook);
        }

        // In Picture in picture the remote screen shrinks to fit entirely in the window: if the window changed its aspect ratio
        // the image would be squashed. While resizing, the aspect ratio of the remote screen is kept (WM_SIZING).
        private IntPtr SizingHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_SIZING = 0x0214;
            if (msg != WM_SIZING) return IntPtr.Zero;
            var remote = Host.RemoteDesktopSize;
            var scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
            var frame = 12 * scale;   // frame: 5 px grip + 1 px line, per side
            var frameV = frame + PIP_BAR_HEIGHT * scale;   // vertically there is also the thin bar above the screen
            var rc = System.Runtime.InteropServices.Marshal.PtrToStructure<SizingRect>(lParam);
            // remote screen size unknown (FreeRDP does not report it): free aspect ratio, but the screen limits below still apply
            var keepAspect = !remote.IsEmpty && remote.Width >= 1 && remote.Height >= 1;
            var aspect = keepAspect ? remote.Width / remote.Height : 1;
            var edge = wParam.ToInt32();   // 1 left, 2 right, 3 top, 6 bottom, 4/5 top corners, 7/8 bottom corners
            var cw = Math.Max(60, rc.Right - rc.Left - frame);
            var ch = Math.Max(40, rc.Bottom - rc.Top - frameV);
            if (keepAspect && edge is 3 or 6)
                cw = ch * aspect;            // the top or bottom edge moved: the width follows
            else if (keepAspect)
                ch = cw / aspect;            // otherwise the height follows the width
            // enlarging never takes the window off the screen (the user can still move it off by dragging the bar):
            // at most as big as the monitor's work area, and the side that grows on its own is pushed back inside
            var wa = WorkAreaPx(hwnd);
            GetWindowRect(hwnd, out var old);
            if (cw + frame > wa.Right - wa.Left) { cw = wa.Right - wa.Left - frame; if (keepAspect) ch = cw / aspect; }
            if (ch + frameV > wa.Bottom - wa.Top) { ch = wa.Bottom - wa.Top - frameV; if (keepAspect) cw = ch * aspect; }
            var newW = (int)Math.Round(cw + frame);
            var newH = (int)Math.Round(ch + frameV);
            // the fixed side stays where it is: the side opposite the dragged one moves
            // the side that follows on its own (width when dragging top/bottom, height when dragging left/right) grows towards the centre
            // of the screen: a PiP in the bottom-right corner keeps its right and bottom edges where they are
            var rightHalf = old.Left + old.Right > wa.Left + wa.Right;
            var lowerHalf = old.Top + old.Bottom > wa.Top + wa.Bottom;
            if (edge is 1 or 4 or 7 || (edge is 3 or 6 && rightHalf)) rc.Left = rc.Right - newW; else rc.Right = rc.Left + newW;
            if (edge is 3 or 4 or 5 || (edge is 1 or 2 && lowerHalf)) rc.Top = rc.Bottom - newH; else rc.Bottom = rc.Top + newH;
            // pushed back only across a screen edge it was inside before: a window the user already placed partly off screen is not pulled in
            int dx = 0, dy = 0;
            if (rc.Right > wa.Right && old.Right <= wa.Right) dx = wa.Right - rc.Right;
            else if (rc.Left < wa.Left && old.Left >= wa.Left) dx = wa.Left - rc.Left;
            if (rc.Bottom > wa.Bottom && old.Bottom <= wa.Bottom) dy = wa.Bottom - rc.Bottom;
            else if (rc.Top < wa.Top && old.Top >= wa.Top) dy = wa.Top - rc.Top;
            rc.Left += dx; rc.Right += dx; rc.Top += dy; rc.Bottom += dy;
            System.Runtime.InteropServices.Marshal.StructureToPtr(rc, lParam, false);
            handled = true;
            return new IntPtr(1);
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct SizingRect { public int Left, Top, Right, Bottom; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct MonitorInfo { public int cbSize; public SizingRect rcMonitor, rcWork; public uint dwFlags; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out SizingRect rect);

        /// <summary>work area (screen minus taskbar) of the monitor the window is on, in physical pixels like WM_SIZING</summary>
        private static SizingRect WorkAreaPx(IntPtr hwnd)
        {
            var mi = new MonitorInfo { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
            GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */), ref mi);
            return mi.rcWork;
        }

        /// <summary>opens the bar and returns its window (used by the UI mapping: screenshots and measurements)</summary>
        public Window? OpenBarForMapping()
        {
            _overlay?.SetOpen(true);
            return _overlay;
        }

        /// <summary>closes the window without closing the session (the client stays alive and must be repositioned)</summary>
        public void ReleaseHost()
        {
            _hoverTimer.Stop();
            _content.Children.Remove(Host);
            _closedByCode = true;
            _overlay?.CloseByCode();
            Close();
        }

        /// <summary>origin and size of the client area, in program units (DIP)</summary>
        private Rect ClientRect()
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var p = _content.PointToScreen(new Point(0, 0));
            return new Rect(p.X / dpi.DpiScaleX, p.Y / dpi.DpiScaleY, _content.ActualWidth, _content.ActualHeight);
        }

        private void HoverTick()
        {
            if (_overlay == null) return;
            try
            {
                if (WindowState == WindowState.Minimized) { _overlay.SetOpen(false); return; }
                var screenPos = System.Windows.Forms.Cursor.Position;
                var p = PointFromScreen(new Point(screenPos.X, screenPos.Y));
                var inside = p.X >= 0 && p.X <= ActualWidth && p.Y >= 0;
                if (!_overlay.IsOpen)
                {
                    if (inside && p.Y <= OPEN_ZONE) _overlay.SetOpen(true);
                }
                else if (inside && p.Y <= KEEP_ZONE)
                {
                    _leftAt = DateTime.MinValue;
                }
                else
                {
                    if (_leftAt == DateTime.MinValue) _leftAt = DateTime.Now;
                    else if ((DateTime.Now - _leftAt).TotalSeconds >= CLOSE_DELAY_SEC) { _overlay.SetOpen(false); _leftAt = DateTime.MinValue; }
                }
            }
            catch { /* window closing: the timer stops on its own */ }
        }

        // ---- transparent window with handle and bar
        private sealed class OverlayWindow : Window
        {
            private readonly DetachedSessionWindow _owner;
            private readonly FrameworkElement _handle;
            private readonly FrameworkElement _bar;
            private bool _closedByCode;
            public bool IsOpen => _bar.Visibility == Visibility.Visible;

            public OverlayWindow(DetachedSessionWindow owner, FrameworkElement handle, FrameworkElement bar)
            {
                _owner = owner;
                _handle = handle;
                _bar = bar;
                WindowStyle = WindowStyle.None;
                AllowsTransparency = true;
                Background = null;               // transparent pixels do not capture the mouse: the remote screen stays clickable
                ShowInTaskbar = false;
                ShowActivated = false;
                ResizeMode = ResizeMode.NoResize;
                Height = BAR_HEIGHT;
                Topmost = owner.Topmost;
                var grid = new Grid();
                handle.VerticalAlignment = VerticalAlignment.Top;
                handle.HorizontalAlignment = HorizontalAlignment.Center;
                bar.VerticalAlignment = VerticalAlignment.Top;
                bar.Visibility = Visibility.Collapsed;
                grid.Children.Add(handle);
                grid.Children.Add(bar);
                Content = grid;
                Closing += (s, e) => { if (!_closedByCode) e.Cancel = true; };
            }

            public void SetOpen(bool open)
            {
                _bar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                _handle.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            }

            public void Reposition()
            {
                if (!_owner.IsLoaded || _owner.WindowState == WindowState.Minimized) return;
                var r = _owner.ClientRect();
                Left = r.X; Top = r.Y; Width = Math.Max(10, r.Width);
            }

            public void CloseByCode()
            {
                _closedByCode = true;
                try { Close(); } catch { /* already closed */ }
            }
        }

        // ---- bar elements
        /// <summary>✕ like the one on the tabs: centered glyph, light background on mouse hover (BtnNav left too little room for the glyph)</summary>
        private static ControlTemplate CloseButtonTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border)) { Name = "Bd" };
            border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            var glyph = new FrameworkElementFactory(typeof(TextBlock));
            glyph.SetValue(TextBlock.TextProperty, "✕");
            glyph.SetBinding(TextBlock.FontSizeProperty, Lemora.Utils.FontPx.CreateBinding(12.0));
            glyph.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            glyph.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            border.AppendChild(glyph);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), "Bd"));
            template.Triggers.Add(hover);
            return template;
        }

        private static Button MakeButton(string resourceKey, Action click, bool primary = false, string? fallback = null, double height = 28)
        {
            var b = new Button { Height = height, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 0, 12, 0), Focusable = false };
            b.SetResourceReference(StyleProperty, primary ? "BtnPrimary" : "BtnSecondary");
            b.Height = height; b.MinHeight = 0;
            var tb = new TextBlock { VerticalAlignment = VerticalAlignment.Center, }; Lemora.Utils.FontPx.Apply(tb, TextBlock.FontSizeProperty, 12.5);
            if (fallback != null) tb.Text = fallback; else tb.SetResourceReference(TextBlock.TextProperty, resourceKey);
            b.Content = tb;
            b.Click += (s, e) => click();
            return b;
        }

        private FrameworkElement BuildHandle()
        {
            if (IsPip)
            {
                // small accent line: opens the bar and, when dragged, moves the window
                var line = new Border { Width = 44, Height = 6, CornerRadius = new CornerRadius(0, 0, 3, 3), Cursor = Cursors.SizeAll };
                line.SetResourceReference(Border.BackgroundProperty, "AccentMidBrush");
                line.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
                return line;
            }
            var t = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; Lemora.Utils.FontPx.Apply(t, TextBlock.FontSizeProperty, 11.5);
            t.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            t.SetResourceReference(TextBlock.TextProperty, "session_options");
            var tab = new Border { Height = 22, Padding = new Thickness(18, 0, 18, 0), CornerRadius = new CornerRadius(0, 0, 4, 4), Cursor = Cursors.Hand, Child = t, Opacity = 0.92 };
            tab.SetResourceReference(Border.BackgroundProperty, "PrimaryMidBrush");
            tab.MouseLeftButtonUp += (s, e) => _overlay?.SetOpen(true);
            return tab;
        }

        private FrameworkElement BuildBar(Action onReattach, Action<bool> onSwitchMode)
        {
            var bar = new Border { Height = IsPip ? PIP_BAR_HEIGHT : BAR_HEIGHT, BorderThickness = new Thickness(0, 0, 0, 1), Opacity = 0.97 };
            if (IsPip) bar.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };   // the whole bar moves the window (the buttons take the click first)
            bar.SetResourceReference(Border.BackgroundProperty, "PrimaryMidBrush");
            bar.SetResourceReference(Border.BorderBrushProperty, "IslandDividerBrush");
            var row = new DockPanel { LastChildFill = false, Margin = new Thickness(IsPip ? 8 : 12, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };

            // on the left: protocol tag + name (in PiP it is also the drag handle)
            var info = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, Margin = new Thickness(0, 0, 14, 0) };
            if (IsPip)
            {
                var grip = new TextBlock { Text = "⋮⋮", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }; Lemora.Utils.FontPx.Apply(grip, TextBlock.FontSizeProperty, 13);
                grip.SetResourceReference(TextBlock.ForegroundProperty, "IslandSecondaryTextBrush");
                info.Children.Add(grip);
                info.Cursor = Cursors.SizeAll;
                info.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
            }
            var proto = new TextBlock { Text = (Host.ProtocolServer.ProtocolDisplayName ?? "").ToUpperInvariant(), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }; Lemora.Utils.FontPx.Apply(proto, TextBlock.FontSizeProperty, 12);
            proto.SetResourceReference(TextBlock.ForegroundProperty, "AccentMidBrush");
            var name = new TextBlock { Text = Host.ProtocolServer.DisplayName, FontWeight = FontWeights.SemiBold, MaxWidth = IsPip ? 90 : 420, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }; Lemora.Utils.FontPx.Apply(name, TextBlock.FontSizeProperty, 13);
            name.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            info.Children.Add(proto);
            info.Children.Add(name);
            DockPanel.SetDock(info, Dock.Left);
            row.Children.Add(info);

            // same buttons as the session bar in the main window: icons with tooltip, in groups separated by thin rules
            void Add(FrameworkElement e) { DockPanel.SetDock(e, Dock.Right); row.Children.Add(e); }   // buttons are added from right to left
            Border Sep() { var s = new Border(); s.SetResourceReference(StyleProperty, "SessionBarSeparator"); return s; }
            Button Icon(string geometryKey, string tipKey, Action click)
            {
                var b = new Button { Focusable = false };
                b.SetResourceReference(StyleProperty, "SessionIconButton");
                if (IsPip) { b.Height = 22; b.MinHeight = 0; b.Padding = new Thickness(4, 0, 4, 0); }
                b.SetResourceReference(FrameworkElement.ToolTipProperty, tipKey);
                var p = new System.Windows.Shapes.Path();
                p.SetResourceReference(StyleProperty, "SessionIcon");
                p.SetResourceReference(System.Windows.Shapes.Path.DataProperty, geometryKey);
                b.Content = p;
                b.Click += (s, e) => click();
                return b;
            }

            // ✕ closes the session: added first, so it is the rightmost
            var close = new Button { Width = IsPip ? 26 : 30, Height = IsPip ? 22 : 28, Padding = new Thickness(0), Focusable = false, Cursor = Cursors.Hand, Template = CloseButtonTemplate() };
            close.Click += (s, e) => _onCloseSession();
            Add(close);

            if (IsPip)
            {
                Add(MakeButton("session_reattach_short", onReattach, primary: true, height: 22));
                Add(Icon("IconDetach", "session_pip_window", () => onSwitchMode(false)));
            }
            else
            {
                // connection: reconnect
                Add(Icon("IconRefresh", "session_reconnect", () => Host.ReConn()));
                Add(Sep());
                // window: Picture in picture and reattach (the main action)
                Add(MakeButton("session_reattach", onReattach, primary: true));
                Add(Icon("IconPip", "session_pip", () => onSwitchMode(true)));
                var sepScreen = Sep(); Add(sepScreen);
                // keys
                Button? keys = null;
                if (Host.MenuItems.OfType<MenuItem>().FirstOrDefault(x => x.Header as string == "Ctrl + Alt + Del") is { } cad)
                {
                    keys = new Button { Content = "Ctrl Alt Canc", Focusable = false, ToolTip = "Ctrl + Alt + Canc" };
                    keys.SetResourceReference(StyleProperty, "SessionKeysButton");
                    keys.Click += (s, e) => cad.Command?.Execute(null);
                    Add(keys);
                }
                var sepKeys = Sep(); Add(sepKeys);
                // VNC with several merged monitors: "Fit · zoom" (only when needed)
                var fitLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
                var fitIcon = new System.Windows.Shapes.Path { Width = 16, Height = 16 };
                fitIcon.SetResourceReference(StyleProperty, "SessionIcon");
                fitIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, "IconFullscreen");
                var chevron = new System.Windows.Shapes.Path { Data = Geometry.Parse("M 0,0 L 3.5,3.5 L 7,0"), StrokeThickness = 1.5, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                chevron.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
                var fitContent = new StackPanel { Orientation = Orientation.Horizontal };
                fitContent.Children.Add(fitIcon); fitContent.Children.Add(fitLabel); fitContent.Children.Add(chevron);
                Button? fit = null;
                fit = new Button { Content = fitContent, Focusable = false };
                fit.SetResourceReference(StyleProperty, "SessionTextButton");
                fit.Click += (s, e) => Host.ShowFitMenu(fit!);
                Add(fit);
                void RefreshViewControls()
                {
                    var has = Host.HasViewControls;
                    fit!.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
                    fitLabel.Text = $"{IoC.Translate("vnc_fit")} · {Host.ZoomText}";
                    sepKeys.Visibility = has && keys != null ? Visibility.Visible : Visibility.Collapsed;
                    sepScreen.Visibility = has || keys != null ? Visibility.Visible : Visibility.Collapsed;
                }
                Host.ViewControlsChanged += () => Dispatcher.BeginInvoke(new Action(RefreshViewControls));
                RefreshViewControls();
            }
            bar.Child = row;
            return bar;
        }

        private string AddressText()
            => Host.ProtocolServer is Lemora.Model.Protocol.Base.ProtocolBaseWithAddressPort a
                ? (string.IsNullOrEmpty(a.Port) ? a.Address : $"{a.Address}:{a.Port}")
                : Host.ProtocolServer.SubTitle;
    }
}
