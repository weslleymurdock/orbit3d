using Orbit.Engine;

namespace Platformer.GameObjects;

public class CollectedEffect : GameObject
{
    private readonly SettingsService settingsService;
    private readonly Sprite sprite;

    public CollectedEffect(SettingsService settingsService)
    {
        Name = nameof(CollectedEffect);
        this.settingsService = settingsService;

        sprite = new Sprite(
            images:
            [
                LoadImage("collected_1.png"),
                LoadImage("collected_2.png"),
                LoadImage("collected_3.png"),
                LoadImage("collected_4.png"),
                LoadImage("collected_5.png"),
                LoadImage("collected_6.png")
            ],
            imageDisplayDuration: 50,
            playMode: Sprite.PlayModeType.Single)
        {
            Name = "CollectedEffectSprite"
        };

        Add(sprite);
    }

    public override void Render(ICanvas canvas, RectF dimensions)
    {
        sprite.Bounds = Bounds;

        if (settingsService.ShowDebug)
        {
            canvas.StrokeColor = Colors.Red;
            canvas.StrokeSize = 1;
            canvas.DrawRectangle(Bounds);
        }

        base.Render(canvas, dimensions);
    }

    public override void Update(double millisecondsSinceLastUpdate)
    {
        base.Update(millisecondsSinceLastUpdate);

        if (!sprite.IsRunning && !IsPendingDestruction)
        {
            Destroy();
        }
    }
}
