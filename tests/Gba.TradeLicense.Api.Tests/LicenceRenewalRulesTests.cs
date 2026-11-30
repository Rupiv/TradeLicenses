using Gba.TradeLicense.Api.Services;
using Xunit;

namespace Gba.TradeLicense.Api.Tests;

public class LicenceRenewalRulesTests
{
    private static DateTime D(int y, int m, int d) => new(y, m, d);

    [Theory]
    [InlineData(2026, 4, 1, 2026)]   // first day of FY 2026-27
    [InlineData(2027, 3, 31, 2026)]  // last day of FY 2026-27
    [InlineData(2026, 3, 31, 2025)]
    [InlineData(2026, 11, 28, 2026)]
    public void FinancialYearStart_IsAprilToMarch(int y, int m, int d, int expected) =>
        Assert.Equal(expected, LicenceRenewalRules.FinancialYearStart(D(y, m, d)));

    [Fact]
    public void FinancialYearLabelAndEnd()
    {
        Assert.Equal("2026-2027", LicenceRenewalRules.FinancialYearLabel(D(2026, 11, 28)));
        Assert.Equal(D(2027, 3, 31), LicenceRenewalRules.FinancialYearEnd(D(2026, 11, 28)));
        Assert.Equal(D(2026, 3, 31), LicenceRenewalRules.FinancialYearEnd(D(2026, 1, 15)));
    }

    // Same results the certificate printed before the rule was shared.
    [Theory]
    [InlineData(2025, 6, 10, 1, 2026, 3, 31)]
    [InlineData(2025, 6, 10, 3, 2028, 3, 31)]
    [InlineData(2026, 2, 1, 1, 2026, 3, 31)]   // Feb belongs to FY 2025-26
    public void ValidUpto_FromLicenceDate(int y, int m, int d, int years, int ey, int em, int ed) =>
        Assert.Equal(D(ey, em, ed), LicenceRenewalRules.ValidUpto(D(y, m, d), null, years, D(2030, 1, 1)));

    [Fact]
    public void ValidUpto_FallsBackToReceiptThenToday_AndTreatsMissingYearsAsOne()
    {
        Assert.Equal(D(2026, 3, 31), LicenceRenewalRules.ValidUpto(null, D(2025, 9, 1), null, D(2030, 1, 1)));
        Assert.Equal(D(2027, 3, 31), LicenceRenewalRules.ValidUpto(null, null, 0, D(2026, 11, 28)));
    }

    [Theory]
    [InlineData(2027, 3, 31, true)]    // expires at the end of this FY
    [InlineData(2026, 3, 31, true)]    // already expired
    [InlineData(2020, 3, 31, true)]    // expired years ago
    [InlineData(2028, 3, 31, false)]   // valid past this FY: early renewal refused
    public void IsDueForRenewal(int y, int m, int d, bool expected) =>
        Assert.Equal(expected, LicenceRenewalRules.IsDueForRenewal(D(y, m, d), D(2026, 11, 28)));

    [Fact]
    public void IsExpired_ComparesDatesOnly()
    {
        Assert.False(LicenceRenewalRules.IsExpired(D(2026, 11, 28), new DateTime(2026, 11, 28, 23, 0, 0)));
        Assert.True(LicenceRenewalRules.IsExpired(D(2026, 11, 27), D(2026, 11, 28)));
    }

    [Theory]
    [InlineData(2027, 3, 31, 1)]  // expiring this FY: renew for next FY
    [InlineData(2026, 3, 31, 1)]  // expired at the end of last FY: renewing this FY
    [InlineData(2024, 3, 31, 3)]  // lapsed: FY 24-25, 25-26 and current 26-27
    public void MinimumYears_CoversUpToTheCurrentFinancialYear(int y, int m, int d, int expected) =>
        Assert.Equal(expected, LicenceRenewalRules.MinimumYears(D(y, m, d), D(2026, 11, 28)));

    [Fact]
    public void RenewedPeriodIsContiguous()
    {
        var validUpto = D(2027, 3, 31);
        Assert.Equal(D(2027, 4, 1), LicenceRenewalRules.RenewalFrom(validUpto));
        Assert.Equal(D(2028, 3, 31), LicenceRenewalRules.RenewalTo(validUpto, 1));
        Assert.Equal(D(2029, 3, 31), LicenceRenewalRules.RenewalTo(validUpto, 2));

        // lapsed licence renewed for the minimum years ends at the current FY end
        var lapsed = D(2024, 3, 31);
        Assert.Equal(D(2027, 3, 31), LicenceRenewalRules.RenewalTo(lapsed, LicenceRenewalRules.MinimumYears(lapsed, D(2026, 11, 28))));
    }

    [Fact]
    public void Fee_IsThePerYearPayableTimesYears()
    {
        var perYear = LicenceFeeCalculator.Payable(new[] { 1200m, 800m }, 3m, 5m); // 3000
        Assert.Equal(3000m, LicenceRenewalRules.Fee(perYear, 1));
        Assert.Equal(9000m, LicenceRenewalRules.Fee(perYear, 3));
    }

    [Fact]
    public void ProvisionalLicence_Is90DaysFromPayment()
    {
        Assert.Equal(D(2027, 2, 26), LicenceRenewalRules.ProvisionalValidUntil(new DateTime(2026, 11, 28, 18, 30, 0)));
    }

    [Fact]
    public void ValidateYears()
    {
        var today = D(2026, 11, 28);
        Assert.Null(LicenceRenewalRules.ValidateYears(1, D(2027, 3, 31), today));
        Assert.Equal("Select at least 1 year.", LicenceRenewalRules.ValidateYears(0, D(2027, 3, 31), today));
        var lapsed = LicenceRenewalRules.ValidateYears(2, D(2024, 3, 31), today);
        Assert.NotNull(lapsed);
        Assert.Contains("at least 3 years", lapsed);
        Assert.Null(LicenceRenewalRules.ValidateYears(3, D(2024, 3, 31), today));
    }

    [Fact]
    public void Validity_ActiveDueExpired()
    {
        var today = D(2026, 11, 30);
        Assert.Equal(LicenceValidity.Active, LicenceRenewalRules.Validity(D(2028, 3, 31), today));
        Assert.Equal(LicenceValidity.DueForRenewal, LicenceRenewalRules.Validity(D(2027, 3, 31), today));
        Assert.Equal(LicenceValidity.Expired, LicenceRenewalRules.Validity(D(2026, 3, 31), today));
    }

    [Fact]
    public void Stage_FollowsDraftPaymentSubmissionAndDecision()
    {
        var today = D(2026, 11, 30);
        Assert.Equal(RenewalStage.None, LicenceRenewalRules.Stage(false, null, null, today));          // draft deleted = cancelled
        Assert.Equal(RenewalStage.Draft, LicenceRenewalRules.Stage(true, null, null, today));
        Assert.Equal(RenewalStage.PaymentCompleted, LicenceRenewalRules.Stage(true, D(2026, 11, 29), null, today));
        Assert.Equal(RenewalStage.Provisional, LicenceRenewalRules.Stage(true, D(2026, 11, 1), 2, today));
        // provisional ends 90 days after payment; officers still verifying
        Assert.Equal(RenewalStage.Provisional, LicenceRenewalRules.Stage(true, D(2026, 9, 1), 2, D(2026, 11, 30)));
        Assert.Equal(RenewalStage.UnderVerification, LicenceRenewalRules.Stage(true, D(2026, 9, 1), 2, D(2026, 12, 1)));
        Assert.Equal(RenewalStage.Approved, LicenceRenewalRules.Stage(true, D(2026, 11, 1), LicenceRenewalRules.StatusApproved, today));
        Assert.Equal(RenewalStage.Rejected, LicenceRenewalRules.Stage(true, D(2026, 11, 1), LicenceRenewalRules.StatusRejected, today));
    }

    [Theory]
    [InlineData(RenewalStage.Draft, true)]
    [InlineData(RenewalStage.PaymentCompleted, true)]
    [InlineData(RenewalStage.Provisional, true)]
    [InlineData(RenewalStage.UnderVerification, true)]
    [InlineData(RenewalStage.None, false)]
    [InlineData(RenewalStage.Rejected, false)]   // a rejected renewal may be applied for again
    [InlineData(RenewalStage.Approved, false)]
    public void InProgress_BlocksASecondRenewal(RenewalStage stage, bool inProgress) =>
        Assert.Equal(inProgress, LicenceRenewalRules.IsInProgress(stage));

    [Fact]
    public void CannotStartReason_OneRenewalAtATimeAndOnlyWhenDue()
    {
        var today = D(2026, 11, 30);
        Assert.Null(LicenceRenewalRules.CannotStartReason(D(2027, 3, 31), today, RenewalStage.None));
        Assert.Null(LicenceRenewalRules.CannotStartReason(D(2025, 3, 31), today, RenewalStage.Rejected)); // expired, retry allowed
        Assert.Contains("already in progress", LicenceRenewalRules.CannotStartReason(D(2027, 3, 31), today, RenewalStage.Provisional));
        Assert.Contains("already been renewed", LicenceRenewalRules.CannotStartReason(D(2027, 3, 31), today, RenewalStage.Approved));
        var notDue = LicenceRenewalRules.CannotStartReason(D(2028, 3, 31), today, RenewalStage.None);
        Assert.Contains("01 Apr 2027", notDue);
    }

    [Fact]
    public void Fee_ForOneYearIsTheNewLicenceFee()
    {
        var perYear = LicenceFeeCalculator.Payable(new[] { 1200m, 300m }, 2m, 0m); // 1500 + 200 + 500
        Assert.Equal(2200m, perYear);
        Assert.Equal(perYear, LicenceRenewalRules.Fee(perYear, 1));
        Assert.Equal(6600m, LicenceRenewalRules.Fee(perYear, 3));
    }
}
