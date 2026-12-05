using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Logging;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Audio
{
    /// <summary>
    /// Furniture hit and break sounds, on every machine the same way: muffled behind a wall.
    /// Vanilla <c>Item.getHit</c> / <c>Item.die</c> play them at a point with no parent object,
    /// and <c>AudioController</c> only runs its wall check (0.75 volume, 1500 Hz low pass) for a
    /// sound with a parent. A peer smashing a chair behind two walls sounded raw, as if it
    /// broke right next to the listener. Same defect the explosion sound already fixed.
    /// The game's own distance falloff is kept; only the missing wall dull is added.
    /// </summary>
    internal static class WalledPositionalSound
    {
        private const int WallMask = 32769; // AudioController's own wall layers (0 and 15)
        private const float WallVolume = 0.75f;
        private const float WallCutoff = 1500f;

        internal static AudioObject Play(string id, Vector3 pos, Transform parentObj)
        {
            if (string.IsNullOrEmpty(id))
                return null;
            bool walled = Walled(pos, LocalAudioService.GetListenPosition());
            return PeerSpatialPlay.Play(
                () => AudioController.Play(id, pos, parentObj, walled ? WallVolume : 1f),
                src => PeerSpatialPlay.SetMuffle(src, walled, WallCutoff));
        }

        private static bool Walled(Vector3 from, Vector3 to)
        {
            try
            {
                Vector3 delta = to - from;
                float mag = delta.magnitude;
                if (mag < 1f)
                    return false;
                return Physics.Raycast(from, delta / mag, mag, WallMask, QueryTriggerInteraction.Ignore);
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
                return false;
            }
        }
    }

    /// <summary>Vanilla's furniture hit / break sounds go through <see cref="WalledPositionalSound"/>.</summary>
    [HarmonyPatch]
    public static class ItemBreakSoundPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            MethodBase hit = AccessTools.Method(typeof(Item), nameof(Item.getHit),
                new[] { typeof(int), typeof(Transform), typeof(bool) });
            if (hit != null)
                yield return hit;
            MethodBase die = AccessTools.Method(typeof(Item), nameof(Item.die), Type.EmptyTypes);
            if (die != null)
                yield return die;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo play = AccessTools.Method(typeof(AudioController), nameof(AudioController.Play),
                new[] { typeof(string), typeof(Vector3), typeof(Transform) });
            MethodInfo ours = AccessTools.Method(typeof(WalledPositionalSound), nameof(WalledPositionalSound.Play),
                new[] { typeof(string), typeof(Vector3), typeof(Transform) });
            var list = new List<CodeInstruction>(instructions);
            int patched = 0;
            if (play != null && ours != null)
            {
                foreach (var ins in list)
                {
                    if (ins.Calls(play))
                    {
                        ins.opcode = OpCodes.Call;
                        ins.operand = ours;
                        patched++;
                    }
                }
            }
            if (patched == 0)
                ModLog.Error(LogCat.Audio, "[ItemBreakSound] furniture hit/break sound hook not applied");
            return list;
        }
    }
}
