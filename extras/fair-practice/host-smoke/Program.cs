// SPDX-License-Identifier: MIT. Integration fixture, not a live server.
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;
using FairPracticeServer;

int passed = 0;
void Check(bool yes, string name)
{
    if (!yes)
        throw new Exception(name);
    Console.WriteLine("PASS host callback: " + name);
    passed++;
}
var plugin = new FairPracticePlugin();
var api = new IBotControllerApi();
var pawn = new CCSPlayerPawn { EntityHandle = new(1001) };
var native = pawn.Bot!;
var inv = pawn.WeaponServices!;
var bot = new CCSPlayerController { Slot = 7, PlayerPawn = new(1001, pawn) };
var humanPawn = new CCSPlayerPawn { AbsOrigin = new(800, 0, 0), EntityHandle = new(1002) };
var human = new CCSPlayerController { Slot = 2, IsBot = false, PlayerPawn = new(1002, humanPawn) };
Utilities.Players.AddRange([bot, human]);
void Equip(CBasePlayerWeapon item, uint serial)
{
    item.OwnerEntity = new(1001);
    item.EntityHandle = new(serial);
    inv.ActiveWeapon = new(serial, item);
    inv.MyWeapons = [inv.ActiveWeapon];
}
var auto = new CCSWeaponBase { DesignerName = "weapon_ak47", VData = new() { IsFullAuto = true } };
Equip(auto, 21);
plugin.Load(false);
plugin.OnAllPluginsLoaded(false);
void Tick(int n = 1)
{
    for (int i = 0; i < n; i++)
    {
        Server.CurrentTime += Server.TickInterval;
        while (Server.Next.TryDequeue(out var f))
            f();
        plugin.Hook<Listeners.OnTick>()();
    }
}
native.LookYawVel = humanPawn.Bot!.LookYawVel = 1080;
Tick();
Check(native.LookYawVel == 1080 && api.Mask.Count == 0 && plugin.Status().Contains("api=False armed=False"), "missing controller: stock fallback");
PluginCapability<IBotControllerApi>.Provider = api;
plugin.OnAllPluginsLoaded(false);
ConVar.Values["sv_lan"] = false;
Tick();
Check(native.LookYawVel == 1080 && api.Mask.Count == 0, "not LAN: untouched");
ConVar.Values["sv_lan"] = true;
ConVar.Values["game_mode"] = 0;
Tick();
Check(native.LookYawVel == 1080 && api.Mask.Count == 0, "not competitive: untouched");
ConVar.Values["game_mode"] = 1;
Tick();
Check(native.LookYawVel is > 0 and < 30 && humanPawn.Bot.LookYawVel == 1080 && pawn.EyeAngles == new Vector(), "native NPC velocity reduced; no eye or human change");
Check(api.Mask.Count == 1 && api.Mask.ContainsKey(7), "only NPC with no visibility vetoed");
native.IsEnemyVisible = true;
native.Enemy = new(199);
Tick(25);
Check(api.Mask.Count == 0, "visibility reaction settles");
int shots = 0;
while (shots < 9 && api.Mask.Count == 0)
{
    plugin.Emit(new EventWeaponFire { Userid = bot, Weapon = "ak47" });
    shots++;
    Tick(4);
}
Check(shots is >= 4 and <= 8 && api.Mask.ContainsKey(7), "real event path pauses continuous automatic only");
Tick(22);
Check(api.Mask.Count == 0, "pause expires without injecting a shot");
var grenade = new CBaseCSGrenade { DesignerName = "weapon_flashbang", IsHeldByPlayer = true };
var both = (ulong)(PlayerButtons.Attack | PlayerButtons.Attack2);
plugin.Emit(new EventItemEquip { Userid = human, Item = "flashbang" });
Check(api.Mask.Count == 0, "human equip notice ignored");
plugin.Emit(new EventItemEquip { Userid = bot, Item = "flashbang" });
Check(api.Mask[7].bits == both, "equip event arms a veto before first held tick");
Equip(grenade, 501);
native.LookAtSpot = new(300, 0, 64);
native.LookAtSpotTimestamp = Server.CurrentTime;
native.LookAtSpotDuration = 4;
pawn.EyeAngles = new(0, 180, 0);
Tick(44);
Check(api.Mask[7].bits == both, "backwards, both native attack modes withheld");
pawn.EyeAngles = new();
Tick(4);
Check(api.Mask.ContainsKey(7), "not enough stable ticks after turn");
Tick(10);
Check(!api.Mask.ContainsKey(7), "owned, actually held and facing is eligible");
grenade.OwnerEntity = new(1002);
Tick();
Check(api.Mask[7].bits == both, "owner changed in final tick");
grenade.OwnerEntity = new(1001);
Tick(34);
inv.MyWeapons.Clear();
Tick();
Check(api.Mask[7].bits == both, "active but missing from inventory is vetoed");
Equip(grenade, 502);
Tick(31);
Check(api.Mask[7].bits == both, "same kind replacement has full draw + settle");
Tick(6);
Check(!api.Mask.ContainsKey(7), "re-equipped safely");
grenade.PinPulled = true;
Tick();
Check(api.Mask.Count == 0, "no post-pin attack manipulation");
plugin.Emit(new EventItemEquip { Userid = bot, Item = "flashbang" });
Check(api.Mask.Count == 0, "late native equip event cannot interrupt committed throw");
plugin.Emit(new EventGrenadeThrown { Userid = bot, Weapon = "flashbang" });
var projectile = new CBaseCSGrenadeProjectile
{
    DesignerName = "flashbang_projectile", Thrower = new(1001), EntityHandle = new(8001), Index = 21, InitialVelocity = new(-400, 0, 0)
};
Utilities.Entities[21] = projectile;
plugin.Hook<Listeners.OnEntitySpawned>()(projectile);
Tick();
string status = plugin.Status();
Check(status.Contains("pairedProjectiles=1") && status.Contains("backwards=1") && status.Contains("throwsWithoutFreshProof=0") && status.Contains("lateAnomalies=0"), "native event + projectile paired; deliberately reversed fixture flagged");
plugin.Hook<Listeners.OnEntitySpawned>()(projectile);
projectile.EntityHandle = new(8002);
Tick();
Check(plugin.Status().Contains("unknownThrower=1"), "recycled entity index not attributed");
grenade.PinPulled = false;
Equip(auto, 23);
native.IsEnemyVisible = false;
pawn.AbsVelocity = new(210, 0, 0);
humanPawn.AbsOrigin = new(60, 0, 0);
Tick(17);
Check(api.Moves.ContainsKey(7), "NPC yields to human ahead");
plugin.Emit(new EventPlayerHurt { Userid = bot });
Tick();
Check(api.Moves.Count == 0, "damage releases movement immediately");
plugin.Emit(new EventBotTakeover());
bot.HasBeenControlledByPlayerThisRound = true;
native.LookYawVel = 780;
Tick(2);
Check(api.Mask.Count == 0 && api.Moves.Count == 0 && native.LookYawVel == 780, "human takeover releases all tokens and bypasses velocity changes");
bot.HasBeenControlledByPlayerThisRound = false;
bot.ControllingBot = true;
Tick();
Check(api.Mask.Count == 0 && native.LookYawVel == 780, "controlling bot flag also excludes pawn");
bot.ControllingBot = false;
Tick(20);
Check(api.Mask.ContainsKey(7), "anonymous takeover grace expires before replay/lock tests");
native.LookYawVel = 780;
api.Replay = true;
Tick();
Check(api.Mask.Count == 0 && native.LookYawVel == 780, "external replay excluded");
api.Replay = false;
api.Locked = true;
Tick();
Check(api.Mask.Count == 0 && native.LookYawVel == 780, "external lock excluded");
api.Locked = false;
Tick();
plugin.Emit(new EventRoundEnd());
Check(api.Moves.Count == 0 && api.Mask.Count == 0 && plugin.Status().Contains("armed=False") && plugin.Status().Contains("backwards=0"), "round reset clears state and telemetry");
plugin.Emit(new EventRoundStart());
Tick();
ConVar.Values["sv_lan"] = false;
Tick();
Check(api.Moves.Count == 0 && api.Mask.Count == 0 && plugin.Status().Contains("armed=False"), "mode transition cancels pending tokens");
ConVar.Values["sv_lan"] = true;
Tick();
plugin.Emit(new EventRoundStart());
humanPawn.AbsOrigin = new(800, 0, 0);
native.IsEnemyVisible = true;
Tick(25);
Check(api.Mask.Count == 0, "settled sight before blind");
plugin.Emit(new EventPlayerBlind { Userid = bot, BlindDuration = .25f });
Check(api.Mask.ContainsKey(7), "blind event between ticks immediately closes fire");
Tick(18);
Check(api.Mask.ContainsKey(7), "sight must be reacquired after blindness");
Tick(25);
Check(api.Mask.Count == 0, "fresh reaction completes");
plugin.Emit(new EventItemEquip { Userid = bot, Item = "flashbang" });
Tick(3);
Check(api.Mask[7].bits == both, "equipment notice leading active handle by three ticks stays guarded");
Tick(8);
Check(api.Mask.Count == 0, "aborted equip cannot suppress forever");
plugin.Emit(new EventBotTakeover { Botid = bot });
native.LookYawVel = 940;
Tick(20);
Check(api.Mask.Count == 0 && api.Moves.Count == 0 && native.LookYawVel == 940, "known takeover immediately latches even before player flags appear");
ConVar.Values["sv_lan"] = false;
Tick();
ConVar.Values["sv_lan"] = true;
Tick();
Check(native.LookYawVel == 940, "mode toggle cannot restore a taken NPC");
plugin.Emit(new EventRoundStart());
Tick();
Check(native.LookYawVel < 40 && api.Mask.ContainsKey(7), "new round releases slot latch for an unpossessed NPC");
Check(plugin.Status().Contains("[FP3]") && plugin.Status().Contains("version=0.3.0") && plugin.Status().Contains("api=1 armed=1 bots=1"), "machine-readable current round has correct bot count and contract");
plugin.Emit(new EventRoundEnd());
var done = plugin.Status("fp_last");
Console.WriteLine("SIMULATED_HOST_ONLY " + done);
native.LookYawVel = 780;
Tick(10);
Check(done.Contains("complete=1") && done.EndsWith(" END") && plugin.Status("fp_last") == done, "completed round survives later ticks intact");
Check(api.Mask.Count == 0 && native.LookYawVel == 780 && !plugin.Status().Contains("armed=True"), "round-end ticks do not reacquire control");
plugin.Hook<Listeners.OnMapStart>()("de_fixture");
Check(plugin.Status("fp_last").Contains("No completed"), "new map never inherits evidence from another map");
Tick();
var beforeSwap = api.Mask[7].id;
bot.PlayerPawn = new(5011, pawn);
Tick();
Check(api.Mask.Count == 0, "different serial pending pawn update cancels prior veto");
pawn.EntityHandle = new(5011);
auto.OwnerEntity = new(5011);
Tick();
Check(api.Mask[7].id != beforeSwap, "recycled controller obtains only a fresh ticket");
Server.CurrentTime -= 4;
var beforeRewind = api.Mask[7].id;
Tick();
Check(api.Mask[7].id != beforeRewind, "clock rewind does not keep stale control");
Tick(24);
auto.InReload = true;
for (int i = 0; i < 10; i++)
{
    plugin.Emit(new EventWeaponFire { Userid = bot, Weapon = "ak47" });
    Tick(3);
}
Check(api.Mask.Count == 0 && plugin.Status().Contains("pauses=0"), "late fire notifications during reload never generate pauses");
auto.InReload = false;
plugin.Emit(new EventPlayerDeath { Userid = bot });
Check(api.Mask.Count == 0 && api.Moves.Count == 0, "death cleans up in the event, not one tick later");
Tick();
plugin.Hook<Listeners.OnClientDisconnect>()(7);
Check(api.Mask.Count == 0 && api.Moves.Count == 0, "disconnect preserves no pending suppression or movement");
Tick();
// A controller can remove an old ticket by itself as it disconnects. That stale
// acknowledgement must not block release of movement or bleed into the next slot.
native.IsEnemyVisible = false;
humanPawn.AbsOrigin = new(60, 0, 0);
Tick(60);
for (int i = 0; i < 90 && api.Moves.Count == 0; i++) Tick();
Check(api.Mask.ContainsKey(7) && api.Moves.ContainsKey(7), "simultaneous movement + suppression established for stale ticket fixture");
api.Mask.Remove(7);
plugin.Hook<Listeners.OnClientDisconnect>()(7);
Check(api.Moves.Count == 0 && plugin.Status().Contains("cleanupErrors=1"), "stale release exception still cleans up movement and stays visible");
plugin.Emit(new EventRoundStart());
Tick();
Check(plugin.Status().Contains("cleanupErrors=1"), "release error remains visible across rounds");
plugin.Unload(false);
Check(api.Mask.Count == 0 && api.Moves.Count == 0, "unload releases tokens");
Console.WriteLine($"host fixture assertions={passed}");
