using Godot;

namespace ACTSpike.ACT.Config;

public static class CombatConfigLoader
{
    public static CombatWindowConfig LoadWindows() => LoadCopy<CombatWindowConfig>("default_combat_windows");
    public static TimeSlowConfig LoadTimeSlow() => LoadCopy<TimeSlowConfig>("default_time_slow");
    public static BossMoveSetConfig LoadTowerMoves() => LoadCopy<BossMoveSetConfig>("tower_adjudicator_moves");
    public static EncounterWavesConfig LoadEncounterWaves() => LoadCopy<EncounterWavesConfig>("encounter_waves");

    private static T LoadCopy<T>(string assetName) where T : Resource, new()
    {
        string path = $"res://Resources/Config/{assetName}.tres";
        return ResourceLoader.Exists(path) &&
            ResourceLoader.Load<T>(path)?.Duplicate(deep: true) is T copy ? copy : new T();
    }
}
