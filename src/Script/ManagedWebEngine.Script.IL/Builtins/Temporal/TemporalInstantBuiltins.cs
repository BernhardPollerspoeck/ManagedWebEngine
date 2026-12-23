using System.Numerics;
using static ManagedWebEngine.Script.IL.Operations;
using static ManagedWebEngine.Script.IL.TemporalMath;

namespace ManagedWebEngine.Script.IL;

/// <summary>Temporal.Instant and Temporal.Now (#1471).</summary>
internal sealed partial class Realm
{
    private void SetUpTemporalInstant(JsObject temporal)
    {
        var p = _instantPrototype = new JsObject(ObjectPrototype);
        var ctor = TemporalConstructor(temporal, "Instant", 1, p, (a, nt) =>
        {
            var ns = ToBigInt(A(a, 0));
            if (!IsValidEpochNanoseconds(ns))
            {
                throw RangeError("instant outside the supported range");
            }

            return NewInstant(ns, PrototypeFrom(nt, _instantPrototype));
        });
        Method(ctor, "from", 1, (_, a) => NewInstant(ToInstantNs(A(a, 0))));
        Method(ctor, "fromEpochMilliseconds", 1, (_, a) =>
        {
            var ms = ToNumber(A(a, 0));
            return NewInstant(NumberToBigInt(ms) * 1_000_000);
        });
        Method(ctor, "fromEpochNanoseconds", 1, (_, a) => NewInstant(ToBigInt(A(a, 0))));
        Method(ctor, "compare", 2, (_, a) =>
        {
            var one = ToInstantNs(A(a, 0));
            var two = ToInstantNs(A(a, 1));
            return (double)one.CompareTo(two);
        });

        BigInteger Self(object t, string name) => This<JsTemporalInstant>(t, $"Temporal.Instant.prototype.{name}").Ns;
        Getter(p, "epochMilliseconds", "epochMilliseconds", t =>
        {
            var ns = Self(t, "epochMilliseconds");
            var ms = BigInteger.DivRem(ns, 1_000_000, out var rest);
            return (double)(rest.Sign < 0 ? ms - 1 : ms) + 0.0;
        });
        Getter(p, "epochNanoseconds", "epochNanoseconds", t => Self(t, "epochNanoseconds"));
        foreach (var (name, subtract) in new[] { ("add", false), ("subtract", true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var ns = Self(t, name);
                var duration = ToDurationRecord(A(a, 0));
                if (subtract)
                {
                    duration = Negated(duration);
                }

                if (IsDateUnit(DefaultLargestUnit(duration)))
                {
                    throw RangeError("an Instant can only add or subtract hours and smaller units");
                }

                return NewInstant(ns + ToInternal(duration).Time);
            });
        }

        foreach (var (name, since) in new[] { ("until", false), ("since", true) })
        {
            Method(p, name, 1, (t, a) =>
            {
                var ns = Self(t, name);
                var other = ToInstantNs(A(a, 0));
                var settings = DifferenceSettings(since, OptionsObject(A(a, 1)), "time", [], TemporalUnit.Nanosecond, TemporalUnit.Second);
                var time = RoundTimeDuration(other - ns, settings.Increment, settings.Smallest, settings.Mode);
                var result = FromInternal(new InternalDuration(default, time), settings.Largest);
                return NewDuration(since ? Negated(result) : result);
            });
        }

        Method(p, "round", 1, (t, a) =>
        {
            var ns = Self(t, "round");
            var roundTo = RoundToOptions(A(a, 0), "round", "smallestUnit");
            var increment = RoundingIncrementOption(roundTo);
            var mode = RoundingModeOption(roundTo, RoundingMode.HalfExpand);
            var smallest = UnitOption(roundTo, "smallestUnit", required: true);
            ValidateUnit(smallest, "time");
            var maximum = 86_400_000_000_000.0 / UnitNanoseconds(smallest);
            ValidateIncrement(increment, maximum, true);
            return NewInstant(RoundToIncrementAsIfPositive(ns, new BigInteger(increment) * UnitNanoseconds(smallest), mode));
        });
        Method(p, "equals", 1, (t, a) => Self(t, "equals") == ToInstantNs(A(a, 0)));
        Method(p, "toZonedDateTimeISO", 1, (t, a) =>
        {
            var ns = Self(t, "toZonedDateTimeISO");
            return NewZonedDateTime(ns, ToTimeZoneIdentifier(A(a, 0)), "iso8601");
        });
        Method(p, "toString", 0, (t, a) =>
        {
            var ns = Self(t, "toString");
            var options = OptionsObject(A(a, 0));
            var digits = FractionalSecondDigitsOption(options);
            var mode = RoundingModeOption(options, RoundingMode.Trunc);
            var smallest = UnitOption(options, "smallestUnit");
            var timeZoneValue = Get(options, "timeZone");
            var precision = CheckToStringUnit(smallest, digits);
            var timeZone = timeZoneValue is Undefined ? null : ToTimeZoneIdentifier(timeZoneValue);
            var rounded = RoundToIncrementAsIfPositive(ns, new BigInteger(precision.Increment) * UnitNanoseconds(precision.Unit), mode);
            return InstantString(rounded, timeZone, precision.Precision);
        });
        ToLocaleStringAndJson(this, p, t => InstantString(Self(t, "toJSON"), null, null));
    }

    private static string InstantString(BigInteger ns, string? timeZone, int? precision)
    {
        var offset = timeZone is null ? 0 : OffsetNanosecondsFor(timeZone, ns);
        var (date, time) = FromEpochNanoseconds(ns + offset);
        var text = DateString(date) + "T" + TimeString(time, precision);
        if (timeZone is null)
        {
            return text + "Z";
        }

        var minutes = (long)RoundToIncrement(offset, 60_000_000_000L, RoundingMode.HalfExpand);
        return text + OffsetString(minutes, false);
    }

    private void SetUpTemporalNow(JsObject temporal)
    {
        var now = new JsObject(ObjectPrototype);
        temporal.DefineOwn("Now", new PropertySlot(now, PropertyFlags.Writable | PropertyFlags.Configurable));
        now.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Temporal.Now", PropertyFlags.Configurable));
        Method(now, "instant", 0, (_, _) => NewInstant(SystemEpochNanoseconds()));
        Method(now, "timeZoneId", 0, (_, _) => SystemTimeZoneIdentifier());

        (IsoDate Date, IsoTime Time) SystemDateTime(object timeZoneLike)
        {
            var timeZone = timeZoneLike is Undefined ? SystemTimeZoneIdentifier() : ToTimeZoneIdentifier(timeZoneLike);
            var ns = SystemEpochNanoseconds();
            return FromEpochNanoseconds(ns + OffsetNanosecondsFor(timeZone, ns));
        }

        Method(now, "plainDateTimeISO", 0, (_, a) =>
        {
            var (date, time) = SystemDateTime(A(a, 0));
            return NewPlainDateTime(date, time, "iso8601");
        });
        Method(now, "plainDateISO", 0, (_, a) => NewPlainDate(SystemDateTime(A(a, 0)).Date, "iso8601"));
        Method(now, "plainTimeISO", 0, (_, a) => NewPlainTime(SystemDateTime(A(a, 0)).Time));
        Method(now, "zonedDateTimeISO", 0, (_, a) =>
        {
            var timeZone = A(a, 0) is Undefined ? SystemTimeZoneIdentifier() : ToTimeZoneIdentifier(A(a, 0));
            return NewZonedDateTime(SystemEpochNanoseconds(), timeZone, "iso8601");
        });
    }
}
