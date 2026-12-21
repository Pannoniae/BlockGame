using System.Numerics;
using BlockGame.main;
using BlockGame.ui.menu;
using FontStashSharp;
using Molten;

namespace BlockGame.ui.element;

public class Text : GUIElement {

    public bool shadowed = false;
    private string _text = "";

    /** null is the normal UI font. scribe is for the game talking to you, not for buttons and shit */
    public DynamicSpriteFont? font {
        get;
        set {
            field = value;
            updateLayout();
        }
    }

    /** keep it a whole number or the pixels will be wonky!! */
    public float scale {
        get;
        set {
            field = value;
            updateLayout();
        }
    } = 1f;

    public new string text {
        get => _text;
        set {
            _text = value;
            updateLayout();
        }
    }
    
    /** Don't use this constructor directly, use createText instead! */
    private Text(Menu menu, string name, string text) : base(menu, name) {
        _text = text;
        //unscaledSize = true;
        textScaledSize = true;
        updateLayout();
    }
    
    public void updateLayout() {
        if (!string.IsNullOrEmpty(_text)) {
            var textSize = Game.gui.measureStringUI(_text, font);
            // since unscaledSize = true, we need to store the size without guiScale applied
            guiPosition.Width = (int)(textSize.X * scale) * GUI.TEXTSCALE;
            guiPosition.Height = (int)(textSize.Y * scale) * GUI.TEXTSCALE;

            setPosition(guiPosition);

            // we should update the x/y too, since the size changed
        }
    }

    /**
     * <param name="pos">UI pos!</param>
     */
    public static Text createText(Menu menu, string name, Vector2I pos, string text) {
        var bounds = Game.gui.measureStringUI(text) * GUI.TEXTSCALE;
        //Console.Out.WriteLine("Text bounds: " + bounds);
        var guitext = new Text(menu, name, text);
        guitext.setPosition(new Rectangle(pos.X, pos.Y, (int)(bounds.X), (int)(bounds.Y)));
        return guitext;
    }


    public override void draw() {
        
        // draw bounding box for debugging
        //Game.gui.draw(Game.gui.colourTexture, bounds, color: Color.Red);
        
        if (shadowed) {
            Game.gui.drawStringShadowed(_text, new Vector2(bounds.X, bounds.Y), font, scale);
        }
        else {
            Game.gui.drawString(_text, new Vector2(bounds.X, bounds.Y), font, scale);
        }
    }
}