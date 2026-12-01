using System.Diagnostics.CodeAnalysis;

namespace BlueStar.App.Controls.Scenes;

/// <summary>The illustrated backdrop of each style, keyed by the style's effect id (= the style id).</summary>
internal static class SceneCatalog
{
    private static readonly Dictionary<string, Action<SceneBuilder>> Scenes = new()
    {
        ["aurora"] = ScenesNature.Aurora,
        ["abyss"] = ScenesNature.Abyss,
        ["frost"] = ScenesNature.Frost,
        ["sakura"] = ScenesNature.Sakura,
        ["storm"] = ScenesNature.Storm,
        ["neon"] = ScenesCity.Neon,
        ["cyberpunk"] = ScenesCity.Cyberpunk,
        ["retrowave"] = ScenesCity.Retrowave,
        ["vaporwave"] = ScenesCity.Vaporwave,
        ["brutalist"] = ScenesCity.Brutalist,
        ["terminal"] = ScenesTech.Terminal,
        ["matrix"] = ScenesTech.Matrix,
        ["blueprint"] = ScenesTech.Blueprint,
        ["tactical"] = ScenesTech.Tactical,
        ["holographic"] = ScenesTech.Holographic,
        ["coffee"] = ScenesWorlds.Coffee,
        ["steampunk"] = ScenesWorlds.Steampunk,
        ["goldluxury"] = ScenesWorlds.GoldLuxury,
        ["crimson"] = ScenesWorlds.Crimson,
        ["slate"] = ScenesWorlds.Slate,
        ["space"] = ScenesCosmic.Space,
        ["blackglass"] = ScenesCosmic.BlackGlass,
        ["inferno"] = ScenesCosmic.Inferno,
        ["lavalamp"] = ScenesCosmic.LavaLamp,
    };

    public static IEnumerable<string> Ids => Scenes.Keys;

    public static bool TryGet(string id, [NotNullWhen(true)] out Action<SceneBuilder>? scene) => Scenes.TryGetValue(id, out scene);
}
