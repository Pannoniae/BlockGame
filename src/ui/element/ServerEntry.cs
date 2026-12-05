using System.Net;
using System.Numerics;
using BlockGame.main;
using BlockGame.net;
using BlockGame.ui.menu;
using BlockGame.util;
using Silk.NET.Input;

namespace BlockGame.ui.element;

public class ServerEntry : GUIElement {
    public readonly LanServer? lan;
    public readonly SavedServer? saved;

    public bool isSelected;
    public event Action<GUIElement>? selected;

    // saved-server status. ep/resolving/bad get written from the DNS task
    public volatile IPEndPoint? ep;
    public volatile bool resolvingatm;
    public volatile bool isNaughty;
    public bool needPing;
    public bool waiting;
    public bool ok;
    public bool offline;
    public long sentAt;
    public long ping;
    public LanStatus stats;

    private long lastClickTime;
    private const long DOUBLE_CLICK_MS = 500;

    private static readonly Color red = new(255, 85, 85, 255);
    private static readonly Color grey = new(160, 160, 160, 255);
    private static readonly Color green = new(85, 255, 85, 255);
    private static readonly Color yellow = new(255, 255, 85, 255);

    public ServerEntry(Menu menu, string name, LanServer? lan, SavedServer? saved) : base(menu, name) {
        this.lan = lan;
        this.saved = saved;
    }

    public override void draw() {
        var src = pressed ? Button.pressedButton : hovered ? Button.hoveredButton : Button.button;
        Game.gui.draw9PatchUI(GUIbounds.X, GUIbounds.Y, GUIbounds.Width, GUIbounds.Height, src, 4, 4, 4, 4);

        if (isSelected) {
            Game.gui.drawBorderUI(GUIbounds.X, GUIbounds.Y, GUIbounds.Width, GUIbounds.Height, 1, new Color(100, 150, 255, 255));
        }

        var s = GUI.guiScale;
        var off = WorldEntry.textOffset;
        var top = bounds.Y + off.Y * s;
        var x = bounds.X + off.X * s;
        var metaPos = new Vector2(x, bounds.Y + (bounds.Height - 8 * s) - (off.Y + 1) * s);

        string title;
        string meta;
        string right;
        Color rc;

        if (lan != null) {
            title = lan.st.name;
            if (lan.st.version != Constants.netVersion) {
                meta = $"{lan.ep} | version mismatch (server v{lan.st.version}, you v{Constants.netVersion})";
                right = "LAN";
                rc = red;
            }
            else {
                meta = $"{lan.ep} | {lan.st.players}/{lan.st.maxPlayers} players";
                right = "LAN";
                rc = green;
            }
        }
        else {
            title = saved!.name.Length > 0 ? saved.name : saved.addr;
            if (isNaughty) {
                meta = $"{saved.addr} | bad address";
                right = "???";
                rc = red;
            }
            else if (ok && stats.version != Constants.netVersion) {
                meta = $"{stats.name} | version mismatch (server v{stats.version}, you v{Constants.netVersion})";
                right = $"{ping}ms";
                rc = red;
            }
            else if (ok) {
                meta = $"{stats.name} | {stats.players}/{stats.maxPlayers} players";
                right = $"{ping}ms";
                rc = ping < 100 ? green : ping < 250 ? yellow : red;
            }
            else if (offline) {
                meta = $"{saved.addr} | can't reach server";
                right = "offline";
                rc = red;
            }
            else {
                meta = saved.addr;
                right = "...";
                rc = grey;
            }
        }

        Game.gui.drawString(title, new Vector2(x, top));
        Game.gui.drawStringThin(meta, metaPos);

        var rw = Game.gui.measureString(right).X;
        Game.gui.drawString(right, new Vector2(bounds.Right - rw - off.X * s, top), rc);
    }

    public override void click(MouseButton button) {
        if (button != MouseButton.Left) {
            base.click(button);
            return;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (now - lastClickTime < DOUBLE_CLICK_MS && isSelected) {
            doClick();
            lastClickTime = 0;
        }
        else {
            if (!isSelected) {
                isSelected = true;
                selected?.Invoke(this);
            }

            lastClickTime = now;
        }
    }
}
