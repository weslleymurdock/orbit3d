using Orbit.Engine;
using Platformer.Components;
using Platformer.GameObjects;
using IImage = Microsoft.Maui.Graphics.IImage;

namespace Platformer.GameScenes;

/// <summary>
/// Shared base class for playable 2D Platformer levels demonstrating Stage 13 scene lifecycle,
/// runtime object attachment/removal, runtime component attachment/removal, and deferred destruction.
/// </summary>
public abstract class PlatformerLevelScene : GameScene
{
    private readonly SettingsService settingsService;
    private readonly IImage tile;
    private long renderedFrames;
    private int destroyedCherriesCount;
    private int spawnedBonusCount;
    private bool autoTransitionRequested;

    protected PlatformerLevelScene(
        string sceneName,
        string displayTitle,
        PinkMan pinkMan,
        FloorTile floorTile,
        SettingsService settingsService,
        Color? atmosphereTint = null)
    {
        Name = sceneName;
        DisplayTitle = displayTitle;
        Player = pinkMan;
        Floor = floorTile;
        this.settingsService = settingsService;
        AtmosphereTint = atmosphereTint;
        tile = LoadImage("purple.png");
    }

    public string DisplayTitle { get; }

    public PinkMan Player { get; }

    public FloorTile Floor { get; }

    public Color? AtmosphereTint { get; }

    public long RenderedFrames => Interlocked.Read(ref renderedFrames);

    public int DestroyedCherriesCount => Volatile.Read(ref destroyedCherriesCount);

    public int SpawnedBonusCount => Volatile.Read(ref spawnedBonusCount);

    public Action? AllCherriesCollected { get; set; }

    public int RemainingCherriesCount
    {
        get
        {
            var count = 0;
            var snapshot = GameObjectsSnapshot;
            for (var i = 0; i < snapshot.Count; i++)
            {
                if (snapshot[i] is Cherries { IsPendingDestruction: false, IsDestroyed: false })
                    count++;
            }

            return count;
        }
    }

    public int ActiveComponentCount
    {
        get
        {
            var total = 0;
            var snapshot = GameObjectsSnapshot;
            for (var i = 0; i < snapshot.Count; i++)
            {
                total += snapshot[i].Components.Count;
            }

            return total;
        }
    }

    protected override void OnInitialize()
    {
        autoTransitionRequested = false;
        Add(Player);
        Add(Floor);
        PopulateInitialCherries();
    }

    protected abstract void PopulateInitialCherries();

    protected Cherries AddCherry(float x, float verticalOffsetRatio = 0f, float bobAmplitude = 5f, float bobFrequency = 3.5f)
    {
        var cherry = new Cherries(settingsService, x, verticalOffsetRatio, bobAmplitude, bobFrequency);
        cherry.Collected += OnCherryCollected;
        Add(cherry);
        return cherry;
    }

    public Cherries SpawnBonusCherry()
    {
        var index = Interlocked.Increment(ref spawnedBonusCount);
        var x = 0.15f + ((index * 0.17f) % 0.72f);
        var yRatio = (index % 2 == 0) ? 0.12f : 0.0f;
        return AddCherry(x, yRatio, bobAmplitude: 7f, bobFrequency: 4.5f);
    }

    public bool RemoveFirstCherryWithoutDestroying()
    {
        var snapshot = GameObjectsSnapshot;
        for (var i = 0; i < snapshot.Count; i++)
        {
            if (snapshot[i] is Cherries { IsPendingDestruction: false, IsDestroyed: false } cherry)
            {
                cherry.Collected -= OnCherryCollected;
                Remove(cherry);
                return true;
            }
        }

        return false;
    }

    public bool DestroyFirstCherryDeferred()
    {
        var snapshot = GameObjectsSnapshot;
        for (var i = 0; i < snapshot.Count; i++)
        {
            if (snapshot[i] is Cherries { IsPendingDestruction: false, IsDestroyed: false } cherry)
            {
                cherry.Collected -= OnCherryCollected;
                Interlocked.Increment(ref destroyedCherriesCount);
                cherry.Destroy();
                return true;
            }
        }

        return false;
    }

    public bool TogglePlayerSpeedBoostComponent()
    {
        if (Player.TryGetComponent<SpeedBoostComponent>(out var existing) && existing is not null)
        {
            Player.RemoveComponent(existing);
            existing.Dispose();
            return false;
        }

        Player.AddComponent(new SpeedBoostComponent(1.8));
        return true;
    }

    public override void Render(ICanvas canvas, RectF dimensions)
    {
        Interlocked.Increment(ref renderedFrames);
        var columns = dimensions.Width / 64;
        var rows = dimensions.Height / 64;

        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < columns; x++)
            {
                canvas.DrawImage(tile, x * 64, y * 64, 64, 64);
            }
        }

        if (AtmosphereTint is not null)
        {
            canvas.FillColor = AtmosphereTint;
            canvas.FillRectangle(0, 0, dimensions.Width, dimensions.Height);
        }

        canvas.FontSize = 16;
        canvas.FontColor = Colors.White;
        canvas.DrawString(
            $"{DisplayTitle} | Cherries: {RemainingCherriesCount} | Boost: {(Player.HasSpeedBoost ? "ON" : "OFF")}",
            new RectF(12, 8, Math.Max(200, dimensions.Width - 24), 28),
            HorizontalAlignment.Left,
            VerticalAlignment.Top);

        if (settingsService.ShowDebug)
        {
            canvas.FontSize = 36;
            canvas.FontColor = Colors.Red;
            canvas.DrawString(
                GameObjectsSnapshot.Count.ToString(),
                dimensions,
                HorizontalAlignment.Right,
                VerticalAlignment.Top);
        }

        base.Render(canvas, dimensions);
    }

    protected override void OnUpdate(GameTime gameTime)
    {
        if (!autoTransitionRequested && RemainingCherriesCount == 0 && DestroyedCherriesCount > 0)
        {
            autoTransitionRequested = true;
            AllCherriesCollected?.Invoke();
        }
    }

    private void OnCherryCollected(Cherries cherry)
    {
        cherry.Collected -= OnCherryCollected;
        Interlocked.Increment(ref destroyedCherriesCount);
    }
}
