using FontStashSharp;

namespace BlockGame.util.font;

public class FontLoader {
    public TextRenderer renderer;
    public TextRenderer rendererl;
    public TextRenderer3D renderer3D;
    public TextRendererBlockEntity rendererBlockEntity;
    public FontSystem fontSystem;
    /** the quirky one, for flavour (titles, signs) */
    public FontSystem fontSystemScribe;
    public FontSystem fontSystemVoynich;
    /** same as scribe, but it needs its own textures because they're linear */
    public FontSystem fontSystemLinear;

    private const string SCRIBE = "fonts/scribe.pixfont";
    private const string PLAIN = "fonts/plain.pixfont";
    private const string VOYNICH = "fonts/voynich.pixfont";
    private const string VGA = "fonts/BmPlus_IBM_VGA_9x16.otb";

    public FontLoader() {
        var settings = new FontSystemSettings {
            FontLoader = new PixFontLoader(),
            TextureWidth = 256,
            TextureHeight = 256
        };
        renderer = new TextRenderer();
        rendererl = new TextRenderer(linear: true);
        renderer3D = new TextRenderer3D();
        rendererBlockEntity = new TextRendererBlockEntity();

        fontSystem = load(settings, [PLAIN], [VGA]);
        fontSystemScribe = load(settings, [PLAIN, SCRIBE], [VGA]);
        fontSystemVoynich = load(settings, [VOYNICH], [PLAIN, SCRIBE], [VGA]);
        fontSystemLinear = load(settings, [PLAIN, SCRIBE], [VGA]);
    }

    /** the files in one font are glued together, the last one wins. scribe is just the letters which aren't like plain */
    private static FontSystem load(FontSystemSettings settings, params ReadOnlySpan<string[]> fonts) {
        var fs = new FontSystem(settings);
        foreach (var files in fonts) {
            var ms = new MemoryStream();
            foreach (var file in files) {
                using var s = Assets.open(file);
                s.CopyTo(ms);
                if (files.Length > 1) {
                    // the last glyph ends at a blank line
                    ms.Write("\n\n"u8);
                }
            }

            fs.AddFont(ms.ToArray());
        }

        return fs;
    }
}
