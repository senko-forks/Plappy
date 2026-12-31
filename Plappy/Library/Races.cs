namespace Plappy.Library;

internal enum BodySize
{
    Small,
    Standard,
    Tall,
    Big,
}

/// <summary>
/// The playable bodies by model race, with the size class partner mods are made for, and who may take part. No game access: the offline
/// tests compile this file.
/// </summary>
internal sealed record Race(string Code, bool Female, BodySize Size, string[] Words)
{
    public static readonly IReadOnlyList<Race> All =
    [
        new("c0101", false, BodySize.Standard, ["mid", "midlander", "hyur"]),
        new("c0201", true, BodySize.Standard, ["mid", "midlander", "hyur"]),
        new("c0301", false, BodySize.Standard, ["high", "highlander", "hyur"]),
        new("c0401", true, BodySize.Standard, ["high", "highlander", "hyur"]),
        new("c0501", false, BodySize.Tall, ["elezen", "ele", "elf"]),
        new("c0601", true, BodySize.Tall, ["elezen", "ele", "elf"]),
        new("c0701", false, BodySize.Standard, ["miqo", "miq", "miqote", "cat"]),
        new("c0801", true, BodySize.Standard, ["miqo", "miq", "miqote", "cat"]),
        new("c0901", false, BodySize.Big, ["roe", "roegadyn"]),
        new("c1001", true, BodySize.Tall, ["roe", "roegadyn"]),
        new("c1101", false, BodySize.Small, ["lala", "lalafell"]),
        new("c1201", true, BodySize.Small, ["lala", "lalafell"]),
        new("c1301", false, BodySize.Standard, ["aura", "au", "ra", "raen", "xaela"]),
        new("c1401", true, BodySize.Standard, ["aura", "au", "ra", "raen", "xaela"]),
        new("c1501", false, BodySize.Big, ["hroth", "hrothgar"]),
        new("c1601", true, BodySize.Tall, ["hroth", "hrothgar"]),
        new("c1701", false, BodySize.Standard, ["viera", "bun"]),
        new("c1801", true, BodySize.Standard, ["viera", "bun"]),
    ];

    /// <summary>The body with this code (c0801), or null for one Plappy doesn't play on.</summary>
    public static Race? Of(string code) => All.FirstOrDefault(race => race.Code == code);

    public static Race? Of(ushort raceSexId) => Of($"c{raceSexId:D4}");

    /// <summary>
    /// Whether a human's body may take part. Always true: Lalafell are a fantasy dwarf race, not children, and every race and body is
    /// allowed.
    /// </summary>
    public static bool Adult(ushort raceSexId, byte race, byte bodyType) => true;
}
