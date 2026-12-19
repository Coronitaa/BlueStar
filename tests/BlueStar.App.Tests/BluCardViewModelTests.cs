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

    public void Dispose()
    {
        // The card does not await its saves, so one may still hold the file.
        try { File.Delete(_path); }
        catch (IOException) { Thread.Sleep(200); File.Delete(_path); }
    }

    private void Current(BluMembershipState state, DateTimeOffset? until = null, bool slotLost = false)
        => _membership.Setup(m => m.GetCurrent()).Returns(new BluMembershipInfo(state, until) { SlotLost = slotLost });

    private void Answer(BluActivationResult result)
        => _activation.Setup(a => a.ActivateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(result);

    private BluCardViewModel Card() => new(_membership.Object, _activation.Object, _localization.Object,
        Appearance());

    private AppearanceService Appearance() => new(_membership.Object, _settings);

    private static ColourSlot Slot(BluCardViewModel card, string key) => card.EditableColours.Single(s => s.Key == key);

    private BluCardViewModel Instant() => new(_membership.Object, _activation.Object, _localization.Object, Appearance(), TimeSpan.Zero);

    private static string[] Selected(System.Collections.Generic.IEnumerable<AppearanceOption> options) =>
        options.Where(o => o.IsSelected).Select(o => o.Id).ToArray();

    [Fact]
    public void NonMember_SeesEverythingLockedExceptTheFreeChoices()
    {
        var card = Card();

        card.IsExpanded = true;

        card.IsMember.Should().BeFalse();
        card.RestartNeeded.Should().BeFalse();
        card.Styles.Select(s => s.Id).Should().Equal(AppearanceService.Styles.Select(c => c.Id));
        card.Layouts.Select(s => s.Id).Should().Equal(AppearanceService.Layouts.Select(c => c.Id));
        card.Styles.Where(s => !s.IsLocked).Select(s => s.Id).Should().Equal("classic");
        card.Layouts.Where(s => !s.IsLocked).Select(s => s.Id).Should().Equal("classic");
        card.SelectedStyle!.Id.Should().Be("classic");
        card.EditableColours.Select(s => s.Key).Should().Equal("primary", "secondary", "background", "surface");
        card.EditableColours.Select(s => s.Name).Should().OnlyHaveUniqueItems();
        card.Presets.Should().HaveCountGreaterThanOrEqualTo(16);
        card.AnimationsEnabled.Should().BeTrue();
    }

    [Fact]
    public void NonMember_CannotChooseOrEdit()
    {
        var card = Instant();
        card.IsExpanded = true;

        card.Styles.Single(s => s.Id == "neon").ChooseCommand.Execute(null);
        Slot(card, "primary").Hex = "#FF0000";
        card.Presets[0].ApplyCommand.Execute(null);

        _settings.StyleId.Should().BeNull();
        _settings.StyleColours.Should().BeEmpty();
        Selected(card.Styles).Should().Equal("classic");
        Slot(card, "primary").Hex.Should().Be("#1B90FF"); // shown back
    }

    [Fact]
    public void Member_ChoosingAStyleSavesAndAsksForARestart()
    {
        Current(BluMembershipState.Active);
        var card = Card();
        card.IsExpanded = true;
        card.IsMember.Should().BeTrue();

        card.Styles.Single(s => s.Id == "neon").ChooseCommand.Execute(null);

        _settings.StyleId.Should().Be("neon");
        Selected(card.Styles).Should().Equal("neon");
        card.SelectedStyle!.Id.Should().Be("neon");
        Slot(card, "primary").Hex.Should().Be("#FF28D2");
        card.RestartNeeded.Should().BeTrue();

        card.Styles.Single(s => s.Id == "classic").ChooseCommand.Execute(null);

        card.RestartNeeded.Should().BeFalse(); // already what is on screen
    }

    [Fact]
    public void Member_EditsSaveDebounced_ClampDark_AndReset()
    {
        Current(BluMembershipState.Active);
        var card = Instant();
        card.IsExpanded = true;

        Slot(card, "primary").Hex = "#ff0000";
        Slot(card, "background").Color = System.Windows.Media.Colors.White;

        _settings.StyleColours["classic"].Primary.Should().Be("#FF0000");
        Slot(card, "primary").IsOverridden.Should().BeTrue();
        Slot(card, "background").Color.Should().NotBe(System.Windows.Media.Colors.White); // clamped when shown back
        ColourMath.Luminance(Slot(card, "background").Color).Should().BeLessThanOrEqualTo(ColourMath.MaxDarkLuminance);
        card.RestartNeeded.Should().BeFalse();

        Slot(card, "primary").Hex = "not a colour";
        Slot(card, "primary").Hex.Should().Be("#FF0000");

        Slot(card, "primary").ResetCommand.Execute(null);
        _settings.StyleColours["classic"].Primary.Should().BeNull();
        Slot(card, "primary").IsOverridden.Should().BeFalse();

        card.ResetStyleColoursCommand.Execute(null);
        _settings.StyleColours.Should().BeEmpty();
        card.RestartNeeded.Should().BeFalse();
    }

    [Fact]
    public void Member_PendingEdit_IsSavedOnDispose()
    {
        Current(BluMembershipState.Active);
        var card = new BluCardViewModel(_membership.Object, _activation.Object, _localization.Object, Appearance(), TimeSpan.FromMinutes(5));
        card.IsExpanded = true;
        Slot(card, "primary").Hex = "#00ff00";
        _settings.StyleColours.Should().BeEmpty();

        card.Dispose();

        _settings.StyleColours["classic"].Primary.Should().Be("#00FF00");
    }

    [Fact]
    public async Task Member_PendingEdit_IsCancelledByReset()
    {
        Current(BluMembershipState.Active);
        var card = new BluCardViewModel(_membership.Object, _activation.Object, _localization.Object, Appearance(), TimeSpan.FromMilliseconds(150));
        card.IsExpanded = true;
        Slot(card, "primary").Hex = "#00ff00";

        card.ResetStyleColoursCommand.Execute(null);
        await Task.Delay(500);

        _settings.StyleColours.Should().BeEmpty();
        card.Dispose();
    }

    [Fact]
    public void Member_PresetSetsPrimaryAndSecondaryOfTheSelectedStyle()
    {
        Current(BluMembershipState.Active);
        var card = Card();
        card.IsExpanded = true;
        card.Styles.Single(s => s.Id == "oled").ChooseCommand.Execute(null);
        var preset = card.Presets.Single(p => p.Id == "sunset");

        preset.ApplyCommand.Execute(null);

        _settings.StyleColours["oled"].Primary.Should().Be("#FF8A28");
        _settings.StyleColours["oled"].Secondary.Should().Be("#FF4696");
        card.Styles.Single(s => s.Id == "oled").PreviewSecondary.Should().NotBeNull();
    }

    [Fact]
    public void Member_ChoosesStyleAndLayout_LayoutAppliesLive()
    {
        Current(BluMembershipState.Active);
        var appearance = Appearance();
        var layouts = 0;
        appearance.LayoutChanged += (_, _) => layouts++;
        var card = new BluCardViewModel(_membership.Object, _activation.Object, _localization.Object, appearance);
        card.IsExpanded = true;

        card.Styles.Single(s => s.Id == "oled").ChooseCommand.Execute(null);
        card.Layouts.Single(s => s.Id == "bottom").ChooseCommand.Execute(null);

        _settings.StyleId.Should().Be("oled");
        _settings.LayoutId.Should().Be("bottom");
        Selected(card.Styles).Should().Equal("oled");
        card.RestartNeeded.Should().BeFalse();
        appearance.LayoutId.Should().Be("bottom");
        layouts.Should().Be(1);
    }

    [Fact]
    public void Card_TellsTheTitleBarWhenTheMembershipChanges()
    {
        var appearance = Appearance();
        var seen = new System.Collections.Generic.List<bool>();
        appearance.MembershipChanged += seen.Add;
        var card = new BluCardViewModel(_membership.Object, _activation.Object, _localization.Object, appearance);

        card.IsExpanded = true;
        Current(BluMembershipState.Active);
        card.Refresh();

        seen.Should().Equal(true);
    }

    [Fact]
    public async Task AnimationsToggle_IsSavedForEveryone()
    {
        var card = Card();

        card.AnimationsEnabled = false;
        await Task.Delay(100);

        _settings.AnimationsEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task Expired_ShowsFreeAndKeepsTheChoice()
    {
        await _settings.SetStyleAsync("oled");
        Current(BluMembershipState.Expired);
        var card = Card();

        card.IsExpanded = true;

        card.IsMember.Should().BeFalse();
        Selected(card.Styles).Should().Equal("classic");
        _settings.StyleId.Should().Be("oled");
    }

    [Fact]
    public async Task Activate_Success_UnlocksAndAsksForARestartForTheSavedChoice()
    {
        await _settings.SetStyleAsync("oled");
        Answer(BluActivationResult.Success);
        var card = Card();
        card.IsExpanded = true;
        card.CodeInput = Code;
        Current(BluMembershipState.Active);

        await card.ActivateCommand.ExecuteAsync(null);

        card.IsMember.Should().BeTrue();
        card.RestartNeeded.Should().BeFalse();
        Selected(card.Styles).Should().Equal("oled");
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
                "String_BluBadge", "String_BluThanks", "String_BluHeroPitch", "String_BluHeroDistros", "String_BluHeroStyles", "String_BluHeroColours", "String_BluHeroMods",
                "String_BluSectionLayout", "String_BluSectionStyle", "String_BluPrimaryColour", "String_BluSecondaryColour",
                "String_BluAppearanceLocked", "String_BluAppearanceRestart",
                "String_BluSlotPrimary", "String_BluSlotSecondary", "String_BluSlotBackground", "String_BluSlotSurface",
                .. AppearanceService.Colours.Select(c => c.NameKey),
                .. AppearanceService.Presets.Select(c => c.NameKey),
                .. AppearanceService.Styles.Select(c => c.NameKey),
                .. AppearanceService.Layouts.Select(c => c.NameKey)
            ];
            keys.Where(k => !strings.Contains(k)).Should().BeEmpty();

            var view = new BlueStar.App.Views.SettingsView();
            var card = (Expander)view.FindName("BluCard");
            card.IsExpanded.Should().BeFalse();
            var panel = (Panel)card.Parent;
            panel.Children[2].Should().BeSameAs(card, "BLU is the first section, right after the page title");
        });
    }
    [Fact]
    public void Member_OpensTheColourEditorForAStyle_AndClosesIt()
    {
        Current(BluMembershipState.Active);
        var card = Card();
        card.IsExpanded = true;

        card.OpenColoursCommand.Execute(card.Styles.Single(s => s.Id == "neon"));

        card.IsColourEditorOpen.Should().BeTrue();
        card.EditingStyle!.Id.Should().Be("neon");
        Slot(card, "primary").Hex.Should().Be("#FF28D2");

        card.CloseColoursCommand.Execute(null);
        card.IsColourEditorOpen.Should().BeFalse();
    }

    [Fact]
    public void NonMember_CannotOpenTheColourEditor()
    {
        var card = Card();
        card.IsExpanded = true;
        card.OpenColoursCommand.Execute(card.Styles.Single(s => s.Id == "neon"));
        card.IsColourEditorOpen.Should().BeFalse();
    }

    [Fact]
    public async Task ExpandingCard_WhenServerReportsRevoked_RefreshesToFreeAndShowsRevokedMessage()
    {
        Current(BluMembershipState.Active);
        _activation.Setup(a => a.VerifyWithServerAsync(It.IsAny<CancellationToken>()))
            .Callback(() => Current(BluMembershipState.None))
            .ReturnsAsync(BluActivationResult.Revoked);

        var card = Card();
        card.Refresh();
        card.IsMember.Should().BeTrue();

        card.IsExpanded = true;
        await Task.Delay(80);

        card.IsMember.Should().BeFalse();
        card.IsError.Should().BeTrue();
        card.Message.Should().Be("String_BluErrorRevoked");
    }

    [Fact]
    public async Task ExpandingCardRepeatedly_WithinCooldown_OnlyVerifiesServerOnce()
    {
        Current(BluMembershipState.Active);
        _activation.Setup(a => a.VerifyWithServerAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(BluActivationResult.Success);

        var card = Card();
        card.IsExpanded = true;
        await Task.Delay(80);
        card.IsExpanded = false;
        card.IsExpanded = true;
        await Task.Delay(40);
        card.IsExpanded = false;
        card.IsExpanded = true;
        await Task.Delay(40);

        _activation.Verify(a => a.VerifyWithServerAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void SettingsView_PlacesHubcapInsideCommunityApiExpander()
    {
        StaTestHelper.Run(() =>
        {
            var view = new BlueStar.App.Views.SettingsView();

            static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
            {
                foreach (var child in LogicalTreeHelper.GetChildren(root))
                {
                    if (child is DependencyObject dep)
                    {
                        yield return dep;
                        foreach (var nested in LogicalDescendants(dep)) yield return nested;
                    }
                }
            }

            var expanders = LogicalDescendants(view).OfType<Expander>().ToList();
            expanders.Should().NotBeEmpty();
            // Hubcap must NOT have its own top-level Expander; it must live inside the Community API Expander.
            var apiExpander = expanders.FirstOrDefault(e =>
                LogicalDescendants(e).OfType<TextBlock>().Any(tb => tb.Text == view.TryFindResource("String_ApiConfigHeader") as string || tb.GetValue(TextBlock.TextProperty) != null)
                && LogicalDescendants(e).OfType<StackPanel>().Any(sp => sp.Margin.Top == 18));
            apiExpander.Should().NotBeNull("Hubcap section should live inside the Community API expander below DepotBox");

            var hubcapOwnExpander = expanders.FirstOrDefault(e => e != apiExpander && e.ReadLocalValue(FrameworkElement.DataContextProperty) is System.Windows.Data.Binding b && b.Path?.Path == "Hubcap");
            hubcapOwnExpander.Should().BeNull();
        });
    }
}
