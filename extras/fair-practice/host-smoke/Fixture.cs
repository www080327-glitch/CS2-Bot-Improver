// SPDX-License-Identifier: MIT
// Test-only facades. Drive the real plugin callbacks; these are NOT a running CS2 server,
// do not test engine timing or binding, and never enter the distributable plug-in.
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CounterStrikeSharp.API.Modules.Utils
{
    public record Vector(float X = 0, float Y = 0, float Z = 0);
    public enum PlayerButtons { Attack = 1, Attack2 = 2048 }
}
namespace CounterStrikeSharp.API.Modules.Cvars
{
    public sealed class ConVar(object value)
    {
        public static readonly Dictionary<string, object> Values = new()
        {
            ["sv_lan"] = true, ["game_type"] = 0, ["game_mode"] = 1, ["mp_c4timer"] = 40
        };
        public static ConVar? Find(string name) => Values.TryGetValue(name, out var v) ? new(v) : null;
        public T GetPrimitiveValue<T>() => (T)value;
    }
}
namespace CounterStrikeSharp.API.Core.Capabilities
{
    public sealed class PluginCapability<T>(string key)
    {
        public static T? Provider;
        public T? Get() => key == "botcontroller:api" ? Provider : default;
    }
}
namespace CounterStrikeSharp.API
{
    public static class Server
    {
        public static float CurrentTime = 32, TickInterval = 1f / 64f;
        public static readonly Queue<Action> Next = new();
        public static readonly List<string> Lines = [];
        public static void PrintToConsole(string line) => Lines.Add(line);
        public static void NextFrame(Action action) => Next.Enqueue(action);
    }
    public static class Utilities
    {
        public static readonly List<CCSPlayerController> Players = [];
        public static readonly Dictionary<int, Entity> Entities = new();
        public static List<CCSPlayerController> GetPlayers() => Players;
        public static T? GetEntityFromIndex<T>(int ix) where T : Entity => Entities.GetValueOrDefault(ix) as T;
    }
}
namespace CounterStrikeSharp.API.Core
{
    public enum MoveType_t { Walk, MOVETYPE_LADDER }
    public enum CSPlayerBlockingUseAction_t { k_CSPlayerBlockingUseAction_None, Other }
    public enum HookResult { Continue }
    public enum HookMode { Pre, Post }
    public class Handle<T>(uint raw = 0, T? value = default)
    {
        public uint Raw = raw;
        public T? Value = value;
        public bool IsValid => Raw != 0;
    }
    public class Entity
    {
        public uint Index;
        public Handle<Entity> EntityHandle = new(), OwnerEntity = new();
        public bool IsValid = true;
        public string DesignerName = "";
        public T As<T>() => (T)(object)this;
    }
    public sealed class CBaseCSGrenadeProjectile : Entity
    {
        public Handle<Entity> Thrower = new();
        public Vector InitialVelocity = new();
    }
    public class CBasePlayerWeapon : Entity { }
    public class VData { public bool IsFullAuto; }
    public class CCSWeaponBase : CBasePlayerWeapon
    {
        public bool InReload;
        public VData? VData = new();
    }
    public class CBaseCSGrenade : CCSWeaponBase
    {
        public bool PinPulled, JustPulledPin, ThrowAnimating, IsHeldByPlayer;
        public float ThrowTime;
    }
    public sealed class Inventory
    {
        public Handle<CBasePlayerWeapon> ActiveWeapon = new();
        public List<Handle<CBasePlayerWeapon>> MyWeapons = [];
    }
    public class Timer { public float Timestamp; }
    public sealed class NativeBot
    {
        public float LookYawVel, LookPitchVel, LookAtSpotTimestamp, LookAtSpotDuration;
        public bool IsEnemyVisible, IsStuck, IsOpeningDoor;
        public Timer IsAvoidingGrenade = new();
        public Vector EyePosition = new(0, 0, 64), LookAtSpot = new();
        public Handle<Entity> Enemy = new();
    }
    public sealed class CCSPlayerPawn : Entity
    {
        public bool InBombZone, IsDefusing, IsGrabbingHostage;
        public float BlindUntilTime;
        public CSPlayerBlockingUseAction_t BlockingUseActionInProgress;
        public Inventory? WeaponServices = new();
        public Vector? AbsOrigin = new();
        public Vector AbsVelocity = new(), EyeAngles = new();
        public NativeBot? Bot = new();
        public MoveType_t MoveType;
        public Handle<Entity> GroundEntity = new(1);
    }
    public class CCSPlayerController
    {
        public bool IsValid = true, PawnIsAlive = true, IsHLTV, IsBot = true, HasBeenControlledByPlayerThisRound, ControllingBot;
        public int TeamNum = 2, Slot;
        public Handle<CCSPlayerPawn> PlayerPawn = new();
    }
    public static class Listeners
    {
        public delegate void OnTick();
        public delegate void OnEntitySpawned(Entity entity);
        public delegate void OnMapStart(string map);
        public delegate void OnMapEnd();
        public delegate void OnClientDisconnect(int slot);
    }
    public class Event { public CCSPlayerController? Userid; }
    public class EventRoundStart : Event { }
    public class EventRoundEnd : Event { }
    public class EventBotTakeover : Event { public CCSPlayerController? Botid; }
    public class EventPlayerBlind : Event { public float BlindDuration; }
    public class EventBombPlanted : Event { }
    public class EventBombDefused : Event { }
    public class EventBombExploded : Event { }
    public class EventInfernoStartburn : Event { public float X,Y,Z; }
    public class EventPlayerHurt : Event { }
    public class EventPlayerDeath : Event { public CCSPlayerController? Attacker; public bool Headshot; }
    public class EventItemEquip : Event { public string Item = ""; }
    public class EventGrenadeThrown : Event { public string Weapon = ""; }
    public class EventWeaponFire : Event { public string Weapon = ""; }
    public class Command { public void ReplyToCommand(string msg) { } }
    public abstract class BasePlugin
    {
        public abstract string ModuleName { get; }
        public abstract string ModuleVersion { get; }
        public abstract string ModuleAuthor { get; }
        public abstract void Load(bool hotReload);
        public abstract void OnAllPluginsLoaded(bool hotReload);
        public abstract void Unload(bool hotReload);
        readonly Dictionary<Type, Delegate> hooks = [];
        readonly Dictionary<string, Action<CCSPlayerController?, Command>> commands = [];
        public void RegisterListener<T>(T cb) where T : Delegate => hooks[typeof(T)] = cb;
        public void RegisterEventHandler<T>(Func<T, object?, HookResult> cb, HookMode mode = HookMode.Post) => hooks[typeof(T)] = cb;
        public void AddCommand(string name, string desc, Action<CCSPlayerController?, Command> cb) => commands[name] = cb;
        public T Hook<T>() where T : Delegate => (T)hooks[typeof(T)];
        public void Emit<T>(T e) => ((Func<T, object?, HookResult>)hooks[typeof(T)])(e, null);
        public string Status(string name = "fp_status")
        {
            API.Server.Lines.Clear();
            commands[name](null, new());
            return string.Join(" ", API.Server.Lines);
        }
    }
}
namespace BotControllerApi
{
    public enum LockKind { All, Aim, Weapon }
    // Recording adapter: no client or game input implementation exists here.
    public class IBotControllerApi
    {
        public readonly Dictionary<int, (long id, ulong bits)> Mask = [];
        public readonly Dictionary<int, long> Moves = [];
        public bool Replay, Locked;
        long id;
        public bool IsLocked(int slot, LockKind kind) => Locked;
        public bool IsReplaying(int slot) => Replay;
        public long StartUsercmdSuppression(int slot, ulong mask)
        {
            Mask.Add(slot, (++id, mask));
            return id;
        }
        public bool CancelUsercmdSuppression(int slot, long token) => Mask[slot].id == token && Mask.Remove(slot);
        public long StartUsercmdMovement(int slot, float f, float l)
        {
            Moves.Add(slot, ++id);
            return id;
        }
        public bool UpdateUsercmdMovement(int slot, long token, float f, float l) => Moves[slot] == token;
        public bool CancelUsercmdMovement(int slot, long token) => Moves[slot] == token && Moves.Remove(slot);
    }
}
