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

/// <summary>칠판 하나가 쓰는 블러 창 모음. 필요한 만큼 만들어 두고 쓰지 않는 창은 숨긴다.</summary>
internal sealed class LiveBlurHost
{
    private readonly Window _owner;
    private readonly List<LiveBlurWindow> _pool = new();

    public LiveBlurHost(Window owner) { _owner = owner; }

    /// <summary>블러 창들의 핸들 (화면을 찍을 때 DWM 에서 가리기 위해).</summary>
    public IEnumerable<IntPtr> Handles => _pool.Select(w => w.Handle).Where(h => h != IntPtr.Zero);

    /// <summary>화면 픽셀 영역 목록에 맞춰 창을 놓는다.</summary>
    public void Sync(IReadOnlyList<System.Drawing.Rectangle> rects, int mode)
    {
        var n = 0;
        foreach (var r in rects)
        {
            if (r.Width < 2 || r.Height < 2) continue;
            if (n == _pool.Count) _pool.Add(new LiveBlurWindow(_owner));
            _pool[n++].Place(r, mode);
        }
        for (var i = n; i < _pool.Count; i++) _pool[i].HideBlur();
    }

    public void Close()
    {
        foreach (var w in _pool) w.Close();
        _pool.Clear();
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
