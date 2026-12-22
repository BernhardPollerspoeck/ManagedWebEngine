using ManagedWebEngine.Host;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Security;

namespace ManagedWebEngine.Core;

/// <summary>
/// The service workers of one engine (Service Workers, #1199): the registrations per origin and scope, kept in memory for
/// the engine's lifetime, their jobs (register, update, unregister) one after the other per registration, the lifecycle of
/// their worker versions (installing, installed/waiting, activating, activated, redundant) and the clients, the top-level
/// documents of the engine's pages with the worker that controls them. Only secure contexts take part (https, and http on
/// localhost). A worker's own requests (its script, <c>fetch</c>, <c>cache.add</c>) go through loaders of their own, with the
/// engine's transport, cookies and HTTP cache, and are never intercepted. State is kept under one lock; clients are told of
/// changes on their own thread.
/// </summary>
internal sealed class ServiceWorkers : IDisposable
{
    private readonly Lock _lock = new();
    private readonly List<ServiceWorkerRegistration> _registrations = [];
    private readonly List<ServiceWorkerClient> _clients = [];
    private bool _disposed;

    public ServiceWorkers(EngineServices services)
    {
        Services = services;
    }

    public EngineServices Services { get; }

    /// <summary>How long a worker without events keeps running before it is stopped; the next event starts it again.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The clock of the idle timer (<see cref="IdleTimeout"/>); tests pass one they move themselves.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>
    /// A secure context in the sense of this engine (the ticket's rule): https, or http on localhost (<c>localhost</c>,
    /// <c>*.localhost</c>) or a loopback address, by the potentially trustworthy rule of mixed content (#1193).
    /// </summary>
    public static bool IsSecure(Url url) => url.Scheme is "http" or "https" && MixedContent.IsPotentiallyTrustworthy(url);

    /// <summary>The registration whose scope is the longest prefix of <paramref name="url"/> (Service Workers, "Match Service Worker Registration").</summary>
    public ServiceWorkerRegistration? Match(Url url)
    {
        if (!IsSecure(url))
        {
            return null;
        }

        var href = WithoutFragment(url);
        lock (_lock)
        {
            return _registrations.Where(r => href.StartsWith(r.Scope.Href, StringComparison.Ordinal))
                .MaxBy(r => r.Scope.Href.Length);
        }
    }

    /// <summary>The registration of exactly this scope, or null.</summary>
    public ServiceWorkerRegistration? Find(Url scope)
    {
        lock (_lock)
        {
            return _registrations.Find(r => r.Scope.Equals(scope));
        }
    }

    /// <summary>
    /// <c>navigator.serviceWorker.register()</c>: checks the URLs, creates or reuses the registration of the scope and runs its
    /// update job (fetch the script, install a new version if it changed). Completes once the job has started the install
    /// (or found the script unchanged); faults with the reason if the URLs are refused or the script did not load.
    /// </summary>
    public Task<ServiceWorkerRegistration> RegisterAsync(Url client, Url script, Url scope)
    {
        if (!IsSecure(client) || !IsSecure(script))
        {
            return Task.FromException<ServiceWorkerRegistration>(new InvalidOperationException(
                "Service workers are only available in secure contexts (https, and http on localhost)."));
        }

        if (!script.Origin.IsSameOrigin(client.Origin) || !scope.Origin.IsSameOrigin(client.Origin))
        {
            return Task.FromException<ServiceWorkerRegistration>(new InvalidOperationException(
                "The script and the scope of a service worker must be of the page's origin."));
        }

        // The max scope is the script's directory (no Service-Worker-Allowed header).
        var maxScope = script.Path[..(script.Path.LastIndexOf('/') + 1)];
        if (!scope.Path.StartsWith(maxScope, StringComparison.Ordinal))
        {
            return Task.FromException<ServiceWorkerRegistration>(new InvalidOperationException(
                $"The path of the scope ('{scope.Path}') is not under the max scope allowed ('{maxScope}')."));
        }

        ServiceWorkerRegistration registration;
        lock (_lock)
        {
            registration = _registrations.Find(r => r.Scope.Equals(scope)) ?? new ServiceWorkerRegistration(scope, script);
            if (!_registrations.Contains(registration))
            {
                _registrations.Add(registration);
            }
        }

        var started = new TaskCompletionSource<ServiceWorkerRegistration>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(registration, () => UpdateAsync(registration, script, started));
        return started.Task;
    }

    /// <summary>
    /// <c>registration.update()</c>, and the update check after a navigation into the scope: fetches the script of the newest
    /// worker and installs a new version if its bytes changed. A failed fetch (the server is gone) changes nothing.
    /// </summary>
    public Task UpdateAsync(ServiceWorkerRegistration registration)
    {
        var done = new TaskCompletionSource<ServiceWorkerRegistration>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(registration, () => UpdateAsync(registration, registration.ScriptUrl, done));
        return done.Task;
    }

    /// <summary><c>registration.unregister()</c>: the registration is gone at once; its workers stop once no client uses them.</summary>
    public bool Unregister(ServiceWorkerRegistration registration)
    {
        lock (_lock)
        {
            if (!_registrations.Remove(registration))
            {
                return false;
            }

            registration.Unregistered = true;
            foreach (var version in new[] { registration.Installing, registration.Waiting })
            {
                version?.SetRedundant();
            }

            registration.Installing = registration.Waiting = null;
            if (registration.Active is { } active && !_clients.Any(c => c.Controller == active))
            {
                active.SetRedundant();
                registration.Active = null;
            }
        }

        NotifyStateChanged();
        return true;
    }

    /// <summary>A top-level document that can be controlled; its controller is the one the navigation chose (or null).</summary>
    /// <remarks>
    /// The update check of the navigation runs now, once the document is a client, so a new version waits while the old one
    /// controls it.
    /// </remarks>
    public void AddClient(ServiceWorkerClient client)
    {
        lock (_lock)
        {
            // The worker that handled the navigation may have been replaced meanwhile: the client gets its successor.
            if (client.Controller is { State: ServiceWorkerState.Redundant } replaced)
            {
                client.Controller = replaced.Registration.Unregistered ? null : replaced.Registration.Active;
            }

            _clients.Add(client);
        }

        if (Match(client.Url) is { } registration)
        {
            _ = UpdateAsync(registration);
        }
    }

    /// <summary>The document is gone: a waiting worker whose active worker controls no other client activates now.</summary>
    public void RemoveClient(ServiceWorkerClient client)
    {
        List<ServiceWorkerRegistration> waiting;
        lock (_lock)
        {
            if (!_clients.Remove(client))
            {
                return;
            }

            waiting = _registrations.Where(r => r.Waiting is not null).ToList();
        }

        foreach (var registration in waiting)
        {
            Enqueue(registration, () => TryActivateAsync(registration));
        }
    }

    /// <summary>The worker that handles a navigation to <paramref name="url"/>: the active worker of the registration of the URL, or null.</summary>
    public ServiceWorkerVersion? ControllerForNavigation(Url url)
    {
        var registration = Match(url);
        lock (_lock)
        {
            return registration?.Active;
        }
    }

    /// <summary><c>self.skipWaiting()</c>: the version activates as soon as it is installed, whether its predecessor controls clients or not.</summary>
    public void SkipWaiting(ServiceWorkerVersion version)
    {
        version.SkipWaiting = true;
        Enqueue(version.Registration, () => TryActivateAsync(version.Registration));
    }

    /// <summary><c>clients.claim()</c> of an active worker: every client in its scope that it does not control yet gets it as controller.</summary>
    public void Claim(ServiceWorkerVersion version)
    {
        List<ServiceWorkerClient> claimed;
        lock (_lock)
        {
            if (version.Registration.Active != version || version.State != ServiceWorkerState.Activated && version.State != ServiceWorkerState.Activating)
            {
                return;
            }

            claimed = _clients.Where(c => c.Controller != version && MatchLocked(c.Url) == version.Registration).ToList();
            foreach (var client in claimed)
            {
                client.Controller = version;
            }
        }

        foreach (var client in claimed)
        {
            client.Post(client.ControllerChanged);
        }
    }

    /// <summary>The clients in the scope of the registration (for the worker's console lines).</summary>
    public IReadOnlyList<ServiceWorkerClient> ClientsOf(ServiceWorkerRegistration registration)
    {
        lock (_lock)
        {
            return _clients.Where(c => MatchLocked(c.Url) == registration).ToList();
        }
    }

    /// <summary>A snapshot of the registration's workers for script, under the lock.</summary>
    public (ServiceWorkerVersion? Installing, ServiceWorkerVersion? Waiting, ServiceWorkerVersion? Active) Workers(ServiceWorkerRegistration registration)
    {
        lock (_lock)
        {
            return (registration.Installing, registration.Waiting, registration.Active);
        }
    }

    /// <summary>
    /// A request of a worker's script (<c>fetch</c>, <c>cache.add</c>) through the workers' own loader: a cors request of the
    /// worker's origin with the engine's cookies; never handled by a service worker.
    /// </summary>
    public async Task<ScriptResponse> FetchForWorkerAsync(ServiceWorkerRegistration registration, ScriptRequest request, CancellationToken abort)
    {
        if (!Url.TryParse(request.Url, registration.ScriptUrl, out var url) || url!.Scheme is not ("http" or "https"))
        {
            throw new NetException(NetErrorKind.Other, $"A service worker cannot fetch \"{request.Url}\".");
        }

        var credentials = request.Credentials switch
        {
            ScriptCredentials.Omit => RequestCredentials.Omit,
            ScriptCredentials.Include => RequestCredentials.Include,
            _ => RequestCredentials.SameOrigin,
        };
        var policy = new RequestPolicy(registration.ScriptUrl.Origin, RequestMode.Cors, credentials)
        {
            Referrer = registration.ScriptUrl,
        };
        var resource = await Loader(registration.Scope).LoadAsync(url, RequestDestination.Other, CookieContext.Subresource(registration.ScriptUrl), abort,
            new DocumentRequest(request.Method, request.Body, null) { Headers = request.Headers }, policy).ConfigureAwait(false);
        return ToScriptResponse(resource, url);
    }

    /// <summary>A loaded resource as script sees it: the Content-Type header from the MIME type if the response had none.</summary>
    public static ScriptResponse ToScriptResponse(LoadedResource resource, Url requested)
    {
        var headers = resource.Headers.All.ToList();
        if (resource.MimeType is { } mimeType && resource.Headers.Get("Content-Type") is null)
        {
            headers.Add(new("Content-Type", resource.Charset is { } charset ? $"{mimeType};charset={charset}" : mimeType));
        }

        return new ScriptResponse(resource.Status, resource.StatusText, resource.Url.Href, !resource.Url.Equals(requested), headers, resource.Body);
    }

    /// <summary>A script of a worker (its main script, importScripts) through the workers' loader; null if it did not load with a 2xx.</summary>
    /// <param name="viaHttpCache">
    /// False for the main script of register and of the update check: it bypasses the HTTP cache (updateViaCache
    /// "imports"), so a script served with max-age is still checked for a new version; true for importScripts.
    /// </param>
    /// <param name="client">The origin of the worker (or of the registering page): the mixed content check of #1193 applies.</param>
    /// <remarks>Only http and https: a worker never reads a file: (or any other) URL, as the dedicated workers and fetch do not.</remarks>
    public async Task<string?> LoadScriptAsync(Url url, Origin client, bool viaHttpCache, CancellationToken cancellationToken)
    {
        if (url.Scheme is not ("http" or "https"))
        {
            return null;
        }

        try
        {
            var resource = await Loader(url, viaHttpCache).LoadAsync(url, RequestDestination.Other, CookieContext.Subresource(url), cancellationToken,
                new DocumentRequest("GET", [], null) { Headers = [new("Service-Worker", "script")] }, client: client).ConfigureAwait(false);
            return resource.Status is >= 200 and < 300 ? System.Text.Encoding.UTF8.GetString(resource.Body) : null;
        }
        catch (Exception exception) when (exception is NetException or OperationCanceledException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        List<ServiceWorkerVersion> versions;
        lock (_lock)
        {
            _disposed = true;
            versions = _registrations.SelectMany(r => new[] { r.Installing, r.Waiting, r.Active }).OfType<ServiceWorkerVersion>().ToList();
            _registrations.Clear();
            _clients.Clear();
        }

        foreach (var version in versions)
        {
            version.Stop(now: true);
        }
    }

    /// <summary>Tells every client that a registration changed (a worker's state, a new registration), for <c>ready</c> and the snapshots.</summary>
    internal void NotifyStateChanged()
    {
        List<ServiceWorkerClient> clients;
        lock (_lock)
        {
            clients = [.. _clients];
        }

        foreach (var client in clients)
        {
            client.Post(client.StateChanged);
        }
    }

    /// <summary>
    /// A loader for one request of the workers: a loader's own state (its preflight cache) is not safe for concurrent use,
    /// and the workers' requests come from several threads at once.
    /// </summary>
    /// <param name="site">The URL whose site decides the identity (#1274): the registration's scope, or the script's URL.</param>
    private ResourceLoader Loader(Url site, bool viaHttpCache = true)
    {
        var masked = IsMasked(site);
        var identity = masked ? UserAgents.Masked(Services.UserAgent) : UserAgents.Own(Services.UserAgent);
        var acceptLanguage = UserAgents.AcceptLanguage(UserAgents.Languages(Services.UserAgent), masked);
        return new(Services.Http, Services.Cookies, viaHttpCache ? Services.HttpCache : null, Services.LoadFilesThroughHttp)
        {
            UserAgent = (_, _) => identity.UserAgent,
            AcceptLanguage = (_, _) => acceptLanguage,
        };
    }

    /// <summary>The <c>navigator</c> values of a service worker's script at <paramref name="site"/> (#1295): its identity and languages.</summary>
    internal ScriptNavigator NavigatorFor(Url site)
    {
        var identity = IsMasked(site) ? UserAgents.Masked(Services.UserAgent) : UserAgents.Own(Services.UserAgent);
        return new ScriptNavigator(identity.UserAgent, identity.AppVersion, identity.Platform, identity.Oscpu, UserAgents.Languages(Services.UserAgent));
    }

    private bool IsMasked(Url site) => Sites.SiteOf(site) is { } name && _maskSites.Contains(name);

    // The engine-wide mask list (#1274); replaced as a whole, read from the workers' threads.
    private volatile HashSet<string> _maskSites = new(StringComparer.Ordinal);

    /// <summary>The host's mask list: a worker's requests carry the masked identity while the site of its scope is on it.</summary>
    public void SetUserAgentMasks(IEnumerable<string> sites) =>
        _maskSites = new HashSet<string>(sites.Select(site => site.Trim().TrimEnd('.').ToLowerInvariant()), StringComparer.Ordinal);

    private ServiceWorkerRegistration? MatchLocked(Url url)
    {
        var href = WithoutFragment(url);
        return _registrations.Where(r => href.StartsWith(r.Scope.Href, StringComparison.Ordinal)).MaxBy(r => r.Scope.Href.Length);
    }

    /// <summary>Runs a job of the registration after the ones before it (Service Workers, "job queue").</summary>
    private void Enqueue(ServiceWorkerRegistration registration, Func<Task> job)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            registration.Jobs = registration.Jobs.ContinueWith(_ => job(), CancellationToken.None, TaskContinuationOptions.None,
                TaskScheduler.Default).Unwrap();
        }
    }

    private async Task UpdateAsync(ServiceWorkerRegistration registration, Url script, TaskCompletionSource<ServiceWorkerRegistration> started)
    {
        try
        {
            await RunUpdateAsync(registration, script, started).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // The caller learns of a failed job; the job queue goes on with the next one.
            started.TrySetException(exception);
        }
    }

    private async Task RunUpdateAsync(ServiceWorkerRegistration registration, Url script, TaskCompletionSource<ServiceWorkerRegistration> started)
    {
        if (registration.Unregistered)
        {
            started.TrySetException(new InvalidOperationException("The registration was unregistered."));
            return;
        }

        var newest = Workers(registration) switch { var (i, w, a) => i ?? w ?? a };
        var text = await LoadScriptAsync(script, script.Origin, viaHttpCache: false, CancellationToken.None).ConfigureAwait(false);
        if (text is null)
        {
            started.TrySetException(new InvalidOperationException($"Failed to load the service worker script {script.Href}."));
            return;
        }

        if (newest is not null && newest.ScriptUrl.Equals(script) && newest.ScriptText == text)
        {
            started.TrySetResult(registration);
            return;
        }

        var version = new ServiceWorkerVersion(this, registration, script, text);
        lock (_lock)
        {
            registration.ScriptUrl = script;
            registration.Installing = version;
            version.State = ServiceWorkerState.Installing;
        }

        NotifyStateChanged();
        started.TrySetResult(registration);
        var installed = await version.DispatchExtendableAsync("install").ConfigureAwait(false);
        lock (_lock)
        {
            if (registration.Installing != version)
            {
                return;
            }

            registration.Installing = null;
            if (!installed)
            {
                version.SetRedundant();
            }
            else
            {
                registration.Waiting?.SetRedundant();
                registration.Waiting = version;
                version.State = ServiceWorkerState.Installed;
            }
        }

        NotifyStateChanged();
        if (installed)
        {
            await TryActivateAsync(registration).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Activates the waiting worker if nothing holds it back: no active worker, <c>skipWaiting()</c>, or an active worker that
    /// controls no client. The clients of the old worker get the new one; then the activate event.
    /// </summary>
    private async Task TryActivateAsync(ServiceWorkerRegistration registration)
    {
        ServiceWorkerVersion version;
        List<ServiceWorkerClient> moved;
        lock (_lock)
        {
            if (registration.Waiting is not { } waiting)
            {
                return;
            }

            var old = registration.Active;
            if (old is not null && !waiting.SkipWaiting && _clients.Any(c => c.Controller == old))
            {
                return;
            }

            version = waiting;
            registration.Waiting = null;
            registration.Active = version;
            version.State = ServiceWorkerState.Activating;
            old?.SetRedundant();
            moved = old is null ? [] : _clients.Where(c => c.Controller == old).ToList();
            foreach (var client in moved)
            {
                client.Controller = version;
            }
        }

        foreach (var client in moved)
        {
            client.Post(client.ControllerChanged);
        }

        NotifyStateChanged();
        await version.DispatchExtendableAsync("activate").ConfigureAwait(false);
        lock (_lock)
        {
            if (version.State == ServiceWorkerState.Activating)
            {
                version.State = ServiceWorkerState.Activated;
            }
        }

        NotifyStateChanged();
    }

    private static string WithoutFragment(Url url) => url.Fragment.Length == 0 ? url.Href : url.Href[..url.Href.IndexOf('#')];
}

/// <summary>The state of a service worker version, as <c>ServiceWorker.state</c> names it.</summary>
internal enum ServiceWorkerState { Parsed, Installing, Installed, Activating, Activated, Redundant }

/// <summary>A registration: its scope, the script URL of its newest worker and its installing, waiting and active worker.</summary>
internal sealed class ServiceWorkerRegistration(Url scope, Url scriptUrl)
{
    public Url Scope { get; } = scope;

    public Url ScriptUrl { get; set; } = scriptUrl;

    public ServiceWorkerVersion? Installing { get; set; }

    public ServiceWorkerVersion? Waiting { get; set; }

    public ServiceWorkerVersion? Active { get; set; }

    public bool Unregistered { get; set; }

    /// <summary>The tail of the registration's job queue.</summary>
    public Task Jobs { get; set; } = Task.CompletedTask;
}

/// <summary>
/// A top-level document as a client of the service workers: its URL, its controller (read and written under the manager's
/// lock), and what the document does when its controller or a registration changes, posted to its thread.
/// </summary>
internal sealed class ServiceWorkerClient(SynchronizationContext context, Url url, ServiceWorkerVersion? controller)
{
    public Url Url { get; } = url;

    public ServiceWorkerVersion? Controller { get; set; } = controller;

    public Action ControllerChanged { get; set; } = () => { };

    public Action StateChanged { get; set; } = () => { };

    public Action<ConsoleLevel, string, string, int> Console { get; set; } = (_, _, _, _) => { };

    public void Post(Action action) => context.Post(_ => action(), null);
}
