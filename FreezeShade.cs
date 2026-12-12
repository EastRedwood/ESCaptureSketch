using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ESCaptureSketch;

/// <summary>
/// 칠판 뒤 화면을 찍으려고 칠판을 숨기는 동안, 숨기기 직전에 보이던 모습을 그대로 덮어 두는 창.
/// 이 창은 화면 캡처에서 빠지므로(WDA_EXCLUDEFROMCAPTURE) 눈에는 계속 가려진 화면이 보이고 캡처에는 뒤 화면이 찍힌다.
/// 투명(레이어드) 창은 캡처 제외가 안 되어 불투명한 창을 쓴다.
/// </summary>
internal sealed class FreezeShade : Form
{
    private readonly Bitmap _image;

    private FreezeShade(Bitmap image)
    {
        _image = image;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x80 | 0x08000000 | 0x08;   // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST
            return p;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        var all = new Rectangle(0, 0, _image.Width, _image.Height);
        e.Graphics.DrawImage(_image, all, all, GraphicsUnit.Pixel);
    }

    /// <summary>image 를 화면의 bounds(실제 픽셀)에 덮는다. 캡처에서 뺄 수 없으면 null (image 는 해제한다).</summary>
    public static FreezeShade? Over(Bitmap image, Rectangle bounds)
    {
        var shade = new FreezeShade(image);
        var h = shade.Handle;
        if (!User32.SetWindowDisplayAffinity(h, User32.WDA_EXCLUDEFROMCAPTURE)) { shade.Dispose(); return null; }

        // 다 그리기 전의 빈 창이 번쩍이지 않게: 가린 채로 띄워 그린 뒤 드러낸다. 나타나고 사라지는 효과도 끈다.
        var on = 1;
        Dwm.DwmSetWindowAttribute(h, Dwm.DWMWA_TRANSITIONS_FORCEDISABLED, ref on, sizeof(int));
        Dwm.DwmSetWindowAttribute(h, Dwm.DWMWA_CLOAK, ref on, sizeof(int));
        void Place() => User32.SetWindowPos(h, User32.HWND_TOPMOST, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0010 /* NOACTIVATE */);
        Place();
        shade.Show();
        Place();   // 띄우면서 배율에 따라 크기가 바뀌는 경우가 있다
        shade.Update();
        var off = 0;
        Dwm.DwmSetWindowAttribute(h, Dwm.DWMWA_CLOAK, ref off, sizeof(int));
        return shade;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _image.Dispose();
    }
}
