using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using FarmCOOP.MonoBehaviours;
using FarmCOOP.Patches;

namespace FarmCOOP
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    public class FarmCOOPPlugin : BaseUnityPlugin
    {
        public static FarmCOOPPlugin Instance { get; private set; }
        public static ManualLogSource Log { get; private set; }

        private Harmony _harmony;
        private GameObject _networkManagerObj;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            Logger.LogInfo("[FarmCOOP] Plugin " + MyPluginInfo.PLUGIN_GUID + " загружается...");

            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            _harmony.PatchAll(typeof(GamePatches));

            Logger.LogInfo("[FarmCOOP] Harmony патчи применены.");
        }

        private void Start()
        {
            _networkManagerObj = new GameObject("FarmCOOP_NetworkManager");
            _networkManagerObj.AddComponent<NetworkManager>();
            _networkManagerObj.AddComponent<PlayerSyncManager>();
            _networkManagerObj.AddComponent<WorldSyncManager>();
            _networkManagerObj.AddComponent<MultiplayerUI>();
            GameObject.DontDestroyOnLoad(_networkManagerObj);

            Logger.LogInfo("[FarmCOOP] Все менеджеры созданы.");
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
            if (_networkManagerObj != null)
                GameObject.Destroy(_networkManagerObj);
        }
    }

    public static class MyPluginInfo
    {
        public const string PLUGIN_GUID = "com.farmcoop.lanmultiplayer";
        public const string PLUGIN_NAME = "FarmCOOP";
        public const string PLUGIN_VERSION = "1.1.0";
    }
}