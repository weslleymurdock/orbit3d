using Orbit.Engine;
using Platformer.Components;

namespace Platformer.GameObjects;

public class Cherries : GameObject
{
    private readonly SettingsService settingsService;
    private readonly float x;
    private readonly float verticalOffsetRatio;
    private readonly Sprite sprite;
    private readonly VerticalBobComponent bobComponent;

    public Cherries(
        SettingsService settingsService,
        float x,
        float verticalOffsetRatio = 0f,
        float bobAmplitude = 5f,
        float bobFrequency = 3.5f)
    {
        Name = $"Cherries_{x:F2}";
        this.settingsService = settingsService;
        this.x = x;
        this.verticalOffsetRatio = verticalOffsetRatio;

        sprite = new Sprite(
            images:
            [
                LoadImage("cherries_1.png"),
                LoadImage("cherries_2.png"),
                LoadImage("cherries_3.png"),
                LoadImage("cherries_4.png"),
                LoadImage("cherries_5.png"),
                LoadImage("cherries_6.png"),
                LoadImage("cherries_7.png"),
                LoadImage("cherries_8.png"),
                LoadImage("cherries_9.png"),
                LoadImage("cherries_10.png"),
                LoadImage("cherries_11.png"),
                LoadImage("cherries_12.png"),
                LoadImage("cherries_13.png"),
                LoadImage("cherries_14.png"),
                LoadImage("cherries_15.png"),
                LoadImage("cherries_16.png"),
                LoadImage("cherries_17.png")
            ],
            imageDisplayDuration: 50)
        {
            Name = "CherriesSprite"
        };

        Add(sprite);
        bobComponent = AddComponent(new VerticalBobComponent(bobAmplitude, bobFrequency, x * 10f));
    }

    public event Action<Cherries>? Collected;

    public override void Render(ICanvas canvas, RectF dimensions)
    {
        var baseY = dimensions.Height - 128 - (verticalOffsetRatio * dimensions.Height);
        Bounds = new RectF(x * dimensions.Width, baseY + bobComponent.CurrentOffsetY, 64, 64);

        sprite.Bounds = Bounds;

        if (settingsService.ShowDebug)
        {
            canvas.StrokeColor = Colors.Red;
            canvas.StrokeSize = 1;
            canvas.DrawRectangle(Bounds);
        }

        base.Render(canvas, dimensions);
    }

    internal void Collide()
    {
        if (IsPendingDestruction || IsDestroyed)
            return;

        var scene = CurrentScene;
        var spawnBounds = Bounds;

        // Request safe deferred destruction during Update without mutating active container enumerators.
        Destroy();

        scene?.Add(new CollectedEffect(settingsService) { Bounds = spawnBounds });
        Collected?.Invoke(this);
    }
}
