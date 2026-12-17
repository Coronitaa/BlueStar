using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Services;

/// <summary>
/// Polls XInput controllers (with #100 Guide button support) and WinMM HID/DirectInput joysticks at ~60Hz on Windows
/// with edge detection, repeat throttling, connection tracking, and 1-second Big Picture hold detection.
/// Safe no-op on non-Windows hosts so BlueStar.Linux builds without native dependencies.
/// </summary>
public sealed class GamepadInputService : IGamepadInputService
{
    private const short ThumbDeadzone = 12000;
    private const byte TriggerThreshold = 140;
    private const long RepeatDelayMs = 155;
    private const long BigPictureHoldMs = 1000;

    private readonly ILogger<GamepadInputService>? _logger;
    private readonly Dictionary<GamepadButton, bool> _held = new();
    private readonly Dictionary<GamepadButton, long> _nextRepeatAtMs = new();
    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private bool _xinputExFailed;
    private bool _xinput14Failed;
    private bool _winmmFailed;

    private bool _isControllerConnected;
    private long? _holdStartMs;
    private bool _holdFired;
    private double _lastReportedHoldProgress;

    public bool IsControllerConnected => _isControllerConnected;

    public event EventHandler<GamepadButtonEventArgs>? ButtonPressed;
    public event EventHandler<bool>? ConnectionChanged;
    public event EventHandler<double>? BigPictureHoldProgressChanged;
    public event EventHandler? BigPictureHoldCompleted;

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
                    bool connected = TryReadFirstConnectedController(out ushort buttons, out short lx, out short ly, out byte lt, out byte rt);
                    UpdateConnectionState(connected);

                    if (connected)
                    {
                        ProcessRawState(buttons, lx, ly, Environment.TickCount64, lt, rt);
                    }
                    else
                    {
                        ProcessHoldState(false, Environment.TickCount64);
                    }

                    await Task.Delay(connected ? 16 : 250, token).ConfigureAwait(false);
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
        _holdStartMs = null;
        _holdFired = false;
        if (_lastReportedHoldProgress > 0)
        {
            _lastReportedHoldProgress = 0;
            BigPictureHoldProgressChanged?.Invoke(this, 0);
        }
    }

    public void Dispose() => Stop();

    public void ProcessRawState(ushort buttons, short thumbLx, short thumbLy, long nowMs) =>
        ProcessRawState(buttons, thumbLx, thumbLy, nowMs, leftTrigger: 0, rightTrigger: 0);

    public void ProcessRawState(ushort buttons, short thumbLx, short thumbLy, long nowMs, byte leftTrigger, byte rightTrigger)
    {
        UpdateConnectionState(true);

        CheckButton(GamepadButton.DPadUp, (buttons & 0x0001) != 0 || thumbLy > ThumbDeadzone, repeatable: true, nowMs);
        CheckButton(GamepadButton.DPadDown, (buttons & 0x0002) != 0 || thumbLy < -ThumbDeadzone, repeatable: true, nowMs);
        CheckButton(GamepadButton.DPadLeft, (buttons & 0x0004) != 0 || thumbLx < -ThumbDeadzone, repeatable: true, nowMs);
        CheckButton(GamepadButton.DPadRight, (buttons & 0x0008) != 0 || thumbLx > ThumbDeadzone, repeatable: true, nowMs);

        CheckButton(GamepadButton.Start, (buttons & 0x0010) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.Back, (buttons & 0x0020) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.LeftShoulder, (buttons & 0x0100) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.RightShoulder, (buttons & 0x0200) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.Guide, (buttons & 0x0400) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.A, (buttons & 0x1000) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.B, (buttons & 0x2000) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.X, (buttons & 0x4000) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.Y, (buttons & 0x8000) != 0, repeatable: false, nowMs);
        CheckButton(GamepadButton.LeftTrigger, leftTrigger >= TriggerThreshold, repeatable: true, nowMs);
        CheckButton(GamepadButton.RightTrigger, rightTrigger >= TriggerThreshold, repeatable: true, nowMs);

        // Hold Guide OR Back/View/Select for 1s to open Big Picture
        bool holdDown = (buttons & 0x0400) != 0 || (buttons & 0x0020) != 0;
        ProcessHoldState(holdDown, nowMs);
    }

    public void ProcessHoldState(bool isHoldButtonDown, long nowMs)
    {
        if (isHoldButtonDown)
        {
            if (!_holdStartMs.HasValue)
            {
                _holdStartMs = nowMs;
                _holdFired = false;
                ReportHoldProgress(0.02);
                return;
            }

            long elapsed = Math.Max(0, nowMs - _holdStartMs.Value);
            double progress = Math.Clamp(elapsed / (double)BigPictureHoldMs, 0.0, 1.0);
            ReportHoldProgress(progress);

            if (elapsed >= BigPictureHoldMs && !_holdFired)
            {
                _holdFired = true;
                BigPictureHoldCompleted?.Invoke(this, EventArgs.Empty);
            }
        }
        else if (_holdStartMs.HasValue || _lastReportedHoldProgress > 0)
        {
            _holdStartMs = null;
            _holdFired = false;
            ReportHoldProgress(0.0);
        }
    }

    private void ReportHoldProgress(double progress)
    {
        if (Math.Abs(progress - _lastReportedHoldProgress) < 0.02 && progress is > 0 and < 1)
            return;

        _lastReportedHoldProgress = progress;
        BigPictureHoldProgressChanged?.Invoke(this, progress);
    }

    private void UpdateConnectionState(bool connected)
    {
        if (_isControllerConnected == connected) return;
        _isControllerConnected = connected;
        ConnectionChanged?.Invoke(this, connected);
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

    private bool TryReadFirstConnectedController(out ushort buttons, out short thumbLx, out short thumbLy, out byte leftTrigger, out byte rightTrigger)
    {
        buttons = 0;
        thumbLx = 0;
        thumbLy = 0;
        leftTrigger = 0;
        rightTrigger = 0;

        if (!OperatingSystem.IsWindows()) return false;

        for (uint i = 0; i < 4; i++)
        {
            uint res;
            XINPUT_STATE state = default;

            if (!_xinputExFailed)
            {
                try
                {
                    res = NativeMethods.XInputGetStateEx(i, ref state);
                }
                catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
                {
                    _xinputExFailed = true;
                    res = ReadFallbackXInput(i, ref state);
                }
            }
            else
            {
                res = ReadFallbackXInput(i, ref state);
            }

            if (res == 0)
            {
                buttons = state.Gamepad.wButtons;
                thumbLx = state.Gamepad.sThumbLX;
                thumbLy = state.Gamepad.sThumbLY;
                leftTrigger = state.Gamepad.bLeftTrigger;
                rightTrigger = state.Gamepad.bRightTrigger;
                return true;
            }
        }

        return TryReadWinMmJoystick(out buttons, out thumbLx, out thumbLy, out leftTrigger, out rightTrigger);
    }

    private uint ReadFallbackXInput(uint index, ref XINPUT_STATE state)
    {
        if (!_xinput14Failed)
        {
            try
            {
                return NativeMethods.XInputGetState14(index, ref state);
            }
            catch (DllNotFoundException)
            {
                _xinput14Failed = true;
            }
        }

        try
        {
            return NativeMethods.XInputGetState910(index, ref state);
        }
        catch (DllNotFoundException)
        {
            return 1167; // ERROR_DEVICE_NOT_CONNECTED
        }
    }

    private bool TryReadWinMmJoystick(out ushort buttons, out short thumbLx, out short thumbLy, out byte leftTrigger, out byte rightTrigger)
    {
        buttons = 0;
        thumbLx = 0;
        thumbLy = 0;
        leftTrigger = 0;
        rightTrigger = 0;

        if (_winmmFailed) return false;

        try
        {
            uint devs = Math.Min(8u, NativeMethods.joyGetNumDevs());
            for (uint id = 0; id < devs; id++)
            {
                var info = new JOYINFOEX
                {
                    dwSize = (uint)Marshal.SizeOf<JOYINFOEX>(),
                    dwFlags = 0x000000FF // JOY_RETURNALL
                };

                if (NativeMethods.joyGetPosEx(id, ref info) != 0)
                    continue;

                thumbLx = (short)Math.Clamp((int)info.dwXpos - 32768, -32767, 32767);
                thumbLy = (short)-Math.Clamp((int)info.dwYpos - 32768, -32767, 32767);

                if (info.dwPOV != 0xFFFF && info.dwPOV <= 36000)
                {
                    if (info.dwPOV <= 4500 || info.dwPOV >= 31500) buttons |= 0x0001;
                    if (info.dwPOV >= 4500 && info.dwPOV <= 13500) buttons |= 0x0008;
                    if (info.dwPOV >= 13500 && info.dwPOV <= 22500) buttons |= 0x0002;
                    if (info.dwPOV >= 22500 && info.dwPOV <= 31500) buttons |= 0x0004;
                }

                uint jb = info.dwButtons;
                if ((jb & (1u << 0)) != 0) buttons |= 0x1000; // A
                if ((jb & (1u << 1)) != 0) buttons |= 0x2000; // B
                if ((jb & (1u << 2)) != 0) buttons |= 0x4000; // X
                if ((jb & (1u << 3)) != 0) buttons |= 0x8000; // Y
                if ((jb & (1u << 4)) != 0) buttons |= 0x0100; // LB
                if ((jb & (1u << 5)) != 0) buttons |= 0x0200; // RB
                if ((jb & ((1u << 6) | (1u << 8))) != 0) buttons |= 0x0020; // Back / View / Share
                if ((jb & ((1u << 7) | (1u << 9))) != 0) buttons |= 0x0010; // Start / Options
                if ((jb & (1u << 12)) != 0) buttons |= 0x0400; // PS / Guide button

                return true;
            }
        }
        catch (DllNotFoundException)
        {
            _winmmFailed = true;
        }
        catch
        {
            // Ignore transient HID/WinMM read failures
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

    [StructLayout(LayoutKind.Sequential)]
    private struct JOYINFOEX
    {
        public uint dwSize;
        public uint dwFlags;
        public uint dwXpos;
        public uint dwYpos;
        public uint dwZpos;
        public uint dwRpos;
        public uint dwUpos;
        public uint dwVpos;
        public uint dwButtons;
        public uint dwButtonNumber;
        public uint dwPOV;
        public uint dwReserved1;
        public uint dwReserved2;
    }

    private static class NativeMethods
    {
        [DllImport("xinput1_4.dll", EntryPoint = "#100")]
        internal static extern uint XInputGetStateEx(uint dwUserIndex, ref XINPUT_STATE pState);

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        internal static extern uint XInputGetState14(uint dwUserIndex, ref XINPUT_STATE pState);

        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
        internal static extern uint XInputGetState910(uint dwUserIndex, ref XINPUT_STATE pState);

        [DllImport("winmm.dll")]
        internal static extern uint joyGetNumDevs();

        [DllImport("winmm.dll")]
        internal static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);
    }
}
