using Jint;
using Jint.Native;
using Jint.Runtime;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>CharacterData, Text, CDATASection, Comment and ProcessingInstruction.</summary>
internal sealed partial class DomBindings
{
    private void DefineCharacterData()
    {
        var data = Interface("CharacterData", "Node");
        Accessor(data, "data", t => This<CharacterData>(t).Data, (t, value) => This<CharacterData>(t).Data = NullToEmpty(value));
        Accessor(data, "length", t => This<CharacterData>(t).Length);
        Method(data, "appendData", 1, (t, args) =>
        {
            This<CharacterData>(t).AppendData(Text(args, 0, "appendData"));
            return JsValue.Undefined;
        });
        Method(data, "insertData", 2, (t, args) =>
        {
            This<CharacterData>(t).ReplaceData(Offset(args, 0), 0, Text(args, 1, "insertData"));
            return JsValue.Undefined;
        });
        Method(data, "deleteData", 2, (t, args) =>
        {
            This<CharacterData>(t).ReplaceData(Offset(args, 0), Offset(args, 1), string.Empty);
            return JsValue.Undefined;
        });
        Method(data, "replaceData", 3, (t, args) =>
        {
            This<CharacterData>(t).ReplaceData(Offset(args, 0), Offset(args, 1), Text(args, 2, "replaceData"));
            return JsValue.Undefined;
        });
        Method(data, "substringData", 2, (t, args) =>
        {
            var text = This<CharacterData>(t).Data;
            var offset = Offset(args, 0);
            if (offset > text.Length)
            {
                throw new DomException("IndexSizeError", "The offset is outside the data.");
            }

            return text.Substring(offset, Math.Min(Offset(args, 1), text.Length - offset));
        });
        DefineChildNode(data);
        DefineNonDocumentTypeChildNode(data);

        Interface("Text", "CharacterData");
        Interface("CDATASection", "Text");
        Interface("Comment", "CharacterData");
        var instruction = Interface("ProcessingInstruction", "CharacterData");
        Accessor(instruction, "target", t => This<ProcessingInstruction>(t).Target);
    }

    /// <summary>An unsigned long offset or count (WebIDL: modulo 2^32); values past int range are clamped.</summary>
    private static int Offset(JsValue[] args, int index)
    {
        var value = args.Length > index ? TypeConverter.ToUint32(args[index]) : 0u;
        return (int)Math.Min(value, int.MaxValue);
    }
}
