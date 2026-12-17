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
    Back,
    LeftTrigger,
    RightTrigger,
    Guide
}

public sealed class GamepadButtonEventArgs : EventArgs
{
    public GamepadButton Button { get; }

    public GamepadButtonEventArgs(GamepadButton button) => Button = button;
}

/// <summary>
/// Cross-platform gamepad input abstraction (Windows XInput + DirectInput/WinMM fallback, safe no-op on Linux).
/// </summary>
public interface IGamepadInputService : IDisposable
{
    bool IsControllerConnected { get; }
    event EventHandler<GamepadButtonEventArgs>? ButtonPressed;
    event EventHandler<bool>? ConnectionChanged;
    event EventHandler<double>? BigPictureHoldProgressChanged;
    event EventHandler? BigPictureHoldCompleted;
    void Start();
    void Stop();
}
