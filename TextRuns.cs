using System.Globalization;
using System.Text;
using SkiaSharp;

namespace ESCaptureSketch;

/// <summary>
/// 고른 글꼴에 없는 글자(이모티콘·특수 기호 등)는 그 글자를 가진 글꼴로 바꿔 그린다. Skia 는 이 대체를 스스로 하지 않는다.
/// 측정과 그리기가 같은 나눔을 써야 커서·선택 띠·편집 상자가 글자에 맞는다.
/// 글자 조합(shaping)은 하지 않으므로 여러 개를 합친 이모티콘(가족 등)·피부색은 낱개 / 기본 모양으로 보인다.
/// </summary>
internal static class TextRuns
{
    private static readonly Dictionary<int, SKTypeface?> Fallbacks = new();
    private static SKTypeface? _emoji;
    private static SKTypeface? Emoji => _emoji ??= SKTypeface.FromFamilyName("Segoe UI Emoji");

    public static float Measure(string line, SKFont font)
    {
        var width = 0f;
        foreach (var (text, face) in Split(line, font.Typeface))
        {
            if (face == font.Typeface) { width += font.MeasureText(text); continue; }
            using var other = Copy(font, face);
            width += other.MeasureText(text);
        }
        return width;
    }

    public static void Draw(SKCanvas canvas, string line, float x, float y, SKFont font, SKPaint paint)
    {
        foreach (var (text, face) in Split(line, font.Typeface))
        {
            if (face == font.Typeface)
            {
                canvas.DrawText(text, x, y, SKTextAlign.Left, font, paint);
                x += font.MeasureText(text);
                continue;
            }
            using var other = Copy(font, face);
            canvas.DrawText(text, x, y, SKTextAlign.Left, other, paint);   // 색 이모티콘은 글자색과 상관없이 제 색으로 나온다
            x += other.MeasureText(text);
        }
    }

    private static SKFont Copy(SKFont font, SKTypeface face) => new(face, font.Size) { Edging = font.Edging, Embolden = font.Embolden };

    /// <summary>줄을 같은 글꼴로 그릴 토막으로 나눈다. 대부분의 줄은 한 토막이다.</summary>
    private static List<(string Text, SKTypeface Face)> Split(string line, SKTypeface main)
    {
        var runs = new List<(string, SKTypeface)>();
        if (line.Length > 0 && char.IsHighSurrogate(line[^1])) line = line[..^1];   // 반만 남은 글자(커서 앞까지 자른 경우)
        if (line.Length == 0) return runs;
        if (IsPlain(line, main)) { runs.Add((line, main)); return runs; }

        var buffer = new StringBuilder();
        var current = main;
        var elements = StringInfo.GetTextElementEnumerator(line);
        while (elements.MoveNext())
        {
            var (text, face) = Pick(elements.GetTextElement(), main);
            if (text.Length == 0) continue;
            if (face != current && buffer.Length > 0) { runs.Add((buffer.ToString(), current)); buffer.Clear(); }
            current = face;
            buffer.Append(text);
        }
        if (buffer.Length > 0) runs.Add((buffer.ToString(), current));
        return runs;
    }

    private static bool IsPlain(string line, SKTypeface main)
    {
        foreach (var c in line)
        {
            if (c is (char)0x200D or (char)0xFE0F) return false;   // 이음 부호·그림 모양 표시가 있으면 나눠 본다
            if (c >= 0x80) return main.ContainsGlyphs(line);
        }
        return true;
    }

    /// <summary>합친 글자 하나(그래핌)를 그릴 글꼴과, 그릴 때 뺄 이음·선택 부호를 뺀 글자를 정한다.</summary>
    private static (string Text, SKTypeface Face) Pick(string element, SKTypeface main)
    {
        var text = new StringBuilder();
        var first = 0;
        var asEmoji = false;
        var inMain = true;
        foreach (var rune in element.EnumerateRunes())
        {
            var v = rune.Value;
            if (v == 0xFE0F) { asEmoji = true; continue; }                                   // 그림 모양으로 보여 달라는 표시
            if (v is 0x200D or 0x20E3 or (>= 0xFE00 and <= 0xFE0E) or (>= 0xE0020 and <= 0xE007F)) continue;   // 조합 부호: 그리면 네모가 된다
            if (v is >= 0x1F3FB and <= 0x1F3FF && text.Length > 0) continue;                 // 피부색: 기본 색으로
            if (first == 0) first = v;
            if (v >= 0x1F000) asEmoji = true;
            if (!main.ContainsGlyph(v)) inMain = false;
            text.Append(rune.ToString());
        }
        if (first == 0) return ("", main);
        if (asEmoji && Emoji is { } emoji && emoji.ContainsGlyph(first)) return (text.ToString(), emoji);
        if (inMain) return (text.ToString(), main);
        if (!Fallbacks.TryGetValue(first, out var other)) Fallbacks[first] = other = SKFontManager.Default.MatchCharacter(first);
        return (text.ToString(), other ?? main);
    }
}
