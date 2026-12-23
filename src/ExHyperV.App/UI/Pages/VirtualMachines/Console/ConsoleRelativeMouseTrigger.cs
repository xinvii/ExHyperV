namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Decides when a hidden guest cursor means a game wants relative mouse input. Windows also hides the
// cursor while the user types and players hide it while idle, but those bring it back as soon as the
// mouse moves; a game keeps it hidden. Times are Environment.TickCount64 values, 0 meaning "never".
internal sealed class ConsoleRelativeMouseTrigger
{
    internal const int ClickWindowMs = 1500;
    internal const int HiddenMoveMs = 300;
    internal const int MoveGapMs = 500;

    private long lastClick, firstHiddenMove, lastHiddenMove;
    private long lastKey; // the keyboard hook may report from another thread

    internal void NoteClick(long now) => lastClick = now;

    internal void NoteKeyDown(long now) => Volatile.Write(ref lastKey, now);

    // Returns true once the cursor has stayed hidden through HiddenMoveMs of continuous movement.
    internal bool NoteHiddenMove(long now)
    {
        if (firstHiddenMove == 0 || now - lastHiddenMove > MoveGapMs) firstHiddenMove = now;
        lastHiddenMove = now;
        return StayedHidden;
    }

    // A click followed by a hidden cursor locks at once, unless a key pressed since then explains it.
    internal bool ShouldLock(long now, bool cursorJustHidden)
        => StayedHidden || cursorJustHidden && lastClick != 0 && now - lastClick < ClickWindowMs && Volatile.Read(ref lastKey) < lastClick;

    internal void ResetMoves() => firstHiddenMove = lastHiddenMove = 0;

    internal void Reset()
    {
        ResetMoves();
        ForgetClick();
    }

    internal void ForgetClick() => lastClick = 0;

    private bool StayedHidden => firstHiddenMove != 0 && lastHiddenMove - firstHiddenMove >= HiddenMoveMs;
}
