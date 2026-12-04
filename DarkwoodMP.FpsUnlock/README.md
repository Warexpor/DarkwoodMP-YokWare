# YokWare FPS Unlock (separate add-on, v1.6.0)

Standalone `YokWare.FpsUnlock.dll`. No dependency on the co-op mod; runs on
vanilla Darkwood and on Reoccurring Nightmare 1.1g.

## What it does

Reoccurring Nightmare hardcodes the frame rate in `Core.Awake`
(`Application.targetFrameRate = 60`, `QualitySettings.vSyncCount = 0`) on every
launch, and its video menu offers no working VSync toggle back. Vanilla
Darkwood never sets a frame target at all.

On a Nightmare build this mod re-applies your own choice after every write the
game performs (startup lock, settings init, options-menu Apply), so the cap can
never sneak back in. On a vanilla build there is no lock to lift; only the
logic fixes below apply.

## The menu toggle works again (Nightmare)

Nightmare's video menu shows a "disabled but preserved" note with a dead
toggle. The mod re-enables the button and shows its own value in the label.
Clicks are handled directly at the click entry point, because the game's
name-based dispatch never reaches the row's private handler: flipping the row
writes the mod's setting at click time (a stale menu value can never
overwrite the config), Apply persists it to the game's stored settings, and
Revert restores the stored value. Nightmare's "disabled but preserved" hover
note is rewritten in place at the popup choke point (Nightmare rewrote the
popup routine itself with name-based special cases, so the row's own popup
key was never the source). Hovering the row now says the option works again.

## Logic fixes (both editions)

The frame-rate audit found exactly two genuinely rate-broken spots, fixed here
(identical behavior at 60fps, correct everywhere else):

- Crosshair aim fade stepped a fixed 0.05 per rendered frame (twice as fast
  at 120fps). Now 3 units/sec.
- The player rotation NaN-fallback turned a fixed 5 degrees per rendered
  frame. Now 300 deg/sec.

Deliberately left alone, with reasons: force/impulse and move/translate
amounts already self-cancel across frames (per-call magnitude scales with
frame time while call count scales inversely, so the per-second total is
identical); the remaining per-frame rolls and shake are feel-only visuals.
Healing, stamina, status effects, AI timers, spawn rates and audio were
audited and are already time-based: zero sites.

## Install

- BepInEx: drop `YokWare.FpsUnlock.dll` into `BepInEx/plugins/`.
- MelonLoader: drop it into `Mods/`.

## Config

BepInEx: `BepInEx/config/com.yokware.fpsunlock.cfg` (created on first launch).
MelonLoader: the `FpsUnlock` preferences category.

- `UnlockFrameRate` (default true): lift the lock. Off = the mod does nothing.
- `VSync` (default 1): vsync count while unlocked (0 = off, 1 = on). The
  in-game toggle edits this live on Nightmare at click time: flip it, Apply,
  and both the config file and the stored setting follow.
- `TargetFrameRate` (default -1): cap while unlocked. -1 = uncapped,
  otherwise a positive cap such as 120 or 144.
- `FrameRateIndependentLogic` (default true): the two logic fixes above.
  Turn off for byte-identical vanilla/RN behavior.

## Honest caveats

Unlocking is safe to *run* but the game is not fully frame-rate clean: our
audit found about 10 sites (creature steering force, player force, crosshair
fade, a few position writes) that behave slightly differently above 60fps, and
about 30 random-roll spots that are a host-authority matter for co-op rather
than a frame-rate matter. If anything acts odd at high fps, set
`TargetFrameRate` back to 60. That restores exactly the Nightmare behavior.
