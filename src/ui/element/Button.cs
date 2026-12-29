using System.Numerics;
using BlockGame.GL;
using BlockGame.main;
using BlockGame.ui.menu;
using BlockGame.util;
using Molten;

namespace BlockGame.ui.element;

public class Button : GUIElement {
    public bool wide;

    // todo refactor these to automatically calculate coords
    public static Rectangle button = new(0, WIDE_OFFSET + 0, 128, 16);
    public static Rectangle hoveredButton = new(0, WIDE_OFFSET + 16, 128, 16);
    public static Rectangle pressedButton = new(0, WIDE_OFFSET + 16 * 2, 128, 16);

    public const int WIDE_OFFSET = 80;

    public static Rectangle buttonWide = new(0, 0, 192, 16);
    public static Rectangle hoveredButtonWide = new(0, 16, 192, 16);
    public static Rectangle pressedButtonWide = new(0, 16 * 2, 192, 16);

    public bool cycle;

    public bool shadowed = false;

    /** drawn in the top-left corner, scaled to fit inside the border. null = none */
    public BTexture2D? icon;

    /** shrinks the icon by this much on every side, in screen px at guiscale 4 */
    public int iconInset;

    /** sprite border thickness, in gui px */
    private const int BORDER = 3;

    public Vector2I position {
        get => new(GUIbounds.X, GUIbounds.Y);
        set => setPosition(new Rectangle(value.X, value.Y, wide ? 192 : 128, 16));
    }

    public Button(Menu menu, string name, bool wide, string? text = default) : base(menu, name) {
        this.text = text;
        this.wide = wide;
        guiPosition.Width = wide ? 192 : 128;
        guiPosition.Height = 16;
    }

    public void setPosition(Vector2I pos) {
        setPosition(new Rectangle(pos.X, pos.Y, guiPosition.Width, guiPosition.Height));
    }

    public override void draw() {
        Rectangle tex;
        if (wide) {
            tex = hovered ? hoveredButtonWide : buttonWide;
            tex = pressed ? pressedButtonWide : tex;
        }
        else {
            tex = hovered ? hoveredButton : button;
            tex = pressed ? pressedButton : tex;
        }

        if (!cycle || !hovered && !pressed) {
            drawBG(tex, Color.White);
        }
        else {
            // draw cycling button
            var time = (Game.permanentStopwatch.ElapsedMilliseconds % 1600);
            var hue = time / 1600f * 360f;
            var c = Meth.HSL2RGB(hue, 1f, 0.5f);
            c.A = 64 / 255f;
            c.R = c.R * c.A + (1f - c.A);
            c.G = c.G * c.A + (1f - c.A);
            c.B = c.B * c.A + (1f - c.A);
            c.A = 1f;

            drawBG(tex, c.toC());
        }

        if (icon != null) {
            drawIcon(icon);
        }

        var centre = new Vector2(bounds.X + bounds.Width / 2f, bounds.Y + bounds.Height / 2f);

        // shift centre down by 1 gui px
        //centre.Y += (int)(GUI.u2s(1) / 2f);

        if (text != null) {
            if (shadowed) {
                Game.gui.drawStringCentredShadowed(text, centre);
            }
            else {
                Game.gui.drawStringCentred(text, centre);
            }
        }
    }

    private void drawIcon(BTexture2D tex) {
        var b = bounds;
        // 3 screen px of breathing room at guiscale 4
        var o = BORDER * GUI.guiScale + 3 * GUI.guiScale / 4;
        var h = b.Height - o * 2;
        // keep aspect
        var w = h * tex.width / (float)tex.height;
        // nudged right by 5 screen px at guiscale 4
        var x = b.X + o + 5 * GUI.guiScale / 4;
        var i = iconInset * GUI.guiScale / 4f;
        Game.gui.draw(tex, new RectangleF(x + i, b.Y + o + i, w - i * 2, h - i * 2));
    }

    /** narrower than the sprite? draw its left and right ends and drop the (uniform) middle, so the borders stay intact */
    private void drawBG(Rectangle tex, Color c) {
        var b = bounds;
        var w = guiPosition.Width;
        if (w >= tex.Width) {
            Game.gui.draw(Game.gui.guiTexture, new Vector2(b.X, b.Y), source: tex, color: c);
            return;
        }

        var l = w / 2;
        var r = w - l;
        Game.gui.draw(Game.gui.guiTexture, new Vector2(b.X, b.Y),
            source: new Rectangle(tex.X, tex.Y, l, tex.Height), color: c);
        Game.gui.draw(Game.gui.guiTexture, new Vector2(b.X + l * GUI.guiScale, b.Y),
            source: new Rectangle(tex.Right - r, tex.Y, r, tex.Height), color: c);
    }
}