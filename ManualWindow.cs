using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBox = System.Windows.Controls.ListBox;
using Orientation = System.Windows.Controls.Orientation;

namespace ESCaptureSketch;

/// <summary>
/// 사용 설명서 창: 왼쪽 위 검색 칸과 목차(장·소제목·[도구] 아래의 항목), 오른쪽 본문(선택·복사 가능). 띄워 둔 채 그릴 수 있게 모달이 아니다.
/// 본문은 실행 파일 옆의 `설명서.txt` 를 읽고, 없거나 못 읽으면 실행 파일에 넣어 둔 것(Manual.txt)을 쓴다.
/// 글의 꾸밈 규칙 (메모장으로 열어도 읽히게): "1. 제목" = 장, "[제목]" = 소제목, "◆ 이름 (키)" = 항목,
/// "- " = 점 목록(앞 공백 두 칸마다 한 단계), 앞을 띄운 "1. " = 번호 목록(두 칸마다 한 단계), "※ " = 알림 상자, "※※ " = 빨간 글씨의 경고 상자, "왼쪽 | 오른쪽" = 표, 바로 아랫줄의 "| 글" = 그 오른쪽 칸의 다음 문단.
/// 본문이나 점·번호 목록에서 "**" 로 감싼 말은 굵게.
/// </summary>
public sealed class ManualWindow : Window
{
    private static ManualWindow? _open;

    private readonly FlowDocumentScrollViewer _viewer = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ListBox _toc = new() { BorderThickness = new Thickness(0), Padding = new Thickness(6, 0, 6, 8) };
    private readonly Border _side;
    private readonly string _text;
    private Brush _accent = null!, _keyBg = null!, _noteBg = null!, _warn = null!, _hit = null!, _hitNow = null!;
    private readonly System.Windows.Controls.TextBox _search = new() { Padding = new Thickness(6, 4, 6, 4), FontSize = 14.5 };
    private readonly TextBlock _searchHint = new() { Text = L.T("검색 후 Enter (Ctrl+F)"), IsHitTestVisible = false, FontSize = 14.5, Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _searchCount = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly System.Windows.Controls.Button _prev = SearchButton("▲"), _next = SearchButton("▼");
    private readonly List<TextRange> _matches = new();
    private int _match;   // 지금 보고 있는 결과
    private string _query = "";   // 실제로 찾은 검색어. 칸의 글자는 Enter 를 눌러야 반영된다

    /// <summary>열려 있으면 닫는다 (마지막 편집창이 닫힐 때).</summary>
    public static void CloseIfOpen() => _open?.Close();

    public static void ShowSingle()
    {
        // 칠판은 항상 위에 떠 있는 전체 화면 창이라, 설명서 창도 위로 올리지 않으면 그 뒤에 가려진다.
        var board = System.Windows.Application.Current.Windows.OfType<EditorWindow>().Any(w => w.CoversScreen);
        if (_open == null)
        {
            _open = new ManualWindow();
            _open.Closed += (_, _) => { _open = null; MemoryTrimmer.ScheduleTrim(TimeSpan.FromSeconds(10)); };
            _open.Topmost = board;
            _open.Show();
        }
        else
        {
            _open.Topmost = board;
            if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
        }
        _open.Activate();
    }

    private ManualWindow()
    {
        Title = L.T("ESCaptureSketch 사용 설명서");
        var work = SystemParameters.WorkArea;
        Width = Math.Min(1180, work.Width);
        Height = Math.Min(860, work.Height);
        MinWidth = 640;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI, Malgun Gothic");
        FontSize = 15;
        Icon = AppIcon.Source;
        Background = ThemeService.WinBg;
        ThemeService.Hook(this);

        _toc.Background = System.Windows.Media.Brushes.Transparent;
        ScrollViewer.SetHorizontalScrollBarVisibility(_toc, ScrollBarVisibility.Disabled);
        var sidePanel = new DockPanel();
        var searchPanel = BuildSearchPanel();
        DockPanel.SetDock(searchPanel, Dock.Top);
        sidePanel.Children.Add(searchPanel);
        var tocHead = new TextBlock { Text = L.T("목차"), FontSize = 18, FontWeight = FontWeights.Bold, Foreground = ThemeService.Fg, Margin = new Thickness(18, 10, 0, 10) };
        DockPanel.SetDock(tocHead, Dock.Top);
        sidePanel.Children.Add(tocHead);
        sidePanel.Children.Add(_toc);
        _side = new Border { Width = 290, BorderBrush = ThemeService.Line, BorderThickness = new Thickness(0, 0, 1, 0), Child = sidePanel };

        var root = new DockPanel();
        DockPanel.SetDock(_side, Dock.Left);
        root.Children.Add(_side);
        root.Children.Add(_viewer);
        Content = root;

        _text = LoadText();
        Render();
        ThemeService.Changed += Render;
        Closed += (_, _) => ThemeService.Changed -= Render;
        PreviewKeyDown += OnKey;
        _viewer.PreviewMouseWheel += OnWheel;
        Loaded += (_, _) => WidenScrollBar();
    }

    private const double WheelPixelsPerLine = 45;    // Windows 기본(3줄)에서 휠 한 칸에 135px (기본 동작의 약 3배)
    private const double ScrollBarScale = 1.6;       // 본문 스크롤바 두께

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;   // Ctrl+휠은 원래 동작(확대)대로
        if (FindScrollViewer(_viewer) is not { } scroll) return;
        var lines = SystemParameters.WheelScrollLines;                  // Windows 설정. -1 = 한 화면씩
        var step = lines < 0 ? scroll.ViewportHeight : lines * WheelPixelsPerLine;
        scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta / 120.0 * step);
        e.Handled = true;
    }

    /// <summary>테마의 스크롤바는 가늘어 잡기 어려우므로 본문의 세로 스크롤바를 옆으로 넓힌다.</summary>
    private void WidenScrollBar()
    {
        foreach (var bar in Descendants<System.Windows.Controls.Primitives.ScrollBar>(_viewer))
            if (bar.Orientation == Orientation.Vertical) bar.LayoutTransform = new ScaleTransform(ScrollBarScale, 1);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;   // 한글 입력 상태에서도
        if (key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { _search.Focus(); _search.SelectAll(); e.Handled = true; }
        // Enter 는 입력기가 넘겨준 진짜 Enter 만 본다 (한글 조합 중의 Enter 는 한 번 더 들어와 두 번 처리된다).
        else if (key == Key.F3 || (e.Key == Key.Enter && _search.IsKeyboardFocused)) { SearchOrStep(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1); e.Handled = true; }
        else if (key == Key.Escape && _search.Text.Length > 0) { _search.Clear(); e.Handled = true; }   // 검색어부터 지우고, 한 번 더 누르면 닫는다
        else if (key == Key.Escape || (key == Key.W && Keyboard.Modifiers == ModifierKeys.Control)) { Close(); e.Handled = true; }
    }

    // ---- 검색 ----

    private static System.Windows.Controls.Button SearchButton(string text)
        => new() { Content = text, FontSize = 11, Width = 30, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), Focusable = false };

    private FrameworkElement BuildSearchPanel()
    {
        _prev.ToolTip = L.T("이전 결과 (Shift+Enter)");
        _next.ToolTip = L.T("다음 결과 (Enter)");
        _prev.Click += (_, _) => SearchOrStep(-1);
        _next.Click += (_, _) => SearchOrStep(1);
        // 입력하는 동안에는 찾지 않는다. 칸을 다 지우면 칠해 둔 것도 지운다.
        _search.TextChanged += (_, _) =>
        {
            if (_search.Text.Length == 0 && _query.Length > 0) RunSearch();
            else UpdateSearchState();
        };

        var box = new Grid();
        box.Children.Add(_search);
        box.Children.Add(_searchHint);

        var row = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_prev);
        buttons.Children.Add(_next);
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(_searchCount);

        var panel = new StackPanel { Margin = new Thickness(14, 14, 14, 0) };
        panel.Children.Add(box);
        panel.Children.Add(row);
        return panel;
    }

    /// <summary>칸의 글자가 마지막으로 찾은 것과 다르면 새로 찾고, 같으면 다음(이전) 결과로 간다.</summary>
    private void SearchOrStep(int direction)
    {
        if (_search.Text != _query) RunSearch();
        else Step(direction);
    }

    /// <summary>본문을 다시 만들어 칠하고 첫 결과로 간다. 검색어를 지웠으면 보던 자리를 지킨다.</summary>
    private void RunSearch()
    {
        var offset = FindScrollViewer(_viewer)?.VerticalOffset ?? 0;
        _match = 0;
        _query = _search.Text;
        Render();
        if (_query.Length == 0)
            Dispatcher.BeginInvoke(new Action(() => FindScrollViewer(_viewer)?.ScrollToVerticalOffset(offset)), System.Windows.Threading.DispatcherPriority.Loaded);
        else ShowMatch();
    }

    private void Step(int direction)
    {
        if (_matches.Count == 0) { UpdateSearchState(); return; }
        Paint(_matches[_match], current: false);
        _match = (_match + direction + _matches.Count) % _matches.Count;
        Paint(_matches[_match], current: true);
        ShowMatch();
    }

    private void Paint(TextRange range, bool current)
        => range.ApplyPropertyValue(TextElement.BackgroundProperty, current ? _hitNow : _hit);

    /// <summary>지금 결과가 본문의 위에서 1/3 쯤에 오게 스크롤하고 몇 번째인지 보여 준다.</summary>
    private void ShowMatch()
    {
        UpdateSearchState();
        if (_matches.Count == 0) return;
        var range = _matches[_match];
        ScrollToMatch(range);
    }

    /// <summary>
    /// 새로 만든 본문은 자리를 잡는 데 시간이 걸려 위치를 바로 알 수 없거나 틀릴 수 있어,
    /// 결과가 화면 안에 들어올 때까지 잠깐 사이를 두고 몇 번 맞춘다.
    /// </summary>
    private void ScrollToMatch(TextRange range)
    {
        var tries = 0;
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Loaded) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            // 그새 검색어나 보는 결과가 바뀌었으면 그만둔다.
            if (++tries > 25 || _match >= _matches.Count || _matches[_match] != range || FindScrollViewer(_viewer) is not { } scroll) { timer.Stop(); return; }
            var rect = range.Start.GetCharacterRect(LogicalDirection.Forward);
            if (rect.IsEmpty) { range.Start.Paragraph?.BringIntoView(); return; }
            var want = scroll.ViewportHeight / 3;
            var target = Math.Clamp(scroll.VerticalOffset + rect.Top - want, 0, scroll.ScrollableHeight);
            if (tries > 1 && Math.Abs(target - scroll.VerticalOffset) < 2) { timer.Stop(); return; }
            scroll.ScrollToVerticalOffset(target);
        };
        timer.Start();
    }

    private void UpdateSearchState()
    {
        _searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _searchHint.Foreground = _searchCount.Foreground = ThemeService.SubFg;
        var searched = _query.Length > 0 && _search.Text == _query;   // 글자를 고치는 중에는 이전 결과의 수를 보이지 않는다
        _searchCount.Text = !searched ? "" : _matches.Count == 0 ? L.T("결과 없음") : $"{_match + 1} / {_matches.Count}";
        _prev.IsEnabled = _next.IsEnabled = _search.Text.Length > 0;
    }

    /// <summary>본문에서 검색어를 찾아 칠한다 (대소문자 구분 없음). 한 문단 안에서 여러 조각에 걸친 말도 찾는다.</summary>
    private void Highlight(FlowDocument doc)
    {
        _matches.Clear();
        var query = _query;
        // 빈칸만 있는 검색어는 찾지 않는다: 수천 곳을 칠하느라 창이 1초 넘게 멈춘다.
        if (string.IsNullOrWhiteSpace(query)) return;

        foreach (var paragraph in Paragraphs(doc.Blocks))
        {
            var runs = paragraph.Inlines.OfType<Run>().ToList();
            var text = string.Concat(runs.Select(r => r.Text));
            var found = new List<(TextPointer From, TextPointer To)>();
            for (var at = text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase); at >= 0; at = text.IndexOf(query, at + query.Length, StringComparison.CurrentCultureIgnoreCase))
                if (PointerAt(runs, at, end: false) is { } from && PointerAt(runs, Math.Min(at + query.Length, text.Length), end: true) is { } to)
                    found.Add((from, to));
            // 칠하면 조각이 나뉘므로 위치를 모두 구한 뒤에 칠한다.
            foreach (var (from, to) in found) _matches.Add(new TextRange(from, to));
        }
        _match = Math.Clamp(_match, 0, Math.Max(0, _matches.Count - 1));
        for (var i = 0; i < _matches.Count; i++) Paint(_matches[i], current: i == _match);
    }

    private static TextPointer? PointerAt(List<Run> runs, int index, bool end)
    {
        foreach (var run in runs)
        {
            var length = run.Text.Length;
            if (end ? index <= length : index < length) return run.ContentStart.GetPositionAtOffset(index);
            index -= length;
        }
        return null;
    }

    private static IEnumerable<Paragraph> Paragraphs(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            if (block is Paragraph p) yield return p;
            else if (block is Table table)
                foreach (var cell in table.RowGroups.SelectMany(g => g.Rows).SelectMany(r => r.Cells))
                    foreach (var inner in Paragraphs(cell.Blocks)) yield return inner;
        }
    }

    private static string LoadText()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, L.T("설명서.txt"));
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        catch (Exception ex) { Log.Write("설명서 파일 읽기 실패: " + ex.Message); }

        using var stream = typeof(ManualWindow).Assembly.GetManifestResourceStream(L.English ? "Manual.en.txt" : "Manual.txt");
        if (stream == null) return L.T("설명서를 찾지 못했습니다.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>지금 테마의 색으로 목차와 본문을 만든다 (테마가 바뀌면 다시).</summary>
    private void Render()
    {
        var dark = ThemeService.IsDark;
        _accent = Solid(dark ? 0x6CB8FF : 0x0A64C2);
        _keyBg = Solid(dark ? 0x333A44 : 0xE3E9F2);
        _noteBg = Solid(dark ? 0x1E2B38 : 0xE6F1FC);
        _warn = Solid(dark ? 0xFF6B6B : 0xC62828);
        _hit = Solid(dark ? 0x6A5A10 : 0xFFE58A);      // 검색 결과
        _hitNow = Solid(dark ? 0xB5651D : 0xFFA640);   // 지금 보는 결과
        _side.Background = Solid(dark ? 0x191919 : 0xEAEAEA);
        _toc.Items.Clear();
        var document = BuildDocument(_text);
        _viewer.Document = document;
        Highlight(document);
        UpdateSearchState();
        if (IsLoaded) Dispatcher.BeginInvoke(new Action(WidenScrollBar), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static SolidColorBrush Solid(int rgb)
    {
        var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        b.Freeze();
        return b;
    }

    private FlowDocument BuildDocument(string text)
    {
        var doc = new FlowDocument
        {
            FontFamily = FontFamily, FontSize = 16.5, Foreground = ThemeService.Fg,
            Background = ThemeService.IsDark ? Solid(0x202020) : Solid(0xFBFBFB),
            PagePadding = new Thickness(40, 22, 40, 40), ColumnWidth = 100_000, MaxPageWidth = 940,
            TextAlignment = TextAlignment.Left, LineHeight = 27,
        };
        Table? table = null;
        var first = true;
        var inTools = false;   // [도구] 소제목 아래의 항목은 목차에도 올린다
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            var body = line.TrimStart();
            var cut = body.IndexOf(" | ", StringComparison.Ordinal);
            if (table != null && body.StartsWith("| ", StringComparison.Ordinal))   // 바로 위 행의 설명 칸에 문단을 잇는다
            {
                var more = new Paragraph { Margin = new Thickness(0, 12, 0, 0) };
                AddText(more, body[2..].Trim());
                table.RowGroups[0].Rows[^1].Cells[1].Blocks.Add(more);
                continue;
            }
            if (cut < 0 || first) table = null;   // 표는 이어진 줄끼리
            if (body.Length == 0) continue;       // 간격은 문단 여백이 만든다

            if (first)
            {
                first = false;
                doc.Blocks.Add(new Paragraph(new Run(body))
                {
                    FontSize = 29, FontWeight = FontWeights.Bold, LineHeight = double.NaN, Margin = new Thickness(0, 0, 0, 4),
                    Padding = new Thickness(0, 0, 0, 10), BorderBrush = _accent, BorderThickness = new Thickness(0, 0, 0, 3),
                });
            }
            else if (line == body && Regex.IsMatch(body, @"^\d+\.\s+\S"))
            {
                var head = new Paragraph(new Run(body))
                {
                    FontSize = 23, FontWeight = FontWeights.Bold, LineHeight = double.NaN, Margin = new Thickness(0, 34, 0, 14),
                    Padding = new Thickness(0, 0, 0, 7), BorderBrush = ThemeService.Line, BorderThickness = new Thickness(0, 0, 0, 1),
                };
                doc.Blocks.Add(head);
                AddToToc(body, head, level: 0);
                inTools = false;
            }
            else if (body.Length > 2 && body[0] == '[' && body[^1] == ']')
            {
                var head = new Paragraph(new Run(body[1..^1])) { FontSize = 19.5, FontWeight = FontWeights.Bold, Foreground = _accent, Margin = new Thickness(0, 24, 0, 8) };
                doc.Blocks.Add(head);
                AddToToc(body[1..^1], head, level: 1);
                inTools = body[1..^1] is "도구" or "Tools";
            }
            else if (body[0] == '◆')
            {
                var m = Regex.Match(body, @"^◆\s*(.+?)(?:\s+\(([^()]*)\))?$");
                var p = new Paragraph { FontSize = 17.5, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 18, 0, 5) };
                p.Inlines.Add(new Run(m.Success ? m.Groups[1].Value : body[1..].Trim()));
                if (m.Success && m.Groups[2].Success)
                {
                    p.Inlines.Add(new Run("   "));
                    p.Inlines.Add(new Run($" {m.Groups[2].Value} ") { Background = _keyBg, Foreground = _accent, FontSize = 14.5, FontWeight = FontWeights.SemiBold });
                }
                doc.Blocks.Add(p);
                if (inTools) AddToToc(m.Success ? m.Groups[1].Value : body[1..].Trim(), p, level: 2);
            }
            else if (body[0] == '※')
            {
                var warn = body.StartsWith("※※", StringComparison.Ordinal);
                var note = new Paragraph(new Run(body.TrimStart('※').Trim()))
                {
                    Background = _noteBg, BorderBrush = warn ? _warn : _accent, BorderThickness = new Thickness(4, 0, 0, 0),
                    Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 6, 0, 8),
                };
                if (warn) note.Foreground = _warn;
                doc.Blocks.Add(note);
            }
            else if (body.StartsWith("- ", StringComparison.Ordinal))
            {
                var level = (line.Length - body.Length) / 2;
                var p = new Paragraph { Margin = new Thickness(24 + level * 24, 0, 0, 4), TextIndent = -16 };
                p.Inlines.Add(new Run(level == 0 ? "•  " : "–  ") { Foreground = _accent, FontWeight = FontWeights.Bold });
                AddText(p, body[2..]);
                doc.Blocks.Add(p);
            }
            else if (line != body && Regex.Match(body, @"^(\d+\.)\s+(.+)$") is { Success: true } num)   // 앞을 띄운 번호는 목록 (띄우지 않은 것은 장 제목)
            {
                var level = (line.Length - body.Length) / 2;
                var p = new Paragraph { Margin = new Thickness(24 + level * 24, 0, 0, 4), TextIndent = -18 };
                p.Inlines.Add(new Run(num.Groups[1].Value + " ") { Foreground = _accent, FontWeight = FontWeights.Bold });
                AddText(p, num.Groups[2].Value);
                doc.Blocks.Add(p);
            }
            else if (cut > 0)
            {
                if (table == null)
                {
                    table = new Table { CellSpacing = 0, Margin = new Thickness(0, 8, 0, 12), BorderBrush = ThemeService.Line, BorderThickness = new Thickness(0, 1, 0, 0) };
                    // 둘 다 비율로 준다: 고정 폭과 비율을 섞으면 설명 칸이 거의 0 폭이 된다.
                    table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
                    table.Columns.Add(new TableColumn { Width = new GridLength(3, GridUnitType.Star) });
                    table.RowGroups.Add(new TableRowGroup());
                    doc.Blocks.Add(table);
                }
                var row = new TableRow();
                row.Cells.Add(Cell(body[..cut].Trim(), key: true));
                row.Cells.Add(Cell(body[(cut + 3)..].Trim(), key: false));
                table.RowGroups[0].Rows.Add(row);
            }
            else
            {
                var p = new Paragraph { Margin = new Thickness(0, 0, 0, 9) };
                AddText(p, body);
                doc.Blocks.Add(p);
            }
        }
        return doc;
    }

    /// <summary>"**" 로 감싼 말은 굵게. 짝이 맞지 않으면 글자 그대로 보인다.</summary>
    private static void AddText(Paragraph p, string text)
    {
        var parts = text.Split("**");
        if (parts.Length % 2 == 0) { p.Inlines.Add(new Run(text)); return; }
        for (var i = 0; i < parts.Length; i++)
            if (parts[i].Length > 0) p.Inlines.Add(i % 2 == 1 ? new Run(parts[i]) { FontWeight = FontWeights.Bold } : new Run(parts[i]));
    }

    private TableCell Cell(string text, bool key)
    {
        var p = new Paragraph(new Run(text)) { Margin = new Thickness(0) };
        if (key) p.FontWeight = FontWeights.SemiBold;
        var cell = new TableCell(p) { Padding = new Thickness(12, 6, 12, 6), BorderBrush = ThemeService.Line, BorderThickness = new Thickness(0, 0, 0, 1) };
        if (key) cell.Background = _keyBg;
        return cell;
    }

    /// <summary>목차 한 줄. level: 0 = 장, 1 = 소제목, 2 = 도구 항목 (깊을수록 들여 쓰고 작게).</summary>
    private void AddToToc(string title, Paragraph target, int level)
    {
        var sub = level > 0;
        var item = new ListBoxItem
        {
            Content = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontSize = level == 2 ? 13.5 : sub ? 14.5 : 15.5, FontWeight = sub ? FontWeights.Normal : FontWeights.SemiBold },
            Foreground = sub ? ThemeService.SubFg : ThemeService.Fg,
            Padding = new Thickness(level == 2 ? 42 : sub ? 26 : 10, level == 2 ? 2 : sub ? 4 : 8, 8, level == 2 ? 2 : sub ? 4 : 8), MinHeight = 0,
        };
        item.Selected += (_, _) => ScrollTo(target);
        item.PreviewMouseLeftButtonUp += (_, _) => ScrollTo(target);   // 고른 장을 다시 눌러도 그 자리로
        _toc.Items.Add(item);
    }

    /// <summary>그 문단이 본문 맨 위에 오도록 스크롤한다.</summary>
    private void ScrollTo(Paragraph target)
    {
        if (FindScrollViewer(_viewer) is not { } scroll) { target.BringIntoView(); return; }
        var rect = target.ContentStart.GetCharacterRect(LogicalDirection.Forward);
        if (!rect.IsEmpty) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + rect.Top - 12);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer found) return found;
            if (FindScrollViewer(child) is { } deeper) return deeper;
        }
        return null;
    }
}
