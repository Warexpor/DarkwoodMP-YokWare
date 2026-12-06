using UnityEngine;

#if BEPINEX
using BepInEx;
using BepInEx.Logging;
#endif

#if MELONLOADER
using MelonLoader;

[assembly: MelonInfo(typeof(YokWare.ManualSaves.ManualSavesPlugin),
    "YokWare Manual Saves", YokWare.ManualSaves.PluginInfo.Version, "yokware")]
[assembly: MelonGame("Acid Wizard Studio", "Darkwood")]
[assembly: MelonAdditionalDependencies("DarkwoodMP.Mod")]
#endif

namespace YokWare.ManualSaves
{
#if BEPINEX
    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    [BepInDependency(PluginInfo.CoopGuid, PluginInfo.MinCoopVersion)]
    public sealed class ManualSavesPlugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            Log.LogInfo(PluginInfo.Name + " v" + PluginInfo.Version + " — F3 opens the save slots");
            var go = new GameObject("YokWare_ManualSaves");
            Object.DontDestroyOnLoad(go);
            go.AddComponent<SavesScreen>();
        }
    }
#endif

#if MELONLOADER
    public sealed class ManualSavesPlugin : MelonMod
    {
        private static GameObject _hostGo;

        public override void OnInitializeMelon()
        {
            LoggerInstance.Msg(PluginInfo.Name + " v" + PluginInfo.Version + " — F3 opens the save slots");
            EnsureHost();
        }

        public override void OnSceneWasLoaded(int buildIndex, string sceneName)
        {
            EnsureHost();
        }

        public override void OnUpdate()
        {
            if (_hostGo == null)
                EnsureHost();
        }

        private static void EnsureHost()
        {
            if (_hostGo != null)
                return;
            _hostGo = new GameObject("YokWare_ManualSaves");
            Object.DontDestroyOnLoad(_hostGo);
            _hostGo.AddComponent<SavesScreen>();
        }
    }
#endif

    internal static class Log
    {
        internal static void Info(string msg)
        {
#if BEPINEX
            ManualSavesPlugin.Log?.LogInfo(msg);
#else
            MelonLoader.MelonLogger.Msg(msg);
#endif
        }

        internal static void Error(string msg)
        {
#if BEPINEX
            ManualSavesPlugin.Log?.LogError(msg);
#else
            MelonLoader.MelonLogger.Error(msg);
#endif
        }
    }
}
