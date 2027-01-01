namespace Plappy.Sync;

internal enum SessionStage
{
    /// <summary>Getting this client's own files and actors ready, or waiting for the others.</summary>
    Preparing,

    /// <summary>Everyone is ready: it starts at <see cref="PairSession.StartAt"/>.</summary>
    Playing,

    Ended,
}

/// <summary>Someone the host invited.</summary>
internal sealed class Invited(string uid)
{
    public string Uid { get; } = uid;
    public JoinStage? Answer { get; set; }

    /// <summary>When they were asked, then when they began to look for the file.</summary>
    public long Since { get; set; }

    public Can Can { get; set; }

    /// <summary>The number of the last speed they asked for.</summary>
    public int Asked { get; set; }

    public ToldQueue? Queue { get; set; }

    public bool Posing { get; set; }

    public bool Mute { get; set; }

    public bool Movable { get; set; }
    public int[] AskedMoves { get; } = new int[PairPacket.MaxRoles];

    /// <summary>This clock less theirs, by their fastest packet.</summary>
    public long Offset { get; set; } = long.MaxValue;
    public long SentAt { get; set; } = long.MinValue;
}

/// <summary>
/// One shared animation, from the invitation to its end, as each client keeps it. The host asks, everyone answers when they have their files
/// on, then the host sets the start. Slappy has already checked who is asking and that they may: a packet that arrives here is allowed. The
/// clocks of two machines differ, so a start is read through the smallest difference seen between when a packet was sent and when it came.
/// No game access: the offline tests compile this file.
/// </summary>
internal sealed class PairSession
{
    /// <summary>How long an invitation waits for an answer. Slappy's own prompt is open that long at most.</summary>
    public const int AnswerTime = 45_000;

    /// <summary>How long someone may look for the file: a sync plugin's delay, its upload and their download.</summary>
    public const int FileTime = 120_000;

    /// <summary>From everyone ready to the start, so the start reaches them before it happens.</summary>
    public const int StartDelay = 1500;

    // How much sooner than by this clock someone may start what is next: how far the clocks are apart is only known by how fast packets came.
    private const int Early = 2000;

    private readonly List<Invited> invited = [];
    private long? offset;
    // The host's clock as last told, and the speed asked of the host that isn't answered yet.
    private Pace? told;
    private float? awaited;
    private IReadOnlyList<QueueEntry> own = [];
    private HandSpots? myHands;
    private long hostSentAt = long.MinValue;
    private int carrier;

    private PairSession(string id, bool host, string self, HostPacket packet, long now)
    {
        Id = id;
        Host = host;
        Self = self;
        Packet = packet;
        Begun = now;
    }

    public string Id { get; }

    /// <summary>Whether this client started it.</summary>
    public bool Host { get; }

    /// <summary>This client's uid.</summary>
    public string Self { get; }

    public HostPacket Packet { get; private set; }

    public long Begun { get; }

    public SessionStage Stage { get; private set; }

    /// <summary>The start on this machine's clock (Unix ms) once playing.</summary>
    public long StartAt { get; private set; }

    /// <summary>The slowest speed this animation can go at.</summary>
    public float Slowest { get; set; } = Pace.Slowest;

    /// <summary>The clock everyone goes by once playing, on this machine's time.</summary>
    public Pace Pace { get; private set; }

    /// <summary>For someone who joined: the speed they last asked the host for, with its number.</summary>
    public (float Rate, int Seq)? Ask { get; private set; }

    /// <summary>Why it ended, for the window; empty when it just stopped.</summary>
    public string Ending { get; private set; } = string.Empty;

    public string HostUid => Packet.Roles[0].Uid;

    /// <summary>Everyone in it, by their roles.</summary>
    public IReadOnlyList<string> Uids => [.. Packet.Roles.Select(role => role.Uid)];

    public IReadOnlyList<Invited> Invited => invited;

    public PacketRole MyRole => Packet.Roles.First(role => role.Uid == Self);

    /// <summary>Someone looked in their mods and their file isn't there: the host has the sync plugins carry it.</summary>
    public bool SomeoneMissing => Host && Stage == SessionStage.Preparing && invited.Any(person => person.Answer == JoinStage.Missing);

    /// <summary>Retry each missing partner in turn while the sync plugins are still delivering their files.</summary>
    public string? NextCarrier(Func<string, bool> available)
    {
        for (var i = 0; i < invited.Count; i++)
        {
            var next = invited[carrier];
            carrier = (carrier + 1) % invited.Count;
            if (next.Answer == JoinStage.Missing && available(next.Uid))
                return next.Uid;
        }
        return null;
    }

    /// <summary>
    /// Everyone said yes and looked in their own mods; until then the host puts nothing on anyone, since what they found decides whether a
    /// file has to be carried. Always true for someone who joined.
    /// </summary>
    public bool Settled => !Host || invited.TrueForAll(person => person.Answer is JoinStage.Missing or JoinStage.Preparing or JoinStage.Ready);

    /// <summary>
    /// Whose Plappy can't do <paramref name="what"/>; null when everyone's can. The host knows of everyone. For the others it is the host's uid,
    /// who tells for all and not whose it is.
    /// </summary>
    public string? Without(Can what) => Host ? invited.Find(person => !person.Can.HasFlag(what))?.Uid : Packet.Can.HasFlag(what) ? null : HostUid;

    /// <summary>Per-owner revisions belong to this session. Keep a release until everyone has had a chance to see it.</summary>
    public void SetHands(HandSpot? left, HandSpot? right)
    {
        if (Stage != SessionStage.Playing || myHands?.Left == left && myHands?.Right == right)
            return;
        var next = new HandSpots((myHands?.Revision ?? 0) + 1, left, right);
        if (!next.Fits(Packet.Roles.Count))
            return;
        myHands = next;
        if (Host)
            KeepHands(0, next);
    }

    public HandSpots? HandsFor(int role) => Stage != SessionStage.Playing || !Packet.Can.HasFlag(Can.HandContact) ||
        role < 0 || role >= Packet.Roles.Count ? null : Packet.Roles[role].Uid == Self ? myHands : Packet.Hands?[role];

    private void KeepHands(int role, HandSpots next, bool newerSnapshot = false)
    {
        var before = Packet.Hands?[role];
        // A newer host snapshot can restore a fit omitted for space; a real release needs a new owner revision.
        if (before != null && (before.Revision > next.Revision || before.Revision == next.Revision &&
            (before == next || before.Released && !before.Omitted || !next.Released && !(newerSnapshot && before.Omitted))))
            return;
        var hands = Packet.Hands == null ? new HandSpots?[Packet.Roles.Count] : (HandSpots?[])Packet.Hands.Clone();
        hands[role] = next;
        Packet = Packet with { Hands = hands };
    }

    /// <summary>For someone who joined: what they tell the host of the playlist; null for nothing, also while someone's Plappy knows of none.</summary>
    public ToldQueue? OwnQueue => own.Count > 0 && Without(Can.Queue) == null ? new ToldQueue(own.Count, [.. own.Take(ToldQueue.Most)]) : null;

    /// <summary>
    /// What the others have in the playlist. Someone who joined knows of the third only by the host, who doesn't tell how many more those have.
    /// </summary>
    public IReadOnlyList<QueueOf> Others => Host
        ? [.. invited.Where(person => person.Queue != null).Select(person => new QueueOf(person.Uid, person.Queue!.Count, person.Queue.Entries, person.Offset))]
        : Packet.Queue is not { } queue ? []
        : [.. Packet.Roles.Select((role, i) => (role.Uid, Entries: queue.Entries.Where(entry => entry.Role == i).ToList(), Host: i == 0)).Where(role => role.Uid != Self)
            .Select(role => new QueueOf(role.Uid, role.Host ? queue.Count : role.Entries.Count, role.Entries, offset ?? 0)).Where(told => told.Count > 0)];

    /// <summary>Whether this client is in a GPose of its own while the animation goes on.</summary>
    public bool Posing { get; private set; }

    /// <summary>Whether someone in it is in GPose now, as far as they tell.</summary>
    public bool Poses(string uid) => Packet.Roles.Index().Any(role => role.Item.Uid == uid && (Packet.Posing & 1 << role.Index) != 0);

    /// <summary>This client goes into GPose, or comes back.</summary>
    public void Pose(bool posing)
    {
        Posing = posing;
        TellPosing();
    }

    private void TellPosing()
    {
        // The roles are the host's, then those of the invited in their order.
        if (Host && invited.Select(person => person.Posing).Prepend(Posing).Index().Sum(one => one.Item ? 1 << one.Index : 0) is var posing && posing != Packet.Posing)
            Packet = Packet with { Posing = posing };
    }

    /// <summary>Whether this client has the animation's sounds muted.</summary>
    public bool OwnMute { get; private set; }

    /// <summary>Whether someone in it has, which goes for everyone.</summary>
    public bool Muted => OwnMute || Packet.Muted;

    /// <summary>This client's setting.</summary>
    public void Mute(bool mute)
    {
        OwnMute = mute;
        TellMuted();
    }

    private void TellMuted()
    {
        if (Host && (OwnMute || invited.Exists(person => person.Mute)) is var muted && muted != Packet.Muted)
            Packet = Packet with { Muted = muted };
    }

    /// <summary>Whether this client's Simple Heels accepts moves from partners right now.</summary>
    private bool Movable { get; set; }

    /// <summary>The host's number for the last move this client took, also sent with its own spot.</summary>
    private int SeenMove { get; set; }

    // Slappy relays the latest state. Keep the last request for each partner so two quick drags both reach the host.
    private readonly List<SharedMove> moves = [];

    /// <summary>After a request, always report where we actually stayed, even if it was declined and we never moved ourselves.</summary>
    public JoinPacket Answer(JoinStage at, string why, Placement? own, Placement current) => new(Id, at, why)
    {
        Place = own ?? (SeenMove != 0 ? current : null), Can = Can.All, Ask = Ask, Queue = OwnQueue, Posing = Posing, Mute = OwnMute,
        Movable = Movable, SeenMove = SeenMove, Moves = moves, Hands = at == JoinStage.Ready && Without(Can.HandContact) == null ? myHands : null,
    };

    /// <summary>Update availability each tick and take a new request once. Never catch up on moves missed while unavailable.</summary>
    public Placement? TakeMove(bool ready, bool anchorReady = true)
    {
        var was = Movable;
        Movable = ready && Stage == SessionStage.Playing && !Posing && (was || anchorReady);
        if (was != Movable)
            TellMovable();
        var mine = MyRole;
        // A redraw can briefly hide the host while we are still willing to move. Keep the latest request unacknowledged.
        if (mine.Move <= SeenMove || Movable && !anchorReady)
            return null;
        SeenMove = mine.Move;
        return was && Movable && SharedMove.InReach(mine.Place, rounded: true) ? mine.Place : null;
    }

    private void TellMovable()
    {
        if (!Host)
            return;
        var mask = Movable ? 1 : 0;
        for (var i = 0; i < invited.Count; i++)
            if (invited[i].Movable)
                mask |= 1 << (i + 1);
        if (Packet.Movable != mask)
            Packet = Packet with { Movable = mask };
    }

    /// <summary>Ask a partner to take this spot from the host's anchor, directly as host or through the host otherwise.</summary>
    public void MovePartner(int role, Placement place)
    {
        if (Stage != SessionStage.Playing || Posing || !CanMove(role, Self) || !SharedMove.InReach(place))
            return;
        if (Host)
            SendMove(role, place);
        else if (moves.FindIndex(move => move.Role == role) is >= 0 and var index)
            moves[index] = new SharedMove(role, moves[index].Number + 1, place);
        else
            moves.Add(new SharedMove(role, 1, place));
    }

    private bool CanMove(int role, string by) => role >= 0 && role < Packet.Roles.Count && Packet.Roles[role].Uid != by &&
        (Packet.Movable & ~Packet.Posing & 1 << role) != 0;

    private void SendMove(int role, Placement place)
    {
        var roles = Packet.Roles.ToArray();
        roles[role] = roles[role] with { Place = place, Move = roles[role].Move + 1 };
        Packet = Packet with { Roles = roles };
    }

    /// <summary>Goes up when <see cref="Others"/> has changed.</summary>
    public int QueueChanges { get; private set; }

    /// <summary>Whether the host has entries but had no room for a single one: then only the host knows which comes first.</summary>
    public bool QueueHidden => !Host && Packet.Queue is { Count: > 0, Entries.Count: 0 };

    /// <summary>A new session with this client as the host; the first role is theirs.</summary>
    public static PairSession Invite(HostPacket packet, long now)
    {
        var session = new PairSession(packet.Session, true, packet.Roles[0].Uid, packet with { Start = 0, Can = packet.Can & ~Can.All }, now);
        foreach (var role in packet.Roles.Skip(1))
            session.invited.Add(new Invited(role.Uid) { Since = now });
        return session;
    }

    /// <summary>A session someone invited this client to; null when the packet has no role for them or isn't from its host.</summary>
    public static PairSession? Join(HostPacket packet, string from, string self, long now) =>
        packet.Roles[0].Uid != from || from == self || packet.Roles.All(role => role.Uid != self)
            ? null
            : new PairSession(packet.Session, false, self, packet with { Start = 0, Hands = null }, now);

    /// <summary>The host changes what it tells the others before the start (a carrier path).</summary>
    public void Update(Func<HostPacket, HostPacket> change)
    {
        if (Host && Stage == SessionStage.Preparing)
            Packet = change(Packet);
    }

    /// <summary>The height the host's shoes give them now; it changes with what they play and wear.</summary>
    public void Stands(float height)
    {
        if (Host && Stage != SessionStage.Ended && !(Math.Abs(height - (Packet.Height ?? float.NaN)) < .0005f))
            Packet = Packet with { Height = height };
    }

    /// <summary>
    /// Another speed while it plays. The host sets it for everyone. Someone who joined only asks: theirs changes with the host's answer, so that
    /// both stay on one clock.
    /// </summary>
    public void Turn(float rate, long now)
    {
        rate = Math.Max(rate, Slowest);
        if (Stage != SessionStage.Playing || rate == (awaited ?? Pace.Rate))
            return;
        if (Host)
            Set(rate, now);
        else
            (awaited, Ask) = (rate, (rate, (Ask?.Seq ?? 0) + 1));
    }

    private void Set(float rate, long now)
    {
        Pace = Pace.Turn(rate, now);
        Packet = Packet with { Pace = Pace };
    }

    /// <summary>This client's own entries of the playlist, to be told while everyone's Plappy knows of it.</summary>
    public void Queue(IReadOnlyList<QueueEntry> entries)
    {
        own = entries;
        TellQueue();
    }

    /// <summary>
    /// The host tells the first of everyone's when there is a third, who wouldn't hear of them otherwise; else their own. Those that are passed
    /// over go last, or they could leave no room for the one that is next.
    /// </summary>
    private void TellQueue()
    {
        if (!Host)
            return;
        ToldQueue? queue = null;
        if (Without(Can.Queue) == null)
        {
            var uids = Packet.Roles.Select(role => role.Uid).ToList();
            List<QueueEntry> first = [.. QueueOrder.Merge(Self, own, invited.Count > 1 ? Others : []).OrderBy(queued => queued.Entry.Away).Take(ToldQueue.Most).Select(queued => queued.Entry with { Role = uids.IndexOf(queued.Uid) })];
            queue = first.Count > 0 ? new ToldQueue(own.Count, first) : null;
        }
        if (queue != Packet.Queue)
            Packet = Packet with { Queue = queue };
    }

    /// <summary>
    /// What <paramref name="uid"/>, who has just left, starts next: the entry that was next, when it was theirs and due, or the
    /// animation was <paramref name="over"/>. Null when they only left. With the host someone who joined may lose the third, whose turn it was.
    /// </summary>
    public QueueEntry? Next(string uid, bool over, long now) =>
        StartAt != 0 && QueueOrder.Merge(Self, own, Others).FindAll(queued => !queued.Entry.Away) is [var head, ..] && head.Uid != Self && (head.Uid == uid || !Host) && (over || now >= QueueOrder.Due(StartAt, head) - Early)
            ? head.Entry : null;

    /// <summary>Whether an entry is without this client.</summary>
    public bool LeavesOut(QueueEntry entry) => Packet.Roles.Index().Any(role => role.Item.Uid == Self && (entry.Out & 1 << role.Index) != 0);

    /// <summary>A packet from <paramref name="uid"/>, <paramref name="age"/> being this clock at its arrival less theirs at its sending.</summary>
    public void Receive(string uid, object packet, long age, long now)
    {
        if (Stage == SessionStage.Ended)
            return;
        // Slappy relays snapshots. A late one mustn't roll back readiness, placement, speed or the playlist.
        var sentAt = now - age;
        if (!Host && uid == HostUid && packet is HostPacket host && host.Session == Id)
        {
            static (string, string, string, long) Identity(PacketRole role) => (role.Uid, role.Key, role.Hash, role.Size);
            if (sentAt < hostSentAt || !host.Roles.Select(Identity).SequenceEqual(Packet.Roles.Select(Identity)))
                return;
            var newer = sentAt > hostSentAt;
            hostSentAt = sentAt;
            offset = offset is { } known ? Math.Min(known, age) : age;
            var queue = Packet.Queue;
            if (host.Hands is { } hands && hands.Length == Packet.Roles.Count && host.Start != 0 && host.Can.HasFlag(Can.HandContact))
            {
                for (var role = 0; role < hands.Length; role++)
                    if (hands[role] is { } next && next.Fits(hands.Length) && Packet.Roles[role].Uid != Self)
                        KeepHands(role, next, newer);
            }
            else if (!host.Can.HasFlag(Can.HandContact) && Packet.Hands is { } previous)
            {
                for (var role = 0; role < previous.Length; role++)
                    if (previous[role] is { Released: false } held)
                        KeepHands(role, held with { Left = null, Right = null, Omitted = true });
            }
            Packet = Stage == SessionStage.Preparing
                ? host with { Dps = Packet.Dps, Round = Packet.Round, Hands = Packet.Hands }
                : Packet with
                {
                    Height = host.Height, Can = host.Can, Queue = host.Queue, Posing = host.Posing, Muted = host.Muted, Movable = host.Movable,
                    Roles = [.. Packet.Roles.Zip(host.Roles, (role, next) => next.Move < role.Move ? role : role with { Place = next.Place, Move = next.Move })],
                };
            if (Packet.Queue != queue)
                QueueChanges++;
            if (host.Start != 0 && Stage == SessionStage.Preparing)
                Start(Math.Clamp(host.Start + offset.Value, now - 60_000, now + 10_000));
            // Only as it changes: read anew with every packet, the clips would move with each better guess of the other clock.
            if (Stage == SessionStage.Playing && host.Pace is { } pace && pace != told && pace.Since <= sentAt + 10_000 &&
                (told == null || pace.Since >= told.Value.Since))
            {
                (told, awaited) = (pace, null);
                Pace = pace with { Since = Math.Max(StartAt, Math.Min(pace.Since + offset.Value, now + 10_000)) };
            }
        }
        else if (Host && packet is JoinPacket join && join.Session == Id && invited.Find(person => person.Uid == uid) is { } person)
        {
            if (sentAt < person.SentAt)
                return;
            person.SentAt = sentAt;
            person.Can = join.Can;
            var can = Packet.Can & ~Can.All | invited.Aggregate(Can.All, (all, one) => all & one.Can);
            if (can != Packet.Can)
                Packet = Packet with { Can = can };
            if (Stage == SessionStage.Playing && join.Stage == JoinStage.Ready && join.Hands is { Omitted: false } next && next.Fits(Packet.Roles.Count) &&
                can.HasFlag(Can.HandContact) && (!join.Posing || next.Released))
                KeepHands(invited.IndexOf(person) + 1, next);
            person.Offset = Math.Min(person.Offset, age);
            if (person.Queue != join.Queue)
            {
                person.Queue = join.Queue;
                QueueChanges++;
            }
            TellQueue();
            person.Posing = join.Posing;
            TellPosing();
            person.Mute = join.Mute;
            TellMuted();
            person.Movable = join.Movable && !join.Posing && join.Stage == JoinStage.Ready;
            TellMovable();
            if (join.Ask is var (rate, seq) && seq > person.Asked)
            {
                person.Asked = seq;
                // Also at the speed it has: they wait for the answer. Not in the moment before the start, which has to stay the same for everyone.
                if (Stage == SessionStage.Playing && now >= StartAt && Without(Can.Speed) == null)
                    Set(Math.Max(rate, Slowest), now);
            }
            // An answer already on the way when a partner moved them still has the old spot.
            if (join.Place is { } place)
                Packet = Packet with { Roles = [.. Packet.Roles.Select(role => role.Uid == uid && role.Move == join.SeenMove ? role with { Place = place } : role)] };
            foreach (var move in join.Moves)
            {
                if (move.Role < 0 || move.Role >= Packet.Roles.Count || move.Number <= person.AskedMoves[move.Role])
                    continue;
                person.AskedMoves[move.Role] = move.Number;
                if (Stage == SessionStage.Playing && now >= StartAt && person.Answer == JoinStage.Ready && join.Stage == JoinStage.Ready &&
                    !join.Posing && CanMove(move.Role, uid) && SharedMove.InReach(move.Place, rounded: true))
                    SendMove(move.Role, move.Place);
            }
            if (join.Stage == JoinStage.Failed)
                End(join.Why.Length > 0 ? join.Why : "Your partner couldn't load the animation.");
            else if (person.Answer != join.Stage)
            {
                if (person.Answer == null)
                    person.Since = now;
                person.Answer = join.Stage;
            }
        }
    }

    /// <summary>Slappy says <paramref name="uid"/> refused (their permission, or their answer to the prompt).</summary>
    public void Declined(string uid)
    {
        if (Host && invited.Any(person => person.Uid == uid))
            End("Your invitation was declined.");
    }

    /// <summary><paramref name="uid"/> stopped it, went out of reach or offline.</summary>
    public void Gone(string uid)
    {
        if (Stage == SessionStage.Ended)
            return;
        if (Host ? invited.Any(person => person.Uid == uid && person.Answer != null) : uid == HostUid)
            End(Stage == SessionStage.Playing ? string.Empty : "Your partner left.");
    }

    /// <summary>Each tick: the timeouts, and the host's start once everyone, itself included, is ready.</summary>
    public void Tick(bool selfReady, long now)
    {
        if (Stage != SessionStage.Preparing)
            return;
        if (!Host)
        {
            if (now - Begun > AnswerTime + FileTime)
                End("It never started.");
            return;
        }
        if (invited.Any(person => person.Answer == null && now - person.Since > AnswerTime))
            End("No answer. Your partner needs the same version of Plappy, with Slappy running.");
        else if (invited.Any(person => person.Answer is not (null or JoinStage.Ready) && now - person.Since > FileTime))
            End("Your partner didn't get the animation. Without a sync plugin between you, they need the same mod.");
        else if (selfReady && invited.All(person => person.Answer == JoinStage.Ready))
        {
            Packet = Packet with { Start = now + StartDelay };
            Start(Packet.Start);
        }
    }

    public void End(string why)
    {
        if (Stage == SessionStage.Ended)
            return;
        Stage = SessionStage.Ended;
        Ending = why;
    }

    private void Start(long at)
    {
        StartAt = at;
        Pace = Pace.From(at);
        Stage = SessionStage.Playing;
    }
}
