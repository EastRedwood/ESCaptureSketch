using SkiaSharp;

namespace ESCaptureSketch;

/// <summary>물체를 Skia 캔버스에 그린다. 캔버스·미리보기·내보내기가 같은 코드를 쓴다.</summary>
public static class Renderer
{
    private const byte HighlightAlpha = 0x66;

    /// <summary>물체 하나를 그린다. 화면 자르기에 걸친 물체는 보이는 범위 안만.</summary>
    public static void DrawItem(SKCanvas canvas, Item item, SKPaint paint)
    {
        if (item.MaskRect() is not { } cut) { DrawRotated(canvas, item, paint); return; }
        canvas.Save();
        canvas.ClipRect(cut);   // 잘린 범위는 화면 기준이라 돌리기 전에 자른다
        DrawRotated(canvas, item, paint);
        canvas.Restore();
    }

    /// <summary>돌린(Angle) 물체는 가운데를 축으로 캔버스를 돌려 그린다.</summary>
    private static void DrawRotated(SKCanvas canvas, Item item, SKPaint paint)
    {
        if (item.Angle == 0 || !item.UsesAngle || item.Kind == ToolKind.Blur) { DrawWhole(canvas, item, paint); return; }   // 블러는 모양만 돌리고 아래 화면은 돌리지 않는다 (DrawCover)
        var c = item.RotCenter();
        canvas.Save();
        canvas.RotateDegrees(item.Angle, c.X, c.Y);
        DrawWhole(canvas, item, paint);
        canvas.Restore();
    }

    /// <summary>
    /// 물체의 그림이 area 안과 밖에 각각 있는지 (화면 자르기용). 상자만 겹치고 선은 지나가지 않는 경우가 있어
    /// 걸친 물체는 따로 그려 화소로 확인한다. 가리개와 붙여넣은 그림은 사각형이라 계산으로 안다.
    /// </summary>
    internal static (bool Inside, bool Outside) InkSides(Item item, SKRect area)
    {
        if (item.Kind == ToolKind.Blur || (item.Kind == ToolKind.Image && item.Angle == 0))   // 돌린 그림은 화소로 확인
        {
            var box = item.Kind == ToolKind.Image ? item.PictureRect() : item.Pts.Count >= 2 ? item.Bounds() : SKRect.Empty;
            if (item.MaskRect() is { } m) box = box.IntersectsWith(m) ? SKRect.Intersect(box, m) : SKRect.Empty;
            var hit = !box.IsEmpty && box.IntersectsWith(area);
            return (hit, hit && !area.Contains(box));
        }

        var b = item.Bounds();
        b.Inflate(item.Width + 4, item.Width + 4);   // 번짐·글자 삐침·화살촉 여유
        if (!b.IntersectsWith(area)) return (false, true);
        if (area.Contains(b)) return (true, false);

        const int MaxSide = 2048;
        var scale = Math.Min(1f, MaxSide / Math.Max(b.Width, b.Height));
        var w = Math.Max(1, (int)MathF.Ceiling(b.Width * scale));
        var h = Math.Max(1, (int)MathF.Ceiling(b.Height * scale));
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bmp))
        using (var paint = new SKPaint())
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(scale);
            canvas.Translate(-b.Left, -b.Top);
            DrawItem(canvas, item, paint);
        }

        var near = area;
        near.Inflate(1f / scale, 1f / scale);   // 경계의 번진 1픽셀은 밖으로 치지 않는다
        bool inside = false, outside = false;
        var pixels = bmp.GetPixelSpan();
        for (var y = 0; y < h && !(inside && outside); y++)
        {
            var wy = b.Top + (y + 0.5f) / scale;
            var row = y * bmp.RowBytes;
            for (var x = 0; x < w; x++)
            {
                if (pixels[row + x * 4 + 3] <= 8) continue;   // 알파
                var wx = b.Left + (x + 0.5f) / scale;
                if (area.Contains(wx, wy)) inside = true;
                else if (!near.Contains(wx, wy)) outside = true;
            }
        }
        return (inside, outside);
    }

    private static void DrawWhole(SKCanvas canvas, Item item, SKPaint paint)
    {
        paint.Reset();
        paint.IsAntialias = true;

        switch (item.Kind)
        {
            case ToolKind.Highlighter:
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = item.Width * 3;
                paint.StrokeCap = SKStrokeCap.Square;
                paint.StrokeJoin = SKStrokeJoin.Round;
                paint.Color = item.Color.WithAlpha((byte)(HighlightAlpha * item.Color.Alpha / 255));
                canvas.DrawPath(item.GetPath(), paint);
                break;

            case ToolKind.Arrow:
            {
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = item.Width;
                paint.StrokeCap = SKStrokeCap.Round;
                paint.StrokeJoin = SKStrokeJoin.Round;
                // 반투명 화살표는 몸통과 머리가 겹친 곳이 진해지지 않게, 불투명하게 그린 뒤 한 번에 비친다.
                var faded = item.Color.Alpha < 255;
                if (faded)
                {
                    using var layer = new SKPaint { Color = SKColors.Black.WithAlpha(item.Color.Alpha) };
                    canvas.SaveLayer(layer);
                }
                paint.Color = item.Color.WithAlpha(255);
                DrawShaft(canvas, item, paint);

                if (item.Pts.Count >= 2)
                {
                    var both = item.Variant == 1;
                    paint.Style = SKPaintStyle.StrokeAndFill;
                    paint.StrokeWidth = Math.Max(1f, item.Width * 0.4f);
                    DrawHead(canvas, Item.ArrowHead(item.Pts[0], item.Pts[^1], item.Width, both).head, paint);
                    if (both) DrawHead(canvas, Item.ArrowHead(item.Pts[^1], item.Pts[0], item.Width, true).head, paint);
                }
                if (faded) canvas.Restore();
                break;
            }

            case ToolKind.Stamp:
                DrawStamp(canvas, item, paint);
                break;

            case ToolKind.Text:
                DrawText(canvas, item, paint);
                break;

            case ToolKind.Blur:
                DrawCover(canvas, item, paint);
                break;

            case ToolKind.Image:
                if (item.Picture != null && item.Pts.Count > 0)
                    canvas.DrawImage(item.Picture, item.PictureRect(), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), null);
                break;

            case ToolKind.Crop:
                break;

            default:
                if (item.Filled && item.Kind is ToolKind.Rect or ToolKind.Ellipse)
                {
                    paint.Style = SKPaintStyle.Fill;
                    paint.Color = item.Bg != 0 ? new SKColor(item.Bg) : AutoStampFill(item.Color);
                    canvas.DrawPath(item.GetPath(), paint);
                }
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = item.Width;
                paint.StrokeCap = SKStrokeCap.Round;
                paint.StrokeJoin = SKStrokeJoin.Round;
                paint.Color = item.Color;
                if (item.Kind == ToolKind.Line) DrawShaft(canvas, item, paint);
                else canvas.DrawPath(item.GetPath(), paint);
                break;
        }
        if (item.HasLabel) DrawLabel(canvas, item, paint);
    }

    private static void DrawHead(SKCanvas canvas, SKPoint[] head, SKPaint paint)
    {
        if (head.Length != 3) return;
        using var tri = new SKPath();
        tri.MoveTo(head[0]); tri.LineTo(head[1]); tri.LineTo(head[2]); tri.Close();
        canvas.DrawPath(tri, paint);
    }

    /// <summary>선·화살표의 몸통. 글자가 있으면 글자 자리를 비운다 (글자가 두 끝을 다 덮을 만큼 길면 비우지 않는다).</summary>
    private static void DrawShaft(SKCanvas canvas, Item item, SKPaint paint)
    {
        if (item.HasLabel)
        {
            var gap = item.LabelRect();
            var pad = Item.TextSize(item.LabelWidth) * 0.15f;
            gap.Inflate(pad, 0);
            var turn = item.LabelTurn;
            var c = item.LabelCenter();
            var a = Item.RotatePoint(item.Pts[0], c, -turn);
            var b = Item.RotatePoint(item.Pts[^1], c, -turn);
            if (!gap.Contains(a.X, a.Y) || !gap.Contains(b.X, b.Y))
            {
                canvas.Save();
                if (turn == 0) canvas.ClipRect(gap, SKClipOperation.Difference);
                else
                {
                    using var quad = new SKPath();
                    quad.MoveTo(Item.RotatePoint(new SKPoint(gap.Left, gap.Top), c, turn));
                    quad.LineTo(Item.RotatePoint(new SKPoint(gap.Right, gap.Top), c, turn));
                    quad.LineTo(Item.RotatePoint(new SKPoint(gap.Right, gap.Bottom), c, turn));
                    quad.LineTo(Item.RotatePoint(new SKPoint(gap.Left, gap.Bottom), c, turn));
                    quad.Close();
                    canvas.ClipPath(quad, SKClipOperation.Difference, true);
                }
                canvas.DrawPath(item.GetPath(), paint);
                canvas.Restore();
                return;
            }
        }
        canvas.DrawPath(item.GetPath(), paint);
    }

    private static void DrawLabel(SKCanvas canvas, Item item, SKPaint paint)
    {
        using var font = new SKFont(Item.Face, Item.TextSize(item.LabelWidth)) { Edging = SKFontEdging.SubpixelAntialias };
        paint.Style = SKPaintStyle.Fill;
        paint.Color = item.Color;
        canvas.Save();
        if (item.LabelTurn != 0) { var c = item.LabelCenter(); canvas.RotateDegrees(item.LabelTurn, c.X, c.Y); }
        foreach (var line in item.LabelLines())
            TextRuns.Draw(canvas, line.Text, line.X, line.Top + font.Size, font, paint);
        canvas.Restore();
    }

    /// <summary>기본 블러의 세기(σ): 굵기의 두 배 (기본 굵기 7 → 14). 3(굵기 1)~60. 아주 얇으면 큰 글자는 읽힐 수 있다.</summary>
    internal static float PlainSigma(float width) => Math.Clamp(width * 2f, 3f, 60f);

    /// <summary>블러 도구의 물체: 기본 블러 또는 단색 상자.</summary>
    private static void DrawCover(SKCanvas canvas, Item item, SKPaint paint)
    {
        if (item.Pts.Count < 2) return;
        var px = Cover.PixelRect(item);
        if (px.Width < 1 || px.Height < 1) return;

        if (item.Cover == CoverMode.Solid || item.NoScreen || item.LiveBlur && !item.LiveReady)
        {
            paint.IsAntialias = false;
            paint.Style = SKPaintStyle.Fill;
            paint.Color = item.Color.WithAlpha(255);
            if (item.Angle != 0) { paint.IsAntialias = true; using var quad = item.RegionPath(); canvas.DrawPath(quad, paint); }
            else canvas.DrawRect(new SKRect(px.Left, px.Top, px.Right, px.Bottom), paint);
            return;
        }

        if (item.LiveBlur) return;   // 칠판 실시간 블러: 화면에서는 블러 창이 흐린다
        if (item.CoverImage == null) { DrawPlainBlur(canvas, item); return; }
        // 칠판: 미리 만들어 둔 흐린 그림으로 덮는다.
        canvas.Save();
        ClipCover(canvas, item);
        canvas.DrawImage(item.CoverImage, new SKRect(px.Left, px.Top, px.Right, px.Bottom), new SKSamplingOptions(SKFilterMode.Linear), null);
        canvas.Restore();
    }

    /// <summary>
    /// 기본 블러: 이 물체가 그려지는 순간 이미 그려져 있는 화면(바탕 이미지, 아래 층, 먼저 그린 물체)을 영역 안에서 흐리게 한다.
    /// 세기는 물체의 굵기를 따른다(PlainSigma). 보기에는 자연스럽지만 짧은 글자는 같은 방식으로 흐려 대조하면 맞힐 수 있으므로, 중요한 정보는 단색 상자로 덮는다.
    /// </summary>
    internal static void DrawPlainBlur(SKCanvas canvas, Item item)
    {
        if (item.Pts.Count < 2) return;
        var r = Item.Box(item.Pts[0], item.Pts[^1]);
        if (r.Width < 1 || r.Height < 1) return;
        if (item.Angle != 0) r = item.RotatedBounds();

        var sigma = PlainSigma(item.Width);
        using var blur = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
        // 겹을 덧그리지 않고 바꿔 넣는다(Src). 흐린 결과가 반투명해지는 곳에서 덧그리면 밑의 원본이 선명하게 비친다.
        using var replace = new SKPaint { BlendMode = SKBlendMode.Src };
        canvas.Save();
        ClipCover(canvas, item);
        canvas.SaveLayer(new SKCanvasSaveLayerRec { Bounds = r, Backdrop = blur, Paint = replace });
        canvas.Restore();   // 겹(layer)을 합친다
        canvas.Restore();   // 영역 자르기 해제
    }

    /// <summary>가리개의 모양(돌렸으면 돌린 네모)으로 자른다.</summary>
    private static void ClipCover(SKCanvas canvas, Item item)
    {
        if (item.Angle == 0) { canvas.ClipRect(Item.Box(item.Pts[0], item.Pts[^1])); return; }
        using var quad = item.RegionPath();
        canvas.ClipPath(quad, SKClipOperation.Intersect, true);
    }

    private static void DrawText(SKCanvas canvas, Item item, SKPaint paint)
    {
        if (item.Text.Length == 0 || item.Pts.Count == 0) return;
        using var font = new SKFont(Item.Face, Item.TextSize(item.Width)) { Edging = SKFontEdging.SubpixelAntialias };
        paint.Style = SKPaintStyle.Fill;
        paint.Color = item.Color;
        var lh = font.Size * 1.25f;
        var lines = item.Text.Replace("\r", "").Split('\n');
        for (var i = 0; i < lines.Length; i++)
            TextRuns.Draw(canvas, lines[i], item.Pts[0].X, item.Pts[0].Y + i * lh + font.Size, font, paint);
    }

    /// <summary>바탕색이 "자동"일 때의 마커 안쪽 색: 글자색이 밝으면 검정, 아니면 흰색 (글자가 읽히게).</summary>
    public static SKColor AutoStampFill(SKColor ink)
        => (ink.Red * 299 + ink.Green * 587 + ink.Blue * 114) / 1000 > 170 ? SKColors.Black : SKColors.White;

    /// <summary>
    /// 마커: 그림자를 드리운 현재색 몸통 + 바탕색 안쪽 원 안에 현재색 숫자(또는 ? ! o x 별). 바탕색이 투명하면 안쪽 원은 뚫려 뒤가 보인다.
    /// 끌어서 놓으면 그쪽을 가리키는 꼬리가 붙는다.
    /// </summary>
    private static void DrawStamp(SKCanvas canvas, Item item, SKPaint paint)
    {
        var c = item.Pts[0];
        var r = Item.StampRadius(item.Width);

        // 지도 핀(Lucide map-pin) 모양: 둥근 머리(번호가 들어감) + 뭉툭한 꼬리. 시작할 때는 원이고, 머리 바깥으로 끌면 그 방향으로 꼬리가 생긴다.
        using var pin = new SKPath();
        if (!Item.HasTail(item)) pin.AddCircle(c.X, c.Y, r);
        else
        {
            // Lucide 24x24 경로를 머리 중심 기준(머리 반지름 8)으로 옮겨 r 에 맞게 키운 뒤, 꼬리가 가리키는 방향으로 돌린다. (원래 꼬리는 아래쪽)
            var s = r / 8f;
            var (ux, uy) = Item.PinDirection(item);
            pin.MoveTo(8 * s, 0);
            pin.CubicTo(8 * s, 4.993f * s, 2.461f * s, 10.193f * s, 0.601f * s, 11.799f * s);
            pin.ArcTo(1 * s, 1 * s, 0, SKPathArcSize.Small, SKPathDirection.Clockwise, -0.601f * s, 11.799f * s);   // 둥근 끝
            pin.CubicTo(-2.461f * s, 10.193f * s, -8 * s, 4.993f * s, -8 * s, 0);
            pin.ArcTo(8 * s, 8 * s, 0, SKPathArcSize.Small, SKPathDirection.Clockwise, 8 * s, 0);   // 머리 윗부분
            pin.Close();
            var m = SKMatrix.CreateRotationDegrees(MathF.Atan2(uy, ux) * 180f / MathF.PI - 90f);
            m = SKMatrix.Concat(SKMatrix.CreateTranslation(c.X, c.Y), m);
            pin.Transform(m);
        }

        // 몸통 = 현재색, 가장자리는 테두리 없이 그림자. 안쪽 원 = 바탕색(자동이면 글자색에 맞춰 흰색·검정).
        var line = Math.Max(1.5f, r * 0.1f);
        var inner = r * 0.72f;
        var fill = item.Bg != 0 ? new SKColor(item.Bg) : AutoStampFill(item.Color);

        canvas.Save();
        if (fill.Alpha < 255)
        {
            // 바탕색이 비치는 색이면 몸통과 그림자를 안쪽 원 자리에 그리지 않아 뒤가 보인다.
            using var hole = new SKPath();
            hole.AddCircle(c.X, c.Y, inner);
            canvas.ClipPath(hole, SKClipOperation.Difference, true);
        }
        using (var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, r * 0.14f))
        {
            paint.MaskFilter = blur;
            paint.Style = SKPaintStyle.Fill;
            paint.Color = new SKColor(0, 0, 0, (byte)(110 * item.Color.Alpha / 255));
            canvas.Save();
            canvas.Translate(r * 0.05f, r * 0.12f);
            canvas.DrawPath(pin, paint);
            canvas.Restore();
            paint.MaskFilter = null;
        }
        paint.Style = SKPaintStyle.Fill;
        paint.Color = item.Color;
        canvas.DrawPath(pin, paint);
        canvas.Restore();

        paint.Style = SKPaintStyle.Fill;
        paint.Color = fill;
        canvas.DrawCircle(c, inner, paint);
        paint.StrokeJoin = SKStrokeJoin.Round;

        canvas.Save();
        if (item.Angle != 0) canvas.RotateDegrees(item.Angle, c.X, c.Y);   // 안의 번호·기호는 회전 손잡이로 돌린 만큼 함께 돈다

        // 안쪽 원의 테두리
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = line;
        paint.Color = item.Color;
        canvas.DrawCircle(c, inner, paint);

        canvas.Scale(0.85f, 0.85f, c.X, c.Y);   // 번호·기호는 안쪽 원 크기에 맞춘다
        switch (item.Stamp)
        {
            case >= 1:
            {
                var text = item.Stamp.ToString();
                var size = r * (text.Length switch { 1 => 1.25f, 2 => 1.0f, _ => 0.78f });
                using var font = new SKFont(Item.Face, size) { Embolden = true };
                paint.Style = SKPaintStyle.StrokeAndFill;   // 작아도 잘 읽히게 획을 더 굵게
                paint.StrokeWidth = r * 0.07f;
                canvas.DrawText(text, c.X, c.Y + size * 0.36f, SKTextAlign.Center, font, paint);
                break;
            }
            case 0 or -1:
            {
                var text = item.Stamp == 0 ? "?" : "!";
                using var font = new SKFont(Item.Face, r * 1.3f) { Embolden = true };
                paint.Style = SKPaintStyle.StrokeAndFill;   // 작아도 잘 읽히게 획을 더 굵게
                paint.StrokeWidth = r * 0.07f;
                canvas.DrawText(text, c.X, c.Y + r * 0.46f, SKTextAlign.Center, font, paint);
                break;
            }
            case -2:
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = r * 0.2f;
                canvas.DrawCircle(c, r * 0.5f, paint);
                break;
            case -3:
            {
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = r * 0.22f;
                paint.StrokeCap = SKStrokeCap.Round;
                var d = r * 0.45f;
                canvas.DrawLine(c.X - d, c.Y - d, c.X + d, c.Y + d, paint);
                canvas.DrawLine(c.X - d, c.Y + d, c.X + d, c.Y - d, paint);
                break;
            }
            default:
            {
                using var star = new SKPath();
                for (var i = 0; i < 10; i++)
                {
                    var rad = i % 2 == 0 ? r * 0.66f : r * 0.28f;
                    var a = -MathF.PI / 2 + i * MathF.PI / 5;
                    var pt = new SKPoint(c.X + rad * MathF.Cos(a), c.Y + rad * MathF.Sin(a));
                    if (i == 0) star.MoveTo(pt); else star.LineTo(pt);
                }
                star.Close();
                paint.Style = SKPaintStyle.Fill;
                canvas.DrawPath(star, paint);
                break;
            }
        }
        canvas.Restore();
    }

    /// <summary>캔버스 바탕색. 다크 테마의 화이트보드는 #121212.</summary>
    public static SKColor BackgroundColor(Document doc)
    {
        if (doc.Chalkboard) return SKColors.Transparent;
        var board = doc.Whiteboard || (doc.FromClipboard && ThemeService.WhiteboardForPaste);
        if (board && ThemeService.WhiteboardMode == "Chalk")
            return new SKColor(0x1A, 0x39, 0x30);
        if (board && ThemeService.WhiteboardMode == "Custom")
            return new SKColor(0xFF000000u | (uint)ThemeService.WhiteboardColor);
        if (board)
            return ThemeService.WhiteboardIsDark ? new SKColor(0x12, 0x12, 0x12) : SKColors.White;
        return ThemeService.IsDark ? new SKColor(0x1E, 0x1E, 0x1E) : new SKColor(0xEE, 0xEE, 0xF0);
    }

    public static bool IsDarkBackground(Document doc)
    {
        if (doc.Chalkboard) return false;
        var c = BackgroundColor(doc);
        return c.Red * 0.299f + c.Green * 0.587f + c.Blue * 0.114f < 128;   // 사용자 지정 색도 밝기로 판단
    }

    /// <summary>
    /// 화이트보드의 네모 점 무늬 (화면·복사·저장·자르기 공통). 확대할수록 네모가 커져 확대 정도를 알 수 있다:
    /// 1배에서 3px, 최대(64배)에서 10px. 간격은 1배 이하에서 그림을 그대로 따라가고(너무 좁으면 두 배씩),
    /// 1배를 넘으면 화면에서 25~50px 를 유지하게 칸을 반씩 나눈다. 점은 그림 좌표에 고정이라 이동을 따라간다.
    /// </summary>
    public static void DrawDots(SKCanvas canvas, Document doc, SKRect view, float scale)
    {
        if (!doc.Whiteboard || doc.Chalkboard || !ThemeService.WhiteboardDots || !(scale > 0)) return;
        var step = 25f;
        while (step * scale < 14f) step *= 2;
        while (step * scale > 50.01f) step /= 2;
        var zoom = Math.Clamp(MathF.Log2(scale) / 6f, 0f, 1f);   // 1배 = 0, 64배 = 1
        var side = scale >= 1f ? 3f + 7f * zoom : Math.Max(2f, 3f * MathF.Sqrt(scale));

        var left = MathF.Floor(view.Left / step) * step;
        var columns = view.Width / step + 2;
        var rows = view.Height / step + 2;
        if (!(columns * rows <= 600_000)) return;   // 터무니없이 넓은 범위는 그리지 않는다

        using var paint = new SKPaint
        {
            Color = IsDarkBackground(doc) ? new SKColor(255, 255, 255, 9) : new SKColor(0, 0, 0, 14),
            StrokeWidth = side / scale, StrokeCap = SKStrokeCap.Square, IsAntialias = false,
        };
        var row = new SKPoint[(int)columns];
        for (var y = MathF.Floor(view.Top / step) * step; y <= view.Bottom + step; y += step)
        {
            for (var i = 0; i < row.Length; i++) row[i] = new SKPoint(left + i * step, y);
            canvas.DrawPoints(SKPointMode.Points, row, paint);
        }
    }

    /// <summary>엑셀식 열 이름: 0→A, 25→Z, 26→AA …</summary>
    public static string ColumnName(int index)
    {
        var s = "";
        index++;
        while (index > 0) { index--; s = (char)('A' + index % 26) + s; index /= 26; }
        return s;
    }

    /// <summary>범위 격자의 띠 크기(월드 단위). 글자와 띠는 그림의 일부처럼 확대·축소를 함께 따른다.</summary>
    private static (float W, float H) RangeBand()
    {
        var px = GridOptions.LabelSize;
        return (Math.Max(30f, px * 2.5f), Math.Max(22f, px * 1.9f));
    }

    private const float MaxGridLines = 20_000;      // 한 방향의 칸 수
    private const float MaxCellLabels = 100_000;    // 칸 좌표 글자 수
    private const float ExportMargin = 24;           // 그린 것 둘레의 여백 (복사·저장)
    private const float MaxExportSide = 32_000;     // 내보낸 그림의 한 변

    /// <summary>
    /// 격자 그리기 (화면과 복사·저장이 같은 코드를 쓴다). 칸 크기는 설정값(월드 단위)이라 확대·축소해도 칸의 번호는 바뀌지 않는다
    /// (칸이 너무 작아지면 줄이나 글자를 생략할 뿐 쪼개거나 합치지 않는다).
    /// style: 0 격자만, 1 행·열 표시(왼쪽 1,2,3… / 아래쪽 A,B,C…), 2 칸마다 좌표(A1, B1 …)만 (바깥 행·열 띠 없음).
    /// 칸 번호는 월드 원점(캡처 이미지의 왼쪽 위)에서 센다.
    /// </summary>
    public static void DrawGrid(SKCanvas c, SKRect view, float scale, int style, bool dark, uint color = 0, SKRect? limit = null, float lineWidth = 0)
    {
        var step = GridOptions.CellSize;
        var fullView = view;
        // 범위 없는 옛 격자는 끝이 없다 (보이는 곳까지).
        var maxCols = int.MaxValue; var maxRows = int.MaxValue;
        var maxX = float.MaxValue; var maxY = float.MaxValue;
        if (limit is { } lim)
        {
            // 범위 격자: 정해 둔 범위 안에서만 그린다 (머리글 띠도 범위의 보이는 부분 가장자리에 붙는다).
            var pad = Math.Max(RangeBand().W, RangeBand().H);   // 머리글 띠는 범위 바깥에 붙는다
            if (!view.IntersectsWith(new SKRect(lim.Left - pad, lim.Top - pad, lim.Right + pad, lim.Bottom + pad))) return;
            view = view.IntersectsWith(lim) ? SKRect.Intersect(view, lim) : new SKRect(lim.Left, lim.Top, lim.Left, lim.Top);
            maxX = lim.Right; maxY = lim.Bottom;
            maxCols = (int)MathF.Ceiling(maxX / step - 0.001f); maxRows = (int)MathF.Ceiling(maxY / step - 0.001f);
        }
        var cellPx = step * scale;
        // 한 번에 그릴 칸이 터무니없이 많으면(상한 파일 등) 그리기가 끝나지 않으므로 그만둔다.
        var colsInView = view.Width / step;
        var rowsInView = view.Height / step;
        if (!(colsInView <= MaxGridLines && rowsInView <= MaxGridLines)) return;

        if (cellPx >= 5f)
        {
            using var line = new SKPaint
            {
                Color = color != 0 ? new SKColor(color) : dark ? new SKColor(0xB0, 0xB0, 0xB0, 70) : new SKColor(0x70, 0x70, 0x70, 90),
                // 도형과 같은 그림 좌표 굵기(축소해도 1px 는 보이게). 굵기가 없는 옛 격자는 화면에서 2.5px.
                StrokeWidth = lineWidth > 0 ? Math.Max(lineWidth, 1f / scale) : Math.Max(2.5f / scale, 1f), IsAntialias = false,
            };
            // 범위 격자의 줄은 정해 둔 범위까지만 그린다.
            var yTop = Math.Max(view.Top, 0f);
            var yBottom = Math.Min(view.Bottom, maxY);
            var xLeft = Math.Max(view.Left, 0f);
            var xRight = Math.Min(view.Right, maxX);
            if (yBottom > yTop)
                {
                    for (var i = Math.Max(0, (int)MathF.Floor(view.Left / step)); i <= maxCols && i * step <= view.Right && i * step <= maxX; i++)
                        if (limit == null || i * step >= view.Left) c.DrawLine(i * step, yTop, i * step, yBottom, line);
                    if (limit != null && maxX <= view.Right) c.DrawLine(maxX, yTop, maxX, yBottom, line);   // 범위의 오른쪽 끝
                }
            if (xRight > xLeft)
                {
                    for (var j = Math.Max(0, (int)MathF.Floor(view.Top / step)); j <= maxRows && j * step <= view.Bottom && j * step <= maxY; j++)
                        if (limit == null || j * step >= view.Top) c.DrawLine(xLeft, j * step, xRight, j * step, line);
                    if (limit != null && maxY <= view.Bottom) c.DrawLine(xLeft, maxY, xRight, maxY, line);   // 범위의 아래 끝
                }
        }
        if (style <= 0) return;

        var px = GridOptions.LabelSize;
        // 범위 격자의 글자·띠는 그림에 고정한 크기(월드 단위), 범위 없는 옛 격자는 화면에서 일정한 크기.
        var unit = limit != null ? 1f : 1f / scale;
        var labelScale = limit != null ? 1f : scale;   // "칸이 글자를 담을 만큼 큰가"를 같은 단위로 비교
        var size = px * unit;
        using var font = new SKFont(Item.Face, size) { Edging = SKFontEdging.SubpixelAntialias, Embolden = true };
        var strong = color != 0 ? new SKColor(color) : dark ? SKColors.White : SKColors.Black;
        using var text = new SKPaint { Color = strong, IsAntialias = true, Style = SKPaintStyle.Fill };
        using var cellText = new SKPaint { Color = strong, IsAntialias = true, Style = SKPaintStyle.Fill };

        var bandW = RangeBand().W * unit;
        var bandH = RangeBand().H * unit;
        var labelCell = step * labelScale;

        // 칸 좌표 (style 2): 엑셀식 번호(A1, B1 …)를 칸 안쪽 왼쪽 위에. 이 모양은 바깥 행·열 띠를 그리지 않는다.
        if (style == 2 && labelCell >= px * 2.2f && colsInView * rowsInView <= MaxCellLabels)
        {
            var inset = lineWidth / 2;   // 굵은 줄 밑에 좌표가 가리지 않게 줄 안쪽에 둔다
            var leftEdge = view.Left;
            var c0 = Math.Max(0, (int)MathF.Floor(view.Left / step));
            var r0 = Math.Max(0, (int)MathF.Floor(view.Top / step));
            for (var col = c0; col * step < view.Right && col < maxCols; col++)
            {
                // 띠에 가린 첫 칸(A열 등)도 보이는 부분의 왼쪽 위에 글자를 둔다.
                var x = Math.Max(col * step, leftEdge) + 3f * unit + inset;
                for (var row = r0; row * step < view.Bottom && row < maxRows; row++)
                {
                    var label = ColumnName(col) + (row + 1);
                    if (x + font.MeasureText(label) > Math.Min((col + 1) * step, maxX) - inset) continue;   // 칸에 다 들어가지 않으면 생략
                    var cellTop = limit != null ? Math.Max(row * step, view.Top) : row * step;
                    if (limit != null && cellTop + size > Math.Min((row + 1) * step, maxY) - inset * 2) continue;
                    c.DrawText(label, x, cellTop + size + 2f * unit + inset, SKTextAlign.Left, font, cellText);
                }
            }
        }

        if (style == 2) return;

        // 엑셀 머리글: 왼쪽 띠에 행 번호, 아래쪽 띠에 열 글자
        using var bandLine = new SKPaint { Color = color != 0 ? new SKColor(color) : dark ? new SKColor(0xB0, 0xB0, 0xB0, 90) : new SKColor(0x70, 0x70, 0x70, 110), StrokeWidth = Math.Max(1f / scale, 0.5f), IsAntialias = false };
        using var band = new SKPaint { Color = dark ? new SKColor(0x2A, 0x2A, 0x2A, 235) : new SKColor(0xEC, 0xEC, 0xEC, 235) };
        if (limit is { } L)
        {
            // 범위 격자: 행 번호 띠는 범위의 왼쪽 바깥, 열 글자 띠는 범위의 위 바깥에 둔다 (이미지 안을 가리지 않게).
            c.DrawRect(L.Left - bandW, L.Top, bandW, L.Height, band);
            c.DrawRect(L.Left - bandW, L.Top - bandH, L.Width + bandW, bandH, band);
            c.DrawLine(L.Left, L.Top, L.Left, L.Bottom, bandLine);
            c.DrawLine(L.Left - bandW, L.Top, L.Right, L.Top, bandLine);
            if (labelCell >= px * 1.2f)
                for (var row = Math.Max(0, (int)MathF.Floor(Math.Max(fullView.Top, L.Top) / step)); row * step < fullView.Bottom && row < maxRows; row++)
                {
                    var top = Math.Max(row * step, L.Top);
                    var bottom = Math.Min((row + 1) * step, L.Bottom);
                    if (bottom - top < size) continue;
                    c.DrawText((row + 1).ToString(), L.Left - bandW / 2, (top + bottom) / 2 + size * 0.35f, SKTextAlign.Center, font, text);
                }
            if (labelCell >= px * 1.8f)
                for (var col = Math.Max(0, (int)MathF.Floor(Math.Max(fullView.Left, L.Left) / step)); col * step < fullView.Right && col < maxCols; col++)
                {
                    var left = Math.Max(col * step, L.Left);
                    var right = Math.Min((col + 1) * step, L.Right);
                    if (right - left < size * 0.7f) continue;
                    c.DrawText(ColumnName(col), (left + right) / 2, L.Top - bandH / 2 + size * 0.35f, SKTextAlign.Center, font, text);
                }
            return;
        }
        c.DrawRect(view.Left, view.Top, bandW, view.Height, band);
        c.DrawRect(view.Left, view.Bottom - bandH, view.Width, bandH, band);
        c.DrawLine(view.Left + bandW, view.Top, view.Left + bandW, view.Bottom, bandLine);
        c.DrawLine(view.Left, view.Bottom - bandH, view.Right, view.Bottom - bandH, bandLine);

        // 머리글 띠가 칸을 가리므로, 글자는 띠를 뺀 보이는 칸의 가운데에 놓는다 (첫 열 A·마지막 행도 보이게).
        if (labelCell >= px * 1.2f)
        {
            var rowStart = Math.Max(0, (int)MathF.Floor(view.Top / step));
            for (var row = rowStart; row * step < view.Bottom - bandH && row < maxRows; row++)
            {
                var top = Math.Max(row * step, view.Top);
                var bottom = Math.Min((row + 1) * step, view.Bottom - bandH);
                if (bottom - top < size) continue;
                c.DrawText((row + 1).ToString(), view.Left + bandW / 2, (top + bottom) / 2 + size * 0.35f, SKTextAlign.Center, font, text);
            }
        }

        if (labelCell >= px * 1.8f)
        {
            var colStart = Math.Max(0, (int)MathF.Floor(view.Left / step));
            for (var col = colStart; col * step < view.Right && col < maxCols; col++)
            {
                var left = Math.Max(col * step, view.Left + bandW);
                var right = Math.Min((col + 1) * step, view.Right);
                if (right - left < size) continue;
                c.DrawText(ColumnName(col), (left + right) / 2, view.Bottom - bandH / 2 + size * 0.35f, SKTextAlign.Center, font, text);
            }
        }
    }

    /// <summary>켜 둔 레이어만 아래층부터 차례로 그린다 (화면·복사·저장 공통). view 가 있으면 그 밖의 물체는 건너뛴다.</summary>
    public static void DrawContent(SKCanvas canvas, Document doc, SKPaint paint, SKRect? view, SKSamplingOptions sampling, Action<SKCanvas, SKRect, Layer>? drawGrid = null, Item? live = null)
    {
        foreach (var layer in doc.Layers)
        {
            if (!layer.Visible) continue;

            // 격자 층: 화면에서만 그리고(drawGrid 가 있을 때) 복사·저장에는 나가지 않는다.
            if (layer.IsGrid)
            {
                if (layer.RangeW < 0) continue;   // 화면 자르기로 모두 잘려 나간 격자
                if (drawGrid != null && view != null)
                {
                    // 격자는 자기 기준점을 (0,0) 으로 보고 그린다 (이미지가 없으면 만들 때 보던 화면의 왼쪽 위).
                    canvas.Save();
                    canvas.Translate(layer.OriginX, layer.OriginY);
                    var v = view.Value;
                    drawGrid(canvas, new SKRect(v.Left - layer.OriginX, v.Top - layer.OriginY, v.Right - layer.OriginX, v.Bottom - layer.OriginY),
                        layer);
                    canvas.Restore();
                }
                continue;
            }

            if (layer.IsBase && doc.Background != null)
                canvas.DrawImage(doc.Background, 0, 0, sampling, null);

            foreach (var item in doc.Items)
            {
                if (item.Layer != layer) continue;
                if (view != null && !item.Bounds().IntersectsWith(view.Value)) continue;
                Cover.Prepare(doc, item);
                DrawItem(canvas, item, paint);
            }

            // 그리는 중인 획은 그 층의 맨 위에 둔다 (위층 그림이 있으면 그 뒤로 가야 해서 층 순서 안에서 그린다).
            if (live != null && live.Layer == layer) { Cover.Prepare(doc, live); DrawItem(canvas, live, paint); }
        }
    }

    /// <summary>고른 물체들만 투명 바탕에 층·그린 순서대로 그린다 (잘라내기). 바탕 이미지와 고르지 않은 물체는 담지 않는다.</summary>
    public static SKBitmap? ExportItems(Document doc, IReadOnlyCollection<Item> items)
    {
        Cover.ForExport = true;
        try { return ExportItemsCore(doc, items); }
        finally { Cover.ForExport = false; }
    }

    private static SKBitmap? ExportItemsCore(Document doc, IReadOnlyCollection<Item> items)
    {
        SKRect? bounds = null;
        foreach (var item in items)
        {
            var b = item.Bounds();
            bounds = bounds == null ? b : SKRect.Union(bounds.Value, b);
        }
        if (bounds == null) return null;

        var r = bounds.Value;
        var left = (int)MathF.Floor(r.Left);
        var top = (int)MathF.Floor(r.Top);
        var w = Math.Max(1, (int)MathF.Ceiling(r.Right) - left);
        var h = Math.Max(1, (int)MathF.Ceiling(r.Bottom) - top);

        var scale = 1f;
        const long MaxPixels = 100_000_000;
        if ((long)w * h > MaxPixels) scale = MathF.Sqrt((float)MaxPixels / ((long)w * h));
        scale = Math.Min(scale, MaxExportSide / Math.Max(w, h));

        var bmp = new SKBitmap(new SKImageInfo(Math.Max(1, (int)(w * scale)), Math.Max(1, (int)(h * scale)), SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(scale);
        canvas.Translate(-left, -top);
        using var paint = new SKPaint();
        var wanted = new HashSet<Item>(items);   // 여러 개를 골랐을 때 하나씩 목록을 뒤지지 않게
        foreach (var layer in doc.Layers)
            foreach (var item in doc.Items)
            {
                if (item.Layer != layer || !wanted.Contains(item)) continue;
                Cover.Prepare(doc, item);
                DrawItem(canvas, item, paint);
            }
        return bmp;
    }

    /// <summary>보이는 화면 그대로 한 장으로 합친다 (복사·저장). 내용이 없으면 null.</summary>
    public static SKBitmap? Export(Document doc)
    {
        Cover.ForExport = true;
        try { return ExportCore(doc); }
        finally { Cover.ForExport = false; }
    }

    private static SKBitmap? ExportCore(Document doc)
    {
        SKRect? bounds = null;
        SKPoint bdOrigin = default;
        if (doc.Clip != null) bounds = doc.Clip;
        else if (doc.Chalkboard && doc.Backdrop != null && doc.BackdropOrigin != null)
        {
            // 칠판: 열 때의 화면 전체가 결과 이미지의 범위다.
            var o = doc.BackdropOrigin();
            bdOrigin = new SKPoint(MathF.Round(o.X), MathF.Round(o.Y));   // 정수로 맞춰 화면과 1:1
            bounds = SKRect.Create(bdOrigin.X, bdOrigin.Y, doc.Backdrop.Width, doc.Backdrop.Height);
        }
        else
        {
            // 바탕 이미지(클립보드로 시작한 문서는 그 그림)가 결과의 크기를 정한다.
            var image = doc.Background != null && !doc.BaseLayer.Visible ? null : doc.Frame;
            bounds = image;

            foreach (var item in doc.Items)
            {
                if (item.Layer is { Visible: false }) continue;
                var b = item.Bounds();
                // 영역 상자는 여유를 두고 잡으므로, 그림이 바탕 밖으로 나가지 않으면 결과를 넓히지 않는다 (자른 크기 그대로 나가게).
                if (image is { } bg && (bg.Contains(b) || !InkSides(item, bg).Outside)) b = SKRect.Intersect(b, bg);
                else b.Inflate(ExportMargin, ExportMargin);   // 그림이 결과의 가장자리를 정할 때는 딱 맞추지 않고 여백을 둔다
                bounds = bounds == null ? b : SKRect.Union(bounds.Value, b);
            }
        }

        // 설정이 켜져 있으면 범위 격자와 바깥 띠까지 결과 이미지에 담는다 (직접 자른 영역·칠판은 그 범위를 그대로 쓴다).
        if (GridOptions.ExportBands && doc.Clip == null && !doc.Chalkboard)
        {
            var (bw0, bh0) = RangeBand();
            foreach (var layer in doc.Layers)
            {
                if (!layer.IsGrid || !layer.Visible || layer.Style != 1 || layer.Range is not { } range) continue;   // 바깥 띠가 있는 것은 행열뿐
                var half = layer.LineWidth / 2;   // 바깥 줄의 바깥쪽 절반까지
                var g = new SKRect(layer.OriginX + range.Left - bw0, layer.OriginY + range.Top - bh0, layer.OriginX + range.Right + half, layer.OriginY + range.Bottom + half);
                bounds = bounds == null ? g : SKRect.Union(bounds.Value, g);
            }
        }

        if (bounds == null) return null;

        var r = bounds.Value;
        var left = (int)MathF.Floor(r.Left);
        var top = (int)MathF.Floor(r.Top);
        var w = Math.Max(1, (int)MathF.Ceiling(r.Right) - left);
        var h = Math.Max(1, (int)MathF.Ceiling(r.Bottom) - top);

        // 지나치게 큰 캔버스는 메모리 보호를 위해 축소해서 내보낸다.
        var scale = 1f;
        const long MaxPixels = 100_000_000;
        if ((long)w * h > MaxPixels) scale = MathF.Sqrt((float)MaxPixels / ((long)w * h));
        scale = Math.Min(scale, MaxExportSide / Math.Max(w, h));

        var bw = Math.Max(1, (int)(w * scale));
        var bh = Math.Max(1, (int)(h * scale));
        var bmp = new SKBitmap(new SKImageInfo(bw, bh, SKColorType.Bgra8888, doc.Chalkboard && doc.Backdrop == null ? SKAlphaType.Premul : SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(BackgroundColor(doc));
        canvas.Scale(scale);
        canvas.Translate(-left, -top);
        if (doc.Chalkboard && doc.Backdrop != null && doc.BackdropOrigin != null)
            canvas.DrawImage(doc.Backdrop, bdOrigin.X, bdOrigin.Y);

        DrawDots(canvas, doc, new SKRect(left, top, left + w, top + h), scale);

        using var paint = new SKPaint();
        // 격자 층이 켜져 있으면 복사·저장에도 격자가 나간다 (층 순서대로).
        var exportView = new SKRect(left, top, left + w, top + h);
        DrawContent(canvas, doc, paint, exportView, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear),
            (c, v, l) => DrawGrid(c, v, scale, l.Style, IsDarkBackground(doc), l.Color, l.Range, l.LineWidth));
        return bmp;
    }
}
