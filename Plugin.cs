using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Sharpie;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/sharpie";

    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objects { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IDalamudPluginInterface Interface { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IDataManager Data { get; private set; } = null!;
    [PluginService] internal static ITargetManager Targets { get; private set; } = null!;
    [PluginService] internal static ITextureProvider Textures { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;

    private readonly SkinOverlay overlay;
    private readonly SharpieUi ui;
    private readonly PlayerSyncGuests guests;
    private readonly StampSync sync;
    private bool windowOpen = true;
    private ulong pendingStamp;
    private StampDesign? pendingDesign;
    private ulong pendingClear;
    private ulong pendingUndo;
    private bool pendingClearAll;

    public Plugin()
    {
        PenumbraPaths.Bind(Interface);
        var picker = new BodyPicker(Data, Log);
        overlay = new SkinOverlay(Objects, Data, Log, picker, CharacterHash.Of);
        guests = new PlayerSyncGuests(Interface, Objects);
        sync = new StampSync(Log, Interface.GetPluginConfigDirectory());
        ui = new SharpieUi(Textures, overlay, picker, GameGui);

        Commands.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Sharpie. Stamp a nearby player, or clear the stamp.",
        });

        Framework.Update += OnUpdate;
        ClientState.TerritoryChanged += OnTerritoryChanged;
        ClientState.Logout += OnLogout;
        Interface.UiBuilder.Draw += Draw;
        Interface.UiBuilder.OpenMainUi += OpenMainUi;
        Interface.UiBuilder.OpenConfigUi += OpenConfigUi;
        Log.Information("Sharpie is on. /sharpie opens the stamp window.");
        Chat.Print("Sharpie: /sharpie. Nearby PlayerSync pairs with Sharpie can see stamps. Clear puts the skin back.");
    }

    public void Dispose()
    {
        Interface.UiBuilder.Draw -= Draw;
        Interface.UiBuilder.OpenMainUi -= OpenMainUi;
        Interface.UiBuilder.OpenConfigUi -= OpenConfigUi;
        ClientState.Logout -= OnLogout;
        ClientState.TerritoryChanged -= OnTerritoryChanged;
        Framework.Update -= OnUpdate;
        Commands.RemoveHandler(CommandName);
        ui.Dispose();
        sync.Dispose();
        overlay.Dispose();
    }

    private void OnCommand(string command, string args)
    {
        windowOpen = !windowOpen;
    }

    private void OpenMainUi() => windowOpen = true;

    private void OpenConfigUi() => windowOpen = true;

    private void OnUpdate(IFramework framework)
    {
        guests.Refresh();
        var self = Objects.LocalPlayer is IPlayerCharacter local ? CharacterHash.Of(local) : "";
        sync.SetPresence(self, guests.NearbyHashes());

        if (pendingClearAll)
        {
            pendingClearAll = false;
            pendingStamp = 0;
            pendingDesign = null;
            pendingClear = 0;
            pendingUndo = 0;
            overlay.ClearAll();
            sync.ClearAll();
        }
        else if (pendingClear != 0)
        {
            var id = pendingClear;
            pendingClear = 0;
            var selfId = Objects.LocalPlayer?.GameObjectId ?? 0;
            var wipeSelf = id != 0 && id == selfId;
            var hash = overlay.HashOf(id);
            if (hash.Length == 0 && wipeSelf && Objects.LocalPlayer is IPlayerCharacter selfPlayer)
                hash = CharacterHash.Of(selfPlayer);
            overlay.Clear(id, wipeSelf);
            if (hash.Length > 0)
            {
                sync.ClearTarget(hash);
                if (wipeSelf)
                    sync.HideRemotesOn(hash);
            }
        }
        else if (pendingUndo != 0)
        {
            var id = pendingUndo;
            pendingUndo = 0;
            var hash = overlay.HashOf(id);
            var left = overlay.UndoLast(id);
            if (hash.Length == 0)
                hash = overlay.HashOf(id);
            if (hash.Length > 0 && left == 0)
                sync.ClearTarget(hash);
            else if (left > 0)
                sync.Push(hash.Length > 0 ? hash : overlay.HashOf(id), overlay.LocalLayers(id));
        }

        if (pendingStamp != 0)
        {
            var id = pendingStamp;
            pendingStamp = 0;
            if (pendingDesign != null && Objects.SearchById(id) is ICharacter character)
            {
                overlay.Stamp(character, pendingDesign);
                if (overlay.HasLocal(id))
                    sync.Push(overlay.HashOf(id), overlay.LocalLayers(id));
            }

            pendingDesign = null;
        }

        while (sync.TryTakeBad(out var badHash))
        {
            var id = overlay.IdOf(badHash);
            if (id == 0)
            {
                foreach (var obj in Objects)
                {
                    if (obj is IPlayerCharacter player && CharacterHash.Of(player) == badHash)
                    {
                        id = player.GameObjectId;
                        break;
                    }
                }
            }

            if (id == 0)
                continue;

            var left = overlay.DropBad(id);
            if (left == 0)
                sync.ClearTarget(badHash);
            else
                sync.Push(badHash, overlay.LocalLayers(id));
        }

        overlay.Tick();
        sync.Apply(overlay, Objects);
    }

    private void OnTerritoryChanged(uint territory)
    {
        pendingClearAll = true;
    }

    private void OnLogout(int type, int code)
    {
        pendingClearAll = true;
    }

    private void Draw()
    {
        ui.Draw(
            ref windowOpen,
            overlay,
            Objects,
            Targets,
            guests.Status + " " + sync.Status,
            (id, design) =>
            {
                pendingStamp = id;
                pendingDesign = design;
            },
            id => pendingClear = id,
            id => pendingUndo = id);
    }
}
