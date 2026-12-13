using System.Globalization;

namespace San9.Application.Presentation;

public static class CalendarText
{
    // Message templates and save slots supply their own suffix or field alignment.
    public static string YearNumber(long year) => year.ToString("0;前0;0", CultureInfo.InvariantCulture);
    public static string Year(int year) => YearNumber(year) + "年";
}
