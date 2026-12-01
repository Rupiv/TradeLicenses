namespace Gba.TradeLicense.Api.Services
{
    /// <summary>
    /// Licence validity and renewal rules. Pure functions (no database) so every rule is unit-tested.
    ///
    /// Rules decided by the business (2026-11-28):
    ///   - Validity: 31 March of (financial year of the licence start + years applied). Same rule the
    ///     certificate already printed (LicenceCertificateController).
    ///   - Eligible: the licence's validity ends on or before 31 March of the current financial year,
    ///     including licences that have already expired. One renewal in progress per licence (checked
    ///     against the database by the caller).
    ///   - Fee: the new-licence formula (LicenceFeeCalculator.Payable) for each year renewed.
    ///   - Payment issues a provisional licence valid for 90 days; final approval extends validity.
    ///
    /// Derived (to confirm with the business): a renewal is contiguous - it starts the day after the
    /// current validity ends and must reach at least the end of the current financial year, so a
    /// licence that lapsed in earlier years is renewed for the missed years too.
    /// No maximum number of years is enforced: none was specified by the business.
    /// </summary>
    public static class LicenceRenewalRules
    {
        /// <summary>Days a provisional licence is valid from the date the renewal payment succeeded.</summary>
        public const int ProvisionalValidityDays = 90;

        /// <summary>Start year of the April-March financial year containing <paramref name="date"/>.</summary>
        public static int FinancialYearStart(DateTime date) => date.Month >= 4 ? date.Year : date.Year - 1;

        /// <summary>"2026-2027" for a date between 1 April 2026 and 31 March 2027.</summary>
        public static string FinancialYearLabel(DateTime date)
        {
            var start = FinancialYearStart(date);
            return $"{start}-{start + 1}";
        }

        /// <summary>31 March that ends the financial year containing <paramref name="date"/>.</summary>
        public static DateTime FinancialYearEnd(DateTime date) => new(FinancialYearStart(date) + 1, 3, 31);

        /// <summary>
        /// Validity end of a licence: 31 March of (financial year of the start + years applied).
        /// Start is the licence from-date, else the receipt date, else <paramref name="today"/>.
        /// </summary>
        public static DateTime ValidUpto(DateTime? licenceFromDate, DateTime? receiptDate, int? noOfYearsApplied, DateTime today)
        {
            var start = licenceFromDate ?? receiptDate ?? today;
            var years = Math.Max(1, noOfYearsApplied ?? 1);
            return new DateTime(FinancialYearStart(start) + years, 3, 31);
        }

        /// <summary>True when the licence may be renewed now (ignores "renewal already in progress").</summary>
        public static bool IsDueForRenewal(DateTime validUpto, DateTime today) =>
            validUpto.Date <= FinancialYearEnd(today);

        public static bool IsExpired(DateTime validUpto, DateTime today) => validUpto.Date < today.Date;

        /// <summary>
        /// Fewest years a renewal must cover so the licence is valid again at least until the end of the
        /// current financial year (1 for a licence expiring this year; more if it lapsed in earlier years).
        /// </summary>
        public static int MinimumYears(DateTime validUpto, DateTime today)
        {
            var renewalStartFy = FinancialYearStart(validUpto.Date.AddDays(1));
            return Math.Max(1, FinancialYearStart(today) - renewalStartFy + 1);
        }

        /// <summary>First day of the renewed period: the day after the current validity ends.</summary>
        public static DateTime RenewalFrom(DateTime validUpto) => validUpto.Date.AddDays(1);

        /// <summary>Last day of the renewed period for <paramref name="years"/> years.</summary>
        public static DateTime RenewalTo(DateTime validUpto, int years) =>
            new(FinancialYearStart(RenewalFrom(validUpto)) + years, 3, 31);

        /// <summary>Renewal fee: the per-year payable of the licence's trades x years renewed.</summary>
        public static decimal Fee(decimal perYearPayable, int years) => decimal.Round(perYearPayable * years, 2);

        /// <summary>Last day the provisional licence is valid (payment date + 90 days).</summary>
        public static DateTime ProvisionalValidUntil(DateTime paymentDate) => paymentDate.Date.AddDays(ProvisionalValidityDays);

        /// <summary>Licence application status ids (Master_LicenceProcess) used by the renewal rules.</summary>
        public const int StatusDraft = 1;
        public const int StatusApproved = 3;
        public const int StatusRejected = 4;

        /// <summary>Marks a renewal draft in Licence_Application_Temp.licenseType.</summary>
        public const string LicenseTypeRenewal = "RENEWAL";

        /// <summary>Validity of a licence on <paramref name="today"/>.</summary>
        public static LicenceValidity Validity(DateTime validUpto, DateTime today) =>
            IsExpired(validUpto, today) ? LicenceValidity.Expired
            : IsDueForRenewal(validUpto, today) ? LicenceValidity.DueForRenewal
            : LicenceValidity.Active;

        /// <summary>
        /// Where a renewal stands, from what the database records about it:
        ///   draftExists     - the renewal's Licence_Application_Temp row still exists (deleted = cancelled)
        ///   paidOn          - first gateway-verified payment of the renewal draft (Payment_Audit_Log SUCCESS)
        ///   finalStatusId   - status of the Licence_Application created when the renewal was submitted
        /// Payment issues the 90-day provisional licence; officers then verify; final approval renews.
        /// </summary>
        public static RenewalStage Stage(bool draftExists, DateTime? paidOn, int? finalStatusId, DateTime today)
        {
            if (finalStatusId == StatusApproved) return RenewalStage.Approved;
            if (finalStatusId == StatusRejected) return RenewalStage.Rejected;
            if (paidOn is DateTime paid)
            {
                if (finalStatusId == null) return RenewalStage.PaymentCompleted; // paid, submission not completed yet
                return today.Date <= ProvisionalValidUntil(paid) ? RenewalStage.Provisional : RenewalStage.UnderVerification;
            }
            if (finalStatusId != null) return RenewalStage.UnderVerification;
            return draftExists ? RenewalStage.Draft : RenewalStage.None;
        }

        /// <summary>A renewal in one of these stages blocks starting another one for the same licence.</summary>
        public static bool IsInProgress(RenewalStage stage) =>
            stage is RenewalStage.Draft or RenewalStage.PaymentCompleted or RenewalStage.Provisional or RenewalStage.UnderVerification;

        /// <summary>
        /// Null when the licence may be renewed now; otherwise why not. <paramref name="latestStage"/> is the
        /// stage of the most recent renewal of this licence (None when there is none).
        /// </summary>
        public static string? CannotStartReason(DateTime validUpto, DateTime today, RenewalStage latestStage)
        {
            if (latestStage == RenewalStage.Approved) return "This licence has already been renewed.";
            if (IsInProgress(latestStage)) return "A renewal of this licence is already in progress.";
            if (!IsDueForRenewal(validUpto, today))
                return $"This licence is valid until {validUpto:dd MMM yyyy}. It can be renewed from {FinancialYearEnd(validUpto).AddYears(-1).AddDays(1):dd MMM yyyy}.";
            return null;
        }

        /// <summary>Null when <paramref name="years"/> is acceptable for this licence; otherwise the message.</summary>
        public static string? ValidateYears(int years, DateTime validUpto, DateTime today)
        {
            var minimum = MinimumYears(validUpto, today);
            if (years < minimum)
                return minimum == 1
                    ? "Select at least 1 year."
                    : $"This licence expired on {validUpto:dd MMM yyyy}. Renew for at least {minimum} years so it is valid until {FinancialYearEnd(today):dd MMM yyyy}.";
            return null;
        }
    }

    public enum LicenceValidity { Active, DueForRenewal, Expired }

    public enum RenewalStage { None, Draft, PaymentCompleted, Provisional, UnderVerification, Approved, Rejected }
}
