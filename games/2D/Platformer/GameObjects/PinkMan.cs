using Orbit.Engine;
using Platformer.Components;
using IImage = Microsoft.Maui.Graphics.IImage;

namespace Platformer.GameObjects;

public class PinkMan : GameObject
{
    private readonly Sprite idleSprite;
    private readonly Sprite runSprite;
    private readonly SettingsService settingsService;
    private readonly PlayerStateManager playerStateManager;
    private readonly IImage jump;
    private CharacterState state;
    private float position;
    private float yPosition;
    private float upwardsMovement;

    private const double WalkSpeed = 10000d;
    private const double RunSpeed = 2000d;

    private bool isJumping;
    private bool hasStartedJump;

    private CharacterState State
    {
        get => state;
        set
        {
            var previousState = state;
            state = value;

            if (state != previousState)
            {
                switch (state)
                {
                    case CharacterState.Idle:
                        idleSprite.Start();
                        runSprite.Stop();

                        if (idleSprite.Parent is null)
                            Add(idleSprite);
                        if (runSprite.Parent is not null)
                            Remove(runSprite);
                        break;

                    case CharacterState.MovingRight:
                    case CharacterState.MovingLeft:
                        idleSprite.Stop();
                        runSprite.Start();

                        if (idleSprite.Parent is not null)
                            Remove(idleSprite);
                        if (runSprite.Parent is null)
                            Add(runSprite);
                        break;
                }

                if (state.HasFlag(CharacterState.Jumping))
                {
                    idleSprite.Stop();
                    runSprite.Stop();

                    if (idleSprite.Parent is not null)
                        Remove(idleSprite);
                    if (runSprite.Parent is not null)
                        Remove(runSprite);

                    isJumping = true;
                    upwardsMovement = 0.04f;
                }
            }
        }
    }

    public PinkMan(
        PlayerStateManager playerStateManager,
        SettingsService settingsService)
    {
        Name = nameof(PinkMan);
        this.playerStateManager = playerStateManager;
        this.settingsService = settingsService;

        state = CharacterState.Idle;
        idleSprite = new Sprite(
            images:
            [
                LoadImage("pink_man_idle_1.png"),
                LoadImage("pink_man_idle_2.png"),
                LoadImage("pink_man_idle_3.png"),
                LoadImage("pink_man_idle_4.png"),
                LoadImage("pink_man_idle_5.png"),
                LoadImage("pink_man_idle_6.png"),
                LoadImage("pink_man_idle_7.png"),
                LoadImage("pink_man_idle_8.png"),
                LoadImage("pink_man_idle_9.png"),
                LoadImage("pink_man_idle_10.png"),
                LoadImage("pink_man_idle_11.png")
            ],
            imageDisplayDuration: 50,
            autoStart: false)
        {
            Name = "PinkManIdleSprite"
        };

        runSprite = new Sprite(
            images:
            [
                LoadImage("pink_man_run_1.png"),
                LoadImage("pink_man_run_2.png"),
                LoadImage("pink_man_run_3.png"),
                LoadImage("pink_man_run_4.png"),
                LoadImage("pink_man_run_5.png"),
                LoadImage("pink_man_run_6.png"),
                LoadImage("pink_man_run_7.png"),
                LoadImage("pink_man_run_8.png"),
                LoadImage("pink_man_run_9.png"),
                LoadImage("pink_man_run_10.png"),
                LoadImage("pink_man_run_11.png"),
                LoadImage("pink_man_run_12.png")
            ],
            imageDisplayDuration: 50,
            autoStart: false)
        {
            Name = "PinkManRunSprite"
        };

        jump = LoadImage("pink_man_jump.png");

        Add(idleSprite);
        idleSprite.Start();

        Bounds = new RectF(0, 0, 64, 64);
    }

    public bool HasSpeedBoost =>
        TryGetComponent<SpeedBoostComponent>(out var boost) && boost is { IsEnabled: true };

    public override void Render(ICanvas canvas, RectF dimensions)
    {
        Bounds = new RectF(position * dimensions.Width, dimensions.Height - 128 - (yPosition * dimensions.Height), 64, 64);

        idleSprite.Bounds = Bounds;
        runSprite.Bounds = Bounds;

        if (isJumping)
        {
            canvas.DrawImage(jump, Bounds.X, Bounds.Y, Bounds.Width, Bounds.Height);
        }

        if (HasSpeedBoost)
        {
            canvas.StrokeColor = Colors.Gold;
            canvas.StrokeSize = 2;
            canvas.DrawRoundedRectangle(Bounds.Inflate(new SizeF(3, 3)), 8);
        }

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

        var scene = CurrentScene;
        if (scene is not null)
        {
            var snapshot = scene.GameObjectsSnapshot;
            for (var i = 0; i < snapshot.Count; i++)
            {
                if (snapshot[i] is Cherries { IsPendingDestruction: false, IsDestroyed: false } cherry &&
                    cherry.Bounds.IntersectsWith(Bounds))
                {
                    cherry.Collide();
                }
            }

            if (isJumping && hasStartedJump)
            {
                for (var i = 0; i < snapshot.Count; i++)
                {
                    if (snapshot[i] is FloorTile floor && floor.Bounds.IntersectsWith(Bounds))
                    {
                        isJumping = false;
                        hasStartedJump = false;
                        break;
                    }
                }
            }
        }

        var actualState = playerStateManager.State;
        var divisor = actualState.HasFlag(CharacterState.Running) ? RunSpeed : WalkSpeed;
        if (TryGetComponent<SpeedBoostComponent>(out var boost) && boost is { IsActive: true })
        {
            divisor /= boost.Multiplier;
        }

        State = actualState;

        if (State.HasFlag(CharacterState.MovingRight))
        {
            position = Math.Clamp(position + (float)(millisecondsSinceLastUpdate / divisor), 0, 1);
        }
        else if (State.HasFlag(CharacterState.MovingLeft))
        {
            position = Math.Clamp(position - (float)(millisecondsSinceLastUpdate / divisor), 0, 1);
        }

        if (isJumping)
        {
            hasStartedJump = true;
            yPosition = Math.Clamp(yPosition + upwardsMovement, 0, 1);
            upwardsMovement -= 0.004f;
        }
    }
}
