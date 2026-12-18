using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Lemora.View.Host.ProtocolHosts;

namespace Lemora.View
{
    /// <summary>split view: two sessions side by side in the same tab, with a header per pane and a draggable divider</summary>
    public partial class MainWindowView
    {
        private readonly Border _frameL = new(), _frameR = new(), _headL = new(), _headR = new();
        private readonly GridSplitter _splitter = new();
        private readonly DispatcherTimer _paneTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
        private HostBase? _paneL, _paneR;
        private bool _mouseWasDown;

        private void InitSplitUi()
        {
            SessionGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            SessionGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            SessionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 160 });
            SessionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            SessionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 160 });

            foreach (var (frame, head, col) in new[] { (_frameL, _headL, 0), (_frameR, _headR, 2) })
            {
                Grid.SetRow(frame, 0); Grid.SetRowSpan(frame, 2); Grid.SetColumn(frame, col);
                frame.BorderThickness = new Thickness(1); frame.CornerRadius = new CornerRadius(4); frame.Visibility = Visibility.Collapsed;
                frame.SetResourceReference(Border.BorderBrushProperty, "IslandBorderBrush");
                Panel.SetZIndex(frame, -1);
                Grid.SetRow(head, 0); Grid.SetColumn(head, col);
                head.Margin = new Thickness(1, 1, 1, 0); head.Height = 30; head.Visibility = Visibility.Collapsed; head.ClipToBounds = true;
                head.SetResourceReference(Border.BackgroundProperty, "PrimaryMidBrush");
                SessionGrid.Children.Add(frame); SessionGrid.Children.Add(head);
            }
            // divider: drag it to change the width of the two panes
            Grid.SetRow(_splitter, 0); Grid.SetRowSpan(_splitter, 2); Grid.SetColumn(_splitter, 1);
            _splitter.HorizontalAlignment = HorizontalAlignment.Stretch; _splitter.VerticalAlignment = VerticalAlignment.Stretch;
            _splitter.ResizeBehavior = GridResizeBehavior.PreviousAndNext; _splitter.ResizeDirection = GridResizeDirection.Columns;
            _splitter.Cursor = Cursors.SizeWE; _splitter.Background = Brushes.Transparent; _splitter.Visibility = Visibility.Collapsed; _splitter.ShowsPreview = false;
            _splitter.MouseEnter += (_, _) => _splitter.SetResourceReference(Control.BackgroundProperty, "AccentMidBrush");
            _splitter.MouseLeave += (_, _) => _splitter.Background = Brushes.Transparent;
            SessionGrid.Children.Add(_splitter);

            _paneTimer.Tick += (_, _) => PaneTick();
        }

        private UIElement BuildPaneHeader(HostBase h, bool active)
        {
            var proto = new TextBlock { Text = (h.ProtocolServer.ProtocolDisplayName ?? "").ToUpperInvariant(), FontWeight = FontWeights.Bold, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x81, 0xC9, 0x95)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
            var name = new TextBlock { Text = Vm.PaneTitle(h), FontSize = 13.5, FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            name.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Fill = h.Status == ProtocolHostStatus.Connected ? new SolidColorBrush(Color.FromRgb(0x6C, 0xCB, 0x5F)) : Brushes.Gray };
            var close = new Button { Content = "✕", Width = 26, Height = 22, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(0), FontSize = 11, Cursor = Cursors.Hand, Focusable = false, ToolTip = IoC.Translate("session_close_this"), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
            close.SetResourceReference(Control.ForegroundProperty, "IslandSecondaryTextBrush");
            close.Click += (_, e) => { e.Handled = true; Vm.CloseSessionFromTab(h); };
            var g = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(name, 1); Grid.SetColumn(dot, 2); Grid.SetColumn(close, 3);
            g.Children.Add(proto); g.Children.Add(name); g.Children.Add(dot); g.Children.Add(close);
            g.MouseLeftButtonDown += (_, _) => Vm.ActivateSession(h);
            return g;
        }

        /// <summary>places sessions, headers and divider according to the tab being shown</summary>
        private void LayoutSessions()
        {
            var hosts = Vm.SessionHosts;
            var active = Vm.ActiveSession;
            var partner = active != null ? Vm.SplitPartner(active) : null;
            HostBase? left = null, right = null;
            if (active != null && partner != null && hosts.Contains(partner) && !Vm.IsDetached(active) && !Vm.IsDetached(partner))
            {
                left = hosts.IndexOf(active) < hosts.IndexOf(partner) ? active : partner;
                right = ReferenceEquals(left, active) ? partner : active;
            }
            if (_paneAnimating) CancelPaneAnim();
            var wasSplit = _paneL != null && _paneR != null;
            // unsplitting: the remaining session widens until it fills the area, then the final layout is applied
            if ((left == null || right == null) && wasSplit && active != null && hosts.Contains(_paneL!) && hosts.Contains(_paneR!)
                && !Vm.IsDetached(_paneL!) && !Vm.IsDetached(_paneR!) && (ReferenceEquals(active, _paneL) || ReferenceEquals(active, _paneR)))
            {
                var toLeft = ReferenceEquals(active, _paneL);
                AnimateColumns(1, 1, toLeft ? 4 : 1, toLeft ? 1 : 4, () => { _paneL = _paneR = null; SyncSessionLayer(); });
                return;
            }
            foreach (var h in hosts)
            {
                if (Vm.IsDetached(h)) continue;
                if (ReferenceEquals(h, left)) { Grid.SetRow(h, 1); Grid.SetRowSpan(h, 1); Grid.SetColumn(h, 0); Grid.SetColumnSpan(h, 1); h.Margin = new Thickness(1, 0, 1, 1); }
                else if (ReferenceEquals(h, right)) { Grid.SetRow(h, 1); Grid.SetRowSpan(h, 1); Grid.SetColumn(h, 2); Grid.SetColumnSpan(h, 1); h.Margin = new Thickness(1, 0, 1, 1); }
                else { Grid.SetRow(h, 0); Grid.SetRowSpan(h, 2); Grid.SetColumn(h, 0); Grid.SetColumnSpan(h, 3); h.Margin = new Thickness(0); }
            }
            var split = left != null && right != null;
            _paneL = left; _paneR = right;
            foreach (var e in new UIElement[] { _frameL, _frameR, _headL, _headR, _splitter }) e.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
            if (split)
            {
                _headL.Child = BuildPaneHeader(left!, ReferenceEquals(left, active));
                _headR.Child = BuildPaneHeader(right!, ReferenceEquals(right, active));
                // active pane: accent border
                (ReferenceEquals(left, active) ? _frameL : _frameR).SetResourceReference(Border.BorderBrushProperty, "AccentMidBrush");
                (ReferenceEquals(left, active) ? _frameR : _frameL).SetResourceReference(Border.BorderBrushProperty, "IslandBorderBrush");
                if (!_paneTimer.IsEnabled) _paneTimer.Start();
                // splitting: the session that was alone shrinks and the other slides in from its side; frames and headers fade in
                if (!wasSplit && _lastSingle != null && (ReferenceEquals(_lastSingle, left) || ReferenceEquals(_lastSingle, right)))
                {
                    var fromLeft = ReferenceEquals(_lastSingle, left);
                    AnimateColumns(fromLeft ? 4 : 1, fromLeft ? 1 : 4, 1, 1, null);
                    foreach (var e in new UIElement[] { _frameL, _frameR, _headL, _headR, _splitter })
                        e.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
                }
            }
            else { _paneTimer.Stop(); _headL.Child = null; _headR.Child = null; _lastSingle = active; }
        }

        // ---- animation of the two panes: the column weights are animated (sessions are native windows, a transform would not move them)
        private bool _paneAnimating;
        private int _animGen;
        private HostBase? _lastSingle;

        private void CancelPaneAnim()
        {
            _animGen++;
            _paneAnimating = false;
            ResetPaneColumns();
        }

        private void ResetPaneColumns()
        {
            SessionGrid.ColumnDefinitions[0].MinWidth = 160; SessionGrid.ColumnDefinitions[2].MinWidth = 160;
            SessionGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            SessionGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        }

        private void AnimateColumns(double fromL, double fromR, double toL, double toR, Action? done)
        {
            var gen = ++_animGen;
            _paneAnimating = done != null;   // only unsplitting keeps both sessions visible until the end
            var c0 = SessionGrid.ColumnDefinitions[0]; var c2 = SessionGrid.ColumnDefinitions[2];
            // columns never go below the minimum width (160): a native terminal must not be resized to almost zero width
            c0.Width = new GridLength(fromL, GridUnitType.Star); c2.Width = new GridLength(fromR, GridUnitType.Star);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            void Step(object? s, EventArgs e)
            {
                if (gen != _animGen) { CompositionTarget.Rendering -= Step; return; }
                var t = Math.Min(1, sw.Elapsed.TotalMilliseconds / 220);
                var k = 1 - Math.Pow(1 - t, 3);   // ease out towards the end
                c0.Width = new GridLength(Math.Max(0.0001, fromL + (toL - fromL) * k), GridUnitType.Star);
                c2.Width = new GridLength(Math.Max(0.0001, fromR + (toR - fromR) * k), GridUnitType.Star);
                if (t < 1) return;
                CompositionTarget.Rendering -= Step;
                _paneAnimating = false;
                ResetPaneColumns();
                done?.Invoke();
            }
            CompositionTarget.Rendering += Step;
        }

        // ---- click inside a pane: RDP/VNC/terminal clients are native windows and do not notify WPF, so the mouse is polled
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

        private void PaneTick()
        {
            var down = (GetAsyncKeyState(0x01) & 0x8000) != 0;
            var pressed = down && !_mouseWasDown;
            _mouseWasDown = down;
            if (!pressed || _paneL == null || _paneR == null) return;
            if (GetForegroundWindow() != new WindowInteropHelper(this).Handle) return;
            GetCursorPos(out var p);
            var pt = new Point(p.X, p.Y);
            foreach (var h in new[] { _paneL, _paneR })
            {
                if (!h.IsVisible || ReferenceEquals(h, Vm.ActiveSession)) continue;
                var tl = h.PointToScreen(new Point(0, 0));
                var rect = new Rect(tl, new Size(h.ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX, h.ActualHeight * VisualTreeHelper.GetDpi(this).DpiScaleY));
                if (rect.Contains(pt)) { Vm.ActivateSession(h); break; }
            }
        }

        // ---- dragging a tab onto another places the two sessions side by side
        private Point _tabDragStart;
        // the drag starts only from a press that began on this tab: WPF also sends "mouse moved" when the layout changes under a still cursor,
        // and with the left button held elsewhere (another window) a drag started by itself (seen in a hidden test: two tabs split on their own)
        private Button? _tabPressed;
        private void Tab_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) { _tabDragStart = e.GetPosition(null); _tabPressed = sender as Button; }

        private void Tab_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) { _tabPressed = null; return; }
            if (!ReferenceEquals(sender, _tabPressed) || sender is not Button { DataContext: MainTabItem { Host: { } host, IsSplit: false } }) return;
            var d = e.GetPosition(null) - _tabDragStart;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var src = (Button)sender;
            _tabPressed = null;
            StartGhost(src, ((MainTabItem)src.DataContext).Title);
            FadeTo(src, 0.35, 120);   // the tab being dragged stays in its place, faded: the "ghost" is the one that moves
            try { DragDrop.DoDragDrop(src, new DataObject("lemora.session", host.ConnectionId), DragDropEffects.Move); }
            finally { ClearDropHint(); ClearInsertHint(); StopGhost(); FadeTo(src, 1, 150); }   // even if the drop was cancelled
        }

        // ---- animations of the tabs (short; none if Windows animations are off: Settings > Accessibility > Visual effects)
        private static bool Animate => SystemParameters.ClientAreaAnimation;
        private static readonly System.Windows.Media.Animation.IEasingFunction EaseOut = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };

        private static System.Windows.Media.Animation.DoubleAnimation Anim(double? from, double to, int ms)
            => new() { From = from, To = to, Duration = TimeSpan.FromMilliseconds(Animate ? ms : 0), EasingFunction = EaseOut };

        private static void FadeTo(UIElement e, double to, int ms) => e.BeginAnimation(OpacityProperty, Anim(null, to, ms));

        /// <summary>position of every tab in the bar, by its session (or title): to slide them to their new place after a move</summary>
        private System.Collections.Generic.Dictionary<object, double> TabPositions()
        {
            var d = new System.Collections.Generic.Dictionary<object, double>();
            foreach (var b in TabButtons())
                if (TabKey(b) is { } k && !d.ContainsKey(k)) d[k] = b.TranslatePoint(new Point(0, 0), TabStrip).X;
            return d;
        }

        private static object? TabKey(Button b) => b.DataContext is MainTabItem t ? (object?)t.Host ?? t.Title : null;

        private System.Collections.Generic.IEnumerable<Button> TabButtons()
        {
            for (var i = 0; i < TabStrip.Items.Count; i++)
                if (TabStrip.ItemContainerGenerator.ContainerFromIndex(i) is DependencyObject c && FindButton(c) is { } b) yield return b;
        }

        private static Button? FindButton(DependencyObject o)
        {
            if (o is Button b) return b;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
                if (FindButton(VisualTreeHelper.GetChild(o, i)) is { } r) return r;
            return null;
        }

        /// <summary>
        /// FLIP: after the bar is rebuilt, every tab starts from where it was and slides to its new place;
        /// the moved tab also fades in with an accent glow, so the eye follows where it went
        /// </summary>
        private void SlideTabsFrom(System.Collections.Generic.Dictionary<object, double> before, HostBase moved)
        {
            if (!Animate) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                foreach (var b in TabButtons())
                {
                    if (TabKey(b) is not { } k || !before.TryGetValue(k, out var oldX)) continue;
                    var dx = oldX - b.TranslatePoint(new Point(0, 0), TabStrip).X;
                    if (Math.Abs(dx) < 0.5) continue;
                    var t = new TranslateTransform(dx, 0);
                    b.RenderTransform = t;
                    t.BeginAnimation(TranslateTransform.XProperty, Anim(dx, 0, 260));
                    if (ReferenceEquals(k, moved))
                    {
                        var glow = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 0, Opacity = 0.9, Color = (Color)FindResource("AccentMidColor") };
                        b.Effect = glow;
                        var fade = Anim(0.9, 0, 700); fade.BeginTime = TimeSpan.FromMilliseconds(200);
                        fade.Completed += (_, _) => { if (ReferenceEquals(b.Effect, glow)) b.Effect = null; };
                        glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, fade);
                    }
                }
            }), DispatcherPriority.Loaded);
        }

        // ---- layer over the whole window for the drag ghost and label (plain elements: no extra window, and it also works in the title bar)
        private Canvas? _overlay;

        private Canvas Overlay
        {
            get
            {
                if (_overlay == null && Content is Grid root)
                {
                    _overlay = new Canvas { IsHitTestVisible = false };
                    Panel.SetZIndex(_overlay, 9999);
                    Grid.SetRowSpan(_overlay, 99); Grid.SetColumnSpan(_overlay, 99);
                    root.Children.Add(_overlay);
                }
                return _overlay!;
            }
        }

        private static Border Chip(string text, double size, double opacity)
        {
            var t = new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis };
            t.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
            var b = new Border { Child = t, Padding = new Thickness(12, 5, 12, 5), CornerRadius = new CornerRadius(6), Opacity = opacity, IsHitTestVisible = false };
            b.SetResourceReference(Border.BackgroundProperty, "AccentMidBrush");
            return b;
        }

        // ---- "ghost" tab that follows the cursor while dragging
        private Border? _ghost;
        private Button? _ghostSrc;
        private Point _ghostOffset;

        private void StartGhost(Button src, string title)
        {
            StopGhost();
            var ov = Overlay;
            if (ov == null) return;
            // "ghost": a picture of the tab itself (live, VisualBrush), lifted with a shadow and a light grow; the label only if the tab cannot be drawn
            if (src.ActualWidth > 0 && src.ActualHeight > 0)
            {
                var scale = new ScaleTransform(0.92, 0.92);
                _ghost = new Border
                {
                    Width = src.ActualWidth, Height = src.ActualHeight, CornerRadius = new CornerRadius(6), IsHitTestVisible = false, Opacity = 0,
                    Background = new ImageBrush(Snapshot(src)) { Stretch = Stretch.Fill },
                    Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black },
                    RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = scale,
                };
                _ghost.SetResourceReference(Border.BorderBrushProperty, "AccentMidBrush");
                _ghost.BorderThickness = new Thickness(1);
                _ghost.BeginAnimation(OpacityProperty, Anim(0, 0.92, 140));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(0.92, 1.04, 160));
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(0.92, 1.04, 160));
                _ghostOffset = new Point(-src.ActualWidth / 2, -src.ActualHeight / 2 + 6);   // centred on the cursor, a little lower so the target stays visible
            }
            else { _ghost = Chip(title, 13, 0.9); _ghostOffset = new Point(14, 14); }
            Canvas.SetLeft(_ghost, -1000); Canvas.SetTop(_ghost, -1000);
            ov.Children.Add(_ghost);
            // DragOver only fires over elements that accept the drop (the tabs): GiveFeedback instead fires on every move, everywhere
            _ghostSrc = src; src.GiveFeedback += Ghost_GiveFeedback;
            MoveGhostToCursor();
        }

        /// <summary>still picture of the tab (taken before it is faded), at the screen's real pixels so it is not blurred</summary>
        private ImageSource Snapshot(FrameworkElement e)
        {
            var dpi = VisualTreeHelper.GetDpi(e);
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(e.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(e.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            var v = new DrawingVisual();
            using (var dc = v.RenderOpen()) dc.DrawRectangle(new VisualBrush(e), null, new Rect(0, 0, e.ActualWidth, e.ActualHeight));
            bmp.Render(v);
            bmp.Freeze();
            return bmp;
        }

        private void Ghost_GiveFeedback(object sender, GiveFeedbackEventArgs e) => MoveGhostToCursor();

        private void MoveGhostToCursor()
        {
            if (_ghost == null || _overlay == null || !GetCursorPos(out var p)) return;
            try
            {
                var pt = _overlay.PointFromScreen(new Point(p.X, p.Y));
                Canvas.SetLeft(_ghost, pt.X + _ghostOffset.X); Canvas.SetTop(_ghost, pt.Y + _ghostOffset.Y);
            }
            catch (InvalidOperationException) { }
        }

        private void StopGhost()
        {
            if (_ghostSrc != null) { _ghostSrc.GiveFeedback -= Ghost_GiveFeedback; _ghostSrc = null; }
            if (_ghost != null) { _overlay?.Children.Remove(_ghost); _ghost = null; }
        }

        // ---- target tab: blue glow and "Side by side" label while hovering over it
        private Border? _dropHint;
        private Button? _dropHintTarget;

        private void ShowDropHint(Button target)
        {
            if (ReferenceEquals(_dropHintTarget, target)) return;
            ClearDropHint();
            _dropHintTarget = target;
            var glow = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 0, Opacity = 0, Color = (Color)FindResource("AccentMidColor") };
            target.Effect = glow;
            glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 0.9, TimeSpan.FromMilliseconds(150)));
            var chip = Chip(IoC.Translate("session_split_drop_hint"), 12, 0);
            Overlay.Children.Add(chip);
            chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            try
            {
                var at = target.TranslatePoint(new Point(target.ActualWidth / 2, target.ActualHeight), Overlay);
                Canvas.SetLeft(chip, at.X - chip.DesiredSize.Width / 2); Canvas.SetTop(chip, at.Y + 4);
            }
            catch (InvalidOperationException) { }
            chip.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
            _dropHint = chip;
        }

        private void ClearDropHint()
        {
            if (_dropHint != null) { _overlay?.Children.Remove(_dropHint); _dropHint = null; }
            if (_dropHintTarget != null) { _dropHintTarget.Effect = null; _dropHintTarget = null; }
        }

        private void Tab_DragLeave(object sender, DragEventArgs e)
        {
            if (ReferenceEquals(sender, _dropHintTarget)) ClearDropHint();
            if (ReferenceEquals(sender, _insertTarget)) ClearInsertHint();
        }

        private HostBase? DraggedHost(DragEventArgs e)
            => e.Data.GetDataPresent("lemora.session") ? Vm.SessionHosts.FirstOrDefault(x => x.ConnectionId == (string)e.Data.GetData("lemora.session")) : null;

        // ---- where the drop goes: the outer quarter of a tab = move the tab there (order), the middle = side by side
        private enum DropKind { None, Before, After, Split }

        private DropKind DropKindAt(object sender, DragEventArgs e, out HostBase? src, out HostBase? target)
        {
            src = DraggedHost(e);
            target = (sender as Button)?.DataContext is MainTabItem { Host: { } t } ? t : null;
            if (src == null || target == null || ReferenceEquals(src, target) || ReferenceEquals(Vm.SplitPartner(src), target)) return DropKind.None;
            var b = (Button)sender;
            var x = e.GetPosition(b).X;
            var edge = b.ActualWidth * 0.25;
            if (x < edge) return DropKind.Before;
            if (x > b.ActualWidth - edge) return DropKind.After;
            return ((MainTabItem)b.DataContext).IsSplit ? (x < b.ActualWidth / 2 ? DropKind.Before : DropKind.After) : DropKind.Split;   // a split tab cannot take a third session
        }

        private void Tab_DragOver(object sender, DragEventArgs e)
        {
            var kind = DropKindAt(sender, e, out _, out _);
            e.Effects = kind == DropKind.None ? DragDropEffects.None : DragDropEffects.Move;
            if (kind == DropKind.Split) { ClearInsertHint(); ShowDropHint((Button)sender); }
            else if (kind is DropKind.Before or DropKind.After) { ClearDropHint(); ShowInsertHint((Button)sender, kind == DropKind.After); }
            else if (ReferenceEquals(sender, _dropHintTarget) || ReferenceEquals(sender, _insertTarget)) { ClearDropHint(); ClearInsertHint(); }
            e.Handled = true;
        }

        private void Tab_Drop(object sender, DragEventArgs e)
        {
            ClearDropHint(); ClearInsertHint();
            var kind = DropKindAt(sender, e, out var src, out var target);
            if (kind == DropKind.Split) Vm.MergeSessions(src!, target!);
            else if (kind is DropKind.Before or DropKind.After)
            {
                var before = TabPositions();
                Vm.MoveSessionTab(src!, target!, after: kind == DropKind.After);
                SlideTabsFrom(before, src!);
            }
            e.Handled = true;
        }

        // ---- insertion mark: an accent vertical line on the edge of the tab where the dragged one will go
        private Border? _insertLine;
        private Button? _insertTarget;
        private bool _insertAfter;

        private void ShowInsertHint(Button target, bool after)
        {
            if (ReferenceEquals(_insertTarget, target) && _insertAfter == after && _insertLine != null) return;
            ClearInsertHint();
            _insertTarget = target; _insertAfter = after;
            var grow = new ScaleTransform(1, 0.2);
            var line = new Border
            {
                Width = 3, Height = target.ActualHeight, CornerRadius = new CornerRadius(1.5), IsHitTestVisible = false, Opacity = 0,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = grow,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 0, Opacity = 0.8, Color = (Color)FindResource("AccentMidColor") },
            };
            line.SetResourceReference(Border.BackgroundProperty, "AccentMidBrush");
            Overlay.Children.Add(line);
            // it grows from the middle of the tab: the eye sees at once on which side it will go
            line.BeginAnimation(OpacityProperty, Anim(0, 1, 120));
            grow.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(0.2, 1, 160));
            try
            {
                var at = target.TranslatePoint(new Point(after ? target.ActualWidth + 1 : -4, 0), Overlay);   // in the gap between the tabs
                Canvas.SetLeft(line, at.X); Canvas.SetTop(line, at.Y);
            }
            catch (InvalidOperationException) { }
            _insertLine = line;
        }

        private void ClearInsertHint()
        {
            if (_insertLine != null) { _overlay?.Children.Remove(_insertLine); _insertLine = null; }
            _insertTarget = null;
        }
    }
}
