using System.Numerics;
using Dalamud.Configuration;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using LinkUi;
using Plappy.Game;
using Plappy.Library;
using Plappy.Testing;
using Plappy.Windows;
using Plappy.Windows.Fancy;

namespace Plappy;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/plappy";
    // The config's own folder and file name, not the plugin's InternalName: the
    // fork installs as AntiRacistPlappy but keeps the original Plappy config.
    private const string ConfigName = "Plappy";
    private static string ConfigRoot { get; set; } = string.Empty;
    private static PluginConfigurations Configs => new(ConfigRoot);
    internal static string ConfigDirectory => Configs.GetDirectory(ConfigName);
    private static string ConfigFilePath => Path.Combine(ConfigRoot, ConfigName + ".json");
    private static readonly Vector4 Accent = new(.93f, .45f, .62f, 1);

    private readonly IDalamudPluginInterface pi;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly INotificationManager notifications;
    private readonly IPluginLog log;
    private readonly LinkUiHost host;
    private readonly WindowSystem windows = new("Plappy");
    private readonly PenumbraLink penumbra;
    private readonly ModLibrary mods;
    private readonly SlappyLink slappy;
    private readonly TimelineSpeed timelines;
    private readonly ActorPlayer player;
    private readonly Cast cast;
    private readonly Director director;
    private readonly WireMaker wires;
    private readonly Pictures pictures;
    private readonly PictureJob job;
    private readonly PlayQueue queue;
    private readonly LibraryWindow library;
    private readonly SettingsWindow settings;
    private readonly PositionWindow position;
    private readonly PlayingControl playing;
    private readonly BridgeTools? bridge;

    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IFramework framework, IClientState client, IObjectTable objects, IDataManager data, IGameInteropProvider interop,
        IGamepadState gamepad, ITextureProvider textures, ITextureReadbackProvider readback, IGameGui gui,
        ICondition conditions, INotificationManager notifications, IPluginLog log)
    {
        (this.pi, this.commands, this.framework, this.notifications, this.log) = (pi, commands, framework, notifications, log);
        ConfigRoot = pi.ConfigFile.DirectoryName!;
        var config = Configs.LoadForType<Configuration>(ConfigName) ?? new Configuration();
        var folder = ConfigDirectory;
        void Save() => Configs.Save(config, ConfigName, pi.WorkingPluginId);

        var store = new LibraryStore(Path.Combine(folder, "library.json"));
        store.Load();
        var playlists = new PlaylistBook(Path.Combine(folder, "playlists.json"));
        playlists.Load();
        var book = new EmoteBook(data, log);
        penumbra = new PenumbraLink(pi, log);
        SilentSound.Root = () => penumbra.Root;
        mods = new ModLibrary(Path.Combine(folder, "scan-cache.json"), config, penumbra, framework, log);
        slappy = new SlappyLink(pi, log);
        var heels = new HeelsLink(pi, commands);
        var glamourer = new GlamourerLink(pi, log);
        timelines = new TimelineSpeed(interop, log);
        player = new ActorPlayer(objects, slappy, timelines, log);
        var presets = new PresetBook(Path.Combine(folder, "partner-presets.json"), Path.Combine(folder, "..", "InstantEdit", "partner-presets.json"));
        var sizes = new SizesLink(pi, log);
        cast = new Cast(config, presets, new PartnerSpawner(client, conditions, interop, log), penumbra, mods, glamourer, sizes, player, objects, client, log);
        director = new Director(config, store, book, penumbra, mods, slappy, heels, cast, player, new GroundSit(book, penumbra, data, log), new MoveKeys(gamepad), objects, client, conditions, log);
        wires = new WireMaker(Path.Combine(folder, "wireframes"), director, penumbra, mods, data, player, log);
        pictures = new Pictures(Path.Combine(folder, "pictures"), textures);
        job = new PictureJob(config, director, wires, player, pictures, store, gui, textures, readback, client, log);
        var starter = new Starter(config, store, mods, wires, director, slappy, player, () => client.IsGPosing);
        queue = new PlayQueue(director, starter, job, (e, text) => log.Error(e, text));

        host = new LinkUiHost(ConfigurablePluginInterface.Wrap(pi, ConfigRoot, ConfigName), log, new LinkUiOptions(Accent, FontAwesomeIcon.UserFriends));
        Hearts.Load(textures);
        settings = new SettingsWindow(config, Save, mods.Changed, () => mods.Folders, glamourer, slappy, heels,
            new PresetEditor(presets, cast, penumbra, glamourer, sizes, () => objects.LocalPlayer?.Name.TextValue));
        position = new PositionWindow(director);
        var changelog = new ChangelogWindow();
        var control = new QueueControl(queue, playlists, store, director);
        var panel = new SlappyPanel(director, slappy);
        playing = new PlayingControl(config, Save, director,panel, job, position, control);
        library = new LibraryWindow(config, Save, settings, position, changelog, store, mods, director, cast, presets, slappy, penumbra, wires, pictures, job, playing, starter, control, playlists,
            () => client.IsGPosing, log);
        // The library first: it decides which of the two is open.
        windows.AddWindow(library);
        windows.AddWindow(playing.Panel);
        windows.AddWindow(settings);
        windows.AddWindow(position);
        windows.AddWindow(new MoveOverlay(config, director, playing, job, gui));
        windows.AddWindow(changelog);
        host.Draw += windows.Draw;
        // GPose is where the pictures are taken; the job hides the game's UI, which would take Plappy's windows with it.
        pi.UiBuilder.DisableGposeUiHide = true;
        pi.UiBuilder.DisableUserUiHide = true;
        pi.UiBuilder.OpenMainUi += playing.Toggle;
        pi.UiBuilder.OpenConfigUi += settings.Toggle;

        penumbra.LibraryChanged += mods.Changed;
        mods.Scanned += (found, words) =>
        {
            store.SetFound(found, words);
            wires.Forget();
        };
        penumbra.FolderRenamed += (from, to) => framework.RunOnFrameworkThread(() =>
        {
            store.MoveMod(from, to);
            store.Save();
            playlists.MoveMod(from, to);
            queue.MoveMod(from, to);
        });
        slappy.Received += director.Receive;
        director.Notice += Tell;
        queue.Notice += Tell;
        framework.Update += Tick;
        commands.AddHandler(Command, new CommandInfo((_, arguments) =>
        {
            switch (arguments.Trim().ToLowerInvariant())
            {
                case "stop": director.Stop(); break;
                case "settings": settings.Toggle(); break;
                case "move": position.Toggle(); break;
                default: playing.Toggle(); break;
            }
        }) { HelpMessage = "Open the partner animation library. \"/plappy stop\" ends what plays, \"/plappy move\" moves your character." });
        mods.Start();
        if (!pi.IsDev)
            return;
        var preview = new PreviewWindow();
        windows.AddWindow(preview);
        windows.AddWindow(preview.Panel);
        bridge = new BridgeTools(pi, framework, log, config, director, cast, presets, store, wires, job, player, penumbra, glamourer, sizes, objects, client) { Preview = new UiPreview(preview), Mods = mods, Queue = queue, Slappy = slappy, Panel = panel };
    }

    /// <summary>For someone who only said yes at Slappy's prompt, and has no window of Plappy's open to read it in.</summary>
    private void Tell(string text, bool problem)
    {
        if (!playing.Seen)
            notifications.AddNotification(new Notification { Title = "Plappy", Content = text, Type = problem ? NotificationType.Warning : NotificationType.Info });
    }

    private void Tick(IFramework _)
    {
        director.LookAgain();
        try
        {
            mods.Tick();
            director.ObserveMoveLoop();
            director.Tick();
            queue.Tick();
            wires.Tick();
            job.Tick();
        }
        catch (Exception e)
        {
            log.Error(e, "Plappy's tick failed.");
        }
        // The game's own update comes next, then the windows.
        director.LookAgain();
    }

    public void Dispose()
    {
        bridge?.Dispose();
        commands.RemoveHandler(Command);
        framework.Update -= Tick;
        slappy.Received -= director.Receive;
        director.Notice -= Tell;
        queue.Notice -= Tell;
        penumbra.LibraryChanged -= mods.Changed;
        pi.UiBuilder.OpenMainUi -= playing.Toggle;
        pi.UiBuilder.OpenConfigUi -= settings.Toggle;
        host.Draw -= windows.Draw;
        windows.RemoveAllWindows();
        Hearts.Dispose();
        job.Dispose();
        director.Stop();
        player.ReleaseAll();
        timelines.Dispose();
        cast.Dispose();
        slappy.Dispose();
        mods.Dispose();
        wires.Dispose();
        pictures.Dispose();
        penumbra.Dispose();
        host.Dispose();
    }
}
