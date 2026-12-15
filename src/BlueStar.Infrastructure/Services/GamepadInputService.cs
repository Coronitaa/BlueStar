using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Services;

/// <summary>
/// Polls XInput controllers at ~60Hz on Windows with edge detection + repeat throttling.
/// Safe no-op on non-Windows hosts so BlueStar.Linux builds without native dependencies.
/// </summary>
public sealed class GamepadInputService : IGamepadInputService
{
    private const short ThumbDeadzone = 12000;
    private const long RepeatDelayMs = 200;

    private readonly ILogger<GamepadInputService>? _logger;
    private readonly Dictionary<GamepadButton, bool> _held = new();
    private readonly Dictionary<GamepadButton, long> _nextRepeatAtMs = new();
    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private bool _xinput14Failed;

    public event EventHandler<GamepadButtonEventArgs>? ButtonPressed;

    public GamepadInputService(ILogger<GamepadInputService>? logger = null)
    {
        _logger = logger;
    }

    public void Start()
    {
        if (!OperatingSystem.IsWindows() || _cts != null) return;

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _pollTask = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (TryReadFirstConnectedController(out ushort buttons, out short lx, out short ly))
                    {
                        ProcessRawState(buttons, lx, ly, Environment.TickCount64);
                    }
                    await Task.Delay(16, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug(ex, "Gamepad poll error");
                    try { await Task.Delay(500, token).ConfigureAwait(false); } catch { break; }
                }
            }
        }, token);
    }

    public void Stop()
    {
        var cts = _cts;
        _cts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
        _held.Clear();
        _nextRepeatAtMs.Clear();
    }

    public void Dispose() => Stop();

    public void ProcessRawState(ushort buttons, short thumbLx, short thumbLy, long nowMs)
    {
        CheckButton(GamepadButton.DPadUp, (buttons & 0x0001) != 0 || thumbLy > ThumbDeadzone, repeatable: true, nowMs);
        CheckButton(GamepadButton.DPadDown, (buttons & 0x0002) != 0 || thumbLy < -ThumbDeadzone, repeatable: true, nowMs);
        CheckButton(GamepadButton.DPadLeft, (buttons & 0x0004) != 0 || thumbLx < -ThumbDeadzone, repeatable: true, nowMs);
        CheckButton(GamepadButton.DPadRight, (buttons & 0x0008) != 0 || thumbLx > ThumbDeadzone, repeatable: true, nowMs);

        CheckButton(GamepadButton.Start, (buttons & 0x0010) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.Back, (buttons & 0x0020) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.LeftShoulder, (buttons & 0x0100) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.RightShoulder, (buttons & 0x0200) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.A, (buttons & 0x1000) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.B, (buttons & 0x2000) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.X, (buttons & 0x4000) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.Y, (buttons & 0x8000) != 0, repeatable: false, nowMs);
    }

    private void CheckButton(GamepadButton btn, bool isDown, bool repeatable, long nowMs)
    {
        bool wasDown = _held.TryGetValue(btn, out var prev) && prev;
        if (isDown && !wasDown)
        {
            _held[btn] = true;
            _nextRepeatAtMs[btn] = nowMs + RepeatDelayMs * 2;
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs(btn));
        }
        else if (isDown && repeatable && _nextRepeatAtMs.TryGetValue(btn, out var nextAt) && nowMs >= nextAt)
        {
            _nextRepeatAtMs[btn] = nowMs + RepeatDelayMs;
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs(btn));
        }
        else if (!isDown)
        {
            _held[btn] = false;
        }
    }

    private bool TryReadFirstConnectedController(out ushort buttons, out short thumbLx, out short thumbLy)
    {
        buttons = 0;
        thumbLx = 0;
        thumbLy = 0;

        if (!OperatingSystem.IsWindows()) return false;

        for (uint i = 0; i < 4; i++)
        {
            uint res;
            XINPUT_STATE state = default;
            if (!_xinput14Failed)
            {
                try
                {
                    res = NativeMethods.XInputGetState14(i, ref state);
                }
                catch (DllNotFoundException)
                {
                    _xinput14Failed = true;
                    res = NativeMethods.XInputGetState910(i, ref state);
                }
            }
            else
            {
                try { res = NativeMethods.XInputGetState910(i, ref state); }
                catch (DllNotFoundException) { return false; }
            }

            if (res == 0)
            {
                buttons = state.Gamepad.wButtons;
                thumbLx = state.Gamepad.sThumbLX;
                thumbLy = state.Gamepad.sThumbLY;
                return true;
            }
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    private static class NativeMethods
    {
        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        internal static extern uint XInputGetState14(uint dwUserIndex, ref XINPUT_STATE pState);

        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
        internal static extern uint XInputGetState910(uint dwUserIndex, ref XINPUT_STATE pState);
    }
}
