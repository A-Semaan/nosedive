using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using global::Windows.Win32;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.UI.WindowsAndMessaging;

namespace Nosedive.Windows.Overlay;

/// <summary>
/// The voice pill: a small capsule that drops in at the top centre of the main screen while you
/// talk to Nosedive. It shows a live waveform as you speak, then what was heard, then what it's
/// doing, and slides away when the task ends. It never takes focus, and clicks pass through it to
/// the app underneath, except on its stop button.
/// </summary>
internal sealed class VoicePill : Window
{
    private const int Bars = 30;
    private const double CompactWidth = 236;
    private const double WideWidth = 460;
    private static readonly Color Teal = Color.FromRgb(0x14, 0xB8, 0xA6);
    private static readonly Color TealLight = Color.FromRgb(0x5E, 0xEA, 0xD4);
    private static readonly Color Danger = Color.FromRgb(0xF8, 0x71, 0x71);

    private readonly Border _pill;
    private readonly TranslateTransform _slide = new(0, -70);
    private readonly ScaleTransform _orbScale = new(1, 1);
    private readonly Ellipse _orb;
    private readonly Ellipse _orbHalo;
    private readonly Canvas _wave = new() { Height = 26, ClipToBounds = true, IsHitTestVisible = false };
    private readonly Rectangle[] _bars = new Rectangle[Bars];
    private readonly TextBlock _primary;
    private readonly TextBlock _secondary;
    private readonly Border _chip;
    private readonly Button _stop;
    private readonly DispatcherTimer _hideTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };
    private readonly DispatcherTimer _hitTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly DateTime _start = DateTime.UtcNow;
    private double _level;
    private double _target;
    private bool _waving;
    private bool _shown;
    private bool _transparent = true;

    public VoicePill()
    {
        Title = "Nosedive voice";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        Width = WideWidth + 80;
        Height = 120;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        _orbHalo = new Ellipse { Width = 30, Height = 30, Fill = new SolidColorBrush(Color.FromArgb(0x40, 0x14, 0xB8, 0xA6)), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _orbScale };
        _orb = new Ellipse
        {
            Width = 18,
            Height = 18,
            Fill = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(0xCC, 0xFB, 0xF1), 0),
                new(TealLight, 0.35),
                new(Teal, 0.7),
                new(Color.FromRgb(0x0D, 0x6B, 0x62), 1),
            }) { GradientOrigin = new Point(0.35, 0.3) },
            Effect = new DropShadowEffect { Color = Teal, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.8 },
        };
        var orb = new Grid { Width = 34, Height = 34, VerticalAlignment = VerticalAlignment.Center };
        orb.Children.Add(_orbHalo);
        orb.Children.Add(_orb);

        for (var i = 0; i < Bars; i++)
        {
            _bars[i] = new Rectangle { Width = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = new SolidColorBrush(TealLight) };
            _wave.Children.Add(_bars[i]);
        }

        _primary = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(0xE7, 0xF2, 0xF1)),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _secondary = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xA3, 0xA3)),
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0) };
        texts.Children.Add(_secondary);
        texts.Children.Add(_primary);
        var middle = new Grid();
        middle.Children.Add(texts);
        middle.Children.Add(_wave);
        _wave.Margin = new Thickness(12, 0, 10, 0);
        _wave.VerticalAlignment = VerticalAlignment.Center;

        _chip = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(0x26, 0x14, 0xB8, 0xA6)),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "DRY RUN", FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(TealLight) },
        };

        _stop = BuildStopButton();
        _stop.Click += (_, _) => StopClicked?.Invoke();

        var row = new Grid { Margin = new Thickness(9, 0, 9, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(_chip, 2);
        Grid.SetColumn(_stop, 3);
        row.Children.Add(orb);
        row.Children.Add(middle);
        row.Children.Add(_chip);
        row.Children.Add(_stop);

        _pill = new Border
        {
            Height = 52,
            Width = CompactWidth,
            CornerRadius = new CornerRadius(26),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 14, 0, 0),
            Background = new LinearGradientBrush(Color.FromArgb(0xF2, 0x13, 0x20, 0x22), Color.FromArgb(0xF2, 0x0A, 0x11, 0x12), 90),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x2D, 0xD4, 0xBF)),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 30, ShadowDepth = 8, Opacity = 0.5 },
            RenderTransform = _slide,
            Opacity = 0,
            Child = row,
        };
        Content = _pill;

        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            Retract();
        };
        _hitTimer.Tick += (_, _) => UpdateHitTest();
        SourceInitialized += (_, _) =>
        {
            SetExStyle(transparent: true);
            Place();
        };
        SetWaving(false);
    }

    /// <summary>The stop button was clicked (the only part of the pill that takes clicks).</summary>
    public event Action? StopClicked;

    public void SetDryRun(bool dryRun)
    {
        var tb = (TextBlock)_chip.Child;
        tb.Text = dryRun ? "DRY RUN" : "LIVE";
        tb.Foreground = new SolidColorBrush(dryRun ? TealLight : Color.FromRgb(0xFB, 0x92, 0x3C));
        _chip.Background = new SolidColorBrush(dryRun ? Color.FromArgb(0x26, 0x14, 0xB8, 0xA6) : Color.FromArgb(0x26, 0xFB, 0x92, 0x3C));
    }

    /// <summary>Speech started: drop in and show the live waveform.</summary>
    public void Listening(string label)
    {
        Accent(Teal);
        _secondary.Text = "";
        _primary.Text = label;
        SetWaving(true);
        Expand(false);
        Present();
    }

    /// <summary>Microphone level, 0 to 1 (any thread is fine via the dispatcher).</summary>
    public void SetLevel(double level) => _target = Math.Clamp(level, 0, 1);

    /// <summary>What was heard (the task's title), while it starts.</summary>
    public void Heard(string text)
    {
        Accent(Teal);
        SetWaving(false);
        _secondary.Text = "Heard";
        _primary.Text = "“" + text + "”";
        Expand(true);
        Present();
    }

    /// <summary>A step label from the brain (Thinking, Working, Waiting for you).</summary>
    public void Working(string label)
    {
        if (!_shown)
        {
            return; // the pill is for voice: a typed task doesn't pop it up
        }

        SetWaving(false);
        if (_primary.Text.Length == 0 || _primary.Text.StartsWith("Listening", StringComparison.Ordinal))
        {
            _primary.Text = label + "…";
            _secondary.Text = "";
        }
        else
        {
            _secondary.Text = label + "…"; // keep what was heard, show the step above it
        }

        Accent(label == "Waiting for you" ? Color.FromRgb(0xF5, 0x9E, 0x0B) : Teal);
        Expand(true);
        _hideTimer.Stop();
    }

    /// <summary>Something the assistant said, shown briefly if the pill is up.</summary>
    public void Say(string text)
    {
        if (!_shown)
        {
            return;
        }

        _secondary.Text = "";
        _primary.Text = text;
        Expand(true);
    }

    /// <summary>A short message after speaking (nothing heard, a missing key), shown then dismissed.</summary>
    public void Notice(string text)
    {
        Accent(Color.FromRgb(0xF5, 0x9E, 0x0B));
        SetWaving(false);
        _secondary.Text = "";
        _primary.Text = text;
        Expand(true);
        Present();
        Done(TimeSpan.FromSeconds(3.5));
    }

    /// <summary>The task ended or speech wasn't for us: slide away shortly.</summary>
    public void Done(TimeSpan? after = null)
    {
        if (!_shown)
        {
            return;
        }

        SetWaving(false);
        _hideTimer.Interval = after ?? TimeSpan.FromSeconds(2.2);
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    public void Stopped(string text = "Stopped")
    {
        Accent(Danger);
        SetWaving(false);
        _secondary.Text = "";
        _primary.Text = text;
        Expand(false);
        Present();
        Done(TimeSpan.FromSeconds(2));
    }

    public void Muted(bool muted, string name)
    {
        Accent(muted ? Color.FromRgb(0x6F, 0x85, 0x84) : Teal);
        SetWaving(false);
        _secondary.Text = "";
        _primary.Text = muted ? "Listening muted" : $"Listening for “{name}”";
        Expand(false);
        Present();
        Done(TimeSpan.FromSeconds(1.8));
    }

    public void Hush()
    {
        _hideTimer.Stop();
        Retract();
    }

    // ---------------------------------------------------------------- motion

    private void Present()
    {
        _hideTimer.Stop();
        if (!IsVisible)
        {
            Show();
        }

        if (_shown)
        {
            return;
        }

        _shown = true;
        Place();
        CompositionTarget.Rendering += OnFrame;
        _hitTimer.Start();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-70, 0, TimeSpan.FromMilliseconds(420)) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } });
        _pill.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    private void Retract()
    {
        if (!_shown)
        {
            return;
        }

        _shown = false;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var up = new DoubleAnimation(-70, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease };
        up.Completed += (_, _) =>
        {
            if (!_shown)
            {
                CompositionTarget.Rendering -= OnFrame;
                _hitTimer.Stop();
                SetExStyle(transparent: true);
                _primary.Text = "";
                _secondary.Text = "";
                _pill.Width = CompactWidth;
                Hide();
            }
        };
        _slide.BeginAnimation(TranslateTransform.YProperty, up);
        _pill.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
    }

    private void Expand(bool wide)
    {
        var to = wide ? WideWidth : CompactWidth;
        if (Math.Abs(_pill.ActualWidth - to) < 1 && _pill.Width == to)
        {
            return;
        }

        _pill.BeginAnimation(WidthProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(380)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }, HandoffBehavior.SnapshotAndReplace);
    }

    private void SetWaving(bool on)
    {
        _waving = on;
        _wave.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ((FrameworkElement)_primary.Parent).Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (!on)
        {
            _target = 0;
        }
    }

    private void Accent(Color c)
    {
        _pill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, c.R, c.G, c.B));
        _orbHalo.Fill = new SolidColorBrush(Color.FromArgb(0x40, c.R, c.G, c.B));
        if (_orb.Effect is DropShadowEffect glow)
        {
            glow.Color = c;
        }
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var t = (DateTime.UtcNow - _start).TotalSeconds;
        _level += (_target - _level) * (_target > _level ? 0.45 : 0.12);
        _target *= 0.94; // fall back to calm between chunks
        var breath = 0.5 + (0.5 * Math.Sin(t * 2.4));
        var scale = 0.85 + (_level * 0.7) + (breath * 0.08);
        _orbScale.ScaleX = scale;
        _orbScale.ScaleY = scale;

        if (!_waving)
        {
            return;
        }

        var width = _wave.ActualWidth;
        var height = _wave.ActualHeight;
        if (width <= 0)
        {
            return;
        }

        var gap = width / Bars;
        for (var i = 0; i < Bars; i++)
        {
            var x = (i + 0.5) / Bars;
            var envelope = Math.Sin(Math.PI * x); // taller in the middle
            var wobble = 0.55 + (0.45 * Math.Abs(Math.Sin((t * 7.3) + (i * 0.73)) * Math.Cos((t * 3.1) - (i * 0.41))));
            var idle = 0.12 + (0.06 * Math.Sin((t * 3) + (i * 0.5)));
            var h = Math.Max(3, height * Math.Min(1, idle + (_level * envelope * wobble * 1.3)));
            var bar = _bars[i];
            bar.Height = h;
            Canvas.SetLeft(bar, (i * gap) + ((gap - bar.Width) / 2));
            Canvas.SetTop(bar, (height - h) / 2);
            bar.Opacity = 0.45 + (0.55 * envelope);
        }
    }

    // ---------------------------------------------------------------- window plumbing

    private HWND Handle => new(new WindowInteropHelper(this).Handle);

    private void Place()
    {
        var area = SystemParameters.WorkArea; // the primary screen, in DIPs
        Left = area.Left + ((area.Width - Width) / 2);
        Top = area.Top;
    }

    /// <summary>Clicks pass through everywhere except the stop button.</summary>
    private void UpdateHitTest()
    {
        if (PresentationSource.FromVisual(_stop) is null || !PInvoke.GetCursorPos(out var p))
        {
            return;
        }

        var tl = _stop.PointToScreen(new Point(0, 0));
        var br = _stop.PointToScreen(new Point(_stop.ActualWidth, _stop.ActualHeight));
        var over = _pill.Opacity > 0.5 && p.X >= tl.X && p.X <= br.X && p.Y >= tl.Y && p.Y <= br.Y;
        if (over == _transparent)
        {
            SetExStyle(transparent: !over);
        }
    }

    private void SetExStyle(bool transparent)
    {
        _transparent = transparent;
        var hwnd = Handle;
        if (hwnd.IsNull)
        {
            return;
        }

        var ex = (WINDOW_EX_STYLE)PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        ex |= WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
        ex = transparent ? ex | WINDOW_EX_STYLE.WS_EX_TRANSPARENT : ex & ~WINDOW_EX_STYLE.WS_EX_TRANSPARENT;
        _ = PInvoke.SetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (int)ex);
    }

    private static Button BuildStopButton()
    {
        var square = new Rectangle { Width = 10, Height = 10, RadiusX = 2.5, RadiusY = 2.5, Fill = new SolidColorBrush(Color.FromRgb(0xFE, 0xCA, 0xCA)) };
        var face = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(Color.FromArgb(0x2E, 0xF8, 0x71, 0x71)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xF8, 0x71, 0x71)),
            BorderThickness = new Thickness(1),
            Child = square,
        };
        square.HorizontalAlignment = HorizontalAlignment.Center;
        square.VerticalAlignment = VerticalAlignment.Center;
        var template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        var button = new Button
        {
            Content = face,
            Template = template,
            Focusable = false,
            Cursor = Cursors.Hand,
            ToolTip = "Stop (or press Esc twice)",
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.MouseEnter += (_, _) => face.Background = new SolidColorBrush(Color.FromArgb(0x66, 0xF8, 0x71, 0x71));
        button.MouseLeave += (_, _) => face.Background = new SolidColorBrush(Color.FromArgb(0x2E, 0xF8, 0x71, 0x71));
        return button;
    }
}
