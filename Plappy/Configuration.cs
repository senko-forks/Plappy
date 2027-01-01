using Dalamud.Configuration;

namespace Plappy;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public const float MinTile = 110, MaxTile = 260;
    public const float MinMoveSensitivity = .1f, DefaultMoveSensitivity = .3f, MaxMoveSensitivity = 1;

    public int Version { get; set; } = 1;

    public float Tile { get; set; } = 150;
    public float Sidebar { get; set; } = 170;
    public float Details { get; set; } = 300;

    /// <summary>Move the wireframes all the time, rather than only under the mouse.</summary>
    public bool MoveWires { get; set; }

    /// <summary>Do the emote or pose for real when you have it, so people without Plappy see it too.</summary>
    public bool RealEmotes { get; set; } = true;

    /// <summary>Start an emote that plays once over and over, rather than end with it. Whoever starts it decides for everyone.</summary>
    public bool Repeat { get; set; }

    /// <summary>Move onto the host's spot with Simple Heels, so everyone sees you there.</summary>
    public bool LineUp { get; set; } = true;

    /// <summary>Show the small Move controls for loops started outside Plappy.</summary>
    public bool MoveOverlay { get; set; }

    /// <summary>Pick the DPS that goes with an animation from its clips, unless it was set by hand.</summary>
    public bool AutoDps { get; set; } = true;

    /// <summary>Play animations without the sounds their mods bring. Kept in <see cref="Library.SilentSound"/>, where the files are put together.</summary>
    public bool MuteSounds { get => Library.SilentSound.On; set => Library.SilentSound.On = value; }

    /// <summary>The folders in Penumbra's mod list with partner animations, commas between them, a # where the number of people is.</summary>
    public string PartnerFolders { get; set; } = Library.PeopleHint.Default;

    /// <summary>
    /// What the user said folders of Penumbra's mod list hold, by their path: 1 one person, 0 partners, 2 and up that many. A folder that
    /// isn't here goes by <see cref="PartnerFolders"/>.
    /// </summary>
    public Dictionary<string, int> FolderPeople { get; set; } = [];

    /// <summary>How far the panel's pad, lever and dial move and turn, as a fraction of full travel.</summary>
    public float MoveSensitivity
    {
        get;
        set => field = Math.Clamp(value, MinMoveSensitivity, MaxMoveSensitivity);
    } = DefaultMoveSensitivity;

    public bool KeepPositions { get; set; }

    public bool LockMovement { get; set; }

    /// <summary>The Glamourer design a copy of you wears; empty for the look it was copied with.</summary>
    public Guid Design { get; set; }

    /// <summary>The MCDF files last picked for a partner in GPose (<see cref="Library.RecentFiles"/>).</summary>
    public List<string> RecentMcdf { get; set; } = [];

    /// <summary>Where in the clip a picture is taken, from 0 to 1.</summary>
    public float PictureAt { get; set; } = .35f;

    /// <summary>Seconds hair and clothes get to settle before a picture.</summary>
    public float PictureWait { get; set; } = .8f;
}
