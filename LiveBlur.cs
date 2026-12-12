using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ESCaptureSketch;

/// <summary>
/// 시험 기능: 칠판의 블러를 "찍어 둔 그림"이 아니라 Windows 의 배경 블러(DWM)로 실시간으로 보여 준다.
/// 블러 하나마다 클릭을 통과시키는 작은 창을 칠판 위에 올리고, 그 창의 뒤(아래 프로그램 + 칠판의 그림)를 시스템이 흐리게 한다.
/// 한계: 블러 창이 칠판 위에 있으므로 블러 뒤에 그린 그림도 함께 흐려진다. 세기는 시스템이 정하며 굵기를 따르지 않는다.
/// </summary>
public static class LiveBlur
{
    /// <summary>0 끔(찍어 둔 그림으로 흐림), 1 시스템 블러, 2 아크릴.</summary>
    public static int Mode { get; set; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy { public int AccentState; public int AccentFlags; public uint GradientColor; public int AnimationId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinCompAttrData { public int Attribute; public IntPtr Data; public int SizeOfData; }

    [DllImport("user32.dll")] private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WinCompAttrData data);

    /// <summary>창 뒤를 흐리게 한다 (mode 1: 블러, 2: 아크릴).</summary>
    internal static void Apply(IntPtr hwnd, int mode)
    {
        var accent = new AccentPolicy
        {
            AccentState = mode == 2 ? 4 : 3,   // ACCENT_ENABLE_ACRYLICBLURBEHIND : ACCENT_ENABLE_BLURBEHIND
            AccentFlags = 0,
            GradientColor = mode == 2 ? 0x01000000u : 0u,   // 아크릴은 색의 알파가 0 이면 효과가 없다: 거의 투명한 검정
        };
        var size = Marshal.SizeOf<AccentPolicy>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WinCompAttrData { Attribute = 19, Data = ptr, SizeOfData = size };   // WCA_ACCENT_POLICY
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }
}

/// <summary>
/// 칠판 하나가 쓰는 블러 창 모음. 블러 하나에 창 하나를 붙여 따라가게 하고, 쓰지 않는 창은 숨겨 두었다 다시 쓴다.
/// 창이 뜨고 사라지는 것과 칠판 그림이 바뀌는 것은 시점이 어긋나므로, 가린 것이 잠깐도 드러나지 않게
/// 창이 자리 잡을 때까지 칠판은 단색을 그려 두고(Item.LiveReady), 창은 칠판이 바뀐 뒤에 늦게 걷는다.
/// </summary>
internal sealed class LiveBlurHost
{
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(300);

    private readonly Window _owner;
    private readonly Action _redraw;
    private readonly List<LiveBlurWindow> _all = new();
    private readonly Stack<LiveBlurWindow> _free = new();
    private readonly Dictionary<Item, LiveBlurWindow> _used = new();

    public LiveBlurHost(Window owner, Action redraw) { _owner = owner; _redraw = redraw; }

    /// <summary>블러 창들의 핸들 (화면을 찍을 때 DWM 에서 가리기 위해).</summary>
    public IEnumerable<IntPtr> Handles => _all.Select(w => w.Handle).Where(h => h != IntPtr.Zero);

    /// <summary>블러 물체와 화면 픽셀 영역에 맞춰 창을 놓는다.</summary>
    public void Sync(IReadOnlyList<(Item Item, System.Drawing.Rectangle Rect)> wanted, int mode)
    {
        if (_used.Count > 0)
        {
            var keep = wanted.Select(w => w.Item).ToHashSet();
            foreach (var item in _used.Keys.Where(i => !keep.Contains(i)).ToList())
            {
                var gone = _used[item];
                _used.Remove(item);
                item.LiveReady = false;
                Later(() => { gone.HideBlur(); _free.Push(gone); });
            }
        }
        foreach (var (item, rect) in wanted)
        {
            if (_used.TryGetValue(item, out var window)) { window.Place(rect, mode); continue; }
            if (!_free.TryPop(out window)) _all.Add(window = new LiveBlurWindow(_owner));
            _used[item] = window;
            window.Place(rect, mode);
            if (item.LiveReady) continue;
            var placed = window;
            Later(() =>
            {
                if (!_used.TryGetValue(item, out var now) || now != placed) return;
                item.LiveReady = true;
                _redraw();
            });
        }
    }

    private static void Later(Action action)
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = Settle };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
    }

    public void Close()
    {
        foreach (var w in _all) w.Close();
        _all.Clear();
        _free.Clear();
        _used.Clear();
    }
}

/// <summary>클릭이 통과하고 활성화되지 않는 투명 창. 창 뒤를 시스템이 흐리게 한다.</summary>
internal sealed class LiveBlurWindow : Window
{
    private int _mode;
    private bool _shown;
    private System.Drawing.Rectangle _rect;

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public LiveBlurWindow(Window owner)
    {
        Owner = owner;   // 칠판을 따라 위아래로 움직이고 함께 닫힌다
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        AllowsTransparency = false;
        Background = System.Windows.Media.Brushes.Transparent;
        Left = -32000; Top = -32000; Width = 1; Height = 1;
        SourceInitialized += (_, _) =>
        {
            var h = Handle;
            if (HwndSource.FromHwnd(h) is { } src)
            {
                src.CompositionTarget.BackgroundColor = Colors.Transparent;
                // 마우스 통과: WS_EX_TRANSPARENT 만으로는 레이어드가 아닌 창은 마우스를 막는다. 히트 테스트에서 HTTRANSPARENT 를 돌려 같은 스레드의 아래 창(칠판)이 받게 한다.
                src.AddHook((IntPtr hw, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
                {
                    if (msg != 0x0084) return IntPtr.Zero;   // WM_NCHITTEST
                    handled = true;
                    return new IntPtr(-1);                   // HTTRANSPARENT
                });
            }
            // WS_EX_TOOLWINDOW(0x80) | WS_EX_NOACTIVATE(0x08000000) | WS_EX_TRANSPARENT(0x20): 목록에 안 나오고, 활성화되지 않고, 마우스는 아래로 통과
            User32.SetWindowLong(h, -20, User32.GetWindowLong(h, -20) | 0x80 | 0x08000000 | 0x20);
        };
    }

    public void Place(System.Drawing.Rectangle r, int mode)
    {
        if (!IsVisible) { Show(); _shown = true; }
        var h = Handle;
        if (h == IntPtr.Zero) return;
        if (mode != _mode) { LiveBlur.Apply(h, mode); _mode = mode; }
        if (r == _rect && IsVisible) return;
        _rect = r;
        // NOACTIVATE | SHOWWINDOW, 순서는 그대로 (소유자 바로 위)
        User32.SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, 0x0004 | 0x0010 | 0x0040);
    }

    public void HideBlur()
    {
        if (!_shown || !IsVisible) return;
        Hide();
        _rect = default;
    }
}
