using FairPractice;

var passed = 0;
void Check(bool b, string m)
{
    if (!b)
        throw new Exception(m);
    Console.WriteLine("PASS " + m);
    passed++;
}

float First(float hz, float target, float pitch = 0)
{
    var g = new SightGate();
    float dt = 1 / hz;
    g.ShouldBlock(0, 0, 0, false, 0, .5f, .5f);
    for (int i = 1; i <= 2 * hz; i++)
    {
        float t = i * dt;
        if (!g.ShouldBlock(t, target, pitch, true, 5, .5f, .5f))
            return t;
    }

    return 99;
}

var timings = new List<string>();
foreach (int hz in new[]
{
    32,
    64,
    128
}

)
{
    float a = First(hz, 90);
    float b = First(hz, 0);
    float diag = First(hz, 70, 56.56f);
    timings.Add($"{hz}Hz: centered={b * 1000:F0}ms 90deg={a * 1000:F0}ms diagonal={diag * 1000:F0}ms");
    Check(a >= .40 && a < 1.1, $"90deg no immediate shot / can eventually fire at {hz}Hz");
    Check(b >= .27 && b < .32, $"already centered still waits at {hz}Hz");
    Check(Math.Abs(a - diag) < .1, $"diagonal cannot bypass combined angular cap at {hz}Hz");
}

var g = new SightGate();
for (int i = 0; i < 80; i++)
    CheckNoOutput(g.ShouldBlock(i / 64f, 60, 0, false, 0, .5f, .5f));
Check(true, "no native visual evidence: no shot despite 80 ticks of looking");
void CheckNoOutput(bool b)
{
    if (!b)
        throw new Exception("visibility bypass");
}

float t0 = 2;
for (int i = 0; i < 60; i++)
    g.ShouldBlock(t0 + i / 64f, 60, 0, true, 7, .4f, .6f);
Check(!g.ShouldBlock(2.95f, 60, 0, true, 7, .5f, .5f), "unoccluded stable native target can fire");
Check(g.ShouldBlock(2.96f, 60, 0, true, 9, 0, 0), "visible target switch resets reaction");
Check(g.ShouldBlock(2.98f, 60, 0, false, 0, 0, 0) && g.ShouldBlock(3, 60, 0, true, 9, .5f, .5f), "losing and regaining sight reacquires");
Check(g.ShouldBlock(3.01f, float.NaN, 0, true, 9, 0, 0), "non-finite angle fails closed");
Check(MathF.Abs(Ang.Delta(-179, 179) - 2) < .01, "yaw wraps across 180 degrees");
var u = new Random(42);
float[] samples = Enumerable.Range(0, 10000).Select(_ => SightGate.Reaction(u.NextSingle(), u.NextSingle())).Order().ToArray();
Check(samples[0] >= .2 && samples[^1] <= .34 && samples[1000] < .24 && samples[9000] > .3, "10k seeded encounter latencies bounded and dispersed");
var q = new SiteSquad();
P3 c = new(0, 0, 0);
var team = new[]
{
    new Mate(1, new(-130, 0, 0)),
    new Mate(2, new(160, 0, 0)),
    new Mate(3, new(180, 30, 0)),
    new Mate(4, new(15, 0, 240)),
    new Mate(5, new(0, 0, 0), false)
};
q.Start(c, 0, 40, true);
q.SelectAnchors(0, team);
Check(q.Anchors.Count == 2 && q.Anchors.ContainsKey(1) && !q.Anchors.ContainsKey(4) && !q.Anchors.ContainsKey(5), "two separated human-free same-floor anchors");
int first = q.Anchors.Keys.First(), other = team.First(m => !q.Anchors.ContainsKey(m.Slot) && m.Bot && m.Pos.Z == 0).Slot;
Check(q.Brake(first, new(-290, 0, 0), new(-160, 0, 0), false, false), "outgoing anchor held at site");
Check(!q.Brake(first, new(-290, 0, 0), new(160, 0, 0), false, false), "inward reposition permitted");
Check(!q.Brake(first, new(-290, 0, 0), new(-160, 0, 0), true, true), "combat/fire/hazard releases hold");
Check(!q.Brake(other, new(-290, 0, 0), new(-160, 0, 0), false, false), "support free to rotate");
var surviving = team.Where(m => m.Slot != first).ToArray();
q.SelectAnchors(1, surviving);
Check(!q.Anchors.ContainsKey(first), "dead anchor replaced only by living teammate");
q.SelectAnchors(31, team);
Check(q.Center == null && !q.Brake(first, c, new(-99, 0, 0), false, true), "near expiry: release for native escape");
q.Start(c, 0, 1.25f, false);
q.SelectAnchors(1.26f, team);
Check(q.Center == null, "carrier left zone before plant: no stale site");
q.Start(c, 0, 40, true);
q.Start(new(500, 0, 0), 1, 1, false);
Check(q.Center == c && q.Planted, "carrier cannot override actual plant");
q.Clear();
q.Start(c, 0, 40, true);
q.SelectAnchors(0, new[] { new Mate(1, c), new Mate(2, new(10, 0, 0)), new Mate(3, new(20, 0, 0)) });
Check(q.Anchors.Count == 1, "no duplicate stacked anchor when a second spot unavailable");
var ut = new UtilityTeam();
var mates = new[]
{
    new Mate(2, new(60, 0, 0)),
    new Mate(1, c)
};
Check(ut.Veto(2, 1, c, 0, Nade.HE, true, false, 0, mates), "mate in forward corridor: withhold HE before pin");
Check(!ut.Veto(2, 1, c, 180, Nade.HE, true, false, 0, mates), "teammate behind is no veto");
Check(!ut.Veto(2, 1, c, 0, Nade.HE, true, true, 0, mates), "pin already pulled: never cancel or synthesize release");
Check(!ut.Veto(2, 1, c, 0, Nade.Smoke, true, false, 0, mates), "safe teammate smoke isn't treated as damage");
ut.Confirm(2, Nade.Smoke, c, 15, 1);
Check(ut.Veto(2, 1, c, 20, Nade.Smoke, true, false, 3, mates), "same team duplicate smoke nearby deferred");
Check(!ut.Veto(3, 3, c, 20, Nade.Smoke, true, false, 3, mates) && !ut.Veto(2, 1, c, 80, Nade.Smoke, true, false, 3, mates), "enemy or different-direction throws don't suppress");
Check(!ut.Veto(2, 1, c, 20, Nade.Smoke, true, false, 4.51f, mates), "utility cooldown expires");
ut.Clear();
Check(!ut.Veto(2, 1, c, 20, Nade.Smoke, true, false, 1, mates), "round reset clears utility cooldown");
Check(Gear.Kind("weapon_incgrenade") == Nade.Fire && Gear.Kind("flashbang") == Nade.Flash && !Gear.IsGun("weapon_smokegrenade") && !Gear.IsGun("weapon_c4") && Gear.IsGun("weapon_ak47"), "fire gate excludes C4, knives and grenade release");
Check(Gear.HasAlternateFire("weapon_revolver") && !Gear.HasAlternateFire("weapon_awp"), "secondary shot is gated without blocking a scoped rifle’s zoom");
Check(ut.Veto(2, 1, c, 90, Nade.HE, false, false, 3, mates), "no owned utility: never permit starting a throw");
var intent = new UtilityTeam();
var none = Array.Empty<Mate>();
Check(!intent.Veto(2, 1, c, 0, Nade.Smoke, true, false, 0, none) && intent.Veto(2, 2, c, 2, Nade.Smoke, true, false, .02f, none), "same-frame equipped smoke intent has one leader, not two");
Check(!intent.Veto(2, 2, c, 2, Nade.Smoke, true, true, .03f, none), "already primed second grenade never suppressed");
Check(!intent.Veto(2, 2, c, 2, Nade.Smoke, true, false, .67f, none), "abandoned intent expires even without a throw event");
Check(!intent.Veto(2, 3, c, 92, Nade.Smoke, true, false, .7f, none), "independent angle can use utility in parallel");
var audit = new ThrowAudit();
audit.Note(1, Nade.HE, 0, false);
audit.Note(1, Nade.HE, .04f, true);
Check(audit.Pairs == 1 && audit.Pending == 0, "native event before physical projectile pairs one-to-one");
audit.Note(1, Nade.Flash, 1, true);
audit.Note(1, Nade.Flash, 1.06f, false);
Check(audit.Pairs == 2 && audit.Pending == 0, "projectile arriving first also pairs");
audit.Note(1, Nade.Smoke, 2, true);
audit.Note(1, Nade.Smoke, 2.02f, true);
audit.Note(1, Nade.Smoke, 2.03f, false);
audit.Age(3);
Check(audit.Pairs == 3 && audit.OrphanProjectiles == 1, "two projectiles for one throw flag one unmatched projectile");
audit.Note(3, Nade.HE, 4, true);
audit.Note(4, Nade.HE, 4, false);
audit.Age(5);
Check(audit.OrphanProjectiles == 2 && audit.OrphanEvents == 1, "different owner/pawn cannot pair or duplicate an event");
audit.Clear();
Check(audit.Pairs == 0 && audit.Pending == 0 && audit.OrphanProjectiles == 0, "new round isolates audit");
var guard = new SiteSquad();
guard.Start(c, 0, 50, true);
float px = 210, vel = 225, dt = 1f / 64, furthest = px;
P3? crumb = null;
float footT = -99;
bool held = false;
guard.SelectAnchors(0, new[] { new Mate(1, new(px, 0, 0)), new Mate(2, new(-140, 0, 0)), new Mate(3, new(10, 0, 0)), new Mate(4, new(100, 0, 0)) });
// Use the right-side latched slot chosen by the policy, not merely membership at index 1.
int east = guard.Anchors.Keys.First(x => guard.Anchors[x].X > 150);
for (int i = 0; i < 64 * 30; i++)
{
    float now = i * dt;
    var here = new P3(px, 0, 0);
    if (guard.SaveFootstep(east, here))
    {
        crumb = here;
        footT = now;
    }

    held = guard.Brake(east, here, new(vel, 0, 0), false, held);
    var cmd = SiteSquad.WalkBack(here, crumb, now - footT, 0);
    vel = held ? 225 * cmd.f : 225;
    px += vel * dt;
    furthest = Math.Max(furthest, px);
}

Console.WriteLine("max attempted-chase radius=" + furthest);
Check(furthest < SiteSquad.Edge + 12, "30s persistent outward chase stays inside site (simulated 64Hz, no walls)");
Check(SiteSquad.WalkBack(c, new P3(200, 0, 0), 0, 0) == (0, 0) && SiteSquad.WalkBack(c, new P3(20, 0, 30), 0, 0) == (0, 0), "no straight-line return from distant or different-floor position");
Check(SiteSquad.WalkBack(c, new P3(20, 0, 0), 3, 0) == (0, 0) && SiteSquad.WalkBack(c, new P3(20, 0, 0), .2f, 0).f > 0, "only a recent actually visited footstep is eligible for backtracking");
Console.WriteLine("site chase max distance=" + furthest.ToString("F1") + " (simulation units; guard edge 270)");
Console.WriteLine("policy assertions=" + passed);
Console.WriteLine(string.Join(Environment.NewLine, timings));
Console.WriteLine($"10k sampled delay ms: min={samples[0] * 1000:F1} p50={samples[5000] * 1000:F1} p95={samples[9500] * 1000:F1} max={samples[^1] * 1000:F1}");

// V2: bounded, direction-preserving velocity cuts, including diagonal and reversal.
foreach (int hz in new[] { 32, 64, 128 })
{
    float tick = 1f / hz;
    foreach (var pace in Enum.GetValues<Pace>())
    {
        var limiter = new TurnBrake();
        float max = 0;
        for (int i = 0; i < hz * 2; i++)
        {
            var v = limiter.Step(10 + i * tick, tick, 960, -720, pace);
            float speed = MathF.Sqrt(v.YawRate * v.YawRate + v.PitchRate * v.PitchRate);
            CheckNoOutput(v.Valid && v.Reduced && speed <= TurnBrake.Limit(pace) + .0001f);
            CheckNoOutput(v.YawRate > 0 && Math.Abs(v.PitchRate / v.YawRate + .75f) < .00001f);
            max = Math.Max(speed, max);
        }
        Check(Math.Abs(max - TurnBrake.Limit(pace)) < .001, $"{hz}Hz {pace}: combined angular velocity reaches, never exceeds {max:F0} without steering");
        var reversed = limiter.Step(12, tick, -960, 720, pace);
        Check(reversed.YawRate < 0 && Math.Abs(reversed.YawRate) <= 1450 * tick, $"{hz}Hz {pace}: reversal restarts acceleration");
        var stopped = limiter.Step(12 + tick, tick, 0, 0, pace);
        CheckNoOutput(!stopped.Reduced && stopped.YawRate == 0 && stopped.PitchRate == 0);
    }
}
var turns = new TurnBrake();
var random = new Random(813);
for (int i = 0; i < 100000; i++)
{
    float a = 8e3f * random.NextSingle() - 4e3f, b = 8e3f * random.NextSingle() - 4e3f;
    var pace = (Pace)(i % 3);
    var v = turns.Step(i / 64f, 1f / 64f, a, b, pace);
    float n = MathF.Sqrt(v.YawRate * v.YawRate + v.PitchRate * v.PitchRate);
    CheckNoOutput(v.Valid && n <= TurnBrake.Limit(pace) + .0001f && Math.Abs(v.YawRate) <= Math.Abs(a) && Math.Abs(v.PitchRate) <= Math.Abs(b));
    CheckNoOutput(v.YawRate * a >= 0 && v.PitchRate * b >= 0 && Math.Abs(v.YawRate * b - v.PitchRate * a) < .26f);
}
Check(true, "100,000 deterministic rate samples: no added speed, no redirected motion");
Check(!turns.Step(1, .01f, float.NaN, 0, Pace.Roam).Valid, "invalid turn is not written to NPC");
var soft = turns.Step(4, .01f, 1, -2, Pace.Roam);
Check(!soft.Reduced && soft.YawRate == 1 && soft.PitchRate == -2, "slow native motion unaffected");

foreach (bool moving in new[] { true, false })
{
    int lo = 99, hi = 0;
    for (int j = 0; j <= 100; j++)
    {
        var rhythm = new BurstRhythm();
        int n = 0;
        while (n++ < 10 && !rhythm.Shot(8, n * .06f, moving, j / 100f, j / 100f)) { }
        CheckNoOutput(rhythm.Resting(8, n * .06f + .165f) && !rhythm.Resting(9, n * .06f));
        CheckNoOutput(!rhythm.Resting(8, n * .06f + .301f));
        CheckNoOutput(!rhythm.Shot(8, n * .06f + .301f, moving, 0, 0) && rhythm.Run == 1);
        lo = Math.Min(n, lo); hi = Math.Max(n, hi);
    }
    Check(lo == (moving ? 3 : 4) && hi == (moving ? 5 : 8), $"native event cadence moving={moving}: runs {lo}..{hi}; item-specific bounded pauses");
}
var burst = new BurstRhythm();
burst.Shot(33, 1, true, 0, 0);
burst.Shot(33, 1.1f, true, 0, 0);
Check(!burst.Shot(33, 1.5f, true, 0, 0) && burst.Run == 1, "already paused native burst starts afresh");
burst.Clear();
Check(!burst.Resting(33, 1.5f) && burst.Run == 0, "reload, round reset or swap clears burst state");

ThrowFrame Frame(int n) => new(10 + n / 64f, 501, Nade.Flash, true, true, false, 0, 0,
    new P3(0, 0, 64), new P3(300, 0, 64), 10, 3);
var draw = new DrawGate();
var states = new List<ThrowState>();
for (int i = 0; i < 40; i++)
{
    var v = draw.Observe(Frame(i));
    draw.Allow(v, true);
    states.Add(v);
}
Check(states[0] == ThrowState.Drawing && states[24] == ThrowState.Drawing && states[25] == ThrowState.Waiting && states.IndexOf(ThrowState.Eligible) == 33, "real same-item draw then continuous settled interval before native eligibility");
Check(draw.Observe(Frame(40) with { Committed = true }) == ThrowState.Committed && !draw.BadCommit, "already primed: no late Attack cancellation");
Check(draw.Consume(Frame(40).Time, 501, Nade.Flash, true, 0, 0) && !draw.Consume(Frame(40).Time, 501, Nade.Flash, true, 0, 0), "one native release cannot acquire two fresh receipts");
Check(draw.Observe(Frame(41) with { Committed = true }) == ThrowState.Committed && !draw.BadCommit, "post-release animation does not invent another anomaly");
Check(draw.Observe(Frame(42)) == ThrowState.Drawing, "second item of same kind still needs a new complete draw");
foreach (var (label, frame, expected) in new (string, ThrowFrame, ThrowState)[]
{
    ("backwards", Frame(0) with { Yaw = 180 }, ThrowState.FacingAway),
    ("sideways", Frame(0) with { Yaw = 90 }, ThrowState.FacingAway),
    ("pitch mismatch", Frame(0) with { Pitch = 75 }, ThrowState.FacingAway),
    ("missing active owner", Frame(0) with { Owned = false }, ThrowState.Missing),
    ("not in hand", Frame(0) with { Held = false }, ThrowState.Missing),
    ("invalid handle", Frame(0) with { Item = uint.MaxValue }, ThrowState.Missing),
    ("no focus", Frame(0) with { Focus = default }, ThrowState.NoIntent),
    ("stale focus", Frame(0) with { FocusSince = 2 }, ThrowState.NoIntent),
    ("future focus", Frame(0) with { FocusSince = 11 }, ThrowState.NoIntent),
    ("NaN focus", Frame(0) with { Focus = new(float.NaN, 0, 0) }, ThrowState.NoIntent),
})
{
    draw.Clear();
    var state = ThrowState.Idle;
    for (int i = 0; i < 50; i++)
    {
        state = draw.Observe(frame with { Time = Frame(i).Time });
        CheckNoOutput(state != ThrowState.Eligible);
    }
    Check(state == expected, $"50 ticks {label} vetoed before pin");
}
DrawGate Ready()
{
    var x = new DrawGate();
    for (int i = 0; i < 48; i++)
        x.Allow(x.Observe(Frame(i)), true);
    return x;
}
Check(Ready().Observe(Frame(48) with { Item = 502 }) == ThrowState.Drawing, "same kind different handle resets switch proof");
Check(Ready().Observe(Frame(48) with { Yaw = 15 }) == ThrowState.Turning, "sharp motion inside the cone also resets settlement");
Check(Ready().Observe(Frame(48) with { Yaw = -179 }) == ThrowState.FacingAway, "last-tick pre-pin reversal closes both buttons");
Check(Ready().Observe(Frame(48) with { Owned = false }) == ThrowState.Missing, "last-tick inventory removal invalidates proof");
Check(Ready().Observe(Frame(63)) == ThrowState.Drawing, "missing tick interval cannot count as steady");
Check(Ready().Observe(Frame(20)) == ThrowState.Drawing, "time rollback invalidates switch");
var late = Ready();
Check(late.Observe(Frame(48) with { Yaw = 175, Committed = true }) == ThrowState.Committed && late.BadCommit && !late.Consume(Frame(48).Time, 501, Nade.Flash, true, 175, 0), "late reversal reported without injecting or forcing a release");
Check(!Ready().Consume(Frame(48).Time, 501, Nade.Flash, true, 180, 0) && !Ready().Consume(Frame(48).Time, 502, Nade.Flash, true, 0, 0) && !Ready().Consume(Frame(48).Time, 501, Nade.Flash, false, 0, 0), "release requires last-tick direction, exact active entity and ownership");
Check(DrawGate.InCone(-179, 0, new(-100, 1, 0)) && !DrawGate.InCone(0, 0, new(-1, 0, 0)) && !DrawGate.InCone(0, 0, default), "native heading wraps cleanly and rejects reverse or zero vector");
var rear = new Mate(1, default, true, new(190, 0, 0));
var front = new Mate(2, new(61, 0, 0), true, new(70, 0, 0));
var traffic = new Traffic();
Check(traffic.Wait(rear, 0, false, [front]) && !new Traffic().Wait(front, 0, false, [rear]), "rear slows, lead bot still advances");
Check(traffic.Wait(rear, .1f, false, [front]) && !traffic.Wait(rear, .21f, false, [front]) && !traffic.Wait(rear, .36f, false, [front]), "brief yield releases and native navigation gets cooldown");
Check(!new Traffic().Wait(rear, 0, false, [front with { Pos = new(61, 0, 90) }]) && !new Traffic().Wait(rear, 0, false, [front with { Pos = new(61, 50, 0) }]), "other floor / clear lane: no stall");
var opposed = front with { Vel = new(-190, 0, 0) };
Check(new Traffic().Wait(opposed, 0, false, [rear]) && !new Traffic().Wait(rear, 0, false, [opposed]), "head-on NPC pair has exactly one yielding side");
Check(new Traffic().Wait(rear, 0, false, [opposed with { Bot = false }]) && !new Traffic().Wait(rear with { Bot = false }, 0, false, [front]), "human has priority and cannot be controlled");
Check(!new Traffic().Wait(rear with { Priority = true }, 0, false, [front]), "objective runner has right of way");
var release = new Traffic();
Check(release.Wait(rear, 0, false, [front]) && !release.Wait(rear, .02f, true, [front]), "hazard or combat cancels existing yield immediately");
var priority = new SiteSquad();
priority.Start(default, 0, 1.25f, false);
priority.SelectAnchors(0, [rear with { Priority = true }, front]);
Check(!priority.Anchors.ContainsKey(rear.Slot) && priority.Anchors.ContainsKey(front.Slot), "pre-plant carrier never drafted to hold");
// V3: scheduling boundaries, not just happy-path ticks.
var stable = Ready();
Check(stable.Observe(Frame(48) with { Focus = new(300, 60, 64) }) == ThrowState.Turning, "intent jumps inside allowed cone: re-settle from scratch");
Check(Ready().Observe(Frame(48) with { FocusDuration = 0 }) == ThrowState.NoIntent, "zero-duration focus never earns throw permission");
var interrupted = Ready();
interrupted.Observe(Frame(48) with { Committed = true });
Check(interrupted.InProgress && interrupted.Observe(Frame(49)) == ThrowState.Drawing && !interrupted.InProgress, "interrupted native throw requires a new physical draw");
var expired = new UtilityTeam();
bool Reserved(int slot, float now, float heading = 0) => !expired.Veto(2, slot, c, heading, Nade.Smoke, true, false, now, none);
Check(Reserved(1, 5) && !Reserved(1, 5.66f) && Reserved(2, 5.66f) && !Reserved(1, 5.85f), "expired first lease does not admit a second simultaneous leader");
expired.Release(2);
Check(Reserved(1, 5.86f), "ownership loss immediately releases lane");
Check(Reserved(1, 6.52f, 90) && Reserved(2, 6.52f), "abandoned lane does not block a changed direction");
expired.Clear();
for (int tick = 0; tick < 20000; tick++)
{
    bool firstOk = Reserved(1 + tick % 2, tick / 64f);
    bool secondOk = Reserved(2 - tick % 2, tick / 64f);
    CheckNoOutput(firstOk != secondOk);
}
Check(true, "20,000 alternating host orders: exactly one leader per stable lane");
var exiting = new Traffic();
Check(exiting.Wait(rear, 0, false, [front]) && !exiting.Wait(rear with { Vel = default }, .02f, false, [front with { Pos = new(80, 64, 0) }]), "leave lane: cancel yield while our velocity is zero");
Check(!new Traffic().Wait(rear with { Vel = new(float.NaN,0,0) }, 0, false, [front]), "bad movement coordinates never create a traffic intervention");
Check(!SiteSquad.ReturnClear(1, c, new(48,0,0), [front]) && SiteSquad.ReturnClear(1, c, new(48,0,0), [front with { Pos = new(61, 0, 64) }]), "never reverse into a teammate, but ignore other floors");
Check(!SiteSquad.ReturnClear(1, c, new(85,0,0), []) && !SiteSquad.ReturnClear(1,c,null,[]), "missing or distant return sample cannot become a route");
var flat = new SiteSquad();
flat.Start(c, 10, 40, true);
flat.SelectAnchors(10, [new(1,new(10,0,0)),new(2,new(250,0,0)),new(3,new(-190,0,0))]);
Check(flat.Anchors.ContainsKey(1) && flat.Anchors.ContainsKey(2), "site keeps a nearby anchor and one widely separated teammate");
flat.SelectAnchors(10.2f, [new(1,new(10,0,0)),new(2,new(46,0,0)),new(3,new(-190,0,0))]);
Check(flat.Anchors.ContainsKey(1) && !flat.Anchors.ContainsKey(2) && flat.Anchors.ContainsKey(3), "stacked anchors split by releasing one to native routing");
Check(!flat.Brake(1,new(300,0,0),new(-200,0,0),false,true), "inward reposition releases an existing outbound hold");
flat.Expire(41);
Check(flat.Center == null && flat.Anchors.Count == 0, "expiry between anchor scans immediately restores native escape");
var stalled = new TurnBrake();
var start = stalled.Step(1, dt, 1000, 0, Pace.Engaged);
Check(stalled.Step(1.15f, dt, 1000, 0, Pace.Engaged).YawRate <= start.YawRate + 1150 * dt * 1.251f, "host hitch cannot accumulate a large catch-up rotation");
burst.Shot(42, 2, false, 0, 0);
burst.Shot(42, 2, false, 0, 0);
Check(burst.Run == 1, "duplicate callbacks in a simulation tick are not two native shots");
var crossing = new Mate(2, new(60, 60, 0), true, new(0, -190, 0));
var crossGate = new Traffic();
Check(crossGate.Wait(crossing, 0, false, [rear]) && !new Traffic().Wait(rear, 0, false, [crossing]), "converging right-angle crossing: one teammate yields before physical contact");
Check(!crossGate.Wait(crossing with { Vel = default }, dt, false, [rear with { Vel = new(-190, 0, 0) }]), "early crossing brake clears if runner reverses");
Check(!new Traffic().Wait(rear, 0, false, [crossing with { Bot = false, Vel = new(0,190,0) }]), "moving away beside a doorway is no trigger");
Check(new Traffic().Wait(rear, 0, false, [crossing with { Priority = true }]), "crossing priority overrides slot order");
expired.Clear();
Check(Reserved(1, 0) && Reserved(1, .1f, 18) && !Reserved(2, .1f, 38), "flight reservation tracks slight direction changes without double approval");
Check(!Reserved(1, .66f, 18) && Reserved(2, .66f, 38), "reservation movement never renews original expiry");
Console.WriteLine("V3 cumulative policy assertions=" + passed);
