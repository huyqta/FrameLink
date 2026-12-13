namespace FrameLink.Core.Protocol;

/// <summary>Mã phím remote của Samsung Tizen (gửi qua ms.remote.control).</summary>
public static class SamsungKeys
{
    public const string Power = "KEY_POWER";
    public const string Home = "KEY_HOME";
    public const string Back = "KEY_RETURN";
    public const string Exit = "KEY_EXIT";
    public const string Menu = "KEY_MENU";
    public const string Source = "KEY_SOURCE";
    public const string Up = "KEY_UP";
    public const string Down = "KEY_DOWN";
    public const string Left = "KEY_LEFT";
    public const string Right = "KEY_RIGHT";
    public const string Enter = "KEY_ENTER";
    public const string VolumeUp = "KEY_VOLUP";
    public const string VolumeDown = "KEY_VOLDOWN";
    public const string Mute = "KEY_MUTE";
    public const string ChannelUp = "KEY_CHUP";
    public const string ChannelDown = "KEY_CHDOWN";
    public const string Play = "KEY_PLAY";
    public const string Pause = "KEY_PAUSE";
    public const string PlayPause = "KEY_PLAY_BACK";
    public const string Stop = "KEY_STOP";
    public const string Rewind = "KEY_REWIND";
    public const string FastForward = "KEY_FF";
    public const string Info = "KEY_INFO";
    public const string Guide = "KEY_GUIDE";
    public const string Tools = "KEY_TOOLS";

    public static readonly IReadOnlyList<string> Digits =
        Enumerable.Range(0, 10).Select(i => $"KEY_{i}").ToArray();

    /// <summary>Phím được phép dùng trong macro (để tránh macro gõ bừa).</summary>
    public static bool IsValid(string key) =>
        key.StartsWith("KEY_", StringComparison.Ordinal) && key.Length is > 4 and < 40 &&
        key.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_');
}
