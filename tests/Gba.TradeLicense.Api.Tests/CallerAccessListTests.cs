using System.Security.Claims;
using Gba.TradeLicense.Api.Services;
using Xunit;

namespace Gba.TradeLicense.Api.Tests;

/// <summary>Who may read whose application list (track application, dashboard).</summary>
public class CallerAccessListTests
{
    private static ClaimsPrincipal User(string role, string id) =>
        new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, role), new Claim(ClaimTypes.NameIdentifier, id) }, "test"));

    [Theory]
    [InlineData("TRADE_OWNER", "42", 42, true)]    // own list
    [InlineData("TRADE_OWNER", "42", 43, false)]   // another trader's list
    [InlineData("trader", "42", 43, false)]
    [InlineData("TRADE_OWNER", "42", 0, false)]
    [InlineData("TRADE_OWNER", "42", -1, false)]   // legacy "unlinked" owner id
    [InlineData("ADMIN", "1", 43, true)]           // admin support
    [InlineData("HEALTH_SUPERVISOR", "9", 43, false)] // officers use their jurisdiction queues
    [InlineData("MEDICAL_OFFICER_OF_HEALTH", "9", 9, false)]
    public void MayListApplicationsOf(string role, string callerId, long owner, bool allowed) =>
        Assert.Equal(allowed, CallerAccess.MayListApplicationsOf(User(role, callerId), owner));

    [Fact]
    public void OwnershipFilter_MatchesThePerApplicationRule()
    {
        // The list filter must be the same rule as OwnsApplicationAsync: own loginID, or a legacy
        // (-1) application whose licence mobile equals the caller's.
        Assert.Contains("la.loginID = @ownerId", CallerAccess.OwnedSubmittedWhere);
        Assert.Contains("la.loginID = -1 AND @mobile <> ''", CallerAccess.OwnedSubmittedWhere);
        Assert.Contains("LTRIM(RTRIM(m.mobileNumber)) = @mobile", CallerAccess.OwnedSubmittedWhere);
    }
}
