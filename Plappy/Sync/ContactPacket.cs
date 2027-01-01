using System.Buffers.Binary;
using System.Text.Json;

namespace Plappy.Sync;

internal readonly record struct SurfaceSpot(int Triangle, ulong Signature, ushort B, ushort C);
internal readonly record struct HandSpot(int Target, SurfaceSpot Spot);
internal sealed record HandSpots(int Revision, HandSpot? Left, HandSpot? Right)
{
    public bool Released => Left == null && Right == null;
    // The host ran out of space for this snapshot. The owner still holds the full fit at this revision.
    public bool Omitted { get; init; }

    public bool Fits(int roles) => Revision > 0 && Fits(Left, roles) && Fits(Right, roles);

    private static bool Fits(HandSpot? hand, int roles) => hand is not { } h ||
        h.Target >= 0 && h.Target < roles && h.Spot.Triangle >= 0 && h.Spot.B + h.Spot.C <= ushort.MaxValue;
}

/// <summary>Retained hand state in the optional v2 field. An answer carries one owner's hands; a host carries the roster's.</summary>
internal static class ContactPacket
{
    private const int Header = 5, Hand = 17;

    public static string Write(IReadOnlyList<HandSpots?> owners)
    {
        Span<byte> data = stackalloc byte[PairPacket.MaxRoles * (Header + 2 * Hand)];
        var offset = 0;
        for (var role = 0; role < owners.Count; ++role)
        {
            if (owners[role] is not { } hands)
                continue;
            data[offset] = (byte)(role << 2 | (hands.Left.HasValue ? 1 : 0) | (hands.Right.HasValue ? 2 : 0) | (hands.Omitted ? 128 : 0));
            BinaryPrimitives.WriteInt32LittleEndian(data[(offset + 1)..], hands.Revision);
            offset += Header;
            if (hands.Left is { } left)
                WriteHand(data, ref offset, left);
            if (hands.Right is { } right)
                WriteHand(data, ref offset, right);
        }
        return Convert.ToBase64String(data[..offset]);
    }

    private static void WriteHand(Span<byte> data, ref int offset, HandSpot hand)
    {
        var item = data.Slice(offset, Hand);
        item[0] = (byte)hand.Target;
        BinaryPrimitives.WriteInt32LittleEndian(item[1..], hand.Spot.Triangle);
        BinaryPrimitives.WriteUInt64LittleEndian(item[5..], hand.Spot.Signature);
        BinaryPrimitives.WriteUInt16LittleEndian(item[13..], hand.Spot.B);
        BinaryPrimitives.WriteUInt16LittleEndian(item[15..], hand.Spot.C);
        offset += Hand;
    }

    public static bool Read(JsonElement root, int owners, int targets, out HandSpots?[]? hands)
    {
        hands = null;
        if (!root.TryGetProperty("f", out var field))
            return true;
        Span<byte> data = stackalloc byte[owners * (Header + 2 * Hand)];
        if (field.ValueKind != JsonValueKind.String || !Convert.TryFromBase64String(field.GetString()!, data, out var length) || length < Header)
            return false;
        var result = new HandSpots?[owners];
        var offset = 0;
        while (offset < length)
        {
            if (length - offset < Header)
                return false;
            var flags = data[offset];
            var owner = (flags & 127) >> 2;
            var revision = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + 1)..]);
            offset += Header;
            var left = (flags & 1) != 0;
            var right = (flags & 2) != 0;
            if (owner >= owners || result[owner] != null || length - offset < ((left ? 1 : 0) + (right ? 1 : 0)) * Hand)
                return false;
            var value = new HandSpots(revision, left ? ReadHand(data, ref offset) : null, right ? ReadHand(data, ref offset) : null) { Omitted = (flags & 128) != 0 };
            if (!value.Fits(targets) || value.Omitted && (owners == 1 || !value.Released))
                return false;
            result[owner] = value;
        }
        hands = result;
        return true;
    }

    private static HandSpot ReadHand(ReadOnlySpan<byte> data, ref int offset)
    {
        var item = data.Slice(offset, Hand);
        offset += Hand;
        return new HandSpot(item[0], new SurfaceSpot(BinaryPrimitives.ReadInt32LittleEndian(item[1..]),
            BinaryPrimitives.ReadUInt64LittleEndian(item[5..]), BinaryPrimitives.ReadUInt16LittleEndian(item[13..]),
            BinaryPrimitives.ReadUInt16LittleEndian(item[15..])));
    }
}
