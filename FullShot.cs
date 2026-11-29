using System.IO;
using SkiaSharp;

namespace ESCaptureSketch;

/// <summary>모니터 하나를 통째로 찍어 바로 파일로 저장한다 (트레이 메뉴·전역 단축키). 클립보드와 편집창은 건드리지 않는다.</summary>
public static class FullShot
{
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ESCaptureSketch");

    /// <summary>설정의 폴더. 비어 있으면 기본 폴더(사진\ESCaptureSketch).</summary>
    public static string Folder(AppSettings settings) => string.IsNullOrWhiteSpace(settings.FullShotFolder) ? DefaultFolder : settings.FullShotFolder;

    /// <summary>
    /// 찍은 그림을 파일로 쓰고 경로를 돌려준다. 같은 이름이 있으면 번호를 붙이며 덮어쓰지 않는다.
    /// 인코딩이 있어 화면 스레드 밖에서 부른다.
    /// </summary>
    public static string Save(SKImage image, string folder, bool jpg, int jpgQuality)
    {
        Directory.CreateDirectory(folder);
        using var data = jpg ? image.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(jpgQuality, 50, 100)) : image.Encode(SKEncodedImageFormat.Png, 100);
        var stem = $"ESCapture_{DateTime.Now:yyyyMMdd_HHmmss}";
        var ext = jpg ? ".jpg" : ".png";
        for (var i = 1; ; i++)
        {
            var path = Path.Combine(folder, (i == 1 ? stem : $"{stem}_{i}") + ext);
            if (File.Exists(path) && i < 1000) continue;
            var created = false;
            try
            {
                using var file = new FileStream(path, FileMode.CreateNew);
                created = true;
                data.SaveTo(file);
                return path;
            }
            catch
            {
                if (created) try { File.Delete(path); } catch { }   // 쓰다 만 파일은 남기지 않는다
                throw;
            }
        }
    }
}
