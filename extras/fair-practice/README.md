# FairPractice V3 (0.3.0, opt-in, Windows LAN practice)

[中文安装提示词与五分钟实测单](INSTALL.zh-CN.md) · [Build/test receipt](verification/v3.json)

This add-on is for private, conventional 5v5 practice only. It changes **server NPCs**, not a
human player's controls, matchmaking, the game executable or game security settings. It is not
a measured matchmaking rank. Nothing in this branch updates an existing installation by itself.

- **Turns:** The active stock bot profiles have separate navigation/combat spring settings.
  In addition to the reaction gate, a rate brake scales down the bot controller's existing
  [LookYawVel / LookPitchVel](https://docs.cssharp.dev/api/CounterStrikeSharp.API.Core.CCSBot.html)
  together. The three policy ceilings are 315 / 235 / 185 (roam / engaged / equipment) with
  acceleration and reversal limits. It never chooses a heading, writes eye angles, or moves
  a stationary view. These are caps on **sampled controller input rates**, not a promise that
  spectator interpolation or all engine turns stay under those numbers.
- **Sustained fire:** Native recoil and accuracy remain intact. Only confirmed full-auto
  weapon-fire events on the same item can request a short pause. The policy varies runs of
  4–8 events (3–5 when moving) with 170–300 ms pauses; the engine may stop sooner. Duplicate events do not accelerate the counter, and a blind event resets the sight gate immediately. A change
  of item, reload or natural pause resets it. No aim point, head selection, recoil correction,
  wall-spam, synthetic attack or guaranteed shot is added.
- **Movement:** Both teams yield briefly to a slower teammate in the same lane, with a
  deterministic right of way for face-to-face or imminent crossing traffic. A clear lane cancels a yield early. Humans and objective actions have
  priority. Native routing takes over on damage, hazards, ladders, doors, stuck detection and
  cooldown. On the planting side, up to two separated non-carriers check an outbound chase
  near their own site using only short recent footsteps. A return into a teammate is vetoed, converging anchor pairs are reconsidered and the escape timer is checked every tick. Others continue native navigation.
  This is **not** a new navigation mesh or a promised win-rate increase.
- **Utility:** Stock AI buys, chooses, draws and releases its own items. The add-on does not
  manufacture an equip or throw. It vetoes both native attack modes on a grenade equip notice
  and rechecks active serial, inventory, owner, held flag, draw (380 ms), stable alignment
  (125 ms), freshness of the bot's own LookAtSpot, teammates and duplicate use before the pin.
  The switch notice stays guarded across a short active-handle delay. A changed focus or aborted draw must settle again, while a reservation can follow small changes but cannot extend itself indefinitely. Missing intent blocks rather than inventing a trajectory. The native look point is a
  proxy, not proof of an intended landing spot. After a pin/throw animation starts, suppressing
  Attack could itself trigger release; the plugin **never forces release or rewrites a live
  projectile**. It separately audits the throw event, last view, owner and the observed
  [projectile's initial velocity](https://docs.cssharp.dev/api/CounterStrikeSharp.API.Core.CBaseCSGrenadeProjectile.html).
  A turn after commitment, missed tick, late event, or a native path that ignores suppression
  may still be recorded as an anomaly. A zero with no throws proves nothing.

The runtime requires `sv_lan 1`, `game_type 0`, `game_mode 1` and the release's
`botcontroller:api`. A missing API disables runtime decisions (packaged profile changes
still apply). It ignores humans, controlled bots, locked and replay slots. A known takeover stays latched for the round even if the ordinary control flags arrive late; an unattributable event cancels active tickets and waits briefly. No re-arming between round end and round start. Aim, buy, reveal
and grenade components that conflict with practice are disabled only in the selected copy.
Use a fresh, isolated practice directory. Do not install on top of V1 or on your normal game.

## Build locally

Requirements: Python 3.10+, .NET SDK 10 and the **original standard Windows** `CS2BotImprover.zip` from [v1.4.7](https://github.com/ed0ard/CS2-Bot-Improver/releases/tag/v1.4.7) or [v1.4.10](https://github.com/ed0ard/CS2-Bot-Improver/releases/tag/v1.4.10). Other versions, repacked archives and the alternative rules package are rejected. No NuGet packages, Valve content, third-party DLLs or prebuilt plug-in are included here. Keep generated files local and respect the original assets’ licenses.

From this directory, with an original ZIP you already have:

```sh
python build_plugin.py "path/to/CS2BotImprover.zip"
python windows_copy.py discover
python windows_copy.py prepare "path/to/CS2BotImprover.zip" --zip "/absolute/path/to/fresh-local-practice.zip" --copy-to "/absolute/path/to/new/Practice"
python windows_copy.py verify "/absolute/path/to/new/Practice"
```

This builds against the exact managed APIs in that ZIP. Steam lookup is read-only: app 730 manifests, library folders, no settings changes. Supply --steam and --source when necessary. The prepare step verifies every payload against the pinned standard ZIP and matching local build. It keeps an independent byte copy of the installed game, leaves its existing game identity intact, adds two private mounts, and records backed-up files plus readback hashes. All paths for output must be outside Steam. A build marker protects against accidental stale or mixed versions; it is not a publisher signature.

With no --copy-to, prepare creates or verifies a ZIP only. With --copy-to, failure of the independent-copy checks gives exit 2 and ZIP_ONLY, not success. Do not unzip manually: the overlay purposely excludes upstream gameinfo.gi, panel, online switcher, unrelated modes and identity/reveal plugins. It leaves optional command and variable unlocking disabled. No part of this installer launches the game. Re-run the same prepare command to verify an existing target. To reverse the overlay, close CS2 and run:

```sh
python windows_copy.py restore "/absolute/path/to/new/Practice"
```

Only this overlay is reversed; the independent files and backup remain. File conflicts stop rollback before the first change. A full byte copy requires enough free space for game + overlay + 2 GiB. Always check for Steam updates and use a **new** folder on a new build.

### Alternate legacy workflow (not the copy installer)

For a **separate, clean private installation** of the same supported release, close CS2 first and use the reversible workflow instead. The path must end in `game/csgo`; below, replace it with the actual absolute directory:

```sh
python practice.py check "/path/to/private/game/csgo"
python practice.py apply "/path/to/private/game/csgo" --private-copy
python practice.py status "/path/to/private/game/csgo"
python practice.py restore "/path/to/private/game/csgo"
```

The installer refuses unknown plug-ins, edits to fingerprinted files, and symlinks/junctions. It verifies the originals before use, stores backups alongside a SHA-256 manifest, and checks readback. Undo with the same tool; restore refuses unexpected edits and retains the backup. For other versions or previously modified installs, use a fresh private copy rather than forcing the hashes.

## Verification

To reproduce the CPU checks, run from this directory with the standard Windows archives for **both** versions:

```sh
python build_plugin.py path/to/v1.4.7.zip path/to/v1.4.10.zip
dotnet run -c Release --project tests/PolicyTests.csproj
dotnet run -c Release --project host-smoke/HostSmoke.csproj
dotnet run -c Release --project binary-audit/BinaryAudit.csproj -- . path/to/v1.4.7.zip path/to/v1.4.10.zip
python tests/packaging.py path/to/v1.4.7.zip path/to/v1.4.10.zip
python tests/copy_cli.py path/to/v1.4.7.zip path/to/v1.4.10.zip
```

The tests distinguish policy simulation, the real plugin's callbacks against a simulated host (not a game), compiled API use (metadata inspection) and the actual check/apply/status/restore/build entry points against both release ZIPs. Copy tests use a tiny synthetic Steam layout with the real upstream packages; no real game executable is run. Online play, Windows loading and a real map are **not** tested by these suites. Neither an in-game C+ rating nor a win-rate improvement is established.

For a manual test, start **private LAN competitive** practice and run `fp_status` in the server console. Confirm `private=True api=True armed=True` with uncontrolled bots. Compare the fraction of empty-site samples after planting, first-shot delay on a visible target, and shots during a veto. For grenade auditing, compare throw events with matched projectiles from the same bot; check unmatched events, unresolved owners and pending counts before treating a zero as success. Test human takeover and map changes too. Geometry and play feel need a real session. Use `fp_last` for the last completed LAN round on that map. Save the intact `[FP3] ... END` server line and run `python windows_copy.py evidence /path/to/console.txt`. Partial samples and warning counters get exit 3; even a clean set of samples is not an automatic gameplay verdict.

The independent overlay source is under the [MIT license](LICENSE-overlay.txt). The upstream project and its components retain [their applicable licenses](../../LICENSE).
