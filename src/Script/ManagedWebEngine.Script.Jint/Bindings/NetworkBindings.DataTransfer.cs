using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The native half of DataTransfer, DataTransferItemList and DataTransferItem (#1423): the script objects of the prelude work
/// on the engine's <see cref="DataTransfer"/> (the clipboard events' data and drag and drop's, #1424) through opaque handles,
/// one per data transfer and item in this realm. Files cross as [name, type, lastModified, bytes as a binary string].
/// </summary>
internal sealed partial class NetworkBindings
{
    private readonly ConditionalWeakTable<object, Handle> _handles = new();
    private JsValue? _transferOf;
    private JsValue? _handleOfTransfer;

    /// <summary>The opaque script handle of an engine object.</summary>
    private sealed class Handle(Engine engine, object target) : ObjectInstance(engine)
    {
        public object Target { get; } = target;
    }

    /// <summary>The script DataTransfer of <paramref name="transfer"/>: the same object for the same data transfer.</summary>
    public JsValue WrapDataTransfer(DataTransfer? transfer) =>
        transfer is null || _transferOf is null ? JsValue.Null : _engine.Call(_transferOf, HandleOf(transfer));

    /// <summary>The engine's data transfer of a script DataTransfer; null for any other value.</summary>
    public DataTransfer? UnwrapDataTransfer(JsValue value) =>
        _handleOfTransfer is not null && _engine.Call(_handleOfTransfer, value) is Handle { Target: DataTransfer transfer } ? transfer : null;

    private Handle HandleOf(object target) => _handles.GetValue(target, t => new Handle(_engine, t));

    private static T Target<T>(JsValue[] args, int index) where T : class =>
        args.Length > index && args[index] is Handle { Target: T target } ? target : throw new JavaScriptException("Illegal invocation");

    private static string Arg(JsValue[] args, int index) => args.Length > index ? TypeConverter.ToString(args[index]) : string.Empty;

    private void DefineDataTransferNatives(JsObject native)
    {
        native.Set("dtRegister", Function("dtRegister", (_, args) =>
        {
            _transferOf = args[0];
            _handleOfTransfer = args[1];
            return JsValue.Undefined;
        }));
        native.Set("dtNew", Function("dtNew", (_, _) => HandleOf(new DataTransfer())));
        native.Set("dtGetData", Function("dtGetData", (_, args) => Target<DataTransfer>(args, 0).GetData(Arg(args, 1))));
        native.Set("dtSetData", Function("dtSetData", (_, args) =>
        {
            Target<DataTransfer>(args, 0).SetData(Arg(args, 1), Arg(args, 2));
            return JsValue.Undefined;
        }));
        native.Set("dtClearData", Function("dtClearData", (_, args) =>
        {
            Target<DataTransfer>(args, 0).ClearData(args.Length > 1 && !args[1].IsNull() ? Arg(args, 1) : null);
            return JsValue.Undefined;
        }));
        native.Set("dtTypes", Function("dtTypes", (_, args) =>
            new JsArray(_engine, [.. Target<DataTransfer>(args, 0).Types.Select(type => (JsValue)type)])));
        native.Set("dtItems", Function("dtItems", (_, args) =>
            new JsArray(_engine, [.. Target<DataTransfer>(args, 0).Items.Select(item => (JsValue)HandleOf(item))])));
        native.Set("dtItem", Function("dtItem", (_, args) =>
        {
            // [kind, type, data or file entry]; the third is null while the data transfer is protected.
            var item = Target<DataTransferItem>(args, 0);
            var transfer = Target<DataTransfer>(args, 1);
            JsValue data = transfer.Mode == DataTransferMode.Protected || !transfer.Items.Contains(item) ? JsValue.Null
                : item.File is { } file ? FileEntry(file) : item.Data;
            return new JsArray(_engine, [item.Kind, item.Type, data]);
        }));
        native.Set("dtFiles", Function("dtFiles", (_, args) =>
        {
            var transfer = Target<DataTransfer>(args, 0);
            if (transfer.Mode == DataTransferMode.Protected)
            {
                return new JsArray(_engine);
            }

            return new JsArray(_engine, [.. transfer.Items.Where(item => item.File is not null)
                .Select(item => (JsValue)new JsArray(_engine, [HandleOf(item), FileEntry(item.File!)]))]);
        }));
        native.Set("dtAddString", Function("dtAddString", (_, args) =>
        {
            var added = Target<DataTransfer>(args, 0).AddString(Arg(args, 1), Arg(args, 2), out var exists);
            return exists ? JsBoolean.False : added is null ? JsValue.Null : HandleOf(added);
        }));
        native.Set("dtAddFile", Function("dtAddFile", (_, args) =>
        {
            var file = new SelectedFile(Arg(args, 1), Arg(args, 2), (long)TypeConverter.ToNumber(args[3]), FromBinary(Arg(args, 4)));
            return Target<DataTransfer>(args, 0).AddFile(file) is { } added ? HandleOf(added) : JsValue.Null;
        }));
        native.Set("dtRemove", Function("dtRemove", (_, args) =>
        {
            Target<DataTransfer>(args, 0).RemoveAt((int)TypeConverter.ToNumber(args[1]));
            return JsValue.Undefined;
        }));
        native.Set("dtClear", Function("dtClear", (_, args) =>
        {
            Target<DataTransfer>(args, 0).Clear();
            return JsValue.Undefined;
        }));
        native.Set("dtEffect", Function("dtEffect", (_, args) =>
        {
            var transfer = Target<DataTransfer>(args, 0);
            return Arg(args, 1) == "drop" ? transfer.DropEffect : transfer.EffectAllowed;
        }));
        native.Set("dtSetEffect", Function("dtSetEffect", (_, args) =>
        {
            var transfer = Target<DataTransfer>(args, 0);
            if (Arg(args, 1) == "drop")
            {
                transfer.DropEffect = Arg(args, 2);
            }
            else
            {
                transfer.EffectAllowed = Arg(args, 2);
            }

            return JsValue.Undefined;
        }));
        native.Set("dtSetDragImage", Function("dtSetDragImage", (_, args) =>
        {
            // setDragImage (#1424): an element (an img or any other) and the pointer's offset in it.
            if (args.Length > 1 && args[1] is NodeWrapper { Node: Element element })
            {
                Target<DataTransfer>(args, 0).SetDragImage(element, TypeConverter.ToNumber(args.At(2)), TypeConverter.ToNumber(args.At(3)));
            }

            return JsValue.Undefined;
        }));
        native.Set("dtWritable", Function("dtWritable", (_, args) => Target<DataTransfer>(args, 0).Mode == DataTransferMode.ReadWrite));
    }

    private JsArray FileEntry(SelectedFile file) => new(_engine, [file.Name, file.Type, file.LastModified, Binary(file.Bytes)]);
}
