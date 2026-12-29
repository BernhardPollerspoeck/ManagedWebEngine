using ManagedWebEngine.Script;
using ManagedWebEngine.Wasm;

namespace ManagedWebEngine.Core;

/// <summary>The WebAssembly part of the script host (#1253): the engine's WebAssembly engine, compilation off the realm's thread and CSP.</summary>
internal sealed partial class ScriptRunner
{
    IWasmEngine? IScriptHost.Wasm => _wasm;

    Task<IWasmModule> IScriptHost.CompileWasm(byte[] bytes, ScriptCallback completion)
    {
        var wasm = _wasm ?? throw new NotSupportedException("This engine has no WebAssembly engine.");
        // Compiled on the thread pool; the completion runs as a task of its own on the realm's thread (the page's or the worker's).
        var task = _disposed ? Task.FromCanceled<IWasmModule>(new CancellationToken(true)) : Task.Run(() => wasm.Compile(bytes));
        _ = CompleteFetchAsync(task, completion);
        return task;
    }

    /// <summary>
    /// CSP 'wasm-unsafe-eval' of the document: compiling a module is refused (a CompileError with Chrome's message) while an
    /// enforced policy has neither it nor 'unsafe-eval'; every violation goes to the console. A worker's realm is not checked,
    /// as for eval.
    /// </summary>
    string? IScriptHost.CheckWasmCompilation()
    {
        if (_policyOwner is { } owner)
        {
            return ((IScriptHost)owner).CheckWasmCompilation();
        }

        if (_context is null || _worker is not null)
        {
            return null;
        }

        var result = BrowsingContext.CspOf(_document).CheckWasmEval();
        return _context.Refused(result, _document) ? result.Messages.First(message => !message.StartsWith('[')) : null;
    }
}
