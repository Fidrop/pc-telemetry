using Microsoft.UI.Text;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Button = Microsoft.UI.Xaml.Controls.Button;
using ComboBox = Microsoft.UI.Xaml.Controls.ComboBox;
using FontFamily = Microsoft.UI.Xaml.Media.FontFamily;
using Image = Microsoft.UI.Xaml.Controls.Image;
using Orientation = Microsoft.UI.Xaml.Controls.Orientation;
using TextBox = Microsoft.UI.Xaml.Controls.TextBox;

namespace PcTelemetry;

internal static class BrandAssets
{
    internal static string IconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "PcTelemetry.ico");
    internal static string LogoPath => Path.Combine(AppContext.BaseDirectory, "Assets", "PcTelemetry.png");
}

internal sealed class CollectorMainWindow : Window
{
    private static readonly SolidColorBrush Background = Brush(0x101318);
    private static readonly SolidColorBrush Surface = Brush(0x181D25);
    private static readonly SolidColorBrush Edge = Brush(0x2B3340);
    private static readonly SolidColorBrush Secondary = Brush(0xA7B2C2);
    private static readonly SolidColorBrush Accent = Brush(0x59E4CD);
    private static readonly SolidColorBrush Warning = Brush(0xF9BE7C);
    private readonly CollectorTrayContext host;
    private readonly NavigationView navigation = new() { PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
        IsPaneOpen = true, IsPaneToggleButtonVisible = false, IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
        IsSettingsVisible = false, OpenPaneLength = 208, AlwaysShowHeader = false };
    private readonly ScrollViewer viewport = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly NavigationViewItem connectionNav = Nav("设备与配对", "\uE772");
    private readonly TextBlock connection = Text("", 14);
    private readonly TextBlock network = Text("", 14, Secondary);
    private readonly TextBlock gpu = Text("", 14, Secondary);
    private readonly TextBlock updated = Text("", 14, Secondary);
    private readonly TextBlock code = Text("尚未生成", 32, Accent);
    private readonly TextBlock expiration = Text("", 13, Secondary);
    private readonly TextBlock driver = Text("", 14, Secondary);
    private readonly TextBlock usbStatus = Text("", 14, Secondary);
    private readonly TextBlock[] readings = Enumerable.Range(0, 6).Select(_ => Text("—", 29)).ToArray();
    private readonly ToggleSwitch startup = new() { OnContent = "已启用", OffContent = "已关闭" };
    private readonly ComboBox gpuChoice = new() { Header = "采集显卡", PlaceholderText = "自动选择", DisplayMemberPath = nameof(GpuInfo.Name),
        MinWidth = 220 };
    private readonly Button usbToggle = Action("");
    private readonly Button wake = Action("测试解锁");
    private readonly Button sleep = Action("测试息屏");
    private PairingWindow? pairing;
    private bool refreshing;
    private bool exiting;

    internal CollectorMainWindow(CollectorTrayContext host)
    {
        this.host = host;
        Title = "PC Telemetry";
        AppWindow.SetIcon(BrandAssets.IconPath);
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var workArea = display.WorkArea;
        double scale = Math.Max(96u, GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))) / 96d;
        var width = Math.Min((int)(1120 * scale), workArea.Width);
        var height = Math.Min((int)(760 * scale), workArea.Height);
        var bounds = display.OuterBounds;
        AppWindow.MoveAndResize(new RectInt32(bounds.X + workArea.X + (workArea.Width - width) / 2,
            bounds.Y + workArea.Y + (workArea.Height - height) / 2, width, height));
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindow.TitleBar.BackgroundColor = Background.Color;
            AppWindow.TitleBar.ForegroundColor = Windows.UI.Color.FromArgb(255, 240, 244, 249);
            AppWindow.TitleBar.ButtonBackgroundColor = Background.Color;
            AppWindow.TitleBar.ButtonForegroundColor = AppWindow.TitleBar.ForegroundColor;
        }
        AppWindow.Closing += (_, args) =>
        {
            if (exiting) return;
            args.Cancel = true;
            EndPairing();
            AppWindow.Hide();
        };

        var root = new Grid { Background = Background, RequestedTheme = ElementTheme.Dark };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(Header());
        Grid.SetRow(navigation, 1);
        root.Children.Add(navigation);
        navigation.Content = viewport;

        var overview = Nav("采集概览", "\uE9D2");
        AddPage(overview, Overview());
        AddPage(connectionNav, Connection());
        AddPage(Nav("USB 手机", "\uE8EA"), Phone());
        AddPage(Nav("系统设置", "\uE713"), Settings());
        navigation.SelectionChanged += (_, args) =>
        {
            if (args.SelectedItem is not NavigationViewItem { Tag: UIElement page }) return;
            viewport.Content = page;
            viewport.ChangeView(null, 0, null, disableAnimation: true);
        };
        navigation.SelectedItem = overview;
        root.Loaded += (_, _) =>
        {
            overview.Focus(FocusState.Programmatic);
            viewport.ChangeView(null, 0, null, disableAnimation: true);
        };
        Content = root;
        RefreshSettings();
        Refresh();
    }

    private Grid Header()
    {
        var header = new Grid { Padding = new Thickness(22, 15, 24, 15), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new Image { Source = new BitmapImage(new Uri(BrandAssets.LogoPath)),
            Width = 44, Height = 44 });
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children =
            { Heading("PC Telemetry", 21), Text(Environment.MachineName, 12, Secondary) } };
        Grid.SetColumn(title, 1);
        header.Children.Add(title);
        connection.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(connection, 2);
        header.Children.Add(connection);
        return header;
    }

    private UIElement Overview()
    {
        var body = Page("采集概览", updated);
        string[] labels = ["CPU 使用率", "GPU 使用率", "内存使用率", "显存使用率", "CPU 温度", "GPU 温度"];
        var cards = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        for (int column = 0; column < 2; column++) cards.ColumnDefinitions.Add(new ColumnDefinition());
        for (int row = 0; row < 3; row++) cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < labels.Length; i++)
        {
            readings[i].FontFamily = new FontFamily("Bahnschrift");
            var card = Card(labels[i], readings[i]);
            Grid.SetColumn(card, i % 2);
            Grid.SetRow(card, i / 2);
            cards.Children.Add(card);
        }
        body.Children.Add(cards);
        gpuChoice.SelectionChanged += (_, _) =>
        {
            if (refreshing || gpuChoice.SelectedItem is not GpuInfo selected) return;
            try { host.Runtime.Telemetry.SelectGpu(selected.Id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { gpu.Text = ex.Message; }
        };
        body.Children.Add(Card("采集设备", gpu, network, gpuChoice));
        return body;
    }

    private UIElement Connection()
    {
        var body = Page("设备与配对", Text("在 Android 端核对证书指纹，再输入一次性配对码。", 14, Secondary));
        var open = Action("生成配对码", primary: true);
        open.Click += (_, _) => StartPairing();
        var end = Action("结束配对");
        end.Click += (_, _) => EndPairing();
        body.Children.Add(Card("首次配对", code, expiration, Actions(open, end)));
        var addresses = host.Runtime.Addresses;
        var endpoints = addresses.Count == 0 ? "仅本机回环。请检查 Windows 的网络配置文件。" :
            string.Join(Environment.NewLine, addresses.Select(ip => $"wss://{ip}:{host.Port}/v1/stream"));
        body.Children.Add(Card("局域网连接", ReadOnly("连接地址", endpoints),
            ReadOnly("证书 SHA-256 指纹", host.Runtime.Identity.Fingerprint)));
        var revoke = Action("移除全部配对");
        revoke.Click += (_, _) => host.RevokePairings();
        body.Children.Add(Card("管理配对", Text("撤销已有凭据后，手机需要重新配对。", 14, Secondary), revoke));
        return body;
    }

    private UIElement Phone()
    {
        var body = Page("USB 手机", Text("将手机用数据线连接电脑，并在手机上允许 USB 调试。", 14, Secondary));
        var open = Action("打开屏幕与相机", primary: true);
        open.Click += (_, _) => host.OpenPhoneView();
        body.Children.Add(Card("手机画面", Text("用鼠标和键盘操作屏幕，或切换前置、后置相机。", 14, Secondary),
            Text("相机预览需要 Android 12 或更新版本。", 13, Secondary), open));
        usbToggle.Click += async (_, _) => await host.ToggleUsbAsync();
        wake.Click += async (_, _) => await host.TestUsbScreenAsync(true);
        sleep.Click += async (_, _) => await host.TestUsbScreenAsync(false);
        body.Children.Add(Card("随电脑开关屏", usbStatus,
            Text("电脑开机或唤醒时亮屏，睡眠、休眠或关机时息屏。", 14, Secondary), Actions(usbToggle, wake, sleep)));
        return body;
    }

    private UIElement Settings()
    {
        var body = Page("系统设置", Text("管理采集程序和 Windows 启动行为。", 14, Secondary));
        startup.Toggled += (_, _) => { if (!refreshing) host.SetStartup(startup.IsOn); };
        body.Children.Add(Card("登录后启动 Collector", startup));
        var setup = Action("打开驱动设置");
        setup.Click += (_, _) => host.OpenDriverSetup();
        body.Children.Add(Card("温度采集驱动", driver, setup));
        var quit = Action("退出 Collector");
        quit.Click += (_, _) => host.ExitThread();
        body.Children.Add(Card("关于", Text($"Windows x64 · {typeof(CollectorMainWindow).Assembly.GetName().Version}", 14, Secondary),
            Text("关闭主界面后，采集会继续在托盘运行。", 14, Secondary), quit));
        return body;
    }

    internal void Refresh()
    {
        var runtime = host.Runtime;
        var sample = runtime.Telemetry.Latest?.Snapshot;
        connection.Text = host.IsFaulted ? "采集服务异常" : sample is null ? "等待采集" :
            $"正在采集  ·  {runtime.Telemetry.ConnectionCount} 台手机";
        connection.Foreground = host.IsFaulted ? Warning : Accent;
        network.Text = runtime.Addresses.Count == 0 ? "网络 · 仅本机回环" :
            $"局域网 · {string.Join(" / ", runtime.Addresses)}";
        gpu.Text = sample?.Gpu is { } selected ? selected.Name : "等待显卡数据";
        updated.Text = sample is null ? "等待第一帧遥测数据" : $"最近采样 {sample.SampledAt.ToLocalTime():HH:mm:ss}";
        var metrics = sample?.Metrics ?? Metrics.Missing;
        SetReading(0, metrics.CpuUsage.Value, metrics.CpuUsage.Status, "%");
        SetReading(1, metrics.GpuUsage.Value, metrics.GpuUsage.Status, "%");
        SetReading(2, metrics.Ram.Percent, metrics.Ram.Status, "%");
        SetReading(3, metrics.Vram.Percent, metrics.Vram.Status, "%");
        SetReading(4, metrics.CpuTemperature.Value, metrics.CpuTemperature.Status, " °C");
        SetReading(5, metrics.GpuTemperature.Value, metrics.GpuTemperature.Status, " °C");
        RefreshPairing();
        refreshing = true;
        startup.IsOn = host.StartupEnabled;
        var available = runtime.Telemetry.Gpus;
        if (gpuChoice.ItemsSource is not GpuInfo[] shown || !shown.SequenceEqual(available))
            gpuChoice.ItemsSource = available;
        var selectedId = runtime.Telemetry.SelectedGpu;
        gpuChoice.SelectedItem = ((GpuInfo[])gpuChoice.ItemsSource).FirstOrDefault(adapter => adapter.Id == selectedId);
        gpuChoice.IsEnabled = available.Length > 0;
        refreshing = false;
        usbStatus.Text = host.UsbBusy ? "正在发送 USB 指令…" : host.UsbEnabled ? "屏幕联动已启用" : "屏幕联动已关闭";
        usbToggle.Content = host.UsbEnabled ? "关闭联动" : "启用联动";
        usbToggle.IsEnabled = wake.IsEnabled = sleep.IsEnabled = !host.UsbBusy;
    }

    internal void RefreshSettings() => driver.Text = PawnIoStatus.Read().Ready ? "PawnIO 已就绪" : "PawnIO 尚未就绪";

    internal void StartPairing()
    {
        navigation.SelectedItem = connectionNav;
        if (pairing is null || !host.Runtime.Pairing.WindowActive) pairing = host.Runtime.Pairing.OpenWindow();
        RefreshPairing();
    }

    private void RefreshPairing()
    {
        if (pairing is null) return;
        var active = host.Runtime.Pairing.WindowActive;
        code.Text = active ? pairing.Code : "配对码已失效";
        expiration.Text = active ? $"剩余 {Math.Max(0, (int)(pairing.ExpiresAt - DateTimeOffset.UtcNow).TotalSeconds)} 秒" :
            "可重新生成配对码。";
    }

    internal void EndPairing()
    {
        host.Runtime.Pairing.CloseWindow();
        pairing = null;
        code.Text = "尚未生成";
        expiration.Text = "";
    }

    internal void CloseForExit()
    {
        EndPairing();
        exiting = true;
        Close();
    }

    private void SetReading(int index, double? value, string status, string unit)
    {
        readings[index].Text = value is null ? "—" : $"{value.Value:0.0}{unit}";
        readings[index].Foreground = status == "stale" ? Warning : Accent;
        ToolTipService.SetToolTip(readings[index], status == "stale" ? "上一次有效读数" : value is null ? "读数不可用" : null);
    }

    private void AddPage(NavigationViewItem item, UIElement page)
    {
        item.Tag = page;
        navigation.MenuItems.Add(item);
    }

    private static NavigationViewItem Nav(string text, string glyph) => new() { Content = text, Icon = new FontIcon { Glyph = glyph } };
    private static StackPanel Page(string title, UIElement description) => new() { Padding = new Thickness(26, 20, 26, 26),
        Spacing = 14, Children = { Heading(title, 30), description } };
    private static Border Card(string title, params UIElement[] elements)
    {
        var contents = new StackPanel { Spacing = 8, Children = { Heading(title, 15) } };
        foreach (var element in elements) contents.Children.Add(element);
        return new Border { Background = Surface, BorderBrush = Edge, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(16), Child = contents };
    }
    private static StackPanel Actions(params Button[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var item in items) row.Children.Add(item);
        return row;
    }
    private static Button Action(string text, bool primary = false)
    {
        var button = new Button { Content = text, MinHeight = 34 };
        if (primary) { button.Background = Accent; button.Foreground = Background; }
        return button;
    }
    private static TextBox ReadOnly(string label, string value) => new() { Header = label, Text = value,
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Heading(string text, double size)
    {
        var heading = Text(text, size);
        heading.FontWeight = FontWeights.SemiBold;
        return heading;
    }
    private static TextBlock Text(string text, double size, Microsoft.UI.Xaml.Media.Brush? color = null) =>
        new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = color ?? Brush(0xF0F4F9) };
    private static SolidColorBrush Brush(uint rgb) =>
        new(Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
}
