using System.IO;
using System.Runtime.InteropServices;

namespace ESCaptureSketch;

/// <summary>캡처 때 내는 "찰칵" 소리와 고속 편집 시작음. exe 에 넣은 음원을 처음 쓸 때 한 번 읽어 둔다.</summary>
public static class ShutterSound
{
    // 재생은 비동기라 끝날 때까지 음원 바이트가 그 자리에 있어야 한다. SoundPlayer 는 관리 메모리를 넘겨서
    // 재생 중에 GC 가 옮기면 소리가 빠지거나 깨질 수 있으므로, 옮겨지지 않는 메모리에 두고 PlaySound 를 직접 부른다.
    private static readonly Dictionary<string, (IntPtr Data, int Length, int Volume)> Sounds = new();

    private const uint SndAsync = 0x0001, SndNoDefault = 0x0002, SndMemory = 0x0004;

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    private static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);

    /// <param name="volume">소리 크기 0~100 (%). 0 이면 내지 않는다.</param>
    public static void Play(int volume) => Play("shutter.wav", volume);

    /// <summary>고속 편집 칠판을 열 때의 시작음. 크기는 찰칵 소리와 같은 설정을 따른다.</summary>
    public static void PlayStart(int volume) => Play("start.wav", volume);

    private static void Play(string name, int volume)
    {
        if (volume <= 0) return;
        try
        {
            // 비동기라 캡처 흐름을 붙잡지 않는다. 앞서 나던 소리는 끊고 새 소리를 낸다.
            if (!PlaySound(Load(name, volume).Data, IntPtr.Zero, SndMemory | SndAsync | SndNoDefault))
                Log.Write("효과음 재생 실패: " + name);
        }
        catch (Exception ex) { Log.Write("효과음 재생 실패: " + ex.Message); }
    }

    /// <summary>개발용: 소리를 내지 않고 만든 음원이 읽히는지만 확인한다.</summary>
    internal static string Check()
    {
        return string.Join(", ", new[] { "shutter.wav", "start.wav" }.Select(name =>
        {
            var s = Load(name, 100);
            var head = new byte[4];
            Marshal.Copy(s.Data, head, 0, 4);
            return $"{name} {s.Length}바이트, 머리 {System.Text.Encoding.ASCII.GetString(head)}";
        }));
    }

    private static (IntPtr Data, int Length, int Volume) Load(string name, int volume)
    {
        volume = Math.Clamp(volume, 1, 100);
        var had = Sounds.TryGetValue(name, out var cached);
        if (had && cached.Volume == volume) return cached;
        // 음원 (THIRD-PARTY-NOTICES.md, exe 안에 넣어 둔다):
        //   shutter.wav = camera_snap1.wav by thecheeseman (freesound.org/s/51360, CC BY 4.0)
        //   start.wav   = Recording Start.mp3 by AbdrTar (freesound.org/s/519985, CC0) 를 WAV 로 변환한 것
        using var resource = typeof(ShutterSound).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("효과음 음원이 없습니다: " + name);
        var copy = new MemoryStream();
        resource.CopyTo(copy);
        var wav = copy.ToArray();
        Attenuate(wav, volume);
        var data = Marshal.AllocHGlobal(wav.Length);
        Marshal.Copy(wav, 0, data, wav.Length);
        if (had)
        {
            PlaySound(IntPtr.Zero, IntPtr.Zero, 0);   // 재생 중인 음원의 메모리를 버리기 전에 멈춘다
            Marshal.FreeHGlobal(cached.Data);
        }
        return Sounds[name] = (data, wav.Length, volume);
    }

    /// <summary>
    /// PlaySound 에는 음량 조절이 없어, 16비트 PCM 음원의 표본값을 줄여 둔다.
    /// 귀에 느끼는 크기에 가깝게 제곱 곡선을 쓴다 (50% = 약 -12dB). 100% 는 원본 그대로.
    /// </summary>
    internal static void Attenuate(byte[] wav, int volume)
    {
        if (volume >= 100) return;
        var gain = volume / 100.0 * (volume / 100.0);
        for (var at = 12; at + 8 <= wav.Length;)
        {
            var size = BitConverter.ToInt32(wav, at + 4);
            if (size < 0) return;
            if (wav[at] == 'd' && wav[at + 1] == 'a' && wav[at + 2] == 't' && wav[at + 3] == 'a')
            {
                var end = (int)Math.Min(wav.Length, at + 8L + size);
                for (var i = at + 8; i + 1 < end; i += 2)
                {
                    var v = (short)Math.Round(BitConverter.ToInt16(wav, i) * gain);
                    wav[i] = (byte)v;
                    wav[i + 1] = (byte)(v >> 8);
                }
                return;
            }
            at += 8 + size + (size & 1);
        }
    }
}
