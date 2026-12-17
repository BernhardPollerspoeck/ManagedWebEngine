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
    /// The own engine's list (Script.IL, #1391): what no runner of the contract can give, as for Jint, and the language
    /// and library the walking skeleton does not have yet; later tickets of the epic take entries off.
    /// </summary>
    public static IReadOnlyDictionary<string, string> OwnEngine { get; } = new Dictionary<string, string>(
        Features.Where(feature => !feature.Value.StartsWith("Jint", StringComparison.Ordinal))
            .Concat(new[]
            {
                "class", "class-fields-private", "class-fields-public", "class-methods-private", "class-static-block",
                "class-static-fields-private", "class-static-fields-public", "class-static-methods-private", "super", "new.target",
                "generators", "async-functions", "async-iteration", "Symbol", "Symbol.iterator", "Symbol.asyncIterator",
                "Symbol.toPrimitive", "Symbol.toStringTag", "Symbol.species", "Symbol.hasInstance", "Symbol.unscopables",
                "Symbol.isConcatSpreadable", "Symbol.match", "Symbol.matchAll", "Symbol.replace", "Symbol.search", "Symbol.split",
                "Proxy", "Reflect", "Reflect.construct", "Reflect.set", "Reflect.setPrototypeOf", "TypedArray", "ArrayBuffer",
                "DataView", "SharedArrayBuffer", "Atomics", "BigInt", "Promise", "Promise.allSettled", "Promise.any",
                "Promise.prototype.finally", "Map", "Set", "WeakMap", "WeakSet", "WeakRef", "FinalizationRegistry",
                "destructuring-binding", "destructuring-assignment", "object-spread", "object-rest", "optional-chaining",
                "rest-parameters", "for-of", "tagged-template", "tail-call-optimization",
                "regexp-dotall", "regexp-lookbehind", "regexp-named-groups", "regexp-unicode-property-escapes", "regexp-match-indices",
                "regexp-modifiers", "regexp-duplicate-named-groups", "regexp-v-flag", "RegExp.escape", "String.prototype.matchAll",
                "json-superset", "json-parse-with-source", "Temporal", "dynamic-import", "import.meta", "top-level-await",
                "iterator-helpers", "set-methods", "array-grouping", "change-array-by-copy", "resizable-arraybuffer",
                "arraybuffer-transfer", "Float16Array", "Math.sumPrecise", "uint8array-base64", "Array.fromAsync",
                "explicit-resource-management", "decorators", "promise-with-resolvers", "promise-try", "iterator-sequencing",
                "Error.isError", "upsert", "canonical-tz", "legacy-regexp", "error-stack-accessor", "Atomics.waitAsync",
                "import-defer", "source-phase-imports", "source-phase-imports-module-source", "iterator-chunking",
                "iterator-includes", "Iterator.prototype.join",
            }.Select(feature => new KeyValuePair<string, string>(feature, "not in the own engine's walking skeleton yet")))
            // Intl (#1410): what the ticket leaves out (Segmenter and supportedValuesOf need iterators) or does not name.
            .Concat(new[] { "Intl.Segmenter", "Intl-enumeration", "Intl.DurationFormat", "Intl.Locale-info" }
                .Select(feature => new KeyValuePair<string, string>(feature, "not in the own engine's Intl yet"))),
        StringComparer.Ordinal);
}
