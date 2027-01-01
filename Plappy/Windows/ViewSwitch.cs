namespace Plappy.Windows;

/// <summary>The two windows that <see cref="ViewSwitch"/> shows in turns, and the heart that grows between them.</summary>
internal interface IViewPair
{
    bool LibraryOpen { get; set; }

    /// <summary>Whether the library is folded into its header, where nothing can grow over it.</summary>
    bool LibraryFolded { get; }

    bool PanelOpen { get; set; }

    void StartHeart();

    /// <summary>Ends it at once, also when there is none.</summary>
    void StopHeart();

    /// <summary>Goes on by a frame. True in the one frame in which the panel takes the library's place.</summary>
    bool StepHeart();

    /// <summary>The library's outline goes quickly to where the panel is, without a heart.</summary>
    void Shrink();
}

/// <summary>
/// Which of two windows is shown: the library, or the panel of what plays. The panel takes the library's place as an animation starts, and
/// gives it back at the end. A new partner animation opens the panel when both windows are closed.
/// </summary>
internal sealed class ViewSwitch(IViewPair pair)
{
    // Which one was shown last while this animation played, and whether the library comes back after it: it was open at the start, and not closed since.
    private bool panelLast = true, back;
    // Whether the library was open in the last frame and wasn't closed from here since.
    private bool libraryOpen;
    private int? lastPartnerRun;

    /// <summary>Whether an animation plays.</summary>
    public bool Plays { get; private set; }

    /// <summary>Whether one of the windows is there to read something in, also after an end.</summary>
    public bool Seen => pair.LibraryOpen || pair.PanelOpen && back;

    /// <summary>Every frame before the windows are drawn, also while they are closed.</summary>
    public void Frame(bool plays, int? partnerRun = null)
    {
        // Someone who closes the library doesn't want it back, nor the panel if the heart still grows.
        if (libraryOpen && !pair.LibraryOpen)
        {
            back = false;
            pair.StopHeart();
        }
        if (plays != Plays)
        {
            Plays = plays;
            if (plays)
            {
                (panelLast, back) = (true, false);
                Begin();
            }
            else
                End();
        }
        if (plays && partnerRun.HasValue && partnerRun != lastPartnerRun && !pair.LibraryOpen && !pair.PanelOpen)
            Show(true);
        lastPartnerRun = partnerRun;
        if (pair.StepHeart())
            Open(true);
        libraryOpen = pair.LibraryOpen;
    }

    /// <summary>An animation was started from the library: over to the panel, if the library is there to come from.</summary>
    public void Begin()
    {
        if (!pair.LibraryOpen)
            return;
        back = true;
        if (pair.LibraryFolded)
            Show(true);
        else
            pair.StartHeart();
    }

    /// <summary>What the command does: while something plays it closes the window that is open, or opens the one that was last.</summary>
    public void Toggle()
    {
        if (!Plays)
            pair.LibraryOpen = !pair.LibraryOpen;
        else if (pair.LibraryOpen || pair.PanelOpen)
            pair.LibraryOpen = pair.PanelOpen = false;
        else
            Show(panelLast);
    }

    /// <summary>One in the other's place, at once: the panel, or the library.</summary>
    public void Show(bool panel)
    {
        pair.StopHeart();
        Open(panel);
    }

    /// <summary>From the library with the dock back to the panel.</summary>
    public void Controls()
    {
        Show(true);
        pair.Shrink();
    }

    /// <summary>Closes the panel; the animation goes on.</summary>
    public void Hide() => pair.PanelOpen = false;

    private void Open(bool panel) => (pair.PanelOpen, pair.LibraryOpen, libraryOpen, panelLast) = (panel, !panel, !panel, panel);

    private void End()
    {
        // The library with the dock is open already, and stays.
        pair.StopHeart();
        pair.PanelOpen = false;
        if (back)
            pair.LibraryOpen = true;
    }
}
