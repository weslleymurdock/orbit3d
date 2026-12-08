#nullable enable

using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Maui.LifecycleEvents;

namespace Orbit.Engine;

/// <summary>
/// Extension methods for registering the Orbit game runtime and MAUI lifecycle coordination with <see cref="MauiAppBuilder"/>.
/// </summary>
public static class MauiAppBuilderExtensions
{
    /// <summary>
    /// Initializes the Orbit game engine, unified runtime services, and MAUI application lifecycle integration.
    /// Safe to call multiple times on the same <see cref="MauiAppBuilder"/>.
    /// </summary>
    /// <param name="mauiAppBuilder">The <see cref="MauiAppBuilder"/> to register against.</param>
    /// <returns>The supplied <paramref name="mauiAppBuilder"/>.</returns>
    public static MauiAppBuilder UseOrbitEngine(this MauiAppBuilder mauiAppBuilder)
    {
        ArgumentNullException.ThrowIfNull(mauiAppBuilder);

        mauiAppBuilder.Services.TryAddSingleton<IGameClock>(SystemGameClock.Instance);
        mauiAppBuilder.Services.TryAddSingleton<IGameSceneManager, GameSceneManager>();

        if (mauiAppBuilder.Services.Any(static descriptor => descriptor.ServiceType == typeof(OrbitLifecycleRegistrationMarker)))
        {
            return mauiAppBuilder;
        }

        var applicationLifecycle = new GameApplicationLifecycle();
        mauiAppBuilder.Services.TryAddSingleton<IGameApplicationLifecycle>(applicationLifecycle);
        mauiAppBuilder.Services.AddSingleton<OrbitLifecycleRegistrationMarker>();

#if ANDROID
        mauiAppBuilder.ConfigureLifecycleEvents(events => events.AddAndroid(android =>
        {
            android.OnPause(_ => applicationLifecycle.NotifySuspending());
            android.OnResume(_ => applicationLifecycle.NotifyResumed());
            android.OnDestroy(_ => applicationLifecycle.NotifyTerminating());
        }));
#elif IOS || MACCATALYST
        mauiAppBuilder.ConfigureLifecycleEvents(events => events.AddiOS(ios =>
        {
            ios.OnResignActivation(_ => applicationLifecycle.NotifySuspending());
            ios.DidEnterBackground(_ => applicationLifecycle.NotifySuspending());
            ios.WillEnterForeground(_ => applicationLifecycle.NotifyResumed());
            ios.OnActivated(_ => applicationLifecycle.NotifyResumed());
            ios.SceneDidDisconnect(_ => applicationLifecycle.NotifySuspending());
            ios.WillTerminate(_ => applicationLifecycle.NotifyTerminating());
        }));
#elif WINDOWS
        mauiAppBuilder.ConfigureLifecycleEvents(events => events.AddWindows(windows =>
        {
            windows.OnVisibilityChanged((_, args) => applicationLifecycle.NotifyWindowVisibilityChanged(args.Visible));
            windows.OnClosed((_, _) => applicationLifecycle.NotifyTerminating());
        }));
#endif

        return mauiAppBuilder;
    }

    private sealed class OrbitLifecycleRegistrationMarker;
}
