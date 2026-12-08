using System.Diagnostics;
using Orbit.Engine;
using Orbit.Input;

namespace Platformer;

public partial class MainPage : ContentPage
{
    private static readonly string? ValidationCommandFile = Environment.GetEnvironmentVariable("ORBIT3D_COMMAND_FILE");

    private Orbit.Input.GameController? gameController;
    private readonly Orbit.Input.GameControllerManager gameControllerManager;
    private readonly KeyboardManager keyboardManager;
    private readonly PlatformerGame game;
    private readonly GameHost gameHost;
    private readonly PlayerStateManager playerStateManager;
    private readonly SettingsService settingsService;
    private bool runtimeStarted;
    private bool commandPumpStarted;

    public MainPage(
        PlatformerGame game,
        IGameClock gameClock,
        IGameApplicationLifecycle applicationLifecycle,
        PlayerStateManager playerStateManager,
        SettingsService settingsService,
        Orbit.Input.GameControllerManager gameControllerManager,
        KeyboardManager keyboardManager)
    {
        InitializeComponent();

        this.game = game;
        this.playerStateManager = playerStateManager;
        this.settingsService = settingsService;
        this.gameControllerManager = gameControllerManager;
        this.keyboardManager = keyboardManager;

        var scheduler = new DispatcherGameUpdateScheduler(Dispatcher);
        gameHost = new GameHost(
            this.game,
            new GameRuntimeOptions
            {
                FixedTimeStep = GameRuntimeOptions.DefaultFixedTimeStep,
                TargetFrameTime = TimeSpan.FromMilliseconds(16),
                RenderOnScheduledTick = true,
                PauseOnApplicationSuspension = true
            },
            gameClock,
            scheduler,
            applicationLifecycle);
        this.game.AttachSurface(GameView);
        this.game.DiagnosticsUpdated += OnGameDiagnosticsUpdated;

        this.gameControllerManager.GameControllerConnected += OnGameControllerConnected;
        _ = this.gameControllerManager.StartDiscovery();

        this.keyboardManager.KeyDown += KeyboardManagerOnKeyDown;
        this.keyboardManager.KeyUp += KeyboardManagerOnKeyUp;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        StartValidationCommandPump();
        if (!runtimeStarted)
        {
            runtimeStarted = true;
            await gameHost.StartAsync();
            SyncControlButtonCaptions();
            OnGameDiagnosticsUpdated(game.CaptureDiagnosticsText());
            return;
        }

        if (gameHost.State == GameLifecycleState.Paused)
        {
            gameHost.Resume();
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (gameHost.State == GameLifecycleState.Running)
        {
            gameHost.Pause();
        }
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        if (args.NewHandler is null && gameHost.State != GameLifecycleState.Disposed)
        {
            game.DiagnosticsUpdated -= OnGameDiagnosticsUpdated;
            game.DetachSurface();
            gameHost.Dispose();
        }

        base.OnHandlerChanging(args);
    }

    private void OnGameDiagnosticsUpdated(string diagnosticsText)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            DiagnosticsLabel.Text = diagnosticsText;
        });
    }

    private void SyncControlButtonCaptions()
    {
        var isSceneActive = game.CurrentScene?.IsActive == true;
        ToggleActiveButton.Text = isSceneActive ? "Scene: Active" : "Scene: Inactive";
        var hasBoost = (game.CurrentScene as GameScenes.PlatformerLevelScene)?.Player.HasSpeedBoost == true;
        BoostButton.Text = hasBoost ? "Boost: On" : "Boost: Off";
    }

    private async void OnNextSceneClicked(object? sender, EventArgs e)
    {
        await game.SwitchToNextSceneAsync(SceneTransitionMode.Immediate);
        SyncControlButtonCaptions();
    }

    private void OnToggleSceneActiveClicked(object? sender, EventArgs e)
    {
        game.ToggleCurrentSceneActive();
        SyncControlButtonCaptions();
    }

    private void OnToggleBoostClicked(object? sender, EventArgs e)
    {
        game.ToggleSpeedBoostComponent();
        SyncControlButtonCaptions();
    }

    private void OnSpawnCherryClicked(object? sender, EventArgs e)
    {
        game.SpawnBonusCherry();
    }

    private void OnDestroyCherryClicked(object? sender, EventArgs e)
    {
        game.DestroyCherryDeferred();
    }

    private void StartValidationCommandPump()
    {
        if (commandPumpStarted || string.IsNullOrWhiteSpace(ValidationCommandFile) || Dispatcher is null)
            return;

        commandPumpStarted = true;
        var timer = Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(200);
        timer.Tick += async (_, _) =>
        {
            if (!File.Exists(ValidationCommandFile))
                return;

            string[] lines;
            try
            {
                lines = File.ReadAllLines(ValidationCommandFile);
                File.Delete(ValidationCommandFile);
            }
            catch (IOException)
            {
                return;
            }

            foreach (var raw in lines)
            {
                var cmd = raw.Trim().ToLowerInvariant();
                switch (cmd)
                {
                    case "next-scene":
                        await game.SwitchToNextSceneAsync(SceneTransitionMode.Immediate);
                        SyncControlButtonCaptions();
                        break;
                    case "defer-scene":
                        game.RequestNextSceneDeferred();
                        break;
                    case "toggle-active":
                    case "deactivate-scene":
                    case "activate-scene":
                        if ((cmd == "deactivate-scene" && game.CurrentScene?.IsActive == true) ||
                            (cmd == "activate-scene" && game.CurrentScene?.IsActive == false) ||
                            cmd == "toggle-active")
                        {
                            game.ToggleCurrentSceneActive();
                            SyncControlButtonCaptions();
                        }
                        break;
                    case "toggle-boost":
                        game.ToggleSpeedBoostComponent();
                        SyncControlButtonCaptions();
                        break;
                    case "spawn":
                        game.SpawnBonusCherry();
                        break;
                    case "remove":
                        game.RemoveCherryWithoutDestroying();
                        break;
                    case "destroy":
                        game.DestroyCherryDeferred();
                        break;
                    case "quit":
                        Application.Current?.Quit();
                        break;
                }
            }
        };
        timer.Start();
    }

    private void KeyboardManagerOnKeyDown(object? sender, KeyboardKeyChangeEventArgs e)
    {
        if (e.Key == KeyboardKey.KeyD)
        {
            playerStateManager.State |= CharacterState.MovingRight;
        }
        else if (e.Key == KeyboardKey.KeyA)
        {
            playerStateManager.State |= CharacterState.MovingLeft;
        }
        else if (e.Key == KeyboardKey.Space)
        {
            playerStateManager.State |= CharacterState.Jumping;
        }
        else if (e.Key == KeyboardKey.ShiftLeft)
        {
            playerStateManager.State |= CharacterState.Running;
        }
    }

    private void KeyboardManagerOnKeyUp(object? sender, KeyboardKeyChangeEventArgs e)
    {
        if (e.Key == KeyboardKey.KeyD)
        {
            playerStateManager.State &= ~CharacterState.MovingRight;
        }
        else if (e.Key == KeyboardKey.KeyA)
        {
            playerStateManager.State &= ~CharacterState.MovingLeft;
        }
        else if (e.Key == KeyboardKey.Space)
        {
            playerStateManager.State &= ~CharacterState.Jumping;
        }
        else if (e.Key == KeyboardKey.ShiftLeft)
        {
            playerStateManager.State &= ~CharacterState.Running;
        }
    }

    private void OnGameControllerConnected(object? sender, GameControllerConnectedEventArgs e)
    {
        if (gameController is not null)
            return;

        gameController = e.GameController;
        gameController.ButtonChanged += GameControllerOnButtonChanged;
        gameController.ValueChanged += GameControllerOnValueChanged;
    }

    private void GameControllerOnValueChanged(object? sender, GameControllerValueChangedEventArgs e)
    {
        if (gameController is null)
            return;

        if (e.ButtonName == gameController.LeftStick.XAxis.Name)
        {
            if (e.Value < -0.001f)
                playerStateManager.State = CharacterState.MovingLeft;
            else if (e.Value > 0.001f)
                playerStateManager.State = CharacterState.MovingRight;
            else
                playerStateManager.State = CharacterState.Idle;

            Debug.WriteLine($"e.Value = {e.Value} {playerStateManager.State}");
        }
    }

    private void GameControllerOnButtonChanged(object? sender, GameControllerButtonChangedEventArgs e)
    {
        if (gameController is null)
            return;

        if (e.ButtonName == gameController.South.Name)
        {
            if (e.IsPressed)
                playerStateManager.State |= CharacterState.Jumping;
            else
                playerStateManager.State &= ~CharacterState.Jumping;
        }
        else if (e.ButtonName == gameController.West.Name)
        {
            if (e.IsPressed)
                playerStateManager.State |= CharacterState.Running;
            else
                playerStateManager.State &= ~CharacterState.Running;
        }
    }

    private void OnGameViewEndInteraction(object sender, TouchEventArgs e)
    {
    }

    private void OnGameViewStartInteraction(object sender, TouchEventArgs e)
    {
    }

    private void OnJumpButtonPressed(object? sender, EventArgs e) =>
        playerStateManager.State = CharacterState.Jumping;

    private void OnLeftButtonPressed(object? sender, EventArgs e) =>
        playerStateManager.State = CharacterState.MovingLeft;

    private void OnRightButtonPressed(object? sender, EventArgs e) =>
        playerStateManager.State = CharacterState.MovingRight;

    private void OnJumpButtonReleased(object? sender, EventArgs e) =>
        playerStateManager.State = CharacterState.Idle;

    private void OnLeftButtonReleased(object? sender, EventArgs e) =>
        playerStateManager.State = CharacterState.Idle;

    private void OnRightButtonReleased(object? sender, EventArgs e) =>
        playerStateManager.State = CharacterState.Idle;

    private void OnShowDebugCheckedChanged(object? sender, CheckedChangedEventArgs e) =>
        settingsService.ShowDebug = e.Value;

    private async void Button_OnClicked(object? sender, EventArgs e) =>
        await Shell.Current.GoToAsync(nameof(GameControllerPage));
}
