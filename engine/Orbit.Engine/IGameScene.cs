#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Interface definition representing a 2D scene or level in an Orbit game, combining
/// <see cref="IDrawable"/> presentation, <see cref="IGameObjectContainer"/> hierarchy ownership,
/// and deterministic <see cref="ISceneLifecycle"/> management.
/// </summary>
public interface IGameScene : IDrawable, IGameObjectContainer, ISceneLifecycle
{
}
