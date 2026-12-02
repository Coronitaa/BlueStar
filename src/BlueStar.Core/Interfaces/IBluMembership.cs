namespace BlueStar.Core.Interfaces;

/// <summary>State of the BLU licence ReFix stored on this PC. Only <see cref="Active"/> unlocks anything.</summary>
public enum BluMembershipState { None, Active, Expired, WrongDevice, Invalid, ClockWrong }

/// <param name="State">Result of the check.</param>
/// <param name="MemberUntil">End of the membership; null unless the licence is genuine and belongs to this PC.</param>
public sealed record BluMembershipInfo(BluMembershipState State, DateTimeOffset? MemberUntil)
{
    public bool IsActive => State == BluMembershipState.Active;

    /// <summary>The server answered that the code's slot went to another PC; the token still works until its own end.</summary>
    public bool SlotLost { get; init; }
}

/// <summary>Read-only, offline view of the BLU membership. Never exposes the activation code or token.</summary>
public interface IBluMembership
{
    /// <summary>Reads and verifies the licence now. Never throws: any error means the free tier.</summary>
    BluMembershipInfo GetCurrent();
}
