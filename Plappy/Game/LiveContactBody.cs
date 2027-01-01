using System.Numerics;
using Ape;
using Ape.Game;
using Ape.Posing;
using Plappy.Sync;

namespace Plappy.Game;

internal sealed record LiveContactAnchor(CharacterBody Body, ulong Draw, ContactTriangle Triangle);
internal sealed record LiveContactPick(BodySurface Surface, ContactFrame Frame, LiveContactAnchor Anchor);

/// <summary>One selected character. Only managed copies of its draw and pose leave the framework thread.</summary>
internal sealed class LiveContactBody(CharacterCapture capture)
{
    // A worker finishing after a redraw can only add to its old body's queue.
    private sealed class Mismatches(CharacterBody body)
    {
        public readonly CharacterBody Body = body;
        private readonly Queue<(int Triangle, ulong Signature)> missing = new(8);

        public bool Contains(SurfaceSpot spot)
        {
            lock (missing)
                return missing.Contains((spot.Triangle, spot.Signature));
        }

        public void Add(SurfaceSpot spot)
        {
            lock (missing)
            {
                var key = (spot.Triangle, spot.Signature);
                if (missing.Contains(key))
                    return;
                if (missing.Count == 8)
                    missing.Dequeue();
                missing.Enqueue(key);
            }
        }
    }

    private LiveBody live = new(capture);
    private Mismatches? mismatches;
    private ulong draw;
    private nint current;
    private bool ready;

    public string? Failure => live.Failure;
    public bool Missing(SurfaceSpot spot) => ready && mismatches?.Contains(spot) == true;

    public bool Update(nint address)
    {
        var next = address == 0 ? 0 : capture.DrawSignature(address);
        // LiveBody normally keeps the old mesh while its replacement loads. A picked triangle belongs to one draw.
        if (next != draw || current != address)
        {
            live = new LiveBody(capture);
            (current, draw) = (address, next);
        }
        ready = draw != 0 && live.Update(address);
        if (live.Body != mismatches?.Body)
            mismatches = live.Body is { } body ? new(body) : null;
        return ready;
    }

    public Task<LiveContactPick?> Pick(int actorIndex, Vector3 rayOrigin, Vector3 rayDirection, IReadOnlySet<string>? exclude,
        CancellationToken cancellation = default)
    {
        if (!float.IsFinite(rayOrigin.LengthSquared()) ||
            !(rayDirection.LengthSquared() is > 1e-12f and < float.PositiveInfinity))
            return Task.FromResult<LiveContactPick?>(null);

        return Build(actorIndex, exclude, cancellation, null, rayOrigin, Vector3.Normalize(rayDirection));
    }

    public Task<LiveContactPick?> Resolve(int actorIndex, SurfaceSpot spot, IReadOnlySet<string>? exclude, CancellationToken cancellation) =>
        Build(actorIndex, exclude, cancellation, spot);

    private Task<LiveContactPick?> Build(int actorIndex, IReadOnlySet<string>? exclude, CancellationToken cancellation,
        SurfaceSpot? shared, Vector3 rayOrigin = default, Vector3 rayDirection = default)
    {
        if (!ready || mismatches is not { } matches || shared is { } wanted &&
            (wanted.B + wanted.C > ushort.MaxValue || matches.Contains(wanted)))
            return Task.FromResult<LiveContactPick?>(null);

        var body = matches.Body;
        var pose = (Matrix4x4[])live.Pose.Bones.Clone();
        var world = live.Pose.World;
        var signature = draw;
        var excluded = exclude == null ? null : new HashSet<string>(exclude, StringComparer.Ordinal);
        return Task.Run<LiveContactPick?>(() =>
        {
            var subject = new ContactBody(actorIndex, ContactSkin.From(body), pose, world, excluded);
            cancellation.ThrowIfCancellationRequested();
            Matrix4x4 Reference(int i) => body.Bones[i].Reference;
            var source = -1;
            if (shared is { } requested)
            {
                source = ContactTriangle.FindSource(subject.Skin, requested, body.Meshes, Reference);
                if (source < 0)
                {
                    matches.Add(requested);
                    return null;
                }
            }
            var surface = SurfaceBuilder.Build(subject);
            cancellation.ThrowIfCancellationRequested();
            ContactTriangle? triangle;
            if (shared is { } spot)
                triangle = ContactTriangle.Resolve(subject, surface, spot, source, Reference);
            else
            {
                if (Front(surface, rayOrigin, rayDirection) is not { } hit)
                    return null;
                var outer = surface.IsOuter(hit.Triangle) ? hit : surface.Closest(hit.Point, 0.03f);
                triangle = outer is { } picked ? ContactTriangle.Bind(subject, surface, picked, body.Meshes, Reference) : null;
            }
            if (triangle?.At(pose, world) is not { } frame)
                return null;
            return new LiveContactPick(surface, frame, new LiveContactAnchor(body, signature, triangle));
        }, cancellation);
    }

    // Same front-face and outer-layer pick as Instant Pose's BodyPlace. A sleeve viewed from inside can be passed through.
    private static SurfacePoint? Front(BodySurface surface, Vector3 origin, Vector3 direction)
    {
        var remaining = 100f;
        for (var i = 0; i < 16 && remaining > 0; i++)
        {
            if (surface.Raycast(origin, direction, remaining) is not { } hit)
                break;
            if (Vector3.Dot(surface.FaceNormal(hit.Triangle), direction) < 0)
                return hit;
            var step = hit.Distance + 1e-4f;
            origin += direction * step;
            remaining -= step;
        }
        return null;
    }

    private bool Matches(LiveContactAnchor anchor) => ready && draw == anchor.Draw && live.Body == anchor.Body;

    public ContactFrame? Frame(LiveContactAnchor anchor) =>
        Matches(anchor) ? anchor.Triangle.At(live.Pose.Bones, live.Pose.World) : null;

    /// <summary>After animation, on the same thread as Update. Reads bones only and never starts a model read.</summary>
    public ContactFrame? RefreshFrame(nint address, LiveContactAnchor anchor) =>
        address != 0 && address == current && Matches(anchor) && capture.DrawSignature(address) == draw &&
        capture.Pose(address, anchor.Body, live.Pose) ? anchor.Triangle.At(live.Pose.Bones, live.Pose.World) : null;
}
