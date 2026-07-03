using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using Microsoft.Extensions.Logging;
using CounterStrikeSharp.API.Modules.Utils;

namespace NadeFollowCamera;

public class NadeFollowCameraPlugin : BasePlugin
{
    public override string ModuleName => "NadeFollowCamera";
    public override string ModuleVersion => "0.1.0";
    public override string ModuleAuthor => "@staticvalley";
    public override string ModuleDescription => "follow thrown grenades with camera when pressing reload";

    // player slot -> last spawned grenade projectile handle
    private readonly Dictionary<int, CBaseCSGrenadeProjectile> _lastGrenade = new Dictionary<int, CBaseCSGrenadeProjectile>();
    // player slot -> player is actively following grenade trajectory
    private readonly HashSet<int> _isFollowing = new HashSet<int>();
    // player slot -> grenade camera handle
    // !TODO: implement grenade camera
    private readonly Dictionary<int, CPointCamera> _followCameras = new Dictionary<int, CPointCamera>();
    
    // grenade projectile entity names
    private static readonly string[] _grenadeClasses =
    {
        "hegrenade_projectile",
        "smokegrenade_projectile",
        "flashbang_projectile",
        "molotov_projectile",
        "decoy_projectile"
    };

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnEntitySpawned>(OnEntitySpawned);
        RegisterListener<Listeners.OnPlayerButtonsChanged>(OnPlayerButtonsChanged);
        Logger.LogInformation("[NadeFollowCamera] plugin loaded successfully.");
    }

    private void OnEntitySpawned(CEntityInstance entity)
    {
        // not one of the grenade types
        if (!_grenadeClasses.Contains(entity.DesignerName)) return;

        Server.NextFrame(() =>
        {
            // get projectile handle
            var grenade = new CBaseCSGrenadeProjectile(entity.Handle);
            if (!grenade.IsValid) return;

            // get player pawn that threw grenade
            var thrower = grenade.Thrower?.Value;
            if (thrower == null || !thrower.IsValid) return;
            
            // get base player controller from pawn
            var baseController = thrower.Controller?.Value;
            if (baseController == null || !baseController.IsValid) return;

            //  get player controller from base controller for player slot
            var controller = new CCSPlayerController(baseController.Handle);

            // save last grenade for this player
            _lastGrenade[controller.Slot] = grenade;

            Logger.LogInformation("[NadeFollowCamera] grenade thrown by player {0} (slot {1}), grenade type {2}", controller.PlayerName, controller.Slot, entity.DesignerName);
        });
    }

    private void OnPlayerButtonsChanged(CCSPlayerController player, PlayerButtons pressed, PlayerButtons released)
    {
        // get player pawn
        if (!player.IsValid) return;
        var pawn = player.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid) return;

        /*
         * get player slot
         * slots are 1 indexed
         * https://docs.cssharp.dev/docs/guides/referencing-players.html
        */
        int slot = player.Slot;

        if ((pressed & PlayerButtons.Reload) != 0)
        {
            // reload is being pressed
            // get last grenade thrown for player and start following it
            if (_lastGrenade.TryGetValue(slot, out var nade) && nade.IsValid)
            {
                // !TODO start following grenade
            }
        }
        else if ((released & PlayerButtons.Reload) != 0)
        {
            // reload is being released
            if (_isFollowing.Contains(slot))
            {
                // !TODO stop following grenade
            }
        }
    }

    [GameEventHandler]
    public HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        _lastGrenade.Clear();
        _isFollowing.Clear();
        return HookResult.Continue;
    }
}
