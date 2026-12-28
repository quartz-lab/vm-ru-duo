using BepInEx;
using Jotunn.Configs;
using Jotunn.Utils;

namespace ValheimRU;

[BepInPlugin("valheimru.combinedaccessories", "Объединение аксессуаров", "1.0.0")]
[BepInDependency(Accessories.Id)]
[BepInDependency(Hermes.Id)]
[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
public sealed class CombinedAccessories : BaseUnityPlugin
{
    private void Awake()
    {
        Accessories.Register(new Accessories.Definition
        {
            Prefab = "ValheimRU_HermesStep", Model = "SilverNecklace", Name = "Крылатая поступь Гермеса",
            Description = "Ускоряется при долгом беге и поднимает выше при прыжке. Занимает один слот.",
            Recipe = new[] { new RequirementConfig(Hermes.Knees, 1), new RequirementConfig(Hermes.Ring, 1), new RequirementConfig("Bronze", 2) },
            Effects = new[] { Hermes.Sprint, Hermes.Jump }
        });
    }
}
