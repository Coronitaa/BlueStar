using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using BlueStar.App.Services;
using BlueStar.App.ViewModels;
using BlueStar.Core.Interfaces;
using BlueStar.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.App.Tests;

[Collection("Accent")]
public sealed class BluCardViewModelTests : IDisposable
{
    private const string Code = "BLU-0000-0000-0000-0000";
    private readonly Mock<IBluMembership> _membership = new();
    private readonly Mock<IBluActivation> _activation = new();
    private readonly Mock<ILocalizationService> _localization = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"blucard_test_{Guid.NewGuid():N}.json");
    private readonly AppSettingsService _settings;

    public BluCardViewModelTests()
    {
        _localization.Setup(l => l.GetString(It.IsAny<string>(), It.IsAny<string>())).Returns<string, string>((key, _) => key);
        Current(BluMembershipState.None);
        _settings = new AppSettingsService(NullLogger<AppSettingsService>.Instance, _path);
    }

    public void Dispose() => File.Delete(_path);

    private void Current(BluMembershipState state, DateTimeOffset? until = null, bool slotLost = false)
        => _membership.Setup(m => m.GetCurrent()).Returns(new BluMembershipInfo(state, until) { SlotLost = slotLost });

    private void Answer(BluActivationResult result)
        => _activation.Setup(a => a.ActivateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(result);

    private BluCardViewModel Card() => new(_membership.Object, _activation.Object, _localization.Object,
        new AccentService(_membership.Object, _settings));

    private static AccentSwatch Swatch(BluCardViewModel card, string id) => card.Swatches.Single(s => s.Preset.Id == id);

    [Fact]
    public void NonMember_SeesEverySwatchLockedOnBlue()
    {
        var card = Card();

        card.IsExpanded = true;

        card.IsMember.Should().BeFalse();
        card.RestartNeeded.Should().BeFalse();
        card.Swatches.Select(s => s.Preset).Should().Equal(AccentService.Presets);
        card.Swatches.Select(s => s.Name).Should().OnlyHaveUniqueItems().And.OnlyContain(n => n.StartsWith("String_BluAccent"));
        card.Swatches.Where(s => s.IsSelected).Select(s => s.Preset.Id).Should().Equal("blue");
    }

    [Fact]
    public void NonMember_CannotChoose()
    {
        var card = Card();
        card.IsExpanded = true;

        Swatch(card, "violet").IsSelected = true;

        _settings.AccentId.Should().BeNull();
        card.Swatches.Where(s => s.IsSelected).Select(s => s.Preset.Id).Should().Equal("blue");
    }

    [Fact]
    public void Member_ChoosingSavesAndAsksForARestart()
    {
        Current(BluMembershipState.Active);
        var card = Card();
        card.IsExpanded = true;
        card.IsMember.Should().BeTrue();

        Swatch(card, "violet").IsSelected = true;

        _settings.AccentId.Should().Be("violet");
        card.Swatches.Where(s => s.IsSelected).Select(s => s.Preset.Id).Should().Equal("violet");
        card.RestartNeeded.Should().BeTrue();

        Swatch(card, "blue").IsSelected = true;

        _settings.AccentId.Should().Be("blue");
        card.RestartNeeded.Should().BeFalse(); // already what is on screen
    }

    [Fact]
    public async Task Expired_ShowsBlueAndKeepsTheChoice()
    {
        await _settings.SetAccentAsync("violet");
        Current(BluMembershipState.Expired);
        var card = Card();

        card.IsExpanded = true;

        card.IsMember.Should().BeFalse();
        card.Swatches.Where(s => s.IsSelected).Select(s => s.Preset.Id).Should().Equal("blue");
        _settings.AccentId.Should().Be("violet");
    }

    [Fact]
    public async Task Activate_Success_UnlocksAndAsksForARestartForTheSavedChoice()
    {
        await _settings.SetAccentAsync("violet");
        Answer(BluActivationResult.Success);
        var card = Card();
        card.IsExpanded = true;
        card.CodeInput = Code;
        Current(BluMembershipState.Active);

        await card.ActivateCommand.ExecuteAsync(null);

        card.IsMember.Should().BeTrue();
        card.RestartNeeded.Should().BeTrue();
        card.Swatches.Where(s => s.IsSelected).Select(s => s.Preset.Id).Should().Equal("violet");
    }

    [Fact]
    public void Collapsed_ReadsNothingUntilExpanded()
    {
        var card = Card();
        _membership.Verify(m => m.GetCurrent(), Times.Never);

        card.IsExpanded = true;

        card.StatusText.Should().Be("String_BluStatusNone");
        card.MemberUntilText.Should().BeNull();
    }

    [Theory]
    [InlineData(BluMembershipState.Active, false, "String_BluStatusActive")]
    [InlineData(BluMembershipState.Expired, false, "String_BluStatusExpired")]
    [InlineData(BluMembershipState.WrongDevice, false, "String_BluStatusWrongDevice")]
    [InlineData(BluMembershipState.Invalid, false, "String_BluStatusInvalid")]
    [InlineData(BluMembershipState.ClockWrong, false, "String_BluStatusClockWrong")]
    [InlineData(BluMembershipState.Expired, true, "String_BluErrorSlotLost")]
    [InlineData(BluMembershipState.Active, true, "String_BluErrorSlotLost")]
    public void Refresh_ShowsTheState(BluMembershipState state, bool slotLost, string expected)
    {
        Current(state, slotLost: slotLost);
        var card = Card();

        card.Refresh();

        card.StatusText.Should().Be(expected);
    }

    [Fact]
    public void Refresh_ShowsTheMembershipEndDate()
    {
        var until = new DateTimeOffset(2030, 5, 17, 12, 0, 0, TimeSpan.Zero);
        _localization.Setup(l => l.GetString("String_BluMemberUntil", It.IsAny<string>())).Returns("Until {0}");
        Current(BluMembershipState.Active, until);
        var card = Card();

        card.Refresh();

        card.MemberUntilText.Should().Be("Until 2030-05-17");
    }

    [Fact]
    public void Activate_NeedsSomethingTyped()
    {
        var card = Card();
        card.ActivateCommand.CanExecute(null).Should().BeFalse();

        card.CodeInput = "  ";
        card.ActivateCommand.CanExecute(null).Should().BeFalse();

        card.CodeInput = Code;
        card.ActivateCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task Activate_IsBusyWhileRunning()
    {
        var pending = new TaskCompletionSource<BluActivationResult>();
        _activation.Setup(a => a.ActivateAsync(Code, It.IsAny<CancellationToken>())).Returns(pending.Task);
        var card = Card();
        card.CodeInput = Code;

        var running = card.ActivateCommand.ExecuteAsync(null);

        card.IsBusy.Should().BeTrue();
        card.ActivateCommand.CanExecute(null).Should().BeFalse();

        pending.SetResult(BluActivationResult.Offline);
        await running;

        card.IsBusy.Should().BeFalse();
        card.ActivateCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task Activate_Success_ForgetsTheCodeAndRefreshes()
    {
        Answer(BluActivationResult.Success);
        var card = Card();
        card.CodeInput = Code;
        Current(BluMembershipState.Active);

        await card.ActivateCommand.ExecuteAsync(null);

        card.CodeInput.Should().BeEmpty();
        card.Message.Should().Be("String_BluActivated");
        card.IsError.Should().BeFalse();
        card.StatusText.Should().Be("String_BluStatusActive");
    }

    [Fact]
    public async Task Activate_Failure_KeepsTheCodeAndExplains()
    {
        var messages = new System.Collections.Generic.List<string>();
        foreach (var result in Enum.GetValues<BluActivationResult>().Where(r => r != BluActivationResult.Success))
        {
            Answer(result);
            var card = Card();
            card.CodeInput = Code;

            await card.ActivateCommand.ExecuteAsync(null);

            card.CodeInput.Should().Be(Code);
            card.IsError.Should().BeTrue();
            card.Message.Should().StartWith("String_BluError");
            messages.Add(card.Message!);
        }

        messages.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Activate_Throwing_ShowsAGenericError()
    {
        _activation.Setup(a => a.ActivateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException(Code));
        var card = Card();
        card.CodeInput = Code;

        await card.ActivateCommand.ExecuteAsync(null);

        card.Message.Should().Be("String_BluErrorServer");
        card.IsBusy.Should().BeFalse();
    }

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    public void SettingsView_Card_LoadsCollapsedWithEveryString(string language)
    {
        StaTestHelper.Run(() =>
        {
            var strings = new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/BlueStar;component/Themes/Strings.{language}.xaml", UriKind.Absolute)
            };
            string[] keys =
            [
                "String_BluTitle", "String_BluDesc", "String_BluStatusNone", "String_BluStatusActive", "String_BluStatusExpired",
                "String_BluStatusWrongDevice", "String_BluStatusInvalid", "String_BluStatusClockWrong", "String_BluMemberUntil",
                "String_BluCodeLabel", "String_BluActivateBtn", "String_BluActivating", "String_BluSlotNote", "String_BluActivated",
                "String_BluErrorBadCode", "String_BluErrorUnknown", "String_BluErrorSlotLost", "String_BluErrorExpired",
                "String_BluErrorRevoked", "String_BluErrorOffline", "String_BluErrorServer", "String_BluErrorSave", "String_BluErrorClock",
                "String_BluBadge", "String_BluThanks", "String_BluAccentTitle", "String_BluAccentLocked", "String_BluAccentRestart",
                .. AccentService.Presets.Select(p => p.NameKey)
            ];
            keys.Where(k => !strings.Contains(k)).Should().BeEmpty();

            var view = new BlueStar.App.Views.SettingsView();
            var card = (Expander)view.FindName("BluCard");
            card.IsExpanded.Should().BeFalse();
            var panel = (Panel)card.Parent;
            panel.Children[^1].Should().BeSameAs(card);
        });
    }
}
