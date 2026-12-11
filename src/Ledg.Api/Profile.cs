namespace Ledg.Api;

/// <summary>The settings a company profile may hold. The screen is drawn from this list.</summary>
public static class Profile
{
    public sealed record Option(string Value, string Label);
    /// <param name="Kind">"choice", "text" or "count".</param>
    public sealed record Setting(string Key, string Group, string Label, string Kind, Option[] Options);

    public const string BusinessTax = "business_tax";

    /// <summary>PLACEHOLDER threshold, from secondary sources; to be confirmed with a CPA (D10).</summary>
    public const decimal VatThreshold = 3_000_000;

    public static readonly Setting[] Settings =
    [
        Choice("legal_form", "Business", "Legal form", ("sole_proprietor", "Sole proprietorship"), ("partnership", "Partnership"),
            ("corporation", "Corporation"), ("opc", "One-person corporation"), ("cooperative", "Cooperative"),
            ("non_stock", "Non-stock non-profit"), ("foreign_branch", "Foreign branch")),
        Text("industry", "Business", "Industry"),
        YesNo("listed", "Business", "Publicly listed"),
        YesNo("public_interest", "Business", "Other public-interest entity"),
        Choice("sec_group", "Business", "SEC reporting group", ("a", "Group A"), ("b", "Group B"), ("c", "Group C"), ("none", "None of these")),

        Choice(BusinessTax, "Tax", "Business tax", ("vat", "VAT"), ("percentage", "Percentage tax"), ("neither", "Neither"),
            ("non_vat", "Not VAT-registered, type not stated")),
        Choice("income_tax", "Tax", "Income tax", ("corporate_regular", "Corporate, regular"), ("corporate_special", "Corporate, exempt or special"),
            ("graduated_itemized", "Individual, graduated with itemised deductions"), ("graduated_osd", "Individual, graduated with optional deduction"),
            ("eight_percent", "Individual, 8 percent")),
        Choice("bir_class", "Tax", "BIR taxpayer class", ("micro", "Micro"), ("small", "Small"), ("medium", "Medium"), ("large", "Large")),
        YesNo("large_taxpayer", "Tax", "Designated Large Taxpayer"),
        YesNo("top_withholding_agent", "Tax", "Top Withholding Agent"),
        YesNo("withholds_compensation", "Tax", "Withholds on compensation"),
        YesNo("withholds_expanded", "Tax", "Withholds expanded tax"),
        YesNo("withholds_final", "Tax", "Withholds final tax"),
        YesNo("withholds_fringe", "Tax", "Withholds fringe benefits tax"),
        Choice("filing_method", "Tax", "Filing method", ("efps", "eFPS"), ("ebirforms", "eBIRForms")),
        Text("rdo", "Tax", "BIR district office"),
        Text("efps_group", "Tax", "eFPS filing group"),

        YesNo("has_employees", "Employer", "Has employees"),
        Count("employee_count", "Employer", "Number of employees"),
        Text("sss_number", "Employer", "SSS employer number"),
        Text("philhealth_number", "Employer", "PhilHealth employer number"),
        Text("pagibig_number", "Employer", "Pag-IBIG employer number"),
        YesNo("sensitive_data_1000", "Employer", "Processes sensitive data of 1,000 or more people"),

        Choice("reporting_framework", "Books and reporting", "Reporting framework", ("full_pfrs", "Full PFRS"), ("pfrs_smes", "PFRS for SMEs"),
            ("pfrs_se", "PFRS for small entities"), ("income_tax_basis", "Income tax basis")),
        Choice("books", "Books and reporting", "Books of accounts", ("manual", "Manual"), ("loose_leaf", "Loose-leaf"), ("computerized", "Computerized")),
        YesNo("einvoicing_software", "Books and reporting", "Uses software that can issue e-invoices"),
        YesNo("sells_online", "Books and reporting", "Sells online"),

        YesNo("peza", "Incentives and activities", "PEZA registered"),
        YesNo("boi", "Incentives and activities", "BOI registered"),
        YesNo("bmbe", "Incentives and activities", "BMBE registered"),
        YesNo("inventory", "Incentives and activities", "Keeps inventory"),
        YesNo("fixed_assets", "Incentives and activities", "Has fixed assets"),
        YesNo("foreign_currency", "Incentives and activities", "Deals in foreign currency"),
    ];

    /// <summary>The value as it is stored, or null when the setting does not allow it.</summary>
    public static string? Accept(string key, string? value)
    {
        var text = (value ?? "").Trim();
        if (Settings.FirstOrDefault(s => s.Key == key) is not { } setting || text.Length is 0 or > 200) return null;
        return setting.Kind switch
        {
            "choice" => setting.Options.Any(o => o.Value == text) ? text : null,
            "count" => int.TryParse(text, System.Globalization.NumberStyles.None, null, out var n) ? n.ToString() : null,
            _ => text,
        };
    }

    private static Setting Choice(string key, string group, string label, params (string Value, string Label)[] options)
        => new(key, group, label, "choice", options.Select(o => new Option(o.Value, o.Label)).ToArray());
    private static Setting YesNo(string key, string group, string label) => Choice(key, group, label, ("yes", "Yes"), ("no", "No"));
    private static Setting Text(string key, string group, string label) => new(key, group, label, "text", []);
    private static Setting Count(string key, string group, string label) => new(key, group, label, "count", []);
}
