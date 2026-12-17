using static ManagedWebEngine.Script.IL.DateMath;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>Date (ECMA-262 section 21.4): the constructor, Date.parse/UTC/now and the prototype's getters, setters and formats.</summary>
internal sealed partial class Realm
{
    /// <summary>The time zone of local time: the system's; the unit tests set another.</summary>
    internal TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Local;

    public JsObject DatePrototype { get; private set; } = null!;

    private static double Now() => Math.Floor((DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds);

    private double ThisTime(object thisValue, string method) =>
        thisValue is JsDate date ? date.Time : throw TypeError($"this is not a Date object. (Date.prototype.{method})");

    private object ConstructDate(object[] a, JsFunction newTarget)
    {
        double tv;
        if (a.Length == 0)
        {
            tv = Now();
        }
        else if (a.Length == 1)
        {
            if (a[0] is JsDate other)
            {
                tv = other.Time;
            }
            else
            {
                var v = ToPrimitive(a[0]);
                tv = v is string s ? Parse(TimeZone, s) : ToNumber(v);
            }

            tv = TimeClip(tv);
        }
        else
        {
            tv = TimeClip(Utc(TimeZone, DateFromComponents(a)));
        }

        var prototype = PrototypeFrom(newTarget, DatePrototype);
        return new JsDate(prototype, tv);
    }

    /// <summary>The year, month, date, hours, minutes, seconds and ms arguments of the Date constructor and Date.UTC.</summary>
    private static double DateFromComponents(object[] a)
    {
        var y = ToNumber(a[0]);
        var m = a.Length > 1 ? ToNumber(a[1]) : 0;
        var dt = a.Length > 2 ? ToNumber(a[2]) : 1;
        var h = a.Length > 3 ? ToNumber(a[3]) : 0;
        var min = a.Length > 4 ? ToNumber(a[4]) : 0;
        var s = a.Length > 5 ? ToNumber(a[5]) : 0;
        var milli = a.Length > 6 ? ToNumber(a[6]) : 0;
        return MakeDate(MakeDay(MakeFullYear(y), m, dt), MakeTime(h, min, s, milli));
    }

    private void SetUpDate()
    {
        var p = new JsObject(ObjectPrototype);
        DatePrototype = p;
        var ctor = Constructor("Date", 7, p, (_, _) => ToDateString(TimeZone, Now()), ConstructDate);
        Method(ctor, "now", 0, (_, _) => Now());
        Method(ctor, "parse", 1, (_, a) => Parse(TimeZone, Operations.ToString(A(a, 0))));
        Method(ctor, "UTC", 7, (_, a) => a.Length == 0 ? double.NaN : TimeClip(DateFromComponents(a)));

        // Getters.
        void Getter(string name, Func<double, double> part, bool local)
        {
            Method(p, name, 0, (t, _) =>
            {
                var tv = ThisTime(t, name);
                return double.IsNaN(tv) ? double.NaN : part(local ? LocalTime(TimeZone, tv) : tv);
            });
        }

        Method(p, "valueOf", 0, (t, _) => ThisTime(t, "valueOf"));
        Method(p, "getTime", 0, (t, _) => ThisTime(t, "getTime"));
        Getter("getFullYear", YearFromTime, true);
        Getter("getUTCFullYear", YearFromTime, false);
        Getter("getMonth", MonthFromTime, true);
        Getter("getUTCMonth", MonthFromTime, false);
        Getter("getDate", DateFromTime, true);
        Getter("getUTCDate", DateFromTime, false);
        Getter("getDay", WeekDay, true);
        Getter("getUTCDay", WeekDay, false);
        Getter("getHours", HourFromTime, true);
        Getter("getUTCHours", HourFromTime, false);
        Getter("getMinutes", MinFromTime, true);
        Getter("getUTCMinutes", MinFromTime, false);
        Getter("getSeconds", SecFromTime, true);
        Getter("getUTCSeconds", SecFromTime, false);
        Getter("getMilliseconds", MsFromTime, true);
        Getter("getUTCMilliseconds", MsFromTime, false);
        Getter("getYear", t => YearFromTime(t) - 1900, true);
        Method(p, "getTimezoneOffset", 0, (t, _) =>
        {
            var tv = ThisTime(t, "getTimezoneOffset");
            return double.IsNaN(tv) ? double.NaN : (tv - LocalTime(TimeZone, tv)) / 60000;
        });

        // Setters: the arguments are converted first, then a NaN time value stays NaN (ECMA-262 21.4.4.20 ff.).
        Method(p, "setTime", 1, (t, a) =>
        {
            ThisTime(t, "setTime");
            var tv = TimeClip(ToNumber(A(a, 0)));
            ((JsDate)t).Time = tv;
            return tv;
        });

        void TimeSetter(string name, int length, bool local, int first)
        {
            // first: 0 hours, 1 minutes, 2 seconds, 3 milliseconds.
            Method(p, name, length, (t, a) =>
            {
                var date = t as JsDate ?? throw TypeError($"this is not a Date object. (Date.prototype.{name})");
                var tv = date.Time;
                var values = new double?[4];
                for (var k = first; k < 4 && k - first < Math.Max(1, Math.Min(a.Length, length)); k++)
                {
                    values[k] = ToNumber(A(a, k - first));
                }

                if (double.IsNaN(tv))
                {
                    return double.NaN;
                }

                var lt = local ? LocalTime(TimeZone, tv) : tv;
                var time = MakeTime(values[0] ?? HourFromTime(lt), values[1] ?? MinFromTime(lt), values[2] ?? SecFromTime(lt), values[3] ?? MsFromTime(lt));
                var newDate = MakeDate(Day(lt), time);
                var result = TimeClip(local ? Utc(TimeZone, newDate) : newDate);
                date.Time = result;
                return result;
            });
        }

        TimeSetter("setMilliseconds", 1, true, 3);
        TimeSetter("setUTCMilliseconds", 1, false, 3);
        TimeSetter("setSeconds", 2, true, 2);
        TimeSetter("setUTCSeconds", 2, false, 2);
        TimeSetter("setMinutes", 3, true, 1);
        TimeSetter("setUTCMinutes", 3, false, 1);
        TimeSetter("setHours", 4, true, 0);
        TimeSetter("setUTCHours", 4, false, 0);

        void DaySetter(string name, int length, bool local, int first)
        {
            // first: 0 year, 1 month, 2 date.
            Method(p, name, length, (t, a) =>
            {
                var date = t as JsDate ?? throw TypeError($"this is not a Date object. (Date.prototype.{name})");
                var tv = date.Time;
                if (first > 0 && double.IsNaN(tv))
                {
                    // ToNumber of every given argument still runs.
                    for (var k = 0; k < Math.Max(1, Math.Min(a.Length, length)); k++)
                    {
                        ToNumber(A(a, k));
                    }

                    return double.NaN;
                }

                var values = new double?[3];
                for (var k = first; k < 3 && k - first < Math.Max(1, Math.Min(a.Length, length)); k++)
                {
                    values[k] = ToNumber(A(a, k - first));
                }

                var lt = double.IsNaN(tv) ? 0 : local ? LocalTime(TimeZone, tv) : tv;
                var day = MakeDay(values[0] ?? YearFromTime(lt), values[1] ?? MonthFromTime(lt), values[2] ?? DateFromTime(lt));
                var newDate = MakeDate(day, TimeWithinDay(lt));
                var result = TimeClip(local ? Utc(TimeZone, newDate) : newDate);
                date.Time = result;
                return result;
            });
        }

        DaySetter("setDate", 1, true, 2);
        DaySetter("setUTCDate", 1, false, 2);
        DaySetter("setMonth", 2, true, 1);
        DaySetter("setUTCMonth", 2, false, 1);
        DaySetter("setFullYear", 3, true, 0);
        DaySetter("setUTCFullYear", 3, false, 0);
        Method(p, "setYear", 1, (t, a) =>
        {
            var date = t as JsDate ?? throw TypeError("this is not a Date object. (Date.prototype.setYear)");
            var y = ToNumber(A(a, 0));
            if (double.IsNaN(y))
            {
                date.Time = double.NaN;
                return double.NaN;
            }

            var lt = double.IsNaN(date.Time) ? 0 : LocalTime(TimeZone, date.Time);
            var yyyy = MakeFullYear(y);
            var d = MakeDay(yyyy, MonthFromTime(lt), DateFromTime(lt));
            date.Time = TimeClip(Utc(TimeZone, MakeDate(d, TimeWithinDay(lt))));
            return date.Time;
        });

        // Formats.
        Method(p, "toString", 0, (t, _) => ToDateString(TimeZone, ThisTime(t, "toString")));
        Method(p, "toDateString", 0, (t, _) => ToDateOnlyString(TimeZone, ThisTime(t, "toDateString")));
        Method(p, "toTimeString", 0, (t, _) => ToTimeString(TimeZone, ThisTime(t, "toTimeString")));
        var utcString = Method(p, "toUTCString", 0, (t, _) => ToUtcString(ThisTime(t, "toUTCString")));
        p.DefineOwn("toGMTString", new PropertySlot(utcString, PropertyFlags.Writable | PropertyFlags.Configurable));
        Method(p, "toISOString", 0, (t, _) =>
        {
            var tv = ThisTime(t, "toISOString");
            return double.IsFinite(tv) ? ToIsoString(tv) : throw new JsThrow(MakeError("RangeError", "Invalid time value"));
        });
        Method(p, "toJSON", 1, (t, _) =>
        {
            var o = ToObject(t);
            var tv = ToPrimitive(o, "number");
            return tv is double d && !double.IsFinite(d) ? null! : CallMember(o, "toISOString", [], "toISOString");
        });
        Method(p, "toLocaleString", 0, (t, a) => FormatDateLocale(ThisTime(t, "toLocaleString"), A(a, 0), A(a, 1), "any", "all"));
        Method(p, "toLocaleDateString", 0, (t, a) => FormatDateLocale(ThisTime(t, "toLocaleDateString"), A(a, 0), A(a, 1), "date", "date"));
        Method(p, "toLocaleTimeString", 0, (t, a) => FormatDateLocale(ThisTime(t, "toLocaleTimeString"), A(a, 0), A(a, 1), "time", "time"));
    }
}
