using System.Diagnostics;
using System.Globalization;
using Orbit.Engine;
using Orbit3D.Engine;
using Orbit3D.Graphics.Silk;

namespace AnimationSample;

public sealed class AnimationSurfacePage : ContentPage
{
    private readonly AnimationGame game;
    private readonly GameHost gameHost;
    private readonly SilkGraphicsSurface surface;
    private readonly SilkGraphicsRenderSurface renderSurfaceAdapter;
    private readonly Label statusLabel;
    private readonly Label diagnosticsLabel;
    private readonly Button playButton;
    private readonly Button pauseButton;
    private readonly Button resumeButton;
    private readonly Button stopButton;
    private readonly Button loopButton;
    private readonly Button speedButton;
    private readonly Button recreateContextButton;
    private readonly Picker clipPicker;

    private static readonly string? DiagnosticsLogFile = Environment.GetEnvironmentVariable("ORBIT3D_DIAGNOSTICS_LOG");
    private static readonly string? ValidationCommandFile = Environment.GetEnvironmentVariable("ORBIT3D_COMMAND_FILE");

    private bool runtimeStarted;
    private bool commandPumpStarted;
    private bool suppressClipPickerEvent;
    private long lastMetricsUpdateTimestamp;

    public AnimationSurfacePage(
        IModelImporter modelImporter,
        IGameClock gameClock,
        IGameApplicationLifecycle applicationLifecycle)
    {
        game = new AnimationGame(modelImporter, ReadPackagedAssetAsync);
        game.FrameRendered += OnGameFrameRendered;
        game.GraphicsContextStateChanged += OnGraphicsContextStateChanged;

        var scheduler = new DispatcherGameUpdateScheduler(Dispatcher);
        gameHost = new GameHost(
            game,
            new GameRuntimeOptions
            {
                FixedTimeStep = GameRuntimeOptions.DefaultFixedTimeStep,
                TargetFrameTime = GameRuntimeOptions.DefaultTargetFrameTime,
                MaxElapsedTime = GameRuntimeOptions.DefaultMaxElapsedTime,
                MaxFixedUpdatesPerFrame = 5,
                PauseOnApplicationSuspension = true,
                RenderWhenPaused = true
            },
            gameClock,
            scheduler,
            applicationLifecycle);

        surface = new SilkGraphicsSurface
        {
            AutomationId = "SilkGraphicsSurface",
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill
        };
        renderSurfaceAdapter = surface.CreateRenderSurface();
        game.AttachRenderSurface(renderSurfaceAdapter);

        var pan = new PanGestureRecognizer();
        pan.PanUpdated += OnPanUpdated;
        var pinch = new PinchGestureRecognizer();
        pinch.PinchUpdated += OnPinchUpdated;
        surface.GestureRecognizers.Add(pan);
        surface.GestureRecognizers.Add(pinch);

        playButton = CreateControlButton("PlayBtn", "Play", OnPlayClicked);
        pauseButton = CreateControlButton("PauseBtn", "Pause", OnPauseClicked);
        resumeButton = CreateControlButton("ResumeBtn", "Resume", OnResumeClicked);
        stopButton = CreateControlButton("StopBtn", "Stop", OnStopClicked);
        loopButton = CreateControlButton("LoopBtn", "Loop: On", OnLoopClicked);
        speedButton = CreateControlButton("SpeedBtn", "Speed: 1.0x", OnSpeedClicked);
        recreateContextButton = CreateControlButton("RecreateContextBtn", "RecreateCtx", OnRecreateContextClicked);

        clipPicker = new Picker
        {
            AutomationId = "ClipPicker",
            Title = "Clip",
            FontSize = 12,
            TextColor = Colors.White,
            TitleColor = Color.FromArgb("#FFA0AAB8"),
            BackgroundColor = Color.FromArgb("#FF2A303B"),
            MinimumWidthRequest = 110,
            HeightRequest = 34
        };
        clipPicker.SelectedIndexChanged += OnClipSelectionChanged;

        var controlsBar = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.Start,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
            Padding = new Thickness(8, 4),
            Background = new SolidColorBrush(Color.FromArgb("#FF1B1F27")),
            Children =
            {
                playButton,
                pauseButton,
                resumeButton,
                stopButton,
                loopButton,
                speedButton,
                recreateContextButton,
                clipPicker
            }
        };

        statusLabel = new Label
        {
            AutomationId = "StatusLabel",
            Text = $"Importing {AnimationGame.DefaultModelAssetName}...",
            Margin = new Thickness(12, 4, 12, 2),
            FontSize = 13,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Center,
            TextColor = Colors.White,
            Background = new SolidColorBrush(Color.FromArgb("#FF20242B"))
        };

        diagnosticsLabel = new Label
        {
            AutomationId = "DiagnosticsLabel",
            Text = "Phase=Importing;Context=Pending;Assets=Pending;Skeleton=Pending;Bones=0;Clips=0;State=Stopped;Time=0.000;DrawCalls=0;Frames=0;HostState=Uninitialized",
            Margin = new Thickness(12, 0, 12, 6),
            FontSize = 11,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Center,
            TextColor = Color.FromArgb("#FFA0AAB8"),
            Background = new SolidColorBrush(Color.FromArgb("#FF16181D"))
        };

        var layout = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Star },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto }
            }
        };
        Grid.SetRow(surface, 0);
        Grid.SetRow(controlsBar, 1);
        Grid.SetRow(statusLabel, 2);
        Grid.SetRow(diagnosticsLabel, 3);
        layout.Children.Add(surface);
        layout.Children.Add(controlsBar);
        layout.Children.Add(statusLabel);
        layout.Children.Add(diagnosticsLabel);
        Content = layout;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        surface.IsVisible = true;
        StartValidationCommandPump();
        if (runtimeStarted)
        {
            if (gameHost.State == GameLifecycleState.Stopped && !gameHost.IsShutDown)
                gameHost.Start();
            return;
        }

        runtimeStarted = true;
        try
        {
            await gameHost.InitializeAsync();
            await gameHost.LoadAsync();

            var clipNames = game.ClipNames.ToList();
            MainThread.BeginInvokeOnMainThread(() =>
            {
                suppressClipPickerEvent = true;
                try
                {
                    clipPicker.ItemsSource = clipNames;
                    if (clipNames.Count > 0)
                        clipPicker.SelectedIndex = 0;
                }
                finally
                {
                    suppressClipPickerEvent = false;
                }
            });

            gameHost.Start();

            var snapshot = game.CaptureDiagnostics();
            SetStatusText($"Loaded {AnimationGame.DefaultModelAssetName} | Bones={snapshot.BoneCount} | Clip={snapshot.SelectedClipName}");
            UpdateDiagnosticsSnapshot(null, force: true);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"[AnimationSample] Runtime startup failed: {exception}");
            SetStatusText($"Import failed: {exception.Message}");
            SetDiagnosticsText($"Phase=Failed;Stage=AssetImport;Error={exception.GetType().Name};HostState={gameHost.State}");
        }
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        if (args.NewHandler is null && !gameHost.IsShutDown && gameHost.State != GameLifecycleState.Disposed)
        {
            renderSurfaceAdapter.Dispose();
            gameHost.Dispose();
        }

        base.OnHandlerChanging(args);
    }

    private static async Task<byte[]> ReadPackagedAssetAsync(string assetName, CancellationToken cancellationToken)
    {
        await using var asset = await FileSystem.OpenAppPackageFileAsync(assetName);
        using var buffer = new MemoryStream();
        await asset.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    private static Button CreateControlButton(string automationId, string text, EventHandler onClicked)
    {
        var button = new Button
        {
            AutomationId = automationId,
            Text = text,
            FontSize = 12,
            Padding = new Thickness(10, 4),
            Margin = new Thickness(2),
            HeightRequest = 34,
            BackgroundColor = Color.FromArgb("#FF2D3542"),
            TextColor = Colors.White
        };
        button.Clicked += onClicked;
        return button;
    }

    private void OnGraphicsContextStateChanged(bool created)
    {
        Interlocked.Exchange(ref lastMetricsUpdateTimestamp, 0);
        if (created)
        {
            Console.WriteLine($"[AnimationSample] Context created (count={game.ContextCreationCount})");
            SetStatusText("Skinned renderer ready");
            UpdateDiagnosticsSnapshot(null, force: true);
        }
        else
        {
            Console.WriteLine($"[AnimationSample] Context lost (count={game.ContextLossCount})");
            SetStatusText("Graphics context lost; recreating on resume...");
            SetDiagnosticsText($"Phase=ContextLost;Context=Lost;CtxCreations={game.ContextCreationCount};CtxLosses={game.ContextLossCount};HostState={gameHost.State}");
        }
    }

    private void OnGameFrameRendered(RenderMetrics metrics, bool isFirstFrameOnContext)
    {
        UpdateDiagnosticsSnapshot(metrics, force: isFirstFrameOnContext);
    }

    private void OnPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (e.StatusType == GestureStatus.Running)
            game.OrbitCamera((float)e.TotalX * 0.005f, (float)e.TotalY * 0.005f);
    }

    private void OnPinchUpdated(object? sender, PinchGestureUpdatedEventArgs e)
    {
        if (e.Status == GestureStatus.Running)
            game.ZoomCamera((float)(2.0 - e.Scale));
    }

    private void OnPlayClicked(object? sender, EventArgs e)
    {
        game.PlayClip();
        UpdateDiagnosticsSnapshot(null, force: true);
    }

    private void OnPauseClicked(object? sender, EventArgs e)
    {
        game.PauseClipAndHost();
        UpdateDiagnosticsSnapshot(null, force: true);
    }

    private void OnResumeClicked(object? sender, EventArgs e)
    {
        game.ResumeClipAndHost();
        UpdateDiagnosticsSnapshot(null, force: true);
    }

    private void OnStopClicked(object? sender, EventArgs e)
    {
        game.StopClip();
        UpdateDiagnosticsSnapshot(null, force: true);
    }

    private void OnLoopClicked(object? sender, EventArgs e)
    {
        var looping = game.ToggleLooping();
        loopButton.Text = looping ? "Loop: On" : "Loop: Off";
        UpdateDiagnosticsSnapshot(null, force: true);
    }

    private void OnSpeedClicked(object? sender, EventArgs e)
    {
        var speed = game.CyclePlaybackSpeed();
        speedButton.Text = string.Format(CultureInfo.InvariantCulture, "Speed: {0:0.0}x", speed);
        UpdateDiagnosticsSnapshot(null, force: true);
    }

    private void OnClipSelectionChanged(object? sender, EventArgs e)
    {
        if (suppressClipPickerEvent)
            return;

        var idx = clipPicker.SelectedIndex;
        if (idx < 0)
            return;

        game.SelectClip(idx);
        UpdateDiagnosticsSnapshot(null, force: true);
    }

    private void OnRecreateContextClicked(object? sender, EventArgs e)
    {
        InvokeSurfaceMethod("SuspendSurface");
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(250), () =>
        {
            InvokeSurfaceMethod("ResumeSurface");
        });
    }

    private void InvokeSurfaceMethod(string methodName)
    {
        var platformView = surface.Handler?.PlatformView;
        var platformMethod = platformView?.GetType().GetMethod(methodName);
        if (platformMethod is not null)
        {
            platformMethod.Invoke(platformView, null);
            return;
        }

        var handler = surface.Handler;
        var handlerMethod = handler?.GetType().GetMethod(methodName);
        handlerMethod?.Invoke(handler, null);
    }

    private void UpdateDiagnosticsSnapshot(RenderMetrics? metrics, bool force)
    {
        var now = Stopwatch.GetTimestamp();
        if (!force)
        {
            var prev = Interlocked.Read(ref lastMetricsUpdateTimestamp);
            if (prev != 0 && (now - prev) * 1000.0 / Stopwatch.Frequency < 600.0)
                return;
        }

        Interlocked.Exchange(ref lastMetricsUpdateTimestamp, now);
        var d = game.CaptureDiagnostics(metrics);
        var text = string.Format(
            CultureInfo.InvariantCulture,
            "Phase={0};Context={1};Device=Silk;Assets={2};Skeleton={3};Bones={4};Nodes={5};Clips={6};SelectedClip={7};State={8};Time={9:F3};Duration={10:F3};Speed={11:0.0};Loop={12};PoseHash={13:X8};DrawCalls={14};Triangles={15};FPS={16:F1};Frames={17};CtxCreations={18};CtxLosses={19};Viewport={20}x{21};HostState={22};Updates={23};FixedUpdates={24};SceneState={25};Components={26}",
            d.Phase,
            d.HasContext ? "Ready" : "Pending",
            d.HasAssets ? "Loaded" : "Pending",
            d.BoneCount > 0 ? "Ready" : "None",
            d.BoneCount,
            d.NodeCount,
            d.ClipCount,
            d.SelectedClipName,
            d.PlaybackState,
            d.CurrentTimeInSeconds,
            d.DurationInSeconds,
            d.PlaybackSpeed,
            d.IsLooping,
            d.PoseHash,
            d.DrawCalls,
            d.TriangleCount,
            d.FramesPerSecond,
            d.RenderedFrames,
            d.ContextCreationCount,
            d.ContextLossCount,
            d.ViewportWidth,
            d.ViewportHeight,
            d.HostState,
            d.UpdateFrames,
            d.FixedUpdateSteps,
            d.SceneState,
            d.AttachedComponents);

        SetDiagnosticsText(text);
    }

    private void StartValidationCommandPump()
    {
        if (commandPumpStarted || string.IsNullOrWhiteSpace(ValidationCommandFile) || Dispatcher is null)
            return;

        commandPumpStarted = true;
        var timer = Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(200);
        timer.Tick += (_, _) =>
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
                    case "pause":
                        OnPauseClicked(this, EventArgs.Empty);
                        break;
                    case "resume":
                        OnResumeClicked(this, EventArgs.Empty);
                        break;
                    case "play":
                        OnPlayClicked(this, EventArgs.Empty);
                        break;
                    case "stop":
                        OnStopClicked(this, EventArgs.Empty);
                        break;
                    case "loop":
                        OnLoopClicked(this, EventArgs.Empty);
                        break;
                    case "speed":
                        OnSpeedClicked(this, EventArgs.Empty);
                        break;
                    case "recreate":
                        OnRecreateContextClicked(this, EventArgs.Empty);
                        break;
                    case "suspend-app":
                        gameHost.NotifyApplicationSuspended();
                        UpdateDiagnosticsSnapshot(null, force: true);
                        break;
                    case "resume-app":
                        gameHost.NotifyApplicationResumed();
                        UpdateDiagnosticsSnapshot(null, force: true);
                        break;
                    case "deactivate-scene":
                        game.DeactivateScene();
                        UpdateDiagnosticsSnapshot(null, force: true);
                        break;
                    case "activate-scene":
                        game.ActivateScene();
                        UpdateDiagnosticsSnapshot(null, force: true);
                        break;
                }
            }
        };
        timer.Start();
    }

    private void SetStatusText(string text)
    {
        MainThread.BeginInvokeOnMainThread(() => statusLabel.Text = text);
    }

    private void SetDiagnosticsText(string text)
    {
        if (!string.IsNullOrWhiteSpace(DiagnosticsLogFile))
        {
            try
            {
                File.AppendAllText(DiagnosticsLogFile, $"{DateTime.UtcNow:O} {text}{Environment.NewLine}");
            }
            catch
            {
            }
        }

        MainThread.BeginInvokeOnMainThread(() => diagnosticsLabel.Text = text);
    }
}
