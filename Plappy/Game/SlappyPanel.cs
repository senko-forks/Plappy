namespace Plappy.Game;

/// <summary>Someone in the animation, by their object index.</summary>
internal readonly record struct PanelPerson(int Index, string Name, bool You);

/// <summary>A DPS that runs: who gives to whom (object indices), the spot by Slappy's number, and whether you are one of them.</summary>
internal readonly record struct PanelDps(int Giver, int Receiver, int Spot, bool Mine)
{
    /// <summary>What else happens when it is ended, for the user to know before; null for nothing.</summary>
    public string? Note { get; init; }
}

/// <summary>
/// What Slappy &amp; Grabby's DPS does among the people in the animation, and what the user has it do from Plappy's panel. The state is as of
/// the last <see cref="Look"/>. Framework or draw thread only. The offline tests compile this file, with stand-ins for the two it is made from.
/// </summary>
/// <param name="clock">Milliseconds, for the tests; left out, the real time.</param>
internal sealed class SlappyPanel(Director director, SlappyLink slappy, Func<long>? clock = null)
{
    /// <summary>The highest DPS speed Slappy takes.</summary>
    public const float Fastest = 4;
    public const int LeftHand = 3, RightHand = 4;

    // Asking makes lists over there and here.
    private const long Every = 250;

    private long next;
    // Whether one of those that run is the user's to pace.
    private bool yoursRuns;

    /// <summary>Whether a Slappy is loaded that can be told all of this.</summary>
    public bool Available { get; private set; }

    public bool DpsOn { get; private set; }

    /// <summary>Why no DPS can be started or ended now, for the user; null when it can, and when <see cref="Available"/> or <see cref="DpsOn"/> says why.</summary>
    public string? Problem { get; private set; }

    /// <summary>In GPose, and with partners Plappy added, anyone can do it with anyone, and all of it can be ended here. Else one of the two is always you.</summary>
    public bool Posed { get; private set; }

    /// <summary>Who of the animation is here, in the order of its roles.</summary>
    public IReadOnlyList<PanelPerson> People { get; private set; } = [];

    /// <summary>What runs among them.</summary>
    public IReadOnlyList<PanelDps> Running { get; private set; } = [];

    /// <summary>Slappy's DPS speed: 0 to <see cref="Fastest"/>, with 1 as 100 %.</summary>
    public float Speed { get; private set; } = 1;

    /// <summary>Whether <see cref="Speed"/> does anything to the animation now: a DPS runs that you take part in, or in GPose any.</summary>
    public bool Paces => yoursRuns && director.Started && !director.Aside;

    /// <summary>What <see cref="Press"/> can do now: bit 0 climax, 1 cum or squirt, 2 clean up, 3 push out.</summary>
    public int Hearts { get; private set; }

    private long Now => clock?.Invoke() ?? Environment.TickCount64;

    public bool CanSplash => slappy.Loaded && director.Started && !director.Aside;

    /// <summary>Consume even when hidden so an old pulse can't follow us into the next animation.</summary>
    public (float Cum, float Squirt) TakeSplash() => slappy.TakeSplash();

    /// <summary>
    /// Every frame while the state is shown, before it is read; Slappy is asked a few times a second. After a few seconds without, the first
    /// answer has no <see cref="Hearts"/> yet.
    /// </summary>
    public void Look()
    {
        if (Now >= next)
            Read();
    }

    /// <summary>Starts a DPS for the selected people or on oneself, or ends it when it runs. Why not, or null.</summary>
    public string? Toggle(int giver, int receiver, int spot)
    {
        Read();
        if ((!Available ? "Slappy & Grabby is missing or too old." : !DpsOn ? "DPS is off in Slappy & Grabby." : Problem) is { } problem)
            return problem;
        var self = giver == receiver;
        if (Find(giver) is not { } gives || Find(receiver) is not { } receives)
            return self ? "Pick someone in this animation." : "Pick two people of this animation.";
        if (self && spot is not (LeftHand or RightHand))
            return "Self DPS uses the left or right hand.";
        if (!Posed && !gives.You && !receives.You)
            return self ? "Self DPS is only available for your own character here." : "Outside GPose, one of the two has to be you.";
        director.LeaveDps(giver, receiver, spot);
        var runs = Running.Any(dps => (dps.Giver, dps.Receiver, dps.Spot) == (giver, receiver, spot));
        var partner = gives.You ? receiver : giver;
        var why = self && !director.InGPose && gives.You ? runs ? slappy.EndDps(giver, spot, false) : slappy.StartSelfDps(spot)
            : Posed ? runs ? slappy.UnposeDps(giver, receiver, spot) : slappy.PoseByHand(giver, receiver, spot)
            : runs ? slappy.EndDps(partner, spot, receives.You) : slappy.StartDps(partner, spot, receives.You, false);
        // One that begins may have ended another.
        Read();
        return why is { Length: > 0 } ? char.ToUpperInvariant(why[0]) + why[1..] : null;
    }

    public bool OpenDpsSettings() => slappy.OpenDpsSettings();

    /// <summary>Sets Slappy's DPS speed, which everyone in one with you gets too.</summary>
    public void SetSpeed(float speed)
    {
        if (slappy.Loaded && slappy.SetDpsSpeed(speed))
            Speed = Math.Clamp(speed, 0, Fastest);
    }

    /// <summary>
    /// Presses one of Slappy's heart buttons (0 climax, 1 cum or squirt, 2 clean up, 3 push out); whether it did anything. In GPose, and with
    /// partners Plappy added, they are for the two people picked, or for one who is both, the climax for everyone in a DPS; else Slappy knows whom.
    /// </summary>
    public bool Press(int button, int giver, int receiver)
    {
        Read();
        if (!Available || !director.Started || director.Aside)
            return false;
        if (!Posed)
            return slappy.PressHeart(button);
        var (gives, receives) = (Find(giver) != null && giver != receiver, Find(receiver) != null);
        return button switch
        {
            0 => director.OnlyHere ? ClimaxHere() : slappy.GroupClimax(),
            // Both, whatever the first one answers.
            1 => (gives && For(giver, slappy.Climax)) | (receives && For(receiver, slappy.Climax)),
            2 => (gives && For(giver, slappy.CleanUp)) | (receives && For(receiver, slappy.CleanUp)),
            3 => receives && For(receiver, slappy.PushOut),
            _ => false,
        };

        // Outside GPose you have the heart itself.
        bool For(int index, Func<int, bool> theirs) => director.OnlyHere && Find(index) is { You: true } ? slappy.PressHeart(button) : theirs(index);
    }

    /// <summary>Yours brings whoever is in a DPS with you along; without you in one, each partner comes by themselves.</summary>
    private bool ClimaxHere()
    {
        if (YouAreIn)
            return slappy.PressHeart(0);
        var any = false;
        foreach (var index in Running.SelectMany(dps => new[] { dps.Giver, dps.Receiver }).Distinct())
            any |= slappy.Climax(index);
        return any;
    }

    private bool YouAreIn => Running.Any(dps => Find(dps.Giver) is { You: true } || Find(dps.Receiver) is { You: true });

    private void Read()
    {
        next = Now + Every;
        (Available, DpsOn, Posed) = (slappy.Loaded, slappy.DpsOn, director.InGPose && !director.Aside || director.OnlyHere);
        People = [.. director.People.Where(person => person.Index >= 0).OrderBy(person => person.Role).Select(person => new PanelPerson(person.Index, person.Name, person.You))];
        Problem = !Available || !DpsOn ? null
            : !director.Active ? "Play an animation first."
            : !director.Started ? "The animation hasn't started yet."
            : director.Aside ? "Leave GPose first. The animation goes on outside it."
            : People.Count == 0 ? "Nobody is in this animation yet."
            : null;
        if (!Available)
        {
            (Running, Speed, Hearts, yoursRuns) = ([], 1, 0, false);
            return;
        }
        // Slappy's own word for whose it is means who began it; here it is who takes part. It can't end just one that someone else began.
        List<PanelDps> running = Posed ? [.. slappy.PosedPairs().Where(dps => Both(dps.Giver, dps.Receiver)).Select(dps => new PanelDps(dps.Giver, dps.Receiver, dps.Spot, true))]
            : [.. slappy.LivePairs().Where(dps => Both(dps.Giver, dps.Receiver)).Select(dps => Live(Find(dps.Giver)!.Value, Find(dps.Receiver)!.Value, dps.Spot, dps.Mine))];
        // The player's own hands still run live when everyone else is a guest actor.
        if (Posed && director.OnlyHere)
            foreach (var (giver, receiver, spot, _) in slappy.LivePairs())
                if (giver == receiver && Find(giver) is { You: true })
                    running.Add(new PanelDps(giver, receiver, spot, true));
        Running = running;
        yoursRuns = Running.Any(dps => dps.Mine);
        Speed = slappy.DpsSpeed();
        // Asked also when nothing can be pressed: Slappy only works it out for someone who keeps asking.
        var yours = !Posed || director.OnlyHere ? slappy.HeartState() : 0;
        var hearts = Posed ? (director.OnlyHere && YouAreIn ? yours & 1 : Running.Count > 0 ? 1 : 0) | (People.Count > 0 ? 2 | 4 | 8 : 0) : yours;
        Hearts = director.Started && !director.Aside ? hearts : 0;

        static PanelDps Live(PanelPerson giver, PanelPerson receiver, int spot, bool begun) => new(giver.Index, receiver.Index, spot, giver.You || receiver.You)
        {
            Note = begun || giver.Index == receiver.Index ? null : $"{(giver.You ? receiver : giver).Name} started this one. Ending it ends every DPS they started with you, and they can't start another for a few seconds.",
        };
    }

    private bool Both(int giver, int receiver) => Find(giver) != null && Find(receiver) != null;

    private PanelPerson? Find(int index)
    {
        foreach (var person in People)
            if (person.Index == index)
                return person;
        return null;
    }
}
