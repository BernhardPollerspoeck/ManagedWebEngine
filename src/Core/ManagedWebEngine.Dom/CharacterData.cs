namespace ManagedWebEngine.Dom;

/// <summary>The base of text, comment and processing instruction nodes.</summary>
public abstract class CharacterData : Node
{
    private string _data;

    private protected CharacterData(Document document, NodeType nodeType, string data) : base(document, nodeType) =>
        _data = data;

    public string Data
    {
        get => _data;
        set => ReplaceDataCore(0, _data.Length, value ?? string.Empty);
    }

    public int Length => _data.Length;

    public override string? NodeValue
    {
        get => _data;
        set => Data = value ?? string.Empty;
    }

    public override string? TextContent
    {
        get => _data;
        set => Data = value ?? string.Empty;
    }

    public void AppendData(string data) => ReplaceDataCore(_data.Length, 0, data ?? string.Empty);

    /// <summary>The DOM standard's "replace data".</summary>
    public void ReplaceData(int offset, int count, string data) => ReplaceDataCore(offset, count, data ?? string.Empty);

    private void ReplaceDataCore(int offset, int count, string data)
    {
        NodeDocument.VerifyAccess();
        if (offset < 0 || offset > _data.Length)
        {
            throw new DomException("IndexSizeError", "The offset is outside the data.");
        }

        if (count < 0)
        {
            throw new DomException("IndexSizeError", "The count is negative.");
        }

        count = Math.Min(count, _data.Length - offset);
        var oldValue = _data;
        _data = string.Concat(_data.AsSpan(0, offset), data, _data.AsSpan(offset + count));
        NodeDocument.MarkLayoutDirty();
        if (NodeDocument.HasShadowRoots && ParentNode is Element { IsHtml: true, LocalName: HtmlNames.Style } style
            && style.GetRoot() is ShadowRoot root)
        {
            root.MarkStyleSheetsDirty();
        }

        NodeDocument.MutationListener?.CharacterDataChanged(this, oldValue);
        if (NodeDocument.HasMutationObservers)
        {
            MutationRecords.QueueCharacterData(this, oldValue);
        }
    }
}

/// <summary>A text node. Not sealed: <see cref="CDataSection"/> derives.</summary>
public class Text : CharacterData
{
    internal Text(Document document, string data) : this(document, NodeType.Text, data)
    {
    }

    private protected Text(Document document, NodeType nodeType, string data) : base(document, nodeType, data)
    {
    }

    public override string NodeName => "#text";
}

/// <summary>A CDATA section; only in foreign content (SVG/MathML).</summary>
public sealed class CDataSection : Text
{
    internal CDataSection(Document document, string data) : base(document, NodeType.CDataSection, data)
    {
    }

    public override string NodeName => "#cdata-section";
}

/// <summary>A comment node.</summary>
public sealed class Comment : CharacterData
{
    internal Comment(Document document, string data) : base(document, NodeType.Comment, data)
    {
    }

    public override string NodeName => "#comment";
}

/// <summary>A processing instruction node.</summary>
public sealed class ProcessingInstruction : CharacterData
{
    internal ProcessingInstruction(Document document, string target, string data)
        : base(document, NodeType.ProcessingInstruction, data) => Target = target;

    public override string NodeName => Target;

    public string Target { get; }
}
