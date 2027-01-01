namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>The cases of Intl.NumberFormat that test262 intl402 found and #1604 corrected, in de-AT, en-US and ja-JP, and the own tables' ko-KR, zh-TW and en-IN.</summary>
public sealed class NumberFormatTests
{
    private readonly TestHost _host = new();

    private string Run(string script)
    {
        var realm = (Realm)new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));
        realm.DefaultLocale = "en-US";
        var result = realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        // ICU writes no-break spaces as separators and before the currency; the tests compare with plain ones.
        return string.Join("\n", _host.Lines).Replace('\u00A0', ' ').Replace('\u202F', ' ');
    }

    [Fact]
    public void RoundingIncrementSignDisplayAndNumberingSystems()
    {
        var output = Run("""
            ['de-AT', 'en-US', 'ja-JP'].forEach(function (locale) {
              console.log(locale);
              // 1.15 is the double 1.149999…; the increment rounds the exact decimal, as ICU does.
              console.log(new Intl.NumberFormat(locale, { roundingIncrement: 10, minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(1.15));
              console.log(new Intl.NumberFormat(locale, { roundingIncrement: 25, minimumFractionDigits: 2, maximumFractionDigits: 2, roundingMode: 'floor' }).format(-1.3));
              console.log(new Intl.NumberFormat(locale, { signDisplay: 'exceptZero' }).format(NaN), new Intl.NumberFormat(locale, { signDisplay: 'always' }).format(NaN));
              console.log(new Intl.NumberFormat(locale, { numberingSystem: 'adlm' }).format(7), new Intl.NumberFormat(locale + '-u-nu-mathbold').format(7));
            });
            """);
        Assert.Equal("""
            de-AT
            1,20
            -1,50
            NaN +NaN
            𞥗 𝟕
            en-US
            1.20
            -1.50
            NaN +NaN
            𞥗 𝟕
            ja-JP
            1.20
            -1.50
            NaN +NaN
            𞥗 𝟕
            """.ReplaceLineEndings("\n"), output);
    }

    [Fact]
    public void OptionsOrderCurrencyDigitsAndLegacyConstruction()
    {
        var output = Run("""
            ['de-AT', 'en-US', 'ja-JP'].forEach(function (locale) {
              console.log(locale);
              try { new Intl.NumberFormat(locale, { style: 'currency', unit: 'test' }); } catch (e) { console.log(e.name); }
              try { new Intl.NumberFormat(locale, { style: 'unit', currency: 'test' }); } catch (e) { console.log(e.name); }
              var o = new Intl.NumberFormat(locale, { style: 'currency', currency: 'JPY', notation: 'engineering' }).resolvedOptions();
              console.log(o.minimumFractionDigits, o.maximumFractionDigits);
              var legacy = Intl.NumberFormat.call(Object.create(Intl.NumberFormat.prototype), locale);
              console.log(legacy instanceof Intl.NumberFormat, legacy.resolvedOptions().locale, legacy.format(1.5) === new Intl.NumberFormat(locale).format(1.5));
              console.log(Object.prototype.toString.call(new Intl.NumberFormat(locale)));
              // DefinePropertyOrThrow: the fallback symbol is not configurable, a second call on the same object throws.
              var target = Object.create(Intl.NumberFormat.prototype);
              Intl.NumberFormat.call(target, locale);
              try { Intl.NumberFormat.call(target, locale); } catch (e) { console.log(e.name); }
              // A BigInt beyond the double's range keeps its digits.
              console.log(new Intl.NumberFormat(locale, { useGrouping: false }).format(10n ** 400n).length);
              // A string's exponent keeps its exact digits up to 1000; beyond it the string is its Number, as before.
              console.log(new Intl.NumberFormat(locale, { useGrouping: false }).format('1e1000').length, new Intl.NumberFormat(locale).format('1e1500000000'),
                new Intl.NumberFormat(locale).format('1e99999999999'), new Intl.NumberFormat(locale).formatRange('1e1500000000', '2e1500000000'));
              // The singular follows the shown, rounded value.
              console.log(new Intl.NumberFormat(locale, { style: 'unit', unit: 'hour', unitDisplay: 'long', maximumFractionDigits: 0 }).format(1.2));
            });
            """);
        Assert.Equal("""
            de-AT
            TypeError
            RangeError
            0 3
            true de-AT true
            [object Intl.NumberFormat]
            TypeError
            401
            1001 ∞ ∞ ≈∞
            1 Stunde
            en-US
            TypeError
            RangeError
            0 3
            true en-US true
            [object Intl.NumberFormat]
            TypeError
            401
            1001 ∞ ∞ ~∞
            1 hour
            ja-JP
            TypeError
            RangeError
            0 3
            true ja-JP true
            [object Intl.NumberFormat]
            TypeError
            401
            1001 ∞ ∞ 約∞
            1 時間
            """.ReplaceLineEndings("\n"), output);
    }

    /// <summary>The own CLDR tables of #1604: units, compact notation, the accounting format and NaN where .NET has none.</summary>
    [Fact]
    public void UnitsCompactNotationAndAccountingFromTheOwnLocaleTables()
    {
        var output = Run("""
            var unit = function (locale, display, x) { return new Intl.NumberFormat(locale, { style: 'unit', unit: 'kilometer-per-hour', unitDisplay: display }).format(x); };
            ['de-AT', 'en-US', 'ja-JP'].forEach(function (locale) {
              console.log(locale);
              console.log(unit(locale, 'short', -987), '|', unit(locale, 'narrow', 1), '|', unit(locale, 'long', 1), '|', unit(locale, 'long', 2));
              console.log(new Intl.NumberFormat(locale, { style: 'unit', unit: 'hour', unitDisplay: 'long' }).format(1), '|',
                new Intl.NumberFormat(locale, { style: 'unit', unit: 'hour', unitDisplay: 'long' }).format(3));
              console.log(new Intl.NumberFormat(locale, { style: 'currency', currency: 'USD', currencySign: 'accounting' }).format(-987));
              console.log(new Intl.NumberFormat(locale, { notation: 'compact' }).format(98765), new Intl.NumberFormat(locale, { notation: 'compact' }).format(987654321));
            });
            var longParts = new Intl.NumberFormat('ja-JP', { style: 'unit', unit: 'kilometer-per-hour', unitDisplay: 'long' }).formatToParts(-987);
            console.log(longParts.map(function (p) { return p.type + ':' + p.value; }).join('|'));
            console.log(unit('ko-KR', 'long', -987), new Intl.NumberFormat('ko-KR', { notation: 'compact' }).format(9876), unit('zh-TW', 'short', 987));
            console.log(new Intl.NumberFormat('zh-TW').format(NaN), new Intl.NumberFormat('zh-TW').resolvedOptions().locale, new Intl.NumberFormat('zh-TW', { notation: 'compact' }).format(98765432));
            console.log(new Intl.NumberFormat('ko-KR', { style: 'currency', currency: 'USD', currencySign: 'accounting' }).format(-987), new Intl.NumberFormat('en-IN', { notation: 'compact' }).format(100000));
            """);
        Assert.Equal("""
            de-AT
            -987 km/h | 1 km/h | 1 Kilometer pro Stunde | 2 Kilometer pro Stunde
            1 Stunde | 3 Stunden
            -$ 987,00
            98 765 988 Mio.
            en-US
            -987 km/h | 1km/h | 1 kilometer per hour | 2 kilometers per hour
            1 hour | 3 hours
            ($987.00)
            99K 988M
            ja-JP
            -987 km/h | 1km/h | 時速 1 キロメートル | 時速 2 キロメートル
            1 時間 | 3 時間
            ($987.00)
            9.9万 9.9億
            unit:時速|literal: |minusSign:-|integer:987|literal: |unit:キロメートル
            시속 -987킬로미터 9.9천 987 公里/小時
            非數值 zh-TW 9877萬
            (US$987.00) 1L
            """.ReplaceLineEndings("\n"), output);
    }

    [Fact]
    public void FormatRange()
    {
        var output = Run("""
            var parts = function (list) { return list.map(function (p) { return p.type + ':' + p.value + ':' + p.source; }).join('|'); };
            var usd = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', maximumFractionDigits: 0 });
            console.log(usd.formatRange(3, 5), usd.formatRange(2.9, 3.1));
            console.log(new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', signDisplay: 'always' }).formatRange(2.9, 3.1));
            console.log(new Intl.NumberFormat('en-US').formatRange(987654321987654321n, '987654321987654322'));
            console.log(parts(usd.formatRangeToParts(3, 5)));
            var eur = new Intl.NumberFormat('de-AT', { style: 'currency', currency: 'EUR', maximumFractionDigits: 0 });
            console.log(eur.formatRange(3, 5), new Intl.NumberFormat('de-AT').formatRange(1234.5, 5678));
            console.log(new Intl.NumberFormat('en-US', { style: 'percent' }).formatRange(0.1, 0.25));
            // CLDR's approximately signs and the Japanese range separator (#1604).
            console.log(eur.formatRange(2.9, 3.1), new Intl.NumberFormat('ja-JP', { maximumFractionDigits: 0 }).formatRange(2.9, 3.1), new Intl.NumberFormat('ja-JP').formatRange(3, 5));
            // The unit is shared on its own, a one-character sign repeats (ICU): -10 – -5°C, not -10–5°C.
            var celsius = new Intl.NumberFormat('en-US', { style: 'unit', unit: 'celsius', unitDisplay: 'narrow' });
            var km = function (options) { return new Intl.NumberFormat('en-US', Object.assign({ style: 'unit', unit: 'kilometer' }, options)); };
            console.log(celsius.formatRange(-10, -5), '|', km({ signDisplay: 'always' }).formatRange(3, 5), '|', km({ unitDisplay: 'narrow' }).formatRange(3, 5), '|', km({}).formatRange(-3, 5));
            console.log(parts(celsius.formatRangeToParts(-10, -5)));
            // The unit is shared with the range's plural form "other", the same number keeps its own; compact is a middle affix.
            var hours = new Intl.NumberFormat('de-AT', { style: 'unit', unit: 'hour', unitDisplay: 'long' });
            console.log(hours.formatRange(1, 3), '|', hours.formatRange(1, 1), '|', km({ unitDisplay: 'long' }).formatRange(1, 3));
            console.log(new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', currencyDisplay: 'name', maximumFractionDigits: 0 }).formatRange(1, 3));
            console.log(new Intl.NumberFormat('en-US', { notation: 'compact' }).formatRange(3000, 5000), '|', new Intl.NumberFormat('de-AT', { notation: 'compact' }).formatRange(3e6, 5e6));
            try { usd.formatRange(NaN, 1); } catch (e) { console.log(e.name); }
            try { usd.formatRange(1); } catch (e) { console.log(e.name); }
            """);
        Assert.Equal("""
            $3 – $5 ~$3
            +$2.90–3.10
            987,654,321,987,654,321–987,654,321,987,654,322
            currency:$:startRange|integer:3:startRange|literal: – :shared|currency:$:endRange|integer:5:endRange
            € 3–5 1 234,5–5 678
            10% – 25%
            ≈€ 3 約3 3～5
            -10 – -5°C | +3 – +5 km | 3–5km | -3 – 5 km
            minusSign:-:startRange|integer:10:startRange|literal: – :shared|minusSign:-:endRange|integer:5:endRange|unit:°C:shared
            1–3 Stunden | ≈1 Stunde | 1–3 kilometers
            1–3 US dollars
            3K – 5K | 3–5 Mio.
            RangeError
            TypeError
            """.ReplaceLineEndings("\n"), output);
    }
}
