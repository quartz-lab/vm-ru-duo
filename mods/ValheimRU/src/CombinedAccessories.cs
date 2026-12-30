using BepInEx;
using Jotunn.Configs;
using Jotunn.Utils;

namespace ValheimRU;

[BepInPlugin("valheimru.combinedaccessories", "Объединение аксессуаров", "1.1.0")]
[BepInDependency(Accessories.Id)]
[BepInDependency(Hermes.Id)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class CombinedAccessories : BaseUnityPlugin
{
    private void Awake()
    {
        Accessories.Register(new Accessories.Definition
        {
            Prefab = "ValheimRU_HermesStep", Art = "HermesStep", Name = "Крылатая поступь Гермеса",
            Description = "Ускоряет при долгом беге, поднимает выше при прыжке и уменьшает урон от падения на 50%. Занимает один слот.",
            Recipe = new[] { new RequirementConfig(Hermes.Knees, 1), new RequirementConfig(Hermes.Ring, 1), new RequirementConfig("Bronze", 2) },
            Effects = new[] { Hermes.Sprint, Hermes.Jump }
        });
    }
}
