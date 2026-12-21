using System.Globalization;
using System.Text;
using FontStashSharp.Interfaces;
using FontStashSharp.Rasterizers.FreeType;

namespace BlockGame.util.font;

/**
 * Every glyph has an ink offset and an advance which have nothing to do with its width, so ink can hang over the neighbours.
 * The voynich gallows look fucking stupid without that.
 */
public sealed class PixFont : IFontSource {
    private const int CELL = 16;

    // same as VGA, so the fallback glyphs sit on the same line
    private const int ASCENT = 12;
    private const int XHEIGHT = 6;
    private const int BELOW = 13;

    private sealed class Glyph {
        public int top;
        public int xo;
        public int adv;
        public int w;
        public int h;
        public byte[] px = [];
    }

    private readonly Dictionary<int, Glyph> glyphs = [];

    public PixFont(byte[] data) {
        var lines = Encoding.UTF8.GetString(data).Split('\n');
        var rows = new List<string>();
        // built at the end, so an accented letter uses the final version of its base
        var later = new Dictionary<int, (int b, int m)>();

        for (int i = 0; i < lines.Length; i++) {
            var p = lines[i].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0) {
                continue;
            }

            switch (p[0]) {
                case "glyph":
                    // rows go on until the first blank line ('#' is ink there, not a comment!)
                    rows.Clear();
                    while (i + 1 < lines.Length && lines[i + 1].Trim().Length > 0) {
                        rows.Add(lines[++i].Trim());
                    }

                    later.Remove(hex(p[1]));
                    glyphs[hex(p[1])] = make(int.Parse(p[2]), int.Parse(p[3]), int.Parse(p[4]), rows);
                    break;
                case "same":
                    // lookalikes (latin A, cyrillic A, greek A...), so you only have to fix them once
                    later[hex(p[1])] = (hex(p[2]), 0);
                    break;
                case "comp":
                    later[hex(p[1])] = (hex(p[2]), hex(p[3]));
                    break;
            }
        }

        foreach (var c in later.Keys) {
            glyphs[c] = get(c);
        }

        Glyph get(int c) {
            if (!later.TryGetValue(c, out var l)) {
                return glyphs[c];
            }

            return l.m == 0 ? get(l.b) : compose(get(l.b), get(l.m));
        }
    }

    private static int hex(string s) => int.Parse(s, NumberStyles.HexNumber);

    private static Glyph make(int top, int xo, int adv, List<string> rows) {
        var g = new Glyph { top = top, xo = xo, adv = adv, h = rows.Count, w = rows.Count > 0 ? rows[0].Length : 0 };
        g.px = new byte[g.w * g.h];
        for (int y = 0; y < g.h; y++) {
            for (int x = 0; x < g.w; x++) {
                g.px[y * g.w + x] = rows[y][x] == '#' ? (byte)255 : (byte)0;
            }
        }

        return g;
    }

    /** slap an accent on a letter. marks are drawn for capitals, so they drop down for lowercase */
    private static Glyph compose(Glyph b, Glyph m) {
        var mtop = m.top + (m.top < BELOW && b.top >= XHEIGHT ? 3 : 0);
        // >> and not /, it has to round down for marks wider than the letter
        var mx = (b.w - m.w) >> 1;

        var x0 = Math.Min(0, mx);
        var y0 = Math.Min(b.top, mtop);
        var g = new Glyph {
            top = y0,
            xo = b.xo + x0,
            adv = b.adv,
            w = Math.Max(b.w, mx + m.w) - x0,
            h = Math.Min(CELL, Math.Max(b.top + b.h, mtop + m.h)) - y0
        };
        g.px = new byte[g.w * g.h];
        blit(g, b, -x0, b.top - y0);
        blit(g, m, mx - x0, mtop - y0);
        return g;
    }

    private static void blit(Glyph dst, Glyph src, int dx, int dy) {
        for (int y = 0; y < src.h && y + dy < dst.h; y++) {
            for (int x = 0; x < src.w; x++) {
                dst.px[(y + dy) * dst.w + x + dx] |= src.px[y * src.w + x];
            }
        }
    }

    public void Dispose() {
    }

    // there's only one size, the renderer scales it up

    public void GetMetricsForSize(float fontSize, out int ascent, out int descent, out int lineHeight) {
        ascent = ASCENT;
        descent = ASCENT - CELL;
        lineHeight = CELL;
    }

    public int? GetGlyphId(int codepoint) => glyphs.ContainsKey(codepoint) ? codepoint : null;

    public void GetGlyphMetrics(int glyphId, float fontSize, out int advance, out int x0, out int y0, out int x1, out int y1) {
        var g = glyphs[glyphId];
        advance = g.adv;
        x0 = g.xo;
        y0 = g.top - ASCENT;
        x1 = x0 + g.w;
        y1 = y0 + g.h;
    }

    public void RasterizeGlyphBitmap(int glyphId, float fontSize, byte[] buffer, int startIndex, int outWidth, int outHeight, int outStride) {
        var g = glyphs[glyphId];
        for (int y = 0; y < outHeight; y++) {
            g.px.AsSpan(y * g.w, outWidth).CopyTo(buffer.AsSpan(startIndex + y * outStride));
        }
    }

    public int GetGlyphKernAdvance(int previousGlyphId, int glyphId, float fontSize) => 0;

    public float CalculateScaleForTextShaper(float fontSize) => 1f;
}

public class PixFontLoader : IFontLoader {
    private readonly FreeTypeLoader ft = new();

    public IFontSource Load(byte[] data) => data.AsSpan().StartsWith("#pixfont"u8) ? new PixFont(data) : ft.Load(data);
}