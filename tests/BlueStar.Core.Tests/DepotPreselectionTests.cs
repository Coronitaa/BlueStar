using System.Runtime.InteropServices;
using BlueStar.Core.Helpers;
using BlueStar.Core.Models;
using FluentAssertions;
using Xunit;

namespace BlueStar.Core.Tests;

public class DepotPreselectionTests
{
    [Fact]
    public void GetBasePreselectedDepotIds_PicksBaseWindowsAndSharedOnly_InStableOrder()
    {
        // Arrange: DLC depot listed first and flagged recommended-looking, to catch order/DLC bugs.
        var dlcDepot = new DepotInfo { DepotId = 100, Name = "DLC Content", Platform = "Windows" };
        var baseLinux = new DepotInfo { DepotId = 20, Name = "Game Linux", Platform = "Linux" };
        var baseWin = new DepotInfo { DepotId = 30, Name = "Game Win64", Platform = "Windows" };
        var shared = new DepotInfo { DepotId = 10, Name = "Redist", Platform = "Universal", IsSharedDepot = true };
        var dlc = new DlcInfo { AppId = 5, Name = "DLC", Depots = [dlcDepot] };

        // Act
        var ids = DepotArchitectureHelper.GetBasePreselectedDepotIds(
            [dlcDepot, baseLinux, baseWin, shared], [dlc], null, Architecture.X64);

        // Assert
        ids.Should().Equal(10u, 30u);
    }
}
