using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// The web view core's mail mode (#1457): the page is created with the mail policy, links, refreshes and forms only raise
/// LinkClicked, the blocked remote content is reported and the host's release goes to the engine.
/// </summary>
public sealed class MailModeTests
{
    private static readonly PageId Page = CoreHarness.Page;

    [Fact]
    public async Task The_mail_policy_and_a_release_asked_for_early_go_with_the_page_after_its_first_navigation()
    {
        var context = new QueueContext();
        var engine = new ScriptedEngineConnection();
        var core = new WebViewCore(context) { Connection = engine, MailMode = true };
        core.Navigate("file:///mail.html");
        core.AllowRemoteContent();
        core.StartReading();
        core.SetViewport(400, 300, 1);

        Assert.Equal(ContentPolicy.Mail, Assert.IsType<CreatePage>(engine.Sent[0]).Content);
        Assert.Equal("file:///mail.html", Assert.IsType<Navigate>(engine.Sent[^2]).Url);
        Assert.Equal(new AllowRemoteContent(Page), engine.Sent[^1]);

        core.MailMode = false;
        Assert.Equal(new SetContentPolicy(Page, ContentPolicy.Default), engine.Sent[^1]);
        core.AllowRemoteContent();
        Assert.Equal(new AllowRemoteContent(Page), engine.Sent[^1]);
        core.StopReading();
        await engine.DisposeAsync();
    }

    [Fact]
    public async Task Links_refreshes_and_forms_only_raise_the_event_and_never_navigate()
    {
        await using var harness = CoreHarness.Start("file:///mail.html");
        var core = harness.Core;
        var sent = harness.Engine.Sent.Count;
        core.MailMode = true;
        var clicked = new List<(string Url, WebViewLinkKind Kind)>();
        core.LinkClicked += (_, e) => clicked.Add((e.Url, e.Kind));

        harness.Deliver(new LinkClicked(Page, "https://shop.test/offer"));
        harness.Deliver(new NavigationRequested(Page, "https://shop.test/refresh", true));
        harness.Deliver(new FormSubmitted(Page, "https://shop.test/subscribe", "POST", [1, 2], "application/x-www-form-urlencoded"));

        // A refresh is no action of the person: the host can tell it from a click and must not open it as one.
        Assert.Equal([("https://shop.test/offer", WebViewLinkKind.Link), ("https://shop.test/refresh", WebViewLinkKind.Refresh),
            ("https://shop.test/subscribe", WebViewLinkKind.Form)], clicked);
        // Only the policy went out; no navigation, and the history stays.
        Assert.Equal([new SetContentPolicy(Page, ContentPolicy.Mail)], harness.Engine.Sent.Skip(sent));
        Assert.Equal(["file:///mail.html"], core.History.Entries);
    }

    [Fact]
    public async Task The_blocked_remote_content_is_reported()
    {
        await using var harness = CoreHarness.Start("file:///mail.html");
        var reports = new List<WebViewRemoteContentBlockedEventArgs>();
        harness.Core.RemoteContentBlocked += (_, e) => reports.Add(e);

        harness.Deliver(new RemoteContentBlocked(Page, 3, [new BlockedOrigin("https://cdn.test"), new BlockedOrigin("https://tracker.test")]));

        var report = Assert.Single(reports);
        Assert.Equal(3, report.Count);
        Assert.Equal(["https://cdn.test", "https://tracker.test"], report.Origins);
    }
}
