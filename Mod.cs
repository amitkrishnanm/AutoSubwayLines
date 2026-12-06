using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using Game;
using Game.Modding;
using Game.SceneFlow;

namespace AutoSubwayLines
{
    public class Mod : IMod
    {
        public static ILog log = LogManager.GetLogger($"{nameof(AutoSubwayLines)}.{nameof(Mod)}").SetShowsErrorsInUI(false);
        public static Setting setting { get; private set; }

        public void OnLoad(UpdateSystem updateSystem)
        {
            log.Info(nameof(OnLoad));

            if (GameManager.instance.modManager.TryGetExecutableAsset(this, out var asset))
                log.Info($"Current mod asset at {asset.path}");

            setting = new Setting(this);
            setting.RegisterInOptionsUI();
            ModLocalization.LoadAll(GameManager.instance.localizationManager, setting);
            AssetDatabase.global.LoadSettings(nameof(AutoSubwayLines), setting, new Setting(this));

            // Run scanners, track connector, and generator in Modification1 before GenerateNodesSystem/GenerateObjectsSystem
            updateSystem.UpdateBefore<SubwayNetworkScanner, Game.Tools.GenerateNodesSystem>(SystemUpdatePhase.Modification1);
            updateSystem.UpdateBefore<SubwayDepotFinderSystem, Game.Tools.GenerateNodesSystem>(SystemUpdatePhase.Modification1);
            updateSystem.UpdateBefore<SubwayNetworkAssigner, Game.Tools.GenerateNodesSystem>(SystemUpdatePhase.Modification1);
            updateSystem.UpdateBefore<SubwayTrackConnectorSystem, Game.Tools.GenerateNodesSystem>(SystemUpdatePhase.Modification1);
            updateSystem.UpdateBefore<SubwayLineGenerator, Game.Tools.GenerateObjectsSystem>(SystemUpdatePhase.Modification1);

            // Destroy temporary CreationDefinition helper entities after GenerateEdgesSystem finishes in Modification2
            updateSystem.UpdateAt<SubwayDefinitionCleanupSystem>(SystemUpdatePhase.Modification3);

            updateSystem.UpdateAt<AutoSubwayLinesUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<PlanSubwayOverlaySystem>(SystemUpdatePhase.Rendering);

            log.Info("AutoSubwayLines loaded and systems registered.");
        }

        public void OnDispose()
        {
            log.Info(nameof(OnDispose));
            if (setting != null)
            {
                setting.UnregisterInOptionsUI();
                setting = null;
            }
        }
    }
}
