namespace ManagedWebEngine.Dom.Tests;

/// <summary>The validity states, candidates and labels of <see cref="FormValidation"/> (#1315).</summary>
public sealed class FormValidationTests
{
    private static Element Add(Element parent, string localName, params (string Name, string Value)[] attributes)
    {
        var element = parent.NodeDocument.CreateElement(localName);
        foreach (var (name, value) in attributes)
        {
            element.SetAttribute(name, value);
        }

        parent.AppendChild(element);
        return element;
    }

    [Fact]
    public void Each_broken_constraint_sets_its_flag_and_a_custom_message_comes_first()
    {
        var (_, _, _, body) = TestDocuments.CreateHtml();
        var required = Add(body, "input", ("required", ""));
        var range = Add(body, "input", ("type", "number"), ("min", "5"), ("max", "10"), ("step", "2"), ("value", "4"));
        var url = Add(body, "input", ("type", "url"), ("value", "/relative"));
        var lengths = Add(body, "input", ("minlength", "3"), ("maxlength", "1"));
        lengths.GetOrCreateFormState(string.Empty).SetValue("ab", 2);

        Assert.Equal(ValidityFlags.ValueMissing, FormValidation.Validity(required));
        Assert.Equal(ValidityFlags.RangeUnderflow | ValidityFlags.StepMismatch, FormValidation.Validity(range));
        Assert.Equal(ValidityFlags.TypeMismatch, FormValidation.Validity(url));
        Assert.Equal(ValidityFlags.TooShort | ValidityFlags.TooLong, FormValidation.Validity(lengths));
        Assert.Equal("Please lengthen this text to 3 characters or more.", FormValidation.ValidationMessage(lengths));

        required.CustomValidityMessage = "Custom";
        Assert.Equal(ValidityFlags.ValueMissing | ValidityFlags.CustomError, FormValidation.Validity(required));
        Assert.Equal("Custom", FormValidation.ValidationMessage(required));
    }

    [Fact]
    public void Barred_controls_do_not_validate_but_keep_their_custom_error()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var fieldset = Add(body, "fieldset", ("disabled", ""));
        var legend = Add(fieldset, "legend");
        var inLegend = Add(legend, "input", ("required", ""));
        var inside = Add(fieldset, "input", ("required", ""));
        var hidden = Add(body, "input", ("type", "hidden"));
        var plain = Add(body, "button", ("type", "button"));
        var submit = Add(body, "button");
        var datalist = Add(body, "datalist");
        var listed = Add(datalist, "input", ("required", ""));
        hidden.CustomValidityMessage = "x";

        Assert.True(FormValidation.WillValidate(inLegend));
        Assert.False(FormValidation.WillValidate(inside));
        Assert.Null(FormValidation.ValidationMessage(inside));
        Assert.Equal(ValidityFlags.None, FormValidation.Validity(inside));
        Assert.False(FormValidation.WillValidate(hidden));
        Assert.Equal(ValidityFlags.CustomError, FormValidation.Validity(hidden));
        Assert.Null(FormValidation.ValidationMessage(hidden));
        Assert.False(FormValidation.WillValidate(plain));
        Assert.True(FormValidation.WillValidate(submit));
        Assert.False(FormValidation.WillValidate(listed));
        Assert.False(FormValidation.WillValidate(fieldset));
        Assert.False(FormValidation.WillValidate(document.CreateElement("output")));
    }

    [Fact]
    public void Labels_are_the_for_labels_of_the_first_element_with_the_id_and_the_wrapping_label()
    {
        var (_, _, _, body) = TestDocuments.CreateHtml();
        var before = Add(body, "label", ("for", "t"));
        var wrapping = Add(body, "label");
        var control = Add(wrapping, "input", ("id", "t"));
        var after = Add(body, "label", ("for", "t"));
        var duplicate = Add(body, "input", ("id", "t"));
        var other = Add(body, "label", ("for", "other"));

        Assert.Equal([before, wrapping, after], FormValidation.Labels(control));
        Assert.Empty(FormValidation.Labels(duplicate));
        Assert.Same(control, FormValidation.LabeledControl(before));
        Assert.Null(FormValidation.LabeledControl(other));

        control.SetAttribute("type", "hidden");
        Assert.Empty(FormValidation.Labels(control));
    }
}
