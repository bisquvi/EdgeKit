using EdgeKit.Core;

namespace EdgeKit.Module.Calculation.Services;

public enum UnitCategory
{
    Currency,
    Weight,
    Length,
    Temperature,
    Volume,
    Area,
    Speed,
    Data
}

public sealed record UnitItem(string Id, string Symbol, string NameTr, string NameEn, double FactorToBase)
{
    public string GetDisplayLabel() =>
        Loc.CurrentLanguage == AppLanguage.English
            ? $"{Symbol} - {NameEn}"
            : $"{Symbol} - {NameTr}";
}

public static class UnitConverterService
{
    public static IReadOnlyList<(UnitCategory Category, string LabelTr, string LabelEn)> Categories { get; } =
    [
        (UnitCategory.Currency, "Para Birimi", "Currency"),
        (UnitCategory.Weight, "Ağırlık (kg, lb...)", "Weight (kg, lb...)"),
        (UnitCategory.Length, "Uzunluk (cm, in, km, mi...)", "Length (cm, in, km, mi...)"),
        (UnitCategory.Temperature, "Sıcaklık (°C, °F, K)", "Temperature (°C, °F, K)"),
        (UnitCategory.Volume, "Hacim (L, mL, gal...)", "Volume (L, mL, gal...)"),
        (UnitCategory.Area, "Alan (m², ft², ha...)", "Area (m², ft², ha...)"),
        (UnitCategory.Speed, "Hız (km/h, mph, m/s)", "Speed (km/h, mph, m/s)"),
        (UnitCategory.Data, "Veri (KB, MB, GB, TB)", "Data (KB, MB, GB, TB)")
    ];

    public static IReadOnlyList<UnitItem> GetUnits(UnitCategory category) => category switch
    {
        UnitCategory.Currency =>
        [
            new("TRY", "TRY", "Türk Lirası", "Turkish Lira", 1),
            new("USD", "USD", "ABD Doları", "US Dollar", 1),
            new("EUR", "EUR", "Euro", "Euro", 1),
            new("GBP", "GBP", "İngiliz Sterlini", "British Pound", 1),
            new("CHF", "CHF", "İsviçre Frangı", "Swiss Franc", 1),
            new("JPY", "JPY", "Japon Yeni", "Japanese Yen", 1),
            new("CAD", "CAD", "Kanada Doları", "Canadian Dollar", 1),
            new("AUD", "AUD", "Avustralya Doları", "Australian Dollar", 1),
            new("CNY", "CNY", "Çin Yuanı", "Chinese Yuan", 1),
            new("SAR", "SAR", "Suudi Riyali", "Saudi Riyal", 1),
            new("AED", "AED", "BAE Dirhemi", "UAE Dirham", 1),
            new("RUB", "RUB", "Rus Rublesi", "Russian Ruble", 1)
        ],
        // Base: Kilogram (kg)
        UnitCategory.Weight =>
        [
            new("kg", "kg", "Kilogram", "Kilogram", 1.0),
            new("lb", "lb", "Pound (Libre)", "Pound", 0.45359237),
            new("g", "g", "Gram", "Gram", 0.001),
            new("mg", "mg", "Miligram", "Milligram", 1e-6),
            new("oz", "oz", "Ons", "Ounce", 0.028349523125),
            new("t", "t", "Metrik Ton", "Metric Ton", 1000.0)
        ],
        // Base: Meter (m)
        UnitCategory.Length =>
        [
            new("cm", "cm", "Santimetre", "Centimeter", 0.01),
            new("in", "in", "İnç", "Inch", 0.0254),
            new("m", "m", "Metre", "Meter", 1.0),
            new("km", "km", "Kilometre", "Kilometer", 1000.0),
            new("mi", "mi", "Mil", "Mile", 1609.344),
            new("mm", "mm", "Milimetre", "Millimeter", 0.001),
            new("ft", "ft", "Fit", "Foot", 0.3048),
            new("yd", "yd", "Yarda", "Yard", 0.9144)
        ],
        UnitCategory.Temperature =>
        [
            new("C", "°C", "Santigrat", "Celsius", 1),
            new("F", "°F", "Fahrenhayt", "Fahrenheit", 1),
            new("K", "K", "Kelvin", "Kelvin", 1)
        ],
        // Base: Liter (L)
        UnitCategory.Volume =>
        [
            new("L", "L", "Litre", "Liter", 1.0),
            new("mL", "mL", "Mililitre", "Milliliter", 0.001),
            new("m3", "m³", "Metreküp", "Cubic Meter", 1000.0),
            new("gal", "gal", "Galon (US)", "Gallon (US)", 3.785411784),
            new("floz", "fl oz", "Sıvı Ons (US)", "Fluid Ounce (US)", 0.0295735295625),
            new("cup", "cup", "Su Bardağı (US)", "Cup (US)", 0.2365882365)
        ],
        // Base: Square Meter (m²)
        UnitCategory.Area =>
        [
            new("m2", "m²", "Metrekare", "Square Meter", 1.0),
            new("cm2", "cm²", "Santimetrekare", "Square Centimeter", 0.0001),
            new("km2", "km²", "Kilometrekare", "Square Kilometer", 1_000_000.0),
            new("ha", "ha", "Hektar", "Hectare", 10_000.0),
            new("ft2", "ft²", "Fitkare", "Square Foot", 0.09290304),
            new("acre", "acre", "Akre", "Acre", 4046.8564224)
        ],
        // Base: m/s
        UnitCategory.Speed =>
        [
            new("kmh", "km/h", "Kilometre/Saat", "Kilometers/Hour", 1.0 / 3.6),
            new("mph", "mph", "Mil/Saat", "Miles/Hour", 0.44704),
            new("ms", "m/s", "Metre/Saniye", "Meters/Second", 1.0),
            new("kn", "kn", "Deniz Mili (Knot)", "Knot", 0.514444444)
        ],
        // Base: Megabyte (MB, binary 1024)
        UnitCategory.Data =>
        [
            new("MB", "MB", "Megabayt", "Megabyte", 1.0),
            new("GB", "GB", "Gigabayt", "Gigabyte", 1024.0),
            new("KB", "KB", "Kilobayt", "Kilobyte", 1.0 / 1024.0),
            new("B", "B", "Bayt", "Byte", 1.0 / (1024.0 * 1024.0)),
            new("TB", "TB", "Terabayt", "Terabyte", 1024.0 * 1024.0)
        ],
        _ => []
    };

    public static double Convert(
        UnitCategory category,
        double value,
        UnitItem from,
        UnitItem to,
        CurrencyRateService currencyService)
    {
        if (from.Id == to.Id) return value;

        if (category == UnitCategory.Currency)
        {
            return currencyService.Convert(value, from.Id, to.Id);
        }

        if (category == UnitCategory.Temperature)
        {
            var celsius = from.Id switch
            {
                "F" => (value - 32.0) * 5.0 / 9.0,
                "K" => value - 273.15,
                _ => value
            };

            return to.Id switch
            {
                "F" => celsius * 9.0 / 5.0 + 32.0,
                "K" => celsius + 273.15,
                _ => celsius
            };
        }

        var inBase = value * from.FactorToBase;
        return inBase / to.FactorToBase;
    }
}
