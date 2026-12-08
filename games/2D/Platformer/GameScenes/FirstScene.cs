using Platformer.GameObjects;

namespace Platformer.GameScenes;

public class FirstScene : PlatformerLevelScene
{
    public const string SceneKey = "Level1";

    public FirstScene(
        PinkMan pinkMan,
        FloorTile floorTile,
        SettingsService settingsService)
        : base(
            sceneName: SceneKey,
            displayTitle: "Level 1 - Orchard",
            pinkMan: pinkMan,
            floorTile: floorTile,
            settingsService: settingsService,
            atmosphereTint: null)
    {
    }

    protected override void PopulateInitialCherries()
    {
        for (var i = 2; i < 12; i++)
        {
            AddCherry(i * 0.08f, verticalOffsetRatio: 0f, bobAmplitude: 5f, bobFrequency: 3.2f);
        }
    }
}
