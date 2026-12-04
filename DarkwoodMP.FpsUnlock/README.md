# YokWare FPS Unlock (separate add-on, v1.0.0)

Standalone `YokWare.FpsUnlock.dll`. No dependency on the co-op mod; runs on
vanilla Darkwood and on Reoccurring Nightmare 1.1g.

## What it does

Reoccurring Nightmare hardcodes the frame rate in `Core.Awake`
(`Application.targetFrameRate = 60`, `QualitySettings.vSyncCount = 0`) on every
launch, and its video menu offers no working VSync toggle back. Vanilla
Darkwood never sets a frame target at all.

On a Nightmare build this mod re-applies your own choice after every write the
game performs (startup lock, settings init, options-menu Apply), so the cap can
never sneak back in. On a vanilla build it detects there is no lock and stays
fully inert: no patches are applied at all.

## Install

- BepInEx: drop `YokWare.FpsUnlock.dll` into `BepInEx/plugins/`.
- MelonLoader: drop it into `Mods/`.

## Config

BepInEx: `BepInEx/config/com.yokware.fpsunlock.cfg` (created on first launch).
MelonLoader: the `FpsUnlock` preferences category.

- `UnlockFrameRate` (default true): lift the lock. Off = the mod does nothing.
- `VSync` (default 1): vsync count while unlocked (0 = off, 1 = on). The
  in-game toggle stays superseded while the unlock is on.
- `TargetFrameRate` (default -1): cap while unlocked. -1 = uncapped,
  otherwise a positive cap such as 120 or 144.

## Honest caveats

Unlocking is safe to *run* but the game is not fully frame-rate clean: our
audit found about 10 sites (creature steering force, player force, crosshair
fade, a few position writes) that behave slightly differently above 60fps, and
about 30 random-roll spots that are a host-authority matter for co-op rather
than a frame-rate matter. If anything acts odd at high fps, set
`TargetFrameRate` back to 60. That restores exactly the Nightmare behavior.
