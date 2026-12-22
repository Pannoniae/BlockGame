using System.Text;
using BlockGame.world.block;
using FontStashSharp;

namespace BlockGame.util;

/**
 * parses &-codes into coloured text segments.
 * CandyBlock colours ftw!
 *
 * &0-9, a-f = standard 16 colours
 * &g-w = extended 8 colours (g=16, w=23)
 * &r = reset to white
 * &V = voynich (&R is reset)
 */
public static class TextColours {
    /** map &-codes to colour indices */
    private static readonly Dictionary<char, int> map = new() {
        // standard 16 colors (for compatibility;))
        { '0', 2 },  // black
        { '1', 12 }, // dark blue
        { '2', 8 },  // dark green
        { '3', 9 },  // turquoise (dark cyan)
        { '4', 3 },  // dark red
        { '5', 14 }, // purple (dark purple)
        { '6', 5 },  // orange (gold)
        { '7', 1 },  // gray
        { '8', 1 },  // dark gray (use gray)
        { '9', 11 }, // blue
        { 'a', 7 },  // light green
        { 'b', 20 }, // cyan
        { 'c', 4 },  // red
        { 'd', 13 }, // violet (light purple)
        { 'e', 6 },  // yellow
        { 'f', 0 },  // white

        // extended colors (g=16 through w=23)
        { 'g', 16 }, // beige
        { 'h', 17 }, // light orange
        { 'i', 18 }, // neon
        { 'j', 19 }, // apple green
        { 'k', 20 }, // cyan
        { 'l', 21 }, // light purple
        { 'm', 22 }, // dark violet
        { 'n', 23 }, // brown
        { 'o', 15 }, // pink
        { 'p', 10 }, // sky blue

        // aliases
        { 'r', 0 },  // reset (white)
    };

    /** segment of colored text with optional style */
    public record struct ColourSegment(string text, Color color, TextStyle style = TextStyle.None, bool voynich = false, bool code = false);

    /**
     * parse text with &-codes into colored segments.
     * &amp;a turns text green, &amp;c turns it red, etc.
     * &amp;I = italic, &amp;B = bold, &amp;U = underline, &amp;S = strikethrough, &amp;R = reset style
     *
     * raw keeps the codes as their own segments, so you can see what you're typing.
     */
    public static List<ColourSegment> parse(string text, Color def = default, bool raw = false) {
        if (def == default) {
            def = Color.White;
        }

        var segments = new List<ColourSegment>();
        var sb = new StringBuilder();
        var currentColour = def;
        var currentStyle = TextStyle.None;
        var voynich = false;

        for (int i = 0; i < text.Length; i++) {
            if (text[i] == '&' && i + 1 < text.Length) {
                char code = text[i + 1];
                char lowerCode = char.ToLower(code);

                // check for style codes (uppercase)
                if (char.IsUpper(code)) {
                    TextStyle? newStyle = code switch {
                        'I' => TextStyle.Italic,
                        'B' => TextStyle.Bold,
                        'U' => TextStyle.Underline,
                        'S' => TextStyle.Strikethrough,
                        'R' => TextStyle.None, // reset style
                        'V' => currentStyle, // not a style, switches the font
                        _ => null
                    };

                    if (newStyle.HasValue) {
                        // flush current segment
                        if (sb.Length > 0) {
                            segments.Add(createSegment(sb, currentColour, currentStyle, voynich));
                            sb.Clear();
                        }

                        if (raw) {
                            segments.Add(new ColourSegment(text.Substring(i, 2), currentColour, code: true));
                        }

                        currentStyle = newStyle.Value;
                        voynich = code == 'V' || (voynich && code != 'R');
                        i++; // skip the code char
                        continue;
                    }
                }

                // check for color codes (lowercase)
                if (map.TryGetValue(lowerCode, out int colorIdx)) {
                    // flush current segment
                    if (sb.Length > 0) {
                        segments.Add(createSegment(sb, currentColour, currentStyle, voynich));
                        sb.Clear();
                    }

                    // update colour
                    currentColour = lowerCode == 'r' ? def : CandyBlock.colours[colorIdx];

                    if (raw) {
                        segments.Add(new ColourSegment(text.Substring(i, 2), currentColour, code: true));
                    }
                    i++; // skip the code char
                    continue;
                }
            }

            sb.Append(text[i]);
        }

        // flush remaining
        if (sb.Length > 0) {
            segments.Add(createSegment(sb, currentColour, currentStyle, voynich));
        }

        return segments;
    }

    private static ColourSegment createSegment(StringBuilder sb, Color colour, TextStyle style, bool voynich) {
        if (voynich) {
            decode(sb);
        }

        return new ColourSegment(sb.ToString(), colour, style, voynich);
    }

    /**
     * EVA to glyphs. everything which isn't a normal letter lives at U+E000 + something
     */
    private static void decode(StringBuilder sb) {
        // proper EVA capitalises the letters which are joined, so do these before the capitals, longest first
        sb.Replace("cTh", "cth").Replace("cKh", "ckh").Replace("cPh", "cph").Replace("cFh", "cfh").Replace("Sh", "sh");
        sb.Replace("cth", "\uE003").Replace("ckh", "\uE004").Replace("cph", "\uE005").Replace("cfh", "\uE006")
            .Replace("ch", "\uE001").Replace("sh", "\uE002");

        for (int i = 0; i < sb.Length; i++) {
            var c = sb[i];
            if (char.IsAsciiLetterUpper(c)) {
                // there's no uppercase in voynich, so capitals are the weird glyph which looks like that letter
                var n = weird(c);
                c = n != 0 ? (char)(0xE000 + n) : char.ToLowerInvariant(c);
                sb[i] = c;
            }

            // s1, k2... are the odd variants of that letter
            if (char.IsAsciiLetterLower(c) && i + 1 < sb.Length && sb[i + 1] is >= '1' and <= '9') {
                var v = variants(c);
                var d = sb[i + 1] - '1';
                if (d < v.Length) {
                    sb.Remove(i, 2).Insert(i, (char)(0xE000 + v[d]));
                }
            }
            else if (c == '@' && i + 4 < sb.Length && sb[i + 4] == ';' && int.TryParse(sb.ToString(i + 1, 3), out var n) && isWeird(n)) {
                // @139; so you can paste transcriptions. the ones we don't have stay as they are
                sb.Remove(i, 5).Insert(i, (char)(0xE000 + n));
            }
        }
    }

    private static int weird(char c) => c switch {
        'A' => 211,
        'E' => 191,
        'G' => 135,
        'O' => 201,
        'P' => 206,
        'S' => 187,
        'T' => 139,
        'Z' => 192,
        _ => 0
    };

    /** these letters have variants */
    public const string VARIANTS = "tkpfsrydmxaci";

    /** extended EVA numbers */
    public static ReadOnlySpan<byte> variants(char c) => c switch {
        't' => [137, 159, 151, 194],
        'k' => [162, 212, 146, 134, 196],
        'p' => [167, 168, 132, 133, 188, 214, 177, 245, 213],
        // the REALLY fancy ones
        'f' => [171, 199, 156, 184, 130, 148, 155, 198, 183],
        's' => [138, 209, 243, 164],
        'r' => [131, 147, 153, 242],
        'y' => [240, 222, 175, 189, 190],
        'd' => [241],
        'm' => [244],
        'x' => [154, 185, 172],
        'a' => [152, 165, 210],
        'c' => [140, 149],
        'i' => [182, 246, 170, 169],
        _ => []
    };

    private static bool isWeird(int n) {
        if (n is 135 or 139 or 187 or 191 or 192 or 201 or 206 or 211) {
            return true;
        }

        foreach (var c in VARIANTS) {
            foreach (var v in variants(c)) {
                if (v == n) {
                    return true;
                }
            }
        }

        return false;
    }

    /**
     * strip all &-codes from text, leaving plain text
     */
    public static string strip(string text) {
        var sb = new StringBuilder(text.Length);

        for (int i = 0; i < text.Length; i++) {
            if (text[i] == '&' && i + 1 < text.Length) {
                char code = text[i + 1];
                char lowerCode = char.ToLower(code);

                // check for style codes (uppercase)
                if (char.IsUpper(code) && (code is 'I' or 'B' or 'U' or 'S' or 'R' or 'V')) {
                    i++; // skip the code char
                    continue;
                }

                // check for color codes
                if (map.ContainsKey(lowerCode)) {
                    i++; // skip the code char
                    continue;
                }
            }

            sb.Append(text[i]);
        }

        return sb.ToString();
    }
}