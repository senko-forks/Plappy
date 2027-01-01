// The layout of a timeline's sounds follows VFXEditor (GPL-3.0). See THIRD-PARTY-NOTICES.md.
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Plappy.Library;

/// <summary>
/// Mutes an animation: a silent file goes in place of the sounds its mod brings and the ones its timelines name. The clips themselves stay as
/// they are, since partners know each other's by what is in them. No game access: the offline tests compile this file.
/// </summary>
internal static partial class SilentSound
{
    private const int PapHeader = 26, TimelineHeader = 12;

    // The game's own sounds. Its effects are all called se_ something but the monsters', which are numbers; mods put theirs next to them under other
    // names. Told right for 1651 of the 1655 sounds the clips in a big mod library name (2026-12-25).
    [GeneratedRegex(@"^(music/|bgcommon/|sound/battle/mon/|sound/(.+/)?se_[^/]*$)")]
    private static partial Regex Game();

    // The ones of the game's that are voices or of that kind.
    private static readonly string[] Voices = ["sound/voice/", "sound/battle/enpc/se_enpc_sexybath"];

    private static readonly Lazy<byte[]> Silence = new(() =>
    {
        using var stream = typeof(SilentSound).Assembly.GetManifestResourceStream("silent.scd") ?? throw new InvalidOperationException("The silent sound is missing from the plugin.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    });

    // By what is in it: the game keeps a file it has loaded by its name.
    private static readonly Lazy<string> Name = new(() => "silent-" + Convert.ToHexString(SHA1.HashData(Silence.Value)) + ".scd");

    // Asked for again every few seconds while it plays, and a role's files stay the same.
    private static readonly ConditionalWeakTable<RoleFiles, IReadOnlyList<string>> Found = [];

    /// <summary>The setting, kept here by the plugin's configuration.</summary>
    public static bool On { get; set; }

    /// <summary>
    /// Penumbra's mod folder, where the silent file goes: the sync plugins send only files from there or their own, so whoever sees you through
    /// one gets the silence too. It goes into a hidden folder, which Penumbra doesn't take for a mod.
    /// </summary>
    public static Func<string?>? Root { get; set; }

    private const string Folder = ".plappy";

    /// <summary>
    /// With the setting on, here or with <paramref name="others"/> taking part, adds the silent file to <paramref name="wanted"/> for every sound
    /// of the role; false when it couldn't be written.
    /// </summary>
    public static bool Mute(Dictionary<string, string> wanted, RoleFiles files, bool others = false)
    {
        if (!On && !others)
            return true;
        var paths = Found.GetValue(files, Paths);
        if (paths.Count == 0)
            return true;
        if (Root?.Invoke() is not { } root || Write(Path.Combine(root, Folder)) is not { } silent)
            return false;
        foreach (var path in paths)
            wanted[path] = silent;
        return true;
    }

    /// <summary>The game paths to mute for a role: every sound its options bring, and those its clips and timelines name (<see cref="Mutes"/>).</summary>
    public static IReadOnlyList<string> Paths(RoleFiles files)
    {
        var paths = files.Extra.Keys.Where(IsSound).ToHashSet(StringComparer.Ordinal);
        foreach (var file in files.Paps.Values.Concat(files.Extra.Where(pair => pair.Key.EndsWith(".tmb", StringComparison.Ordinal)).Select(pair => pair.Value)))
            try { paths.UnionWith(Named(AnimationFile.Read(file)).Where(Mutes)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
        return [.. paths];
    }

    /// <summary>
    /// Whether a sound a timeline names is muted when the mod doesn't bring it. One of the game's own isn't: everything else on that person that
    /// makes it would be silent too. Its voices are, and so are sounds that only other mods can have.
    /// </summary>
    public static bool Mutes(string path) => IsSound(path) &&
        (Voices.Any(voice => path.StartsWith(voice, StringComparison.Ordinal)) || !Game().IsMatch(path));

    /// <summary>The sounds a PAP's or TMB's timelines name, as Penumbra keys them; what can't be read of a damaged one is left out.</summary>
    public static List<string> Named(byte[] file)
    {
        var named = new List<string>();
        var pap = file.AsSpan().StartsWith("pap "u8);
        if (pap && file.Length < PapHeader)
            return named;
        // One timeline per clip, each starting on a multiple of four from the first.
        var first = pap ? Int(file, 22) : 0;
        var at = first;
        for (var left = pap ? BinaryPrimitives.ReadInt16LittleEndian(file.AsSpan(8)) : 1; left > 0; left--)
        {
            if (at < 0 || at > file.Length - TimelineHeader || !file.AsSpan(at, 4).SequenceEqual("TMLB"u8))
                break;
            var length = Int(file, at + 4);
            if (length < TimelineHeader || length > file.Length - at)
                break;
            Read(file.AsSpan(at, length), named);
            at += length;
            at += (first - at) & 3;
        }
        return named;
    }

    private static void Read(ReadOnlySpan<byte> timeline, List<string> named)
    {
        var at = TimelineHeader;
        for (var left = Int(timeline, 8); left > 0 && at <= timeline.Length - 8; left--)
        {
            var size = Int(timeline, at + 4);
            if (size < 8 || size > timeline.Length - at)
                return;
            // C063 plays a sound; where its path is, is counted from eight bytes into the entry.
            if (size >= 24 && timeline.Slice(at, 4).SequenceEqual("C063"u8) && (long)at + 8 + Int(timeline, at + 20) is var text && text >= TimelineHeader && text < timeline.Length)
            {
                var rest = timeline[(int)text..];
                if (rest.IndexOf((byte)0) is > 0 and var end)
                    named.Add(AnimPaths.Normalize(Encoding.UTF8.GetString(rest[..end])));
            }
            at += size;
        }
    }

    /// <summary>The silent file in <paramref name="folder"/>, written when it isn't there whole; null when that fails.</summary>
    private static string? Write(string folder)
    {
        var silence = Silence.Value;
        var path = Path.Combine(folder, Name.Value);
        var part = path + ".part";
        try
        {
            if (new FileInfo(path) is { Exists: true } there && there.Length == silence.Length)
                return path;
            Directory.CreateDirectory(folder).Attributes |= FileAttributes.Hidden;
            // Written beside it first: one cut off on the way never takes its place.
            File.WriteAllBytes(part, silence);
            File.Move(part, path, true);
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(part); }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
            return null;
        }
    }

    private static bool IsSound(string path) => path.EndsWith(".scd", StringComparison.Ordinal);

    private static int Int(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadInt32LittleEndian(bytes[at..]);
}
