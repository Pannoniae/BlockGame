using System.Numerics;
using BlockGame.main;
using BlockGame.net;
using BlockGame.net.packet;
using BlockGame.ui.screen;
using BlockGame.util;
using BlockGame.util.cmd;
using Silk.NET.Input;

namespace BlockGame.ui.menu;

public class ChatMenu : Menu {
    /// <summary>
    /// max. 24 messages
    /// </summary>
    private readonly XRingBuffer<ChatMessage> messages = new(20);

    private readonly XRingBuffer<ChatMessage> history = new(20);

    public int cursorPos = 0;

    /// <summary>
    /// How far in the history we are
    /// </summary>
    private int historyIndex = -1;

    /// <summary>
    /// Current message to be typed
    /// </summary>
    public string message = "";

    public int tick;

    public override bool isModal() {
        return false;
    }

    public override bool isBlockingInput() {
        return true;
    }

    public override bool pausesWorld() {
        return false;
    }
    
    public XRingBuffer<ChatMessage> getMessages() {
        return messages;
    }
    
    public void addMessage(string msg) {
        messages.PushFront(new ChatMessage(msg, tick));
    }

    public override void onKeyChar(IKeyboard keyboard, char c) {
        if (!char.IsControl(c)) {
            
            // if the message is empty, only one thing to do
            if (message.Length == 0) {
                cursorPos = 0;
            }

            message = message.Insert(cursorPos, c.ToString());
            cursorPos++;
        }
    }

    public override void onKeyDown(IKeyboard keyboard, Key key, int scancode) {
        switch (key) {
            case Key.Escape:
                Game.instance.executeOnMainThread(closeChat);
                break;
            case Key.Enter:
                // if T is pressed but there's a message, don't return
                // wait a frame so the key doesn't immediately get pressed again
                history.PushFront(new ChatMessage(message, tick));
                doChat(message);
                historyIndex = -1;
                cursorPos = 0;
                Game.instance.executeOnMainThread(closeChat);
                break;
            case Key.Backspace when cursorPos > 0:
                message = message.Remove(cursorPos - 1, 1);
                cursorPos--;
                break;
            case Key.Delete when cursorPos < message.Length:
                message = message.Remove(cursorPos, 1);
                break;
            case Key.Up:
                if (historyIndex < history.Count - 1) {
                    historyIndex++;
                    message = history[historyIndex].message;
                    cursorPos = message.Length;
                }
                break;
            case Key.Down:
                if (historyIndex > 0) {
                    historyIndex--;
                    message = history[historyIndex].message;
                    cursorPos = message.Length;
                }
                break;
            case Key.Left when cursorPos > 0:
                cursorPos--;
                break;
            case Key.Right when cursorPos < message.Length:
                cursorPos++;
                break;
            case Key.Home:
                cursorPos = 0;
                break;
            case Key.End:
                cursorPos = message.Length;
                break;
            case Key.C when keyboard.IsKeyPressed(Key.ControlLeft) || keyboard.IsKeyPressed(Key.ControlRight):
                if (!string.IsNullOrEmpty(message)) {
                    keyboard.ClipboardText = message;
                }
                break;
            case Key.V when keyboard.IsKeyPressed(Key.ControlLeft) || keyboard.IsKeyPressed(Key.ControlRight):
                var clipboardText = keyboard.ClipboardText;
                if (!string.IsNullOrEmpty(clipboardText)) {
                    // filter to printable characters only
                    var filtered = new string(clipboardText.Where(c => !char.IsControl(c)).ToArray());
                    if (!string.IsNullOrEmpty(filtered)) {
                        message = message.Insert(cursorPos, filtered);
                        cursorPos += filtered.Length;
                    }
                }
                break;
        }
    }

    private void doChat(string msg) {
        if (string.IsNullOrWhiteSpace(msg)) {
            return;
        }

        var conn = ClientConnection.instance;

        if (msg.StartsWith('/')) {
            var args = msg[1..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (args.Length == 0) {
                return;
            }

            if (Command.find(args[0]) is { side: not CmdSide.SERVER }) {
                Command.execute(Game.player, args);
            }
            else {
                conn?.send(new CommandPacket { command = string.Join(' ', args) }, LiteNetLib.DeliveryMethod.ReliableOrdered);
            }
        }
        else {
            conn?.send(new ChatMessagePacket { message = msg }, LiteNetLib.DeliveryMethod.ReliableOrdered);
        }
    }

    public override void onKeyRepeat(IKeyboard keyboard, Key key, int scancode) {
        switch (key) {
            case Key.Backspace when cursorPos > 0:
                message = message.Remove(cursorPos - 1, 1);
                cursorPos--;
                break;
            case Key.Delete when cursorPos < message.Length:
                message = message.Remove(cursorPos, 1);
                break;
            case Key.Up:
                if (historyIndex < history.Count - 1) {
                    historyIndex++;
                    message = history[historyIndex].message;
                    cursorPos = message.Length;
                }
                break;
            case Key.Down:
                if (historyIndex > 0) {
                    historyIndex--;
                    message = history[historyIndex].message;
                    cursorPos = message.Length;
                }
                break;
            case Key.Left when cursorPos > 0:
                cursorPos--;
                break;
            case Key.Right when cursorPos < message.Length:
                cursorPos++;
                break;
        }
    }

    /** commands don't have formatting */
    private static List<TextColours.ColourSegment> preview(string s) {
        return s.StartsWith('/') ? [new TextColours.ColourSegment(s, Color.White)] : TextColours.parse(s, raw: true);
    }

    public void closeChat() {
        message = "";
        cursorPos = 0;
        Game.instance.lockMouse();
        screen.switchToMenu(((GameScreen)screen).INGAME_MENU);
    }

    public override void draw() {
        base.draw();
        var gui = Game.gui;

        // clamp cursor to valid range
        cursorPos = Math.Clamp(cursorPos, 0, message.Length);

        // calculate available width for text (subtract margins + prompt)
        const float leftMargin = 6;
        const float rightMargin = 6;
        var promptWidth = gui.measureStringUI("> ").X;
        var availableWidth = gui.uiWidth - leftMargin - rightMargin - promptWidth;

        // calculate text up to cursor for scroll offset
        var textBeforeCursor = message[..cursorPos];
        var cursorXOffset = gui.measureSegmentsUI(preview(textBeforeCursor));

        // calculate scroll offset to keep cursor visible
        float scrollOffset = 0;
        if (cursorXOffset > availableWidth) {
            scrollOffset = cursorXOffset - availableWidth + 4;
        }

        // draw background
        gui.drawUI(gui.colourTexture, RectangleF.FromLTRB(4, gui.uiHeight - 16, gui.uiWidth - 4, gui.uiHeight - 4),
            color: new Color(0, 0, 0, 128));

        // draw prompt
        gui.drawStringUI("> ", new Vector2(leftMargin, gui.uiHeight - 14));

        // draw text with clipping
        var textX = leftMargin + promptWidth - scrollOffset;
        var textY = gui.uiHeight - 14;

        // use scissor test to clip overflowing text
        // (1px extra so the cursor fits before the first letter)
        var scissorX = (int)(leftMargin + promptWidth) - 1;
        var scissorY = (int)(gui.uiHeight - 16);
        var scissorW = (int)(gui.uiWidth - leftMargin - rightMargin - promptWidth) + 1;
        var scissorH = 12;
        Game.graphics.mainBatch.End();
        Game.graphics.mainBatch.Begin();

        Game.graphics.scissorUI(scissorX, scissorY, scissorW, scissorH);
        gui.drawSegmentsUI(preview(message), new Vector2(textX, textY));

        // the cursor goes into the gap between the letters, so the text doesn't move around
        if (Game.permanentStopwatch.ElapsedMilliseconds % 1000 < 500) {
            gui.drawUI(gui.colourTexture, new RectangleF(textX + cursorXOffset - 1, textY, 1, 8), color: Color.White);
        }

        // break batch!
        Game.graphics.mainBatch.End();
        Game.graphics.mainBatch.Begin();
        Game.graphics.noScissor();
    }
}

/// <summary>
/// A chat message which contains the contents and when it was sent.
/// </summary>
public record struct ChatMessage(string message, int ticks) {
    public string message = message;
    public int ticks = ticks;
}