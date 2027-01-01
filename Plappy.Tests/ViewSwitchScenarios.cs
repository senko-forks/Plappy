using Plappy.Sync;
using Plappy.Windows;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

/// <summary>Which window is open while something plays, before and after it: the library, the panel, or none.</summary>
internal static class ViewSwitchScenarios
{
    // The frames until the heart covers the library.
    private const int Grows = 3;

    /// <summary>Both windows and the switch between them, a frame at a time.</summary>
    private sealed class Screen : IViewPair
    {
        private readonly ViewSwitch views;
        private int heart;
        // For how many frames a partner's next one is still waited for.
        private int waits;
        private int run;
        private int? partnerRun;

        public Screen(bool open, bool folded = false)
        {
            views = new ViewSwitch(this);
            (LibraryOpen, LibraryFolded) = (open, folded);
            Frame();
        }

        public bool LibraryOpen { get; set; }

        public bool LibraryFolded { get; }

        public bool PanelOpen { get; set; }

        public bool Seen => views.Seen;

        /// <summary>What is on the screen.</summary>
        public string Shown => string.Join('+', new[] { LibraryOpen ? "library" : null, heart > 0 ? "heart" : null, PanelOpen ? "panel" : null }.OfType<string>()) is { Length: > 0 } some ? some : "none";

        private bool Plays { get; set; }

        public void StartHeart() => heart = Grows;

        public void StopHeart() => heart = 0;

        public bool StepHeart() => heart > 0 && --heart == 0;

        /// <summary>How often the library's outline went to the panel.</summary>
        public int Shrunk { get; private set; }

        public void Shrink() => Shrunk++;

        public Screen Frame(int count = 1)
        {
            for (; count > 0; count--)
                views.Frame(Plays || waits-- > 0, partnerRun);
            return this;
        }

        public Screen Start(bool partner = false)
        {
            Plays = true;
            partnerRun = partner ? ++run : null;
            return Frame();
        }

        /// <summary>Started, and the heart is over.</summary>
        public Screen Started() => Start().Frame(Grows);

        public Screen End()
        {
            (Plays, waits, partnerRun) = (false, 0, null);
            return Frame();
        }

        /// <summary>A partner left for the next one, whose invitation comes within <paramref name="frames"/> or not at all.</summary>
        public Screen Switching(int frames = 100)
        {
            (Plays, waits, partnerRun) = (false, frames, null);
            return Frame();
        }

        /// <summary>"Library" in the panel.</summary>
        public Screen Library()
        {
            views.Show(false);
            return Frame();
        }

        /// <summary>"Controls" in the dock.</summary>
        public Screen Controls()
        {
            views.Controls();
            return Frame();
        }

        /// <summary>The small cross in the panel.</summary>
        public Screen Hide()
        {
            views.Hide();
            return Frame();
        }

        /// <summary>The library's own close button.</summary>
        public Screen Close()
        {
            LibraryOpen = false;
            return Frame();
        }

        /// <summary>/plappy, and Slappy's button.</summary>
        public Screen Command()
        {
            views.Toggle();
            return Frame();
        }

        /// <summary>Another animation started from the library while one plays.</summary>
        public Screen Another()
        {
            views.Begin();
            return Frame();
        }
    }

    private static void Shows(string expected, Screen screen, string name) => Same(expected, screen.Shown, name);

    public static void Starts()
    {
        var open = new Screen(true);
        Shows("library", open, "nothing plays yet");
        Shows("library+heart", open.Start(), "the heart grows over the open library");
        Shows("library+heart", open.Frame(), "and the library stays under it");
        Shows("panel", open.Frame(), "then the panel is in its place");
        Shows("panel", open.Frame(100), "and stays");

        var closed = new Screen(false);
        Shows("none", closed.Start(), "with the library closed nothing opens");
        Shows("none", closed.Frame(100), "nor later");
        Check(!closed.Seen, "so a notification is needed");

        Shows("panel", new Screen(true, folded: true).Start(), "a folded library makes way at once, without the heart");
    }

    public static void Taps()
    {
        var screen = new Screen(true).Started();
        Shows("library", screen.Library(), "Library in the panel");
        Shows("library", screen.Frame(100), "stays in the library");
        Same(0, screen.Shrunk, "nothing shrinks at a start, nor on the way to the library");
        Shows("panel", screen.Controls(), "Controls in the dock, without the heart");
        Same(1, screen.Shrunk, "but the library shrinks to the panel");
        Shows("none", screen.Hide(), "the panel's cross");
        Shows("none", screen.Frame(100), "keeps it closed");

        var early = new Screen(true).Start();
        Shows("panel", early.Controls(), "Controls as the heart grows");
        Shows("panel", early.Frame(100), "and the heart is over with it");
    }

    public static void Ends()
    {
        Shows("library", new Screen(true).Started().End(), "the library was open at the start: it is back");
        Shows("library", new Screen(true).Start().End(), "the end as the heart still grows");
        Shows("library", new Screen(true, folded: true).Started().End(), "a folded one is back too");
        Shows("library", new Screen(true).Started().Library().End(), "the library was in front");
        Shows("library", new Screen(true).Started().Hide().End(), "the panel was hidden, the library was open at the start");
        Shows("none", new Screen(false).Started().End(), "no window at the start, none at the end");
        Shows("none", new Screen(false).Started().Command().End(), "only the panel was opened: no library");
        Shows("library", new Screen(false).Started().Command().Library().End(), "the user went to the library");
        Shows("none", new Screen(false).Started().Command().Library().Controls().End(), "and back to the panel, so the panel was last");
        Shows("library", new Screen(false).Started().Command().Library().Another().Frame(Grows).End(), "and started another one there, so it was open at that one's start");
        Shows("library", new Screen(true).Started().End().Frame(100), "nothing changes later");

        NaturalLoops();
    }

    private static void NaturalLoops()
    {
        var loop = new MoveLoop();
        Check(!loop.Show(true, false), "idle and one-shot emotes have no loop");
        loop.Observe((false, 6, 0), playing: true);
        Check(!loop.Show(true, true), "regular playback has its own controls");
        loop.Observe((false, 6, 0), playing: false);
        Check(!loop.Show(true, false), "Stop can leave Plappy's real emote playing");
        loop.Observe(null, playing: false);
        loop.Observe((false, 6, 0), playing: false);
        Check(!loop.Show(false, false), "the overlay is optional");
        Check(loop.Show(true, false), "the same emote started again by hand gets Move");
        var first = loop.Generation;
        loop.Observe((false, 6, 0), playing: true);
        Check(!loop.Show(true, true), "a playlist switch or Plappy play hides a pre-existing loop");
        loop.Observe((false, 6, 0), playing: false);
        Check(loop.Show(true, false) && loop.Generation == first, "return to the same natural loop");
        loop.Dismiss();
        loop.Observe((false, 6, 0), playing: false);
        Check(!loop.Show(true, false), "close stays closed for that loop");
        loop.Observe((true, 2, 0), playing: false);
        Check(loop.Show(true, false) && loop.Generation != first, "a chair pose opens a fresh overlay without a frame of idle");
        loop.Dismiss();
        loop.Observe((true, 2, 1), playing: false);
        Check(loop.Show(true, false), "a new seated pose gets its own controls");
        loop.Dismiss();
        Check(!loop.Show(false, false) && loop.Show(true, false), "turning the option back on reopens a dismissed overlay");
        loop.Observe(null, playing: false);
        Check(!loop.Show(true, false), "standing up closes Move");
    }

    public static void Closed()
    {
        var screen = new Screen(true).Started().Library().Close();
        Shows("none", screen, "the user closes the library with the dock");
        Shows("none", screen.End(), "it doesn't come back at the end");

        screen = new Screen(true).Start().Close();
        Shows("none", screen, "closed as the heart grows");
        Shows("none", screen.Frame(100), "no panel then");
        Shows("none", screen.End(), "and no library at the end");

        screen = new Screen(true).Started().Library().Close().Command();
        Shows("library", screen, "opened again by the command");
        Shows("library", screen.End(), "it stays");
    }

    public static void Command()
    {
        var idle = new Screen(false);
        Shows("library", idle.Command(), "nothing plays: the library opens");
        Shows("none", idle.Command(), "and closes");

        var panel = new Screen(true).Started();
        Shows("none", panel.Command(), "closes the panel");
        Shows("panel", panel.Command(), "and opens it again");
        Shows("library", panel.End(), "the library was open at the start");

        var library = new Screen(true).Started().Library();
        Shows("none", library.Command(), "closes the library");
        Shows("library", library.Command(), "and opens it again, not the panel");

        var hidden = new Screen(true).Started().Hide();
        Shows("panel", hidden.Command(), "brings back the panel that was hidden");

        var invited = new Screen(false).Started();
        Shows("panel", invited.Command(), "no window was shown yet for this animation: the panel");

        var growing = new Screen(true).Start().Command();
        Shows("none", growing, "closes the library as the heart grows");
        Shows("none", growing.Frame(100), "and the panel doesn't come");

        Shows("none", new Screen(true).Started().End().Command(), "after the end it closes the library");
    }

    public static void Again()
    {
        var screen = new Screen(true).Started().Library();
        Shows("library+heart", screen.Another(), "another one from the library with the dock: the heart again");
        Shows("panel", screen.Frame(Grows), "and the panel");
        Shows("library", screen.End(), "one end");

        Shows("panel", screen.Started(), "the next animation goes the same way");
        Shows("library", screen.End(), "and back");
        Shows("none", screen.Close(), "closed between two");
        Shows("none", screen.Started(), "the next one opens nothing");
        Shows("panel", screen.Command(), "what was last counts for one animation only");

        Shows("panel", new Screen(true).Started().Another(), "another one that didn't come from the library leaves the panel");
    }

    /// <summary>A partner switches to theirs: nothing plays until their invitation is there, but it is about to.</summary>
    public static void Partner()
    {
        var closed = new Screen(false).Start(partner: true);
        Shows("panel", closed, "joining a partner animation opens the panel");
        Shows("none", closed.Hide().Frame(100), "dismissing the panel keeps it closed for this animation");
        Shows("none", closed.Switching(), "waiting for the next invitation keeps it closed");
        Shows("panel", closed.Start(partner: true), "the next partner animation opens it again without an idle frame");
        Shows("none", closed.End(), "an automatically opened panel closes when playback ends");

        Shows("library+heart", new Screen(true).Start(partner: true), "a partner animation uses the existing transition from an open library");

        var open = new Screen(true).Started().Switching();
        Shows("panel", open, "the library was open at the start: the panel stays");
        Shows("panel", open.Frame(50), "as long as it takes");
        Shows("panel", open.Start(), "the next one starts, without the heart");
        Shows("panel", open.Frame(100), "and nothing more comes");
        Shows("library", open.End(), "the library is back after the last one");

        var command = new Screen(false).Started().Command().Switching();
        Shows("panel", command.Frame(50), "only the panel was opened: it stays");
        Shows("panel", command.Started(), "also as the next one starts");
        Shows("none", command.End(), "and no library after it");

        var dock = new Screen(true).Started().Library().Switching();
        Shows("library", dock.Start(partner: true), "the library with the dock stays too");

        Shows("library", new Screen(true).Started().Switching().Frame(100), "it never came: the panel closes, and the library is back as after any end");
        var late = new Screen(false).Started().Command().Switching().Frame(100);
        Shows("none", late, "with only the panel opened there is no library to come back");
        Shows("none", late.Started(), "nor does anything open for one that comes later");
        Shows("library", new Screen(true).Started().Switching().End(), "Stop doesn't wait for it");
    }

    /// <summary>The picture job plays all animations in turn, which counts as nothing playing.</summary>
    public static void Pictures()
    {
        var screen = new Screen(true).Frame(100);
        Shows("library", screen, "the panel never opens by itself");
        Shows("none", screen.Command(), "the command closes the library");
        Shows("library", screen.Command(), "and opens it, as always");
        Shows("library", screen.End(), "its end changes nothing");
    }
}
