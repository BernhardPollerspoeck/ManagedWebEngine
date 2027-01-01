// ManagedWebEngine's replacement of WPT's resources/testharnessreport.js (not the upstream file): writes the harness
// status and every subtest result to the console as one line, "wpt-testharness-result " followed by JSON, which
// tests/ManagedWebEngine.Conformance.Wpt reads. Each finished subtest is also written at once as
// "wpt-testharness-subtest " followed by its JSON, so the runner keeps them should testharness.js itself fail later.
// {"status": harness status, "message": ..., "tests": [{"name": ..., "status": subtest status, "message": ...}]}
// Harness status: 0 OK, 1 ERROR, 2 TIMEOUT, 3 PRECONDITION_FAILED. Subtest status: 0 PASS, 1 FAIL, 2 TIMEOUT,
// 3 NOTRUN, 4 PRECONDITION_FAILED.
(function () {
  var marker = "wpt-testharness-result ";
  var subtestMarker = "wpt-testharness-subtest ";
  if (typeof add_completion_callback !== "function") {
    console.log(marker + JSON.stringify({ status: 1, message: "testharness.js did not load", tests: [] }));
    return;
  }

  // The harness gives up after 8 s, before the runner's 10 s per page, so slow pages still report their subtests.
  // No output (#1639), as WPT's own runner (wptrunner) sets it: the runner reads the console line, not the page, and with
  // output testharness.js records every assert and appends a results table with a row per assert (about 49,000 rows on
  // some webaudio pages), which alone took longer than the runner's 10 s per page.
  setup({ timeout_multiplier: 0.8, output: false });
  function subtest(test) {
    return { name: String(test.name), status: test.status, message: test.message === null ? null : String(test.message) };
  }

  add_result_callback(function (test) {
    console.log(subtestMarker + JSON.stringify(subtest(test)));
  });
  add_completion_callback(function (tests, harness_status) {
    var results = [];
    for (var i = 0; i < tests.length; i++) {
      results.push(subtest(tests[i]));
    }

    console.log(marker + JSON.stringify({
      status: harness_status.status,
      message: harness_status.message === null ? null : String(harness_status.message),
      tests: results
    }));
  });
})();
