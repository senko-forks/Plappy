using System.Globalization;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Plappy.Library;

namespace Plappy.Sync;

/// <summary>Where a role stands from the host's spot: metres left, up and forward, and degrees turned.</summary>
internal readonly record struct Placement(float Left, float Up, float Forward, float Turn)
{
    public static Placement Of(AnimRole role) => new(role.Left, role.Up, role.Forward, role.Turn);

    /// <summary>A point on someone standing here, as seen from the host's spot.</summary>
    public Vector3 Put(Vector3 at) => Vector3.Transform(at, Quaternion.CreateFromAxisAngle(Vector3.UnitY, Turn * MathF.PI / 180)) + new Vector3(Left, Up, Forward);

    /// <summary>This spot as seen from <paramref name="host"/>'s: roles are set from the first one, but whoever starts stands still.</summary>
    public Placement From(Placement host)
    {
        var away = Vector3.Transform(new Vector3(Left - host.Left, Up - host.Up, Forward - host.Forward), Quaternion.CreateFromAxisAngle(Vector3.UnitY, -host.Turn * MathF.PI / 180));
        return new Placement(away.X, away.Y, away.Z, (Turn - host.Turn) % 360);
    }

    /// <summary><see cref="From"/> undone: a spot seen from <paramref name="host"/>'s, as seen from where theirs is.</summary>
    public Placement On(Placement host)
    {
        var away = Vector3.Transform(new Vector3(Left, Up, Forward), Quaternion.CreateFromAxisAngle(Vector3.UnitY, host.Turn * MathF.PI / 180));
        return new Placement(host.Left + away.X, host.Up + away.Y, host.Forward + away.Z, (Turn + host.Turn) % 360);
    }

    /// <summary>Where someone is from the host, both by their place in the world and the way they face (radians): <see cref="LineUp.Spot"/> undone.</summary>
    public static Placement Between(Vector3 host, float hostYaw, Vector3 at, float yaw)
    {
        var away = Vector3.Transform(at - host, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -hostYaw));
        return new Placement(away.X, away.Y, away.Z, LineUp.Wrap(yaw - hostYaw) * 180 / MathF.PI);
    }
}

/// <summary>
/// One person of a shared animation as the host describes them: who, which timeline, and the file by its SHA1 and size, so each client finds
/// its own copy. <paramref name="Carrier"/> is the game path the host has the file loaded under for the sync plugins, or empty.
/// </summary>
internal sealed record PacketRole(string Uid, string Name, string Key, string Hash, long Size, string Carrier, Placement Place, float Lead)
{
    /// <summary>The host's number for the last move a partner asked of this role. Moving yourself doesn't change it.</summary>
    public int Move { get; init; }
}

/// <summary>What someone's Plappy can do beyond the packets of 1.0.0, told as one number: an older one tells nothing.</summary>
[Flags]
internal enum Can
{
    None = 0,

    /// <summary>Plays an animation at another speed than its own.</summary>
    Speed = 1,

    /// <summary>Knows of the playlist.</summary>
    Queue = 2,

    HandContact = 4,

    All = Speed | Queue | HandContact,
}

/// <summary>
/// What the host tells everyone: the roles, theirs first, and once everybody is ready, when it starts (the host's clock, Unix ms; 0 before).
/// </summary>
internal sealed record HostPacket(string Session, string Name, string Source, long Start, IReadOnlyList<PacketRole> Roles)
{
    /// <summary>The DPS that goes with it, by the places in <see cref="Roles"/>.</summary>
    public IReadOnlyList<DpsLink> Dps { get; init; } = [];

    /// <summary>Milliseconds a round of an emote that plays once takes, when it is played again and again; 0 for a loop, or one that ends.</summary>
    public int Round { get; init; }

    /// <summary>
    /// The height the host's shoes give them. The others are placed from where the host stands, that much higher, and not from where Simple
    /// Heels has the host drawn. Null from a Plappy that doesn't tell it (1.0.0).
    /// </summary>
    public float? Height { get; init; }

    /// <summary>What the host's Plappy can do, each told only once everyone else's can too: the others don't know of each other.</summary>
    public Can Can { get; init; }

    /// <summary>The clock everyone goes by since the speed was changed, on the host's time as <see cref="Start"/> is; null until then.</summary>
    public Pace? Pace { get; init; }

    /// <summary>
    /// How many entries the host has in the playlist, and the first ones of everybody's: among three, only the host hears from the others. Null
    /// without any.
    /// </summary>
    public ToldQueue? Queue { get; init; }

    /// <summary>Who is in a GPose of their own while it plays, and can't take part in another: a bit for each of the <see cref="Roles"/>.</summary>
    public int Posing { get; init; }

    /// <summary>Whether someone in it has the animation's sounds muted, which goes for everyone.</summary>
    public bool Muted { get; init; }

    /// <summary>Who can be moved through their own Simple Heels now, one bit per role.</summary>
    public int Movable { get; init; }
    public HandSpots?[]? Hands { get; init; }
}

internal enum JoinStage
{
    /// <summary>Said yes, and looks for the files in their own mods.</summary>
    Looking,

    /// <summary>Looked, and their own file isn't there: the host has the sync plugins carry it.</summary>
    Missing,

    /// <summary>Has their file, and gets into the pose or onto their spot.</summary>
    Preparing,

    Ready,
    Failed,
}

/// <summary>What someone invited answers the host.</summary>
internal sealed record JoinPacket(string Session, JoinStage Stage, string Why)
{
    /// <summary>Where they put themselves, from the host's spot; null while they stand where the host's packet says.</summary>
    public Placement? Place { get; init; }

    public Can Can { get; init; }

    /// <summary>
    /// The speed they last asked the host for, and how many times they have asked: a state is told again and again, and is one wish only.
    /// Null before the first.
    /// </summary>
    public (float Rate, int Seq)? Ask { get; init; }

    /// <summary>Their part of the playlist; null without one.</summary>
    public ToldQueue? Queue { get; init; }

    /// <summary>Whether they are in a GPose of their own while it plays.</summary>
    public bool Posing { get; init; }

    /// <summary>Whether they have the animation's sounds muted.</summary>
    public bool Mute { get; init; }

    public bool Movable { get; init; }
    public int SeenMove { get; init; }
    public IReadOnlyList<SharedMove> Moves { get; init; } = [];
    public HandSpots? Hands { get; init; }
}

/// <summary>
/// The packets two Plappys exchange through Slappy's relay, as short JSON. Only names, hashes and times: never a file. Everything read is
/// from another player's client, so it is checked before anything uses it. No game access: the offline tests compile this file.
/// </summary>
internal static partial class PairPacket
{
    /// <summary>The most Slappy takes from Plappy in one state.</summary>
    public const int MaxLength = 2000;
    public const int MaxRoles = RoleGuess.MaxRoles;
    public const long MaxFile = 64L * 1024 * 1024;
    // 2: the answers Missing and Preparing (2026-12-23).
    private const int Version = 2;
    public const int MinRound = 300, MaxRound = 600_000;
    // Seconds into an animation, over all its rounds: months.
    private const double MaxAt = 1e7;
    // Unix seconds: some thousand years from now.
    private const long MaxAdded = 100_000_000_000;
    // Letters as they are: escaped, a Japanese name takes six times its length, and three people's don't fit.
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // Ended with \z: $ would let a line break through.
    [GeneratedRegex(@"^((emote|emote_sp)/[a-z0-9_]{1,40}|resident/idle)\z")]
    private static partial Regex SafeKey();

    [GeneratedRegex(@"^[0-9A-F]{40}\z")]
    private static partial Regex Sha1();

    [GeneratedRegex(@"^[0-9a-f]{8}\z")]
    private static partial Regex SessionId();

    [GeneratedRegex(@"^[0-9a-f]{4}\z")]
    private static partial Regex EntryId();

    /// <summary>
    /// Names of signs that are written escaped after all (emoji) are cut shorter when it wouldn't fit. Then the playlist's entries go, from the
    /// back; the first only loses its title and whom it leaves out before that, since everyone goes by when it is due. How many there are
    /// stays.
    /// </summary>
    public static string Write(HostPacket packet)
    {
        var text = Write(packet, 60, 24);
        if (text.Length <= MaxLength)
            return text;
        // Make room for six move numbers even when every letter of the names takes six characters on the wire.
        var (name, part) = packet.Movable != 0 || packet.Roles.Any(role => role.Move != 0) ? (4, 4) : (12, 6);
        text = Write(packet, name, part);
        while (text.Length > MaxLength && packet.Queue is { Entries: [var first, ..] entries } queue)
        {
            packet = packet with { Queue = queue with { Entries = entries.Count > 1 ? [.. entries.SkipLast(1)] : first.Title.Length > 0 ? [first with { Title = string.Empty }] : first.Out != 0 ? [first with { Out = 0 }] : [] } };
            text = Write(packet, name, part);
        }
        if (text.Length > MaxLength && packet.Hands is { } hands)
        {
            // Keep the participants' identifiers and emote data in full. Only shorten cosmetic labels further.
            text = Write(packet, 1, 1);
            if (text.Length <= MaxLength)
                return text;
            var fewer = (HandSpots?[])hands.Clone();
            packet = packet with { Hands = fewer };
            for (var i = fewer.Length - 1; i >= 0 && text.Length > MaxLength; i--)
                if (fewer[i] is { Released: false } held)
                {
                    fewer[i] = held with { Left = null, Right = null, Omitted = true };
                    text = Write(packet, 1, 1);
                }
            // Even the release revisions take a few bytes. The base session still takes priority.
            if (text.Length > MaxLength)
                text = Write(packet with { Hands = null, Can = packet.Can & ~Can.HandContact }, 1, 1);
        }
        return text;
    }

    private static string Write(HostPacket packet, int name, int part)
    {
        var roles = new JsonArray();
        foreach (var role in packet.Roles)
            roles.Add(new JsonArray(role.Uid, Cut(role.Name, part), role.Key, role.Hash, role.Size, role.Carrier, Short(role.Place.Left), Short(role.Place.Up), Short(role.Place.Forward),
                Short(role.Place.Turn), Short(role.Lead)));
        var text = new JsonObject { ["v"] = Version, ["k"] = "h", ["s"] = packet.Session, ["n"] = Cut(packet.Name, name), ["m"] = Cut(packet.Source, name), ["t"] = packet.Start, ["r"] = roles };
        if (packet.Dps.Count > 0)
            text["d"] = new JsonArray([.. packet.Dps.Select(link => new JsonArray(link.Giver, link.Receiver, link.Spot))]);
        if (packet.Round > 0)
            text["l"] = packet.Round;
        if (packet.Height is { } height)
            text["h"] = Short(height);
        if (packet.Can != Can.None)
            text["c"] = (int)packet.Can;
        if (packet.Pace is { } pace)
            text["p"] = new JsonArray(Short(pace.Rate), pace.Since, Math.Round(pace.At, 4));
        if (packet.Queue is { } queue)
            Write(text, queue);
        if (packet.Posing != 0)
            text["g"] = packet.Posing;
        if (packet.Muted)
            text["z"] = 1;
        if (packet.Movable != 0)
            text["b"] = packet.Movable;
        // Keep the eleven fields of a role readable by an older partner.
        if (packet.Roles.Any(role => role.Move != 0))
            text["u"] = new JsonArray([.. packet.Roles.Select(role => (JsonNode)role.Move)]);
        if (packet.Hands != null && packet.Can.HasFlag(Can.HandContact))
            text["f"] = ContactPacket.Write(packet.Hands);
        return text.ToJsonString(Plain);
    }

    // The role counts from -1 down for one that is passed over. Whom they leave out is beside them: a Plappy that doesn't know of it refuses
    // an entry with more in it.
    private static void Write(JsonObject text, ToldQueue queue)
    {
        var entries = queue.Entries.Take(ToldQueue.Most).ToList();
        text["q"] = new JsonArray([queue.Count, .. entries.Select(entry =>
            new JsonArray(entry.Id, Cut(entry.Title, ToldQueue.TitleLength), entry.Wait, entry.Added, entry.Away ? -1 - entry.Role : entry.Role))]);
        if (entries.Exists(entry => entry.Out != 0))
            text["x"] = new JsonArray([.. entries.Select(entry => (JsonNode)entry.Out)]);
    }

    public static string Write(JoinPacket packet)
    {
        var text = new JsonObject { ["v"] = Version, ["k"] = "j", ["s"] = packet.Session, ["st"] = (int)packet.Stage, ["w"] = Cut(packet.Why, 100) };
        if (packet.Place is { } place)
            text["o"] = new JsonArray(Short(place.Left), Short(place.Up), Short(place.Forward), Short(place.Turn));
        if (packet.Can != Can.None)
            text["c"] = (int)packet.Can;
        if (packet.Ask is var (rate, seq))
            text["p"] = new JsonArray(Short(rate), seq);
        if (packet.Queue is { } queue)
            Write(text, queue);
        if (packet.Posing)
            text["g"] = 1;
        if (packet.Mute)
            text["z"] = 1;
        if (packet.Movable)
            text["b"] = 1;
        if (packet.SeenMove != 0)
            text["a"] = packet.SeenMove;
        if (packet.Moves.Count > 0)
            text["u"] = new JsonArray([.. packet.Moves.Select(move => new JsonArray(move.Role, move.Number, Short(move.Place.Left),
                Short(move.Place.Up), Short(move.Place.Forward), Short(move.Place.Turn)))]);
        if (packet.Hands != null && packet.Can.HasFlag(Can.HandContact))
        {
            text["f"] = ContactPacket.Write([packet.Hands]);
            if (text.ToJsonString(Plain).Length > MaxLength)
            {
                text["w"] = Cut(packet.Why, 1);
                if (packet.Queue is { } queueToShorten)
                {
                    text.Remove("x");
                    Write(text, queueToShorten with { Entries = [] });
                }
            }
        }
        return text.ToJsonString(Plain);
    }

    /// <summary>A <see cref="HostPacket"/> or <see cref="JoinPacket"/>; null for anything that isn't a sound one.</summary>
    public static object? Read(string text)
    {
        if (text.Length is 0 or > MaxLength)
            return null;
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.GetProperty("v").GetInt32() != Version || root.GetProperty("s").GetString() is not { } session || !SessionId().IsMatch(session))
                return null;
            return root.GetProperty("k").GetString() switch
            {
                "h" => Host(root, session),
                "j" => Join(root, session),
                _ => null,
            };
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static JoinPacket? Join(JsonElement root, string session)
    {
        var stage = (JoinStage)root.GetProperty("st").GetInt32();
        Placement? place = null;
        if (root.TryGetProperty("o", out var own) && (own.GetArrayLength() != 4 || (place = Place(own, 0)) == null))
            return null;
        (float, int)? ask = null;
        if (root.TryGetProperty("p", out var asked))
        {
            if (asked.GetArrayLength() != 2 || Rate(asked[0]) is not { } rate)
                return null;
            ask = (rate, asked[1].GetInt32());
        }
        ToldQueue? queue = null;
        if (root.TryGetProperty("q", out var told) && (queue = Queue(root, told, 1)) == null || Mask(root, "g", 1) is not { } posing || Mask(root, "b", 1) is not { } movable)
            return null;
        var seen = root.TryGetProperty("a", out var ack) ? ack.GetInt32() : 0;
        if (seen < 0 || !Enum.IsDefined(stage) || !ContactPacket.Read(root, 1, MaxRoles, out var hands))
            return null;
        List<SharedMove>? moves = null;
        if (root.TryGetProperty("u", out var requests))
        {
            if (requests.GetArrayLength() is < 1 or >= MaxRoles)
                return null;
            moves = [];
            foreach (var request in requests.EnumerateArray())
            {
                if (request.GetArrayLength() != 6 || request[0].GetInt32() is not (>= 0 and < MaxRoles and var role) ||
                    moves.Exists(move => move.Role == role) || request[1].GetInt32() is not (> 0 and var number) ||
                    Place(request, 2) is not { } spot || !SharedMove.InReach(spot, rounded: true))
                    return null;
                moves.Add(new SharedMove(role, number, spot));
            }
        }
        return new JoinPacket(session, stage, Clean(root.GetProperty("w").GetString(), 100))
        {
            Place = place, Can = Able(root), Ask = ask, Queue = queue, Posing = posing != 0, Mute = Muted(root),
            Movable = movable != 0, SeenMove = seen, Moves = moves == null ? Array.Empty<SharedMove>() : moves,
            Hands = hands?[0],
        };
    }

    /// <summary>One bit per role. Null for someone who isn't among them.</summary>
    private static int? Mask(JsonElement root, string key, int roles) => !root.TryGetProperty(key, out var told) ? 0 : told.GetInt32() is var bits && bits > 0 && bits < 1 << roles ? bits : null;

    /// <summary>Someone's part of the playlist; null for one that isn't sound. <paramref name="roles"/>: how many people its entries can be of.</summary>
    private static ToldQueue? Queue(JsonElement root, JsonElement node, int roles)
    {
        if (node.GetArrayLength() is < 1 or > ToldQueue.Most + 1 || node[0].GetInt32() is not (>= 0 and <= ToldQueue.MaxCount))
            return null;
        var entries = new List<QueueEntry>();
        foreach (var told in node.EnumerateArray().Skip(1))
        {
            if (told.GetArrayLength() != 5 || told[0].GetString() is not { } id || !EntryId().IsMatch(id) || told[2].GetInt32() is not (>= 0 and <= ToldQueue.MaxWait) ||
                told[3].GetInt64() is not (>= 0 and <= MaxAdded) || told[4].GetInt32() is var role && (role < -roles || role >= roles))
                return null;
            entries.Add(new QueueEntry(id, Clean(told[1].GetString(), ToldQueue.TitleLength), told[2].GetInt32(), told[3].GetInt64(), role < 0 ? -1 - role : role, role < 0));
        }
        if (root.TryGetProperty("x", out var left))
        {
            if (left.GetArrayLength() != entries.Count)
                return null;
            for (var i = 0; i < entries.Count; i++)
                if (left[i].GetInt32() is >= 0 and < 1 << MaxRoles and var without)
                    entries[i] = entries[i] with { Out = without };
                else
                    return null;
        }
        return entries.Count(entry => entry.Role == 0) <= node[0].GetInt32() ? new ToldQueue(node[0].GetInt32(), entries) : null;
    }

    private static bool Muted(JsonElement root) => root.TryGetProperty("z", out var told) && told.GetInt32() == 1;

    private static Can Able(JsonElement root) => root.TryGetProperty("c", out var can) ? (Can)can.GetInt32() : Can.None;

    /// <summary>A speed; null for one nobody can set.</summary>
    private static float? Rate(JsonElement node) => node.GetSingle() is >= Pace.Slowest and <= Pace.Fastest and var rate ? rate : null;

    /// <summary>Four numbers of a list from <paramref name="first"/> on; null when nobody can stand there.</summary>
    private static Placement? Place(JsonElement node, int first)
    {
        var place = new Placement(node[first].GetSingle(), node[first + 1].GetSingle(), node[first + 2].GetSingle(), node[first + 3].GetSingle());
        return Within(place.Left, 5) && Within(place.Up, 5) && Within(place.Forward, 5) && Within(place.Turn, 360) ? place : null;
    }

    private static HostPacket? Host(JsonElement root, string session)
    {
        var list = root.GetProperty("r");
        if (list.GetArrayLength() is < 2 or > MaxRoles)
            return null;
        var roles = new List<PacketRole>();
        foreach (var node in list.EnumerateArray())
        {
            if (node.GetArrayLength() != 11 || node[0].GetString() is not { Length: > 0 and <= 128 } uid || node[2].GetString() is not { } key || !SafeKey().IsMatch(key) ||
                node[3].GetString() is not { } hash || !Sha1().IsMatch(hash) || node[4].GetInt64() is not (> 0 and <= MaxFile) || node[5].GetString() is not { } carrier ||
                carrier.Length > 0 && AnimPaths.Parse(carrier) == null)
                return null;
            var lead = node[10].GetSingle();
            if (Place(node, 6) is not { } place || !Within(lead, 60))
                return null;
            roles.Add(new PacketRole(uid, Clean(node[1].GetString(), 24), key, hash, node[4].GetInt64(), carrier, place, lead));
        }
        var dps = new List<DpsLink>();
        if (root.TryGetProperty("d", out var links))
            foreach (var node in links.EnumerateArray())
            {
                if (dps.Count == DpsLink.Most || node.GetArrayLength() != 3 || new DpsLink(node[0].GetInt32(), node[1].GetInt32(), node[2].GetInt32()) is not { } link || !link.Fits(roles.Count))
                    return null;
                dps.Add(link);
            }
        var round = root.TryGetProperty("l", out var length) ? length.GetInt32() : 0;
        if (round != 0 && round is < MinRound or > MaxRound)
            return null;
        float? height = root.TryGetProperty("h", out var shoes) ? shoes.GetSingle() : null;
        if (height is { } raised && !Within(raised, 5))
            return null;
        Pace? pace = null;
        if (root.TryGetProperty("p", out var paced))
        {
            if (paced.GetArrayLength() != 3 || Rate(paced[0]) is not { } rate || !(Math.Abs(paced[2].GetDouble()) <= MaxAt))
                return null;
            pace = new Pace(paced[2].GetDouble(), rate, paced[1].GetInt64());
        }
        ToldQueue? queue = null;
        if (root.TryGetProperty("q", out var told) && (queue = Queue(root, told, roles.Count)) == null ||
            Mask(root, "g", roles.Count) is not { } posing || Mask(root, "b", roles.Count) is not { } movable)
            return null;
        if (root.TryGetProperty("u", out var moves))
        {
            if (moves.GetArrayLength() != roles.Count)
                return null;
            for (var i = 0; i < roles.Count; i++)
            {
                var number = moves[i].GetInt32();
                if (number < 0)
                    return null;
                roles[i] = roles[i] with { Move = number };
            }
        }
        return roles.DistinctBy(role => role.Uid).Count() != roles.Count || !ContactPacket.Read(root, roles.Count, roles.Count, out var hands)
            ? null
            : new HostPacket(session, Clean(root.GetProperty("n").GetString(), 60), Clean(root.GetProperty("m").GetString(), 60), root.GetProperty("t").GetInt64(), roles)
                { Dps = dps, Round = round, Height = height, Can = Able(root), Pace = pace, Queue = queue, Posing = posing, Muted = Muted(root), Movable = movable, Hands = hands };
    }

    public static string NewSession() => Random.Shared.Next().ToString("x8", CultureInfo.InvariantCulture);

    /// <summary>Whether a name a packet told is <paramref name="name"/>, which it may have cut short.</summary>
    public static bool Tells(string told, string name) => told.Length > 0 && Clean(name, 60).StartsWith(told, StringComparison.Ordinal);

    private static bool Within(float value, float limit) => float.IsFinite(value) && Math.Abs(value) <= limit;

    private static double Short(float value) => Math.Round(value, 4);

    // Never half of a character that takes two.
    private static string Cut(string text, int length) => text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];

    // Names from others are shown in the window: no line breaks, control characters or ImGui id marks.
    private static string Clean(string? text, int length) => text == null ? string.Empty : Cut(new string([.. text.Where(c => !char.IsControl(c))]).Replace("##", "# #"), length);
}
