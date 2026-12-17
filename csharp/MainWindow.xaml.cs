using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace LogitechBatteryWidget;

public partial class MainWindow : Window
{
    static readonly Brush Sub = Hex("#8A8C96");
    static readonly Brush Track = Hex("#33353D");
    static readonly Brush Charge = Hex("#42A5F5");
    static readonly Brush Red = Hex("#EF5350");
    static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    const string IconMouse = "";
    const string IconChevronUp = "";
    const string IconChevronDown = "";

    /// <summary>화면에 그릴 기기 한 줄.</summary>
    record Row(string Name, int Pct, string Status, Brush StatusColor, Brush BarColor, string? Badge);

    readonly WidgetConfig _config = WidgetConfig.Load();
    readonly GHubClient _client = new();
    readonly DispatcherTimer _dbTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    bool _live;
    string? _lastRender;

    // 마지막으로 받은 내용 (접기/펼치기 때 다시 그리기용)
    List<Row> _rows = new();
    string? _message;
    Brush _messageColor = Sub;
    string? _detail;

    // 위치 저장: 움직임이 멈추고 0.5초 뒤에 한 번 저장
    readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    public MainWindow()
    {
        InitializeComponent();
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = _config.X;
        Top = _config.Y;
        Topmost = _config.Topmost;
        TopmostItem.IsChecked = _config.Topmost;

        SourceInitialized += (_, _) => NativeWindow.HideFromAltTab(this);
        Loaded += (_, _) => KeepOnScreen();

        // 어떤 방법으로 옮겨지든(드래그 등) 위치가 바뀌면 저장
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SavePosition(); };
        LocationChanged += (_, _) => { _saveTimer.Stop(); _saveTimer.Start(); };
        Closing += (_, _) => SavePosition();

        // 접기 버튼은 위젯에 마우스를 올렸을 때만 보이게
        MouseEnter += (_, _) => FoldButton.Opacity = 1;
        MouseLeave += (_, _) => FoldButton.Opacity = 0;

        _client.Updated += devices => Dispatcher.Invoke(() =>
        {
            _live = true;
            _dbTimer.Stop();
            RenderLive(devices);
        });
        _client.Offline += _ => Dispatcher.Invoke(() =>
        {
            if (!_live) return;
            _live = false;
            RenderDb();
        });

        _dbTimer.Tick += (_, _) => RenderDb();
        ApplyFoldLayout();
        RenderDb();                 // 연결 전까지는 G HUB 저장값 표시
        _client.Start();
        Closed += (_, _) => _client.Dispose();
    }

    static SolidColorBrush Hex(string s)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));
        b.Freeze();
        return b;
    }

    static Brush LevelColor(int pct) =>
        pct <= 15 ? Red : pct <= 35 ? Hex("#FFB300") : Hex("#4CAF50");

    // ---- 데이터 → 줄 ------------------------------------------------------
    void RenderLive(IReadOnlyList<BatteryInfo> devices)
    {
        var key = string.Join("|", devices);
        if (key == _lastRender) return;
        _lastRender = key;

        var rows = new List<Row>();
        foreach (var d in devices)
        {
            if (d.FullyCharged)
                rows.Add(new Row(d.Name, d.Percentage, "✔ 충전 완료", Charge, Charge, "✔"));
            else if (d.Charging)
                rows.Add(new Row(d.Name, d.Percentage, "⚡ 충전 중", Charge, Charge, "⚡"));
            else
            {
                var status = "배터리 사용 중";
                if (d.HoursLeft is > 0) status += $" · 약 {d.HoursLeft:0}시간 남음";
                rows.Add(new Row(d.Name, d.Percentage, status, Sub, LevelColor(d.Percentage), null));
            }
        }
        Show(rows, rows.Count == 0 ? "연결된 무선 기기가 없어요" : null);
    }

    void RenderDb()
    {
        _lastRender = null;
        try
        {
            var rows = new List<Row>();
            foreach (var (name, pct, time) in SettingsDbReader.Read())
            {
                var when = "";
                if (time is { } t)
                {
                    var mins = (int)(DateTimeOffset.UtcNow - t).TotalMinutes;
                    when = " · " + (mins < 1 ? "방금" : mins < 60 ? $"{mins}분 전" : t.ToLocalTime().ToString("MM/dd HH:mm"));
                }
                rows.Add(new Row(name, pct, $"G HUB 연결 대기 중 (저장값{when})", Sub, LevelColor(pct), null));
            }
            Show(rows, rows.Count == 0 ? "배터리 정보가 있는 기기가 없어요" : null);
        }
        catch (Exception e)
        {
            var msg = e.Message.Length > 60 ? e.Message[..60] : e.Message;
            Show(new List<Row>(), "G HUB 데이터를 읽지 못했어요", Red, msg);
        }
        _dbTimer.Start();
    }

    void Show(List<Row> rows, string? message, Brush? messageColor = null, string? detail = null)
    {
        _rows = rows;
        _message = message;
        _messageColor = messageColor ?? Sub;
        _detail = detail;
        Draw();
    }

    // ---- 그리기 ----------------------------------------------------------
    void Draw()
    {
        DeviceList.Children.Clear();
        if (_message is not null)
        {
            DeviceList.Children.Add(Text(_message, _config.Collapsed ? 11.5 : 12, _messageColor));
            if (_detail is not null && !_config.Collapsed)
                DeviceList.Children.Add(Text(_detail, 11, Sub));
        }
        foreach (var r in _rows)
        {
            if (_config.Collapsed) AddCompact(r);
            else AddFull(r);
        }
    }

    /// <summary>펼친 모양: 이름·퍼센트 / 막대 / 상태 3줄.</summary>
    void AddFull(Row r)
    {
        // 기기가 여러 개면 사이에 구분선
        if (DeviceList.Children.Count > 0)
            DeviceList.Children.Add(new Rectangle { Height = 1, Fill = Track, Margin = new Thickness(0, 10, 0, 10) });

        var row = new StackPanel();

        // 1행: [아이콘 이름] ........ [76%]
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Glyph(IconMouse, 14, new Thickness(0, 1, 8, 0)));
        var nameText = Text(r.Name, 12.5, Sub);
        nameText.VerticalAlignment = VerticalAlignment.Center;
        nameText.TextTrimming = TextTrimming.CharacterEllipsis;
        left.Children.Add(nameText);
        top.Children.Add(left);

        var pctText = Percent(r.Pct, r.BarColor, 24, 15);
        Grid.SetColumn(pctText, 1);
        top.Children.Add(pctText);
        row.Children.Add(top);

        // 2행: 막대
        var bar = new Grid { Height = 8, Margin = new Thickness(0, 6, 0, 8) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(r.Pct, 1), GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(100 - r.Pct, 0), GridUnitType.Star) });
        var track = new Rectangle { Fill = Track, RadiusX = 4, RadiusY = 4 };
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        bar.Children.Add(new Rectangle { Fill = r.BarColor, RadiusX = 4, RadiusY = 4 });
        row.Children.Add(bar);

        // 3행: 상태
        row.Children.Add(Text(r.Status, 11.5, r.StatusColor));
        DeviceList.Children.Add(row);
    }

    /// <summary>접은 모양 (가로 폭은 펼친 모양과 같음): [아이콘 이름] ........ [⚡ 76%] 한 줄.</summary>
    void AddCompact(Row r)
    {
        var line = new Grid
        {
            Margin = new Thickness(0, DeviceList.Children.Count > 0 ? 4 : 0, 0, 0),
            ToolTip = r.Status,
            Background = Brushes.Transparent,   // 빈 곳에도 말풍선이 뜨게
        };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Glyph(IconMouse, 13, new Thickness(0, 1, 8, 0)));
        var nameText = Text(r.Name, 12, Sub);
        nameText.VerticalAlignment = VerticalAlignment.Center;
        nameText.TextTrimming = TextTrimming.CharacterEllipsis;
        left.Children.Add(nameText);
        line.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (r.Badge is not null)
        {
            var badge = Text(r.Badge, 12, Charge, bold: true);
            badge.VerticalAlignment = VerticalAlignment.Center;
            badge.Margin = new Thickness(0, 0, 5, 0);
            right.Children.Add(badge);
        }
        right.Children.Add(Percent(r.Pct, r.BarColor, 17, 11.5));
        Grid.SetColumn(right, 1);
        line.Children.Add(right);

        DeviceList.Children.Add(line);
    }

    static TextBlock Glyph(string glyph, double size, Thickness margin) => new()
    {
        Text = glyph,
        FontFamily = IconFont,
        FontSize = size,
        Foreground = Sub,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = margin,
    };

    static TextBlock Percent(int pct, Brush color, double numSize, double signSize)
    {
        var t = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        t.Inlines.Add(new Run(pct.ToString()) { FontSize = numSize, FontWeight = FontWeights.Bold, Foreground = color });
        t.Inlines.Add(new Run("%") { FontSize = signSize, FontWeight = FontWeights.SemiBold, Foreground = color });
        return t;
    }

    static TextBlock Text(string s, double size, Brush color, bool bold = false) => new()
    {
        Text = s,
        FontSize = size,
        Foreground = color,
        FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
    };

    // ---- 접기 / 펼치기 ----------------------------------------------------
    void OnToggleFold(object sender, RoutedEventArgs e)
    {
        _config.Collapsed = !_config.Collapsed;
        _config.Save();
        ApplyFoldLayout();
        Draw();
    }

    void ApplyFoldLayout()
    {
        bool c = _config.Collapsed;
        // 가로 폭은 접어도 그대로, 높이만 한 줄로 줄어듦
        Card.Padding = c ? new Thickness(16, 6, 6, 6) : new Thickness(16, 13, 16, 12);
        Card.CornerRadius = new CornerRadius(c ? 8 : 10);

        // 펼친 모양: 오른쪽 위 모서리에 겹쳐 둠 / 접은 모양: 내용 오른쪽 옆에 둠
        Grid.SetColumn(FoldButton, c ? 1 : 0);
        FoldButton.VerticalAlignment = c ? VerticalAlignment.Center : VerticalAlignment.Top;
        FoldButton.Margin = c ? new Thickness(4, 0, 0, 0) : new Thickness(0, -12, -15, 0);
        FoldButton.Content = c ? IconChevronDown : IconChevronUp;
        FoldButton.ToolTip = c ? "펼치기" : "접기";
        FoldItem.Header = c ? "펼치기" : "접기";
    }

    // ---- 조작 ------------------------------------------------------------
    void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)   // 더블클릭: 접기/펼치기
        {
            OnToggleFold(sender, e);
            return;
        }
        DragMove();          // 놓을 때까지 여기서 멈춰 있다가 돌아옴
        SavePosition();
    }

    void OnDragEnd(object sender, MouseButtonEventArgs e) => SavePosition();

    void SavePosition()
    {
        if (WindowState != WindowState.Normal || double.IsNaN(Left) || double.IsNaN(Top)) return;
        if (_config.X == Left && _config.Y == Top) return;
        _config.X = Left;
        _config.Y = Top;
        _config.Save();
    }

    /// <summary>저장된 위치가 지금 연결된 모니터 밖이면(모니터 분리 등) 주 화면 안으로 옮긴다.</summary>
    void KeepOnScreen()
    {
        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vr = vl + SystemParameters.VirtualScreenWidth, vb = vt + SystemParameters.VirtualScreenHeight;
        // 위젯 일부가 화면 안에 보이면 그대로 둔다
        if (Left + 30 <= vr && Left + ActualWidth - 30 >= vl && Top + 15 <= vb && Top + ActualHeight - 15 >= vt
            && NativeWindow.IsOnAnyMonitor(this))
            return;
        Left = 40;
        Top = 40;
    }

    void OnRefresh(object sender, RoutedEventArgs e)
    {
        if (_live) _client.RequestRefresh();
        else RenderDb();
    }

    void OnToggleTopmost(object sender, RoutedEventArgs e)
    {
        Topmost = TopmostItem.IsChecked;
        _config.Topmost = Topmost;
        _config.Save();
    }

    void OnExit(object sender, RoutedEventArgs e) => Close();
}
