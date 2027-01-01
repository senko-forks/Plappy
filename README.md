# Plappy

A Dalamud plugin for partner animations. It finds the ones in your Penumbra mods, shows them in a library, and plays them on you and your partners at once: lined up and in time.

## Install

1. In Dalamud, open `/xlsettings`, go to **Experimental**, and add this under **Custom Plugin Repositories**:

   ```text
   https://raw.githubusercontent.com/link-0402/DalamudPlugins/main/repo.json
   ```

2. Save, then install **Plappy** from `/xlplugins`.
3. Open it with `/plappy`.

| Works with | For |
| --- | --- |
| [Penumbra](https://github.com/xivdev/Penumbra) | Required: your animation mods |
| [Slappy & Grabby](https://github.com/CandyAppleUwU/SlappyGrabby) 0.1.1934 or newer | Playing with others (you both need it), and DPS |
| Simple Heels | Lining up, moving yourself and moving partners in shared animations |
| Glamourer, Customize+ | The looks of partners Plappy adds |

## Features

- **Library:** moving previews, favorites, categories and search. Plappy guesses which files belong together; what it gets wrong you can set by hand.
- **With others:** pick an animation, drag everyone's slider onto their role, and it starts for everyone at the same moment.
- **While it plays:** a small control panel takes the library's place and keeps its own spot on screen: stop, speed (25 % to 200 %, or Slappy & Grabby's DPS speed from 0 % while a DPS of yours runs), a pad, a lever and a dial to move and turn people, Slappy & Grabby's DPS and heart, and the playlist. The library comes back when the animation ends.
- **Playlist:** queue animations with a timer each. When a timer is out, the next one starts as the running animation loops, not in the middle. Everyone taking part can add to it, you can build one with nothing playing, and save playlists to use again.
- **In GPose:** pick who plays each role: you, someone in the scene from your party or friend list, or a partner Plappy adds. A new partner is a copy of you, a preset (a name with a Penumbra collection, a Glamourer design and a Customize+ profile), or a character from an MCDF file. Partners stay until you remove them or leave GPose. Move them with the **Move** button or a posing plugin, and **Save places** keeps where everyone stands with the animation.
- **Partners outside GPose:** pick **On my screen** in the roles, or the add-partner button above the tiles, to play with partners only you see. You play your role for real, they come from the same sources as in GPose, and you can bring them over, move and remove them. A partner that came with an animation leaves when it ends; one you added with the button stays until you remove them, change zones or open GPose. Slappy & Grabby's DPS works with them too.
- **DPS:** an animation can start Slappy & Grabby's DPS and end it when it ends. Plappy picks who gives and who receives, or you set it under **Edit roles**.
- **Position** lets you move and turn with the pad, lever, dial or in-world handles. You can save your own position with the animation.
- **Lock movement** is in **Now Playing → Move**. Turn it on to prevent accidental movement from stopping playback outside GPose. Plappy's placement controls still work, and the switch remembers your choice.
- Ending playback outside GPose also ends the vanilla emote or pose loop for your role and returns your character to idle.
- **LivePose** opens in **Reach** outside GPose. Enable LivePose in Simple Heels and open **Move → LivePose** or type `/plappy pose`. Pick a hand or foot. **Drag** moves it with the arrows while APE bends the arm or leg. **Rotate** turns the hand or foot with the rings.
- **Bones** shows clickable joints on your character. Filter by body, face or hair. Click a dot to select a joint and drag a ring to rotate it. Click overlapping dots again to cycle through them.
- Bone edits clear when playback stops. **Save pose with placement** stores the rotations in Plappy for your role and placement in this animation. Plappy restores them on replay. Playing the emote elsewhere leaves them off. To remove a saved pose, choose **Clear pose** and save it with placement again.
- **Hand contact** follows a spot on a moving body. In **Reach → Drag**, select a hand, choose **Your body**, a Plappy partner, or your targeted character, then choose **Place hand on body** and click skin or clothing. APE fits the palm and fingers to the surface. The hold continues with the window closed and ends with playback. Hand contacts are temporary. **Release hand** returns that hand to its animated pose.
- During a shared Plappy animation, contacts on yourself or another participant are shared automatically when everyone has a compatible Plappy. Each client uses Heels LivePose and APE to follow the selected spot on its own copy of the character. The clicked skin or clothing must match there. Contacts on cast actors and characters outside the shared animation stay local.
- **Move outside Plappy** is optional. In `/plappy settings` under **Playing**, enable **Show Move for loops outside Plappy**. When you start a looping emote, sit or lie down, a small overlay lets you move and turn yourself with Simple Heels. Drag its background to reposition it. Close it to hide it for the current loop.

## Playing with others

1. Connect to each other in Slappy, and stand within 4 m of each other.
2. Pick an animation, your role, and who takes the others.
3. Your partner is asked, unless their **Animation Sync** permission in Slappy already answers. A DPS is asked for separately.

While the animation plays, open **Move** and choose **Self**, a partner by name, or **All**. With several partners, **Partners** moves them together while you stay put. **All** turns the group around you. Anyone taking part can use these controls.

The host and each partner you move need an updated Plappy. Partners need **Line up with Simple Heels** enabled and must be sitting, lying down or in a looping emote. Turn that setting off to prevent partners from moving you. These temporary offsets end with the animation.

If your partner doesn't have the mod, the sync plugin you both use sends them the animation. Plappy itself never sends a file. Walking or jumping stops the animation for everyone when movement is unlocked. Adjusting positions with **Move** keeps it playing. Nothing plays in combat, in PvP, or while you're busy.

For chair animations, stand near the seat you want. With **Use your real emotes and poses** on, each player in a chair role automatically uses `/sit`. The game picks the nearest usable seat, and Plappy lines the partners up with whoever started the animation. If you're already seated, you keep your chair.

People around you see the animation too, through the same sync plugins. If the game finds no seat, or you need a bed or an emote you don't have, the animation plays on a ground sit.

## Commands

| Command | What it does |
| --- | --- |
| `/plappy` | Opens or closes Plappy's window: the library, or while an animation plays whichever of library and control panel you had last |
| `/plappy stop` | Ends what plays |
| `/plappy move` | Opens the position controls for you and your partners |
| `/plappy pose` | Opens the LivePose bone editor for your character |
| `/plappy settings` | Opens the settings |

## Building

Clone with submodules, then `dotnet build Plappy/Plappy.csproj`. Tests: `dotnet run --project Plappy.Tests`.

## License

GPL-3.0. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for what it builds on.
