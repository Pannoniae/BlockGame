using BlockGame.main;
using BlockGame.net;
using BlockGame.ui.element;
using BlockGame.util.log;
using Molten;
using Silk.NET.Input;
using Button = BlockGame.ui.element.Button;

namespace BlockGame.ui.menu;

public class ServerEditMenu : Menu {
    public const int ADD = 0;
    public const int EDIT = 1;
    public const int DC = 2;

    private int mode;
    private SavedServer? target;

    private readonly Text title;
    private readonly TextBox nameBox;
    private readonly TextBox address;
    private readonly Button done;

    public ServerEditMenu() {
        title = Text.createText(this, "title", new Vector2I(0, 32), "Add Server");
        title.scale = 2f;
        title.font = Game.gui.guiFontScribe;
        title.horizontalAnchor = HorizontalAnchor.CENTREDCONTENTS;
        title.verticalAnchor = VerticalAnchor.TOP;
        addElement(title);

        nameBox = new TextBox(this, "nameBox") {
            horizontalAnchor = HorizontalAnchor.CENTREDCONTENTS,
            verticalAnchor = VerticalAnchor.CENTREDCONTENTS,
            maxLength = Lan.maxName,
            header = "Name: "
        };
        nameBox.setPosition(new Rectangle(0, -12, 200, 16));
        addElement(nameBox);

        address = new TextBox(this, "address") {
            horizontalAnchor = HorizontalAnchor.CENTREDCONTENTS,
            verticalAnchor = VerticalAnchor.CENTREDCONTENTS,
            maxLength = 64,
            header = "Address: "
        };
        address.tooltip = "host, host:port or [ipv6]:port";
        address.setPosition(new Rectangle(0, 12, 200, 16));
        addElement(address);

        done = new Button(this, "done", false, "Done") {
            horizontalAnchor = HorizontalAnchor.CENTREDCONTENTS,
            verticalAnchor = VerticalAnchor.BOTTOM
        };
        done.setPosition(new Vector2I(0, -24));
        done.clicked += _ => confirm();
        addElement(done);

        var cancel = new Button(this, "cancel", false, "Cancel") {
            horizontalAnchor = HorizontalAnchor.LEFT,
            verticalAnchor = VerticalAnchor.BOTTOM
        };
        cancel.setPosition(new Vector2I(24, -24));
        cancel.clicked += _ => Game.instance.switchTo(MULTIPLAYER_MENU);
        addElement(cancel);
    }

    public void open(int mode, SavedServer? s) {
        this.mode = mode;
        target = s;
        Game.instance.switchTo(this);
    }

    public override void activate() {
        base.activate();

        title.text = mode switch {
            EDIT => "Edit Server",
            DC => "Direct Connect",
            _ => "Add Server"
        };
        done.text = mode == DC ? "Connect" : "Done";
        nameBox.active = mode != DC;

        nameBox.setInput(target?.name ?? "");
        address.setInput(target?.addr ?? (mode == DC ? Settings.instance.lastIP : ""));
        focusedElement = mode == DC ? address : nameBox;
    }

    private void confirm() {
        var addr = address.getInput().Trim();
        if (!MultiplayerMenu.parse(addr, out var host, out var port)) {
            Log.warn($"Bad server address '{addr}'");
            focusedElement = address;
            return;
        }

        var name = nameBox.getInput().Trim();
        switch (mode) {
            case DC:
                Settings.instance.lastIP = addr;
                Settings.instance.save();
                MultiplayerMenu.connect(host, port);
                return;
            case EDIT:
                target!.name = name;
                target.addr = addr;
                break;
            default:
                Settings.instance.servers.Add(new SavedServer(name, addr));
                break;
        }

        Settings.instance.save();
        Game.instance.switchTo(MULTIPLAYER_MENU);
    }

    public override void draw() {
        Game.gui.drawBG(16);
        base.draw();
    }

    public override void onKeyDown(IKeyboard keyboard, Key key, int scancode) {
        base.onKeyDown(keyboard, key, scancode);
        switch (key) {
            case Key.Escape:
                Game.instance.switchTo(MULTIPLAYER_MENU);
                break;
            case Key.Enter:
                confirm();
                break;
            case Key.Tab when nameBox.active:
                focusedElement = focusedElement == nameBox ? address : nameBox;
                break;
        }
    }
}
