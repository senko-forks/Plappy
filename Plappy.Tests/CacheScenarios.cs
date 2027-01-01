using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Plappy.Library;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class CacheScenarios
{
    public static void Kept() => InFolder((root, file) =>
    {
        var hug = Put(root, "Hug", "Bench Hug", $"{Pap("emote/s_pose01_loop", "a.pap")}, {Pap("emote/s_pose02_loop", "b.pap")}, \"{AnimPaths.Skeleton("c0101")}\": \"s.sklb\"");
        Put(root, "Hat", "Hat", "\"chara/equipment/e0001/model/c0101e0001_met.mdl\": \"hat.mdl\"");
        File.WriteAllText(Path.Combine(hug, "a.pap"), "one");

        var cache = ScanCache.Load(file, root);
        Check(cache.Refresh(Skipped), "new mods are a change");
        Same("Hug", string.Join('|', cache.Animated().Keys), "only the mod with animations");
        var reads = 0;
        string Hash(byte[] bytes) => $"{++reads}:{bytes.Length}";
        Same("1:3", cache.Motion("Hug/a.pap", Hash), "a motion");
        cache.Motion("Hug/a.pap", Hash);
        Same(null, cache.Motion("Hug/gone.pap", Hash), "a missing file");
        Same(null, cache.Motion("Hug/b.pap", Hash), "a file written later");
        using (var large = File.Create(Path.Combine(hug, "large.pap")))
            large.SetLength(PairPacket.MaxFile + 1);
        Same(null, cache.Motion("Hug/large.pap", Hash), "an oversized file never reaches the motion reader");
        Same(1, reads, "read once");
        cache.SetPlaces(new Dictionary<string, string> { ["Hug"] = "2P/Bench Hug" });
        var found = Found(cache);
        cache.Save(file);

        var again = ScanCache.Load(file, root);
        Same(found, Found(again), "the same animations from the saved file");
        Check(!again.Refresh(Skipped), "nothing changed");
        Same("1:3", again.Motion("hug/A.pap", Hash), "the motion is kept, whatever the case");
        Same(1, reads, "not read again");
        Same("2P/Bench Hug", again.Places["HUG"], "its place");
        Check(!again.SetPlaces(new Dictionary<string, string> { ["Hug"] = "2P/Bench Hug" }), "the same places");
        Same(Path.Combine(root, "Hug", "s.sklb"), again.Skeletons()[AnimPaths.Skeleton("c0101")].Single(), "its skeleton");

        var path = Path.Combine(root, "clip.plw");
        static WireClip Figure(ushort race) => new()
        {
            Duration = 1, Race = race, Posed = false, Rigged = true,
            Frames = [new Vector3[WireClip.Joints.Length]], Marks = [new Vector3[(int)Mark.Count]],
        };
        Same(null, WireClip.Cached(path), "sample a missing wireframe");
        Figure(101).Save(path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Same(null, WireClip.Cached(path), "a locked wireframe can be sampled again");
            try
            {
                Figure(201).Save(path);
                Check(false, "a locked wireframe could not be replaced");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Check(WireClip.Cached(path) is { Race: 101 }, "the old wireframe survived a failed replacement");
        Same(1, Directory.GetFiles(root).Length, "no temporary wireframes left behind");
        Figure(201).Save(path);
        Check(WireClip.Cached(path) is { Race: 201, Rigged: true }, "a complete replacement after unlocking");
    });

    public static void Changes() => InFolder((root, file) =>
    {
        var hug = Put(root, "Hug", "Bench Hug", Pap("emote/s_pose01_loop", "a.pap"));
        Put(root, "Kiss", "Kiss", Pap("emote/kiss", "k.pap"));
        File.WriteAllText(Path.Combine(hug, "a.pap"), "one");
        var cache = ScanCache.Load(file, root);
        cache.Refresh(Skipped);
        cache.Motion(Path.Combine("Hug", "a.pap"), bytes => $"{bytes.Length}");

        File.WriteAllText(Path.Combine(hug, "a.pap"), "three");
        Check(cache.Refresh(Skipped), "a replaced file is a change");
        Same("5", cache.Motion(Path.Combine("Hug", "a.pap"), bytes => $"{bytes.Length}"), "read again");
        // A name of another length: two writes can get one write time, and the length then is all that tells them apart.
        Put(root, "Hug", "Armchair Hug", Pap("emote/s_pose01_loop", "a.pap"));
        Directory.Delete(Path.Combine(root, "Kiss"), true);
        Check(cache.Refresh(Skipped), "an edited and a deleted mod");
        Same("Armchair Hug",string.Join('|', cache.Animated().Values.Select(mod => mod.Name)), "what is left");

        var broken = Put(root, "Broken", "Broken", "");
        File.WriteAllText(Path.Combine(broken, "meta.json"), "{");
        var skipped = 0;
        cache.Refresh((_, _) => skipped++);
        cache.Refresh((_, _) => skipped++);
        Same(2, skipped, "a mod that can't be read is tried again");
    });

    public static void Timing() => InFolder((root, file) =>
    {
        var pap = new byte[4400];
        "pap "u8.CopyTo(pap);
        void Write(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(pap.AsSpan(at), value);
        Write(4, 0x20001);
        Write(8, 1 | (801 << 16));
        Write(14, 26);
        Write(18, 66);
        Write(22, pap.Length);
        "cbem_test"u8.CopyTo(pap.AsSpan(26));
        byte[] tag = [0x1e, 0x0d, 0xb0, 0xca, 0xce, 0xfa, 0x11, 0xd0, 2, 10, 28];
        tag.CopyTo(pap, 66);
        "hk_2014.1.0-r1"u8.CopyTo(pap.AsSpan(77));
        "hkaInterleavedUncompressedAnimation"u8.CopyTo(pap.AsSpan(102));
        byte[] node = [8, 0x48, 0x8e, 0, 2];
        node.CopyTo(pap, 200);
        BinaryPrimitives.WriteSingleLittleEndian(pap.AsSpan(205), 3.5f);
        pap[^2] = 0x0e;
        var expected = new ClipTiming(3.5f, 801) { Unpadded = Convert.ToHexString(SHA1.HashData(pap.AsSpan(66, pap.Length - 67))) };
        Same(expected, ClipMove.Timing(pap, pap.Length), "timing and motion before the tag's alignment byte");
        var cache = ScanCache.Load(file, root);
        var path = Path.Combine(root, "a.pap");
        File.WriteAllBytes(path, pap);
        cache.Motions["a.pap"] = new CachedMotion(FileStamp.Of(path)!, "original");
        Same(expected, cache.Timing("a.pap"), "an older cached motion gains its timing");
        cache.Save(file);
        var again = ScanCache.Load(file, root);
        Same("original", again.Motions["a.pap"].Motion, "no change to cached file identity");
        Same(expected, again.Motions["a.pap"].Timing!.Value, "the timing was saved");
        Same(default, ClipMove.Timing(pap.AsSpan(0, 208), pap.Length), "a truncated duration");
        pap[204] = 8;
        Same(default, ClipMove.Timing(pap, pap.Length), "a different class");
        pap[204] = 2;
        pap[8] = 2;
        Same(default, ClipMove.Timing(pap, pap.Length), "a multi-clip PAP");
        Write(8, 1 | (1901 << 16));
        Same(default, ClipMove.Timing(pap, pap.Length), "unsupported body");
        Write(14, int.MaxValue);
        Same(default, ClipMove.Timing(pap, pap.Length), "bad offset");
    });

    public static void Unusable() => InFolder((root, file) =>
    {
        Put(root, "Hug", "Bench Hug", Pap("emote/s_pose01_loop", "a.pap"));
        var cache = ScanCache.Load(file, root);
        cache.Refresh(Skipped);
        cache.Save(file);
        Same(1, ScanCache.Load(file, root.ToUpperInvariant()).Mods.Count, "the same folder");
        Same(0, ScanCache.Load(file, root + "2").Mods.Count, "another mod folder");
        var saved = File.ReadAllText(file);
        Damaged("missing mod record", data => data["Mods"]!["Hug"] = null);
        Damaged("missing motion record", data => data["Motions"]!["a.pap"] = null);
        Damaged("missing option", data => data["Mods"]!["Hug"]!["Mod"]!["Default"] = null);
        Damaged("missing group", data => data["Mods"]!["Hug"]!["Mod"]!["Groups"]!.AsArray().Add((JsonNode?)null));
        Damaged("missing skeleton list", data => data["Mods"]!["Hug"]!["Skeletons"] = new JsonObject { ["x"] = null });
        Damaged("missing folder", data => data["Places"]!["Hug"] = null);
        File.WriteAllText(file, saved.Replace("\"Version\":1", "\"Version\":0"));
        Same(0, ScanCache.Load(file, root).Mods.Count, "another version");
        File.WriteAllText(file, "not json");
        Same(0, ScanCache.Load(file, root).Mods.Count, "a damaged file");

        void Damaged(string reason, Action<JsonNode> damage)
        {
            var data = JsonNode.Parse(saved)!;
            damage(data);
            File.WriteAllText(file, data.ToJsonString());
            var rebuilt = ScanCache.Load(file, root);
            Check(rebuilt.Mods.Count == 0 && rebuilt.Refresh(Skipped) && rebuilt.Animated().ContainsKey("Hug"), $"rebuild with {reason}");
        }
    });

    private static string Found(ScanCache cache) => string.Join(';', cache.Animated().Values.SelectMany(mod => RoleGuess.Find(mod))
        .Select(animation => $"{animation.Id}={string.Join(',', animation.Roles.Select(role => role.Key))}"));

    private static void Skipped(string mod, Exception e) => Check(false, $"skipped {mod}: {e.Message}");

    private static string Put(string root, string folder, string name, string files)
    {
        var path = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
        File.WriteAllText(Path.Combine(path, "meta.json"), $$"""{ "FileVersion": 4, "Name": "{{name}}", "DefaultData": { "Files": { {{files}} } }, "Groups": [] }""");
        return path;
    }

    private static void InFolder(Action<string, string> test)
    {
        var folder = Directory.CreateTempSubdirectory("plappy-cache").FullName;
        try { test(Directory.CreateDirectory(Path.Combine(folder, "mods")).FullName, Path.Combine(folder, "scan-cache.json")); }
        finally { Directory.Delete(folder, true); }
    }
}
