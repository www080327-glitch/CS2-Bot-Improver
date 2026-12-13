// SPDX-License-Identifier: MIT. Server plugin for local/private, conventional competitive CS2.
// Only slows or withholds native engine NPC actions; never synthesizes aim, shots, projectiles or items.
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;
using FairPractice;

namespace FairPracticeServer;
public sealed class FairPracticePlugin : BasePlugin
{
    public override string ModuleName => "FairPractice";
    public override string ModuleVersion => "0.3.0";
    public override string ModuleAuthor => "FairPractice contributors";

    sealed class BotData
    {
        public uint Pawn;
        public SightGate Sight = new();
        public readonly TurnBrake Turn = new();
        public readonly Traffic Traffic = new();
        public readonly DrawGate Draw = new();
        public readonly BurstRhythm Rhythm = new();
        public uint FullAuto;
        public float EquipUntil, BlindUntil;
        public bool WasAnchor;
        public bool Moving, Yielding;
        public float LastPitch, LastViewAt = -1;
        public long ShotToken, BrakeToken;
        public ulong VetoMask;
        public float DamageUntil, BrakeSince, RoamUntil, FootAt = -99, Fwd, Left;
        public P3? Foot;
        public float LastAngle;
        public P3 LastPos;
        public int Team;
    }

    IBotControllerApi? api;
    readonly Dictionary<int, BotData> bots = new();
    readonly List<(P3 pos, float until)> fire = new();
    readonly SiteSquad site = new();
    readonly UtilityTeam utility = new();
    readonly HashSet<int> shotsSeen = new();
    readonly List<float> firstShots = new();
    readonly ThrowAudit audit = new();
    int unknownThrower, siteSamples, emptySite, epoch;
    int rateCuts, oddRates, burstRests, longestBurst, yields, equipHolds, noDraw, badFocus, lateAnomalies;
    int reverseProjectiles, offAxisProjectiles, speedUnknown, observedProjectiles, fastTicks, viewSamples;
    readonly int[] observedRates = new int[101]; // 10 degrees/s bins, final bin >= 1000
    readonly Dictionary<ThrowState,int> utilityTicks = new();
    float worstRate;
    int rnd, shots, headKills, kills, vetoLeaks, throws, unpaired, brakes, takes, missedApi;
    float nextSelect, highestTurn, lastPlant = -1;
    bool wasArmed, roundClosed;
    float holdForTakeover, lastTick = -1;
    int serial, stickyCleanupErrors, respawns, interruptedReturns, cancelledYields;
    readonly HashSet<int> taken = new();
    string? lastRoundSummary;
    static bool Valid(CCSPlayerController? p) => p != null && p.IsValid && p.PawnIsAlive && !p.IsHLTV;
    bool Bot(CCSPlayerController? p) => Valid(p) && p!.IsBot && !p.HasBeenControlledByPlayerThisRound
        && !p.ControllingBot && !taken.Contains(p.Slot) && p.PlayerPawn.Raw is not (0 or uint.MaxValue);
    static bool PrivateCompetitive() => ConVar.Find("sv_lan")?.GetPrimitiveValue<bool>() == true && ConVar.Find("game_type")?.GetPrimitiveValue<int>() == 0 && ConVar.Find("game_mode")?.GetPrimitiveValue<int>() == 1;
    static P3 Pos(Vector v) => new(v.X, v.Y, v.Z);
    static float Time => Server.CurrentTime;

    static (string name, bool owned, CBasePlayerWeapon? active) Weapon(CCSPlayerPawn pawn)
    {
        var w = pawn.WeaponServices;
        var a = w?.ActiveWeapon.Value;
        if (w == null || a == null || !a.IsValid)
            return ("", false, null);
        uint id = w.ActiveWeapon.Raw;
        return (a.DesignerName, id is not (0 or uint.MaxValue) && id == a.EntityHandle.Raw
            && w.MyWeapons.Any(h => h.Raw == id && h.Value is { IsValid: true })
            && a.OwnerEntity.Raw == pawn.EntityHandle.Raw, a);
    }

    static bool Committed(CBaseCSGrenade grenade) =>
        grenade.PinPulled || grenade.JustPulledPin || grenade.ThrowTime > 0 || grenade.ThrowAnimating;

    bool ExternallyControlled(int slot) => api == null || api.IsLocked(slot, LockKind.All)
        || api.IsLocked(slot, LockKind.Aim) || api.IsLocked(slot, LockKind.Weapon) || api.IsReplaying(slot);

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnTick>(Tick);
        // Attribution is filled after spawn; recheck the complete entity handle to avoid
        // pairing a recycled index. A projectile is evidence, never created or changed.
        RegisterListener<Listeners.OnEntitySpawned>(e =>
        {
            if (!wasArmed || !e.IsValid)
                return;
            var kind = ThrowAudit.ProjectileKind(e.DesignerName);
            if (kind == Nade.None)
                return;
            var ix = (int)e.Index;
            uint handle = e.EntityHandle.Raw;
            int ep = epoch;
            // Capture the last view before the next frame, not a potentially recycled pawn.
            var heading = new Dictionary<uint, (float LastAngle, float LastPitch, float LastViewAt)>();
            foreach (var b in bots.Values)
                heading[b.Pawn] = (b.LastAngle, b.LastPitch, b.LastViewAt);
            Server.NextFrame(() =>
            {
                if (!wasArmed || epoch != ep)
                    return;
                var pr = Utilities.GetEntityFromIndex<CBaseCSGrenadeProjectile>(ix);
                if (pr is null || !pr.IsValid || pr.EntityHandle.Raw != handle)
                {
                    unknownThrower++;
                    return;
                }

                uint pawn = pr.Thrower.Raw;
                if (pawn == uint.MaxValue || pawn == 0)
                {
                    unknownThrower++;
                    return;
                }

                if (!bots.Values.Any(b => b.Pawn == pawn))
                {
                    if (heading.ContainsKey(pawn))
                        unknownThrower++; // Changed control before delayed attribution.
                    return;
                }
                audit.Note(pawn, kind, Time, true);
                var v = Pos(pr.InitialVelocity);
                if (!heading.TryGetValue(pawn, out var view) || Time < view.LastViewAt || Time - view.LastViewAt > .12f
                    || !float.IsFinite(v.X + v.Y + v.Z + view.LastAngle + view.LastPitch)
                    || v.Dist2D(default) < 1)
                {
                    speedUnknown++;
                    return;
                }
                observedProjectiles++;
                float y = view.LastAngle * MathF.PI / 180;
                if (v.X * MathF.Cos(y) + v.Y * MathF.Sin(y) < 0)
                    reverseProjectiles++;
                if (!DrawGate.InCone(view.LastAngle, view.LastPitch, v))
                    offAxisProjectiles++;
            });
        });
        RegisterListener<Listeners.OnMapStart>(_ =>
        {
            ResetAll();
            roundClosed = false;
            lastRoundSummary = null;
        });
        RegisterListener<Listeners.OnMapEnd>(() =>
        {
            ResetAll();
            roundClosed = true;
        });
        RegisterListener<Listeners.OnClientDisconnect>(slot =>
        {
            Forget(slot);
            taken.Remove(slot);
        });
        RegisterEventHandler<EventRoundStart>((e, i) =>
        {
            ResetAll();
            roundClosed = false;
            rnd++;
            return HookResult.Continue;
        });
        RegisterEventHandler<EventRoundEnd>((e, i) =>
        {
            if (wasArmed)
                Report(true);
            ResetAll();
            roundClosed = true;
            return HookResult.Continue;
        });
        RegisterEventHandler<EventBotTakeover>((e, i) =>
        {
            if (e.Botid is { IsValid: true, IsBot: true } bot)
            {
                // Latch the slot before the engine's takeover flags catch up.
                taken.Add(bot.Slot);
                Forget(bot.Slot);
            }
            else
            {
                foreach (int s in bots.Keys.ToArray())
                    Forget(s);
                holdForTakeover = Time + .25f;
            }
            takes++;
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterEventHandler<EventBombPlanted>((e, i) =>
        {
            if (PrivateCompetitive() && e.Userid is { IsValid: true } p && p.TeamNum == 2 && p.PlayerPawn.Value?.AbsOrigin is { } x)
            {
                lastPlant = Time;
                site.Start(Pos(x), Time, ConVar.Find("mp_c4timer")?.GetPrimitiveValue<int>() ?? 40, true);
            }

            return HookResult.Continue;
        });
        RegisterEventHandler<EventBombDefused>((e, i) =>
        {
            site.Clear();
            return HookResult.Continue;
        });
        RegisterEventHandler<EventBombExploded>((e, i) =>
        {
            site.Clear();
            return HookResult.Continue;
        });
        RegisterEventHandler<EventInfernoStartburn>((e, i) =>
        {
            if (PrivateCompetitive())
                fire.Add((new(e.X, e.Y, e.Z), Time + 8));
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerBlind>((e, i) =>
        {
            if (!wasArmed || !PrivateCompetitive() || !Bot(e.Userid) || !(e.BlindDuration > 0)
                || !float.IsFinite(e.BlindDuration) || !bots.TryGetValue(e.Userid!.Slot, out var s)
                || e.Userid.PlayerPawn.Value is not { } pawn || pawn.EntityHandle.Raw != s.Pawn
                || ExternallyControlled(e.Userid.Slot))
                return HookResult.Continue;
            s.BlindUntil = Math.Max(s.BlindUntil, Time + e.BlindDuration);
            s.Sight.LoseSight();
            shotsSeen.Remove(e.Userid.Slot);
            var (name, _, active) = Weapon(pawn);
            bool gear = Gear.Kind(name) != Nade.None;
            if (gear && active != null && Committed(active.As<CBaseCSGrenade>()))
                return HookResult.Continue;
            if (gear)
            {
                s.Draw.Clear();
                utility.Release(e.Userid.Slot);
            }
            if (gear || Gear.IsGun(name))
                Mask(e.Userid.Slot, s, gear || Gear.HasAlternateFire(name) ?
                    (ulong)(PlayerButtons.Attack | PlayerButtons.Attack2) : (ulong)PlayerButtons.Attack);
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterEventHandler<EventPlayerHurt>((e, i) =>
        {
            if (Bot(e.Userid) && bots.TryGetValue(e.Userid!.Slot, out var s) && s.Pawn == e.Userid.PlayerPawn.Raw)
                s.DamageUntil = Time + 1.6f;
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerDeath>((e, i) =>
        {
            if (wasArmed && e.Attacker is { IsValid: true } a && a.IsBot && !a.HasBeenControlledByPlayerThisRound && !a.ControllingBot && !taken.Contains(a.Slot) && e.Userid is { IsValid: true } v && v.TeamNum != a.TeamNum)
            {
                kills++;
                if (e.Headshot)
                    headKills++;
            }

            if (e.Userid is { IsValid: true } p)
                Forget(p.Slot);
            return HookResult.Continue;
        });
        // Cover switches between ticks. An item_equip notice alone is never evidence of
        // ownership or of a completed switch; only the active physical item can earn that.
        RegisterEventHandler<EventItemEquip>((e, i) =>
        {
            if (!wasArmed || !PrivateCompetitive() || !Bot(e.Userid) || Gear.Kind(e.Item) == Nade.None
                || !bots.TryGetValue(e.Userid!.Slot, out var s) || ExternallyControlled(e.Userid.Slot))
                return HookResult.Continue;
            var pawn = e.Userid.PlayerPawn.Value;
            if (pawn == null || pawn.EntityHandle.Raw != s.Pawn)
                return HookResult.Continue;
            var (name, _, active) = Weapon(pawn);
            if (active != null && Gear.Kind(name) != Nade.None && Committed(active.As<CBaseCSGrenade>()))
                return HookResult.Continue;
            s.Draw.Clear();
            utility.Release(e.Userid.Slot);
            s.EquipUntil = Time + .12f; // event can lead ActiveWeapon by several frames
            s.Rhythm.Clear();
            s.FullAuto = 0;
            Mask(e.Userid.Slot, s, (ulong)(PlayerButtons.Attack | PlayerButtons.Attack2));
            if (s.ShotToken > 0)
                equipHolds++;
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterEventHandler<EventGrenadeThrown>((e, i) =>
        {
            if (!wasArmed || !Bot(e.Userid) || !bots.TryGetValue(e.Userid!.Slot, out var s))
                return HookResult.Continue;
            var k = Gear.Kind(e.Weapon);
            if (k == Nade.None)
                return HookResult.Continue;
            var pawn = e.Userid.PlayerPawn.Value;
            if (pawn == null || pawn.EntityHandle.Raw != s.Pawn || pawn.EntityHandle.Raw != e.Userid.PlayerPawn.Raw)
            {
                unknownThrower++;
                return HookResult.Continue;
            }
            audit.Note(s.Pawn, k, Time, false);
            throws++;
            var (name, owned, active) = Weapon(pawn);
            if (!s.Draw.Consume(Time, active?.EntityHandle.Raw ?? 0, k, owned && Gear.Kind(name) == k,
                pawn.EyeAngles.Y, pawn.EyeAngles.X))
                unpaired++;
            utility.Release(e.Userid.Slot);
            utility.Confirm(s.Team, k, s.LastPos, s.LastAngle, Time);
            return HookResult.Continue;
        });
        RegisterEventHandler<EventWeaponFire>((e, i) =>
        {
            if (!wasArmed || !Bot(e.Userid) || !bots.TryGetValue(e.Userid!.Slot, out var s))
                return HookResult.Continue;
            var weapon = "weapon_" + e.Weapon.Replace("weapon_", "", StringComparison.Ordinal);
            if (!Gear.IsGun(weapon))
                return HookResult.Continue;
            if (!PrivateCompetitive() || e.Userid.PlayerPawn.Value is not { } owner || owner.EntityHandle.Raw != s.Pawn
                || ExternallyControlled(e.Userid.Slot))
                return HookResult.Continue;
            shots++;
            if (s.ShotToken > 0)
                vetoLeaks++;
            var (name, owned, active) = Weapon(owner);
            if (s.FullAuto != 0 && owned && name == weapon && active?.EntityHandle.Raw == s.FullAuto
                && !active.As<CCSWeaponBase>().InReload)
            {
                if (s.Rhythm.Shot(s.FullAuto, Time, s.Moving, Random.Shared.NextSingle(), Random.Shared.NextSingle()))
                {
                    burstRests++;
                    Mask(e.Userid.Slot, s, (ulong)PlayerButtons.Attack);
                }
                longestBurst = Math.Max(longestBurst, s.Rhythm.Run);
            }
            if (s.Sight.Seen && shotsSeen.Add(e.Userid!.Slot))
                firstShots.Add(1000 * (Time - s.Sight.AcquiredAt));
            return HookResult.Continue;
        });
        AddCommand("fp_last", "Last completed private practice round summary", (p, c) =>
        {
            if (p == null && PrivateCompetitive())
                Server.PrintToConsole(lastRoundSummary ?? "[FairPractice] No completed LAN round on this map.");
        });
        AddCommand("fp_status", "Read-only private practice status", (p, c) =>
        {
            if (p == null)
                Report();
            else
                c.ReplyToCommand("[FairPractice] Read the private server console for status.");
        });
    }

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        try
        {
            api = new PluginCapability<IBotControllerApi>("botcontroller:api").Get();
        }
        catch (Exception ex)
        {
            Server.PrintToConsole("[FairPractice] Missing botcontroller:api: " + ex.Message);
        }

        Server.PrintToConsole("[FairPractice] Loaded. Active ONLY for sv_lan=1, game_type 0, game_mode 1 and unpossessed bots. fp_status reports evidence.");
    }

    public override void Unload(bool hotReload) => ResetAll();
    void Report(bool completed = false)
    {
        audit.Age(Time);
        var a = firstShots.Order().ToArray();
        string pct(double f) => a.Length > 0 ? a[(int)Math.Ceiling(f * (a.Length - 1))].ToString("F0") : "n/a";
        var line = $"[FairPractice] round={rnd} private={PrivateCompetitive()} api={(api != null)} armed={wasArmed} anchors=[{string.Join(",", site.Anchors.Keys)}] brakes={brakes} gunshots={shots} shotsWhileVeto={vetoLeaks} botEnemyKills={kills} headKills={headKills} firstShotVisible_n={a.Length} firstShot_ms_min/p50/p95={pct(0)}/{pct(.5)}/{pct(.95)} maxObservedYawTick={highestTurn:F1} nativeThrows={throws} pairedProjectiles={audit.Pairs} unmatchedBotProjectile={audit.OrphanProjectiles} unmatchedThrowEvent={audit.OrphanEvents} pendingAudit={audit.Pending} unknownThrower={unknownThrower} emptySiteSamples={emptySite}/{siteSamples} takeoverResets={takes} apiFailures={missedApi}";
        Server.PrintToConsole(line);
        int sum = 0, p95 = 0;
        for (; p95 < observedRates.Length - 1; p95++)
        {
            sum += observedRates[p95];
            if (sum >= viewSamples * .95)
                break;
        }
        var bins = string.Join(",", utilityTicks.OrderBy(x => x.Key).Select(x => $"{x.Key}:{x.Value}"));
        Server.PrintToConsole($"[FairPractice] v={ModuleVersion} bots={bots.Count} turnCuts={rateCuts} invalidRates={oddRates} observedView_n={viewSamples} p95_deg_s_bin={p95 * 10} max_deg_s={worstRate:F0} jumpsOver45={fastTicks} fullAutoPauses={burstRests} maxAutoRun={longestBurst} trafficYields={yields}");
        Server.PrintToConsole($"[FairPractice] gearTicks=[{bins}] equipHolds={equipHolds} drawWait={noDraw} noFacing={badFocus} lateAnomalies={lateAnomalies} throwsWithoutFreshProof={unpaired} flight_n={observedProjectiles} backwards={reverseProjectiles} offAxis={offAxisProjectiles} unknownFlight={speedUnknown}");
        // One whole observation per line: never mix the totals of two adjacent rounds.
        string record = $"[FP3] serial={++serial} version={ModuleVersion} round={rnd} complete={(completed ? 1 : 0)} lan={(PrivateCompetitive() ? 1 : 0)} api={(api != null ? 1 : 0)} armed={(wasArmed ? 1 : 0)} bots={bots.Count} views={viewSamples} cuts={rateCuts} jumps={fastTicks} invalidRates={oddRates} shots={shots} pauses={burstRests} vetoLeaks={vetoLeaks} yields={yields} released={cancelledYields} siteSamples={siteSamples} empty={emptySite} blockedReturns={interruptedReturns} throws={throws} paired={audit.Pairs} unknown={unknownThrower + speedUnknown} orphans={audit.OrphanEvents + audit.OrphanProjectiles} pending={audit.Pending} flights={observedProjectiles} reverse={reverseProjectiles} offAxis={offAxisProjectiles} late={lateAnomalies} missingProof={unpaired} equip={equipHolds} takeovers={takes} recycled={respawns} apiErrors={missedApi} cleanupErrors={stickyCleanupErrors} END";
        Server.PrintToConsole(record);
        if (completed)
            lastRoundSummary = record;
    }

    void Forget(int slot)
    {
        if (!bots.Remove(slot, out var s))
            return;
        // Do not retry a stale ticket after a slot has changed hands. Keep failed releases
        // visible across rounds rather than silently forgetting them on reset.
        void Release(Func<bool> stop)
        {
            try
            {
                if (stop())
                    return;
            }
            catch (Exception ex)
            {
                Server.PrintToConsole("[FairPractice] Controller release failed: " + ex.GetType().Name);
            }
            stickyCleanupErrors++;
        }
        if (s.ShotToken > 0)
            Release(() => api?.CancelUsercmdSuppression(slot, s.ShotToken) == true);
        if (s.BrakeToken > 0)
            Release(() => api?.CancelUsercmdMovement(slot, s.BrakeToken) == true);
        utility.Release(slot);
        shotsSeen.Remove(slot);
        site.Anchors.Remove(slot);
    }

    void ResetAll(bool keepControlExclusions = false)
    {
        foreach (int slot in bots.Keys.ToArray())
            Forget(slot);
        site.Clear();
        if (!keepControlExclusions)
            taken.Clear();
        holdForTakeover = 0;
        lastTick = -1;
        respawns = interruptedReturns = cancelledYields = 0;
        utility.Clear();
        audit.Clear();
        unknownThrower = siteSamples = emptySite = 0;
        epoch++;
        lastPlant = -1;
        fire.Clear();
        shotsSeen.Clear();
        firstShots.Clear();
        nextSelect = 0;
        shots = headKills = kills = vetoLeaks = throws = unpaired = brakes = takes = missedApi = 0;
        rateCuts = oddRates = burstRests = longestBurst = yields = equipHolds = noDraw = badFocus = lateAnomalies = 0;
        reverseProjectiles = offAxisProjectiles = speedUnknown = observedProjectiles = fastTicks = viewSamples = 0;
        Array.Clear(observedRates);
        utilityTicks.Clear();
        highestTurn = worstRate = 0;
        wasArmed = false;
    }

    void Mask(int slot, BotData s, ulong desired)
    {
        if (s.VetoMask == desired)
            return;
        if (s.ShotToken > 0)
        {
            if (!api!.CancelUsercmdSuppression(slot, s.ShotToken))
            {
                missedApi++;
                return;
            }

            s.ShotToken = 0;
        }

        s.VetoMask = 0;
        if (desired != 0)
        {
            s.ShotToken = api!.StartUsercmdSuppression(slot, desired);
            if (s.ShotToken <= 0)
            {
                missedApi++;
                return;
            }

            s.VetoMask = desired;
        }
    }

    void Brake(int slot, BotData s, bool brake, float t, (float f, float l) move)
    {
        if (brake && s.BrakeToken <= 0)
        {
            s.BrakeToken = api!.StartUsercmdMovement(slot, move.f, move.l);
            if (s.BrakeToken > 0)
            {
                s.BrakeSince = t;
                s.Fwd = move.f;
                s.Left = move.l;
                brakes++;
            }
            else
                missedApi++;
        }
        else if (brake && s.BrakeToken > 0 && (MathF.Abs(move.f - s.Fwd) > .015f || MathF.Abs(move.l - s.Left) > .015f))
        {
            if (api!.UpdateUsercmdMovement(slot, s.BrakeToken, move.f, move.l))
            {
                s.Fwd = move.f;
                s.Left = move.l;
            }
            else
                missedApi++;
        }
        else if (!brake && s.BrakeToken > 0)
        {
            if (api!.CancelUsercmdMovement(slot, s.BrakeToken))
                s.BrakeToken = 0;
            else
                missedApi++;
        }
    }

    void Tick()
    {
        if (api == null || !PrivateCompetitive() || roundClosed || !float.IsFinite(Time))
        {
            if (wasArmed)
                ResetAll(keepControlExclusions: true);
            return;
        }

        float t = Time;
        if (t < lastTick)
            ResetAll(keepControlExclusions: true);
        if (t < holdForTakeover)
            return;
        lastTick = t;
        wasArmed = true;
        audit.Age(t);
        fire.RemoveAll(x => x.until < t);
        // Only same-team positions are exposed to a bot's planner. No enemy positions, voices,
        // defuse broadcasts or radar data ever enter its policy. Use the engine's visibility bit.
        var players = Utilities.GetPlayers().Where(p => Valid(p) && (p.TeamNum == 2 || p.TeamNum == 3)).ToArray();
        var mine = players.Where(Bot).OrderBy(p => p.Slot).ToArray();
        foreach (int s in bots.Keys.ToArray())
            if (!mine.Any(p => p.Slot == s))
                Forget(s);
        var byTeam = new Dictionary<int, List<Mate>>
        {
            {
                2,
                new()
            },
            {
                3,
                new()
            }
        };
        foreach (var p in players)
        {
            var paw = p.PlayerPawn.Value;
            if (paw?.AbsOrigin is not { } v)
                continue;
            bool carrier = p.TeamNum == 2 && lastPlant < 0
                && paw.WeaponServices?.MyWeapons.Any(h => h.Value is { IsValid: true, DesignerName: "weapon_c4" }) == true;
            byTeam[p.TeamNum].Add(new(p.Slot, Pos(v), Bot(p), Pos(paw.AbsVelocity),
                carrier || paw.IsDefusing || paw.IsGrabbingHostage || paw.BlockingUseActionInProgress != CSPlayerBlockingUseAction_t.k_CSPlayerBlockingUseAction_None));
            // Concealed enemy state is not a site signal. The T side only knows its own
            // carrier is in the plant zone. A short grace expires if the carrier leaves.
            if (carrier && paw.InBombZone)
                site.Start(Pos(v), t, 1.25f, false);
        }

        site.Expire(t);
        if (t >= nextSelect)
        {
            site.SelectAnchors(t, byTeam[2]);
            nextSelect = t + .20f;
            if (site.Planted && site.Center is P3 point && byTeam[2].Any(x => x.Bot))
            {
                siteSamples++;
                if (!byTeam[2].Any(x => x.Pos.Dist2D(point) <= SiteSquad.Outer && MathF.Abs(x.Pos.Z - point.Z) <= SiteSquad.Vertical))
                    emptySite++;
            }
        }

        foreach (var p in mine)
        {
            var pawn = p.PlayerPawn.Value;
            var native = pawn?.Bot;
            if (native == null || pawn!.AbsOrigin is not { } pos || pawn.EntityHandle.Raw != p.PlayerPawn.Raw)
            {
                Forget(p.Slot);
                continue;
            }

            int slot = p.Slot;
            uint id = p.PlayerPawn.Raw;
            if (!bots.TryGetValue(slot, out var s) || s.Pawn != id)
            {
                if (s != null)
                    respawns++;
                Forget(slot);
                bots[slot] = s = new()
                {
                    Pawn = id
                };
            }

            if (ExternallyControlled(slot))
            {
                Forget(slot);
                continue;
            }

            var own = Pos(pos);
            float yaw = pawn.EyeAngles.Y, pitch = pawn.EyeAngles.X;
            if (s.Team != 0 && s.Team != p.TeamNum)
            {
                Forget(slot);
                continue;
            }
            float elapsed = t - s.LastViewAt;
            if (s.LastViewAt >= 0 && elapsed > 0 && elapsed < .12f)
            {
                float dy = Ang.Delta(yaw, s.LastAngle), dp = pitch - s.LastPitch;
                float angle = MathF.Sqrt(dy * dy + dp * dp);
                float rate = angle / elapsed;
                if (float.IsFinite(rate))
                {
                    observedRates[(int)MathF.Min(100, rate / 10)]++;
                    worstRate = Math.Max(worstRate, rate);
                    viewSamples++;
                    if (angle > 45)
                        fastTicks++;
                }
            }
            s.Team = p.TeamNum;
            s.LastPos = own;
            s.LastAngle = yaw;
            s.LastPitch = pitch;
            s.LastViewAt = t;
            var (w, owned, active) = Weapon(pawn);
            var k = Gear.Kind(w);
            bool blind = !float.IsFinite(pawn.BlindUntilTime) || pawn.BlindUntilTime > t || s.BlindUntil > t;
            bool see = native.IsEnemyVisible && !blind;
            // Apply a scalar brake only to stock AI rates, never to camera, punch or target.
            var pace = k != Nade.None ? Pace.Utility : see ? Pace.Engaged : Pace.Roam;
            var motion = s.Turn.Step(t, Server.TickInterval, native.LookYawVel, native.LookPitchVel, pace);
            if (motion.Reduced)
            {
                native.LookYawVel = motion.YawRate;
                native.LookPitchVel = motion.PitchRate;
                rateCuts++;
            }
            if (!motion.Valid)
                oddRates++;
            uint target = see ? native.Enemy.Raw : 0;
            if (target == uint.MaxValue)
                target = 0;
            float previousAcquire = s.Sight.AcquiredAt;
            bool veto = s.Sight.ShouldBlock(t, yaw, pawn.EyeAngles.X, see, target, Random.Shared.NextSingle(), Random.Shared.NextSingle());
            if (!see || s.Sight.AcquiredAt != previousAcquire)
                shotsSeen.Remove(slot);
            highestTurn = Math.Max(highestTurn, s.Sight.LastTurn);
            int mineIndex = byTeam[s.Team].FindIndex(m => m.Slot == slot);
            if (mineIndex < 0)
            {
                Forget(slot);
                continue;
            }
            var mate = byTeam[s.Team][mineIndex];
            bool hazard = s.DamageUntil > t || fire.Any(f => MathF.Abs(f.pos.Z - own.Z) < 110 && f.pos.Dist2D(own) < 260)
                || pawn.MoveType == MoveType_t.MOVETYPE_LADDER || pawn.GroundEntity is not { IsValid: true }
                || native.IsStuck || native.IsAvoidingGrenade.Timestamp > t || native.IsOpeningDoor || mate.Priority
                || k != Nade.None || w == "weapon_c4" || blind || !own.Valid || !mate.Vel.Valid || !float.IsFinite(yaw);
            ulong buttons = 0;
            bool gun = Gear.IsGun(w);
            s.Moving = mate.Vel.Dist2D(default) > 110;
            uint automatic = 0;
            if (owned && gun && active != null)
            {
                var cs = active.As<CCSWeaponBase>();
                if (!cs.InReload && cs.VData?.IsFullAuto == true)
                    automatic = active.EntityHandle.Raw;
            }
            if (automatic == 0 || automatic != s.FullAuto)
                s.Rhythm.Clear();
            s.FullAuto = automatic;
            if (gun && (!owned || !motion.Valid || veto || s.Rhythm.Resting(automatic, t)))
            {
                buttons = (ulong)PlayerButtons.Attack;
                if (Gear.HasAlternateFire(w))
                    buttons |= (ulong)PlayerButtons.Attack2;
            }

            var state = ThrowState.Idle;
            if (k == Nade.None || active == null)
            {
                s.Draw.Clear();
                utility.Release(slot);
                if (t < s.EquipUntil && (active == null || gun))
                    buttons = (ulong)(PlayerButtons.Attack | PlayerButtons.Attack2);
            }
            else
            {
                s.EquipUntil = 0;
                var g = active.As<CBaseCSGrenade>();
                bool committed = Committed(g);
                bool previousBad = s.Draw.BadCommit;
                state = s.Draw.Observe(new(t, active.EntityHandle.Raw, k, owned, g.IsHeldByPlayer,
                    committed, yaw, pitch, Pos(native.EyePosition), Pos(native.LookAtSpot),
                    native.LookAtSpotTimestamp, native.LookAtSpotDuration));
                utilityTicks[state] = utilityTicks.GetValueOrDefault(state) + 1;
                if (state is ThrowState.Missing or ThrowState.Drawing)
                    noDraw++;
                if (state is ThrowState.NoIntent or ThrowState.FacingAway or ThrowState.Turning)
                    badFocus++;
                if (!previousBad && s.Draw.BadCommit)
                    lateAnomalies++;
                bool eligible = state == ThrowState.Eligible && motion.Valid && !blind;
                if (!committed && !eligible)
                    utility.Release(slot);
                if (!committed && (!eligible || utility.Veto(s.Team, slot, own, yaw, k, owned, false, t, byTeam[s.Team])))
                    buttons = (ulong)(PlayerButtons.Attack | PlayerButtons.Attack2);
            }

            Mask(slot, s, buttons);
            s.Draw.Allow(state, buttons == 0 && s.ShotToken == 0);
            bool anchor = s.Team == 2 && site.Anchors.ContainsKey(slot);
            if (!anchor || !s.WasAnchor || hazard)
                s.Foot = null;
            s.WasAnchor = anchor;
            if (anchor && site.SaveFootstep(slot, own) && !hazard)
            {
                s.Foot = own;
                s.FootAt = t;
            }

            // Seeing a CT is NOT a release condition: an anchor may shoot, strafe, back
            // off or use real utility on site without following a chase out of the site.
            bool brake = p.TeamNum == 2 && site.Brake(slot, own, mate.Vel, hazard || t < s.RoamUntil,
                s.BrakeToken > 0 && !s.Yielding);
            var move = brake ? SiteSquad.WalkBack(own, s.Foot, t - s.FootAt, yaw) : (0, 0);
            if (move != (0, 0) && !SiteSquad.ReturnClear(slot, own, s.Foot, byTeam[s.Team]))
            {
                interruptedReturns++;
                move = (0, 0);
            }
            // Bound a continuous hold; periodically let native pathfinding advance.
            // Damage, floor changes and the escape timer always release immediately.
            if (brake && s.BrakeToken > 0 && t - s.BrakeSince > 1.25f)
            {
                brake = false;
                s.RoamUntil = t + .16f;
            }
            bool yielding = s.Traffic.Wait(mate, t, hazard || brake || see || t < s.RoamUntil
                || lastPlant >= 0 && site.Center == null, byTeam[s.Team]);
            if (yielding && !s.Yielding)
                yields++;
            if (!yielding && s.Yielding)
                cancelledYields++;
            s.Yielding = yielding;
            Brake(slot, s, brake || yielding, t, yielding ? (0, 0) : move);
        }
    }
}
