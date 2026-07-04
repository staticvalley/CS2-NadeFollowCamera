using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace NadeFollowCamera;

public class NadeFollowCameraPlugin : BasePlugin
{
    public override string ModuleName => "NadeFollowCamera";
    public override string ModuleVersion => "1.0.0";
    public override string ModuleAuthor => "@staticvalley";
    public override string ModuleDescription => "detached third-person camera that chases a thrown nade while holding reload";

    // distance of freecam from the thrown nade's origin
    private const float _chaseDistance = 240f;
    // vertical offset added to horizontal distance from the nade's origin
    private const float _chaseHeight = 12f;

    // player slot -> last spawned grenade projectile handle
    private readonly Dictionary<int, CBaseCSGrenadeProjectile> _lastGrenade = new();
    // player slot -> player is actively following grenade trajdectory
    private readonly HashSet<int> _isFollowing = new();
    // player slot -> player's current follow state
    private readonly Dictionary<int, FollowState> _followState = new();

    // grenade projectile entity names
    private static readonly string[] _grenadeClasses =
    {
        "hegrenade_projectile",
        "smokegrenade_projectile",
        "flashbang_projectile",
        "molotov_projectile",
        "decoy_projectile"
    };

    // internal state of a player currently following a nade
    private class FollowState
    {
        // player controller of currently thrown nade's thrower
        public CCSPlayerController controller = null!;
        // grenade entity
        public CBaseCSGrenadeProjectile nade = null!;
        // camera entity for chase view
        public CDynamicProp cameraEntity = null!;
        // player pawns original camera origin
        public Vector returnPosition = new();
        // player pawns original camera angles
        public QAngle returnView = new();
    }

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnEntitySpawned>(OnEntitySpawned);
        RegisterListener<Listeners.OnPlayerButtonsChanged>(OnPlayerButtonsChanged);
        RegisterListener<Listeners.OnTick>(OnTick);
        RegisterListener<Listeners.OnClientDisconnect>(OnClientDisconnect);
        Logger.LogInformation("[NadeFollowCamera] plugin loaded successfully.");
    }

    // check new nade entities and store last nade for each player slot
    private void OnEntitySpawned(CEntityInstance entity)
    {
        // gaurd against non-grenade entities
        if (!_grenadeClasses.Contains(entity.DesignerName)) return;

        Server.NextFrame(() =>
        {
            // get grenade projectile entity
            var grenade = new CBaseCSGrenadeProjectile(entity.Handle);
            if (!grenade.IsValid) return;

            // get thrower player pawn
            var thrower = grenade.Thrower?.Value;
            if (thrower == null || !thrower.IsValid) return;

            // get thrower raw controller handle
            var baseController = thrower.Controller?.Value;
            if (baseController == null || !baseController.IsValid) return;

            // convert to CSSPlayerController to get player slot, save last nade thrown
            var controller = new CCSPlayerController(baseController.Handle);
            _lastGrenade[controller.Slot] = grenade;
        });
    }

    // check for `+reload` button interaction to toggle following state
    private void OnPlayerButtonsChanged(CCSPlayerController player, PlayerButtons pressed, PlayerButtons released)
    {
        if (!player.IsValid) return;
        int slot = player.Slot;

        // if `+reload` is pressed
        if ((pressed & PlayerButtons.Reload) != 0)
        {
            // if there is a valid thrown nade for the player slot, start following
            if (_lastGrenade.TryGetValue(slot, out var nade) && nade.IsValid)
            {
                StartFollowing(player, nade);
            }
        }
        else if ((released & PlayerButtons.Reload) != 0)
        {
            // if the player slot was following a nade, stop
            if (_isFollowing.Contains(slot))
            {
                StopFollowing(slot);
            }
        }
    }

    private void StartFollowing(CCSPlayerController controller, CBaseCSGrenadeProjectile nade)
    {
        // guard against already following nade
        int slot = controller.Slot;
        if (_isFollowing.Contains(slot)) return;

        var pawn = controller.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid) return;

        // get current origin and angles for restoration after following
        var origin = pawn.AbsOrigin;
        var angles = pawn.AbsRotation;
        if (origin == null || angles == null) return;

        // create detached camera for following 
    /// <summary>
    /// Creates an invisible, non-colliding prop that we use purely as a floating
    /// camera anchor. This is the same trick used by third-person/freecam plugins
    /// (see spitice/cs2-external-view) -- there's no dedicated "camera" entity type
    /// exposed, so a prop_dynamic with a zeroed-out skeleton and fully transparent
    /// render color is used instead.
    /// </summary>
        var camera = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic");
        if (camera == null) return;

        camera.Spawnflags = 256; // no collision
        camera.DispatchSpawn();

        var skeleton = camera.CBodyComponent?.SceneNode?.GetSkeletonInstance();
        if (skeleton != null)
        {
            skeleton.Scale = 0.0f;
        }
        Utilities.SetStateChanged(camera, "CBaseEntity", "m_CBodyComponent");

        camera.RenderMode = RenderMode_t.kRenderTransAlpha;
        camera.Render = Color.FromArgb(0, 255, 255, 255);
        Utilities.SetStateChanged(camera, "CBaseModelEntity", "m_clrRender");

        // start detached camera at eye height
        var eyePos = pawn.AbsOrigin ?? new Vector();
        camera.Teleport(new Vector(eyePos.X, eyePos.Y, eyePos.Z + 64f), pawn.V_angle, new Vector(0, 0, 0));

        // add follow state for player
        _followState[slot] = new FollowState
        {
            controller = controller,
            nade = nade,
            cameraEntity = camera,
            returnPosition = new Vector(origin.X, origin.Y, origin.Z),
            returnView = new QAngle(angles.X, angles.Y, angles.Z),
        };
        _isFollowing.Add(slot);

        FreezePawn(pawn);
        SetClientCamera(pawn, camera);
    }

    private void StopFollowing(int slot)
    {
        // guard if not following
        if (!_followState.TryGetValue(slot, out var state))
        {
            _isFollowing.Remove(slot);
            return;
        }

        // get player controller for state reset
        var controller = state.controller;
        if (controller != null && controller.IsValid)
        {
            var pawn = controller.PlayerPawn.Value;
            if (pawn != null && pawn.IsValid)
            {
                // reset original state of player before following nade
                RestoreClientCamera(pawn);
                UnfreezePawn(pawn);
                // shouldn't have moved since it was frozen, but teleport for consistency
                pawn.Teleport(state.returnPosition, state.returnView, new Vector(0, 0, 0));
            }
        }

        // cleanup all tracking hashmaps
        if (state.cameraEntity != null && state.cameraEntity.IsValid)
        {
            state.cameraEntity.Remove();
        }
        _isFollowing.Remove(slot);
        _followState.Remove(slot);
    }

    private void OnTick()
    {
        // guard against no players currently following nades
        if (_isFollowing.Count == 0) return;

        foreach (var slot in _isFollowing.ToArray())
        {
            // get follow state
            if (!_followState.TryGetValue(slot, out var state)) continue;

            // nade no longer exists
            if (state.nade == null || !state.nade.IsValid)
            {
                StopFollowing(slot);
                continue;
            }

            var controller = state.controller;
            var pawn = controller?.IsValid == true ? controller.PlayerPawn.Value : null;
            if (controller == null || !controller.IsValid || pawn == null || !pawn.IsValid)
            {
                StopFollowing(slot);
                continue;
            }

            // camera entity no longer exists
            if (state.cameraEntity == null || !state.cameraEntity.IsValid)
            {
                StopFollowing(slot);
                continue;
            }

            var nadeOrigin = state.nade.AbsOrigin;
            if (nadeOrigin == null) continue;

            // get current view angle from the player pawn, calculate detached camera position with it
            var viewAngle = pawn.V_angle ?? new QAngle();
            var offset = CalculateChaseCameraOffset(viewAngle, _chaseDistance);

            var camPos = new Vector(
                nadeOrigin.X + offset.X,
                nadeOrigin.Y + offset.Y,
                nadeOrigin.Z + offset.Z + _chaseHeight // add vertical offset to avoid clipping into ground planes
            );

            // get velocity of nade for clean interpolation
            var nadeVelocity = state.nade.AbsVelocity ?? new Vector(0, 0, 0);

            // teleport follow camera entity
            state.cameraEntity.Teleport(camPos, viewAngle, nadeVelocity);
        }
    }

    private void OnClientDisconnect(int slot)
    {
        _lastGrenade.Remove(slot);
        // guard against players disconnecting while following a nade
        if (_isFollowing.Contains(slot))
        {
            StopFollowing(slot);
        }
    }

    [GameEventHandler]
    public HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        // cleanup hanging values
        foreach (var slot in _isFollowing.ToArray())
        {
            StopFollowing(slot);
        }
        _lastGrenade.Clear();
        return HookResult.Continue;
    }

    // redirect the client camera handle to the detached camera handle
    private void SetClientCamera(CCSPlayerPawn pawn, CBaseEntity camera)
    {
        var viewEntityHandle = pawn.CameraServices?.ViewEntity;
        if (viewEntityHandle == null) return;

        viewEntityHandle.Raw = camera.EntityHandle.Raw;
        Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pCameraServices");
    }

    // restore the client camera handle to default
    private void RestoreClientCamera(CCSPlayerPawn pawn)
    {
        var viewEntityHandle = pawn.CameraServices?.ViewEntity;
        if (viewEntityHandle == null) return;

        /// uint.MaxValue is default for camera handle (ie. pawns own handle)
        viewEntityHandle.Raw = uint.MaxValue;
        Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pCameraServices");
    }

    /// <summary>
    /// freezes the player pawn in place and prevents it from moving
    /// !note: see cs2-external-view for impl. details of technique:
    /// https://github.com/spitice/cs2-external-view/blob/1347db90b8ccb68ff49bc95537806bb13c23b563/cs-extv/ExternalView/Core/CSSharp/ExternalViewCsPlayer.cs
    /// </summary>
    private void FreezePawn(CCSPlayerPawn pawn)
    {
        pawn.Flags |= (uint)PlayerFlags.FL_ATCONTROLS;
        pawn.MoveType = MoveType_t.MOVETYPE_OBSERVER;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_fFlags");
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
    }

    /// <summary>
    /// see: FreezePawn() for impl. details
    /// </summary>
    private void UnfreezePawn(CCSPlayerPawn pawn)
    {
        pawn.Flags &= ~(uint)PlayerFlags.FL_ATCONTROLS;
        pawn.MoveType = MoveType_t.MOVETYPE_WALK;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_fFlags");
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
    }

    // basic trig math to calculate a point behind the view angle
    // essentially: move `distance` units backward along the forward vector of `viewAngle`
    private static Vector CalculateChaseCameraOffset(QAngle viewAngle, float distance)
    {
        // convert degrees to rads
        float yaw = viewAngle.Y * (MathF.PI / 180f);
        float pitch = viewAngle.X * (MathF.PI / 180f);

        // forward vector
        var forward = new Vector(
            MathF.Cos(yaw) * MathF.Cos(pitch),  // cos(yaw) * cos(pitch)
            MathF.Sin(yaw) * MathF.Cos(pitch),  // sin(yaw) * cos(Pitch)
            -MathF.Sin(pitch)                   // -sin(pitch)
        );
        
        // step backward by `distance` units
        return new Vector(
            -forward.X * distance, 
            -forward.Y * distance, 
            -forward.Z * distance
        );
    }
}