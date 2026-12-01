namespace BlueStar.Core.Interfaces;

/// <summary>Outcome of activating a BLU code.</summary>
public enum BluActivationResult { Success, BadCode, UnknownCode, SlotLost, Expired, Revoked, Offline, ServerError, SaveFailed, ClockWrong }

/// <summary>Online activation and renewal of the BLU licence shared with ReFix. Never logs the code or token, never deletes the licence.</summary>
public interface IBluActivation
{
    /// <summary>Activates a code typed by the user. On a third PC it displaces the oldest one. A failure changes nothing.</summary>
    Task<BluActivationResult> ActivateAsync(string typedCode, CancellationToken cancellationToken = default);

    /// <summary>Renews the saved licence if its token is expired or older than a day. Never takes another PC's slot and never throws.</summary>
    Task RenewIfDueAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Verifies the saved licence with the server even if the token is younger than a day, refreshing or invalidating
    /// revoked licences without taking another slot. Returns null when there is no usable local licence.
    /// </summary>
    Task<BluActivationResult?> VerifyWithServerAsync(CancellationToken cancellationToken = default);
}
