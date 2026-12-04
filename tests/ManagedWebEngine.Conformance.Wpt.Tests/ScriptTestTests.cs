using ManagedWebEngine.Conformance.Wpt;

namespace ManagedWebEngine.Conformance.Wpt.Tests;

public sealed class ScriptTestTests
{
    [Fact]
    public void Meta_lines_are_read_until_the_first_other_line()
    {
        var metadata = ScriptTest.ParseMetadata("""
            // META: title=Encoding & <decoding>
            //META: timeout=long
            // META: global=window,dedicatedworker
            // META: script=resources/encodings.js
            // META: script=/common/subset-tests.js
            // META: variant=?1-1000
            // META: variant=?1001-last

            // META: script=ignored.js
            test(() => {});
            """.Replace("\n", "\r\n"));

        Assert.Equal("Encoding & <decoding>", metadata.Title);
        Assert.Equal("long", metadata.Timeout);
        Assert.Equal(["resources/encodings.js", "/common/subset-tests.js"], metadata.Scripts);
        Assert.Equal(["?1-1000", "?1001-last"], metadata.Variants);
        Assert.Equal(["window", "dedicatedworker"], metadata.Globals);
    }

    [Fact]
    public void A_script_without_meta_lines_has_none()
    {
        var metadata = ScriptTest.ParseMetadata("'use strict';\n// META: script=late.js\n");

        Assert.Null(metadata.Title);
        Assert.Null(metadata.Timeout);
        Assert.Empty(metadata.Scripts);
        Assert.Empty(metadata.Variants);
        Assert.Empty(metadata.Globals);
    }

    [Fact]
    public void Any_and_window_tests_get_one_window_page_per_variant()
    {
        Assert.Equal(["url/a.any.html"], ScriptTest.TestPages("url/a.any.js", ScriptTest.ParseMetadata("")));
        Assert.Equal(["dom/events/b.window.html"], ScriptTest.TestPages("dom/events/b.window.js", ScriptTest.ParseMetadata("")));
        Assert.Equal(["encoding/c.any.html?1-10", "encoding/c.any.html?11-last"],
            ScriptTest.TestPages("encoding/c.any.js", ScriptTest.ParseMetadata("// META: variant=?1-10\n// META: variant=?11-last\n")));
        Assert.Equal(["url/d.any.html"], ScriptTest.TestPages("url/d.any.js", ScriptTest.ParseMetadata("// META: global=window,worker\n")));
        Assert.Equal(["url/e.any.html"], ScriptTest.TestPages("url/e.any.js", ScriptTest.ParseMetadata("// META: global=default\n")));
    }

    [Fact]
    public void A_worker_only_any_test_has_no_window_page()
    {
        Assert.Empty(ScriptTest.TestPages("html/dom/idlharness.any.js", ScriptTest.ParseMetadata("// META: global=worker\n")));
        Assert.Empty(ScriptTest.TestPages("a.any.js", ScriptTest.ParseMetadata("// META: global=dedicatedworker,sharedworker\n")));
    }

    [Fact]
    public void A_wrapper_page_stands_for_its_script()
    {
        Assert.Equal("/url/a.any.js", ScriptTest.ScriptOf("/url/a.any.html"));
        Assert.Equal("/dom/b.window.js", ScriptTest.ScriptOf("/dom/b.window.html"));
        Assert.Null(ScriptTest.ScriptOf("/dom/c.html"));
        Assert.True(ScriptTest.IsScriptTest("url/a.any.js"));
        Assert.True(ScriptTest.IsScriptTest("dom/b.window.js"));
        Assert.False(ScriptTest.IsScriptTest("dom/c.worker.js"));
        Assert.False(ScriptTest.IsScriptTest("dom/common.js"));
    }

    [Fact]
    public void The_any_wrapper_is_the_page_wptserve_generates_for_the_window()
    {
        var metadata = ScriptTest.ParseMetadata("// META: title=A & B\n// META: timeout=long\n// META: script=resources/x.js\n// META: script=/common/y.js\n");

        Assert.Equal("""
            <!doctype html>
            <meta charset=utf-8>
            <meta name="timeout" content="long">
            <title>A &amp; B</title>
            <script>
            self.GLOBAL = {
              isWindow: function() { return true; },
              isWorker: function() { return false; },
              isShadowRealm: function() { return false; },
            };
            </script>
            <script src="/resources/testharness.js"></script>
            <script src="/resources/testharnessreport.js"></script>
            <script src="resources/x.js"></script>
            <script src="/common/y.js"></script>
            <div id=log></div>
            <script src="/url/a.any.js"></script>

            """.ReplaceLineEndings("\n"), ScriptTest.Wrapper("/url/a.any.js", metadata));
    }

    [Fact]
    public void The_window_wrapper_has_no_global_object_and_only_a_long_timeout()
    {
        var metadata = ScriptTest.ParseMetadata("// META: timeout=normal\n");

        Assert.Equal("""
            <!doctype html>
            <meta charset=utf-8>
            <script src="/resources/testharness.js"></script>
            <script src="/resources/testharnessreport.js"></script>
            <div id=log></div>
            <script src="/dom/events/b.window.js"></script>

            """.ReplaceLineEndings("\n"), ScriptTest.Wrapper("/dom/events/b.window.js", metadata));
    }
}
