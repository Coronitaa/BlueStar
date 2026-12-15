using System;

namespace BlueStar.Core.Interfaces;

public enum GamepadButton
{
    DPadUp,
    DPadDown,
    DPadLeft,
    DPadRight,
    A,
    B,
    X,
    Y,
    LeftShoulder,
    RightShoulder,
    Start,
    Back
}

public sealed class GamepadButtonEventArgs : EventArgs
{
    public GamepadButton Button { get; }

    public GamepadButtonEventArgs(GamepadButton button) => Button = button;
}

/// <summary>
/// Cross-platform gamepad input abstraction (Windows XInput on Windows, safe no-op on Linux).
/// </summary>
public interface IGamepadInputService : IDisposable
{
    event EventHandler<GamepadButtonEventArgs>? ButtonPressed;
    void Start();
    void Stop();
}
