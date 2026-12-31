using System.Text.RegularExpressions;

namespace Plappy.Library;

/// <summary>The files one person needs for their role.</summary>
/// <param name="Key">The timeline that plays on, with its part: <c>emote/s_pose01_loop</c>.</param>
/// <param name="Paps">The role's own PAPs (the loop, and its start when the mod has one) by timeline key, as full paths on disk.</param>
/// <param name="Extra">Sounds, effects and props the mod's timelines use: game path to full path on disk.</param>
/// <param name="Picked">The option the PAP came from, for the details.</param>
internal sealed record RoleFiles(string Key, IReadOnlyDictionary<string, string> Paps, IReadOnlyDictionary<string, string> Extra, string Picked)
{
    public string Main => Paps[Key];
}

/// <summary>
/// Picks a mod's options for whoever plays a role: the ones the user fixed, else what the user's collection has on unless its name is for another
/// body, else the one whose name fits their body and their partner's ("Miqo F with Big M"), else the author's default. No game access: the offline
/// tests compile this file.
/// </summary>
internal static partial class OptionPick
{
    // Over anything a name can score, under what the user fixed.
    private const float ChosenScore = 100;

    [GeneratedRegex(@"[a-z]+|\d+")]
    private static partial Regex Word();

    // The part of a name after these is about the partner: "Miqo F with Big M", "Tall F x Big M".
    [GeneratedRegex(@"\b(with|x|vs|and|hugging)\b(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Partner();

    /// <summary>
    /// The files for <paramref name="role"/> on a body of <paramref name="race"/>; null when the mod has none that body can play.
    /// </summary>
    /// <param name="root">The mod's folder on disk.</param>
    /// <param name="partner">The other person's race, or null when it isn't known.</param>
    /// <param name="current">The options on in the user's collection, by group; null when the mod isn't on there.</param>
    /// <param name="available">When retrying a broken path, only consider present files of the same role, option and timeline.</param>
    public static RoleFiles? Files(ModData mod, string root, AnimRole role, Race race, Race? partner, IReadOnlyDictionary<string, List<string>>? current,
        Func<string, bool>? available = null)
    {
        var keys = role.Keys();
        var picks = mod.Groups.ToDictionary(group => group, group => Fixed(role, group) ?? Current(current, group) ?? group.DefaultPicks());
        // A fixed main takes precedence over every other group. In a compilation hundreds of unrelated options can share its key.
        var fixedMain = mod.Groups.Any(group => group.Kind != GroupKind.Combining && Fixed(role, group) is { Count: > 0 } pinned &&
            group.Options.Any(option => pinned.Contains(option.Name) && HasLoop(option)));
        ModOption? best = null;
        ModGroup? bestGroup = null;
        // With no option on that has the clip, the collection plays the files that are always on: an option left off doesn't go before those.
        var bestScore = current != null && Clips(mod.Default).Any(pap => role.Accepts(pap.Race)) &&
            !mod.Groups.Any(group => Fixed(role, group) == null && Chosen(group).Exists(HasLoop)) ? ChosenScore - 1 : float.NegativeInfinity;
        foreach (var group in mod.Groups)
        {
            var pinned = Fixed(role, group);
            if (fixedMain && pinned == null)
                continue;
            var containers = group.Kind == GroupKind.Combining ? group.Containers : group.Options;
            var active = group.Active(picks[group]).ToList();
            var chosen = Chosen(group);
            foreach (var option in containers)
            {
                // A disabled group can be the other role on this very emote. It is never a fallback for this one.
                if (group.Kind != GroupKind.Combining && pinned != null && !pinned.Contains(option.Name) || !HasLoop(option))
                    continue;
                // A combination has no name to go by: only the one picked counts.
                if (group.Kind == GroupKind.Combining && !active.Contains(option))
                    continue;
                var (score, lost) = Read($"{group.Name} {option.Name}", race, partner);
                var on = chosen.Contains(option);
                if (pinned != null)
                    score += 1000;
                else if (!on && RoleGuess.IsOff(option.Name))
                    score -= 3;
                // A name for another race or sex was picked for somebody else. One for another size may only sound like it ("Normal" speed), so it
                // yields to a name with the right size, not to one without any.
                if (on && !float.IsInfinity(lost))
                    score += lost == 0 ? ChosenScore : lost + .5f;
                else if (on || active.Contains(option))
                    score += on ? .5f : .25f;
                // Of several that are on, the one Penumbra puts over the others.
                if (score > bestScore || on && score == bestScore && best != null &&
                    (group == bestGroup ? option.Priority > best.Priority : group.Priority >= bestGroup!.Priority))
                    (best, bestGroup, bestScore) = (option, group, score);
            }
        }

        var sources = new List<ModOption>();
        if (best != null)
            sources.Add(best);
        sources.Add(mod.Default);
        var ordered = mod.Groups.Select((group, i) => (Group: group, Index: i)).OrderByDescending(row => row.Group.Priority).ThenByDescending(row => row.Index).ToList();
        // The clip that leads in may be in an option of its own. One with a loop too is another version of the role, and its lead-in goes with that.
        var leads = ordered.SelectMany(row => (row.Group == bestGroup ? new[] { best! } : []).Concat(row.Group.Active(picks[row.Group]).Where(option => !HasLoop(option)))).Append(mod.Default).ToList();
        var paps = Paps(sources, leads, keys, race, role, available == null ? null : file => available(Full(root, file)));
        if (paps == null)
            return null;

        var extra = new Dictionary<string, string>(StringComparer.Ordinal);
        var strongest = (best == null ? [] : new[] { best }).Concat(ordered.Where(row => row.Group != bestGroup).SelectMany(row => row.Group.Active(picks[row.Group]))).Append(mod.Default);
        foreach (var option in strongest)
            foreach (var (path, local) in option.Files)
                if (IsExtra(path))
                    extra.TryAdd(path, Full(root, local));
        return new RoleFiles(paps.Value.Key, paps.Value.Files.ToDictionary(pair => pair.Key, pair => Full(root, pair.Value)), extra,
            best == null ? string.Empty : $"{bestGroup!.Name}: {best.Name}");

        bool HasLoop(ModOption option) => Clips(option).Any();

        IEnumerable<PapPath> Clips(ModOption option) => option.Files.Keys.Select(AnimPaths.Parse).OfType<PapPath>().Where(pap => AnimPaths.PlaysOn(pap.Key) && keys.Contains(AnimPaths.Family(pap.Key)));

        List<ModOption> Chosen(ModGroup group) => Current(current, group) is { } mine ? [.. group.Active(mine)] : [];
    }

    /// <summary>
    /// The sounds, effects and props that go with one PAP of a mod: those of the option that has it, then what the author has on by default in
    /// the other groups (a prop is often in a group of its own), then the ones always on.
    /// </summary>
    /// <param name="file">The PAP's full path.</param>
    public static Dictionary<string, string> Extras(ModData mod, string root, string file)
    {
        var extra = new Dictionary<string, string>(StringComparer.Ordinal);
        ModOption? owner = null;
        ModGroup? ownerGroup = null;
        foreach (var group in mod.Groups)
            if ((group.Kind == GroupKind.Combining ? group.Containers : group.Options).FirstOrDefault(option =>
                    option.Files.Any(entry => string.Equals(Full(root, entry.Value), file, StringComparison.OrdinalIgnoreCase))) is { } found)
            {
                (owner, ownerGroup) = (found, group);
                break;
            }
        var others = mod.Groups.Select((group, i) => (Group: group, Index: i)).Where(row => row.Group != ownerGroup)
            .OrderByDescending(row => row.Group.Priority).ThenByDescending(row => row.Index).SelectMany(row => row.Group.Active(row.Group.DefaultPicks()));
        foreach (var option in (owner == null ? [] : new[] { owner }).Concat(others).Append(mod.Default))
            foreach (var (path, local) in option.Files)
                if (IsExtra(path))
                    extra.TryAdd(path, Full(root, local));
        return extra;
    }

    /// <summary>The groups that choose this role's clip, for the editor's pickers.</summary>
    public static List<ModGroup> GroupsOf(ModData mod, string key) =>
        [.. mod.Groups.Where(group => (group.Kind == GroupKind.Combining ? group.Containers : group.Options).Any(option => Plays(option, key)))];

    /// <summary>How well an option's name fits the person and their partner; 0 when it names neither.</summary>
    public static float Score(string name, Race race, Race? partner) => Read(name, race, partner).Score;

    /// <summary><see cref="Score"/>, and how much of it a wrong size cost: 0 when the name is for no other body, infinite when it is for another race or sex.</summary>
    private static (float Score, float Lost) Read(string name, Race race, Race? partner)
    {
        var text = name.ToLowerInvariant();
        var theirs = string.Empty;
        if (Partner().Match(text) is { Success: true } split)
        {
            theirs = split.Groups[2].Value;
            text = text[..split.Index];
        }
        var own = Fit(text, race);
        if (partner == null || theirs.Length == 0)
            return own;
        var other = Fit(theirs, partner);
        return (own.Score + other.Score * .5f, own.Lost + other.Lost * .5f);
    }

    // The words that tell a body: sex, then size.
    private static readonly string[] Female = ["f", "female", "fem", "woman", "girl", "females", "ff"], Male = ["m", "male", "masc", "man", "boy", "males", "mm"],
        Standard = ["standard", "normal", "average"], Tall = ["tall", "talls"], Big = ["big", "large", "huge"], Small = ["lala", "small", "smalls"];

    /// <summary>Whether a word of a name only says whose body it is for.</summary>
    public static bool IsBody(string word) => word.ToLowerInvariant() is var lower &&
        (Female.Contains(lower) || Male.Contains(lower) || Standard.Contains(lower) || Tall.Contains(lower) || Big.Contains(lower) || Small.Contains(lower) ||
            Race.All.Any(race => race.Words.Contains(lower)));

    private static (float Score, float Lost) Fit(string text, Race race)
    {
        var words = Word().Matches(text).Select(match => match.Value).ToHashSet();
        var (score, lost) = (0f, 0f);
        var races = Race.All.Where(each => each.Words.Any(word => word.Length > 2 && words.Contains(word)) || each.Words.Contains("au") && words.Contains("au") && words.Contains("ra")).ToList();
        if (races.Count > 0)
            Add(races.Any(each => each.Words == race.Words || each.Words.SequenceEqual(race.Words)), 6, 6, float.PositiveInfinity);
        var female = words.Overlaps(Female);
        var male = words.Overlaps(Male);
        if (female != male)
            Add(female == race.Female, 1, 4, float.PositiveInfinity);
        var sizes = new HashSet<BodySize>();
        if (words.Overlaps(Standard))
            sizes.Add(BodySize.Standard);
        if (words.Overlaps(Tall))
            sizes.Add(BodySize.Tall);
        if (words.Overlaps(Big))
            sizes.Add(BodySize.Big);
        if (words.Overlaps(Small))
            sizes.Add(BodySize.Small);
        if (sizes.Count > 0 && races.Count == 0)
            Add(sizes.Contains(race.Size), 3, 2, 2);
        return (score, lost);

        void Add(bool fits, float gain, float loss, float cost)
        {
            score += fits ? gain : -loss;
            lost += fits ? 0 : cost;
        }
    }

    private static List<string>? Fixed(AnimRole role, ModGroup group) => role.Options.GetValueOrDefault(group.Name);

    private static List<string>? Current(IReadOnlyDictionary<string, List<string>>? current, ModGroup group) => current?.GetValueOrDefault(group.Name);

    private static bool Plays(ModOption option, string key) =>
        option.Files.Keys.Any(path => AnimPaths.Parse(path) is { } pap && AnimPaths.Family(pap.Key) == key);

    /// <summary>
    /// The role's PAPs in <paramref name="sources"/>, strongest first, as made for the body nearest to <paramref name="race"/>: its own, else
    /// one of its sex and size, else of its sex, else any. The clip's header names the body it was made on, so the game converts the rest.
    /// Among several timelines, the one with the nearest clip.
    /// </summary>
    /// <param name="leads">Where the clip that leads into it may be, strongest first.</param>
    /// <param name="role">Restricts the paths to those of this role, whatever body plays it.</param>
    private static (string Key, Dictionary<string, string> Files)? Paps(List<ModOption> sources, List<ModOption> leads, List<string> keys,
        Race race, AnimRole role, Func<string, bool>? available)
    {
        foreach (var source in sources)
        {
            var all = Clips(source).FindAll(file => AnimPaths.PlaysOn(file.Pap.Key));
            var (key, found) = keys.Select(key => (Key: key, Files: all.FindAll(file => AnimPaths.Family(file.Pap.Key) == key))).Where(each => each.Files.Count > 0)
                .OrderByDescending(each => each.Files.Max(file => Closeness(file.Pap.Race))).FirstOrDefault();
            if (found == null)
                continue;
            // The standing version of an emote before its sitting one.
            var loop = found.Select(file => file.Pap.Key).Distinct()
                .OrderByDescending(each => AnimPaths.BaseKey(each) == key).ThenByDescending(each => each.EndsWith("_loop", StringComparison.Ordinal)).ThenBy(each => each, StringComparer.Ordinal)
                .First();
            if (Nearest(found, loop) is not { } main)
                return null;
            var files = new Dictionary<string, string>(StringComparer.Ordinal) { [loop] = main };
            var start = AnimPaths.BaseKey(loop) + "_start";
            if (leads.Select(option => Nearest(Clips(option), start)).FirstOrDefault(file => file != null) is { } lead)
                files[start] = lead;
            return (loop, files);
        }
        return null;

        List<(PapPath Pap, string Local)> Clips(ModOption option) => [.. option.Files.Select(file => (Pap: AnimPaths.Parse(file.Key), Local: file.Value)).Where(file => file.Pap != null)
            .Select(file => (Pap: file.Pap!.Value, file.Local)).Where(file => role.Accepts(file.Pap.Race))];

        string? Nearest(List<(PapPath Pap, string Local)> found, string wanted) => found.Where(file => file.Pap.Key == wanted)
            .OrderByDescending(file => Closeness(file.Pap.Race)).ThenBy(file => file.Pap.Race, StringComparer.Ordinal)
            .Where(file => available == null || Race.Of(file.Pap.Race) != null && available(file.Local)).Select(file => file.Local).FirstOrDefault();

        int Closeness(string code) => code == race.Code ? 4
            : Race.Of(code) is not { } other ? 0
            : (other.Female == race.Female ? 2 : 0) + (other.Size == race.Size ? 1 : 0);
    }

    /// <summary>
    /// What an animation's timelines may use besides the body clip. Gear, bodies, faces and the people's skeletons stay out: those would change
    /// the look, not the animation.
    /// </summary>
    private static bool IsExtra(string path) => Path.GetExtension(path) switch
    {
        ".tmb" or ".scd" or ".avfx" or ".atex" => true,
        ".mdl" or ".mtrl" or ".tex" => path.StartsWith("vfx/", StringComparison.Ordinal) || path.StartsWith("chara/weapon/", StringComparison.Ordinal) ||
            path.StartsWith("bgcommon/", StringComparison.Ordinal),
        // A prop is a weapon the timeline brings along, moved by its own skeleton and clip. With only its model put on, the game moves the
        // mod's model with its own skeleton and motion for that weapon: a prop made from the Magic Trick emote's bird then circles the player.
        ".sklb" or ".skp" or ".pap" or ".phyb" or ".eid" => path.StartsWith("chara/weapon/", StringComparison.Ordinal),
        _ => false,
    };

    private static string Full(string root, string local) => Path.GetFullPath(Path.Combine(root, local.Replace('/', '\\')));
}
