using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using MediaFontFamily = System.Windows.Media.FontFamily;
using MediaPen = System.Windows.Media.Pen;
using MediaPoint = System.Windows.Point;
using MediaSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace AppProxyGuard
{
    public enum ConditionKind
    {
        Checking,
        Ready,
        Warning
    }

    public class MonitorCondition
    {
        public ConditionKind Kind { get; private set; }
        public string Title { get; private set; }
        public string WarningKey { get; private set; }

        private MonitorCondition(ConditionKind kind, string title, string warningKey)
        {
            Kind = kind;
            Title = title;
            WarningKey = warningKey;
        }

        public static MonitorCondition Checking()
        {
            return new MonitorCondition(ConditionKind.Checking, "正在检查专用线路", null);
        }

        public static MonitorCondition Ready()
        {
            return new MonitorCondition(ConditionKind.Ready, "保护已就绪", null);
        }

        public static MonitorCondition Warning(string text, string key)
        {
            return new MonitorCondition(ConditionKind.Warning, text, key);
        }

        public MediaColor AccentColor(bool dark)
        {
            switch (Kind)
            {
                case ConditionKind.Ready:
                    return dark
                        ? MediaColor.FromRgb(87, 222, 174)
                        : MediaColor.FromRgb(10, 117, 87);
                case ConditionKind.Warning:
                    return dark
                        ? MediaColor.FromRgb(255, 173, 97)
                        : MediaColor.FromRgb(184, 84, 10);
                default:
                    return dark
                        ? MediaColor.FromRgb(156, 163, 175)
                        : MediaColor.FromRgb(107, 114, 128);
            }
        }

        public override bool Equals(object obj)
        {
            MonitorCondition other = obj as MonitorCondition;
            if (other == null) return false;
            return Kind == other.Kind
                && string.Equals(Title, other.Title, StringComparison.Ordinal)
                && string.Equals(WarningKey, other.WarningKey, StringComparison.Ordinal);
        }

        public override int GetHashCode()
        {
            return (int)Kind ^ (Title != null ? Title.GetHashCode() : 0) ^ (WarningKey != null ? WarningKey.GetHashCode() : 0);
        }
    }

    public class IpChangeProposal
    {
        public string AppId { get; set; }
        public string AppName { get; set; }
        public string Ip { get; set; }
        public string Pinned { get; set; }
    }

    internal static class ThemePalette
    {
        public static bool IsDarkMode()
        {
            try
            {
                object val = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1);
                if (val is int) return ((int)val) == 0;
            }
            catch
            {
            }
            return false;
        }

        public static MediaSolidColorBrush Brush(byte a, byte r, byte g, byte b)
        {
            MediaSolidColorBrush br = new MediaSolidColorBrush(MediaColor.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        public static MediaSolidColorBrush Brush(MediaColor color, double opacity)
        {
            byte a = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(opacity * 255.0)));
            MediaSolidColorBrush br = new MediaSolidColorBrush(MediaColor.FromArgb(a, color.R, color.G, color.B));
            br.Freeze();
            return br;
        }

        public static MediaColor Blend(MediaColor baseColor, MediaColor tint, double amount)
        {
            double inv = 1.0 - amount;
            byte r = (byte)Math.Round(baseColor.R * inv + tint.R * amount);
            byte g = (byte)Math.Round(baseColor.G * inv + tint.G * amount);
            byte b = (byte)Math.Round(baseColor.B * inv + tint.B * amount);
            return MediaColor.FromArgb(baseColor.A, r, g, b);
        }

        public static MediaFontFamily UiFont
        {
            get { return new MediaFontFamily("Microsoft YaHei UI, Segoe UI"); }
        }

        public static MediaFontFamily MonoFont
        {
            get { return new MediaFontFamily("Cascadia Mono, Consolas, Courier New"); }
        }
    }

    internal static class VectorIcons
    {
        public static UIElement Shield(ConditionKind kind, MediaBrush stroke, double size)
        {
            Canvas canvas = new Canvas();
            canvas.Width = size;
            canvas.Height = size;

            Viewbox vb = new Viewbox();
            vb.Width = size;
            vb.Height = size;
            vb.Stretch = Stretch.Uniform;

            Canvas inner = new Canvas();
            inner.Width = 24;
            inner.Height = 24;

            System.Windows.Shapes.Path outline = new System.Windows.Shapes.Path();
            outline.Data = Geometry.Parse("M12,2.5 L4.5,5.5 L4.5,11.6 C4.5,16.5 7.7,20.3 12,21.8 C16.3,20.3 19.5,16.5 19.5,11.6 L19.5,5.5 Z");
            outline.Stroke = stroke;
            outline.StrokeThickness = 2.0;
            outline.StrokeLineJoin = PenLineJoin.Round;
            outline.StrokeStartLineCap = PenLineCap.Round;
            outline.StrokeEndLineCap = PenLineCap.Round;
            inner.Children.Add(outline);

            if (kind == ConditionKind.Ready)
            {
                System.Windows.Shapes.Path check = new System.Windows.Shapes.Path();
                check.Data = Geometry.Parse("M8.6,12.2 L11.0,14.6 L15.7,9.6");
                check.Stroke = stroke;
                check.StrokeThickness = 2.1;
                check.StrokeLineJoin = PenLineJoin.Round;
                check.StrokeStartLineCap = PenLineCap.Round;
                check.StrokeEndLineCap = PenLineCap.Round;
                inner.Children.Add(check);
            }
            else if (kind == ConditionKind.Warning)
            {
                System.Windows.Shapes.Path line = new System.Windows.Shapes.Path();
                line.Data = Geometry.Parse("M12,7.8 L12,13.0");
                line.Stroke = stroke;
                line.StrokeThickness = 2.1;
                line.StrokeStartLineCap = PenLineCap.Round;
                line.StrokeEndLineCap = PenLineCap.Round;
                inner.Children.Add(line);

                Ellipse dot = new Ellipse();
                dot.Width = 2.3;
                dot.Height = 2.3;
                dot.Fill = stroke;
                Canvas.SetLeft(dot, 10.85);
                Canvas.SetTop(dot, 15.2);
                inner.Children.Add(dot);
            }

            vb.Child = inner;
            return vb;
        }

        public static UIElement Refresh(MediaBrush stroke, double size)
        {
            Viewbox vb = new Viewbox();
            vb.Width = size;
            vb.Height = size;
            vb.Stretch = Stretch.Uniform;

            Canvas c = new Canvas();
            c.Width = 24;
            c.Height = 24;

            System.Windows.Shapes.Path arc = new System.Windows.Shapes.Path();
            arc.Data = Geometry.Parse("M19.2,12 A7.2,7.2 0 1,1 16.9,6.7 M16.9,3.4 L17.3,7.1 L13.6,7.4");
            arc.Stroke = stroke;
            arc.StrokeThickness = 2.0;
            arc.StrokeStartLineCap = PenLineCap.Round;
            arc.StrokeEndLineCap = PenLineCap.Round;
            arc.StrokeLineJoin = PenLineJoin.Round;
            c.Children.Add(arc);

            vb.Child = c;
            return vb;
        }

        public static UIElement Nodes(MediaBrush stroke, double size)
        {
            Viewbox vb = new Viewbox();
            vb.Width = size;
            vb.Height = size;
            vb.Stretch = Stretch.Uniform;

            Canvas c = new Canvas();
            c.Width = 24;
            c.Height = 24;

            System.Windows.Shapes.Path lines = new System.Windows.Shapes.Path();
            lines.Data = Geometry.Parse("M7.2,8.0 L16.8,8.0 M6.8,9.4 L11.0,16.5 M17.2,9.4 L13.0,16.5");
            lines.Stroke = stroke;
            lines.StrokeThickness = 1.6;
            lines.StrokeDashArray = new DoubleCollection(new[] { 1.4, 1.4 });
            c.Children.Add(lines);

            double[][] pts = new[] { new[] { 4.2, 5.2 }, new[] { 15.8, 5.2 }, new[] { 10.0, 15.6 } };
            foreach (double[] pt in pts)
            {
                Ellipse e = new Ellipse();
                e.Width = 4.4;
                e.Height = 4.4;
                e.Stroke = stroke;
                e.StrokeThickness = 1.8;
                Canvas.SetLeft(e, pt[0]);
                Canvas.SetTop(e, pt[1]);
                c.Children.Add(e);
            }

            vb.Child = c;
            return vb;
        }

        public static UIElement Globe(MediaBrush stroke, double size)
        {
            Viewbox vb = new Viewbox();
            vb.Width = size;
            vb.Height = size;
            vb.Stretch = Stretch.Uniform;

            Canvas c = new Canvas();
            c.Width = 24;
            c.Height = 24;

            System.Windows.Shapes.Path p = new System.Windows.Shapes.Path();
            p.Data = Geometry.Parse("M12,3 A9,9 0 1,0 12,21 A9,9 0 1,0 12,3 Z M3.5,12 L20.5,12 M5.2,7.8 L18.8,7.8 M5.2,16.2 L18.8,16.2 M12,3 C9.2,6.2 9.2,17.8 12,21 M12,3 C14.8,6.2 14.8,17.8 12,21");
            p.Stroke = stroke;
            p.StrokeThickness = 1.6;
            c.Children.Add(p);

            vb.Child = c;
            return vb;
        }

        public static UIElement Copy(MediaBrush stroke, double size)
        {
            Viewbox vb = new Viewbox();
            vb.Width = size;
            vb.Height = size;
            vb.Stretch = Stretch.Uniform;

            Canvas c = new Canvas();
            c.Width = 24;
            c.Height = 24;

            System.Windows.Shapes.Path back = new System.Windows.Shapes.Path();
            back.Data = Geometry.Parse("M15.5,6.5 L15.5,4.8 C15.5,3.8 14.7,3 13.7,3 L5.8,3 C4.8,3 4,3.8 4,4.8 L4,14.7 C4,15.7 4.8,16.5 5.8,16.5 L7.5,16.5");
            back.Stroke = stroke;
            back.StrokeThickness = 1.8;
            back.StrokeStartLineCap = PenLineCap.Round;
            back.StrokeEndLineCap = PenLineCap.Round;
            c.Children.Add(back);

            System.Windows.Shapes.Path front = new System.Windows.Shapes.Path();
            front.Data = Geometry.Parse("M10.3,7.5 L18.2,7.5 C19.2,7.5 20,8.3 20,9.3 L20,19.2 C20,20.2 19.2,21 18.2,21 L10.3,21 C9.3,21 8.5,20.2 8.5,19.2 L8.5,9.3 C8.5,8.3 9.3,7.5 10.3,7.5 Z");
            front.Stroke = stroke;
            front.StrokeThickness = 1.8;
            c.Children.Add(front);

            vb.Child = c;
            return vb;
        }

        public static UIElement Check(MediaBrush stroke, double size)
        {
            Viewbox vb = new Viewbox();
            vb.Width = size;
            vb.Height = size;
            vb.Stretch = Stretch.Uniform;

            Canvas c = new Canvas();
            c.Width = 24;
            c.Height = 24;

            System.Windows.Shapes.Path p = new System.Windows.Shapes.Path();
            p.Data = Geometry.Parse("M5.5,12.8 L10.0,17.2 L18.8,7.4");
            p.Stroke = stroke;
            p.StrokeThickness = 2.3;
            p.StrokeStartLineCap = PenLineCap.Round;
            p.StrokeEndLineCap = PenLineCap.Round;
            p.StrokeLineJoin = PenLineJoin.Round;
            c.Children.Add(p);

            vb.Child = c;
            return vb;
        }

        public static UIElement VmMonitor(MediaBrush stroke, double size)
        {
            Viewbox vb = new Viewbox();
            vb.Width = size;
            vb.Height = size;
            vb.Stretch = Stretch.Uniform;

            Canvas c = new Canvas();
            c.Width = 24;
            c.Height = 24;

            System.Windows.Shapes.Path screen = new System.Windows.Shapes.Path();
            screen.Data = Geometry.Parse("M4.2,5.0 L19.8,5.0 C20.7,5.0 21.5,5.8 21.5,6.7 L21.5,15.3 C21.5,16.2 20.7,17.0 19.8,17.0 L4.2,17.0 C3.3,17.0 2.5,16.2 2.5,15.3 L2.5,6.7 C2.5,5.8 3.3,5.0 4.2,5.0 Z M8.5,20.2 L15.5,20.2 M12.0,17.0 L12.0,20.2");
            screen.Stroke = stroke;
            screen.StrokeThickness = 1.9;
            screen.StrokeStartLineCap = PenLineCap.Round;
            screen.StrokeEndLineCap = PenLineCap.Round;
            screen.StrokeLineJoin = PenLineJoin.Round;
            c.Children.Add(screen);

            vb.Child = c;
            return vb;
        }

        public static UIElement Play(MediaBrush fill, double size)
        {
            Viewbox vb = new Viewbox();
            vb.Width = size;
            vb.Height = size;
            vb.Stretch = Stretch.Uniform;

            Canvas c = new Canvas();
            c.Width = 24;
            c.Height = 24;

            System.Windows.Shapes.Path p = new System.Windows.Shapes.Path();
            p.Data = Geometry.Parse("M7.5,4.8 L19.5,12.0 L7.5,19.2 Z");
            p.Fill = fill;
            c.Children.Add(p);

            vb.Child = c;
            return vb;
        }

        public static UIElement Info(MediaBrush stroke, double size)
        {
            Viewbox vb = new Viewbox();
            vb.Width = size;
            vb.Height = size;
            vb.Stretch = Stretch.Uniform;

            Canvas c = new Canvas();
            c.Width = 24;
            c.Height = 24;

            System.Windows.Shapes.Path p = new System.Windows.Shapes.Path();
            p.Data = Geometry.Parse("M12,3 A9,9 0 1,0 12,21 A9,9 0 1,0 12,3 Z M12,11 L12,16.2");
            p.Stroke = stroke;
            p.StrokeThickness = 1.9;
            p.StrokeStartLineCap = PenLineCap.Round;
            p.StrokeEndLineCap = PenLineCap.Round;
            c.Children.Add(p);

            Ellipse dot = new Ellipse();
            dot.Width = 2.2;
            dot.Height = 2.2;
            dot.Fill = stroke;
            Canvas.SetLeft(dot, 10.9);
            Canvas.SetTop(dot, 7.2);
            c.Children.Add(dot);

            vb.Child = c;
            return vb;
        }
    }

    internal static class WindowExStyles
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        public static void ApplyOverlayStyle(Window window, bool clickThrough)
        {
            WindowInteropHelper helper = new WindowInteropHelper(window);
            IntPtr hwnd = helper.Handle;
            if (hwnd == IntPtr.Zero) return;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            if (clickThrough) ex |= WS_EX_TRANSPARENT;
            else ex &= ~WS_EX_TRANSPARENT;
            SetWindowLong(hwnd, GWL_EXSTYLE, ex);
        }
    }

    internal static class AppIconCache
    {
        private static readonly Dictionary<string, ImageSource> Cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static ImageSource GetIcon(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return null;
            ImageSource cached;
            if (Cache.TryGetValue(exePath, out cached)) return cached;
            if (!File.Exists(exePath)) return null;
            try
            {
                using (Icon icon = Icon.ExtractAssociatedIcon(exePath))
                {
                    if (icon == null) return null;
                    BitmapSource src = Imaging.CreateBitmapSourceFromHIcon(
                        icon.Handle,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(48, 48));
                    src.Freeze();
                    Cache[exePath] = src;
                    return src;
                }
            }
            catch
            {
                return null;
            }
        }
    }

    internal class EdgeTabWindow : Window
    {
        public const double TabWidth = 20.0;
        public const double TabHeight = 50.0;

        private readonly Border _pill;
        private readonly ContentPresenter _iconHost;

        public EdgeTabWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = System.Windows.Media.Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Width = TabWidth;
            Height = TabHeight;

            _iconHost = new ContentPresenter();
            _iconHost.HorizontalAlignment = HorizontalAlignment.Center;
            _iconHost.VerticalAlignment = VerticalAlignment.Center;

            _pill = new Border();
            _pill.CornerRadius = new CornerRadius(9, 0, 0, 9);
            _pill.BorderThickness = new Thickness(1, 1, 0, 1);
            _pill.Child = _iconHost;
            Content = _pill;

            SourceInitialized += delegate { WindowExStyles.ApplyOverlayStyle(this, true); };
            UpdateVisual(MonitorCondition.Checking(), false);
        }

        public void UpdateVisual(MonitorCondition condition, bool expanded)
        {
            bool dark = ThemePalette.IsDarkMode();
            MediaColor accent = condition.AccentColor(dark);
            bool isWarning = condition.WarningKey != null;

            MediaColor baseBg = dark
                ? MediaColor.FromArgb(236, 36, 40, 48)
                : MediaColor.FromArgb(240, 244, 247, 248);
            MediaColor fill = (expanded || isWarning)
                ? ThemePalette.Blend(baseBg, accent, dark ? 0.18 : 0.12)
                : baseBg;

            _pill.Background = new MediaSolidColorBrush(fill);
            _pill.BorderBrush = (expanded || isWarning)
                ? ThemePalette.Brush(accent, dark ? 0.45 : 0.36)
                : (dark ? ThemePalette.Brush(46, 255, 255, 255) : ThemePalette.Brush(38, 0, 0, 0));

            _iconHost.Content = VectorIcons.Shield(condition.Kind, new MediaSolidColorBrush(accent), 13.0);
        }
    }

    internal class RouteShelfWindow : Window
    {
        public const double PanelWidth = 400.0;
        public const double ShadowPadLeft = 18.0;
        public const double ShadowPadTop = 14.0;
        public const double ShadowPadRight = 10.0;
        public const double ShadowPadBottom = 18.0;

        private readonly MonitorModel _model;
        private readonly Border _shell;
        private readonly StackPanel _rootStack;
        private readonly TranslateTransform _slideTransform;

        private IpChangeProposal _proposal;
        private readonly Dictionary<string, DateTime> _copiedUntil = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly DispatcherTimer _copyResetTimer;

        public Action OnEscapePressed;
        public Action<double> OnContentHeightChanged;

        public RouteShelfWindow(MonitorModel model)
        {
            _model = model;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = System.Windows.Media.Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.Height;
            Width = PanelWidth + ShadowPadLeft + ShadowPadRight;
            FontFamily = ThemePalette.UiFont;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

            _slideTransform = new TranslateTransform(0, 0);

            _rootStack = new StackPanel();
            _rootStack.Orientation = Orientation.Vertical;

            _shell = new Border();
            _shell.Width = PanelWidth;
            _shell.CornerRadius = new CornerRadius(20);
            _shell.BorderThickness = new Thickness(1);
            _shell.Padding = new Thickness(16);
            _shell.Margin = new Thickness(ShadowPadLeft, ShadowPadTop, ShadowPadRight, ShadowPadBottom);
            _shell.RenderTransform = _slideTransform;
            _shell.Child = _rootStack;

            Content = _shell;

            SourceInitialized += delegate { WindowExStyles.ApplyOverlayStyle(this, false); };

            PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape)
                {
                    if (_proposal != null)
                    {
                        _proposal = null;
                        Render();
                    }
                    else if (OnEscapePressed != null)
                    {
                        OnEscapePressed();
                    }
                    e.Handled = true;
                }
                else if (e.Key == Key.R && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    _model.Refresh();
                    e.Handled = true;
                }
            };

            SizeChanged += delegate
            {
                if (OnContentHeightChanged != null && ActualHeight > 0)
                {
                    OnContentHeightChanged(ActualHeight);
                }
            };

            _copyResetTimer = new DispatcherTimer();
            _copyResetTimer.Interval = TimeSpan.FromMilliseconds(250);
            _copyResetTimer.Tick += delegate
            {
                DateTime now = DateTime.UtcNow;
                List<string> expired = _copiedUntil.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList();
                if (expired.Count > 0)
                {
                    foreach (string k in expired) _copiedUntil.Remove(k);
                    Render();
                }
                if (_copiedUntil.Count == 0) _copyResetTimer.Stop();
            };

            Render();
        }

        public void ClearProposal()
        {
            if (_proposal != null)
            {
                _proposal = null;
                Render();
            }
        }

        public double LogicalPanelHeight
        {
            get
            {
                _shell.Measure(new System.Windows.Size(Width, double.PositiveInfinity));
                double desired = _shell.DesiredSize.Height;
                if (desired > 0 && !double.IsInfinity(desired) && !double.IsNaN(desired))
                {
                    return Math.Ceiling(desired);
                }
                return ActualHeight > 0 ? Math.Ceiling(ActualHeight) : 340.0;
            }
        }

        public void AnimateShow()
        {
            BeginAnimation(OpacityProperty, null);
            _slideTransform.BeginAnimation(TranslateTransform.XProperty, null);

            Opacity = 0.0;
            _slideTransform.X = 12.0;

            DoubleAnimation fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180));
            fade.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            DoubleAnimation slide = new DoubleAnimation(12.0, 0.0, TimeSpan.FromMilliseconds(180));
            slide.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };

            BeginAnimation(OpacityProperty, fade);
            _slideTransform.BeginAnimation(TranslateTransform.XProperty, slide);
        }

        public void AnimateHide(Action onComplete)
        {
            DoubleAnimation fade = new DoubleAnimation(Opacity, 0.0, TimeSpan.FromMilliseconds(130));
            fade.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn };
            DoubleAnimation slide = new DoubleAnimation(_slideTransform.X, 10.0, TimeSpan.FromMilliseconds(130));
            slide.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn };
            fade.Completed += delegate
            {
                if (onComplete != null) onComplete();
            };
            BeginAnimation(OpacityProperty, fade);
            _slideTransform.BeginAnimation(TranslateTransform.XProperty, slide);
        }

        public void Render()
        {
            bool dark = ThemePalette.IsDarkMode();
            MonitorCondition cond = _model.Condition;
            MediaColor accent = cond.AccentColor(dark);

            MediaSolidColorBrush primaryText = dark
                ? ThemePalette.Brush(242, 245, 248, 250)
                : ThemePalette.Brush(240, 24, 28, 32);
            MediaSolidColorBrush secondaryText = dark
                ? ThemePalette.Brush(178, 198, 205, 214)
                : ThemePalette.Brush(168, 52, 60, 70);
            MediaSolidColorBrush tertiaryText = dark
                ? ThemePalette.Brush(130, 175, 185, 195)
                : ThemePalette.Brush(125, 70, 78, 88);

            _shell.Background = dark
                ? ThemePalette.Brush(244, 30, 34, 41)
                : ThemePalette.Brush(246, 244, 247, 248);
            _shell.BorderBrush = dark
                ? ThemePalette.Brush(36, 255, 255, 255)
                : ThemePalette.Brush(28, 0, 0, 0);
            _shell.Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 22,
                ShadowDepth = 4,
                Direction = 270,
                Opacity = dark ? 0.42 : 0.13
            };

            _rootStack.Children.Clear();
            _rootStack.Children.Add(BuildHeader(dark, cond, accent, primaryText, secondaryText, tertiaryText));
            _rootStack.Children.Add(BuildProtectedSection(dark, accent, primaryText, secondaryText));
            _rootStack.Children.Add(BuildGlobalSection(dark, primaryText, secondaryText));
        }

        private UIElement BuildHeader(bool dark, MonitorCondition cond, MediaColor accent,
            MediaBrush primaryText, MediaBrush secondaryText, MediaBrush tertiaryText)
        {
            Grid grid = new Grid();
            grid.Margin = new Thickness(0, 0, 0, 14);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border badge = new Border();
            badge.Width = 34;
            badge.Height = 34;
            badge.CornerRadius = new CornerRadius(10);
            badge.Background = ThemePalette.Brush(accent, dark ? 0.16 : 0.11);
            badge.BorderBrush = ThemePalette.Brush(accent, dark ? 0.28 : 0.20);
            badge.BorderThickness = new Thickness(1);
            badge.Child = VectorIcons.Shield(cond.Kind, new MediaSolidColorBrush(accent), 18);
            badge.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(badge, 0);
            grid.Children.Add(badge);

            StackPanel titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            TextBlock titleText = new TextBlock
            {
                Text = "代理监控",
                FontSize = 15.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryText
            };
            TextBlock subText = new TextBlock
            {
                Text = _model.HeaderSummary,
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = _model.Apps.Count == 0 ? secondaryText : new MediaSolidColorBrush(accent),
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = _model.HeaderSummary,
                Margin = new Thickness(0, 1.5, 0, 0)
            };
            titles.Children.Add(titleText);
            titles.Children.Add(subText);
            Grid.SetColumn(titles, 1);
            grid.Children.Add(titles);

            StackPanel right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };

            string stamp = null;
            if (_model.Reading)
            {
                stamp = "刷新中…";
            }
            else if (_model.Global.Time.HasValue)
            {
                stamp = _model.Global.Time.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            }
            if (!string.IsNullOrEmpty(stamp))
            {
                TextBlock timeTb = new TextBlock
                {
                    Text = stamp,
                    FontSize = 10.5,
                    FontFamily = _model.Reading ? ThemePalette.UiFont : ThemePalette.MonoFont,
                    Foreground = tertiaryText,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                right.Children.Add(timeTb);
            }

            Button refreshBtn = CreateIconButton(
                VectorIcons.Refresh(secondaryText, 13.5),
                28, 28, dark,
                _model.Global.Time.HasValue
                    ? ("上次刷新于 " + _model.Global.Time.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "，点击立即刷新")
                    : "刷新状态",
                !_model.Reading,
                delegate { _model.Refresh(); });
            right.Children.Add(refreshBtn);

            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
            return grid;
        }

        private UIElement BuildProtectedSection(bool dark, MediaColor accent, MediaBrush primaryText, MediaBrush secondaryText)
        {
            StackPanel section = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };

            Grid header = new Grid { Margin = new Thickness(2, 0, 2, 8) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock secTitle = new TextBlock
            {
                Text = "受保护应用",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = secondaryText,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(secTitle, 0);
            header.Children.Add(secTitle);

            Border countPill = new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = dark ? ThemePalette.Brush(26, 255, 255, 255) : ThemePalette.Brush(18, 0, 0, 0),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = _model.Apps.Count.ToString(CultureInfo.InvariantCulture),
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    FontFamily = ThemePalette.MonoFont,
                    Foreground = secondaryText
                }
            };
            Grid.SetColumn(countPill, 1);
            header.Children.Add(countPill);

            if (_model.Apps.Count > 0)
            {
                TextBlock readyText = new TextBlock
                {
                    Text = string.Format(CultureInfo.InvariantCulture, "{0}/{1} 就绪", _model.ReadyCount, _model.Apps.Count),
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    Foreground = _model.WarningApps.Count == 0 ? secondaryText : new MediaSolidColorBrush(accent),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(readyText, 3);
                header.Children.Add(readyText);
            }

            section.Children.Add(header);

            if (_model.Apps.Count == 0)
            {
                Border empty = new Border
                {
                    CornerRadius = new CornerRadius(12),
                    Background = dark ? ThemePalette.Brush(12, 255, 255, 255) : ThemePalette.Brush(9, 0, 0, 0),
                    BorderBrush = dark ? ThemePalette.Brush(22, 255, 255, 255) : ThemePalette.Brush(20, 0, 0, 0),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(13, 12, 13, 12),
                    Child = new TextBlock
                    {
                        Text = "暂未配置受保护应用",
                        FontSize = 12,
                        Foreground = secondaryText
                    }
                };
                section.Children.Add(empty);
                return section;
            }

            StackPanel cards = new StackPanel();
            for (int i = 0; i < _model.Apps.Count; i++)
            {
                UIElement card = BuildAppCard(_model.Apps[i], dark, primaryText, secondaryText);
                if (i > 0)
                {
                    ((FrameworkElement)card).Margin = new Thickness(0, 10, 0, 0);
                }
                cards.Children.Add(card);
            }

            if (_model.Apps.Count > 3)
            {
                ScrollViewer sv = new ScrollViewer
                {
                    MaxHeight = 420,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = cards
                };
                section.Children.Add(sv);
            }
            else
            {
                section.Children.Add(cards);
            }

            return section;
        }

        private UIElement BuildAppCard(ProtectedAppState app, bool dark, MediaBrush primaryText, MediaBrush secondaryText)
        {
            MonitorCondition cond = app.Condition;
            MediaColor accent = cond.AccentColor(dark);
            MediaSolidColorBrush accentBrush = new MediaSolidColorBrush(accent);
            bool isWarning = cond.WarningKey != null;

            MediaColor cardBase = dark
                ? MediaColor.FromArgb(255, 38, 43, 52)
                : MediaColor.FromArgb(236, 255, 255, 255);
            MediaColor cardFill = ThemePalette.Blend(cardBase, accent,
                dark ? (isWarning ? 0.11 : 0.07) : (isWarning ? 0.07 : 0.04));

            Grid wrapper = new Grid();

            Border card = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = new MediaSolidColorBrush(cardFill),
                BorderBrush = ThemePalette.Brush(accent, dark ? (isWarning ? 0.34 : 0.24) : (isWarning ? 0.28 : 0.20)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 11, 13, 11)
            };

            StackPanel body = new StackPanel();

            // 1. Card header
            body.Children.Add(BuildAppCardHeader(app, dark, accent, accentBrush, primaryText));

            // Divider
            body.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(0, 9, 0, 9),
                Background = dark ? ThemePalette.Brush(22, 255, 255, 255) : ThemePalette.Brush(16, 0, 0, 0)
            });

            // 2. Exit block
            Protection health = app.Protection;
            ExitIp exit = health.Exit;
            string lastKnown = exit == null ? health.FallbackIp : null;

            Grid exitHeader = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            exitHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            exitHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            exitHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel leftLbl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            UIElement nodesIcon = VectorIcons.Nodes(accentBrush, 12.5);
            ((FrameworkElement)nodesIcon).Margin = new Thickness(0, 0, 5, 0);
            leftLbl.Children.Add(nodesIcon);
            leftLbl.Children.Add(new TextBlock
            {
                Text = health.State == "ip_changed" ? "新出口" : "专用出口",
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = secondaryText,
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(leftLbl, 0);
            exitHeader.Children.Add(leftLbl);

            string badgeText = exit != null ? exit.Location : (!string.IsNullOrEmpty(lastKnown) ? "上次确认" : null);
            if (!string.IsNullOrEmpty(badgeText))
            {
                Border locPill = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Background = ThemePalette.Brush(accent, dark ? 0.16 : 0.10),
                    Padding = new Thickness(7, 2, 7, 2),
                    Child = new TextBlock
                    {
                        Text = badgeText,
                        FontSize = 11,
                        FontWeight = FontWeights.Medium,
                        Foreground = accentBrush
                    }
                };
                Grid.SetColumn(locPill, 2);
                exitHeader.Children.Add(locPill);
            }
            body.Children.Add(exitHeader);

            string displayIp = exit != null ? exit.Ip : lastKnown;
            string placeholder = health.State == "starting" ? "检测中…" : "未测得";
            body.Children.Add(BuildIpLine(displayIp, placeholder, true, lastKnown != null, dark, primaryText, secondaryText, "app:" + app.Id));

            // 3. Telemetry row
            body.Children.Add(BuildTelemetryRow(app, accentBrush, secondaryText));

            // 4. Previous pinned IP banner
            if (!health.Ready && exit != null && !string.IsNullOrEmpty(health.PinnedIp))
            {
                Border pinBox = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = ThemePalette.Brush(accent, dark ? 0.14 : 0.09),
                    Padding = new Thickness(9, 6, 9, 6),
                    Margin = new Thickness(0, 9, 0, 0)
                };
                StackPanel sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new TextBlock
                {
                    Text = "原固定 IP  ",
                    FontSize = 11.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = accentBrush
                });
                sp.Children.Add(new TextBlock
                {
                    Text = health.PinnedIp,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    FontFamily = ThemePalette.MonoFont,
                    Foreground = accentBrush
                });
                pinBox.Child = sp;
                body.Children.Add(pinBox);
            }

            // 5. Inline IP change confirmation
            if (_proposal != null && string.Equals(_proposal.AppId, app.Id, StringComparison.Ordinal))
            {
                body.Children.Add(BuildConfirmationBox(_proposal, dark, accent, primaryText, secondaryText));
            }

            // 6. Info message
            if (!string.IsNullOrEmpty(app.Message))
            {
                DockPanel msgRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
                UIElement infoIcon = VectorIcons.Info(secondaryText, 12.5);
                ((FrameworkElement)infoIcon).Margin = new Thickness(0, 2, 6, 0);
                ((FrameworkElement)infoIcon).VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(infoIcon, Dock.Left);
                msgRow.Children.Add(infoIcon);
                msgRow.Children.Add(new TextBlock
                {
                    Text = app.Message,
                    FontSize = 11.5,
                    Foreground = secondaryText,
                    TextWrapping = TextWrapping.Wrap
                });
                body.Children.Add(msgRow);
            }

            card.Child = body;
            wrapper.Children.Add(card);

            // Left accent capsule indicator
            Border leftBar = new Border
            {
                Width = 2.5,
                CornerRadius = new CornerRadius(1.5),
                Background = ThemePalette.Brush(accent, 0.84),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(1, 15, 0, 15),
                IsHitTestVisible = false
            };
            wrapper.Children.Add(leftBar);

            return wrapper;
        }

        private UIElement BuildAppCardHeader(ProtectedAppState app, bool dark, MediaColor accent,
            MediaSolidColorBrush accentBrush, MediaBrush primaryText)
        {
            Grid row = new Grid { MinHeight = 26 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // App icon
            Border iconBox = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = dark ? ThemePalette.Brush(36, 255, 255, 255) : ThemePalette.Brush(26, 0, 0, 0),
                Background = dark ? ThemePalette.Brush(20, 255, 255, 255) : ThemePalette.Brush(255, 255, 255, 255),
                Margin = new Thickness(0, 0, 8, 0),
                ClipToBounds = true
            };
            ImageSource appImg = app.Profile.IsHyperV ? null : AppIconCache.GetIcon(app.Profile.ExecutablePath);
            if (appImg != null)
            {
                System.Windows.Controls.Image img = new System.Windows.Controls.Image
                {
                    Source = appImg,
                    Width = 20,
                    Height = 20,
                    Stretch = Stretch.Uniform
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                iconBox.Child = img;
            }
            else if (app.Profile.IsHyperV)
            {
                iconBox.Background = ThemePalette.Brush(accent, dark ? 0.16 : 0.11);
                iconBox.Child = VectorIcons.VmMonitor(accentBrush, 14);
            }
            else
            {
                iconBox.Background = ThemePalette.Brush(accent, dark ? 0.16 : 0.11);
                iconBox.Child = VectorIcons.Shield(app.Condition.Kind, accentBrush, 13);
            }
            Grid.SetColumn(iconBox, 0);
            row.Children.Add(iconBox);

            // Name
            TextBlock nameTb = new TextBlock
            {
                Text = app.Profile.Name,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryText,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            Grid.SetColumn(nameTb, 1);
            row.Children.Add(nameTb);

            // Status pill
            StackPanel pillContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            pillContent.Children.Add(new Ellipse
            {
                Width = 5.5,
                Height = 5.5,
                Fill = accentBrush,
                Margin = new Thickness(0, 0, 4.5, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            pillContent.Children.Add(new TextBlock
            {
                Text = app.StatusBadge,
                FontSize = 10.5,
                FontWeight = FontWeights.Medium,
                Foreground = accentBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            Border statusPill = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = ThemePalette.Brush(accent, dark ? 0.16 : 0.10),
                Padding = new Thickness(7, 2.5, 7, 2.5),
                VerticalAlignment = VerticalAlignment.Center,
                Child = pillContent
            };
            Grid.SetColumn(statusPill, 2);
            row.Children.Add(statusPill);

            // Context action button
            UIElement actionBtn = null;
            Protection health = app.Protection;
            AppTraffic traffic = app.Traffic;
            string appId = app.Id;

            if (health.State == "ip_changed" && !string.IsNullOrEmpty(health.Ip) && !string.IsNullOrEmpty(health.PinnedIp))
            {
                if (_proposal == null || _proposal.AppId != appId)
                {
                    string ip = health.Ip;
                    string pin = health.PinnedIp;
                    actionBtn = CreateAccentPillButton("确认新 IP", null, accent, dark, true, "确认并切换到新出口 IP",
                        delegate
                        {
                            _proposal = new IpChangeProposal { AppId = appId, AppName = app.Profile.Name, Ip = ip, Pinned = pin };
                            Render();
                        });
                }
            }
            else if (traffic.Running && !traffic.ProtectedLaunch)
            {
                if (!app.Profile.IsHyperV)
                {
                    MediaBrush fg = dark ? ThemePalette.Brush(230, 15, 18, 22) : ThemePalette.Brush(255, 255, 255, 255);
                    actionBtn = CreateAccentPillButton("保护重启", VectorIcons.Refresh(fg, 10.5), accent, dark, app.CanOpen,
                        "安全退出当前未受保护进程，并通过专用代理重启 " + app.Profile.Name,
                        delegate { _model.RestartProtected(appId); });
                }
            }
            else if (!traffic.Running)
            {
                string btnText = app.Profile.IsHyperV ? "管理器" : "启动";
                string btnTip = app.Profile.IsHyperV ? "打开 Hyper-V 管理器" : ("通过专用代理启动 " + app.Profile.Name);
                actionBtn = CreateSubtlePillButton(btnText, VectorIcons.Play(primaryText, 8.5), dark, primaryText, app.Profile.IsHyperV || app.CanOpen,
                    btnTip,
                    delegate { _model.Launch(appId, null); });
            }

            if (actionBtn != null)
            {
                Grid.SetColumn(actionBtn, 4);
                row.Children.Add(actionBtn);
            }

            return row;
        }

        private UIElement BuildTelemetryRow(ProtectedAppState app, MediaSolidColorBrush accentBrush, MediaBrush secondaryText)
        {
            Grid row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string nodeName = (app.Settings != null && !string.IsNullOrWhiteSpace(app.Settings.node))
                ? app.Settings.node
                : "未配置专用节点";

            TextBlock nodeTb = new TextBlock
            {
                Text = nodeName,
                FontSize = 11.5,
                Foreground = secondaryText,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = nodeName,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(nodeTb, 0);
            row.Children.Add(nodeTb);

            AppTraffic t = app.Traffic;
            bool trafficWarn = t.Running && (!t.ProtectedLaunch || t.OutsideCount > 0);
            MediaBrush dotBrush;
            if (trafficWarn)
                dotBrush = accentBrush;
            else if (app.Protection.Ready && t.Running && t.TunCount > 0)
                dotBrush = ThemePalette.Brush(accentBrush.Color, 0.78);
            else
                dotBrush = ThemePalette.Brush(120, 128, 136, 144);

            string label;
            if (!t.Running) label = "未运行";
            else if (!t.ProtectedLaunch) label = app.Profile.IsHyperV ? "未接隔离交换机" : "未走专用代理";
            else if (t.OutsideCount > 0) label = t.OutsideCount.ToString(CultureInfo.InvariantCulture) + " 条外部连接";
            else if (t.TunCount > 0) label = t.TunCount.ToString(CultureInfo.InvariantCulture) + " 条专用连接";
            else label = "暂无活动连接";

            StackPanel connPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            connPanel.Children.Add(new Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = dotBrush,
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            connPanel.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                FontWeight = trafficWarn ? FontWeights.Medium : FontWeights.Normal,
                Foreground = trafficWarn ? (MediaBrush)accentBrush : secondaryText,
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(connPanel, 1);
            row.Children.Add(connPanel);

            return row;
        }

        private UIElement BuildConfirmationBox(IpChangeProposal proposal, bool dark, MediaColor accent,
            MediaBrush primaryText, MediaBrush secondaryText)
        {
            Border box = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = dark ? ThemePalette.Brush(16, 255, 255, 255) : ThemePalette.Brush(11, 0, 0, 0),
                BorderBrush = ThemePalette.Brush(accent, 0.25),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 9, 0, 0)
            };

            StackPanel stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "更换固定 IP？",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryText
            });
            stack.Children.Add(new TextBlock
            {
                Text = string.Format(CultureInfo.InvariantCulture, "复核 {0} 通过后才会恢复 {1} 连接。", proposal.Ip, proposal.AppName),
                FontSize = 11.5,
                Foreground = secondaryText,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 8)
            });

            StackPanel btns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            UIElement cancelBtn = CreateSubtlePillButton("保持断网", null, dark, primaryText, true, null,
                delegate
                {
                    _proposal = null;
                    Render();
                });
            ((FrameworkElement)cancelBtn).Margin = new Thickness(0, 0, 8, 0);
            btns.Children.Add(cancelBtn);

            UIElement confirmBtn = CreateAccentPillButton("使用新 IP", null, accent, dark, true, null,
                delegate
                {
                    _model.AcceptChange(proposal.AppId, proposal.Ip, proposal.Pinned);
                    _proposal = null;
                    Render();
                });
            btns.Children.Add(confirmBtn);
            stack.Children.Add(btns);

            box.Child = stack;
            return box;
        }

        private UIElement BuildGlobalSection(bool dark, MediaBrush primaryText, MediaBrush secondaryText)
        {
            GlobalSample sample = _model.Global;
            StackPanel section = new StackPanel();

            section.Children.Add(new TextBlock
            {
                Text = "全局出口",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = secondaryText,
                Margin = new Thickness(2, 0, 2, 7)
            });

            Border card = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = dark ? ThemePalette.Brush(12, 255, 255, 255) : ThemePalette.Brush(9, 0, 0, 0),
                BorderBrush = dark ? ThemePalette.Brush(22, 255, 255, 255) : ThemePalette.Brush(19, 0, 0, 0),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(13, 10, 13, 10)
            };

            StackPanel stack = new StackPanel();

            Grid top = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            UIElement globe = VectorIcons.Globe(secondaryText, 12.5);
            ((FrameworkElement)globe).Margin = new Thickness(0, 0, 6, 0);
            left.Children.Add(globe);
            left.Children.Add(new TextBlock
            {
                Text = sample.System.Title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryText,
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(left, 0);
            top.Children.Add(left);

            if (sample.Exit != null && !string.IsNullOrEmpty(sample.Exit.Location))
            {
                Border locPill = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Background = dark ? ThemePalette.Brush(22, 255, 255, 255) : ThemePalette.Brush(16, 0, 0, 0),
                    Padding = new Thickness(6.5, 1.5, 6.5, 1.5),
                    Child = new TextBlock
                    {
                        Text = sample.Exit.Location,
                        FontSize = 11,
                        FontWeight = FontWeights.Medium,
                        Foreground = secondaryText
                    }
                };
                Grid.SetColumn(locPill, 2);
                top.Children.Add(locPill);
            }
            stack.Children.Add(top);

            stack.Children.Add(BuildIpLine(
                sample.Exit != null ? sample.Exit.Ip : null,
                _model.Reading ? "检测中…" : "未测得",
                false, false, dark, primaryText, secondaryText, "global"));

            if (!string.IsNullOrWhiteSpace(sample.System.Detail))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = sample.System.Detail,
                    FontSize = 11.5,
                    Foreground = secondaryText,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = sample.System.Detail,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }

            if (!string.IsNullOrWhiteSpace(sample.System.Selection))
            {
                string sel = "默认策略：" + sample.System.Selection;
                stack.Children.Add(new TextBlock
                {
                    Text = sel,
                    FontSize = 11.5,
                    Foreground = secondaryText,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = sel,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }

            card.Child = stack;
            section.Children.Add(card);
            return section;
        }

        private UIElement BuildIpLine(string address, string placeholder, bool prominent, bool dimmed,
            bool dark, MediaBrush primaryText, MediaBrush secondaryText, string copyKey)
        {
            Grid row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            if (!string.IsNullOrEmpty(address))
            {
                TextBlock ipTb = new TextBlock
                {
                    Text = address,
                    FontFamily = ThemePalette.MonoFont,
                    FontSize = prominent ? 21.5 : 16.0,
                    FontWeight = prominent ? FontWeights.SemiBold : FontWeights.Medium,
                    Foreground = dimmed ? secondaryText : primaryText,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(ipTb, 0);
                row.Children.Add(ipTb);

                DateTime until;
                bool copied = _copiedUntil.TryGetValue(copyKey + "|" + address, out until) && until > DateTime.UtcNow;
                MediaBrush iconBrush = copied
                    ? new MediaSolidColorBrush(MonitorCondition.Ready().AccentColor(dark))
                    : secondaryText;

                Button copyBtn = CreateIconButton(
                    copied ? VectorIcons.Check(iconBrush, 12.5) : VectorIcons.Copy(iconBrush, 13.0),
                    26, 24, dark,
                    copied ? "已复制" : "复制 IP",
                    true,
                    delegate
                    {
                        try
                        {
                            Clipboard.SetText(address);
                            _copiedUntil[copyKey + "|" + address] = DateTime.UtcNow.AddMilliseconds(1200);
                            _copyResetTimer.Start();
                            Render();
                        }
                        catch
                        {
                        }
                    });
                Grid.SetColumn(copyBtn, 1);
                row.Children.Add(copyBtn);
            }
            else
            {
                TextBlock phTb = new TextBlock
                {
                    Text = placeholder,
                    FontSize = prominent ? 17.0 : 14.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = secondaryText,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(phTb, 0);
                row.Children.Add(phTb);
            }

            return row;
        }

        private Button CreateIconButton(UIElement icon, double width, double height, bool dark,
            string tooltip, bool enabled, Action onClick)
        {
            Border bg = new Border
            {
                Width = width,
                Height = height,
                CornerRadius = new CornerRadius(7),
                Background = System.Windows.Media.Brushes.Transparent,
                Child = icon
            };

            Button btn = new Button
            {
                Content = bg,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent,
                Cursor = enabled ? Cursors.Hand : Cursors.Arrow,
                IsEnabled = enabled,
                ToolTip = tooltip,
                Focusable = false,
                Opacity = enabled ? 1.0 : 0.45
            };
            btn.Template = CreatePlainButtonTemplate();

            MediaBrush hoverBrush = dark ? ThemePalette.Brush(22, 255, 255, 255) : ThemePalette.Brush(18, 0, 0, 0);
            btn.MouseEnter += delegate { if (btn.IsEnabled) bg.Background = hoverBrush; };
            btn.MouseLeave += delegate { bg.Background = System.Windows.Media.Brushes.Transparent; };
            btn.Click += delegate { if (onClick != null) onClick(); };
            return btn;
        }

        private Button CreateSubtlePillButton(string text, UIElement icon, bool dark, MediaBrush fg,
            bool enabled, string tooltip, Action onClick)
        {
            StackPanel content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (icon != null)
            {
                ((FrameworkElement)icon).Margin = new Thickness(0, 0, 4, 0);
                ((FrameworkElement)icon).VerticalAlignment = VerticalAlignment.Center;
                content.Children.Add(icon);
            }
            content.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = enabled ? fg : ThemePalette.Brush(130, 128, 128, 128),
                VerticalAlignment = VerticalAlignment.Center
            });

            MediaBrush normalBg = dark ? ThemePalette.Brush(22, 255, 255, 255) : ThemePalette.Brush(16, 0, 0, 0);
            MediaBrush hoverBg = dark ? ThemePalette.Brush(32, 255, 255, 255) : ThemePalette.Brush(26, 0, 0, 0);

            Border pill = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 4, 10, 4),
                Background = enabled ? normalBg : ThemePalette.Brush(10, 128, 128, 128),
                BorderBrush = dark ? ThemePalette.Brush(40, 255, 255, 255) : ThemePalette.Brush(30, 0, 0, 0),
                BorderThickness = new Thickness(1),
                Child = content
            };

            Button btn = new Button
            {
                Content = pill,
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                IsEnabled = enabled,
                Cursor = enabled ? Cursors.Hand : Cursors.Arrow,
                ToolTip = tooltip,
                Focusable = false
            };
            btn.Template = CreatePlainButtonTemplate();
            btn.MouseEnter += delegate { if (btn.IsEnabled) pill.Background = hoverBg; };
            btn.MouseLeave += delegate { if (btn.IsEnabled) pill.Background = normalBg; };
            btn.Click += delegate { if (onClick != null) onClick(); };
            return btn;
        }

        private Button CreateAccentPillButton(string text, UIElement icon, MediaColor accent, bool dark,
            bool enabled, string tooltip, Action onClick)
        {
            MediaBrush fg = !enabled
                ? ThemePalette.Brush(140, 128, 128, 128)
                : (dark ? ThemePalette.Brush(230, 15, 18, 22) : ThemePalette.Brush(255, 255, 255, 255));

            StackPanel content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (icon != null)
            {
                ((FrameworkElement)icon).Margin = new Thickness(0, 0, 4, 0);
                ((FrameworkElement)icon).VerticalAlignment = VerticalAlignment.Center;
                content.Children.Add(icon);
            }
            content.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center
            });

            MediaBrush normalBg = enabled ? new MediaSolidColorBrush(accent) : ThemePalette.Brush(16, 128, 128, 128);
            MediaBrush hoverBg = enabled ? ThemePalette.Brush(accent, 0.90) : normalBg;

            Border pill = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 4, 10, 4),
                Background = normalBg,
                Child = content
            };

            Button btn = new Button
            {
                Content = pill,
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                IsEnabled = enabled,
                Cursor = enabled ? Cursors.Hand : Cursors.Arrow,
                ToolTip = tooltip,
                Focusable = false
            };
            btn.Template = CreatePlainButtonTemplate();
            btn.MouseEnter += delegate { if (btn.IsEnabled) pill.Background = hoverBg; };
            btn.MouseLeave += delegate { if (btn.IsEnabled) pill.Background = normalBg; };
            btn.Click += delegate { if (onClick != null) onClick(); };
            return btn;
        }

        private static ControlTemplate CreatePlainButtonTemplate()
        {
            ControlTemplate tpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            tpl.VisualTree = presenter;
            return tpl;
        }
    }
}
