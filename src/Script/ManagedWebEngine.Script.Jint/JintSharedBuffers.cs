using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using ManagedWebEngine.Wasm;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// SharedArrayBuffers across realms (#1256): Jint keeps a SharedArrayBuffer's bytes in a managed array, and its type, its
/// constructor over given bytes and the bytes themselves are internal. Posting one to a worker needs a SharedArrayBuffer
/// of the worker's realm over the same array, so this reaches them by reflection, without changing Jint (the owner's
/// decision on #1256, also for the JS API's shared memories). A Jint update can break it: the lookups fail with an
/// InvalidOperationException naming the member when a SharedArrayBuffer is posted (ordinary ArrayBuffers are not affected), and the end-to-end test of a worker waiting on a posted buffer
/// (CrossOriginIsolationTests in Core.Tests) catches a change of behaviour. Atomics.wait/notify of different engines meet
/// on the same array, as Jint keeps its waiters per array for the whole process. A shared WebAssembly memory (#1312) joins
/// that list too (<see cref="WaiterList"/>): its wait and notify instructions use Jint's waiters of the memory's array, so
/// Atomics in JavaScript and in WebAssembly wake each other (the end-to-end tests in WasmTests of Host.Headless.Tests).
/// </summary>
internal static class JintSharedBuffers
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // Looked up on first use, not in a type initializer: a missing member then fails only the SharedArrayBuffer at hand,
    // with its own message, and ordinary ArrayBuffers keep working (IsShared is false without the type).
    private static readonly Type? SharedType = typeof(Engine).Assembly.GetType("Jint.Native.JsSharedArrayBuffer");

    // JsSharedArrayBuffer(Engine engine, byte[] data, uint? arrayBufferMaxByteLength, uint byteLength)
    private static readonly Lazy<ConstructorInfo?> Constructor = new(() =>
        SharedType?.GetConstructor(Members, [typeof(Engine), typeof(byte[]), typeof(uint?), typeof(uint)]));

    private static readonly Lazy<MethodInfo?> Data = new(() => typeof(JsArrayBuffer).GetProperty("ArrayBufferData", Members)?.GetMethod);

    public static bool IsShared(JsArrayBuffer buffer) => SharedType?.IsInstanceOfType(buffer) == true;

    /// <summary>The memory of a SharedArrayBuffer itself, not a copy.</summary>
    public static byte[] Bytes(JsArrayBuffer buffer) =>
        (byte[])(Data.Value ?? throw Missing("the property JsArrayBuffer.ArrayBufferData")).Invoke(buffer, null)!;

    /// <summary>A SharedArrayBuffer of <paramref name="engine"/> over <paramref name="data"/>; its prototype is still ArrayBuffer's.</summary>
    public static ObjectInstance Create(Engine engine, byte[] data) => Create(engine, data, (uint)data.Length, null);

    /// <summary>
    /// A SharedArrayBuffer of <paramref name="engine"/> over the first <paramref name="length"/> bytes of <paramref name="data"/>,
    /// growable up to <paramref name="maxLength"/> when given; its prototype is still ArrayBuffer's.
    /// </summary>
    public static ObjectInstance Create(Engine engine, byte[] data, uint length, uint? maxLength) =>
        (ObjectInstance)(Constructor.Value ?? throw Missing("the constructor JsSharedArrayBuffer(Engine, byte[], uint?, uint)"))
            .Invoke([engine, data, maxLength, length]);

    private static readonly ConditionalWeakTable<byte[], IWasmWaiterList> WaiterLists = new();

    /// <summary>The waiter list of a shared WebAssembly memory over <paramref name="data"/>: Jint's Atomics waiters of the same array, one per array.</summary>
    public static IWasmWaiterList WaiterList(byte[] data) => WaiterLists.GetValue(data, d => new JintWaiterList(d));

    /// <summary>
    /// Jint's process-wide waiters (AtomicsInstance._waiters, keyed by the array and the byte index), as Atomics.wait and
    /// Atomics.notify use them: a waiter is a Waiter in the WaiterList of its key, which a notify marks Notified and pulses
    /// under the waiter's SyncRoot.
    /// </summary>
    private sealed class JintWaiterList(byte[] data) : IWasmWaiterList
    {
        private static readonly Lazy<WaiterMembers> Jint = new(WaiterMembers.Find);

        public object Add(long address)
        {
            var members = Jint.Value;
            var key = members.Key(data, (int)address);
            var lists = members.Lists;
            var list = lists[key];
            if (list is null)
            {
                lock (members)
                {
                    // Jint adds with GetOrAdd; an Add that loses that race finds Jint's list on the second look.
                    list = lists[key];
                    if (list is null)
                    {
                        list = Activator.CreateInstance(members.ListType, nonPublic: true)!;
                        try
                        {
                            lists.Add(key, list);
                        }
                        catch (ArgumentException)
                        {
                            list = lists[key]!;
                        }
                    }
                }
            }

            var waiter = Activator.CreateInstance(members.WaiterType, nonPublic: true)!;
            members.AddSync.Invoke(list, [waiter]);
            return waiter;
        }

        public bool Wait(object waiter, int milliseconds)
        {
            var members = Jint.Value;
            var root = members.SyncRoot.Invoke(waiter, null)!;
            lock (root)
            {
                if (!(bool)members.Notified.Invoke(waiter, null)!)
                {
                    Monitor.Wait(root, milliseconds);
                }

                return (bool)members.Notified.Invoke(waiter, null)!;
            }
        }

        public bool Remove(long address, object waiter)
        {
            // Jint marks a waiter Notified under its list's lock as it takes it out, so after RemoveSync the flag is final.
            var members = Jint.Value;
            if (members.Lists[members.Key(data, (int)address)] is { } list)
            {
                members.RemoveSync.Invoke(list, [waiter]);
            }

            return (bool)members.Notified.Invoke(waiter, null)!;
        }

        public int Notify(long address, int count)
        {
            var members = Jint.Value;
            Thread.MemoryBarrier();
            return members.Lists[members.Key(data, (int)address)] is { } list ? (int)members.NotifyWaiters.Invoke(list, [count])! : 0;
        }
    }

    private sealed record WaiterMembers(IDictionary Lists, ConstructorInfo KeyConstructor, Type ListType, Type WaiterType, MethodInfo AddSync,
        MethodInfo RemoveSync, MethodInfo NotifyWaiters, MethodInfo SyncRoot, MethodInfo Notified)
    {
        public object Key(byte[] data, int byteIndex) => KeyConstructor.Invoke([data, byteIndex]);

        public static WaiterMembers Find()
        {
            const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var atomics = typeof(Engine).Assembly.GetType("Jint.Native.Atomics.AtomicsInstance") ?? throw Missing("the type AtomicsInstance");
            Type Nested(string name) => atomics.GetNestedType(name, BindingFlags.NonPublic | BindingFlags.Public) ?? throw Missing($"the type AtomicsInstance.{name}");
            MethodInfo Method(Type type, string name) => type.GetMethod(name, Members) ?? throw Missing($"the method {type.Name}.{name}");
            MethodInfo Getter(Type type, string name) => type.GetProperty(name, Members)?.GetMethod ?? throw Missing($"the property {type.Name}.{name}");
            var key = Nested("WaiterKey");
            var list = Nested("WaiterList");
            var waiter = Nested("Waiter");
            return new WaiterMembers(
                atomics.GetField("_waiters", Static)?.GetValue(null) as IDictionary ?? throw Missing("the field AtomicsInstance._waiters"),
                key.GetConstructor(Members, [typeof(object), typeof(int)]) ?? throw Missing("the constructor WaiterKey(object, int)"),
                list, waiter, Method(list, "AddSync"), Method(list, "RemoveSync"), Method(list, "NotifyWaiters"),
                Getter(waiter, "SyncRoot"), Getter(waiter, "Notified"));
        }
    }

    private static InvalidOperationException Missing(string member) =>
        new($"This Jint version has no {member}; sharing SharedArrayBuffers and shared WebAssembly memories between realms needs it (see JintSharedBuffers).");
}
