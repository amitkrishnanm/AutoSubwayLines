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

            // Run scanners and generator in Modification1 before GenerateObjectsSystem so actions
            // execute cleanly even while the simulation is paused.
            updateSystem.UpdateBefore<SubwayDepotFinderSystem, Game.Tools.GenerateObjectsSystem>(SystemUpdatePhase.Modification1);
            updateSystem.UpdateBefore<SubwayNetworkScanner, Game.Tools.GenerateObjectsSystem>(SystemUpdatePhase.Modification1);
            updateSystem.UpdateBefore<SubwayNetworkAssigner, Game.Tools.GenerateObjectsSystem>(SystemUpdatePhase.Modification1);
            updateSystem.UpdateBefore<SubwayLineGenerator, Game.Tools.GenerateObjectsSystem>(SystemUpdatePhase.Modification1);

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
