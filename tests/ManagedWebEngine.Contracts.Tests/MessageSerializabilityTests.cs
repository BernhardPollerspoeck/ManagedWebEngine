using System.Reflection;
using ManagedWebEngine.Host;
using ManagedWebEngine.Ipc;

namespace ManagedWebEngine.Contracts.Tests;

/// <summary>
/// Engine-host messages are plain data (design section 5): only allowed member types, and every message survives a
/// round trip through bytes in the wire format of the process boundary (Q10: System.Text.Json, <see cref="IpcSerializer"/>),
/// sent as its base type the way the boundary sends it.
/// </summary>
public sealed class MessageSerializabilityTests
{
    private static readonly Assembly HostAssembly = typeof(HostMessage).Assembly;

    public static TheoryData<string> MessageTypes() =>
        [.. HostAssembly.GetExportedTypes()
            .Where(t => !t.IsAbstract && (typeof(HostMessage).IsAssignableFrom(t) || typeof(EngineMessage).IsAssignableFrom(t)))
            .Select(t => t.Name)];

    [Fact]
    public void Every_message_is_a_sealed_record()
    {
        var types = MessageTypes().Select(row => FindType(row.Data)).ToList();

        Assert.NotEmpty(types);
        Assert.All(types, type =>
        {
            Assert.True(type.IsSealed, type.Name);
            Assert.NotNull(type.GetMethod("<Clone>$"));
        });
    }

    [Theory]
    [MemberData(nameof(MessageTypes))]
    public void Message_members_have_only_allowed_types(string typeName)
    {
        var type = FindType(typeName);
        var violations = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => !IsAllowed(p.PropertyType))
            .Select(p => $"{p.Name}: {p.PropertyType}")
            .ToList();

        Assert.Empty(violations);
    }

    [Theory]
    [MemberData(nameof(MessageTypes))]
    public void Message_round_trips_through_bytes(string typeName)
    {
        var type = FindType(typeName);
        var original = CreateSample(type);

        object copy = original switch
        {
            HostMessage message => IpcSerializer.DeserializeHostMessage(IpcSerializer.Serialize(message)),
            EngineMessage message => IpcSerializer.DeserializeEngineMessage(IpcSerializer.Serialize(message)),
            _ => throw new InvalidOperationException(type.Name),
        };

        Assert.IsType(type, copy);
        Assert.Equal(original, copy);
    }

    public static TheoryData<CursorKind> CursorKinds() => [.. Enum.GetValues<CursorKind>()];

    [Theory]
    [MemberData(nameof(CursorKinds))]
    public void Every_cursor_kind_round_trips_through_bytes(CursorKind cursor)
    {
        var original = new CursorChanged(new PageId(3), cursor);

        var copy = IpcSerializer.DeserializeEngineMessage(IpcSerializer.Serialize(original));

        Assert.Equal(original, copy);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Fullscreen_request_answer_and_exit_travel_over_the_wire(bool fullscreen)
    {
        var request = new FullscreenRequested(new PageId(4), fullscreen);

        var json = IpcSerializer.Serialize(request);

        Assert.Contains("\"$type\":\"FullscreenRequested\"", System.Text.Encoding.UTF8.GetString(json), StringComparison.Ordinal);
        Assert.Equal(request, IpcSerializer.DeserializeEngineMessage(json));
        HostMessage answer = new FullscreenAnswered(new PageId(4), fullscreen);
        Assert.Equal(answer, IpcSerializer.DeserializeHostMessage(IpcSerializer.Serialize(answer)));
        HostMessage exit = new ExitFullscreen(new PageId(4));
        Assert.Equal(exit, IpcSerializer.DeserializeHostMessage(IpcSerializer.Serialize(exit)));
    }

    [Fact]
    public void Page_crashed_travels_with_its_reason_over_the_wire()
    {
        Assert.Equal(typeof(byte), Enum.GetUnderlyingType(typeof(PageCrashReason)));
        // OutOfMemory (#1466) comes last, so the earlier values keep their numbers.
        Assert.Equal(["Exited", "Unresponsive", "OutOfMemory"], Enum.GetNames<PageCrashReason>());
        var crash = new PageCrashed(new PageId(3), PageCrashReason.Unresponsive, "The renderer process did not respond for 10 s and was ended.");

        var json = ManagedWebEngine.Ipc.IpcSerializer.Serialize(crash);

        Assert.Contains("\"$type\":\"PageCrashed\"", System.Text.Encoding.UTF8.GetString(json), StringComparison.Ordinal);
        Assert.Equal(crash, ManagedWebEngine.Ipc.IpcSerializer.DeserializeEngineMessage(json));
        var outOfMemory = new PageCrashed(new PageId(3), PageCrashReason.OutOfMemory, "The renderer process ran out of memory and ended.");
        Assert.Equal(outOfMemory, ManagedWebEngine.Ipc.IpcSerializer.DeserializeEngineMessage(ManagedWebEngine.Ipc.IpcSerializer.Serialize(outOfMemory)));
    }

    [Fact]
    public void Cursor_kind_keeps_its_first_values_and_has_every_css_cursor_keyword()
    {
        Assert.Equal(0, (int)CursorKind.Default);
        Assert.Equal(1, (int)CursorKind.Pointer);
        Assert.Equal(typeof(byte), Enum.GetUnderlyingType(typeof(CursorKind)));
        string[] keywords =
        [
            "Default", "None", "ContextMenu", "Help", "Pointer", "Progress", "Wait", "Cell", "Crosshair", "Text", "VerticalText",
            "Alias", "Copy", "Move", "NoDrop", "NotAllowed", "Grab", "Grabbing", "AllScroll", "ColResize", "RowResize", "NResize",
            "EResize", "SResize", "WResize", "NeResize", "NwResize", "SeResize", "SwResize", "EwResize", "NsResize", "NeswResize",
            "NwseResize", "ZoomIn", "ZoomOut",
        ];
        Assert.Equal(keywords.Order(), Enum.GetNames<CursorKind>().Order());
    }

    [Fact]
    public void Frame_ready_travels_with_its_holes_over_the_wire()
    {
        var frame = new FrameReady(new PageId(2), 9, 800, 600, 1.5f, new FrameBufferHandle(1, 3200, 1_920_000))
        {
            Holes = [new FrameHole(42, 10, 20, 320, 180)],
        };

        var copy = Assert.IsType<FrameReady>(IpcSerializer.DeserializeEngineMessage(IpcSerializer.Serialize(frame)));

        Assert.Equal(frame, copy);
        Assert.Equal([new FrameHole(42, 10, 20, 320, 180)], copy.Holes);
        Assert.NotEqual(frame, frame with { Holes = [] });
    }

    [Fact]
    public void A_message_without_or_with_an_unknown_type_is_rejected()
    {
        Assert.ThrowsAny<Exception>(() => IpcSerializer.DeserializeHostMessage("{\"Page\":{\"Value\":1}}"u8));
        Assert.ThrowsAny<Exception>(() => IpcSerializer.DeserializeHostMessage("{\"$type\":\"Unknown\",\"Page\":{\"Value\":1}}"u8));
        Assert.ThrowsAny<Exception>(() => IpcSerializer.DeserializeEngineMessage("{\"$type\":\"Navigate\",\"Page\":{\"Value\":1}}"u8));
    }

    [Fact]
    public void Proxy_password_does_not_show_in_the_text_of_a_message()
    {
        var proxy = new ProxySettings(ProxyScheme.Http, "proxy.test", 3128, "user", "top-secret", "intranet.test");

        var text = new SetProxy(new PageId(1), proxy).ToString();

        Assert.DoesNotContain("top-secret", text, StringComparison.Ordinal);
        Assert.Contains("Password = ***", text, StringComparison.Ordinal);
        Assert.Contains("Host = proxy.test, Port = 3128, User = user", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Favicon_compares_its_png_by_content_and_travels_over_the_wire()
    {
        var favicon = new FaviconChanged(new PageId(1), "https://example.test/favicon.ico", [0x89, (byte)'P', (byte)'N', (byte)'G']);

        Assert.Equal(favicon, new FaviconChanged(new PageId(1), "https://example.test/favicon.ico", [0x89, (byte)'P', (byte)'N', (byte)'G']));
        Assert.NotEqual(favicon, favicon with { Png = [1] });
        Assert.Equal(favicon, IpcSerializer.DeserializeEngineMessage(IpcSerializer.Serialize(favicon)));
    }

    [Fact]
    public void Navigate_defaults_to_get_and_form_messages_compare_their_body_by_content()
    {
        var plain = new Navigate(new PageId(1), new NavigationId(2), "https://example.test/");
        Assert.Equal((null, null, null), (plain.Method, plain.Body, plain.ContentType));

        Navigate Post(byte[] body) => new(new PageId(1), new NavigationId(2), "https://example.test/", "POST", body, "text/plain");
        Assert.Equal(Post([1, 2]), Post([1, 2]));
        Assert.NotEqual(Post([1, 2]), Post([1, 3]));
        Assert.NotEqual(plain, Post([]));

        FormSubmitted Form(byte[]? body) => new(new PageId(1), "https://example.test/", "POST", body, "text/plain");
        Assert.Equal(Form([7]), Form([7]));
        Assert.NotEqual(Form([7]), Form(null));
        Assert.Equal(new FormSubmitted(new PageId(1), "https://example.test/?q=1", "GET", null, null),
            new FormSubmitted(new PageId(1), "https://example.test/?q=1", "GET", null, null));
    }

    [Fact]
    public void Accessibility_messages_compare_their_nodes_by_content()
    {
        AccessibilityNode Node() => new(2, 1, 0, "button", "Save", "Saves the file", "", AccessibilityStates.Focusable
            | AccessibilityStates.Focused, 0, 8, 16, 80, 24);

        Assert.Equal(new AccessibilityTree(new PageId(1), 7, [Node()]), new AccessibilityTree(new PageId(1), 7, [Node()]));
        Assert.NotEqual(new AccessibilityTree(new PageId(1), 7, [Node()]), new AccessibilityTree(new PageId(1), 7, []));
        Assert.Equal(new AccessibilityTreeChanged(new PageId(1), [Node()], [3, 4]),
            new AccessibilityTreeChanged(new PageId(1), [Node()], [3, 4]));
        Assert.NotEqual(new AccessibilityTreeChanged(new PageId(1), [Node()], [3]),
            new AccessibilityTreeChanged(new PageId(1), [Node()], [4]));
    }

    [Fact]
    public void Print_messages_travel_over_the_wire_with_their_options_and_chunks()
    {
        var request = new PrintToPdf(new PageId(1), 3, 793.7f, 1122.5f, true, 96, null, 48, null, 0.5f, true, "1-2, 4");
        Assert.Equal(request, IpcSerializer.DeserializeHostMessage(IpcSerializer.Serialize(request)));

        var data = new PrintData(new PageId(1), 3, [37, 80, 68, 70]);
        Assert.Equal(data, new PrintData(new PageId(1), 3, [37, 80, 68, 70]));
        Assert.NotEqual(data, new PrintData(new PageId(1), 3, [37]));
        Assert.Equal(data, IpcSerializer.DeserializeEngineMessage(IpcSerializer.Serialize(data)));

        foreach (EngineMessage answer in (EngineMessage[])[new PrintFinished(new PageId(1), 3, 4, null),
                     new PrintFinished(new PageId(1), 3, 0, "No document."), new PrintRequested(new PageId(1))])
        {
            Assert.Equal(answer, IpcSerializer.DeserializeEngineMessage(IpcSerializer.Serialize(answer)));
        }
    }

    [Fact]
    public void Raster_print_requests_and_their_bands_travel_over_the_wire()
    {
        // The system print dialog (#1304): the printer's resolution in the request, the pages' pixels in bands.
        var request = new PrintToPdf(new PageId(1), 4, 793.7f, 1122.5f, false, null, null, null, null, 1, false, "2") { RasterScale = 6.25f };
        var back = Assert.IsType<PrintToPdf>(IpcSerializer.DeserializeHostMessage(IpcSerializer.Serialize(request)));
        Assert.Equal(request, back);
        Assert.Equal(6.25f, back.RasterScale);
        Assert.NotEqual(request, request with { RasterScale = 0 });

        var band = new PrintBand(new PageId(1), 4, 1, 2, 3, 2, [1, 2, 3, 4, 5, 6, 7, 8]);
        Assert.Equal(band, new PrintBand(new PageId(1), 4, 1, 2, 3, 2, [1, 2, 3, 4, 5, 6, 7, 8]));
        Assert.NotEqual(band, band with { Pixels = [1, 2, 3, 4, 5, 6, 7, 9] });
        Assert.NotEqual(band, band with { Top = 0 });
        Assert.Equal(band, IpcSerializer.DeserializeEngineMessage(IpcSerializer.Serialize(band)));
    }

    [Fact]
    public void Print_preview_requests_their_end_and_the_pages_numbers_sizes_and_total_travel_over_the_wire()
    {
        // The print preview (#1456): the pages to paint in the request, the page's number and size in its bands, the total.
        var request = new PrintToPdf(new PageId(1), 5, 793.7f, 1122.5f, false, null, null, null, null, 1, false, "2-") { RasterScale = 1.5f, PreviewPages = "3" };
        var back = Assert.IsType<PrintToPdf>(IpcSerializer.DeserializeHostMessage(IpcSerializer.Serialize(request)));
        Assert.Equal(request, back);
        Assert.Equal("3", back.PreviewPages);
        Assert.NotEqual(request, request with { PreviewPages = null });

        var end = new EndPrintPreview(new PageId(1));
        Assert.Equal(end, IpcSerializer.DeserializeHostMessage(IpcSerializer.Serialize(end)));

        var band = new PrintBand(new PageId(1), 5, 0, 2, 1, 0, [1, 2, 3, 4, 5, 6, 7, 8]) { PageNumber = 3, PageWidth = 1.5f, PageHeight = 0.5f };
        Assert.Equal(band, IpcSerializer.DeserializeEngineMessage(IpcSerializer.Serialize(band)));
        Assert.NotEqual(band, band with { PageNumber = 2 });
        Assert.NotEqual(band, band with { PageHeight = 1 });

        var finished = new PrintFinished(new PageId(1), 5, 1, null) { TotalPages = 4 };
        Assert.Equal(4, Assert.IsType<PrintFinished>(IpcSerializer.DeserializeEngineMessage(IpcSerializer.Serialize(finished))).TotalPages);
        Assert.NotEqual(finished, finished with { TotalPages = 3 });
    }

    [Fact]
    public void Performance_metrics_compare_their_long_tasks_by_content_and_travel_over_the_wire()
    {
        var request = new GetPerformanceMetrics(new PageId(3), 4);
        Assert.Equal(request, IpcSerializer.DeserializeHostMessage(IpcSerializer.Serialize(request)));

        PerformanceMetricsReported Answer(params LongTask[] tasks) => new(new PageId(3), 4,
            new PerformanceCounters(1234, 60, 12, 61, 7.25f, 60, 9.5f, 11, 13.75f, 250.5f, 300),
            new FramePhaseTimings(0.5f, 1.25f, 2, 3.5f), tasks,
            new PageContentCounts(2, 150, 7, 1, 3, 120_000, 1, null),
            new EngineProcessMemory(100_000_000, 120_000_000, 40_000_000, 900_000_000, 12, 3, 1, 0.4f));
        var answer = Answer(new LongTask(1, 1000, 210.5f, LongTaskKind.Script, "http://example.test/app.js"),
            new LongTask(2, 1300, 60, LongTaskKind.Other, ""));

        Assert.Equal(answer, Answer(answer.LongTasks.ToArray()));
        Assert.NotEqual(answer, Answer(answer.LongTasks[0]));
        var json = IpcSerializer.Serialize(answer);
        Assert.Contains("\"$type\":\"PerformanceMetricsReported\"", System.Text.Encoding.UTF8.GetString(json), StringComparison.Ordinal);
        Assert.Equal(answer, IpcSerializer.DeserializeEngineMessage(json));
    }

    [Fact]
    public void Performance_metrics_carry_the_split_of_long_tasks_the_longest_tasks_and_the_full_style_recalculations_over_the_wire()
    {
        var task = new LongTask(7, 2000, 180, LongTaskKind.StyleLayout, "http://example.test/app.js")
        {
            ScriptMs = 40.5f,
            StyleMs = 90.25f,
            LayoutMs = 45,
            RestyledElements = 12_000,
            FullStyleRecalcs = 3,
            FullStyleRecalcReasons = StyleRecalcReasons.Insertion | StyleRecalcReasons.StyleSheets,
            ParseMs = 3.5f,
            PaintMs = 4,
            RasterMs = 5.25f,
            BoxTreeMs = 6,
            TextMs = 7.75f,
            ImageDecodeMs = 8,
            WaitMs = 9.5f,
            OtherMs = 10,
        };
        var answer = new PerformanceMetricsReported(new PageId(3), 4, new PerformanceCounters(1234, 60, 12, 61, 7.25f, 60, 9.5f, 11, 13.75f, 250.5f, 300),
            new FramePhaseTimings(0.5f, 1.25f, 2, 3.5f), [task], new PageContentCounts(2, 150, 7, 1, 3, 120_000, 1, null),
            new EngineProcessMemory(100_000_000, 120_000_000, 40_000_000, 900_000_000, 12, 3, 1, 0.4f))
        {
            LongestTasks = [task, new LongTask(2, 100, 90, LongTaskKind.Script, "")],
            RestyledElements = 50_000,
            FullStyleRecalcs = [new(StyleRecalcReasons.Initial, 1), new(StyleRecalcReasons.Insertion, 17)],
        };

        var back = Assert.IsType<PerformanceMetricsReported>(IpcSerializer.DeserializeEngineMessage(IpcSerializer.Serialize(answer)));
        Assert.Equal(answer, back);
        Assert.Equal(task, back.LongestTasks[0]);
        Assert.Equal(StyleRecalcReasons.Insertion | StyleRecalcReasons.StyleSheets, back.LongTasks[0].FullStyleRecalcReasons);
        Assert.NotEqual(answer, answer with { LongestTasks = [task] });
        Assert.NotEqual(answer, answer with { RestyledElements = 1 });
        Assert.NotEqual(answer, answer with { FullStyleRecalcs = [new(StyleRecalcReasons.Initial, 1)] });
        Assert.NotEqual(task, task with { StyleMs = 1 });
        // The rest's split (#1648) travels too.
        Assert.Equal((3.5f, 4f, 5.25f, 6f, 7.75f, 8f, 9.5f, 10f), (back.LongTasks[0].ParseMs, back.LongTasks[0].PaintMs, back.LongTasks[0].RasterMs,
            back.LongTasks[0].BoxTreeMs, back.LongTasks[0].TextMs, back.LongTasks[0].ImageDecodeMs, back.LongTasks[0].WaitMs, back.LongTasks[0].OtherMs));
    }

    [Fact]
    public void Select_options_compares_its_choices_by_content_and_travels_over_the_wire()
    {
        SelectOptions Request(params string[] choices) => new(new PageId(1), 5, 9, [.. choices.Select(c => new OptionChoice(c))]);

        Assert.Equal(Request("a", "Beta"), Request("a", "Beta"));
        Assert.NotEqual(Request("a", "Beta"), Request("a"));
        Assert.NotEqual(Request("a"), Request("b"));

        var json = IpcSerializer.Serialize(Request("a", "Beta"));
        Assert.Contains("\"$type\":\"SelectOptions\"", System.Text.Encoding.UTF8.GetString(json), StringComparison.Ordinal);
        Assert.Equal(Request("a", "Beta"), IpcSerializer.DeserializeHostMessage(json));

        var answer = new OptionsSelected(new PageId(1), 5, "The select is disabled.");
        Assert.Equal(answer, IpcSerializer.DeserializeEngineMessage(IpcSerializer.Serialize(answer)));
        var ok = new OptionsSelected(new PageId(1), 5, null);
        Assert.Equal(ok, IpcSerializer.DeserializeEngineMessage(IpcSerializer.Serialize(ok)));
    }

    [Fact]
    public void File_picker_messages_compare_their_lists_by_content_and_travel_over_the_wire()
    {
        var request = new FilePickerRequested(new PageId(2), 7, [new FileAcceptToken("image/*"), new FileAcceptToken(".pdf")], true, false);
        Assert.Equal(request, new FilePickerRequested(new PageId(2), 7, [new FileAcceptToken("image/*"), new FileAcceptToken(".pdf")], true, false));
        Assert.NotEqual(request, request with { Accept = [new FileAcceptToken("image/*")] });
        var json = IpcSerializer.Serialize(request);
        Assert.Contains("\"$type\":\"FilePickerRequested\"", System.Text.Encoding.UTF8.GetString(json), StringComparison.Ordinal);
        Assert.Equal(request, IpcSerializer.DeserializeEngineMessage(json));

        var chosen = new FilesChosen(new PageId(2), 7, [new ChosenFile("/tmp/a b.txt"), new ChosenFile("/tmp/d/c.txt", "d/c.txt")]);
        Assert.NotEqual(chosen, chosen with { Paths = [] });
        Assert.Equal(chosen, IpcSerializer.DeserializeHostMessage(IpcSerializer.Serialize(chosen)));
        var cancel = new FilesChosen(new PageId(2), 7, []);
        Assert.Equal(cancel, IpcSerializer.DeserializeHostMessage(IpcSerializer.Serialize(cancel)));
    }

    private static Type FindType(string name) => HostAssembly.GetExportedTypes().Single(t => t.Name == name);

    // int, long, float, bool, string, enums of Host.Abstractions, byte[], int[] (ids), other plain records of Host.Abstractions and
    // arrays of those records, also as optional (nullable) values.
    private static bool IsAllowed(Type type) =>
        Nullable.GetUnderlyingType(type) is { } underlying ? IsAllowed(underlying) :
        type == typeof(int) || type == typeof(long) || type == typeof(float) || type == typeof(bool) || type == typeof(string)
        || type == typeof(byte[]) || type == typeof(int[])
        || (type.IsArray && type.GetElementType() is { Assembly: var assembly, IsValueType: true } element && assembly == HostAssembly
            && IsAllowed(element))
        || (type.IsEnum && type.Assembly == HostAssembly)
        || (type.Assembly == HostAssembly && type.IsValueType
            && type.GetProperties(BindingFlags.Public | BindingFlags.Instance).All(p => IsAllowed(p.PropertyType)));

    private static object CreateSample(Type type)
    {
        var constructor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var arguments = constructor.GetParameters().Select((p, i) => SampleValue(p.ParameterType, i + 1)).ToArray();
        return constructor.Invoke(arguments);
    }

    private static object SampleValue(Type type, int seed)
    {
        if (type == typeof(int)) return seed;
        if (type == typeof(long)) return (long)seed * 1_000_000_007L;
        if (type == typeof(float)) return seed + 0.5f;
        if (type == typeof(bool)) return true;
        if (type == typeof(string)) return $"value {seed} äö \"quoted\"";
        if (type == typeof(byte[])) return new byte[] { 1, 2, (byte)seed };
        if (type.IsArray)
        {
            var array = Array.CreateInstance(type.GetElementType()!, 2);
            array.SetValue(SampleValue(type.GetElementType()!, seed), 0);
            array.SetValue(SampleValue(type.GetElementType()!, seed + 1), 1);
            return array;
        }

        if (type.IsEnum)
        {
            var values = Enum.GetValues(type);
            return values.GetValue(values.Length - 1)!;
        }

        return CreateSample(type);
    }
}
