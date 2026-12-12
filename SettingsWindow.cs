using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;
using CheckBox = System.Windows.Controls.CheckBox;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace ESCaptureSketch;

/// <summary>
/// 설정 창 (구현방법\설정창-구성.md 의 대형 구성): 왼쪽 목록·검색, 오른쪽 묶음 카드. 바꾸면 바로 적용하고 저장한다.
/// 단축키 칸은 누른 채 원하는 조합을 누르면 들어가고, 비울 때는 칸 오른쪽 ✕ 버튼을 쓴다.
/// </summary>
public sealed class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Func<string?> _applied;   // 전역 단축키를 다시 등록하고, 실패했으면 그 키 이름을 돌려준다
    private readonly Dictionary<string, (TextBox main, TextBox sub)> _rows = new();
    private readonly Dictionary<TextBox, string> _keyOwners = new();   // 키 칸 -> 그 동작의 이름 (겹침 경고용)
    private readonly HashSet<TextBox> _globalBoxes = new();
    internal string RowSummary() => string.Join(", ", _rows.Where(r => r.Key.StartsWith("Fav")).Select(r => $"{r.Key}={r.Value.main.Text}/{r.Value.sub.Text}"));
    internal void SelectTab(int i) => ShowPage(_pages[Math.Clamp(i, 0, _pages.Count - 1)]);
    internal void Search(string text) => _search.Text = text;   // 개발용

    private static SettingsWindow? _open;

    /// <summary>열려 있으면 닫는다 (마지막 편집창이 닫힐 때).</summary>
    public static void CloseIfOpen() => _open?.Close();

    public static void ShowSingle(AppSettings settings, Func<string?> applied)
    {
        // 칠판은 항상 위에 떠 있는 전체 화면 창이라, 설정 창도 위로 올리지 않으면 그 뒤에 가려져 조작할 수 없다.
        var board = System.Windows.Application.Current.Windows.OfType<EditorWindow>().Any(w => w.CoversScreen);
        if (_open != null) { _open.Topmost = board; _open.Activate(); return; }
        _open = new SettingsWindow(settings, applied);
        _open.Closed += (_, _) => { _open = null; MemoryTrimmer.ScheduleTrim(TimeSpan.FromSeconds(10)); };
        _open.Topmost = board;
        _open.Show();
        _open.Activate();
    }

    private sealed class Page
    {
        public required string Name;
        public required string Description;
        public required RadioButton Nav;
        public required ScrollViewer View;
        public required StackPanel Body;
        public readonly List<Action> Resets = new();
    }

    private readonly record struct Entry(Page Page, string Name, string Help, Border Row);

    private readonly List<Page> _pages = new();
    private readonly List<Entry> _entries = new();
    private Page _current = null!;
    private Page _building = null!;   // 지금 항목을 채우는 쪽
    private StackPanel? _card;         // 지금 항목을 넣는 카드

    private readonly TextBlock _title = new() { FontSize = 20, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _subtitle = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 12, 0) };
    private readonly Button _reset = new() { Padding = new Thickness(12, 5, 12, 5), VerticalAlignment = VerticalAlignment.Top };
    private readonly ContentControl _content = new() { Focusable = false };
    private readonly TextBox _search = new() { Margin = new Thickness(0, 0, 0, 10) };

    private SettingsWindow(AppSettings settings, Func<string?> applied)
    {
        _settings = settings;
        _applied = applied;

        Title = L.T("ESCaptureSketch 설정");
        ThemeService.Hook(this);
        Icon = AppIcon.Source;
        Width = 860;
        Height = Math.Min(760, SystemParameters.WorkArea.Height - 40);   // 작은 화면에서는 창이 화면 밖으로 나가지 않게
        ResizeMode = ResizeMode.CanMinimize;
        FontSize = 13;
        FontFamily = new FontFamily("Segoe UI, Malgun Gothic");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var styles = (ResourceDictionary)XamlReader.Parse(StyleXaml);
        foreach (var key in styles.Keys.Cast<object>().ToList()) Resources[key] = styles[key];
        ApplyColors();
        ThemeService.Changed += ApplyColors;
        Closed += (_, _) => { ThemeService.Changed -= ApplyColors; _settings.Save(); };   // 모아 두던 저장을 마친다
        SetResourceReference(BackgroundProperty, "WindowBg");
        SetResourceReference(ForegroundProperty, "Fg");
        _subtitle.SetResourceReference(TextBlock.ForegroundProperty, "SubFg");

        var nav = new StackPanel();
        AddPage(nav, 0xE713, L.T("일반"), L.T("그리기·글자·격자"), BuildGeneralPage);
        AddPage(nav, 0xE7F4, L.T("화면"), L.T("테마·언어·화이트보드·전체 화면"), BuildScreenPage);
        AddPage(nav, 0xE722, L.T("캡쳐"), L.T("고속 편집·소리·파일 저장·알림"), BuildCapturePage);
        AddPage(nav, 0xE765, L.T("단축키"), L.T("칸을 클릭하고 원하는 키 조합을 누르십시오. 비우기: 오른쪽 ✕, 해당 칸 기본값: 우클릭."), BuildKeysPage);
        AddPage(nav, 0xE770, L.T("시스템"), L.T("Windows 시작·파일 연결·창 닫기"), BuildSystemPage);
        var infoNav = new StackPanel();
        AddPage(infoNav, 0xE946, L.T("정보"), L.T("버전·연락처·라이선스"), BuildAboutPage);

        // 왼쪽: 검색, 탭 목록, 맨 아래 정보
        var searchHint = new TextBlock { Text = L.T("설정 검색"), IsHitTestVisible = false, Margin = new Thickness(11, 0, 0, 10), VerticalAlignment = VerticalAlignment.Center };
        searchHint.SetResourceReference(TextBlock.ForegroundProperty, "SubFg");
        var searchBox = new Grid();
        searchBox.Children.Add(_search);
        searchBox.Children.Add(searchHint);
        _search.TextChanged += (_, _) => { searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; ShowSearch(); };
        var side = new DockPanel { Margin = new Thickness(10, 12, 10, 10), LastChildFill = false };
        DockPanel.SetDock(searchBox, Dock.Top);
        DockPanel.SetDock(nav, Dock.Top);
        DockPanel.SetDock(infoNav, Dock.Bottom);
        side.Children.Add(searchBox);
        side.Children.Add(infoNav);
        side.Children.Add(nav);
        var sideBack = new Border { Width = 170, Child = side };
        sideBack.SetResourceReference(Border.BackgroundProperty, "SideBg");

        // 오른쪽: 머리말(고정) + 내용(스크롤)
        _reset.Content = L.T("이 탭 기본값으로");
        _reset.Click += (_, _) => ResetPage();
        var header = new DockPanel { Margin = new Thickness(20, 14, 20, 12) };
        DockPanel.SetDock(_reset, Dock.Right);
        header.Children.Add(_reset);
        var titles = new StackPanel();
        titles.Children.Add(_title);
        titles.Children.Add(_subtitle);
        header.Children.Add(titles);
        var right = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        right.Children.Add(header);
        right.Children.Add(_content);

        // 아래: 왼쪽에 "설정에 기본값 표시", 가운데 알림 줄, 오른쪽 닫기
        var close = new Button { Content = L.T("닫기"), Padding = new Thickness(18, 5, 18, 5), IsCancel = true };
        close.Click += (_, _) => Close();
        _showDefaults.IsChecked = _settings.ShowDefaults;
        _showDefaults.Style = (Style)Resources["Switch"];
        _showDefaults.Click += (_, _) => { _settings.ShowDefaults = _showDefaults.IsChecked == true; _settings.Save(); ApplyDefaultMarks(); };
        var showName = new TextBlock { Text = L.T("설정에 기본값 표시"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        AddDefault(showName, OnOff(Def.ShowDefaults));
        var show = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        show.Children.Add(_showDefaults);
        show.Children.Add(showName);
        AddHelp(show, showName, L.T("항목 이름 옆에 (B: 기본값)을 보여 줍니다."));
        var bottom = new DockPanel { Margin = new Thickness(14, 10, 14, 10) };
        DockPanel.SetDock(show, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        bottom.Children.Add(show);
        bottom.Children.Add(close);
        bottom.Children.Add(_message);
        var bottomLine = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = bottom };
        bottomLine.SetResourceReference(Border.BorderBrushProperty, "Line");

        var root = new DockPanel();
        DockPanel.SetDock(bottomLine, Dock.Bottom);
        DockPanel.SetDock(sideBack, Dock.Left);
        root.Children.Add(bottomLine);
        root.Children.Add(sideBack);
        root.Children.Add(right);
        Content = root;

        // 설명 말풍선이 열려 있으면 Esc 는 말풍선부터 닫는다.
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && HelpMark.CloseOpen()) e.Handled = true; };

        ApplyDefaultMarks();
        ShowPage(_pages[0]);
    }

    // ---- 모양 ----

    private const string StyleXaml = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Style x:Key="CardBox" TargetType="Border">
            <Setter Property="Background" Value="{DynamicResource Card}"/>
            <Setter Property="BorderBrush" Value="{DynamicResource Line}"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="CornerRadius" Value="10"/>
            <Setter Property="Padding" Value="8,2"/>
            <Setter Property="Margin" Value="0,0,0,16"/>
          </Style>
          <Style x:Key="Switch" TargetType="CheckBox">
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="VerticalAlignment" Value="Center"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="CheckBox">
                  <Border x:Name="Track" Width="42" Height="22" CornerRadius="11" Background="{DynamicResource Track}"
                          BorderThickness="1" BorderBrush="{DynamicResource SubFg}">
                    <Ellipse x:Name="Knob" Width="14" Height="14" Margin="3,0" HorizontalAlignment="Left" Fill="{DynamicResource SubFg}"/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsChecked" Value="True">
                      <Setter TargetName="Track" Property="Background" Value="{DynamicResource Accent}"/>
                      <Setter TargetName="Track" Property="BorderBrush" Value="{DynamicResource Accent}"/>
                      <Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right"/>
                      <Setter TargetName="Knob" Property="Fill" Value="White"/>
                    </Trigger>
                    <Trigger Property="IsKeyboardFocused" Value="True">
                      <Setter TargetName="Track" Property="BorderBrush" Value="{DynamicResource Fg}"/>
                    </Trigger>
                    <Trigger Property="IsEnabled" Value="False">
                      <Setter Property="Opacity" Value="0.4"/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
          <Style x:Key="Segment" TargetType="RadioButton">
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Foreground" Value="{DynamicResource Fg}"/>
            <Setter Property="Padding" Value="12,4"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="RadioButton">
                  <Border x:Name="Box" Background="Transparent" BorderBrush="Transparent" BorderThickness="1"
                          CornerRadius="6" Padding="{TemplateBinding Padding}">
                    <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center"/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsChecked" Value="True">
                      <Setter TargetName="Box" Property="Background" Value="{DynamicResource Selected}"/>
                      <Setter TargetName="Box" Property="BorderBrush" Value="{DynamicResource Accent}"/>
                    </Trigger>
                    <Trigger Property="IsKeyboardFocused" Value="True">
                      <Setter TargetName="Box" Property="BorderBrush" Value="{DynamicResource Fg}"/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
          <Style x:Key="NavItem" TargetType="RadioButton">
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Foreground" Value="{DynamicResource Fg}"/>
            <Setter Property="Margin" Value="0,1"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="RadioButton">
                  <Border x:Name="Box" Background="Transparent" CornerRadius="6" Padding="10,8">
                    <Grid>
                      <Border x:Name="Bar" Width="3" Margin="-10,-4,0,-4" HorizontalAlignment="Left" CornerRadius="2" Background="{DynamicResource Accent}" Visibility="Collapsed"/>
                      <StackPanel Orientation="Horizontal">
                        <TextBlock Text="{TemplateBinding Tag}" FontFamily="Segoe MDL2 Assets" Width="26" VerticalAlignment="Center"/>
                        <ContentPresenter VerticalAlignment="Center"/>
                      </StackPanel>
                    </Grid>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="Box" Property="Background" Value="{DynamicResource Track}"/>
                    </Trigger>
                    <Trigger Property="IsKeyboardFocused" Value="True">
                      <Setter TargetName="Box" Property="Background" Value="{DynamicResource Track}"/>
                    </Trigger>
                    <Trigger Property="IsChecked" Value="True">
                      <Setter TargetName="Box" Property="Background" Value="{DynamicResource NavSel}"/>
                      <Setter TargetName="Bar" Property="Visibility" Value="Visible"/>
                      <Setter Property="FontWeight" Value="SemiBold"/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
        </ResourceDictionary>
        """;

    private void ApplyColors()
    {
        var dark = ThemeService.IsDark;
        void Set(string key, int light, int night)
        {
            var c = dark ? night : light;
            Resources[key] = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c));
        }
        Set("WindowBg", 0xF3F3F3, 0x202020);
        Set("SideBg", 0xEAEAEA, 0x181818);
        Set("Card", 0xFFFFFF, 0x2B2B2B);
        Set("Line", 0xDDDDDD, 0x3D3D3D);
        Set("Fg", 0x1B1B1B, 0xE8E8E8);
        Set("SubFg", 0x6B6B6B, 0xA6A6A6);
        Set("Track", 0xE6E6E6, 0x383838);
        Set("Selected", 0xFFFFFF, 0x4A4A4A);
        Set("NavSel", 0xCDE2F8, 0x2E4560);   // 왼쪽 목록의 선택 항목: 연한 파란 바탕 + 왼쪽 막대
        Set("Accent", 0x2F7CD6, 0x3C96E0);
    }

    // ---- 탭과 검색 ----

    private void AddPage(StackPanel nav, int glyph, string name, string description, Action build)
    {
        var button = new RadioButton { GroupName = "nav", Content = name, Tag = ((char)glyph).ToString(), Style = (Style)Resources["NavItem"] };
        nav.Children.Add(button);
        var body = new StackPanel { Margin = new Thickness(20, 0, 20, 8) };
        var page = new Page { Name = name, Description = description, Nav = button, Body = body,
            View = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body, Focusable = false } };
        button.Click += (_, _) => { _search.Text = ""; ShowPage(page); };
        _pages.Add(page);
        _building = page;
        _card = null;
        build();
    }

    private void ShowPage(Page page)
    {
        HelpMark.CloseOpen();
        _current = page;
        page.Nav.IsChecked = true;
        _title.Text = page.Name;
        _subtitle.Text = page.Description;
        _reset.Visibility = page.Resets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _message.Text = "";
        _content.Content = page.View;
    }

    private void ShowSearch()
    {
        var q = _search.Text.Trim();
        if (q.Length == 0) { if (_current != null) ShowPage(_current); return; }
        var found = _entries.Where(e => e.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                     || e.Help.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var list = new StackPanel { Margin = new Thickness(20, 0, 20, 8) };
        foreach (var entry in found)
        {
            var b = new Button
            {
                Content = new TextBlock { Text = $"{entry.Page.Name}  ›  {entry.Name}", TextWrapping = TextWrapping.Wrap },
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 0, 4),
            };
            b.Click += (_, _) => { _search.Text = ""; ShowPage(entry.Page); Highlight(entry.Row); };
            list.Children.Add(b);
        }
        _title.Text = L.T("검색 결과");
        _subtitle.Text = found.Count == 0 ? L.T("찾는 항목이 없습니다.") : L.F("{0}개", found.Count);
        _reset.Visibility = Visibility.Collapsed;
        _content.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list, Focusable = false };
    }

    /// <summary>그 줄이 보이게 스크롤하고 잠깐 칠한다.</summary>
    private static void Highlight(Border row)
    {
        row.Dispatcher.InvokeAsync(async () =>
        {
            var below = (row.Tag as FrameworkElement)?.ActualHeight ?? 0;   // 분류 제목이면 그 카드 높이
            row.BringIntoView(new Rect(0, 0, row.ActualWidth, row.ActualHeight + below));
            row.SetResourceReference(Border.BackgroundProperty, "Track");
            await Task.Delay(1200);
            row.Background = Brushes.Transparent;
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ResetPage()
    {
        var page = _current;
        if (!Confirm(L.F("'{0}' 탭의 설정을 기본값으로 되돌릴까요? 바로 적용되며 되돌릴 수 없습니다.", page.Name))) return;
        foreach (var reset in page.Resets) reset();
        Say(L.T("기본값으로 되돌렸습니다."), false);
    }

    /// <summary>테마를 따르는 확인 창.</summary>
    private bool Confirm(string text)
    {
        var w = new Window
        {
            Title = Title, Owner = this, Topmost = Topmost, SizeToContent = SizeToContent.Height, Width = 420, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, FontSize = FontSize, FontFamily = FontFamily,
        };
        ThemeService.Hook(w);
        var yes = new Button { Content = L.T("되돌리기"), Padding = new Thickness(16, 5, 16, 5), Margin = new Thickness(0, 0, 8, 0) };
        var no = new Button { Content = L.T("취소"), Padding = new Thickness(16, 5, 16, 5), IsCancel = true, IsDefault = true };
        yes.Click += (_, _) => w.DialogResult = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(yes);
        buttons.Children.Add(no);
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(buttons);
        w.Content = panel;
        return w.ShowDialog() == true;
    }

    // ---- 카드와 줄 ----

    /// <summary>분류 이름과 카드를 새로 연다. 뒤의 줄들은 이 카드에 들어간다.</summary>
    private void Group(string name)
    {
        var title = new Border
        {
            Child = new TextBlock { Text = name, FontWeight = FontWeights.SemiBold },
            Padding = new Thickness(2, 0, 2, 0), Margin = new Thickness(0, 0, 0, 6), CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent,
        };
        _building.Body.Children.Add(title);
        _card = new StackPanel();
        var box = new Border { Child = _card, Style = (Style)Resources["CardBox"] };
        _building.Body.Children.Add(box);
        title.Tag = box;   // 검색으로 갈 때 제목 아래 카드까지 보이게
        _entries.Add(new Entry(_building, name, "", title));   // 분류 이름도 검색된다
    }

    private Border AddRow(UIElement content, string name, string help)
    {
        if (_card!.Children.Count > 0)
        {
            var line = new Border { Height = 1, Margin = new Thickness(8, 0, 8, 0) };
            line.SetResourceReference(Border.BackgroundProperty, "Line");
            _card.Children.Add(line);
        }
        var row = new Border { Child = content, Padding = new Thickness(8, 9, 8, 9), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent };
        _card.Children.Add(row);
        _entries.Add(new Entry(_building, name, help, row));
        return row;
    }

    /// <summary>이름(왼쪽, 기본값 표시와 ? 설명) + 조작 컨트롤(오른쪽). below 면 컨트롤을 이름 아래에 둔다.</summary>
    private Border Item(string name, string? def, string help, FrameworkElement control, bool below = false)
    {
        var label = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        if (def != null) AddDefault(label, def);
        // 긴 이름은 줄을 바꾸고, ? 는 이름 바로 뒤에 붙는다.
        var head = new Grid { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(label);
        AddHelp(head, label, help);

        Panel content;
        if (below)
        {
            content = new StackPanel();
            control.Margin = new Thickness(0, 8, 0, 0);
            content.Children.Add(head);
            content.Children.Add(control);
        }
        else
        {
            content = new DockPanel();
            DockPanel.SetDock(control, Dock.Right);
            control.Margin = new Thickness(12, 0, 0, 0);
            control.VerticalAlignment = VerticalAlignment.Center;
            content.Children.Add(control);
            content.Children.Add(head);
        }
        return AddRow(content, name, help);
    }

    /// <summary>
    /// 설명은 이름의 툴팁이 기본이다. 말풍선 폭에서 3줄을 넘는 정말 긴 설명만 ? 버튼으로 둔다 (둘이 섞이면 헷갈린다).
    /// </summary>
    private void AddHelp(Panel head, TextBlock name, string help)
    {
        if (help.Length == 0) return;
        if (HelpLines(help) <= TooltipLines)
        {
            MarkToolTip(name, help);
            return;
        }
        var mark = new HelpMark { Text = help };
        Grid.SetColumn(mark, 1);   // 이름 줄(Grid)에서는 이름 바로 뒤 칸
        head.Children.Add(mark);
    }

    private const int TooltipLines = 3;

    /// <summary>말풍선 폭에서 설명이 몇 줄이 되는지.</summary>
    private int HelpLines(string help)
    {
        var probe = new TextBlock { Text = help.Replace("**", ""), FontFamily = FontFamily, FontSize = HelpMark.TextSize, TextWrapping = TextWrapping.Wrap };
        probe.Measure(new System.Windows.Size(HelpMark.TextWidth, double.PositiveInfinity));
        double height = probe.DesiredSize.Height;
        probe.Text = "가";
        probe.InvalidateMeasure();
        probe.Measure(new System.Windows.Size(HelpMark.TextWidth, double.PositiveInfinity));
        return (int)Math.Round(height / probe.DesiredSize.Height);
    }

    /// <summary>툴팁이 있는 이름은 올리기 전에도 알 수 있게 옅은 점선 밑줄을 긋는다.</summary>
    private static void MarkToolTip(TextBlock name, string help)
    {
        // 회색 하나로 라이트·다크 양쪽에서 보인다.
        var pen = new System.Windows.Media.Pen(System.Windows.Media.Brushes.Gray, 1)
        {
            DashStyle = new System.Windows.Media.DashStyle(new double[] { 2, 2 }, 0),
        };
        name.TextDecorations = new TextDecorationCollection
        {
            new TextDecoration(TextDecorationLocation.Underline, pen, 2, TextDecorationUnit.Pixel, TextDecorationUnit.Pixel),
        };
        NameTip.Attach(name, help);
    }

    private static string OnOff(bool on) => on ? L.T("켬") : L.T("끔");

    /// <summary>미는 스위치 한 줄. 누르는 즉시 set 을 부르고 저장한다.</summary>
    private void Switch(string name, bool value, bool def, string help, Action<bool> set)
    {
        var box = new CheckBox { Style = (Style)Resources["Switch"], IsChecked = value };
        System.Windows.Automation.AutomationProperties.SetName(box, name);
        box.Checked += (_, _) => { set(true); Commit(); };
        box.Unchecked += (_, _) => { set(false); Commit(); };
        _building.Resets.Add(() => box.IsChecked = def);
        Item(name, OnOff(def), help, box);
    }

    /// <summary>선택 버튼 한 줄. vertical 이면 선택지를 세로로 놓고 이름 아래에 둔다.</summary>
    private RadioButton[] Segments(string name, (string Value, string Text)[] options, string value, string def, string help,
        Action<string> set, bool vertical = false, UIElement? extra = null)
    {
        var group = "seg" + _entries.Count;
        var panel = new StackPanel { Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal };
        var buttons = options.Select(o => new RadioButton
        {
            Content = o.Text, Tag = o.Value, GroupName = group, Style = (Style)Resources["Segment"],
            HorizontalContentAlignment = vertical ? HorizontalAlignment.Left : HorizontalAlignment.Center,
        }).ToArray();
        (buttons.FirstOrDefault(b => (string)b.Tag == value) ?? buttons.First(b => (string)b.Tag == def)).IsChecked = true;
        foreach (var b in buttons)
        {
            b.Checked += (_, _) => { set((string)b.Tag); Commit(); };
            panel.Children.Add(b);
        }
        var track = new Border { Child = panel, CornerRadius = new CornerRadius(8), Padding = new Thickness(3), HorizontalAlignment = vertical ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
        track.SetResourceReference(Border.BackgroundProperty, "Track");
        FrameworkElement control = track;
        if (extra != null)
        {
            var both = new StackPanel { Orientation = Orientation.Horizontal };
            both.Children.Add(track);
            both.Children.Add(extra);
            control = both;
        }
        _building.Resets.Add(() => buttons.First(b => (string)b.Tag == def).IsChecked = true);
        var defText = options.First(o => o.Value == def).Text;
        Item(name, defText.Split(' ', '·')[0], help, control, below: vertical);
        return buttons;
    }

    /// <summary>슬라이더 한 줄. 움직이는 동안 바로 적용하고, 파일 저장은 잠시 모아서 한다.</summary>
    private Border Range(string name, double min, double max, double value, double def, Func<double, string> fmt,
        string help, Action<int> set, UIElement? extra = null)
    {
        var slider = new System.Windows.Controls.Slider
        {
            Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), SmallChange = 1, LargeChange = 10,
            IsSnapToTickEnabled = true, TickFrequency = 1, Width = 200, VerticalAlignment = VerticalAlignment.Center,
        };
        System.Windows.Automation.AutomationProperties.SetName(slider, name);
        var text = new TextBlock { Width = 52, Text = fmt(slider.Value), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        slider.ValueChanged += (_, _) => { text.Text = fmt(slider.Value); set((int)slider.Value); _settings.SaveSoon(); };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(slider);
        row.Children.Add(text);
        if (extra != null) row.Children.Add(extra);
        _building.Resets.Add(() => slider.Value = def);
        return Item(name, fmt(def), help, row);
    }

    /// <summary>바꾼 값을 저장하고, 열려 있는 편집창이 다시 읽게 알린다.</summary>
    private void Commit()
    {
        _settings.Save();
        AppSettings.NotifyKeysChanged();
    }

    // ---- 기본값 표시: 항목 이름 뒤의 "(B: 기본값)". 값은 새 AppSettings 에서 읽어 실제 기본값과 어긋나지 않게 한다. ----

    private static readonly AppSettings Def = new();
    private readonly CheckBox _showDefaults = new();
    private readonly List<Action<bool>> _defaultMarks = new();

    private void ApplyDefaultMarks()
    {
        foreach (var mark in _defaultMarks) mark(_showDefaults.IsChecked == true);
    }

    private void AddDefault(TextBlock name, string value)
    {
        var run = new System.Windows.Documents.Run { FontWeight = FontWeights.Normal };
        run.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "SubFg");
        name.Inlines.Add(run);
        _defaultMarks.Add(on => run.Text = on ? $" (B: {value})" : "");
    }

    // ---- 일반 ----

    private void BuildGeneralPage()
    {
        Group(L.T("편집"));
        Switch(L.T("도형을 그린 직후 이동 활성화"), _settings.ShapeEdit, Def.ShapeEdit,
            L.T("선·네모·동그라미·화살표를 그린 직후 사각 점선으로 이동 활성화"),
            v => { _settings.ShapeEdit = v; EditOptions.ShapeEdit = v; });
        Switch(L.T("커서 위치에 새 글자 시작"), _settings.TextNewAtCursor, Def.TextNewAtCursor,
            L.T("글자 편집 중 커서가 상자 밖일 때 타이핑하면 커서 위치에 새 글자 시작"), v => _settings.TextNewAtCursor = v);
        Switch(L.T("글자 입력 중 커서 자동 보정"), _settings.TextCursorFollow, Def.TextCursorFollow,
            L.T("글자를 지워 커서가 상자 밖에 남으면 글자 왼쪽 아래로 옮깁니다."),
            v => _settings.TextCursorFollow = v);
        Switch(L.T("글상자 안 커서 반투명"), _settings.TextCursorFade, Def.TextCursorFade,
            L.T("글자 편집 중 마우스 커서가 글상자 안에 있으면 흐리게 표시해 글자가 가려지지 않게 합니다."),
            v => { _settings.TextCursorFade = v; EditOptions.TextCursorFade = v; });
        Range(L.T("굵기 기본값"), 1, 100, _settings.DefaultWidth, Def.DefaultWidth, v => $"{v:0} px",
            L.T("편집창의 \"굵기를 기본값으로\" 단추와 단축키가 되돌리는 선 굵기"), v => _settings.DefaultWidth = v);

        BuildStartPenGroup();

        Group(L.T("글자"));
        var families = SkiaSharp.SKFontManager.Default.FontFamilies.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        if (!families.Contains(_settings.TextFont)) families.Insert(0, _settings.TextFont);
        var font = new ComboBox { IsEditable = false, Width = 300, MaxDropDownHeight = 320, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var f in families) font.Items.Add(new ComboBoxItem { Content = f, FontFamily = new FontFamily(f) });
        font.SelectedIndex = families.IndexOf(_settings.TextFont);
        var sample = new TextBlock { FontSize = 22, Margin = new Thickness(0, 10, 0, 0), Text = L.English ? "ABC abc 123 ?!" : "가나다라 ABC abc 123 ?!" };
        void Sample() { try { sample.FontFamily = new FontFamily(_settings.TextFont); } catch { } }
        Sample();
        font.SelectionChanged += (_, _) =>
        {
            if ((font.SelectedItem as ComboBoxItem)?.Content is not string f) return;
            _settings.TextFont = f;
            ESCaptureSketch.Item.SetFont(f);
            Sample();
            Commit();
            AppSettings.NotifyFontChanged();
        };
        _building.Resets.Add(() =>
        {
            var def = font.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Content == Def.TextFont);
            if (def != null) font.SelectedItem = def;
        });
        var fontBox = new StackPanel();
        fontBox.Children.Add(font);
        fontBox.Children.Add(sample);
        Item(L.T("글자 글꼴"), Def.TextFont.Split(' ')[0], L.T("글자 도구와 마커 숫자에 쓰입니다. 한글이 없는 글꼴을 고르면 한글이 깨져 보일 수 있습니다."), fontBox, below: true);
        Range(L.T("글자 크기 보정"), 0, 60, _settings.TextSizeAdjust, Def.TextSizeAdjust, v => $"+{v:0}",
            L.T("글자를 입력할 때의 글자 크기 = 굵기 + 이 값 (기본 18). 값을 키우면 같은 굵기에서 글자가 커집니다."),
            v => { _settings.TextSizeAdjust = v; ESCaptureSketch.Item.TextAdjust = v; AppSettings.NotifyFontChanged(); });

        Group(L.T("격자"));
        void ApplyGrid() { GridOptions.Apply(_settings); AppSettings.NotifyGridChanged(); }
        Range(L.T("칸 크기"), 20, 200, _settings.GridCellSize, Def.GridCellSize, v => $"{v:0} px", "", v => { _settings.GridCellSize = v; ApplyGrid(); });
        Range(L.T("좌표 글자 크기"), 10, 36, _settings.GridLabelSize, Def.GridLabelSize, v => $"{v:0} px", "", v => { _settings.GridLabelSize = v; ApplyGrid(); });
        Switch(L.T("복사·저장에 격자 띠 포함"), _settings.GridExportBands, Def.GridExportBands,
            L.T("복사·저장에 격자의 행 번호·열 글자 띠도 포함"), v => { _settings.GridExportBands = v; GridOptions.Apply(_settings); });
    }

    private void BuildStartPenGroup()
    {
        Group(L.T("편집창을 열 때 색·굵기"));
        var swatch = Swatch();
        swatch.ToolTip = L.T("누르면 색을 고릅니다.");
        void ShowColor() => Paint(swatch, _settings.StartColor);
        ShowColor();
        Border? widthRow = null;
        // '지정 굵기'는 사용자 지정일 때만 쓴다: 숨기지 않고 흐리게 막는다.
        void EnableWidth()
        {
            if (widthRow == null) return;
            widthRow.IsEnabled = _settings.StartPenMode == "Custom";
            widthRow.Opacity = widthRow.IsEnabled ? 1 : 0.4;
        }
        var modes = Segments(L.T("시작 색·굵기"), new[] { ("Fixed", L.T("고정값")), ("Preset", L.T("도구함 1번 (F1)")), ("Custom", L.T("사용자 지정")), ("Last", L.T("마지막 사용")) },
            _settings.StartPenMode, Def.StartPenMode,
            L.T("편집창을 새로 열 때의 색·굵기입니다. 고정값은 다크 테마 흰색·라이트 테마 검정, 7px 입니다. 도구함이 없으면 고정값을 씁니다."),
            v => { _settings.StartPenMode = v; EnableWidth(); });
        // 색 칸은 '사용자 지정' 단추 안에 둔다 (뒤에 항목이 더 있어 줄 끝에 두면 어느 것의 색인지 헷갈린다).
        var custom = new StackPanel { Orientation = Orientation.Horizontal };
        custom.Children.Add(new TextBlock { Text = (string)modes[2].Content, VerticalAlignment = VerticalAlignment.Center });
        swatch.Width = 22;
        swatch.Height = 16;
        custom.Children.Add(swatch);
        modes[2].Content = custom;
        widthRow = Range(L.T("지정 굵기"), 1, 100, _settings.StartWidth, Def.StartWidth, v => $"{v:0} px", "", v => _settings.StartWidth = v);
        EnableWidth();
        _building.Resets.Add(() => { _settings.StartColor = Def.StartColor; ShowColor(); Commit(); });
        // 색 칸을 눌러 색을 고르면 사용자 지정이 선택된다.
        // 단추 안이라 눌림을 먼저 받아 처리한다 (뗌 알림은 단추가 가져간다).
        swatch.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (PickColor(_settings.StartColor) is not { } rgb) return;
                _settings.StartColor = rgb;
                ShowColor();
                modes[2].IsChecked = true;
                Commit();
            }));
        };
    }

    // ---- 화면 ----

    private int _wbColor;
    private readonly Border _wbSwatch = Swatch();

    /// <summary>누르면 색을 고르는 색 칸.</summary>
    private static Border Swatch() => new() { Width = 28, Height = 22, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };

    private static void Paint(Border swatch, int rgb) => swatch.Background = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    /// <summary>색 고르기 창. 확인을 누르면 0xRRGGBB, 취소면 null.</summary>
    private int? PickColor(int rgb)
    {
        var dlg = new ColorPickerWindow(new SkiaSharp.SKColor(0xFF000000u | (uint)rgb), _settings.CustomColors) { Owner = this };
        var ok = dlg.ShowDialog() == true;
        _settings.CustomColors = dlg.CustomColors;
        _settings.Save();
        return ok ? (dlg.Result.Red << 16) | (dlg.Result.Green << 8) | dlg.Result.Blue : null;
    }

    private void BuildScreenPage()
    {
        Group(L.T("모양"));
        Segments(L.T("테마"), new[] { ("System", L.T("시스템")), ("Light", L.T("라이트")), ("Dark", L.T("다크")) }, _settings.Theme, Def.Theme,
            L.T("'시스템'은 Windows 의 앱 모드 설정을 따릅니다."),
            v => { _settings.Theme = v; ThemeService.Apply(v); });
        // 언어: 시작할 때 한 번 정하므로 다시 시작해야 적용된다. 제목은 어느 언어에서나 찾을 수 있게 두 말을 함께 쓴다.
        Segments(L.T("언어 / Language"), new[] { ("System", L.T("시스템")), ("ko", "한국어"), ("en", L.T("영어")) }, _settings.Language, Def.Language,
            L.T("바꾼 언어는 프로그램을 종료하고 다시 시작하면 적용됩니다."),
            v => { _settings.Language = v; Say(L.T("저장했습니다. 언어는 프로그램을 다시 시작하면 적용됩니다."), false); });
        Segments(L.T("도구 줄 표시 내용"), new[] { ("name", L.T("이름")), ("key", L.T("단축키")) },
            _settings.ToolbarShowKeys ? "key" : "name", Def.ToolbarShowKeys ? "key" : "name",
            L.T("편집창 위쪽 단추의 글자를 이름(볼펜, 선 …) 또는 단축키(Ctrl+1 …)로 보여 줍니다. 단축키가 비어 있는 단추는 이름으로 보입니다."),
            v => _settings.ToolbarShowKeys = v == "key");

        Group(L.T("화이트보드"));
        SetWbColor(_settings.WhiteboardColor);
        void Board()
        {
            _settings.WhiteboardColor = _wbColor;
            _settings.Save();
            ThemeService.SetWhiteboardMode(_settings.Whiteboard, _wbColor, _settings.WhiteboardDotPattern, _settings.WhiteboardForPaste);
        }
        _wbSwatch.ToolTip = L.T("누르면 바탕색을 고릅니다.");
        var boards = Segments(L.T("바탕색"), new[] { ("Theme", L.T("테마색")), ("Black", L.T("검정")), ("White", L.T("흰색")), ("Chalk", L.T("칠판색")), ("Custom", L.T("사용자 지정")) },
            _settings.Whiteboard, Def.Whiteboard,
            L.T("'테마색'은 테마의 색을 따르고, '사용자 지정'은 옆의 색 칸의 색을 씁니다. 색 칸을 누르면 색을 고릅니다."),
            v => { _settings.Whiteboard = v; Board(); }, extra: _wbSwatch);
        _building.Resets.Add(() => { SetWbColor(Def.WhiteboardColor); Board(); });
        Switch(L.T("점 무늬 배경"), _settings.WhiteboardDotPattern, Def.WhiteboardDotPattern,
            L.T("화이트보드 바탕에 네모 점을 깝니다. 확대할수록 커집니다. 복사·저장한 그림에도 나옵니다."), v => { _settings.WhiteboardDotPattern = v; Board(); });
        Switch(L.T("붙여넣기 편집에도 바탕색 사용"), _settings.WhiteboardForPaste, Def.WhiteboardForPaste,
            L.T("클립보드 이미지로 편집할 때 그림 바깥의 빈 바탕에도 화이트보드 바탕색을 씁니다."), v => { _settings.WhiteboardForPaste = v; Board(); });
        // 색 선택 창은 색 칸을 눌렀을 때만 연다. 색을 고르면 사용자 지정이 선택된다.
        _wbSwatch.MouseLeftButtonUp += (_, _) =>
        {
            if (PickColor(_wbColor) is not { } rgb) return;
            SetWbColor(rgb);
            boards[4].IsChecked = true;
            Board();
        };

        Group(L.T("칠판"));
        Segments(L.T("칠판 실시간 블러"), new[] { ("0", L.T("찍어 둠")), ("1", L.T("저강도 블러")), ("2", L.T("고강도 블러")) },
            _settings.ChalkLiveBlur.ToString(), Def.ChalkLiveBlur.ToString(),
            L.T("• 이 블러 방식은 칠판에서만 적용됩니다.\n• '찍어둠'은 블러를 정한 순간의 화면을 흐려 덮습니다.(선 굵기에 따라 블러 강도 달라짐)\n• '저강도 블러'와 '고강도 블러'는 Windows의 배경 블러를 써서 블러 아래의 화면 실시간 변화가 반영됩니다. 하지만 선 굵기 변화를 통한 블러 강도 조절은 사용되지 않습니다.\n• 이 설정의 변화는 **'칠판을 다시 열면 적용'**됩니다."),
            v => { _settings.ChalkLiveBlur = int.Parse(v); LiveBlur.Mode = _settings.ChalkLiveBlur; });

        var btnModes = new[] { ("0", L.T("숨기기")), ("1", L.T("아이콘")), ("2", L.T("표시")) };
        Segments(L.T("복원 단추"), btnModes, _settings.RestoreButtonMode.ToString(), Def.RestoreButtonMode.ToString(),
            L.T("F11 로 메뉴를 숨겼을 때의 복원 단추. '숨기기'는 보이지 않게 합니다(F11 키로만 되돌림). '아이콘'은 글자 없이 그림만 화면 오른쪽 끝에 붙여 보입니다."),
            v => _settings.RestoreButtonMode = int.Parse(v));
        Segments(L.T("창 제어 단추"), btnModes, _settings.ChalkPassButtonMode.ToString(), Def.ChalkPassButtonMode.ToString(),
            L.T("칠판에서 F11 로 메뉴를 숨겼을 때의 창 제어 단추. '숨기기'는 보이지 않게 합니다. '아이콘'은 글자 없이 그림만 화면 오른쪽 끝(복원 단추가 있으면 그 왼쪽)에 붙여 보입니다."),
            v => _settings.ChalkPassButtonMode = int.Parse(v));
    }

    private void SetWbColor(int rgb)
    {
        _wbColor = rgb & 0xFFFFFF;
        Paint(_wbSwatch, _wbColor);
    }

    // ---- 캡쳐 ----

    private void BuildCapturePage()
    {
        Group(L.T("고속 편집 (Alt+`)"));
        Segments(L.T("여는 방식"), new[] { ("Capture", L.T("전체화면 캡쳐 (화면을 멈춰 놓고 편집)")), ("Chalk", L.T("칠판 (뒤 화면이 계속 보임)")) },
            _settings.QuickEditMode == "Chalk" ? "Chalk" : "Capture", "Capture",
            L.T("전체화면 캡쳐: 커서가 있는 모니터를 찍어 편집창으로 불러온 뒤 전체 화면(F11)으로 맞춰 엽니다.\n칠판: 투명한 칠판을 최대화 상태로 엽니다."),
            v => _settings.QuickEditMode = v, vertical: true);
        Switch(L.T("고속 편집 시작음"), _settings.SoundOnQuickStart, Def.SoundOnQuickStart,
            L.T("고속 편집을 시작할 때(Alt+`) 시작음"), v => _settings.SoundOnQuickStart = v);

        Group(L.T("캡쳐"));
        Range(L.T("지연 시간"), 1, 30, _settings.CaptureDelaySeconds, Def.CaptureDelaySeconds, v => L.F("{0:0}초", v),
            L.T("캡쳐 메뉴의 \"7 x초 후 전체화면\"이 기다리는 시간 (기본 3초)"), v => _settings.CaptureDelaySeconds = v);
        Switch(L.T("캡처 후 알림 표시"), _settings.NotifyAfterCapture, Def.NotifyAfterCapture,
            L.T("캡처 후 알림 표시 (클립보드에 복사했다는 알림)"), v => _settings.NotifyAfterCapture = v);
        Switch(L.T("띄운 이미지에 테두리"), _settings.PinImageBorder, Def.PinImageBorder,
            L.T("클립보드 이미지를 띄우는 창에 둥근 검은 테두리를 두릅니다. 다음에 띄우는 창부터 적용됩니다."), v => _settings.PinImageBorder = v);

        Group(L.T("소리"));
        Switch(L.T("일반 캡쳐 찰칵 소리"), _settings.SoundOnCapture, Def.SoundOnCapture,
            L.T("일반 캡쳐(사각형·창·전체화면)에 찰칵 소리"), v => _settings.SoundOnCapture = v);
        Switch(L.T("x초 후 캡쳐에 찰칵 소리"), _settings.SoundOnDelayedCapture, Def.SoundOnDelayedCapture, "", v => _settings.SoundOnDelayedCapture = v);
        Switch(L.T("전체 복사 찰칵 소리"), _settings.SoundOnCopy, Def.SoundOnCopy,
            L.T("편집창에서 전체 복사(Ctrl+C·복사 버튼)에 찰칵 소리"), v => _settings.SoundOnCopy = v);
        var listen = new Button { Content = L.T("들어보기"), Padding = new Thickness(10, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center };
        listen.Click += (_, _) => ShutterSound.Play(_settings.ShutterVolume);
        Range(L.T("소리 크기"), 0, 100, _settings.ShutterVolume, Def.ShutterVolume, v => $"{v:0}%",
            L.T("찰칵 소리와 고속 편집 시작음의 크기 (기본 100%). 0% 는 소리를 내지 않습니다."), v => _settings.ShutterVolume = v, listen);

        Group(L.T("파일 저장"));
        var folder = new TextBox { IsReadOnly = true, Width = 420, VerticalContentAlignment = VerticalAlignment.Center };
        void ShowFolder(string path) { folder.Text = path; folder.ToolTip = path; }
        ShowFolder(FullShot.Folder(_settings));
        void SetFolder(string path)
        {
            ShowFolder(path);
            // 기본 폴더 그대로면 비워 둔다 (사진 폴더를 옮겨도 따라가게)
            _settings.FullShotFolder = string.Equals(path, FullShot.DefaultFolder, StringComparison.OrdinalIgnoreCase) ? "" : path;
            _settings.Save();
        }
        var browse = new Button { Content = L.T("찾아보기…"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("저장 폴더"), InitialDirectory = System.IO.Directory.Exists(folder.Text) ? folder.Text : "" };
            if (dlg.ShowDialog(this) == true) SetFolder(dlg.FolderName);
        };
        var folderRow = new StackPanel { Orientation = Orientation.Horizontal };
        folderRow.Children.Add(folder);
        folderRow.Children.Add(browse);
        _building.Resets.Add(() => SetFolder(FullShot.DefaultFolder));
        Item(L.T("저장 폴더"), "ESCaptureSketch",
            L.T("전체화면 파일 저장(단축키·트레이 우클릭 메뉴)과 캡쳐 메뉴의 'F1 파일저장'이 쓰는 폴더입니다. 기본은 사진 폴더 아래의 ESCaptureSketch 입니다."), folderRow, below: true);
        Segments(L.T("저장 형식"), new[] { ("png", "PNG"), ("jpg", "JPG") }, _settings.FullShotFormat == "jpg" ? "jpg" : "png", "png",
            L.T("전체화면 파일 저장과 'F1 파일저장'의 형식입니다."), v => _settings.FullShotFormat = v);
        Range(L.T("JPG 품질"), 50, 100, _settings.JpgQuality, Def.JpgQuality, v => $"{v:0}",
            L.T("JPG 로 저장할 때의 품질 (기본 95). 높을수록 화질이 좋고 파일이 커집니다. PNG 에는 영향이 없습니다."), v => _settings.JpgQuality = v);
    }

    // ---- 시스템 ----

    private void BuildSystemPage()
    {
        Group(L.T("시작"));
        // 자동 시작은 기본값이 없으므로(첫 실행에 묻는다) 표시와 되돌리기에서 뺀다.
        var auto = new CheckBox { Style = (Style)Resources["Switch"], IsChecked = AutoStart.IsEnabled() };
        System.Windows.Automation.AutomationProperties.SetName(auto, L.T("Windows 시작 시 자동 실행"));
        auto.Click += (_, _) =>
        {
            var want = auto.IsChecked == true;
            if (AutoStart.Set(want)) { _message.Text = ""; return; }
            auto.IsChecked = !want;
            Say(L.T("자동 시작을 바꾸지 못했습니다. 로그를 확인하십시오."), true);
        };
        Item(L.T("Windows 시작 시 자동 실행"), OnOff(true), "", auto);   // 기본값 표시는 켬. '이 탭 기본값으로'와 첫 실행의 물음은 그대로다.

        Group(L.T("파일 연결"));
        Switch(L.T(".escs 파일 연결"), _settings.AssociateEscs, Def.AssociateEscs,
            L.T(".escs 파일을 이 프로그램에 연결 (아이콘 표시·두 번 눌러 열기)"),
            v => { _settings.AssociateEscs = v; if (v) FileType.Register(); else FileType.Unregister(); });

        Group(L.T("창 닫기"));
        Switch(L.T("저장하지 않고 닫을 때 확인"), _settings.ConfirmUnsavedClose, Def.ConfirmUnsavedClose,
            L.T("연 뒤(또는 저장한 뒤) 바뀐 것이 있고, 그 모습을 10초 안에 Ctrl+C·복사 버튼으로 복사하지 않았으면 닫기 전에 묻습니다."),
            v => _settings.ConfirmUnsavedClose = v);
    }

    // ---- 단축키 ----

    private void BuildKeysPage()
    {
        Group(L.T("어디서나"));
        void Global(string label, string owner, string current, string def, Action<string> set)
        {
            var box = new TextBox();
            SetupKeyBox(box, current, def);
            _keyOwners[box] = owner;
            _globalBoxes.Add(box);
            box.TextChanged += (_, _) => KeyChanged(box, () => set(box.Text.Trim()));
            _building.Resets.Add(() => box.Text = Gesture.Normalize(def));
            KeyRow(label, Gesture.Normalize(def), box, null);
        }
        Global(L.T("캡처 시작 (어디서나)"), L.T("캡처 시작"), _settings.CaptureHotkey, Def.CaptureHotkey, v => _settings.CaptureHotkey = v);
        Global(L.T("프로그램 열고 클립보드 붙여넣기 (어디서나)"), L.T("클립보드 붙여넣기(어디서나)"), _settings.PasteHotkey, Def.PasteHotkey, v => _settings.PasteHotkey = v);
        Global(L.T("클립보드 이미지만 창으로 띄우기 (어디서나)"), L.T("클립보드 이미지 띄우기"), _settings.PinImageHotkey, Def.PinImageHotkey, v => _settings.PinImageHotkey = v);
        Global(L.T("칠판 클릭 통과 켜기/끄기 (칠판이 열려 있을 때 어디서나)"), L.T("칠판 클릭 통과"), _settings.ChalkPassHotkey, Def.ChalkPassHotkey, v => _settings.ChalkPassHotkey = v);
        Global(L.T("전체화면을 파일로 저장 (어디서나)"), L.T("전체화면을 파일로 저장"), _settings.FullShotHotkey, Def.FullShotHotkey, v => _settings.FullShotHotkey = v);
        Global(L.T("고속 편집: 칠판·전체화면 캡쳐 열기, 스케치 창에서는 범위 캡처 후 닫기 (어디서나)"), L.T("고속 편집"), _settings.QuickEditHotkey, Def.QuickEditHotkey, v => _settings.QuickEditHotkey = v);

        Group(L.T("편집창"));
        var head = KeyGrid(new TextBlock { Text = L.T("동작"), FontWeight = FontWeights.SemiBold },
            new TextBlock { Text = L.T("메인"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0) },
            new TextBlock { Text = L.T("서브"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0) });
        _card!.Children.Add(new Border { Child = head, Padding = new Thickness(8, 8, 8, 4) });
        foreach (var (name, label) in AppSettings.AllKeyLabels(_settings.Favorites.Count))
        {
            var defMain = AppSettings.DefaultKeys.GetValueOrDefault(name, "");
            var defSub = AppSettings.DefaultKeys2.GetValueOrDefault(name, "");
            var main = new TextBox();
            var sub = new TextBox();
            SetupKeyBox(main, _settings.KeyFor(name), defMain);
            SetupKeyBox(sub, _settings.SubKeyFor(name), defSub);
            _rows[name] = (main, sub);
            _keyOwners[main] = _keyOwners[sub] = label;
            main.TextChanged += (_, _) => KeyChanged(main, () => _settings.Keys[name] = main.Text.Trim());
            sub.TextChanged += (_, _) => KeyChanged(sub, () => _settings.Keys2[name] = sub.Text.Trim());
            _building.Resets.Add(() => { main.Text = Gesture.Normalize(defMain); sub.Text = Gesture.Normalize(defSub); });
            var keys = string.Join(" / ", new[] { Gesture.Normalize(defMain), Gesture.Normalize(defSub) }.Where(k => k.Length > 0));
            KeyRow(label, keys.Length > 0 ? keys : L.T("없음"), main, sub);
        }
    }

    private static Grid KeyGrid(FrameworkElement name, FrameworkElement? main, FrameworkElement? sub)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
        var col = 0;
        foreach (var e in new[] { name, main, sub })
        {
            if (e != null) { Grid.SetColumn(e, col); grid.Children.Add(e); }
            col++;
        }
        return grid;
    }

    private void KeyRow(string label, string def, TextBox main, TextBox? sub)
    {
        var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) };
        AddDefault(name, def);
        var row = AddRow(KeyGrid(name, KeyCell(main), sub == null ? null : KeyCell(sub)), label, "");
        row.Padding = new Thickness(8, 3, 8, 3);
    }

    /// <summary>키가 칸에 들어가는 순간 적용한다. 어디서나 쓰는 키는 바로 다시 등록한다.</summary>
    private void KeyChanged(TextBox box, Action store)
    {
        var t = box.Text.Trim();
        if (t.Length > 0 && !Gesture.TryParse(t, out _)) { Say(L.F("알 수 없는 키입니다: {0}", t), true); return; }
        store();
        Commit();
        WarnIfUsed(box);
        if (_globalBoxes.Contains(box) && _applied() is { } failed)
            Say(L.F("단축키 등록 실패: {0} (다른 프로그램이 이미 사용 중입니다)", failed), true);
    }

    // ---- 정보 ----

    private void BuildAboutPage()
    {
        // 제작자 정보: 주소는 고정된 것만 열며, 누르면 기본 브라우저·메일 프로그램으로 연다.
        Group(L.T("프로그램"));
        var who = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 24 };
        who.Inlines.Add(AppInfo.Display + "\n");
        who.Inlines.Add(L.T("제작자 : "));
        who.Inlines.Add("EastRedwood\n");
        void Link(string label, string text, string target, bool last = false)
        {
            who.Inlines.Add(label + " : ");
            var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(text)) { ToolTip = target };
            link.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Accent");
            link.Click += (_, _) => OpenLink(target);
            who.Inlines.Add(link);
            if (!last) who.Inlines.Add("\n");
        }
        Link(L.T("연락 이메일"), "redwoodmane@gmail.com", "mailto:redwoodmane@gmail.com");
        Link(L.T("홈페이지"), "https://eastredwood.pages.dev/", "https://eastredwood.pages.dev/");
        Link("Github", "https://github.com/EastRedwood/ESCaptureSketch", "https://github.com/EastRedwood/ESCaptureSketch");
        Link(L.T("커피 한잔 사주세요"), "ko-fi.com/eastredwood", "https://ko-fi.com/eastredwood", last: true);
        var manual = new Button { Content = L.T("사용 설명서 열기"), Padding = new Thickness(14, 5, 14, 5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        manual.Click += (_, _) => ManualWindow.ShowSingle();
        var first = new StackPanel();
        first.Children.Add(who);
        first.Children.Add(manual);
        AddRow(first, L.T("사용 설명서"), "");

        Group(L.T("라이선스"));
        AddRow(new TextBlock
        {
            Text = (L.T("\n\n이 프로그램: MIT 라이선스 (앱 폴더의 LICENSE)")
                + L.T("\n\n아이콘: Tabler Icons (MIT 라이선스), Lucide (ISC 라이선스) — 아이콘과 라이브러리의 라이선스 전문은 앱 폴더의 THIRD-PARTY-NOTICES.md")
                + L.T("\n\n캡쳐 소리: \"camera_snap1.wav\" by thecheeseman — https://freesound.org/s/51360/\n라이선스: Creative Commons Attribution 4.0 (https://creativecommons.org/licenses/by/4.0/), 원본 그대로 사용")
                + L.T("\n\n고속 편집 시작음: \"Recording Start.mp3\" by AbdrTar — https://freesound.org/s/519985/\n라이선스: Creative Commons 0, WAV 로 변환·음량 조정해 사용")).TrimStart(),
            TextWrapping = TextWrapping.Wrap,
        }, L.T("라이선스"), "");

        Group(L.T("파일 위치"));
        AddRow(new TextBlock { Text = (L.T("\n\n설정 파일: ") + AppPaths.SettingsFile + L.T("\n로그: ") + AppPaths.LogFile).TrimStart(), TextWrapping = TextWrapping.Wrap },
            L.T("파일 위치"), "");
    }

    private static void OpenLink(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("링크 열기 실패: " + ex.Message); }
    }

    // ---- 단축키 칸 ----

    /// <summary>키 칸 오른쪽에 ✕ 버튼을 붙여 그 단축키를 비운다.</summary>
    private Grid KeyCell(TextBox box)
    {
        // ✕ 는 칸 안쪽 오른쪽 끝에 겹쳐 둔다. 글자가 ✕ 밑으로 들어가지 않게 칸의 오른쪽 안쪽 여백을 늘린다.
        var clear = new Button
        {
            Content = "✕", Width = 20, Height = 20, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 0), FontSize = 11,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false, Cursor = Cursors.Hand,
            ToolTip = L.T("이 단축키 비우기"),
        };
        clear.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "SubFg");
        clear.Click += (_, _) => box.Text = "";
        box.Padding = new Thickness(4, 3, 26, 3);
        var cell = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        cell.Children.Add(box);
        cell.Children.Add(clear);
        return cell;
    }

    private void SetupKeyBox(TextBox box, string text, string defaultKey)
    {
        // 우클릭 메뉴: 읽기 전용 칸의 기본 메뉴(잘라내기·복사·붙여넣기)는 쓸모가 없어, 이 칸만 기본값으로 돌리는 항목 하나로 바꾼다.
        var def = Gesture.Normalize(defaultKey);
        var toDefault = new System.Windows.Controls.MenuItem { Header = L.F("기본값으로 ({0})", (def.Length > 0 ? def : L.T("없음"))) };
        toDefault.Click += (_, _) => box.Text = def;
        box.ContextMenu = new System.Windows.Controls.ContextMenu { Items = { toDefault } };
        box.Text = Gesture.Normalize(text);
        box.IsReadOnly = true;
        box.IsReadOnlyCaretVisible = false;
        box.Padding = new Thickness(4, 3, 4, 3);
        box.Cursor = Cursors.Hand;
        box.PreviewKeyDown += OnKeyBoxKeyDown;
        // Windows 는 PrintScreen 의 눌림은 알려 주지 않고 뗌만 알려 준다.
        box.PreviewKeyUp += (sender, e) => { if (IsPrintScreen(e)) OnKeyBoxKeyDown(sender, e); };
        box.PreviewMouseDown += OnKeyBoxMouseDown;
    }

    // 마우스 4/5 버튼(과 보조 키를 누른 휠 클릭)도 단축키로 받는다 (어디서나 쓰는 키 칸에는 쓸 수 없다).
    private void OnKeyBoxMouseDown(object sender, MouseButtonEventArgs e)
    {
        var n = e.ChangedButton == MouseButton.XButton1 ? 4 : e.ChangedButton == MouseButton.XButton2 ? 5
            : e.ChangedButton == MouseButton.Middle && Keyboard.Modifiers != ModifierKeys.None ? 3 : 0;
        if (n == 0) return;
        var box = (TextBox)sender;
        e.Handled = true;
        if (_globalBoxes.Contains(box)) { Say(L.T("어디서나 쓰는 단축키에는 마우스 버튼을 쓸 수 없습니다."), true); return; }
        box.Text = new Gesture(Keyboard.Modifiers, Key.None, n).ToString();
    }

    private static bool IsPrintScreen(KeyEventArgs e) => (e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key) == Key.PrintScreen;

    // Tab 도 단축키로 받는다 (이 창의 키 칸에서는 Tab 으로 칸을 옮기지 않는다).
    private void OnKeyBoxKeyDown(object sender, KeyEventArgs e)
    {
        var box = (TextBox)sender;
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;   // 한글 입력 상태에서도 실제 키를 받는다
        e.Handled = true;

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.None) return;

        box.Text = new Gesture(Keyboard.Modifiers, key).ToString();
    }

    /// <summary>
    /// 방금 넣은 키를 다른 동작도 쓰고 있으면 알려 준다. 쓰이는 상황이 달라 함께 써도 되는 경우가 많으므로 저장은 막지 않는다.
    /// </summary>
    private void WarnIfUsed(TextBox box)
    {
        _message.Text = "";
        if (!Gesture.TryParse(box.Text, out var g) || !_keyOwners.TryGetValue(box, out var mine)) return;
        var others = _keyOwners.Where(p => p.Key != box && p.Value != mine && Gesture.TryParse(p.Key.Text, out var o) && o == g)
            .Select(p => $"'{p.Value}'").Distinct().ToList();
        if (others.Count == 0) return;
        _message.Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
        _message.Text = L.F("{0} 은(는) {1}에서 사용하고 있습니다.\n그대로 쓸 수 있습니다. (같은 화면에서 겹치면 하나만 실행됩니다)", g, string.Join(", ", others));
    }

    private void Say(string text, bool error)
    {
        _message.Text = text;
        _message.Foreground = error ? Brushes.Firebrick : new SolidColorBrush(Color.FromRgb(0x2E, 0x9D, 0x42));
    }
}

/// <summary>이름 옆의 ? 버튼. 누르면 아래에 설명 말풍선이 뜬다 (구현방법\설명말풍선.md).</summary>
internal sealed class HelpMark : System.Windows.Controls.Button
{
    public string Text { get; set; } = "";

    private const double BubbleWidth = 380;
    internal const double TextWidth = BubbleWidth - 30;   // 안쪽 여백 14 x 2 + 테두리 1 x 2
    internal const double TextSize = 13;

    private static Popup? _open;   // 지금 열린 말풍선
    private Popup? _popup;

    /// <summary>열린 말풍선이 있으면 닫고 true.</summary>
    public static bool CloseOpen()
    {
        if (_open is not { IsOpen: true }) return false;
        _open.IsOpen = false;
        return true;
    }

    public HelpMark()
    {
        Content = "?";
        Width = Height = MinWidth = MinHeight = 22;
        Padding = new Thickness(0);
        Margin = new Thickness(8, 0, 0, 0);
        FontWeight = FontWeights.Bold;
        VerticalAlignment = VerticalAlignment.Center;
        SetResourceReference(StyleProperty, typeof(System.Windows.Controls.Button));
        Unloaded += (_, _) => { if (_popup != null) _popup.IsOpen = false; };
    }

    protected override void OnClick()
    {
        base.OnClick();
        _popup = Build();   // 테마가 바뀔 수 있어 누를 때마다 만든다
        _popup.IsOpen = true;
        _open = _popup;
    }

    private Popup Build()
    {
        var p = new Popup { PlacementTarget = this, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, Child = Bubble(this, Text, BubbleWidth) };
        p.Closed += (_, _) => { if (_open == p) _open = null; };
        return p;
    }

    /// <summary>설명 상자. width 가 NaN 이면 글 길이에 맞추되 말풍선 폭을 넘지 않는다.</summary>
    internal static Border Bubble(FrameworkElement owner, string help, double width = double.NaN)
    {
        // 말풍선은 별도 창이라, 지금 색을 직접 넘긴다.
        var family = System.Windows.Documents.TextElement.GetFontFamily(owner);
        var fg = (System.Windows.Media.Brush)owner.FindResource("Fg");
        TextBlock Make(string s)
        {
            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, TextDecorations = null, FontSize = TextSize, FontWeight = FontWeights.Normal, FontFamily = family, Foreground = fg };
            // **굵게** 표시: 짝수 번째 조각은 보통, 홀수 번째 조각은 굵은 글씨
            var parts = s.Split("**");
            for (var i = 0; i < parts.Length; i++)
                if (parts[i].Length > 0) tb.Inlines.Add(new System.Windows.Documents.Run(parts[i]) { FontWeight = i % 2 == 1 ? FontWeights.Bold : FontWeights.Normal });
            return tb;
        }
        // 줄마다 따로 놓고, "• " 로 시작하는 줄은 글머리 기호 칸과 글 칸을 나눠 줄이 길어져 넘어가도 글 앞에 맞춰 들여쓴다.
        var lines = new StackPanel();
        foreach (var line in help.Split('\n'))
        {
            if (!line.StartsWith("• ")) { lines.Children.Add(Make(line)); continue; }
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var dot = Make("•"); dot.Margin = new Thickness(0, 0, 6, 0);
            var body = Make(line[2..]); Grid.SetColumn(body, 1);
            row.Children.Add(dot); row.Children.Add(body);
            lines.Children.Add(row);
        }
        return new Border
        {
            Child = lines, Width = width, MaxWidth = BubbleWidth, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 6, 12, 12),
            Background = (System.Windows.Media.Brush)owner.FindResource("Card"),
            BorderBrush = (System.Windows.Media.Brush)owner.FindResource("SubFg"),
        };
    }
}

/// <summary>
/// 이름에 마우스를 올리면 뜨는 툴팁. 기본 ToolTip 은 누르면 사라져서, 마우스가 벗어날 때까지 남는 말풍선을 직접 띄운다.
/// </summary>
internal sealed class NameTip
{
    private readonly TextBlock _name;
    private readonly string _help;
    private readonly System.Windows.Threading.DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private Popup? _popup;
    private Window? _window;

    public static void Attach(TextBlock name, string help)
    {
        var tip = new NameTip(name, help);
        name.Tag = tip;
        name.Background = System.Windows.Media.Brushes.Transparent;   // 글자 사이에서도 마우스를 받는다
        System.Windows.Automation.AutomationProperties.SetHelpText(name, help.Replace("**", ""));
        name.MouseEnter += (_, _) => tip._delay.Start();
        name.MouseLeave += (_, _) => tip.Close();
        name.Unloaded += (_, _) => tip.Close();
    }

    private NameTip(TextBlock name, string help)
    {
        _name = name;
        _help = help;
        _delay.Tick += (_, _) => Open();
    }

    private void Open()
    {
        Close();
        _popup = new Popup
        {
            PlacementTarget = _name, Placement = PlacementMode.Bottom, StaysOpen = true, AllowsTransparency = true,
            IsHitTestVisible = false, Child = HelpMark.Bubble(_name, _help),
        };
        _popup.IsOpen = true;
        // 별도 창이라, 설정 창이 뒤로 가거나 닫히면 함께 닫는다.
        _window = Window.GetWindow(_name);
        if (_window != null) { _window.Deactivated += OnAway; _window.Closed += OnAway; }
    }

    private void OnAway(object? sender, EventArgs e) => Close();

    private void Close()
    {
        _delay.Stop();
        if (_window != null) { _window.Deactivated -= OnAway; _window.Closed -= OnAway; _window = null; }
        if (_popup != null) { _popup.IsOpen = false; _popup = null; }
    }
}
