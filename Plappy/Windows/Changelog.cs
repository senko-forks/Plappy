namespace Plappy.Windows;

/// <summary>One change; a highlight is one of the main changes of its release.</summary>
internal sealed record ChangelogEntry(string Text, bool Highlight);

internal sealed record ChangelogRelease(string Version, IReadOnlyList<ChangelogEntry> Entries);

/// <summary>
/// What changed in each release, newest first; <see cref="ChangelogWindow"/> shows it. No game access: the offline tests compile this file, and
/// check that the newest release is the csproj's version.
/// </summary>
internal static class Changelog
{
    public static IReadOnlyList<ChangelogRelease> Releases { get; } =
    [
        new("1.1.4",
        [
            Highlight("Partners stay in place when you switch chair animations or a character redraws."),
            Entry("Plappy keeps your previous preview if saving a replacement fails. Deleting an animation keeps any preview that other animations still use."),
            Entry("Resetting roles while the mod scan is unavailable keeps your saved placements and poses."),
            Entry("Playlist countdowns now show the last second until the wait ends."),
        ]),
        new("1.1.3",
        [
            Highlight("LivePose opens in Reach. Drag or rotate hands and feet, or select a joint on the Bones overlay to rotate it."),
            Entry("Pose edits clear when playback ends. Save pose with placement brings them back only when you play that role through Plappy."),
            Highlight("Use Place hand on body in LivePose to hold a hand against a moving spot on your character, a Plappy partner, or your target. Each hand can hold a separate spot."),
            Entry("Plappy leaves the previous seat when starting an emote that requires standing."),
            Entry("Simple Heels movement is kept when local looping playback takes over after a redraw."),
            Entry("Both partner pickers clear MCDF paths whose files are missing."),
        ]),
        new("1.1.2",
        [
            Highlight("Move your partners during a shared animation: under Move, pick yourself, a partner by name, or All. Whoever started it and each partner you move need this version. To keep partners from moving you, turn off Line up with Simple Heels in the settings."),
            Highlight("Chair animations use a real chair: stand near a seat, and everyone in a chair role sits down on it. The others line up with whoever started the animation. Without a seat nearby, it plays on the ground as before."),
            Highlight("Many more partner animations are found, above all in big compilation packs and in mods that put both roles into their options. Fewer solo poses are listed as partner ones."),
            Highlight("Better automatic picks: who faces which way, and who gives, who receives and where for a DPS. Standing hugs and kisses that would overlap are moved apart. What you set under Edit roles stays."),
            Entry("New setting: Show Move for loops outside Plappy. A small overlay lets you move and turn yourself with Simple Heels when you start a looping emote, sit or lie down without Plappy. It is off at first."),
            Entry("The sensitivity slider for moving now starts at 30 % and goes up to 100 %."),
            Entry("Droplets land on the control panel when someone in the animation climaxes. This needs a coming update of Slappy & Grabby."),
            Entry("Plappy has an icon."),
            Entry("Fixed: Partners could be out of step after a climax from Slappy & Grabby."),
            Entry("Fixed: Moving could stay blocked when the game missed the emote at the start of an animation."),
            Entry("Fixed: With mods that come in versions for different body sizes, the two roles could play different versions."),
        ]),
        new("1.1.1",
        [
            Highlight("Hotfix for consent in GPose."),
        ]),
        new("1.1.0",
        [
            Highlight("In GPose, pick who plays each role: you, anyone in the scene, or a partner Plappy adds. You don't have to take a role yourself."),
            Highlight("New partners in GPose: a copy of you or your target, a preset (a name with a Penumbra collection, a Glamourer design and a Customize+ profile), or a character from an MCDF file. Set up presets in the settings. Presets from Instant Edit are listed too."),
            Highlight("In GPose, partners stay when an animation ends, and the next one uses them again. Remove them in the list under Play here, or leave GPose. Outside GPose they leave with the animation, unless you added them with the add-partner button."),
            Highlight("Partners outside GPose too: pick On my screen in the roles, or the add-partner button above the tiles, and play any animation with someone only you see. Bring them over, move them with the Move button, and remove them when you're done."),
            Highlight("A new look: animation tiles as cards that light up under the mouse, a heart on the one that plays, a softer sidebar and search, and the details in cards."),
            Highlight("While an animation plays, a small control panel takes the library's place: stop, speed, and a pad, a lever and a dial to move and turn people. It keeps its own spot on screen, and the library comes back when the animation ends."),
            Highlight("A playlist: queue animations with a timer each, and the next one starts as the running animation loops, not in the middle. Everyone taking part can add to it, and an entry that leaves someone out says so. Build one with nothing playing too, and save playlists to use again."),
            Highlight("The control panel has Slappy & Grabby's controls: start and end a DPS between two people, and press the heart's buttons."),
            Highlight("Speed: a running animation can play at 25 % to 200 %. With partners, everyone needs this version. While a DPS of yours runs, the same slider sets Slappy & Grabby's DPS speed and goes down to 0 %."),
            Highlight("Roles are picked with sliders: everyone has one, and dragging it onto a role moves whoever was there out of the way."),
            Entry("Props that come with an animation follow its speed, and are back in step with the body right after a redraw."),
            Entry("With partners, an emote that plays once can be sped up but not slowed down. Alone and in GPose it can go slower too."),
            Entry("An emote that plays once repeats cleanly: it starts once per round, and alone or in GPose the next round begins as soon as it has run out."),
            Entry("Fixed: In GPose, an emote that plays once could stand still on your own character after its first round, above all when you had done that emote before entering GPose."),
            Entry("Fixed: With Instant Pose loaded, an animation on one character ran behind after a redraw in GPose."),
            Entry("The animation's speed and Slappy & Grabby's DPS speed now work together: Slappy's goes on top of the animation's."),
            Highlight("Plappy now needs Slappy & Grabby 0.1.1934 or newer, for playing with others, for DPS and for the control panel's buttons."),
            Entry("Mute the animation's sounds now mutes for everyone: everybody taking part, and people watching through a sync plugin."),
            Entry("The DPS speed you set in Slappy & Grabby is kept when one animation goes straight on to the next."),
            Entry("Alone and in GPose, going straight from one animation to the next makes people vanish once, not twice."),
            Entry("The Move button works in GPose too: pick anyone in the animation and drag them. Moving someone with a posing plugin is kept as well. Both (or Everyone) moves the whole group."),
            Entry("A sensitivity slider under the pad, the lever and the dial sets how far they move and turn."),
            Entry("In the settings, Each folder under Partner folders lets you say how many people each of your Penumbra folders holds."),
            Entry("In GPose, Save places keeps where everyone stands with the animation."),
            Entry("In GPose, the cast stays as you pick another animation."),
            Entry("Your library is there right away after a restart: Plappy keeps what it read from your mods and only reads the ones that changed."),
            Entry("A short loss of Slappy & Grabby's connection no longer ends a running animation."),
            Entry("Fixed: A prop that comes with an animation could circle the player or move wrongly when the animation's mod wasn't switched on in Penumbra, or another mod used the same prop. The prop's own skeleton and motion were left out."),
            Entry("Fixed: Two people on the same Penumbra collection could both play the same role."),
            Entry("Fixed: The settings showed \"Picture taken at\" a hundred times too high (3500 % for 35 %)."),
            Entry("Fixed: When a partner left during an animation, someone else who took their place in the game could be redrawn or posed on your screen as it ended."),
            Entry("Fixed: Characters were redrawn every two seconds during an animation whose mod lists an effect or prop file it doesn't have. It could happen for only one of the partners."),
            Entry("Fixed: With an animation from a very large mod picked, the game could stutter once a second."),
            Entry("Fixed: In GPose, a character stood in the plain idle after an animation instead of the idle pose it had before."),
            Entry("Fixed: An option set with Penumbra's temporary settings, as a Glamourer design does, was ignored when picking which version of an animation plays."),
            Entry("Fixed: Taking preview pictures could skip every second animation, and some animations never got one."),
            Entry("Fixed: A preview picture could be taken with someone cut off by the edge of the screen. Plappy now asks you to move the camera back instead."),
            Entry("Fixed: Switching a mod or one of its options off while its animation played could leave someone on another mod's animation after their next redraw."),
            Entry("Fixed: When an animation couldn't play on your side, for example without a skeleton mod it needs, you weren't told why."),
            Entry("Fixed: A repeating animation could drift apart between you and your partner over a long time."),
            Entry("Fixed: Opening GPose during an animation with a DPS could restart it on your GPose copies."),
            Entry("Fixed: With three or more people, a place you saved while joining could keep an animation from starting when someone else started it."),
            Entry("Fixed: A changed client of someone you play with could swap the running animation for another one without you being asked again."),
            Entry("Fixed: One motion put on several emotes was listed as pairs of them instead of one person's animation."),
            Entry("Fixed: Some solo animations were listed as partner ones, for example because an option says where a limb is (\"Hands Behind Back\")."),
        ]),
        new("1.0.2",
        [
            Highlight("A new All animations view lists every animation in one place. Search switches to it and also finds animations by their Penumbra folder, the mod's folder and the names of its options."),
            Highlight("Big animation packs no longer lose animations: everything in them is listed, and emotes that don't pair up become animations of their own."),
            Highlight("New setting: Mute the animation's sounds. Only you hear the silence: sync plugins don't send it to others."),
            Highlight("DPS speed control and the climax work during Plappy animations. This needs the latest Slappy & Grabby; with older versions they work from about 5 seconds in."),
            Entry("The option you have enabled in your Penumbra collection is played, including a version without sounds."),
            Entry("A one-shot emote, such as a clap, rejoins the animation in step when it ends."),
            Entry("Switching to another looping emote no longer interrupts Plappy."),
            Entry("Fixed: With Simple Heels, your height built up after sitting or sitting on the ground."),
            Entry("Fixed: With Simple Heels, offsets could grow without limit. They now stay within 4 m up or down, and 8 m to the side."),
            Entry("Fixed: Saved positions didn't use the pose's shoe height. Positions saved in 1.0.1 while sitting in heels now come back lower by the shoe height."),
        ]),
        new("1.0.1",
        [
            Highlight("Many more partner animations are found: Plappy now goes by your Penumbra folders too (2P, 3P and so on), not only by the mods' names. Set yours under Partner folders in the settings."),
            Highlight("Without a chair or bed, or without the emote unlocked, your character sits on the ground and the animation plays there, so people around you see it too."),
            Highlight("Partners who would face away from each other are turned around automatically. Change it with Facing under Edit roles."),
            Entry("Roles are guessed better: a pair split over two mods, or a male and a female version on one emote. If a mod has a role on several emotes, you can pick which one plays."),
            Entry("The partner list shows whoever can take part first, and says what the others need. Playing with others needs Slappy & Grabby 0.1.1874 or newer."),
            Entry("Fixed: Moving yourself with Simple Heels moved your partners too."),
            Entry("Fixed: Some emotes you have unlocked weren't found."),
        ]),
        new("1.0.0",
        [
            Highlight("The first version: a library of the partner animations in your Penumbra mods, with moving previews, favorites, categories and search."),
            Highlight("Play one with your partners: lined up, and started at the same moment for everyone. This needs Slappy & Grabby on both sides."),
            Highlight("Play one in GPose with partners Plappy adds there."),
            Entry("If your partner doesn't have the mod, the sync plugin you both use sends them the animation."),
            Entry("An animation can start Slappy & Grabby's DPS and end it when it ends. Plappy picks who gives and who receives, or you set it under Edit roles."),
            Entry("Move and turn your character with arrows and a ring, and keep the position with the animation. This needs Simple Heels."),
        ]),
    ];

    private static ChangelogEntry Entry(string text) => new(text, false);

    private static ChangelogEntry Highlight(string text) => new(text, true);
}
