using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;

namespace DWMPHorde.Patches
{
    [HarmonyPatch(typeof(ConstructionMenu), nameof(ConstructionMenu.initialize))]
    internal static class NightmareConstructionOptionsPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var addOption = AccessTools.Method(typeof(List<Constructible.Option>), nameof(List<Constructible.Option>.Add));
            var addIcon = AccessTools.Method(typeof(ConstructionMenu), "addCustomIcon");
            int option = code.FindIndex(instruction => instruction.Calls(addOption));
            int firstIcon = code.FindIndex(instruction => instruction.Calls(addIcon));
            int lastIcon = code.FindLastIndex(instruction => instruction.Calls(addIcon));
            if (option < 0 || firstIcon <= option || firstIcon == lastIcon)
                throw new InvalidOperationException("Nightmare reinforcement menu construction changed");
            code[option].opcode = OpCodes.Call;
            code[option].operand = AccessTools.Method(typeof(NightmareConstructionOptionsPatch), nameof(AddOptionOnce));
            code[firstIcon].opcode = OpCodes.Pop;
            code[firstIcon].operand = null;
            code.Insert(firstIcon + 1, new CodeInstruction(OpCodes.Pop));
            return code;
        }

        private static void AddOptionOnce(List<Constructible.Option> options, Constructible.Option option)
        {
            int existing = options.FindIndex(candidate => candidate?.name == option.name);
            if (existing < 0)
                options.Add(option);
            else
            {
                options[existing] = option;
                for (int i = options.Count - 1; i > existing; i--)
                    if (options[i]?.name == option.name)
                        options.RemoveAt(i);
            }
        }
    }
}
