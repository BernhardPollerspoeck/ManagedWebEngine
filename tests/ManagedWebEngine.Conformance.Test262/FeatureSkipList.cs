namespace ManagedWebEngine.Conformance.Test262;

/// <summary>
/// The test262 features the runner skips: what Jint lacks, and what the script contract cannot express. Tests that need
/// one of them count as skipped (feature), separately from the module and CanBlock skips. Take a feature off the list
/// once the engine has it, and update the baseline.
/// </summary>
internal static class FeatureSkipList
{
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
}
