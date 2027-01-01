namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>The cases of Intl.NumberFormat that test262 intl402 found and #1604 corrected, in de-AT, en-US and ja-JP.</summary>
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
            });
            """);
        Assert.Equal("""
            de-AT
            TypeError
            RangeError
            0 3
            true de-AT true
            [object Intl.NumberFormat]
            en-US
            TypeError
            RangeError
            0 3
            true en-US true
            [object Intl.NumberFormat]
            ja-JP
            TypeError
            RangeError
            0 3
            true ja-JP true
            [object Intl.NumberFormat]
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
            RangeError
            TypeError
            """.ReplaceLineEndings("\n"), output);
    }
}
