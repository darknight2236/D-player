using System.Text;

namespace DPlayer.Services.Cue;

/// <summary>
/// 外部 .cue 文件字节 → 文本解码器。
/// 探测顺序：BOM (UTF-8 / UTF-16 LE / UTF-16 BE) → 严格 UTF-8 → Shift-JIS (932) 与 GBK (936) 启发式评分 → GBK 兜底。
/// </summary>
public static class CueEncodingDetector
{
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly Encoding StrictShiftJis;
    private static readonly Encoding StrictGbk;
    private static readonly Encoding LossyGbk;

    static CueEncodingDetector()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        StrictShiftJis = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        StrictGbk = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        LossyGbk = Encoding.GetEncoding(936);
    }

    public static string Decode(byte[] bytes)
    {
        if (bytes is null || bytes.Length == 0) return string.Empty;

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        if (TryDecode(StrictUtf8, bytes, out var utf8Text))
            return utf8Text;

        var sjisOk = TryDecode(StrictShiftJis, bytes, out var sjisText);
        var gbkOk = TryDecode(StrictGbk, bytes, out var gbkText);

        if (sjisOk && !gbkOk) return sjisText;
        if (gbkOk && !sjisOk) return gbkText;
        if (sjisOk && gbkOk)
        {
            var sjisScore = ScoreShiftJis(sjisText, out var kanaHits);
            var gbkScore = ScoreGbk(gbkText);
            return (kanaHits > 0 && sjisScore > gbkScore) ? sjisText : gbkText;
        }

        return LossyGbk.GetString(bytes);
    }

    private static bool TryDecode(Encoding encoding, byte[] bytes, out string text)
    {
        try
        {
            text = encoding.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }

    private static int ScoreShiftJis(string text, out int kanaHits)
    {
        int score = 0;
        kanaHits = 0;
        bool prevHalfWidth = false;

        foreach (var ch in text)
        {
            if (ch is >= '\u3040' and <= '\u309F') // 平假名
            {
                score += 5;
                kanaHits++;
                prevHalfWidth = false;
            }
            else if (ch is >= '\u30A0' and <= '\u30FF') // 全角片假名（含长音符 ー 与中点 ・）
            {
                score += ch == '\u30FC' ? 7 : 5;
                kanaHits++;
                prevHalfWidth = false;
            }
            else if (ch is >= '\uFF61' and <= '\uFF9F') // 半角片假名（GBK 误解为 SJIS 时高发）
            {
                score -= prevHalfWidth ? 10 : 6;
                prevHalfWidth = true;
            }
            else if (IsControlOrPrivateUse(ch))
            {
                score -= 10;
                prevHalfWidth = false;
            }
            else
            {
                if (ch is >= '\u4E00' and <= '\u9FFF')
                    score += 1;
                prevHalfWidth = false;
            }
        }

        return score;
    }

    private static int ScoreGbk(string text)
    {
        int score = 0;
        foreach (var ch in text)
        {
            if (IsControlOrPrivateUse(ch))
                score -= 10;
            else if (ch is >= '\u4E00' and <= '\u9FFF')
                score += 1;
            else if (ch is '，' or '。' or '、' or '《' or '》' or '“' or '”' or '：' or '（' or '）')
                score += 2;
        }

        return score;
    }

    private static bool IsControlOrPrivateUse(char ch)
        => (char.IsControl(ch) && ch is not '\r' and not '\n' and not '\t')
            || ch is >= '\uE000' and <= '\uF8FF';
}
