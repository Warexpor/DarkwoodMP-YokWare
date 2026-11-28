using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace DWMPHorde.Patches
{
    [HarmonyPatch(typeof(SaveManager), "getChapterSave")]
    internal static class NightmareChapterSavePatch
    {
        private static readonly MethodInfo NativeDecrypt = AccessTools.Method(typeof(SaveManager), "Decrypt",
            new[] { typeof(string) });
        private static readonly Func<SaveManager, string, string> Decrypt =
            AccessTools.MethodDelegate<Func<SaveManager, string, string>>(NativeDecrypt);

        private static bool Prepare() => InstalledGame.IsNightmare;

        private static string ReadChapterPayload(SaveManager manager, string payload)
        {
            // saveChapterSave writes plain JSON when doEncrypt is off. Read either format,
            // since a shared or older chapter file may have been written with a different setting.
            for (int i = 0; i < payload.Length; i++)
            {
                if (!char.IsWhiteSpace(payload[i]))
                    return payload[i] == '{' ? payload : Decrypt(manager, payload);
            }
            return Decrypt(manager, payload);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            int call = code.FindIndex(op => op.Calls(NativeDecrypt));
            if (call < 0)
                throw new InvalidOperationException("Reoccurring Nightmare chapter payload hook did not match v1.1g.");
            code[call].opcode = OpCodes.Call;
            code[call].operand = AccessTools.Method(typeof(NightmareChapterSavePatch), nameof(ReadChapterPayload));
            return code;
        }
    }
}
