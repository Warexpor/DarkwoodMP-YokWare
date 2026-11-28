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
        private static MethodInfo _nativeDecrypt; // process-scoped: bound lazily once Prepare confirms Nightmare
        private static Func<SaveManager, string, string> _decrypt; // process-scoped: bound lazily once Prepare confirms Nightmare

        private static bool Prepare()
        {
            if (!InstalledGame.IsNightmare)
                return false;
            EnsureDecryptBound();
            return true;
        }

        private static void EnsureDecryptBound()
        {
            if (_decrypt != null)
                return;
            _nativeDecrypt = AccessTools.Method(typeof(SaveManager), "Decrypt", new[] { typeof(string) });
            if (_nativeDecrypt == null)
                throw new InvalidOperationException("Reoccurring Nightmare SaveManager.Decrypt(string) was not found.");
            _decrypt = AccessTools.MethodDelegate<Func<SaveManager, string, string>>(_nativeDecrypt);
        }

        private static string ReadChapterPayload(SaveManager manager, string payload)
        {
            EnsureDecryptBound();
            // saveChapterSave writes plain JSON when doEncrypt is off. Read either format,
            // since a shared or older chapter file may have been written with a different setting.
            for (int i = 0; i < payload.Length; i++)
            {
                if (!char.IsWhiteSpace(payload[i]))
                    return payload[i] == '{' ? payload : _decrypt(manager, payload);
            }
            return _decrypt(manager, payload);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            EnsureDecryptBound();
            var code = new List<CodeInstruction>(instructions);
            int call = code.FindIndex(op => op.Calls(_nativeDecrypt));
            if (call < 0)
                throw new InvalidOperationException("Reoccurring Nightmare chapter payload hook did not match v1.1g.");
            code[call].opcode = OpCodes.Call;
            code[call].operand = AccessTools.Method(typeof(NightmareChapterSavePatch), nameof(ReadChapterPayload));
            return code;
        }
    }
}
