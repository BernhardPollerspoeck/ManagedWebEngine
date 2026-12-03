using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.WebApi;

namespace ManagedWebEngine.Core;

/// <summary>
/// Service workers and the Cache API (#1199): the host functions behind <see cref="ServiceWorkerScripts"/>, on the page's
/// realm (<c>navigator.serviceWorker</c>, <c>caches</c>) and on a service worker's global scope. Only secure contexts get them.
/// </summary>
internal sealed partial class ScriptRunner
{
    private ScriptCallback? _serviceWorkerFlush;

    /// <summary>Fires an event in a service worker's global scope: its dispatcher, called as a script of its own.</summary>
    internal void DispatchServiceWorkerEvent(string type, int id, string json) =>
        RunHidden($"__swDispatch({JsonSerializer.Serialize(type)}, {id}, {JsonSerializer.Serialize(json)});");

    /// <summary>Settles the promise of a register or update call of the page.</summary>
    private void Settle(int id, string? error, string? value) =>
        RunHidden($"__swSettle({id}, {JsonSerializer.Serialize(error)}, {JsonSerializer.Serialize(value)});");

    /// <summary>
    /// Calls a hidden global of the service worker scripts as a script of its own (then a microtask checkpoint). The host
    /// calls them by name, as the script engine contract hands no script function to call back with arguments.
    /// </summary>
    private void RunHidden(string call)
    {
        Run(new ScriptSource(call, _document.Url.Href));
        // A script leaves the promise jobs it queued (a resumed async function of the page) to the next callback the realm
        // runs; the scripts hand over an empty function, whose call runs them now.
        if (_serviceWorkerFlush is { } flush && !_disposed)
        {
            Report(Timed(() => _realm.Invoke(flush)));
            PerformMicrotaskCheckpoint();
        }
    }

    /// <summary>Defines <c>__swFlush(function)</c>, with which the service worker scripts hand over the empty function of <see cref="RunHidden"/>.</summary>
    private void DefineFlushGlobal() => _realm.DefineGlobal("__swFlush", (ScriptFunction)(args =>
    {
        if (args is [ScriptCallback flush, ..])
        {
            _serviceWorkerFlush = flush;
        }

        return null;
    }));

    /// <summary>
    /// <c>navigator.serviceWorker</c> and <c>caches</c> for the top-level document of <paramref name="client"/>, on the
    /// engine thread.
    /// </summary>
    internal void InstallServiceWorkerContainer(ServiceWorkers workers, ServiceWorkerClient client)
    {
        var engineThread = SynchronizationContext.Current ?? throw new InvalidOperationException("Pages run on the engine thread.");
        var documentUrl = client.Url;
        DefineCacheGlobal(workers.Services.CacheStore, documentUrl.Origin.Serialize());
        _realm.DefineGlobal("__swRegister", (ScriptFunction)(args =>
        {
            if (args is not [string script, string scope, double callback])
            {
                return null;
            }

            Task<ServiceWorkerRegistration> registered;
            if (!Url.TryParse(script, null, out var scriptUrl) || !Url.TryParse(scope, null, out var scopeUrl))
            {
                registered = Task.FromException<ServiceWorkerRegistration>(new InvalidOperationException("The URL is invalid."));
            }
            else
            {
                registered = workers.RegisterAsync(documentUrl, scriptUrl!, scopeUrl!);
            }

            registered.ContinueWith(task => engineThread.Post(_ => Settle((int)callback,
                task.IsCompletedSuccessfully ? null : task.Exception?.InnerException?.Message ?? "The registration failed.",
                task.IsCompletedSuccessfully ? task.Result.Scope.Href : null), null), TaskScheduler.Default);
            return null;
        }));
        _realm.DefineGlobal("__swRegistration", (ScriptFunction)(args =>
        {
            if (args is not [string href, bool exact, ..] || !Url.TryParse(href, null, out var url))
            {
                return "null";
            }

            var registration = exact ? workers.Find(url!) : workers.Match(url!);
            if (registration is null || !registration.Scope.Origin.IsSameOrigin(documentUrl.Origin))
            {
                return "null";
            }

            var (installing, waiting, active) = workers.Workers(registration);
            return JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["scope"] = registration.Scope.Href, ["installing"] = Describe(installing), ["waiting"] = Describe(waiting),
                ["active"] = Describe(active),
            });
        }));
        _realm.DefineGlobal("__swController", (ScriptFunction)(_ => JsonSerializer.Serialize(Describe(client.Controller))));
        _realm.DefineGlobal("__swUpdate", (ScriptFunction)(args =>
        {
            if (args is not [string scope, double callback])
            {
                return null;
            }

            var registration = Url.TryParse(scope, null, out var url) ? workers.Find(url!) : null;
            var update = registration is null
                ? Task.FromException(new InvalidOperationException("The registration is gone."))
                : workers.UpdateAsync(registration);
            update.ContinueWith(task => engineThread.Post(_ => Settle((int)callback,
                task.IsCompletedSuccessfully ? null : task.Exception?.InnerException?.Message ?? "The update failed.", null), null),
                TaskScheduler.Default);
            return null;
        }));
        _realm.DefineGlobal("__swUnregister", (ScriptFunction)(args =>
            args is [string scope, ..] && Url.TryParse(scope, null, out var url) && workers.Find(url!) is { } registration
            && registration.Scope.Origin.IsSameOrigin(documentUrl.Origin) && workers.Unregister(registration)));
        _realm.DefineGlobal("__swEvents", (ScriptFunction)(_ =>
        {
            client.ControllerChanged = () => RunHidden("__swNotify(\"controllerchange\");");
            client.StateChanged = () => RunHidden("__swNotify(\"statechange\");");
            return null;
        }));
        DefineFlushGlobal();
        Run(new ScriptSource(ServiceWorkerScripts.Cache, documentUrl.Href));
        Run(new ScriptSource(ServiceWorkerScripts.Page, documentUrl.Href));
    }

    /// <summary>The global scope of a service worker version, on its thread, before its script runs.</summary>
    internal void InstallServiceWorkerScope(ServiceWorkerVersion version, ServiceWorkers workers)
    {
        DefineCacheGlobal(workers.Services.CacheStore, version.ScriptUrl.Origin.Serialize());
        _realm.DefineGlobal("__swScope", version.Registration.Scope.Href);
        _realm.DefineGlobal("__swReady", (ScriptFunction)(_ =>
        {
            version.SetReady();
            return null;
        }));
        _realm.DefineGlobal("__swDone", (ScriptFunction)(args =>
        {
            if (args is [double id, string kind, ..])
            {
                version.Complete((int)id, kind, args.Count > 2 ? args[2] as string : null, args.Count > 3 ? args[3] as string : null);
            }

            return null;
        }));
        _realm.DefineGlobal("__swSkipWaiting", (ScriptFunction)(_ =>
        {
            workers.SkipWaiting(version);
            return null;
        }));
        _realm.DefineGlobal("__swClaim", (ScriptFunction)(_ =>
        {
            workers.Claim(version);
            return null;
        }));
        DefineFlushGlobal();
        Run(new ScriptSource(ServiceWorkerScripts.Cache, version.ScriptUrl.Href));
        Run(new ScriptSource(ServiceWorkerScripts.Worker, version.ScriptUrl.Href));
    }

    /// <summary><c>__swCache</c> of the Cache API script on the origin's caches in <paramref name="store"/>; nothing without a store.</summary>
    private void DefineCacheGlobal(ICacheStore? store, string origin)
    {
        if (store is null)
        {
            return;
        }

        _realm.DefineGlobal("__swCache", (ScriptFunction)(args =>
        {
            var operation = args.Count > 0 ? args[0] as string : null;
            var name = args.Count > 1 ? args[1] as string ?? string.Empty : string.Empty;
            var url = args.Count > 2 ? args[2] as string ?? string.Empty : string.Empty;
            switch (operation)
            {
                case "names":
                    return JsonSerializer.Serialize(store.CacheNames(origin));
                case "has":
                    return store.HasCache(origin, name);
                case "open":
                    store.OpenCache(origin, name);
                    return null;
                case "deleteCache":
                    return store.DeleteCache(origin, name);
                case "keys":
                    return JsonSerializer.Serialize(store.Keys(origin, name));
                case "delete":
                    return store.Delete(origin, name, url);
                case "match":
                    return store.Match(origin, name, url) is { } found
                        ? JsonSerializer.Serialize(new Dictionary<string, object>
                        {
                            ["status"] = found.Status, ["statusText"] = found.StatusText, ["url"] = found.ResponseUrl,
                            ["headers"] = found.Headers.Select(h => new[] { h.Key, h.Value }).ToArray(),
                            ["body"] = Encoding.Latin1.GetString(found.Body),
                        })
                        : null;
                case "put" when args is [_, _, _, string meta, string body]:
                    var root = JsonDocument.Parse(meta).RootElement;
                    store.Put(origin, name, new CachedResponse(url, root.GetProperty("status").GetInt32(),
                        root.GetProperty("statusText").GetString() ?? string.Empty, root.GetProperty("url").GetString() ?? string.Empty,
                        root.GetProperty("headers").EnumerateArray()
                            .Select(h => new KeyValuePair<string, string>(h[0].GetString()!, h[1].GetString()!)).ToArray(),
                        Encoding.Latin1.GetBytes(body)));
                    return null;
                default:
                    return null;
            }
        }));
    }

    /// <summary>A worker version for script: an id stable for its lifetime, its script URL and its state; null for none.</summary>
    private static Dictionary<string, object>? Describe(ServiceWorkerVersion? version) => version is null
        ? null
        : new Dictionary<string, object>
        {
            ["id"] = RuntimeHelpers.GetHashCode(version), ["scriptURL"] = version.ScriptUrl.Href, ["state"] = version.StateName,
        };
}
