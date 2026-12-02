using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Core.Tests;

/// <summary>The editing operations of text controls on the form control state (#1179).</summary>
public sealed class TextFieldsTests
{
    private readonly Document _document = new(Fakes.Url("https://example.test/"));
    private readonly Element _body;

    public TextFieldsTests()
    {
        _body = Add(Add(_document, "html"), "body");
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("text", true)]
    [InlineData("search", true)]
    [InlineData("email", true)]
    [InlineData("url", true)]
    [InlineData("tel", true)]
    [InlineData("password", true)]
    [InlineData("number", true)]
    [InlineData("unknown", true)]
    [InlineData("checkbox", false)]
    [InlineData("submit", false)]
    [InlineData("hidden", false)]
    public void Input_types_edited_as_text(string? type, bool expected)
    {
        var input = type is null ? Add(_body, "input") : Add(_body, "input", ("type", type));

        Assert.Equal(expected, TextFields.IsTextControl(input));
        Assert.True(TextFields.IsTextControl(Add(_body, "textarea")));
    }

    [Fact]
    public void The_state_starts_from_the_value_attribute_with_the_caret_at_its_end()
    {
        var input = Add(_body, "input", ("value", "hello"));

        var state = TextFields.StateOf(input);

        Assert.Equal("hello", state.Value);
        Assert.Equal(5, state.Caret);
        Assert.False(state.Dirty);
        Assert.Same(state, input.FormState);
    }

    [Fact]
    public void A_textarea_starts_from_its_text_with_normalized_line_feeds()
    {
        var textarea = Add(_body, "textarea");
        textarea.AppendChild(_document.CreateTextNode("one\r\ntwo"));

        Assert.Equal("one\ntwo", TextFields.StateOf(textarea).Value);
    }

    [Fact]
    public void Typing_inserts_at_the_caret_and_replaces_the_selection()
    {
        var input = Add(_body, "input", ("value", "held"));
        var state = TextFields.StateOf(input);
        state.Select(3, 3);

        Assert.True(TextFields.Insert(input, "lo wor"));
        Assert.Equal("hello word", state.Value);
        Assert.Equal(9, state.Caret);
        Assert.True(state.Dirty);

        state.Select(6, 10);
        Assert.True(TextFields.Insert(input, "there"));
        Assert.Equal("hello there", state.Value);
        Assert.Equal(11, state.Caret);
    }

    [Fact]
    public void Changing_the_value_or_selection_marks_layout_dirty()
    {
        var input = Add(_body, "input");
        var state = TextFields.StateOf(input);
        _document.ClearLayoutDirty();

        TextFields.Insert(input, "a");

        Assert.True(_document.Flags.HasFlag(NodeFlags.LayoutDirty));
        _document.ClearLayoutDirty();
        state.Select(0, 1);
        Assert.True(_document.Flags.HasFlag(NodeFlags.LayoutDirty));
    }

    [Fact]
    public void A_single_line_field_drops_line_breaks_and_a_textarea_keeps_them()
    {
        var input = Add(_body, "input");
        var textarea = Add(_body, "textarea");

        TextFields.Insert(input, "a\r\nb\nc");
        TextFields.Insert(textarea, "a\r\nb");

        Assert.Equal("abc", input.FormState!.Value);
        Assert.Equal("a\nb", textarea.FormState!.Value);
    }

    [Fact]
    public void Maxlength_cuts_what_does_not_fit()
    {
        var input = Add(_body, "input", ("maxlength", "5"), ("value", "abc"));

        Assert.True(TextFields.Insert(input, "defgh"));
        Assert.Equal("abcde", input.FormState!.Value);
        Assert.False(TextFields.Insert(input, "x"));

        // Replacing a selection frees its room.
        input.FormState.Select(0, 2);
        Assert.True(TextFields.Insert(input, "xyz"));
        Assert.Equal("xycde", input.FormState.Value);
    }

    [Fact]
    public void Readonly_and_disabled_fields_do_not_change()
    {
        var readOnly = Add(_body, "input", ("readonly", ""), ("value", "fixed"));
        var disabled = Add(_body, "textarea", ("disabled", ""));

        Assert.False(TextFields.Insert(readOnly, "x"));
        Assert.False(TextFields.DeleteBackward(readOnly, word: false));
        Assert.False(TextFields.DeleteForward(readOnly, word: false));
        Assert.False(TextFields.Insert(disabled, "x"));
        Assert.Equal("fixed", TextFields.StateOf(readOnly).Value);

        // A readonly field still moves its caret and selects.
        Assert.True(TextFields.Move(readOnly, "Home", control: false, shift: true));
        Assert.Equal("fixed", TextFields.SelectedText(readOnly));
    }

    [Fact]
    public void Backspace_and_delete_remove_a_character_a_word_or_the_selection()
    {
        var input = Add(_body, "input", ("value", "one two three"));
        var state = TextFields.StateOf(input);

        Assert.True(TextFields.DeleteBackward(input, word: false));
        Assert.Equal("one two thre", state.Value);
        Assert.True(TextFields.DeleteBackward(input, word: true));
        Assert.Equal("one two ", state.Value);

        state.Select(0, 0);
        Assert.True(TextFields.DeleteForward(input, word: false));
        Assert.Equal("ne two ", state.Value);
        Assert.True(TextFields.DeleteForward(input, word: true));
        Assert.Equal("two ", state.Value);
        Assert.False(TextFields.DeleteBackward(input, word: false));

        state.Select(1, 3);
        Assert.True(TextFields.DeleteBackward(input, word: false));
        Assert.Equal("t ", state.Value);
        Assert.Equal(1, state.Caret);
    }

    [Fact]
    public void Backspace_removes_a_whole_surrogate_pair()
    {
        var input = Add(_body, "input", ("value", "a😀"));

        TextFields.DeleteBackward(input, word: false);

        Assert.Equal("a", input.FormState!.Value);
    }

    [Fact]
    public void Arrows_home_and_end_move_the_caret_and_shift_extends_the_selection()
    {
        var input = Add(_body, "input", ("value", "hello world"));
        var state = TextFields.StateOf(input);

        TextFields.Move(input, "Home", control: false, shift: false);
        Assert.Equal(0, state.Caret);
        TextFields.Move(input, "ArrowRight", control: false, shift: false);
        Assert.Equal(1, state.Caret);
        TextFields.Move(input, "ArrowRight", control: true, shift: true);
        Assert.Equal((1, 6, SelectionDirection.Forward), (state.SelectionStart, state.SelectionEnd, state.SelectionDirection));
        Assert.Equal("ello ", TextFields.SelectedText(input));

        // Without Shift, Left collapses the selection to its start.
        TextFields.Move(input, "ArrowLeft", control: false, shift: false);
        Assert.Equal((1, 1), (state.SelectionStart, state.SelectionEnd));

        TextFields.Move(input, "End", control: false, shift: true);
        TextFields.Move(input, "ArrowLeft", control: true, shift: true);
        Assert.Equal("ello ", TextFields.SelectedText(input));

        TextFields.Move(input, "ArrowLeft", control: false, shift: true);
        Assert.Equal(5, state.Caret);
        Assert.Equal(1, state.Anchor);

        // Backwards past the anchor the selection turns around.
        TextFields.Move(input, "Home", control: false, shift: true);
        Assert.Equal((0, 1, SelectionDirection.Backward), (state.SelectionStart, state.SelectionEnd, state.SelectionDirection));

        TextFields.Move(input, "ArrowDown", control: false, shift: false);
        Assert.Equal(11, state.Caret);
        TextFields.Move(input, "ArrowUp", control: false, shift: false);
        Assert.Equal(0, state.Caret);
    }

    [Fact]
    public void In_a_textarea_home_end_up_and_down_follow_its_lines()
    {
        var textarea = Add(_body, "textarea");
        TextFields.Insert(textarea, "first line\nab\nthird");
        var state = textarea.FormState!;
        state.Select(8, 8);

        TextFields.Move(textarea, "ArrowDown", control: false, shift: false);
        Assert.Equal(13, state.Caret); // the end of "ab", the shorter line
        TextFields.Move(textarea, "ArrowDown", control: false, shift: false);
        Assert.Equal(16, state.Caret); // column 2 of "third"
        TextFields.Move(textarea, "Home", control: false, shift: false);
        Assert.Equal(14, state.Caret);
        TextFields.Move(textarea, "ArrowUp", control: false, shift: false);
        Assert.Equal(11, state.Caret);
        TextFields.Move(textarea, "End", control: false, shift: false);
        Assert.Equal(13, state.Caret);
        TextFields.Move(textarea, "Home", control: true, shift: false);
        Assert.Equal(0, state.Caret);
        TextFields.Move(textarea, "End", control: true, shift: false);
        Assert.Equal(19, state.Caret);
    }

    [Fact]
    public void Select_all_selects_the_value_and_a_password_is_never_copied()
    {
        var text = Add(_body, "input", ("value", "visible"));
        var password = Add(_body, "input", ("type", "password"), ("value", "secret"));

        TextFields.SelectAll(text);
        TextFields.SelectAll(password);

        Assert.Equal("visible", TextFields.SelectedText(text));
        Assert.Equal(string.Empty, TextFields.SelectedText(password));
        Assert.Equal((0, 6), (password.FormState!.SelectionStart, password.FormState.SelectionEnd));
    }

    private Element Add(Node parent, string name, params (string Name, string Value)[] attributes)
    {
        var element = _document.CreateElement(name);
        foreach (var (attribute, value) in attributes)
        {
            element.SetAttribute(attribute, value);
        }

        parent.AppendChild(element);
        return element;
    }
}
