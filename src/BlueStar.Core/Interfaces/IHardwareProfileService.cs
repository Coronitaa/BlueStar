using BlueStar.Core.Models;

namespace BlueStar.Core.Interfaces;

/// <summary>
/// Detects local PC hardware (CPU, GPU/VRAM, RAM) and compares it offline against Steam <c>pc_requirements</c>.
/// </summary>
public interface IHardwareProfileService
{
    /// <summary>Gets the cached local hardware profile, detecting it on first access.</summary>
    HardwareProfile GetLocalProfile();

    /// <summary>Parses raw Steam <c>pc_requirements</c> HTML/text for minimum and recommended tiers.</summary>
    (ParsedRequirementTier? Minimum, ParsedRequirementTier? Recommended) ParseSteamRequirements(string? minimumHtml, string? recommendedHtml);

    /// <summary>Evaluates how the local machine compares to the given raw Steam requirements.</summary>
    RequirementsEvaluation Evaluate(string? minimumHtml, string? recommendedHtml);
}
