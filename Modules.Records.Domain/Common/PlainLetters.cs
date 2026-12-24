namespace Modules.Records.Domain.Common;

/// <summary>The letters that Unicode does not take apart into a plain letter and a mark, as they are typed without them: Đinh is Dinh, Weiß is Weiss.</summary>
public static class PlainLetters
{
    /// <summary>The letter's plain form, in its own case; any other character as it is.</summary>
    public static string Of(char letter) => letter switch
    {
        '\u0111' => "d", '\u0110' => "D", '\u0142' => "l", '\u0141' => "L", '\u00f8' => "o", '\u00d8' => "O", '\u0131' => "i",
        '\u00df' => "ss", '\u1e9e' => "SS", '\u00e6' => "ae", '\u00c6' => "AE", '\u0153' => "oe", '\u0152' => "OE", _ => letter.ToString(),
    };
}
