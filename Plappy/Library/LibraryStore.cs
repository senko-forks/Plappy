using System.Text.Json;
using Plappy.Sync;

namespace Plappy.Library;

/// <summary>A category the user made; animations name it by its id, so a rename keeps them.</summary>
internal sealed class Category
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

internal sealed record SavedBoneTurn(string Name, int Partial, float X, float Y, float Z, float W);
internal enum PosePlacement { Offset, Joined, Cast }
internal sealed record SavedPose(PosePlacement Placement, int Role, List<SavedBoneTurn> Turns);

/// <summary>What the user set on one animation.</summary>
internal sealed class AnimationNote
{
    public bool Favourite { get; set; }
    public List<string> Categories { get; set; } = [];

    /// <summary>The picture's file name in the pictures folder; null to show the wireframe.</summary>
    public string? Picture { get; set; }

    /// <summary>The animation as the user edited or made it, over whatever the scan finds.</summary>
    public PairAnimation? Custom { get; set; }

    public bool Hidden { get; set; }

    /// <summary>
    /// By role, where you are moved to when you play it alone or start it: from where you stand, the height without that of your shoes.
    /// </summary>
    public Dictionary<int, Placement> Offsets { get; set; } = [];

    /// <summary>By role, where you stand when someone else starts it: from the first role's spot, in place of what the animation says.</summary>
    public Dictionary<int, Placement> Spots { get; set; } = [];

    /// <summary>
    /// By role, where they stand in GPose, in place of what the animation says as it plays there. Not one of the <see cref="Spots"/>: those go
    /// by where a live host stands, who may have a role turned round.
    /// </summary>
    public Dictionary<int, Placement> Places { get; set; } = [];

    public List<SavedPose> Poses { get; set; } = [];

    public void ForgetPersonalPlaces(int role)
    {
        Offsets.Remove(role);
        Spots.Remove(role);
        Poses.RemoveAll(p => p.Role == role && p.Placement != PosePlacement.Cast);
    }

    public void KeepPose(PosePlacement placement, int role, List<SavedBoneTurn> turns)
    {
        Poses.RemoveAll(p => p.Placement == placement && p.Role == role);
        if (turns.Count != 0)
            Poses.Add(new(placement, role, turns));
    }

    public bool Empty => !Favourite && Categories.Count == 0 && Picture == null && Custom == null && !Hidden && Offsets.Count == 0 && Spots.Count == 0 && Places.Count == 0 && Poses.Count == 0;

    /// <summary>While the file was locked the user could see only a blank note. Keep unrelated saved fields.</summary>
    public void MergeSaved(AnimationNote saved)
    {
        Favourite |= saved.Favourite;
        Hidden |= saved.Hidden;
        Picture ??= saved.Picture;
        Custom ??= saved.Custom;
        Categories.AddRange(saved.Categories.Except(Categories));
        foreach (var (role, place) in saved.Offsets)
            Offsets.TryAdd(role, place);
        foreach (var (role, place) in saved.Spots)
            Spots.TryAdd(role, place);
        foreach (var (role, place) in saved.Places)
            Places.TryAdd(role, place);
        foreach (var pose in saved.Poses)
            if (!Poses.Any(next => next.Role == pose.Role && next.Placement == pose.Placement))
                Poses.Add(pose);
    }

    /// <summary>The roles were changed: <paramref name="from"/> holds where each was before, -1 for a new one. The saved places go along.</summary>
    public void MoveRoles(IReadOnlyList<int> from)
    {
        (Offsets, Spots, Places) = (Moved(Offsets), Moved(Spots), Moved(Places));
        Poses = [.. from.Index().Where(role => role.Item >= 0)
            .SelectMany(role => Poses.Where(p => p.Role == role.Item).Select(p => p with { Role = role.Index }))];

        Dictionary<int, Placement> Moved(Dictionary<int, Placement> places) => from.Index().Where(role => places.ContainsKey(role.Item)).ToDictionary(role => role.Index, role => places[role.Item]);
    }
}

/// <summary>The part of the library that is the user's: saved as library.json, never rebuilt.</summary>
internal sealed class LibraryNotes
{
    public int Version { get; set; } = 1;
    public List<Category> Categories { get; set; } = [];
    public Dictionary<string, AnimationNote> Animations { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>What the search knows of a mod besides its name: its place in Penumbra's mod list, and the groups and options each of its emotes is in.</summary>
internal sealed record ModWords(string Place, IReadOnlyDictionary<string, List<(string Group, string Option)>> Emotes)
{
    public static ModWords Of(ModData mod, string? place)
    {
        var emotes = new Dictionary<string, List<(string Group, string Option)>>(StringComparer.Ordinal);
        foreach (var group in mod.Groups)
        {
            // A combining group's files are in its combinations, not its options.
            var shared = group.Kind == GroupKind.Combining ? Keys(group.Containers) : null;
            foreach (var option in group.Options)
                foreach (var key in shared ?? Keys([option]))
                {
                    if (!emotes.TryGetValue(key, out var named))
                        emotes[key] = named = [];
                    named.Add((group.Name, option.Name));
                }
        }
        return new ModWords(place ?? string.Empty, emotes);

        static List<string> Keys(IEnumerable<ModOption> options) =>
            [.. options.SelectMany(option => option.Files.Keys).Select(AnimPaths.Parse).OfType<PapPath>().Select(pap => AnimPaths.Family(pap.Key)).Distinct()];
    }

    /// <summary>The groups and options a role can be in, without those picked for another role.</summary>
    public IEnumerable<string> Options(AnimRole role) => role.Keys().SelectMany(key => Emotes.GetValueOrDefault(key) ?? [])
        .Where(named => !role.Options.TryGetValue(named.Group, out var picks) || picks.Contains(named.Option)).SelectMany(named => new[] { named.Group, named.Option });
}

/// <summary>Which animations the grid shows.</summary>
internal enum LibraryView
{
    All,
    Pairs,
    Favourites,
    Category,
    Uncategorized,
    Others,
    Hidden,
}

/// <summary>
/// The animations found in the mods with the user's favourites, categories, pictures and edits over them. Edits are kept for a mod that is
/// gone for now (a moved library, a mod being updated). No game access: the offline tests compile this file. Not thread-safe: the
/// framework thread's.
/// </summary>
internal sealed class LibraryStore(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, RespectNullableAnnotations = true };
    // Before the id of an animation the user made.
    private const string Own = "own|";

    private readonly Dictionary<string, PairAnimation> found = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Action<string>> oldPictures = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, ModWords> words = new Dictionary<string, ModWords>();
    private List<PairAnimation>? all;
    private LibraryNotes notes = new();
    private bool unread, unsaved;

    /// <summary>Goes up with every change, so a view can tell when to filter again.</summary>
    public int Revision { get; private set; }

    public IReadOnlyList<Category> Categories => notes.Categories;

    /// <summary>Why the saved file couldn't be read (it is then kept beside the new one, never written over), or written.</summary>
    public string? Problem { get; private set; }

    public void Load()
    {
        (unread, Problem) = (false, null);
        try
        {
            if (!File.Exists(path))
                return;
            notes = JsonSerializer.Deserialize<LibraryNotes>(File.ReadAllText(path), Options) ?? throw new JsonException();
            // Nullable annotations don't protect individual collection elements.
            if (notes.Categories.Any(category => category == null) || notes.Animations.Values.Any(note => !Usable(note)))
                throw new JsonException("The library contains an incomplete entry.");
            notes.Animations = new Dictionary<string, AnimationNote>(notes.Animations, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            notes = new LibraryNotes();
            var kept = $"{path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss-fffffff}";
            try
            {
                File.Copy(path, kept);
                Problem = $"Your library file couldn't be read. It was kept as {Path.GetFileName(kept)}.";
            }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException)
            {
                unread = true;
                Problem = $"Your library file can't be read now, so nothing is saved until it can: {e.Message}";
            }
        }
        Changed();
    }

    private static bool Usable(AnimationNote? note) => note != null && note.Categories.All(id => id != null) &&
        note.Poses.All(pose => pose?.Turns != null && pose.Turns.All(turn => turn?.Name != null)) &&
        (note.Custom is not { } custom || custom.Dps.All(link => link != null) && custom.Roles.All(role => role != null &&
            role.Variants.All(key => key != null) && role.ClipRaces.All(code => code != null) &&
            role.Options.Values.All(picks => picks != null && picks.All(pick => pick != null))));

    /// <summary>
    /// Writes the file beside the old one, then swaps them, so a crash never leaves half a file. One that couldn't be read at first (another
    /// program had it) is read now, with what was changed since put over it.
    /// </summary>
    public void Save()
    {
        if (unread)
        {
            var since = notes;
            Load();
            foreach (var (id, note) in since.Animations)
            {
                if (notes.Animations.TryGetValue(id, out var saved) && saved != note)
                    note.MergeSaved(saved);
                notes.Animations[id] = note;
            }
            notes.Categories.AddRange(since.Categories.Where(category => notes.Categories.TrueForAll(other => other.Id != category.Id)));
            Changed();
            if (unread)
                return;
        }
        // An animation the user made and deleted leaves nothing to put a star or a category on.
        foreach (var id in notes.Animations.Where(pair => pair.Value.Empty || pair.Value.Custom == null && IsOwn(pair.Key)).Select(pair => pair.Key).ToList())
            notes.Animations.Remove(id);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(notes, Options));
            File.Move(temporary, path, true);
            if (unsaved)
                (unsaved, Problem) = (false, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            (unsaved, Problem) = (true, $"Your library couldn't be saved. It is tried again with the next change: {e.Message}");
            return;
        }
        // Until the swap succeeds the old file on disk still needs its pictures, including across retries.
        foreach (var (name, delete) in oldPictures)
            if (!notes.Animations.Values.Any(note => string.Equals(Path.GetFileName(note.Picture), name, StringComparison.OrdinalIgnoreCase)))
                delete(name);
        oldPictures.Clear();
    }

    /// <summary>A mod's folder was renamed: what the user set on its animations goes along, and so do the roles that use it. The caller saves.</summary>
    public void MoveMod(string from, string to)
    {
        foreach (var (id, note) in notes.Animations.ToList())
        {
            foreach (var role in note.Custom?.Roles ?? [])
                if (Same(role.Mod))
                    role.Mod = to;
            var moved = Moved(id, from, to);
            if (moved == id)
                continue;
            notes.Animations.Remove(id);
            notes.Animations[moved] = note;
            if (note.Custom != null)
                note.Custom.Id = moved;
        }
        Changed();

        bool Same(string folder) => string.Equals(folder, from, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>An animation's id after a mod's folder was renamed. No folder has a | in its name.</summary>
    public static string Moved(string id, string from, string to)
    {
        if (IsOwn(id))
            return id;
        var parts = id.Split('|');
        if (string.Equals(parts[0], from, StringComparison.OrdinalIgnoreCase))
            parts[0] = to;
        // Only a match across two mods uses folder|key|folder|key. Other suffixes can be option names.
        if (parts.Length == 4 && AnimPaths.Playable(parts[1]) && AnimPaths.Playable(parts[3]) &&
            string.Equals(parts[2], from, StringComparison.OrdinalIgnoreCase))
            parts[2] = to;
        return string.Join('|', parts);
    }

    /// <summary>Takes a scan's result in place of the last one, with what the search knows of the mods, by folder.</summary>
    public void SetFound(IEnumerable<PairAnimation> animations, IReadOnlyDictionary<string, ModWords>? mods = null)
    {
        words = mods ?? new Dictionary<string, ModWords>();
        found.Clear();
        foreach (var animation in animations)
            found[animation.Id] = animation;
        // A pair split by size used to have just the two keys as its id. Keep a saved id on the author's explicit default,
        // without changing the note, the scan result or any version that already has notes of its own.
        var defaults = found.Values.Where(a => a.Roles.Count == 2 && a.Id.EndsWith("(Default)", StringComparison.OrdinalIgnoreCase))
            .GroupBy(a => $"{a.Roles[0].Mod}|{a.Roles[0].Key}|{a.Roles[1].Key}", StringComparer.OrdinalIgnoreCase);
        foreach (var versions in defaults)
        {
            var old = versions.Key;
            if (versions.ToList() is not [var pair] || !notes.Animations.ContainsKey(old) || notes.Animations.ContainsKey(pair.Id) || found.ContainsKey(old) ||
                !pair.Id.StartsWith(old + "|", StringComparison.OrdinalIgnoreCase))
                continue;
            var copy = pair.Clone();
            copy.Id = old;
            found.Remove(pair.Id);
            found[old] = copy;
        }
        Changed();
    }

    /// <summary>Every animation, the user's version where they have one.</summary>
    public IReadOnlyList<PairAnimation> All => all ??=
    [
        .. found.Values.Select(animation => notes.Animations.GetValueOrDefault(animation.Id)?.Custom ?? animation)
            .Concat(notes.Animations.Where(pair => pair.Value.Custom != null && !found.ContainsKey(pair.Key)).Select(pair => pair.Value.Custom!))
            .OrderBy(animation => animation.Name, StringComparer.CurrentCultureIgnoreCase),
    ];

    public PairAnimation? Find(string id) => notes.Animations.GetValueOrDefault(id)?.Custom ?? found.GetValueOrDefault(id);

    public AnimationNote? Note(string id) => notes.Animations.GetValueOrDefault(id);

    /// <summary>Changes the user's part of an animation; the caller saves.</summary>
    public void Edit(string id, Action<AnimationNote> change)
    {
        if (!notes.Animations.TryGetValue(id, out var note))
            notes.Animations[id] = note = new AnimationNote();
        change(note);
        Changed();
    }

    /// <summary>Keeps <paramref name="animation"/> as the user's own version (or a new animation of theirs).</summary>
    public void Keep(PairAnimation animation)
    {
        if (animation.Id.Length == 0)
            animation.Id = Own + Guid.NewGuid().ToString("N");
        animation.Paired = animation.Roles.Count > 1;
        Edit(animation.Id, note => note.Custom = animation);
    }

    /// <summary>A mod can be named "own", and a missing mod can come back with the next scan.</summary>
    public static bool IsOwn(string id) => id.StartsWith(Own, StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(id.AsSpan(Own.Length), "N", out _);

    public void SetPicture(string id, string? name, Action<string> delete)
    {
        if (Path.GetFileName(Note(id)?.Picture) is { Length: > 0 } old)
            oldPictures[old] = delete;
        Edit(id, note => note.Picture = name);
        Save();
    }

    public void Reset(PairAnimation animation, Action<string> delete)
    {
        Edit(animation.Id, note => note.Custom = null);
        if (IsOwn(animation.Id))
        {
            SetPicture(animation.Id, null, delete);
            return;
        }
        // The mod's own roles again: with another number of them, nobody knows which was which.
        if (Find(animation.Id) is { } scanned && scanned.Roles.Count != animation.Roles.Count)
            Edit(animation.Id, note => note.MoveRoles([]));
        Save();
    }

    public Category AddCategory(string name)
    {
        var category = new Category { Id = Guid.NewGuid().ToString("N")[..8], Name = name.Trim() };
        notes.Categories.Add(category);
        Changed();
        return category;
    }

    public void RenameCategory(string id, string name)
    {
        if (notes.Categories.Find(category => category.Id == id) is { } category)
            category.Name = name.Trim();
        Changed();
    }

    public void RemoveCategory(string id)
    {
        notes.Categories.RemoveAll(category => category.Id == id);
        foreach (var note in notes.Animations.Values)
            note.Categories.Remove(id);
        Changed();
    }

    public void MoveCategory(string id, int by)
    {
        var from = notes.Categories.FindIndex(category => category.Id == id);
        var to = from + by;
        if (from < 0 || to < 0 || to >= notes.Categories.Count)
            return;
        (notes.Categories[from], notes.Categories[to]) = (notes.Categories[to], notes.Categories[from]);
        Changed();
    }

    /// <summary>The animations a view shows, narrowed to those holding every word of <paramref name="search"/>.</summary>
    public List<PairAnimation> View(LibraryView view, string? category, string search, int people = 0)
    {
        var wanted = search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [.. All.Where(animation => In(animation, view, category) && (people == 0 || Math.Min(animation.Roles.Count, 4) == people) && wanted.All(word => Holds(animation, word)))];
    }

    private bool In(PairAnimation animation, LibraryView view, string? category)
    {
        var note = Note(animation.Id);
        if (note?.Hidden == true)
            return view == LibraryView.Hidden;
        var pair = animation.Paired || note?.Custom != null;
        return view switch
        {
            LibraryView.All => true,
            LibraryView.Pairs => pair,
            LibraryView.Favourites => note?.Favourite == true,
            LibraryView.Category => category != null && note?.Categories.Contains(category) == true,
            LibraryView.Uncategorized => pair && note is not { Categories.Count: > 0 },
            LibraryView.Others => !pair,
            _ => false,
        };
    }

    private bool Holds(PairAnimation animation, string word)
    {
        return Has(animation.Name) || Has(animation.Source) || Has(animation.Author) || animation.Roles.Any(role => Has(role.Name) || role.Keys().Exists(key => Has(AnimPaths.Label(key))) ||
            Has(role.Mod) || words.GetValueOrDefault(role.Mod) is { } mod && (Has(mod.Place) || mod.Options(role).Any(Has)));

        bool Has(string text) => text.Contains(word, StringComparison.CurrentCultureIgnoreCase);
    }

    private void Changed()
    {
        all = null;
        Revision++;
    }
}
