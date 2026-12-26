using System.Globalization;

namespace Fm.Core;

/// <summary>A currency by its ISO code, with the sign written before the amount (null = the code after it).</summary>
public sealed record Currency(string Code, string Name, string? Sign = null)
{
    /// <summary>"€1,240" or "48,500 RSD"; decimals only when the amount has them.</summary>
    public string Format(decimal amount, CultureInfo? culture = null)
    {
        var text = amount.ToString(amount == decimal.Truncate(amount) ? "N0" : "N2", culture ?? CultureInfo.CurrentCulture);
        return Sign is null ? $"{text} {Code}" : Sign + text;
    }

    public override string ToString() => $"{Code}  {Name}";
}

public static class Currencies
{
    public const string Default = "EUR";

    public static IReadOnlyList<Currency> All { get; } = new Currency[]
    {
        new("EUR", "Euro", "€"), new("RSD", "Serbian dinar"), new("USD", "US dollar", "$"), new("GBP", "British pound", "£"),
        new("CHF", "Swiss franc"), new("BAM", "Bosnian mark"), new("MKD", "Macedonian denar"), new("ALL", "Albanian lek"),
        new("HUF", "Hungarian forint"), new("RON", "Romanian leu"), new("CZK", "Czech koruna"), new("PLN", "Polish zloty"),
        new("SEK", "Swedish krona"), new("NOK", "Norwegian krone"), new("DKK", "Danish krone"), new("TRY", "Turkish lira"),
        new("AED", "UAE dirham"), new("SAR", "Saudi riyal"), new("QAR", "Qatari riyal"),
        new("CAD", "Canadian dollar"), new("AUD", "Australian dollar"),
    };

    /// <summary>The currency with this code; an unknown code (from a newer version) is shown as it is.</summary>
    public static Currency Of(string? code) =>
        string.IsNullOrWhiteSpace(code) ? Of(Default)
        : All.FirstOrDefault(c => c.Code == code) ?? new Currency(code, code);
}

/// <summary>The project's main currency and, only when it is used, a second one.</summary>
public sealed record ProjectCurrencies(string Main, string? Second)
{
    public bool HasSecond => Second is not null;

    /// <summary>The currency of an order: its own one, or the main currency.</summary>
    public string Of(WorkOrder o) => o.Currency ?? Main;

    public string Format(WorkOrder o) => o.Cost is { } c ? Currencies.Of(Of(o)).Format(c) : "";
}
