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

public enum GamepadControllerType
{
    Generic,
    Xbox,
    PlayStation,
    Nintendo
}

public sealed class GamepadButtonEventArgs : EventArgs
{
    public GamepadButton Button { get; }
    public bool IsRepeat { get; }

    public GamepadButtonEventArgs(GamepadButton button, bool isRepeat = false)
    {
        Button = button;
        IsRepeat = isRepeat;
    }
}

/// <summary>
/// Cross-platform gamepad input abstraction (Windows XInput + DirectInput/WinMM PlayStation/Switch fallback, safe no-op on Linux).
/// </summary>
public interface IGamepadInputService : IDisposable
{
    bool IsControllerConnected { get; }
    GamepadControllerType ActiveControllerType { get; }
    event EventHandler<GamepadButtonEventArgs>? ButtonPressed;
    event EventHandler<GamepadButtonEventArgs>? ButtonReleased;
    event EventHandler? InputActivityDetected;
    event EventHandler<bool>? ConnectionChanged;
    event EventHandler<GamepadControllerType>? ControllerTypeChanged;
    event EventHandler<double>? BigPictureHoldProgressChanged;
    event EventHandler? BigPictureHoldCompleted;
    bool IsButtonDown(GamepadButton button);
    void Start();
    void Stop();
}
