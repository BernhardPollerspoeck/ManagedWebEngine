namespace ManagedWebEngine.Conformance.Test262;

/// <summary>
/// The test262 features the runner skips, per engine: what the engine lacks, and what the script contract cannot express.
/// Tests that need one of them count as skipped (feature), separately from the module and CanBlock skips. Take a feature
/// off an engine's list once the engine has it, and update that engine's baseline.
/// </summary>
internal static class FeatureSkipList
{
    /// <summary>The list of the engine the runner's <c>--engine</c> option names: <c>jint</c> or <c>il</c>.</summary>
    public static IReadOnlyDictionary<string, string> For(string engine) => engine == "il" ? OwnEngine : Features;

    /// <summary>Jint's list.</summary>
    public static IReadOnlyDictionary<string, string> Features { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // The script contract: no object crosses it, so $262.createRealm has no global of the other realm.
        ["cross-realm"] = "the contract cannot pass objects between realms",
        // Host behaviour no runner of this contract can give.
        ["IsHTMLDDA"] = "no [[IsHTMLDDA]] object in the contract",
        ["host-gc-required"] = "no garbage collection hook in the contract ($262.gc is a no-op)",
        ["tail-call-optimization"] = "Jint has no proper tail calls",
        // Modules other than JavaScript: the contract's module loading has no JSON, text or bytes modules.
        ["import-attributes"] = "no JSON or other non-JavaScript modules in the script contract",
        ["json-modules"] = "no JSON modules in the script contract",
        ["import-text"] = "no text modules in the script contract",
        ["import-bytes"] = "no bytes modules in the script contract",
        // What Jint 4.6 lacks: most of these tests fail because the syntax or the API is missing.
        ["regexp-v-flag"] = "Jint does not know the RegExp v flag",
        ["iterator-chunking"] = "Jint has no Iterator.prototype.chunks/windows",
        ["iterator-includes"] = "Jint has no Iterator.prototype.includes",
        ["Iterator.prototype.join"] = "Jint has no Iterator.prototype.join",
        ["error-stack-accessor"] = "Jint has no Error.prototype.stack accessor",
        ["Atomics.waitAsync"] = "Jint has no Atomics.waitAsync",
        ["import-defer"] = "Jint does not parse import defer",
        ["source-phase-imports"] = "Jint does not parse source phase imports",
        ["source-phase-imports-module-source"] = "Jint does not parse source phase imports",
    };

    /// <summary>
    /// Whether a test of <paramref name="url"/> runs although <paramref name="list"/> holds its <paramref name="feature"/>:
    /// the own engine has Temporal part 1 (#1471), so Temporal stays skipped only for the tests of part 2 (ZonedDateTime,
    /// Temporal.Now.zonedDateTimeISO and everything outside built-ins/Temporal, such as intl402's calendars and time zones).
    /// </summary>
    public static bool RunsAnyway(IReadOnlyDictionary<string, string> list, string feature, string url) =>
        ReferenceEquals(list, OwnEngine) && feature == "Temporal"
        && url.Contains("/built-ins/Temporal/", StringComparison.Ordinal)
        && !url.Contains("/built-ins/Temporal/ZonedDateTime/", StringComparison.Ordinal)
        && !url.Contains("/built-ins/Temporal/Now/zonedDateTimeISO/", StringComparison.Ordinal);

    /// <summary>
    /// The own engine's list (Script.IL, #1391): what no runner of the contract can give, as for Jint, and the language
    /// and library the walking skeleton does not have yet; later tickets of the epic take entries off (#1406: Symbol, the
    /// well-known symbols the language core uses, destructuring, spread, rest, for-of and Object.groupBy; #1411: Promise and
    /// async functions; #1413: the keyed collections, ArrayBuffer, typed arrays, DataView and BigInt; #1415: Proxy and Reflect; #1412: the regexp-*
    /// features, String.prototype.matchAll and the well-known symbols of the RegExp protocol;
    /// #1416: modules with dynamic import, import.meta, top-level await and JSON modules through import attributes;
    /// #1418: the iterator helpers).
    /// </summary>
    public static IReadOnlyDictionary<string, string> OwnEngine { get; } = new Dictionary<string, string>(
        Features.Where(feature => !feature.Value.StartsWith("Jint", StringComparison.Ordinal)
                && feature.Key is not ("import-attributes" or "json-modules"))
            .Concat(new[]
            {
                "Symbol.species", "Symbol.unscopables",
                "Symbol.isConcatSpreadable",
                "SharedArrayBuffer", "Atomics",
                "tail-call-optimization",
                "RegExp.escape",
                "json-superset", "json-parse-with-source",
                "Math.sumPrecise", "uint8array-base64",
                "explicit-resource-management", "decorators", "iterator-sequencing",
                "Error.isError", "upsert", "canonical-tz", "legacy-regexp", "error-stack-accessor", "Atomics.waitAsync",
                "import-defer", "source-phase-imports", "source-phase-imports-module-source", "iterator-chunking",
                "iterator-includes", "Iterator.prototype.join",
            }.Select(feature => new KeyValuePair<string, string>(feature, "not in the own engine's walking skeleton yet")))
            // Temporal part 2 (ZonedDateTime, time zones, other calendars); part 1 runs by path (RunsAnyway, #1471).
            .Append(new KeyValuePair<string, string>("Temporal", "Temporal part 2 is not in the own engine yet"))
            // Iterator.zip and zipKeyed (#1418): joint iteration is not in ECMAScript 2025, as Iterator.concat is not.
            .Append(new KeyValuePair<string, string>("joint-iteration", "not in ECMAScript 2025"))
            // Intl (#1410): what the ticket does not name (#1418 brought Segmenter and supportedValuesOf).
            .Concat(new[] { "Intl.DurationFormat", "Intl.Locale-info" }
                .Select(feature => new KeyValuePair<string, string>(feature, "not in the own engine's Intl yet"))),
        StringComparer.Ordinal);
}
