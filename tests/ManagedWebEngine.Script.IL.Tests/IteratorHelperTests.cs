namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>The iterator helpers, Intl.Segmenter and Intl.supportedValuesOf (#1418), run through the contract.</summary>
public sealed class IteratorHelperTests
{
    private readonly TestHost _host = new();

    private string Run(string script)
    {
        var realm = (Realm)new ILScriptEngine().CreateRealm(new ScriptRealmOptions("about:blank", _host));
        realm.DefaultLocale = "en-US";
        var result = realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    /// <summary>An iterator over 1, 2, 3, … up to a limit that logs every next() and return() call into <c>log</c>.</summary>
    private const string Logging = """
        var log = [];
        function logging(limit) {
          var i = 0;
          return Iterator.from({
            next() { i++; log.push('next ' + i); return { value: i, done: i > limit }; },
            return() { log.push('return'); return {}; },
          });
        }
        """;

    [Fact]
    public void HelpersAreLazyAndPullOneValueAtATime()
    {
        var output = Run(Logging + """
            var helper = logging(10).map(x => { log.push('map ' + x); return x * 10; }).filter(x => x % 20 === 0);
            console.log(log.length, Object.prototype.toString.call(helper), helper instanceof Iterator);
            var first = helper.next();
            console.log(first.value, first.done, log.join(','));
            log.length = 0;
            console.log(logging(100).drop(2).take(2).toArray().join(','), log.join(','));
            """);
        Assert.Equal("""
            0 [object Iterator Helper] true
            20 false next 1,map 1,next 2,map 2
            3,4 next 1,next 2,next 3,next 4,return
            """, output);
    }

    [Fact]
    public void ReturnIsForwardedToTheUnderlyingIterators()
    {
        var output = Run(Logging + """
            var notStarted = logging(5).map(x => x);
            console.log(JSON.stringify(notStarted.return()), log.join(','), JSON.stringify(notStarted.next()));
            log.length = 0;
            var started = logging(5).filter(x => true);
            started.next();
            started.return();
            console.log(log.join(','));
            log.length = 0;
            var inner = { i: 0, next() { return { value: 'a', done: false }; }, return() { log.push('inner return'); return {}; } };
            var flat = logging(5).flatMap(x => inner);
            flat.next();
            flat.return();
            console.log(log.join(','));
            log.length = 0;
            try { logging(5).map(x => { throw new Error('boom'); }).next(); } catch (e) { console.log(e.message, log.join(',')); }
            log.length = 0;
            console.log(logging(5).some(x => x === 2), logging(5).every(x => x < 2), logging(5).find(x => x > 3), log.join(','));
            log.length = 0;
            try { logging(5).map(42); } catch (e) { console.log(e.name, log.join(',')); }
            """);
        Assert.Equal("""
            {"done":true} return {"done":true}
            next 1,return
            next 1,inner return,return
            boom next 1,return
            true false 4 next 1,next 2,return,next 1,next 2,return,next 1,next 2,next 3,next 4,return
            TypeError return
            """, output);
    }

    [Fact]
    public void EagerHelpersAndIteratorFrom()
    {
        var output = Run("""
            var values = [1, 2, 3, 4].values();
            console.log(values.reduce((a, b) => a + b), [1, 2].values().reduce((a, b) => a + b, 10));
            var seen = [];
            [5, 6].values().forEach((v, i) => seen.push(v + ':' + i));
            console.log(seen.join(' '));
            console.log(Iterator.from('a😀b').toArray().length, [[1, 2], [3]].values().flatMap(x => x).toArray().join(''));
            var plain = { next() { return { value: 1, done: false }; } };
            var wrapped = Iterator.from(plain);
            console.log(wrapped !== plain, wrapped.take(2).toArray().join(','), Iterator.from([].values()) instanceof Iterator);
            try { new Iterator(); } catch (e) { console.log(e.name); }
            class Counter extends Iterator { next() { return { value: 1, done: false }; } }
            console.log(new Counter().take(3).toArray().join(''));
            try { [].values().reduce((a, b) => a); } catch (e) { console.log(e.name); }
            try { [].values().take(-1); } catch (e) { console.log(e.name); }
            """);
        Assert.Equal("""
            10 13
            5:0 6:1
            3 123
            true 1,1 true
            TypeError
            111
            TypeError
            RangeError
            """, output);
    }

    [Fact]
    public void ChunksAndWindowsAreLazyAndValidateTheirArguments()
    {
        var output = Run(Logging + """
            var chunks = logging(5).chunks(2);
            console.log(log.length, Object.prototype.toString.call(chunks), chunks instanceof Iterator);
            console.log(JSON.stringify(chunks.next().value), log.join(','));
            console.log(JSON.stringify(chunks.toArray()), log.join(','));
            console.log(JSON.stringify([1, 2, 3, 4, 5].values().windows(3).toArray()));
            console.log(JSON.stringify([1, 2].values().windows(3).toArray()), JSON.stringify([1, 2].values().windows(3, 'allow-partial').toArray()));
            console.log(JSON.stringify([1, 2, 3].values().windows(2, 'allow-partial').toArray()));
            function errorOf(f) { log.length = 0; try { f(); } catch (e) { return e.name + ':' + log.join(','); } }
            console.log(errorOf(() => logging(1).chunks(0)), '|', errorOf(() => logging(1).chunks(1.5)), '|', errorOf(() => logging(1).chunks('1')));
            console.log(errorOf(() => logging(1).windows(2 ** 32)), '|', errorOf(() => logging(1).windows(2, 'sometimes')));
            """);
        Assert.Equal("""
            0 [object Iterator Helper] true
            [1,2] next 1,next 2
            [[3,4],[5]] next 1,next 2,next 3,next 4,next 5,next 6
            [[1,2,3],[2,3,4],[3,4,5]]
            [] [[1,2]]
            [[1,2],[2,3]]
            RangeError:return | TypeError:return | TypeError:return
            RangeError:return | TypeError:return
            """, output);
    }

    [Fact]
    public void IncludesAndJoinCloseTheReceiverWhenTheyAreDone()
    {
        var output = Run(Logging + """
            console.log(logging(5).includes(3), log.join(','));
            log.length = 0;
            console.log(logging(3).includes(9), log.join(','));
            log.length = 0;
            console.log(logging(5).includes(2, 1), logging(5).includes(1, 1), logging(5).includes(4, Infinity), [NaN].values().includes(NaN), [-0].values().includes(0));
            function errorOf(f) { log.length = 0; try { f(); } catch (e) { return e.name + ':' + log.join(','); } }
            console.log(errorOf(() => logging(1).includes(1, -1)), '|', errorOf(() => logging(1).includes(1, 0.5)), '|', errorOf(() => logging(1).includes(1, '1')));
            log.length = 0;
            console.log(logging(3).join(), logging(3).join(' - '), ['a', null, undefined, 'b'].values().join(''), log.join(','));
            var bad = { toString() { throw new Error('no'); } };
            console.log(errorOf(() => logging(3).join(bad)), '|', errorOf(() => [bad].values().join()));
            console.log(errorOf(() => Iterator.prototype.join.call(1)));
            """);
        Assert.Equal("""
            true next 1,next 2,next 3,return
            false next 1,next 2,next 3,next 4
            true false false true true
            RangeError:return | TypeError:return | TypeError:return
            1,2,3 1 - 2 - 3 ab next 1,next 2,next 3,next 4,next 1,next 2,next 3,next 4
            Error:return | Error:
            TypeError:
            """, output);
    }

    [Fact]
    public void WordsOfGermanJapaneseAndEmojiText()
    {
        var output = Run("""
            function words(locale, text) {
              var parts = [];
              for (var s of new Intl.Segmenter(locale, { granularity: 'word' }).segment(text)) {
                parts.push(s.segment + (s.isWordLike ? '*' : ''));
              }
              return parts.join('|');
            }
            console.log(words('de', 'Grüße aus Österreich, 3.14 km!'));
            console.log(words('ja', '日本語のテキストです。'));
            console.log(words('en', 'I ❤️ 👍🏽 and 👨‍👩‍👧 🇦🇹🇩🇪'));
            console.log(words('de', 'Sil\u00ADben\u200Btren\u00ADnung'));
            """);
        Assert.Equal("""
            Grüße*| |aus*| |Österreich*|,| |3.14*| |km*|!
            日本語*|の*|テキスト*|です*|。
            I*| |❤️| |👍🏽| |and*| |👨‍👩‍👧| |🇦🇹|🇩🇪
            Sil­ben*|​|tren­nung*
            """, output);
    }

    [Fact]
    public void GraphemesSentencesContainingAndSupportedValues()
    {
        var output = Run("""
            var graphemes = [...new Intl.Segmenter('en').segment('é👨‍👩‍👧x')].map(s => s.segment.length + '@' + s.index);
            console.log(graphemes.join(' '));
            var sentences = [...new Intl.Segmenter('en', { granularity: 'sentence' }).segment('Hello there. It is 3.5 m tall, e.g. here! Really?')];
            console.log(sentences.map(s => '[' + s.segment + ']').join(''));
            var segments = new Intl.Segmenter('de', { granularity: 'word' }).segment('Hallo Welt');
            var hit = segments.containing(7);
            console.log(hit.segment, hit.index, hit.isWordLike, segments.containing(99), JSON.stringify(new Intl.Segmenter('de-AT').resolvedOptions()));
            var units = Intl.supportedValuesOf('unit');
            console.log(units.includes('kilometer'), units.join() === units.slice().sort().join(), Intl.supportedValuesOf('timeZone').includes('UTC'));
            console.log(Intl.supportedValuesOf('calendar').join(), Intl.supportedValuesOf('collation').length,
              Intl.supportedValuesOf('calendar').every(c => new Intl.DateTimeFormat('en', { calendar: c }).resolvedOptions().calendar === c));
            try { Intl.supportedValuesOf('colour'); } catch (e) { console.log(e.name); }
            """);
        Assert.Equal("""
            2@0 8@2 1@10
            [Hello there. ][It is 3.5 m tall, e.g. here! ][Really?]
            Welt 6 true undefined {"locale":"de-AT","granularity":"grapheme"}
            true true true
            gregory,iso8601 2 true
            RangeError
            """, output);
    }
}
