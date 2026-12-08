using System.Globalization;

namespace edgeNotes.Models;

public sealed class CalendarReminder
{
    public int Id { get; set; }
    public string Date { get; set; } = string.Empty; // yyyy-MM-dd
    public string Time { get; set; } = "09:00";      // HH:mm
    public string Title { get; set; } = string.Empty;
    public bool IsFired { get; set; }

    public DateTime? GetTriggerDateTime()
    {
        if (!DateTime.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return null;
        if (!TimeSpan.TryParseExact(Time, @"hh\:mm", CultureInfo.InvariantCulture, out var t))
            return null;
        return d.Date.Add(t);
    }
}
