using Platformer.GameObjects;

namespace Platformer.GameScenes;

public class SecondScene : PlatformerLevelScene
{
    public const string SceneKey = "Level2";

    public SecondScene(
        PinkMan pinkMan,
        FloorTile floorTile,
        SettingsService settingsService)
        : base(
            sceneName: SceneKey,
            displayTitle: "Level 2 - Sky Harvest",
            pinkMan: pinkMan,
            floorTile: floorTile,
            settingsService: settingsService,
            atmosphereTint: Color.FromRgba(20, 90, 140, 68))
    {
    }

    protected override void PopulateInitialCherries()
    {
        for (var i = 1; i <= 8; i++)
        {
            var yOffset = (i % 2 == 0) ? 0.14f : 0.0f;
            AddCherry(0.12f + (i * 0.095f), verticalOffsetRatio: yOffset, bobAmplitude: 7f, bobFrequency: 4.4f);
        }
    }
}
