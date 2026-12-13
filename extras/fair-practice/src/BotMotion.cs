// SPDX-License-Identifier: MIT
// Server NPC policy only. No player input, target acquisition, camera angles or shot synthesis.
namespace FairPractice;

public enum Pace { Roam, Engaged, Utility }
public readonly record struct Damping(float YawRate, float PitchRate, bool Reduced, bool Valid);

// Slow only the bot controller's existing angular motion. Never select a direction, turn a
// stationary bot, seek an opponent, or feed the sight gate's virtual camera back to the game.
public sealed class TurnBrake
{
    float last = -1, prevY, prevP;
    public static float Limit(Pace pace) => pace switch
    {
        Pace.Utility => 185f,
        Pace.Engaged => 235f,
        _ => 315f
    };

    public Damping Step(float t, float tick, float yawRate, float pitchRate, Pace pace)
    {
        float speed = MathF.Sqrt(yawRate * yawRate + pitchRate * pitchRate);
        if (!float.IsFinite(speed) || !float.IsFinite(t) || !float.IsFinite(tick) || tick <= 0)
        {
            last = -1;
            return new(yawRate, pitchRate, false, false);
        }
        if (last < 0 || t < last || t - last > .2f)
        {
            prevY = prevP = 0;
            last = t - tick;
        }
        // An engine stall is not motion credit: no one-frame catch-up jerk.
        float dt = Math.Clamp(t - last, 0, Math.Min(.05f, tick * 1.25f));
        last = t;
        float along = speed == 0 ? 0 : Math.Max(0, (yawRate * prevY + pitchRate * prevP) / speed);
        float accel = pace switch { Pace.Utility => 940, Pace.Engaged => 1150, _ => 1450 };
        float limit = Math.Min(Limit(pace), along + accel * dt);
        float scale = speed <= limit ? 1 : limit / speed;
        prevY = yawRate * scale;
        prevP = pitchRate * scale;
        return new(prevY, prevP, scale < 1, true);
    }
}

// Operates only on confirmed full-auto weapon_fire events, not attempted inputs.
// Vetoes the next native attack briefly, never changes recoil, accuracy or view direction.
public sealed class BurstRhythm
{
    uint handle;
    float lastShot, restUntil;
    int count, limit;
    public int Run => count;
    public void Clear()
    {
        handle = 0;
        lastShot = restUntil = -1;
        count = limit = 0;
    }
    public bool Resting(uint item, float t) => item == handle && t >= lastShot && t < restUntil;
    public bool Shot(uint item, float t, bool moving, float rollLength, float rollRest)
    {
        if (item == 0 || item == uint.MaxValue || !float.IsFinite(t))
            return false;
        if (item == handle && t == lastShot)
            return false; // Duplicate delivery within one simulation frame.
        if (item != handle || t < lastShot || t - lastShot > .31f || (restUntil > 0 && t >= restUntil))
        {
            Clear();
            handle = item;
        }
        if (count == 0)
            limit = (moving ? 3 : 4) + (int)(Math.Clamp(rollLength, 0, .999f) * (moving ? 3 : 5));
        count++;
        lastShot = t;
        if (count < limit || restUntil > t)
            return false;
        restUntil = t + .17f + .13f * Math.Clamp(rollRest, 0, 1);
        return true;
    }
}

public enum ThrowState { Idle, Missing, Drawing, NoIntent, FacingAway, Turning, Waiting, Eligible, Committed }

// Only observes the native weapon selected by the bot. No synthetic selection, launch or release.
// LookAtSpot is the bot's own point of attention, not a world query or an enemy position lookup.
public readonly record struct ThrowFrame(float Time, uint Item, Nade Kind, bool Owned, bool Held,
    bool Committed, float Yaw, float Pitch, P3 Eye, P3 Focus, float FocusSince, float FocusDuration);

public sealed class DrawGate
{
    public const float DrawSeconds = .38f, SettleSeconds = .125f;
    uint item;
    Nade kind;
    float first, last = -1, steady = -1, yaw, pitch;
    bool permitted, consumed, committed;
    P3 priorFocus;
    public bool InProgress => committed;
    public bool BadCommit { get; private set; }
    public void Clear()
    {
        last = steady = -1;
        permitted = consumed = committed = BadCommit = false;
        priorFocus = default;
        item = 0;
        kind = Nade.None;
    }

    public static bool InCone(float yaw, float pitch, P3 direction)
    {
        float d2 = direction.X * direction.X + direction.Y * direction.Y;
        float d = MathF.Sqrt(d2 + direction.Z * direction.Z);
        if (!float.IsFinite(d) || d2 < 1 || !float.IsFinite(yaw) || !float.IsFinite(pitch) || MathF.Abs(pitch) > 90)
            return false;
        float y = yaw * MathF.PI / 180, p = pitch * MathF.PI / 180;
        float horizontal = direction.X * MathF.Cos(y) + direction.Y * MathF.Sin(y);
        // A high arc is allowed, a sideways/backwards direction is not.
        return horizontal >= .951f * MathF.Sqrt(d2)
            && horizontal * MathF.Cos(p) - direction.Z * MathF.Sin(p) >= .80f * d;
    }

    static bool Similar(P3 a, P3 b)
    {
        float d = MathF.Sqrt((a.X*a.X + a.Y*a.Y + a.Z*a.Z) * (b.X*b.X + b.Y*b.Y + b.Z*b.Z));
        return d > 0 && float.IsFinite(d) && a.X*b.X + a.Y*b.Y + a.Z*b.Z >= .990f * d;
    }

    public ThrowState Observe(ThrowFrame frame)
    {
        var f = frame;
        float t = f.Time;
        bool owned = f.Item is not (0 or uint.MaxValue) && f.Kind != Nade.None && f.Owned && f.Held;
        bool same = last >= 0 && t >= last && t - last <= .12f && f.Item == item && f.Kind == kind;
        if (!same)
        {
            Clear();
            first = t;
            item = f.Item;
            kind = f.Kind;
        }
        float dt = t - last;
        float dy = Ang.Delta(f.Yaw, yaw), dp = f.Pitch - pitch;
        bool stable = same && dt > 0 && dy * dy + dp * dp <= 70 * 70 * dt * dt;
        yaw = f.Yaw;
        pitch = f.Pitch;
        last = t;
        var delta = new P3(f.Focus.X - f.Eye.X, f.Focus.Y - f.Eye.Y, f.Focus.Z - f.Eye.Z);
        bool known = f.FocusDuration > 0 && float.IsFinite(f.FocusSince) && float.IsFinite(f.FocusDuration) && f.FocusSince > 0
            && t >= f.FocusSince && t - f.FocusSince <= Math.Min(f.FocusDuration, 4f)
            && f.Focus != default && delta.Dist2D(default) >= 8;
        bool facing = known && InCone(yaw, pitch, delta);
        // Re-aiming across the allowed cone is not the same as settling on one intent.
        bool changed = priorFocus != default && !Similar(priorFocus, delta);
        priorFocus = delta;
        if (f.Committed)
        {
            committed = true;
            // Removing Attack after the pin can itself release the item. Never do that.
            // A late equipment/orientation discontinuity is a failed observation, not a pass.
            if (!consumed)
                BadCommit |= !same || !permitted || !owned || !facing || changed;
            return ThrowState.Committed;
        }
        permitted = false;
        BadCommit = false;
        if (consumed || committed)
        {
            consumed = committed = false;
            first = t;
            steady = -1;
        }
        if (!owned || !float.IsFinite(t))
        {
            Clear();
            return ThrowState.Missing;
        }
        if (t - first < DrawSeconds || !facing || !stable || changed)
            steady = -1;
        else if (steady < 0)
            steady = t;
        if (t - first < DrawSeconds)
            return ThrowState.Drawing;
        if (!known)
            return ThrowState.NoIntent;
        if (!facing)
            return ThrowState.FacingAway;
        if (!stable || changed)
            return ThrowState.Turning;
        if (t - steady < SettleSeconds)
            return ThrowState.Waiting;
        return ThrowState.Eligible;
    }

    // The caller can still veto for a teammate, reservation, missing API or other constraint.
    public void Allow(ThrowState state, bool accepted)
    {
        if (state != ThrowState.Committed)
            permitted = state == ThrowState.Eligible && accepted;
    }

    // A throw event is separate from actual projectile evidence. Check once per item/event.
    public bool Consume(float t, uint active, Nade k, bool owned, float eyeYaw, float eyePitch)
    {
        bool ok = permitted && !BadCommit && owned && active == item && k == kind
            && t >= last && t - last <= .08f && MathF.Abs(Ang.Delta(eyeYaw, yaw)) <= 10
            && MathF.Abs(eyePitch - pitch) <= 10;
        consumed = true;
        permitted = false;
        return ok;
    }
}

// Small, bounded right-of-way intervention. Never chooses a route, reads an enemy's
// location, or freezes both bots head-on. Native navigation runs throughout the cooldown.
public sealed class Traffic
{
    float yieldUntil = -1, rethink = -1, last = -1;
    int blocker = -1;
    float headingX, headingY, approachSpeed;

    // Predict one short, crossing teammate encounter. Do not infer a future route:
    // the prediction expires on the next sample if the teammate turns away.
    static bool Crossing(float x, float y, float ux, float uy, float speed, P3 other)
    {
        if (!other.Valid || other.Dist2D(default) < 66 || x * ux + y * uy <= 0
            || MathF.Abs(other.X * uy - other.Y * ux) < 45)
            return false;
        float rx = other.X - speed * ux, ry = other.Y - speed * uy;
        float t = -(x * rx + y * ry) / (rx * rx + ry * ry);
        if (!float.IsFinite(t) || t <= 0 || t > .34f)
            return false;
        float px = x + t * rx, py = y + t * ry;
        return px * px + py * py < 31 * 31;
    }
    public bool Wait(Mate mine, float now, bool release, IReadOnlyList<Mate> mates)
    {
        if (now < last || now - last > .25f)
            yieldUntil = rethink = -1;
        last = now;
        if (release || mine.Priority || !mine.Bot || !mine.Pos.Valid || !mine.Vel.Valid || !float.IsFinite(now))
        {
            yieldUntil = -1;
            rethink = now + .22f;
            return false;
        }
        if (now < yieldUntil)
        {
            // The prior blocker moved, died, changed floor, or left the lane: no
            // remaining reason to stop. Do not evaluate using our now-zero velocity.
            foreach (var m in mates)
            {
                if (m.Slot != blocker || !m.Pos.Valid || MathF.Abs(mine.Pos.Z - m.Pos.Z) > 36)
                    continue;
                float x = m.Pos.X - mine.Pos.X, y = m.Pos.Y - mine.Pos.Y;
                float front = x * headingX + y * headingY;
                if (front is > 0 and < 106 && (MathF.Abs(x * headingY - y * headingX) < 38 ||
                    Crossing(x, y, headingX, headingY, approachSpeed, m.Vel)))
                    return true;
            }
            yieldUntil = -1;
            return false;
        }
        if (now < rethink)
            return false;
        float speed = mine.Vel.Dist2D(default);
        if (!float.IsFinite(speed) || speed < 66)
            return false;
        float ux = mine.Vel.X / speed, uy = mine.Vel.Y / speed;
        foreach (var mate in mates)
        {
            if (!mate.Pos.Valid || !mate.Vel.Valid || mate.Slot == mine.Slot || MathF.Abs(mine.Pos.Z - mate.Pos.Z) > 36)
                continue;
            float x = mate.Pos.X - mine.Pos.X, y = mate.Pos.Y - mine.Pos.Y;
            float ahead = x * ux + y * uy, side = MathF.Abs(x * uy - y * ux);
            float partnerSpeed = mate.Vel.X * ux + mate.Vel.Y * uy;
            if (ahead <= 0 || ahead > 94)
                continue;
            bool crossing = Crossing(x, y, ux, uy, speed, mate.Vel);
            if (!crossing && (side >= 34 || speed - partnerSpeed < 35))
                continue;
            // Moving head-on or across paths: human, objective, then lower slot goes first.
            if (mate.Bot && !mate.Priority && mate.Vel.Dist2D(default) >= 66 &&
                (partnerSpeed < 10 || crossing) && mine.Slot < mate.Slot)
                continue;
            blocker = mate.Slot;
            approachSpeed = speed;
            headingX = ux;
            headingY = uy;
            yieldUntil = now + .18f + .02f * (mine.Slot % 4);
            rethink = yieldUntil + .6f;
            return true;
        }
        return false;
    }
}
