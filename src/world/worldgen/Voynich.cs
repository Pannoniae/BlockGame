using System.Text;
using BlockGame.util;
using BlockGame.world.block;
using BlockGame.world.block.entity;

namespace BlockGame.world.worldgen;

/**
 * Generates fake voynichese in EVA
 *
 * The real one is weirdly repetitive but time to cheat a bit and make it slightly less so than the OG because we'll fit it on signs and shit
 */
public class Voynich {
    private static readonly string[] starts = ["qok", "qot", "ok", "ot", "ch", "sh", "d", "s", "ckh", "cth", "l", "p"];
    private static readonly string[] mids = ["", "", "e", "ee", "o", "a", "eo", "ch", "ol"];
    private static readonly string[] ends = ["dy", "dy", "y", "aiin", "ain", "ar", "al", "or", "ol", "am"];
    private const string WEIRD = "AEGOPSTZ";

    /** how far the sign can be from spawn */
    private const int RADIUS = 32;

    private const int WORDS = 10;

    /** width of a sign line in font pixels. there's no font on the server, so this has to be a guess (on the safe side) */
    private const int LINE = SignBlockEntity.MAX_TEXT_WIDTH_WORLD * 8;

    private readonly XRandom rand;
    private readonly (string s, string m, string e)[] words = new (string, string, string)[WORDS];

    public Voynich(int seed) {
        rand = new XRandom(seed);
        for (int i = 0; i < WORDS; i++) {
            words[i] = (pick(starts), pick(mids), pick(ends));
        }
    }

    private string pick(string[] a) => a[rand.Next(a.Length)];

    private int last = -1;

    private string getWord() {
        var i = rand.Next(WORDS);
        // the real one does repeat words back to back, but it's only funny if it's rare
        if (i == last && rand.Next(4) != 0) {
            i = (i + 1 + rand.Next(WORDS - 1)) % WORDS;
        }

        last = i;
        var w = words[i];

        // miscopy it a bit, and sometimes the mistake sticks
        if (rand.Next(3) == 0) {
            switch (rand.Next(3)) {
                case 0: w.s = pick(starts); break;
                case 1: w.m = pick(mids); break;
                default: w.e = pick(ends); break;
            }

            if (rand.Next(2) == 0) {
                words[i] = w;
            }
        }

        return w.s + w.m + w.e;
    }

    private string getOdd() {
        if (rand.Next(4) == 0) {
            return WEIRD[rand.Next(WEIRD.Length)].ToString();
        }

        var c = TextColours.VARIANTS[rand.Next(TextColours.VARIANTS.Length)];
        return $"{c}{rand.Next(TextColours.variants(c).Length) + 1}";
    }

    private static int getWidth(string s) => s.Length * 8;

    private string getLine(string ch) {
        var sb = new StringBuilder("&V").Append(ch);
        var w = getWidth(ch);
        while (true) {
            var next = getWord();
            if (w + 6 + getWidth(next) > LINE) {
                return sb.ToString();
            }

            sb.Append(' ').Append(next);
            w += 6 + getWidth(next);
        }
    }

    public string[] getText() {
        // paragraphs start with a big loopy letter
        var name = "ptkf"[rand.Next(4)] + pick(mids) + pick(ends);

        // one word has a letter which doesn't exist anywhere else
        var odd = getOdd() + pick(mids) + pick(ends);
        var where = 1 + rand.Next(2);

        var lines = new string[4];
        lines[0] = getLine(name);
        lines[1] = getLine(where == 1 ? odd : getWord());
        lines[2] = getLine(where == 2 ? odd : getWord());
        // the ending is either signed with the first word, or it's the odd one again, or it just goes on, chances are
        lines[3] = rand.Next(3) switch {
            0 => "&V" + name,
            1 => "&V" + odd + " " + odd,
            _ => getLine(getWord())
        };
        return lines;
    }

    /** put one sign somewhere around the spawn */
    public static void placeSign(World world) {
        var rand = new XRandom(world.seed);
        var sx = (int)Math.Floor(world.spawn.X);
        var sz = (int)Math.Floor(world.spawn.Z);

        for (int i = 0; i < 200; i++) {
            var dx = rand.Next(RADIUS * 2 + 1) - RADIUS;
            var dz = rand.Next(RADIUS * 2 + 1) - RADIUS;
            // not *directly* at spawn
            var d = dx * dx + dz * dz;
            if (d is < 18 or > RADIUS * RADIUS) {
                continue;
            }

            var x = sx + dx;
            var z = sz + dz;
            // 0 is either a hole or it isn't loaded
            var h = world.getHeight(x, z);
            var y = h + 1;
            // no water, no treetops
            if (h == 0 || world.getBlock(x, y, z) != Block.AIR.id || Block.leaves[world.getBlock(x, h, z)]) {
                continue;
            }

            world.setBlockMetadata(x, y, z, ((uint)Block.SIGN.id).setMetadata((byte)rand.Next(16)));

            var text = new Voynich(world.seed).getText();
            var be = new SignBlockEntity();
            for (int l = 0; l < be.lines.Count; l++) {
                be.lines[l] = text[l];
            }

            world.setBlockEntity(x, y, z, be);
            return;
        }
    }
}
