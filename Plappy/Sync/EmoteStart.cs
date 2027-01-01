namespace Plappy.Sync;

/// <summary>A missed real loop gets one retry. A redraw can lose a working native loop and start that wait again.</summary>
internal sealed class EmoteStart
{
    private long? asked;
    private bool done;
    private bool recoveringLoop;

    /// <summary>Whether to ask the game now. Seeing even the lead-in means it took the request.</summary>
    public bool Due(bool loops, bool showing, long now, bool nativeLoop = false, bool redrawn = false)
    {
        if (redrawn && loops)
            (asked, done, recoveringLoop) = (null, false, true);
        done |= showing && (!recoveringLoop || nativeLoop);
        if (done || asked is { } first && now - first <= OnceRound.OwnTime)
            return false;
        done = !loops || asked != null;
        asked = now;
        return true;
    }
}
