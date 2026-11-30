using Gba.TradeLicense.Api.Services;
using Xunit;

namespace Gba.TradeLicense.Api.Tests;

/// <summary>
/// The SMS recipient must come from the right table: draft and submitted ids are separate
/// sequences, so a lookup that could read either could text another applicant.
/// </summary>
public class SmsContactLookupTests
{
    [Fact]
    public void SubmittedIds_ReadOnlyTheSubmittedApplication()
    {
        Assert.Contains("FROM dbo.Licence_Application la", ApplicationSmsNotifier.SubmittedContactSql);
        Assert.DoesNotContain("Licence_Application_Temp", ApplicationSmsNotifier.SubmittedContactSql);
    }

    [Fact]
    public void DraftIds_FollowTheDraftToItsOwnSubmissionOnly()
    {
        var sql = ApplicationSmsNotifier.DraftContactSql;
        Assert.Contains("WHERE t.licenceApplicationID = @id", sql);
        // the submitted application must be the same applicant's, and the draft must have left draft status
        Assert.Contains("la.loginID = t.loginID", sql);
        Assert.Contains("t.licenceApplicationStatusID <> 1", sql);
        // a draft still in progress uses its own draft record
        Assert.Contains("JOIN dbo.Licence_Master_Temp mt ON mt.tradeLicenceID = t.tradeLicenceID", sql);
        Assert.Contains("t.licenceApplicationStatusID = 1", sql);
    }
}
