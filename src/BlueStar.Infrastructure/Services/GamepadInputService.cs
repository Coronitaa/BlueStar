using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Services;

/// <summary>
/// Polls documented XInput controllers (slots 0..3) at ~60Hz on Windows and falls back cleanly
/// to WinMM HID/DirectInput only when zero XInput devices are attached.
/// Fires InputActivityDetected strictly on genuine button, trigger, or stick input (never idle packet noise)
/// and provides smooth 1-second charge + 320ms drain for launching Big Picture via Select.
/// </summary>
public sealed class GamepadInputService : IGamepadInputService
{
    private const short ThumbEngageDeadzone = 18000;
    private const short ThumbReleaseDeadzone = 12500;
    private const byte TriggerThreshold = 140;
    private const uint JoyCapsHasZ = 0x0001;
    private const uint JoyCapsHasR = 0x0002;
    private const uint JoyCapsHasPov = 0x0010;
    private const uint JoyCapsAllAxesAndPov = JoyCapsHasZ | JoyCapsHasR | JoyCapsHasPov;
    private const long RepeatDelayMs = 155;
    private const long BigPictureHoldMs = 1000;
    private const long BigPictureDrainMs = 320;
    private const long ActivityThrottleMs = 120;
    private const long WinMmDiscoveryIntervalMs = 1500;

    private readonly ILogger<GamepadInputService>? _logger;
    private readonly Dictionary<GamepadButton, bool> _held = new();
    private readonly Dictionary<GamepadButton, long> _nextRepeatAtMs = new();
    private readonly JOYCAPSW?[] _winmmCaps = new JOYCAPSW?[16];

    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private bool _xinput14Failed;
    private bool _xinput910Failed;
    private bool _winmmFailed;
    private int _activeWinMmId = -1;
    private long _lastWinMmDiscoveryMs;

    private bool _isControllerConnected;
    private GamepadControllerType _activeControllerType = GamepadControllerType.Generic;
    private bool _wasHoldButtonDown;
    private bool _holdFired;
    private double _holdProgress;
    private long _lastHoldTickMs;
    private double _lastReportedHoldProgress;
    private long _lastActivityRaiseMs;

    public bool IsControllerConnected => _isControllerConnected;
    public GamepadControllerType ActiveControllerType => _activeControllerType;

    public event EventHandler<GamepadButtonEventArgs>? ButtonPressed;
    public event EventHandler<GamepadButtonEventArgs>? ButtonReleased;
    public event EventHandler? InputActivityDetected;
    public event EventHandler<bool>? ConnectionChanged;
    public event EventHandler<GamepadControllerType>? ControllerTypeChanged;
    public event EventHandler<double>? BigPictureHoldProgressChanged;
    public event EventHandler? BigPictureHoldCompleted;

    public bool IsButtonDown(GamepadButton button) => _held.TryGetValue(button, out var down) && down;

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
                    long nowMs = Environment.TickCount64;
                    bool connected = TryReadMergedControllers(
                        nowMs,
                        out ushort buttons,
                        out short lx,
                        out short ly,
                        out short rx,
                        out short ry,
                        out byte lt,
                        out byte rt);

                    UpdateConnectionState(connected);

                    if (connected)
                    {
                        ProcessRawState(buttons, lx, ly, nowMs, lt, rt, rx, ry);
                    }
                    else
                    {
                        ProcessHoldState(false, nowMs);
                    }

                    await Task.Delay(connected || _holdProgress > 0 ? 16 : 250, token).ConfigureAwait(false);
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
        ReleaseAllHeldButtons();
        _wasHoldButtonDown = false;
        _holdFired = false;
        _holdProgress = 0;
        _lastHoldTickMs = 0;
        _activeWinMmId = -1;
        if (_lastReportedHoldProgress > 0)
        {
            _lastReportedHoldProgress = 0;
            BigPictureHoldProgressChanged?.Invoke(this, 0);
        }
    }

    public void Dispose() => Stop();

    public void ProcessRawState(ushort buttons, short thumbLx, short thumbLy, long nowMs) =>
        ProcessRawState(buttons, thumbLx, thumbLy, nowMs, leftTrigger: 0, rightTrigger: 0, thumbRx: 0, thumbRy: 0);

    private bool IsStickDirectionActive(short axis, bool positive, GamepadButton btn)
    {
        bool wasDown = _held.TryGetValue(btn, out var held) && held;
        short threshold = wasDown ? ThumbReleaseDeadzone : ThumbEngageDeadzone;
        return positive ? axis > threshold : axis < -threshold;
    }

    public void ProcessRawState(
        ushort buttons,
        short thumbLx,
        short thumbLy,
        long nowMs,
        byte leftTrigger,
        byte rightTrigger,
        short thumbRx = 0,
        short thumbRy = 0)
    {
        UpdateConnectionState(true);

        bool stickUp = IsStickDirectionActive(thumbLy, positive: true, GamepadButton.DPadUp);
        bool stickDown = IsStickDirectionActive(thumbLy, positive: false, GamepadButton.DPadDown);
        bool stickLeft = IsStickDirectionActive(thumbLx, positive: false, GamepadButton.DPadLeft);
        bool stickRight = IsStickDirectionActive(thumbLx, positive: true, GamepadButton.DPadRight);

        bool stickActive = stickUp || stickDown || stickLeft || stickRight
            || Math.Abs((int)thumbRx) > ThumbEngageDeadzone
            || Math.Abs((int)thumbRy) > ThumbEngageDeadzone;
        bool triggerActive = leftTrigger >= TriggerThreshold || rightTrigger >= TriggerThreshold;
        bool anyActivity = buttons != 0 || stickActive || triggerActive;

        if (anyActivity && nowMs - _lastActivityRaiseMs >= ActivityThrottleMs)
        {
            _lastActivityRaiseMs = nowMs;
            InputActivityDetected?.Invoke(this, EventArgs.Empty);
        }

        CheckButton(GamepadButton.DPadUp, (buttons & 0x0001) != 0 || stickUp, repeatable: true, nowMs);
        CheckButton(GamepadButton.DPadDown, (buttons & 0x0002) != 0 || stickDown, repeatable: true, nowMs);
        CheckButton(GamepadButton.DPadLeft, (buttons & 0x0004) != 0 || stickLeft, repeatable: true, nowMs);
        CheckButton(GamepadButton.DPadRight, (buttons & 0x0008) != 0 || stickRight, repeatable: true, nowMs);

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

        // Hold Select/Back OR Guide for 1s to open Big Picture
        bool holdDown = (buttons & 0x0020) != 0 || (buttons & 0x0400) != 0;
        ProcessHoldState(holdDown, nowMs);
    }

    public void ProcessHoldState(bool isHoldButtonDown, long nowMs)
    {
        if (isHoldButtonDown)
        {
            if (!_wasHoldButtonDown)
            {
                _wasHoldButtonDown = true;
                _holdFired = false;
                _lastHoldTickMs = nowMs;
                if (_holdProgress <= 0.0)
                {
                    _holdProgress = 0.02;
                    ReportHoldProgress(_holdProgress);
                }
                return;
            }

            long dt = Math.Max(0, nowMs - _lastHoldTickMs);
            _lastHoldTickMs = nowMs;
            _holdProgress = Math.Clamp(_holdProgress + (dt / (double)BigPictureHoldMs), 0.0, 1.0);
            ReportHoldProgress(_holdProgress);

            if (_holdProgress >= 1.0 && !_holdFired)
            {
                _holdFired = true;
                BigPictureHoldCompleted?.Invoke(this, EventArgs.Empty);
            }
        }
        else
        {
            long dt = Math.Max(0, nowMs - _lastHoldTickMs);
            _lastHoldTickMs = nowMs;

            if (_wasHoldButtonDown)
            {
                _wasHoldButtonDown = false;
                _holdFired = false;
            }

            if (_holdProgress > 0.0)
            {
                _holdProgress = Math.Max(0.0, _holdProgress - (dt / (double)BigPictureDrainMs));
                ReportHoldProgress(_holdProgress);
            }
            else if (_lastReportedHoldProgress > 0.0)
            {
                ReportHoldProgress(0.0);
            }
        }
    }

    private void ReportHoldProgress(double progress)
    {
        if (Math.Abs(progress - _lastReportedHoldProgress) < 0.015 && progress is > 0 and < 1)
            return;

        _lastReportedHoldProgress = progress;
        BigPictureHoldProgressChanged?.Invoke(this, progress);
    }

    private void UpdateConnectionState(bool connected)
    {
        if (!connected)
            ReleaseAllHeldButtons();

        if (_isControllerConnected == connected) return;
        _isControllerConnected = connected;
        ConnectionChanged?.Invoke(this, connected);
    }

    private void ReleaseAllHeldButtons()
    {
        if (_held.Count == 0 && _nextRepeatAtMs.Count == 0) return;

        List<GamepadButton>? toRelease = null;
        foreach (var kv in _held)
        {
            if (kv.Value)
                (toRelease ??= []).Add(kv.Key);
        }

        _held.Clear();
        _nextRepeatAtMs.Clear();

        if (toRelease != null)
        {
            foreach (var btn in toRelease)
            {
                ButtonReleased?.Invoke(this, new GamepadButtonEventArgs(btn));
            }
        }
    }

    private void UpdateControllerType(GamepadControllerType type)
    {
        if (_activeControllerType == type) return;
        _activeControllerType = type;
        ControllerTypeChanged?.Invoke(this, type);
    }

    private void CheckButton(GamepadButton btn, bool isDown, bool repeatable, long nowMs)
    {
        bool wasDown = _held.TryGetValue(btn, out var prev) && prev;
        if (isDown && !wasDown)
        {
            _held[btn] = true;
            _nextRepeatAtMs[btn] = nowMs + RepeatDelayMs * 2;
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs(btn, isRepeat: false));
        }
        else if (isDown && repeatable && _nextRepeatAtMs.TryGetValue(btn, out var nextAt) && nowMs >= nextAt)
        {
            _nextRepeatAtMs[btn] = nowMs + RepeatDelayMs;
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs(btn, isRepeat: true));
        }
        else if (!isDown && wasDown)
        {
            _held[btn] = false;
            _nextRepeatAtMs.Remove(btn);
            ButtonReleased?.Invoke(this, new GamepadButtonEventArgs(btn));
        }
    }

    private bool TryReadMergedControllers(
        long nowMs,
        out ushort buttons,
        out short thumbLx,
        out short thumbLy,
        out short thumbRx,
        out short thumbRy,
        out byte leftTrigger,
        out byte rightTrigger)
    {
        buttons = 0;
        thumbLx = 0;
        thumbLy = 0;
        thumbRx = 0;
        thumbRy = 0;
        leftTrigger = 0;
        rightTrigger = 0;

        if (!OperatingSystem.IsWindows()) return false;

        bool anyXInput = false;
        bool xinputHasInput = false;
        for (uint i = 0; i < 4; i++)
        {
            if (ReadDocumentedXInputSlot(i, out XINPUT_STATE state) == 0)
            {
                anyXInput = true;
                buttons |= state.Gamepad.wButtons;

                if (Math.Abs((int)state.Gamepad.sThumbLX) > Math.Abs((int)thumbLx))
                    thumbLx = state.Gamepad.sThumbLX;
                if (Math.Abs((int)state.Gamepad.sThumbLY) > Math.Abs((int)thumbLy))
                    thumbLy = state.Gamepad.sThumbLY;
                if (Math.Abs((int)state.Gamepad.sThumbRX) > Math.Abs((int)thumbRx))
                    thumbRx = state.Gamepad.sThumbRX;
                if (Math.Abs((int)state.Gamepad.sThumbRY) > Math.Abs((int)thumbRy))
                    thumbRy = state.Gamepad.sThumbRY;

                if (state.Gamepad.bLeftTrigger > leftTrigger)
                    leftTrigger = state.Gamepad.bLeftTrigger;
                if (state.Gamepad.bRightTrigger > rightTrigger)
                    rightTrigger = state.Gamepad.bRightTrigger;

                if (state.Gamepad.wButtons != 0
                    || Math.Abs((int)state.Gamepad.sThumbLX) > ThumbEngageDeadzone
                    || Math.Abs((int)state.Gamepad.sThumbLY) > ThumbEngageDeadzone
                    || Math.Abs((int)state.Gamepad.sThumbRX) > ThumbEngageDeadzone
                    || Math.Abs((int)state.Gamepad.sThumbRY) > ThumbEngageDeadzone
                    || state.Gamepad.bLeftTrigger >= TriggerThreshold
                    || state.Gamepad.bRightTrigger >= TriggerThreshold)
                {
                    xinputHasInput = true;
                }
            }
        }

        // Also detect PlayStation / Nintendo controllers via WinMM when XInput is absent
        // or when a Sony/Nintendo HID pad is connected alongside an XInput slot.
        // Never merge Xbox/Generic WinMM devices when XInput is already active, because Windows
        // mirrors XInput pads on WinMM slot 0 and uncalibrated axes cause phantom stick drift.
        bool winmmConnected = TryReadWinMmFallback(
            nowMs,
            allowDiscovery: !anyXInput || nowMs - _lastWinMmDiscoveryMs >= WinMmDiscoveryIntervalMs,
            out ushort wButtons,
            out short wLx,
            out short wLy,
            out short wRx,
            out short wRy,
            out byte wLt,
            out byte wRt,
            out GamepadControllerType winmmType);

        bool winmmEligible = winmmConnected && (!anyXInput || winmmType is GamepadControllerType.PlayStation or GamepadControllerType.Nintendo);
        bool winmmHasInput = winmmEligible && (wButtons != 0
            || Math.Abs((int)wLx) > ThumbEngageDeadzone
            || Math.Abs((int)wLy) > ThumbEngageDeadzone
            || Math.Abs((int)wRx) > ThumbEngageDeadzone
            || Math.Abs((int)wRy) > ThumbEngageDeadzone
            || wLt >= TriggerThreshold
            || wRt >= TriggerThreshold);

        if (winmmEligible)
        {
            buttons |= wButtons;
            if (Math.Abs((int)wLx) > Math.Abs((int)thumbLx)) thumbLx = wLx;
            if (Math.Abs((int)wLy) > Math.Abs((int)thumbLy)) thumbLy = wLy;
            if (Math.Abs((int)wRx) > Math.Abs((int)thumbRx)) thumbRx = wRx;
            if (Math.Abs((int)wRy) > Math.Abs((int)thumbRy)) thumbRy = wRy;
            if (wLt > leftTrigger) leftTrigger = wLt;
            if (wRt > rightTrigger) rightTrigger = wRt;

            if (winmmHasInput || !anyXInput || (winmmType == GamepadControllerType.PlayStation && !xinputHasInput))
            {
                UpdateControllerType(winmmType);
            }
            else if (xinputHasInput)
            {
                UpdateControllerType(GamepadControllerType.Xbox);
            }
            return true;
        }

        if (anyXInput)
        {
            if (xinputHasInput || _activeControllerType == GamepadControllerType.Generic)
                UpdateControllerType(GamepadControllerType.Xbox);
            return true;
        }

        return false;
    }

    public static GamepadControllerType ClassifyController(ushort vendorId, ushort productId, string? productName)
    {
        if (vendorId == 0x054C)
            return GamepadControllerType.PlayStation;
        if (vendorId == 0x057E)
            return GamepadControllerType.Nintendo;
        if (vendorId == 0x045E)
            return GamepadControllerType.Xbox;

        if (!string.IsNullOrWhiteSpace(productName))
        {
            if (productName.Contains("DualSense", StringComparison.OrdinalIgnoreCase)
                || productName.Contains("DualShock", StringComparison.OrdinalIgnoreCase)
                || productName.Contains("Wireless Controller", StringComparison.OrdinalIgnoreCase)
                || productName.Contains("PlayStation", StringComparison.OrdinalIgnoreCase)
                || productName.Contains("PS5", StringComparison.OrdinalIgnoreCase)
                || productName.Contains("PS4", StringComparison.OrdinalIgnoreCase))
            {
                return GamepadControllerType.PlayStation;
            }

            if (productName.Contains("Pro Controller", StringComparison.OrdinalIgnoreCase)
                || productName.Contains("Joy-Con", StringComparison.OrdinalIgnoreCase)
                || productName.Contains("Nintendo", StringComparison.OrdinalIgnoreCase))
            {
                return GamepadControllerType.Nintendo;
            }

            if (productName.Contains("Xbox", StringComparison.OrdinalIgnoreCase)
                || productName.Contains("XInput", StringComparison.OrdinalIgnoreCase))
            {
                return GamepadControllerType.Xbox;
            }
        }

        return GamepadControllerType.Generic;
    }

    public static bool MapWinMmState(
        ushort vendorId,
        ushort productId,
        string? productName,
        uint dwButtons,
        uint dwPov,
        uint x, uint xmin, uint xmax,
        uint y, uint ymin, uint ymax,
        uint z, uint zmin, uint zmax,
        uint r, uint rmin, uint rmax,
        out ushort buttons,
        out short thumbLx,
        out short thumbLy,
        out short thumbRx,
        out short thumbRy,
        out byte leftTrigger,
        out byte rightTrigger,
        out GamepadControllerType controllerType)
        => MapWinMmState(
            vendorId, productId, productName,
            dwButtons, dwPov,
            JoyCapsAllAxesAndPov,
            x, xmin, xmax,
            y, ymin, ymax,
            z, zmin, zmax,
            r, rmin, rmax,
            out buttons,
            out thumbLx, out thumbLy,
            out thumbRx, out thumbRy,
            out leftTrigger, out rightTrigger,
            out controllerType);

    public static bool MapWinMmState(
        ushort vendorId,
        ushort productId,
        string? productName,
        uint dwButtons,
        uint dwPov,
        uint wCaps,
        uint x, uint xmin, uint xmax,
        uint y, uint ymin, uint ymax,
        uint z, uint zmin, uint zmax,
        uint r, uint rmin, uint rmax,
        out ushort buttons,
        out short thumbLx,
        out short thumbLy,
        out short thumbRx,
        out short thumbRy,
        out byte leftTrigger,
        out byte rightTrigger,
        out GamepadControllerType controllerType)
    {
        buttons = 0;
        leftTrigger = 0;
        rightTrigger = 0;
        controllerType = ClassifyController(vendorId, productId, productName);

        thumbLx = NormalizeAxis(x, xmin, xmax, invert: false);
        thumbLy = NormalizeAxis(y, ymin, ymax, invert: true);
        thumbRx = (wCaps & JoyCapsHasZ) != 0 ? NormalizeAxis(z, zmin, zmax, invert: false) : (short)0;
        thumbRy = (wCaps & JoyCapsHasR) != 0 ? NormalizeAxis(r, rmin, rmax, invert: true) : (short)0;

        if ((wCaps & JoyCapsHasPov) != 0 && dwPov != 0xFFFF && dwPov != 0xFFFFFFFF && dwPov <= 36000)
        {
            if (dwPov <= 4500 || dwPov >= 31500) buttons |= 0x0001;
            if (dwPov >= 4500 && dwPov <= 13500) buttons |= 0x0008;
            if (dwPov >= 13500 && dwPov <= 22500) buttons |= 0x0002;
            if (dwPov >= 22500 && dwPov <= 31500) buttons |= 0x0004;
        }

        if (controllerType == GamepadControllerType.PlayStation)
        {
            // Sony PlayStation / DualShock 4 / DualSense HID over WinMM:
            // Bit0 Square -> X, Bit1 Cross -> A, Bit2 Circle -> B, Bit3 Triangle -> Y
            if ((dwButtons & (1u << 0)) != 0) buttons |= 0x4000;
            if ((dwButtons & (1u << 1)) != 0) buttons |= 0x1000;
            if ((dwButtons & (1u << 2)) != 0) buttons |= 0x2000;
            if ((dwButtons & (1u << 3)) != 0) buttons |= 0x8000;
            if ((dwButtons & (1u << 4)) != 0) buttons |= 0x0100;
            if ((dwButtons & (1u << 5)) != 0) buttons |= 0x0200;
            if ((dwButtons & (1u << 6)) != 0) leftTrigger = TriggerThreshold;
            if ((dwButtons & (1u << 7)) != 0) rightTrigger = TriggerThreshold;
            if ((dwButtons & ((1u << 8) | (1u << 13))) != 0) buttons |= 0x0020; // Share/Create/Touchpad -> Back
            if ((dwButtons & (1u << 9)) != 0) buttons |= 0x0010; // Options -> Start
            if ((dwButtons & (1u << 12)) != 0) buttons |= 0x0400; // PS -> Guide
        }
        else if (controllerType == GamepadControllerType.Nintendo)
        {
            if ((dwButtons & (1u << 0)) != 0) buttons |= 0x2000;
            if ((dwButtons & (1u << 1)) != 0) buttons |= 0x1000;
            if ((dwButtons & (1u << 2)) != 0) buttons |= 0x8000;
            if ((dwButtons & (1u << 3)) != 0) buttons |= 0x4000;
            if ((dwButtons & (1u << 4)) != 0) buttons |= 0x0100;
            if ((dwButtons & (1u << 5)) != 0) buttons |= 0x0200;
            if ((dwButtons & (1u << 6)) != 0) leftTrigger = TriggerThreshold;
            if ((dwButtons & (1u << 7)) != 0) rightTrigger = TriggerThreshold;
            if ((dwButtons & (1u << 8)) != 0) buttons |= 0x0020;
            if ((dwButtons & (1u << 9)) != 0) buttons |= 0x0010;
            if ((dwButtons & (1u << 12)) != 0) buttons |= 0x0400;
        }
        else
        {
            if ((dwButtons & (1u << 0)) != 0) buttons |= 0x1000;
            if ((dwButtons & (1u << 1)) != 0) buttons |= 0x2000;
            if ((dwButtons & (1u << 2)) != 0) buttons |= 0x4000;
            if ((dwButtons & (1u << 3)) != 0) buttons |= 0x8000;
            if ((dwButtons & (1u << 4)) != 0) buttons |= 0x0100;
            if ((dwButtons & (1u << 5)) != 0) buttons |= 0x0200;
            if ((dwButtons & ((1u << 6) | (1u << 8))) != 0) buttons |= 0x0020;
            if ((dwButtons & ((1u << 7) | (1u << 9))) != 0) buttons |= 0x0010;
            if ((dwButtons & (1u << 12)) != 0) buttons |= 0x0400;
        }

        return true;
    }

    private uint ReadDocumentedXInputSlot(uint index, out XINPUT_STATE state)
    {
        state = default;
        if (!_xinput14Failed)
        {
            try
            {
                return NativeMethods.XInputGetState14(index, ref state);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                _xinput14Failed = true;
            }
        }

        if (!_xinput910Failed)
        {
            try
            {
                return NativeMethods.XInputGetState910(index, ref state);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                _xinput910Failed = true;
            }
        }

        return 1167; // ERROR_DEVICE_NOT_CONNECTED
    }

    private bool TryReadWinMmFallback(
        long nowMs,
        bool allowDiscovery,
        out ushort buttons,
        out short thumbLx,
        out short thumbLy,
        out short thumbRx,
        out short thumbRy,
        out byte leftTrigger,
        out byte rightTrigger,
        out GamepadControllerType controllerType)
    {
        buttons = 0;
        thumbLx = 0;
        thumbLy = 0;
        thumbRx = 0;
        thumbRy = 0;
        leftTrigger = 0;
        rightTrigger = 0;
        controllerType = GamepadControllerType.Generic;

        if (_winmmFailed) return false;

        try
        {
            if (_activeWinMmId >= 0)
            {
                if (TryReadSingleWinMm((uint)_activeWinMmId, out buttons, out thumbLx, out thumbLy, out thumbRx, out thumbRy, out leftTrigger, out rightTrigger, out controllerType))
                    return true;

                _winmmCaps[_activeWinMmId] = null;
                _activeWinMmId = -1;
            }

            if (!allowDiscovery || nowMs - _lastWinMmDiscoveryMs < WinMmDiscoveryIntervalMs)
                return false;

            _lastWinMmDiscoveryMs = nowMs;
            uint devs = Math.Min(16u, NativeMethods.joyGetNumDevs());
            for (uint id = 0; id < devs; id++)
            {
                if (TryReadSingleWinMm(id, out buttons, out thumbLx, out thumbLy, out thumbRx, out thumbRy, out leftTrigger, out rightTrigger, out controllerType))
                {
                    _activeWinMmId = (int)id;
                    return true;
                }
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

    private bool TryReadSingleWinMm(
        uint id,
        out ushort buttons,
        out short thumbLx,
        out short thumbLy,
        out short thumbRx,
        out short thumbRy,
        out byte leftTrigger,
        out byte rightTrigger,
        out GamepadControllerType controllerType)
    {
        buttons = 0;
        thumbLx = 0;
        thumbLy = 0;
        thumbRx = 0;
        thumbRy = 0;
        leftTrigger = 0;
        rightTrigger = 0;
        controllerType = GamepadControllerType.Generic;

        var info = new JOYINFOEX
        {
            dwSize = (uint)Marshal.SizeOf<JOYINFOEX>(),
            dwFlags = 0x000000FF // JOY_RETURNALL
        };

        if (NativeMethods.joyGetPosEx(id, ref info) != 0)
            return false;

        var caps = GetOrLoadWinMmCaps(id);
        return MapWinMmState(
            caps?.wMid ?? 0,
            caps?.wPid ?? 0,
            caps?.szPname,
            info.dwButtons,
            info.dwPOV,
            caps?.wCaps ?? 0,
            info.dwXpos, caps?.wXmin ?? 0, caps?.wXmax ?? 65535,
            info.dwYpos, caps?.wYmin ?? 0, caps?.wYmax ?? 65535,
            info.dwZpos, caps?.wZmin ?? 0, caps?.wZmax ?? 65535,
            info.dwRpos, caps?.wRmin ?? 0, caps?.wRmax ?? 65535,
            out buttons,
            out thumbLx,
            out thumbLy,
            out thumbRx,
            out thumbRy,
            out leftTrigger,
            out rightTrigger,
            out controllerType);
    }

    private JOYCAPSW? GetOrLoadWinMmCaps(uint id)
    {
        if (id >= _winmmCaps.Length) return null;
        if (_winmmCaps[id].HasValue) return _winmmCaps[id];

        try
        {
            var caps = new JOYCAPSW();
            uint rc = NativeMethods.joyGetDevCapsW((UIntPtr)id, ref caps, (uint)Marshal.SizeOf<JOYCAPSW>());
            if (rc == 0)
            {
                _winmmCaps[id] = caps;
                return caps;
            }
        }
        catch
        {
            // Ignore capability query failures
        }

        return null;
    }

    private static short NormalizeAxis(uint raw, uint min, uint max, bool invert)
    {
        if (max <= min) return 0;
        double norm = ((double)raw - min) / (max - min) * 2.0 - 1.0;
        if (invert) norm = -norm;
        return (short)Math.Clamp(norm * 32767.0, -32767.0, 32767.0);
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

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    private struct JOYCAPSW
    {
        public ushort wMid;
        public ushort wPid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint wXmin;
        public uint wXmax;
        public uint wYmin;
        public uint wYmax;
        public uint wZmin;
        public uint wZmax;
        public uint wNumButtons;
        public uint wPeriodMin;
        public uint wPeriodMax;
        public uint wRmin;
        public uint wRmax;
        public uint wUmin;
        public uint wUmax;
        public uint wVmin;
        public uint wVmax;
        public uint wCaps;
        public uint wMaxAxes;
        public uint wNumAxes;
        public uint wMaxButtons;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szRegKey;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szOEMVxD;
    }

    private static class NativeMethods
    {
        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        internal static extern uint XInputGetState14(uint dwUserIndex, ref XINPUT_STATE pState);

        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
        internal static extern uint XInputGetState910(uint dwUserIndex, ref XINPUT_STATE pState);

        [DllImport("winmm.dll")]
        internal static extern uint joyGetNumDevs();

        [DllImport("winmm.dll")]
        internal static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        internal static extern uint joyGetDevCapsW(UIntPtr uJoyID, ref JOYCAPSW pjc, uint cbjc);
    }
}
