using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace ESCaptureSketch;

/// <summary>
/// 글상자 안에서 쓰는 흐린 십자 커서. 모양은 지금 Windows 의 십자 커서 그대로이고 투명도만 높인다.
/// 처음 쓸 때 한 번 만들어 둔다 (.cur 형식을 메모리에서 만든다. 디스크에는 쓰지 않는다).
/// </summary>
internal static class FadedCursor
{
    /// <summary>원래 커서에 대한 불투명도 (255 = 그대로).</summary>
    private const int Opacity = 64;

    private static System.Windows.Input.Cursor? _cross;
    private static bool _tried;

    /// <summary>만들지 못하면 null (원래 십자 커서를 그대로 쓴다).</summary>
    public static System.Windows.Input.Cursor? Cross
    {
        get
        {
            if (_tried) return _cross;
            _tried = true;
            try
            {
                using var stream = new MemoryStream(Build(System.Windows.Forms.Cursors.Cross));
                _cross = new System.Windows.Input.Cursor(stream);
            }
            catch (Exception e) { Log.Write("흐린 커서를 만들지 못함: " + e.Message); }
            return _cross;
        }
    }

    /// <summary>시스템 커서를 흐리게 한 32비트 .cur 파일 내용.</summary>
    internal static byte[] Build(System.Windows.Forms.Cursor source)
    {
        var size = System.Windows.Forms.SystemInformation.CursorSize;
        int w = Math.Clamp(size.Width, 16, 255), h = Math.Clamp(size.Height, 16, 255);
        // 검은 바탕과 흰 바탕에 각각 그려 보면 픽셀마다의 투명도와 색을 알 수 있다.
        var onBlack = Draw(source.Handle, w, h, Color.Black);
        var onWhite = Draw(source.Handle, w, h, Color.White);

        var maskStride = (w + 31) / 32 * 4;
        var dataSize = 40 + w * h * 4 + maskStride * h;
        var file = new MemoryStream();
        var o = new BinaryWriter(file);
        o.Write((short)0); o.Write((short)2); o.Write((short)1);                      // 커서 파일, 그림 1장
        o.Write((byte)w); o.Write((byte)h); o.Write((byte)0); o.Write((byte)0);
        o.Write((short)source.HotSpot.X); o.Write((short)source.HotSpot.Y);
        o.Write(dataSize); o.Write(22);
        o.Write(40); o.Write(w); o.Write(h * 2); o.Write((short)1); o.Write((short)32);
        for (var i = 0; i < 6; i++) o.Write(0);

        for (var y = h - 1; y >= 0; y--)   // 아래 줄부터
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                // 색 반전 픽셀(흰 바탕에서 더 어둡다)은 검정으로 본다.
                var alpha = Math.Clamp(255 - (onWhite[i + 1] - onBlack[i + 1]), 0, 255);
                for (var c = 0; c < 3; c++)
                    o.Write((byte)(onWhite[i + 1] < onBlack[i + 1] || alpha == 0 ? 0 : Math.Min(255, onBlack[i + c] * 255 / alpha)));
                o.Write((byte)(alpha * Opacity / 255));
            }
        o.Write(new byte[maskStride * h]);
        o.Flush();
        return file.ToArray();
    }

    /// <summary>바탕색 위에 커서를 그린 BGRA 픽셀.</summary>
    private static byte[] Draw(IntPtr cursor, int w, int h, Color back)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(back);
            var dc = g.GetHdc();
            try { DrawIconEx(dc, 0, 0, cursor, w, h, 0, IntPtr.Zero, 3 /* DI_NORMAL */); }
            finally { g.ReleaseHdc(dc); }
        }
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        var pixels = new byte[w * h * 4];
        Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        bmp.UnlockBits(data);
        return pixels;
    }

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr icon, int cx, int cy, int step, IntPtr brush, int flags);
}
