using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Gba.TradeLicense.Domain.Entities
{
    public class ApprovedLicenceCertificateDto
    {
        public long LicenceApplicationID { get; set; }
        public string ApplicationNumber { get; set; }
        public string FinancialYear { get; set; }

        public string LicenceNumber { get; set; }
        public string ApplicantName { get; set; }
        public string TradeName { get; set; }
        public string TradeAddress { get; set; }

        public string TradeMajorName { get; set; }
        public string TradeMinorName { get; set; }
        public string TradeSubName { get; set; }

        public DateTime? LicenceFromDate { get; set; }
        public DateTime? LicenceToDate { get; set; }

        public string ReceiptNumber { get; set; }
        public DateTime? ReceiptDate { get; set; }
        public decimal TradeFee { get; set; }
        public int? WardID { get; set; }
        public string WardName { get; set; }
        public string ApplicationStatus { get; set; }

        // GBA: set only when the licence's corporation/ward was confirmed (new application or renewal)
        public string? CorporationName { get; set; }
        public string? CorporationNativeName { get; set; }
        public string? GbaWardName { get; set; }

        // Online (portal) applications only: validity end, amount actually paid and payment mode
        public DateTime? LicenceIssuedOn { get; set; }
        public DateTime? ValidUpto { get; set; }
        public decimal? AmountPaid { get; set; }
        public string? PaymentMode { get; set; }
    }
    public class ApproverDashboardDto
    {
        public int TotalApplied { get; set; }
        public int TotalObjection { get; set; }
        public int TotalRejected { get; set; }
        public int GrandTotal { get; set; }
    }

}
