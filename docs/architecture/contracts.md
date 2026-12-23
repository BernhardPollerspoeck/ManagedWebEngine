# ManagedWebEngine: Contracts of the first milestone

Status: decided. As of: 2026-12-01. The person accepted every recommendation of section 9.1, Q15 option (a) and Q17 option (b) (2026-12-01). The foundation ticket (#1122) implemented the DOM, every Abstractions project and the Core skeleton from this document; what implementing changed or completed is listed in section 9.3.

This document fixes the own DOM, every contract of the first milestone, the messages between engine and host, the project dependency graph and the cut into work packages. The foundation ticket implements the Abstractions and the DOM from it; the work packages in section 7 implement the rest.

Input: `browser-engine-plan.md` (cited as "the plan") and the rules in `CLAUDE.md`. Where this document refines or deviates from the plan (or from `CLAUDE.md`), it says so in a box marked **Refinement** or **Deviation**; all of them are collected again in section 9.2. Decisions the plan leaves open are not settled silently: they are listed in section 9.1 with options and a recommendation. The sketches below use the recommended option and are marked "(see Q*n*)" where an open question decides them.

**First milestone (M1):** a static page (HTML, CSS, text, images, no JavaScript) renders in an Avalonia demo window with an address bar, and as PNG in a headless host. Layout covers block, inline, flexbox and tables. html5lib-tests come with the HTML parser. First implementations: AngleSharp (HTML, CSS), HarfBuzzSharp (text), SkiaSharp (paint, image decoding), the runtime's HttpClient (net), Avalonia (demo host). Stack: .NET 11 (`net11.0`), C#, xUnit v3.

The C# below are signature sketches: they fix names, shapes, ownership and sync/async. Doc comments, argument validation, `IDisposable` plumbing and obvious overloads are left out. Members marked `// M1: unused` exist so that the shape does not change later; implementations may ignore them in M1.

Building block versions checked for this document (NuGet cache, public API read by reflection): AngleSharp 1.5.0, AngleSharp.Css 1.0.0-beta.157, HarfBuzzSharp 8.3.1.5, SkiaSharp 3.119.4 (4.x exists too). For Avalonia only the version in the cache (12.1.3) was noted; its API was **not** checked by reflection, the demo host description (section 4.9) relies on its long-standing `WriteableBitmap` API and the Host.Demo work package verifies it. The foundation ticket pins the versions.

---

## 1. Principles

These are the rules of the plan (section "Architecture and modularity") as they apply to the contracts.

1. **One abstraction project per module, one or more implementations.** A contract lives in `ManagedWebEngine.<Module>.Abstractions`. An implementation lives in `ManagedWebEngine.<Module>.<Implementation>`. The abstraction projects are the boundaries of the work packages: a worker gets one contract and its contract tests.
2. **Own types in the contracts.** No public member of an `*.Abstractions` project, of `ManagedWebEngine.Dom` or of the host messages uses a type from a third-party library: not as a parameter, return type, property, generic argument, base type, attribute or exception. These types must never appear in a contract:
   - AngleSharp and AngleSharp.Css: `IDocument`, `IHtmlDocument`, `INode`, `IElement`, `IAttr`, `HtmlParser`, `HtmlParserOptions`, `HtmlToken`, `TextSource`, `ICssStyleSheet`, `ICssRule`, `ICssStyleRule`, `ICssStyleDeclaration`, `ICssProperty`, `ICssValue`, `ISelector`, `Priority`, `CssParser`, any `AngleSharp.*` type.
   - SkiaSharp: `SKCanvas`, `SKSurface`, `SKBitmap`, `SKImage`, `SKPixmap`, `SKCodec`, `SKTypeface`, `SKFont`, `SKFontManager`, `SKPaint`, `SKColor`, `SKRect`, `SKPoint`, `SKMatrix`, `SKPath`, `SKTextBlob`, `SKData`, any `SkiaSharp.*` type.
   - HarfBuzzSharp: `Blob`, `Face`, `Font`, `Buffer`, `GlyphInfo`, `GlyphPosition`, `Feature`, `Script`, `Direction`, `Language`, any `HarfBuzzSharp.*` type.
   - Avalonia: `Bitmap`, `WriteableBitmap`, `Visual`, `Control`, `KeyEventArgs`, `PointerEventArgs`, `Key`, `KeyModifiers`, `PixelSize`, `Size`, `Point`, `Rect`, any `Avalonia.*` type.
   - Jint (later): `Engine`, `JsValue`, `ObjectInstance`, any `Jint.*` type.
   - Any other NuGet package type, including `Microsoft.Extensions.*` (no DI container types in contracts).

   Allowed in contracts are the engine's own types and these BCL types: primitives, `string`, `ReadOnlySpan<T>`/`Span<T>`, `ReadOnlyMemory<T>`/`Memory<T>`, arrays of the above, `IReadOnlyList<T>`/`IReadOnlyDictionary<TKey,TValue>`, `Task`/`ValueTask`, `CancellationToken`, `IAsyncEnumerable<T>`, `Stream` (in-process contracts only), `TimeSpan`, `DateTimeOffset`, `Exception` subclasses defined by us. `System.Uri`, `System.Text.Encoding`, `HttpRequestMessage`/`HttpResponseMessage`/`HttpHeaders` are **not** used in contracts: they would bind every later implementation to the semantics of one BCL implementation (URLs see Q6, encodings are WHATWG labels as `string`).
3. **The DOM is the core, not a module.** `ManagedWebEngine.Dom` is one concrete implementation, not an interface with swappable implementations. Everything else docks onto it. Because it is concrete, the fine seams (style and layout reading the DOM, later the JS bindings) are plain non-virtual calls. Shared primitive types of all contracts (geometry, colour, URL) live in the same assembly, because the plan says the Dom project holds the "core types of all contracts" (**Refinement:** they get their own namespace `ManagedWebEngine.Primitives` inside the Dom assembly so the DOM namespace stays clean).
4. **Coarse seams are easy, fine seams decide performance.** Coarse seams (network, parser: bytes in, DOM out, paint backend: display list in, pixels out, image decoder, hosts) are interfaces called a few times per page; an interface call, an allocation per call and a copy across the seam are fine there. Fine seams (DOM to style, DOM to layout, later JS to DOM) are called millions of times per page; there the contract uses concrete sealed classes, direct references, struct enumerators and no allocation per call (section 3).
5. **Engine to host is message-capable.** Everything between engine and host is asynchronous and serializable: plain data records, no live object references, no callbacks, no streams (section 5). This is the one decision the plan says cannot be retrofitted.
6. **Sync where CPU-bound, async where I/O-bound.** Network and the engine-host channel are asynchronous (`Task`/`ValueTask`, `IAsyncEnumerable`). Parsing, style, layout, shaping, decoding and painting are synchronous methods; the caller (Core) decides on which thread they run. A contract never blocks on I/O inside a synchronous method.
7. **Error handling, uniformly:**
   - Malformed content (HTML, CSS, a broken image, an unknown property) is never an exception. Parsers recover as the specifications say; problems are reported as data (parse error lists, `null`/failed results).
   - I/O failures (network) are an exception of our own type with an error kind (`NetException`), never a third-party or `HttpRequestException` leaking through.
   - Cancellation is always `OperationCanceledException` through the passed `CancellationToken`.
   - Programming errors (null arguments, wrong thread, use after dispose) throw the usual `ArgumentException`, `InvalidOperationException`, `ObjectDisposedException`.
   - DOM mutation errors throw `DomException` with the specification's error name (section 2.4), so bindings can map it to a JS `DOMException` later.
8. **Implementations are swappable by contract tests.** Every contract gets contract tests in `tests/ManagedWebEngine.Contracts.Tests` that run against every implementation (section 8). An implementation is done when they pass.

---

## 2. Own DOM (`ManagedWebEngine.Dom`)

Project: `src/Core/ManagedWebEngine.Dom`. Namespace `ManagedWebEngine.Dom` (nodes) and `ManagedWebEngine.Primitives` (shared types, section 2.8). No dependencies.

The DOM follows the WHATWG DOM standard in names and semantics, restricted to what M1 needs plus what keeps the shape stable for the JS bindings later. It is the only place where the document tree exists: AngleSharp's tree is converted into it and thrown away (section 4.2).

### 2.1 Node types

```csharp
namespace ManagedWebEngine.Dom;

public enum NodeType : ushort   // values as in the DOM standard
{
    Element = 1, Text = 3, CDataSection = 4, ProcessingInstruction = 7, Comment = 8,
    Document = 9, DocumentType = 10, DocumentFragment = 11,
}

public abstract class Node
{
    public NodeType NodeType { get; }
    public abstract string NodeName { get; }
    public Document? OwnerDocument { get; }         // as in the DOM standard: null for a Document
    public Document NodeDocument { get; }           // the standard's "node document": never null, a Document returns itself; what the engine uses

    // Tree links: plain fields behind non-virtual properties (fine seam, section 3).
    public Node? ParentNode { get; }
    public Element? ParentElement { get; }
    public Node? FirstChild { get; }
    public Node? LastChild { get; }
    public Node? PreviousSibling { get; }
    public Node? NextSibling { get; }
    public bool HasChildNodes { get; }
    public ChildNodeEnumerable ChildNodes { get; }  // struct enumerable, no allocation
    public bool IsConnected { get; }                // in a Document's tree

    public virtual string? NodeValue { get; set; }
    public virtual string? TextContent { get; set; }

    // Tree mutation (section 2.3)
    public Node AppendChild(Node node);
    public Node InsertBefore(Node node, Node? child);
    public Node RemoveChild(Node child);
    public Node ReplaceChild(Node node, Node child);
    public void Remove();
    public bool Contains(Node? other);

    // Invalidation state (section 2.6)
    public NodeFlags Flags { get; }
}

public readonly struct ChildNodeEnumerable { public ChildNodeEnumerator GetEnumerator(); public int Count { get; } }
public struct ChildNodeEnumerator { public Node Current { get; } public bool MoveNext(); }

public sealed class Document : Node
{
    public Url Url { get; }
    public string CharacterSet { get; set; }        // WHATWG encoding name, e.g. "UTF-8"; set by the parser (read-only for script later)
    public string ContentType { get; }              // "text/html" in M1
    public DocumentMode Mode { get; set; }          // set by the parser (quirks)
    public void MarkLayoutDirty();                   // sets LayoutDirty on the document; DOM mutations call it, Core calls it e.g. after an image finished loading
    public void ClearLayoutDirty();                  // called by Core after a layout pass
    public DocumentType? Doctype { get; }
    public Element? DocumentElement { get; }
    public Element? Head { get; }
    public Element? Body { get; }
    public string Title { get; }                    // text of the first <title>

    public Document(Url url, string contentType = "text/html");

    public Element CreateElement(string localName);                       // HTML namespace, lower-cased
    public Element CreateElementNS(string? namespaceUri, string qualifiedName);
    public Text CreateTextNode(string data);
    public Comment CreateComment(string data);
    public DocumentFragment CreateDocumentFragment();
    public DocumentType CreateDocumentType(string name, string publicId, string systemId);
    public ProcessingInstruction CreateProcessingInstruction(string target, string data);

    public Element? GetElementById(string id);       // backed by an id map, O(1)

    public IDomMutationListener? MutationListener { get; set; }            // section 2.6
    public object? EngineData { get; set; }          // per-document slot for Core (e.g. style sheets); one owner
}

public enum DocumentMode : byte { NoQuirks, LimitedQuirks, Quirks }

public sealed class DocumentType : Node
{
    public string Name { get; }
    public string PublicId { get; }
    public string SystemId { get; }
}

public sealed class DocumentFragment : Node { }

public abstract class CharacterData : Node
{
    public string Data { get; set; }
    public int Length { get; }
    public void AppendData(string data);
    public void ReplaceData(int offset, int count, string data);
}

public class Text : CharacterData { }               // not sealed: CDataSection derives
public sealed class CDataSection : Text { }          // only in foreign content (SVG/MathML)
public sealed class Comment : CharacterData { }
public sealed class ProcessingInstruction : CharacterData { public string Target { get; } }
```

### 2.2 Elements, attributes, namespaces

```csharp
public static class Namespaces
{
    public const string Html   = "http://www.w3.org/1999/xhtml";
    public const string Svg    = "http://www.w3.org/2000/svg";
    public const string MathML = "http://www.w3.org/1998/Math/MathML";
    public const string XLink  = "http://www.w3.org/1999/xlink";
    public const string Xml    = "http://www.w3.org/XML/1998/namespace";
    public const string Xmlns  = "http://www.w3.org/2000/xmlns/";
}

public class Element : Node
{
    public string? NamespaceUri { get; }
    public string? Prefix { get; }
    public string LocalName { get; }                 // interned, see below
    public string TagName { get; }                   // upper-cased qualified name for HTML elements
    public bool IsHtml { get; }                      // NamespaceUri == Namespaces.Html, cached

    // Attributes
    public AttributeList Attributes { get; }
    public string? GetAttribute(string qualifiedName);
    public string? GetAttributeNS(string? namespaceUri, string localName);
    public void SetAttribute(string qualifiedName, string value);
    public void SetAttributeNS(string? namespaceUri, string qualifiedName, string value);
    public bool RemoveAttribute(string qualifiedName);
    public bool HasAttribute(string qualifiedName);

    // Cached for selector matching (fine seam)
    public string? Id { get; }                       // value of the id attribute, interned
    public ClassList ClassList { get; }              // split class attribute, interned tokens

    public Element? FirstElementChild { get; }
    public Element? NextElementSibling { get; }
    public Element? PreviousElementSibling { get; }

    // Style slot (section 2.5): written only by the style engine
    public object? StyleData { get; set; }
}

public sealed class TemplateElement : Element        // <template> in the HTML namespace
{
    public DocumentFragment Content { get; }         // owned by an inert template document
}

public readonly record struct Attribute(string? NamespaceUri, string? Prefix, string LocalName, string Value)
{
    public string QualifiedName { get; }
}

public sealed class AttributeList                     // compact array, insertion order kept
{
    public int Count { get; }
    public Attribute this[int index] { get; }
    public AttributeEnumerator GetEnumerator();       // struct enumerator
}

public readonly struct ClassList
{
    public int Count { get; }
    public string this[int index] { get; }
    public bool Contains(string className);           // ordinal; quirks-mode case folding by the caller
}
```

Decisions inside the DOM (technical, no open question):

- **One `Element` class in M1**, plus `TemplateElement` (the parser and html5lib-tests need template contents as a separate fragment). Per-interface classes (`HTMLImageElement`, ...) arrive with the Web APIs. `Document.CreateElement*` then goes through an element factory keyed by namespace and local name; adding that later does not change any signature above.
- **Attributes are values, not nodes.** `Attr` nodes (DOM standard) are created lazily by the bindings later; style and layout never need them. This keeps attribute lookup an array scan without allocations.
- **Names are interned.** Local names, attribute names, ids and class tokens go through a process-wide name table (`DomNames.Intern(string)`), pre-seeded with all names from the HTML, SVG and MathML specifications, exposed as constants (`HtmlNames.Div`, `HtmlNames.Img`, ...). Ordinal string equality is always correct; reference equality is an allowed fast path for interned names. Selector matching uses it.
- **The name table is the one thread-safe part of the DOM** and the explicit exception to the "no locks, no concurrent collections" rule of section 2.7: parsers on worker threads and the engine threads of several pages intern names at the same time. The seeded well-known names are a frozen, read-only set (lock-free reads); names not in it go into a `ConcurrentDictionary<string, string>` (lock-free reads, synchronized inserts). Interning is called while building nodes, never on the style or layout hot path, which only compares the already interned strings.
- **Namespaces** follow the DOM standard. HTML elements created by the HTML parser are in `Namespaces.Html`; `<svg>` and `<math>` subtrees get their namespaces and the parser's attribute adjustments (needed by html5lib-tests, not rendered in M1).

### 2.3 Tree mutation API

Mutation methods follow the DOM standard's algorithms ("pre-insert", "remove", "replace", "adopt") including their validity checks. The parser uses the same public API as everyone else; there is no hidden parser-only insertion path that skips invalidation, except that the parser may insert into a `Document` before it is handed to Core (see threading, section 2.7), when no listener is attached.

- Inserting a node that has a parent removes it from the old parent first. Inserting a `DocumentFragment` moves its children.
- A node from another `Document` is adopted (its `NodeDocument` changes).
- `TextContent` setter replaces all children with one `Text` node.
- `Element.SetAttribute` for `id` and `class` updates the cached `Id`, `ClassList` and the document's id map.

### 2.4 Errors

```csharp
public sealed class DomException : Exception
{
    public string Name { get; }      // "HierarchyRequestError", "NotFoundError", "InvalidCharacterError", "NamespaceError", ...
    public DomException(string name, string message);
}
```

### 2.5 How style data and layout boxes attach to nodes

- **Style data attaches to elements, through one slot.** `Element.StyleData` (type `object?`) holds the computed style of that element, written only by the style engine and read through the typed accessor `ElementStyle.Of(element)` in `Css.Abstractions` (section 4.3). The slot is typed `object` because `Dom` cannot reference `Css.Abstractions` (that would be a cycle); the cast to a sealed class is one type-handle compare. Text nodes have no slot: they use their parent element's style. (See Q3 for the alternative, a side table.)
- **Layout boxes deliberately do not attach to nodes in M1.** The box tree and the fragment tree point to their nodes (`Box.Node`, `Fragment.Node`), not the other way round. M1 lays out the whole document after every change, so it never needs node-to-box lookups. Incremental layout added the `LayoutData` slot on `Node` (#1478, 9.134): it keeps the boxes an element generated for the next build; boxes still point to nodes, not the other way round for callers.
- **The JS wrapper slot** (`Node.ScriptWrapper`) is not added in M1, see section 3.3.

### 2.6 Change notification and dirty flags

Two mechanisms, both synchronous, both cheap when nothing listens:

1. **Dirty flags on the nodes**, set by the DOM itself on every mutation, read and cleared by the style engine and Core.

```csharp
[Flags]
public enum NodeFlags : ushort
{
    None = 0,
    StyleDirty      = 1 << 0,   // this element's computed style must be recomputed
    ChildStyleDirty = 1 << 1,   // some descendant has StyleDirty (set on all ancestors up to the document)
    SubtreeStyleDirty = 1 << 2, // whole subtree must be recomputed (e.g. inherited property, class change with descendant selectors)
    LayoutDirty     = 1 << 3,   // on the Document only: the document must be laid out again
    StateStyleDirty = 1 << 4,   // an ElementState flag changed; the style engine decides what to recompute
    SelfLayoutDirty = 1 << 5,   // this node's boxes are built again (#1478)
    ChildLayoutDirty = 1 << 6,  // some flat-tree descendant has SelfLayoutDirty
}

public abstract partial class Node
{
    public void MarkStyleDirty();            // sets StyleDirty and ChildStyleDirty on ancestors
    public void MarkSubtreeStyleDirty();
    public void ClearStyleFlags();           // called by the style engine after recomputing
    public void MarkSelfLayoutDirty(bool layout = true); // SelfLayoutDirty, ChildLayoutDirty on flat-tree ancestors, LayoutDirty on the document unless layout is false
    public void ClearLayoutFlags();          // called by the layout when it built the node's boxes
    public object? LayoutData { get; set; } // the boxes the node generated in the last layout (only the layout uses it)
}
```

   Rules the DOM applies: inserting or removing a child marks the parent `SubtreeStyleDirty` (conservative: covers `:empty`, `:first-child`, sibling combinators); changing `id`, `class` or `style` marks the element `SubtreeStyleDirty`; changing any other attribute marks it `StyleDirty`; changing text data marks the text node `SelfLayoutDirty`. Every mutation marks its node `SelfLayoutDirty` (the parent for an insertion or removal, and the inserted node), which marks the document `LayoutDirty`; a new computed style marks its element (#1478, 9.134). These rules are deliberately coarse in M1; finer invalidation (selector-based invalidation sets) is a later refinement of the style engine, not of the DOM contract.

2. **One mutation listener per document**, for Core (to schedule a rendering update) and later for `MutationObserver`, the inspector and the accessibility tree:

```csharp
public interface IDomMutationListener
{
    void ChildrenChanged(Node parent, Node? addedOrNull, Node? removedOrNull, Node? previousSibling, Node? nextSibling);
    void AttributeChanged(Element element, string? namespaceUri, string localName, string? oldValue);
    void CharacterDataChanged(CharacterData node, string oldValue);
}
```

   The listener is called after the mutation completed. It must not mutate the DOM. It is `null` while the parser builds a document that is not yet handed to a page.

### 2.7 Threading assumptions (see Q1)

- A `Document` and all its nodes are **single-threaded**: they belong to exactly one thread at a time, the engine thread of the page that owns them (section 4.8). No locks, no `volatile`, no concurrent collections inside the DOM.
- **Ownership transfer** is allowed while a document is not attached to a page: the parser may build a `Document` on a worker thread and hand the finished object to the engine thread. After the handover only the engine thread touches it.
- Style, layout and paint (display list building) run on the engine thread in M1 and read the DOM while nothing mutates it (the event loop runs them between tasks). Parallel styling later would rely on the same guarantee: the DOM is read-only during the rendering update.
- Debug builds check thread affinity on mutation (`Document.VerifyAccess()`); release builds do not. The owning thread is the one that attaches `MutationListener` (Core does it on the page's engine thread when it takes the document over); before that the check passes, so the parser may build on any thread.
- The one exception is the process-wide name table (section 2.2), which is thread-safe by design.

### 2.8 Shared primitives (`ManagedWebEngine.Primitives`, in the Dom assembly)

```csharp
namespace ManagedWebEngine.Primitives;

public readonly record struct Point(float X, float Y);
public readonly record struct Size(float Width, float Height);
public readonly record struct Rect(float X, float Y, float Width, float Height);       // CSS px (see Q5)
public readonly record struct Edges(float Top, float Right, float Bottom, float Left);   // margins, borders, padding
public readonly record struct CornerRadii(Size TopLeft, Size TopRight, Size BottomRight, Size BottomLeft);
public readonly record struct PixelSize(int Width, int Height);                          // device pixels
public readonly record struct Color(byte R, byte G, byte B, byte A);                    // sRGB, straight alpha

public sealed class Url : IEquatable<Url>                                               // see Q6
{
    public static bool TryParse(string input, Url? baseUrl, out Url? url);
    public string Href { get; }        // serialized absolute URL
    public string Scheme { get; }      // "https", "http", "file", "data", "about"
    public string Host { get; }
    public int? Port { get; }
    public string Path { get; }
    public string Query { get; }
    public string Fragment { get; }
    public override string ToString();  // Href
}
```

---

## 3. Fine seams

### 3.1 How style and layout read the DOM: direct references (see Q2)

Style and layout get the `Document` and walk it through the concrete classes: `node.FirstChild`, `node.NextSibling`, `element.LocalName`, `element.Id`, `element.ClassList`, `element.GetAttribute(...)`, `ElementStyle.Of(element)`. No interface over the DOM (`IElement`-style), no integer handles, no copying into a second tree for styling.

Reasoning:

- **Cost per call.** Selector matching does several DOM reads per element per candidate rule; on a large page that is millions of reads per style pass. A sealed class with field-backed, non-virtual properties is inlined by RyuJIT to one memory load. An interface call is an indirect call that the JIT can only devirtualize with guarded devirtualization, and a handle (`int` index into arrays) adds a bounds check and a table lookup per read and loses type safety.
- **No benefit of handles in .NET.** In C++ engines handles protect against dangling pointers; the GC already rules those out. Handles would matter for a DOM shared across processes, which the plan does not foresee (the process boundary is between engine and host, and later between renderer processes, each with its own DOM).
- **Swappability is not lost.** The DOM is the core, not a swappable module (principle 3). The swappable parts are the producers of the DOM (parser) and its consumers' algorithms (style engine, layout), and they all speak the same concrete DOM.
- **Allocation-free traversal.** Child enumeration uses struct enumerators; `ClassList` and `AttributeList` index into arrays; names are interned so comparisons are reference compares in the hot path.

What style and layout must not do: mutate the DOM, keep references to nodes beyond the next rendering update without the DOM's knowledge (the layout keeps an element's boxes only in that element's own `LayoutData`, #1478), or rely on `IDomMutationListener` (that is Core's).

### 3.2 DOM to style to layout

- The style engine writes `Element.StyleData` and clears the style flags.
- Layout reads `ElementStyle.Of(element)` directly from the slot (no interface call per element) and builds its own box tree. Text content is read from `Text.Data`.
- Paint never reads the DOM: it reads fragments, and fragments carry their computed style and a back-reference to the node only for hit testing.

### 3.3 How the JS-to-DOM bindings will dock on later (not designed in full)

The plan puts the bindings in `ManagedWebEngine.Bindings`, Jint first (`Script.Jint`), the own IL engine later (`Script.IL`). The DOM above does not block either:

- **Identity.** A JS wrapper must be the same object every time a node is handed to script. The bindings ticket adds `public object? ScriptWrapper { get; set; }` to `Node` (one field, no signature change elsewhere). With Jint the wrapper is an `ObjectInstance` subclass per WebIDL interface; with the IL engine it is a generated class. The DOM stores it as `object` and never looks into it, so no Jint type enters the DOM.
- **Semantics.** All DOM operations already are plain C# methods with the standard's names and algorithms, throwing `DomException` with the standard's error names. Bindings map 1:1: generated from WebIDL, each binding is a thin method that converts arguments and calls the DOM method. For the IL engine, these calls are direct calls the JIT can inline; this is why the DOM uses concrete classes (section 3.1).
- **Interfaces as classes.** `HTMLElement` subclasses come in through the element factory (section 2.2). `EventTarget` becomes the base class of `Node` when events arrive; since no other assembly derives from `Node`, introducing it is source-compatible.
- **Lifetime.** Wrapper and node reference each other; the .NET GC collects cycles, so no reference counting or weak tables are needed.
- **Threading.** Script runs on the page's engine thread (section 4.8), the same thread that owns the DOM (section 2.7), so bindings need no locks.
- **Mutation observers** build on `IDomMutationListener` (section 2.6).

---

## 4. Module contracts of the first milestone

Each subsection names: project, types and interfaces, sync/async, error handling, first implementation and how its building block fills the contract.

### 4.1 Net (`ManagedWebEngine.Net.Abstractions`)

Project location: `src/Net/ManagedWebEngine.Net.Abstractions`. References: `Dom` (for `Url`).

```csharp
namespace ManagedWebEngine.Net;

public interface IHttpTransport
{
    // Sends one request. Does not follow redirects, does not store cookies, does decode Content-Encoding.
    Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken);
}

public sealed record HttpRequest(Url Url, string Method, HeaderList Headers)
{
    public ReadOnlyMemory<byte> Body { get; init; }          // empty for GET
    public TimeSpan? Timeout { get; init; }
    public RequestDestination Destination { get; init; }     // document, style, image, font (for Accept defaults, priorities later)
    public ProxyRoute? Proxy { get; init; }                  // null connects directly (#1159)
    public RequestMode Mode { get; init; }                   // #1191: carried only; the CORS policy lives in Core and Security
    public RequestCredentials Credentials { get; init; }     // #1191: carried only
    public string? Origin { get; init; }                     // #1191: sent as the Origin header, null sends none
    public string? Referrer { get; init; }                   // #1191: sent as the Referer header, null sends none
}

public enum RequestDestination : byte { Document, Style, Image, Font, Other }
public enum RequestMode : byte { NoCors, Cors, SameOrigin, Navigate }
public enum RequestCredentials : byte { Include, SameOrigin, Omit }

public sealed record ProxyRoute(ProxyProtocol Scheme, string Host, int Port)   // #1159
{
    public string? User { get; init; }                       // with Password: proxy authentication (HTTP Basic/..., SOCKS5 user/password)
    public string? Password { get; init; }
    public IReadOnlyList<string> Bypass { get; init; } = []; // host patterns that connect directly; loopback always does
}

public enum ProxyProtocol : byte { Http, Https, Socks5 }

public sealed class HttpResponse : IAsyncDisposable
{
    public required Url Url { get; init; }                   // the URL that was requested
    public required int Status { get; init; }
    public required string StatusText { get; init; }
    public required HeaderList Headers { get; init; }
    public required HttpProtocol Protocol { get; init; }
    public required Stream Body { get; init; }               // decoded body, read once; disposing the response releases the connection
}

public enum HttpProtocol : byte { Http10, Http11, Http2, Http3 }

public sealed class HeaderList                                // ordered, case-insensitive names, duplicates kept
{
    public void Add(string name, string value);
    public string? Get(string name);                          // combined with ", " as in Fetch
    public IReadOnlyList<KeyValuePair<string, string>> All { get; }
}

public sealed class NetException : Exception
{
    public NetErrorKind Kind { get; }
    public NetException(NetErrorKind kind, string message, Exception? inner = null);
}

public enum NetErrorKind : byte { NameResolution, ConnectionRefused, ConnectionReset, Timeout, Tls, Protocol, UnsupportedScheme, Other }
```

- **Async:** yes. The body is a `Stream` so large responses can be read incrementally; the in-process contract allows `Stream` (it is not a host message).
- **Errors:** any HTTP status is a normal response (404 included). Transport failures throw `NetException`; cancellation throws `OperationCanceledException`.
- **Redirects are not followed by the transport** (refinement): the Fetch standard handles redirects above the transport (later for CORS, mixed content and the redirect count), so Core's resource loader follows them (section 4.8).
- **Schemes:** only `http` and `https`. `file:`, `data:` and `about:blank` are handled by Core's loader, not by a transport.
- **Proxy:** the plan wants a route per tab or per request. M1 needs none; a `ProxyRoute? Proxy` property on `HttpRequest` comes with the proxy ticket (additive).
- **HTTP cache:** `IHttpCache` with its in-memory implementation `ManagedWebEngine.Net.Cache` came with #1158; see section 9.7.

- **Proxy:** a route per request (#1159): `HttpRequest.Proxy`, set by Core from the page's proxy. Bypass patterns: "example.com" matches the host and its subdomains (a leading "." is ignored), a pattern with "*" is a wildcard match of the whole host ("*.internal", "10.*"); loopback hosts (localhost, 127.0.0.0/8, ::1) always connect directly. See section 9.7.
- **TLS contract:** not created in M1. The plan's second network contract ("secure connection") only matters once the own HTTP stack exists, because HttpClient does not accept an injected TLS implementation (plan, "Networking"). A placeholder interface would have no implementation and no caller, so it is left out until `Net.Native` starts.

**Cookie store** (#1157, see section 9.7): `ICookieStore` in the same project keeps the cookies of an engine (RFC 6265bis). Core's resource loader asks it for the `Cookie` header of every http hop and hands it every response's `Set-Cookie` headers; the transport itself stays cookie-free.

```csharp
public interface ICookieStore                                 // shared by all pages of an engine: thread-safe
{
    IReadOnlyList<Cookie> GetCookies(Url url, CookieContext context);              // Cookie header order; only http/https
    void SetCookies(Url url, HeaderList responseHeaders, CookieContext context);   // every Set-Cookie header; invalid ones ignored
    void Clear();
}

public sealed record CookieContext(Url? SiteForCookies, bool IsTopLevelNavigation)
{
    public static CookieContext Navigation { get; }                 // started by the host or the user: same-site
    public static CookieContext Subresource(Url documentUrl);
}

public sealed record Cookie(string Name, string Value, string Domain, string Path)
{
    public bool HostOnly { get; init; }
    public DateTimeOffset? Expires { get; init; }                   // null: session cookie
    public bool Secure { get; init; }
    public bool HttpOnly { get; init; }
    public CookieSameSite SameSite { get; init; }                   // Lax when absent or unknown
    public DateTimeOffset Created { get; init; }
}

public enum CookieSameSite : byte { Lax, Strict, None }
```

Two implementations in `ManagedWebEngine.Net.Cookies`: `InMemoryCookieStore`, gone with the engine, and `FileCookieStore(folder, time?)` (#1268, section 9.71), the same jar with the persistent cookies in `cookies.json` in the host's folder (read on start without the expired ones, written a few seconds after a change and on `Dispose`, through a temporary file; a damaged file is moved aside; one store per folder, guarded by `cookies.lock`). Session cookies end with the engine in both.

**First implementation: `ManagedWebEngine.Net.HttpClient`** (`src/Net`). One `System.Net.Http.HttpClient` over a `SocketsHttpHandler` with `AllowAutoRedirect = false`, `UseCookies = false`, `AutomaticDecompression = DecompressionMethods.All`. `SendAsync` maps `HttpRequest` to an `HttpRequestMessage` (method, URL from `Url.Href`, headers, `ByteArrayContent` for the body), sends with `HttpCompletionOption.ResponseHeadersRead`, maps `HttpResponseMessage.StatusCode`, `ReasonPhrase`, response and content headers and `Version` (1.0/1.1/2.0/3.0) to `HttpResponse`, and passes the content stream through. `HttpRequestException.HttpRequestError` (NameResolutionError, ConnectionError, SecureConnectionError, ...) maps to `NetErrorKind`; a timeout `TaskCanceledException` without a cancelled token maps to `NetErrorKind.Timeout`. No `System.Net.Http` type leaves the project.

### 4.2 Html (`ManagedWebEngine.Html.Abstractions`)

Project location: `src/Html/ManagedWebEngine.Html.Abstractions`. References: `Dom`.

```csharp
namespace ManagedWebEngine.Html;

public interface IHtmlParser
{
    // Bytes plus encoding hint in, finished Document out. Synchronous, CPU-bound.
    HtmlParseResult ParseDocument(ReadOnlySpan<byte> bytes, in HtmlParseOptions options);

    // The HTML fragment parsing algorithm (innerHTML later; html5lib "document-fragment" tests now).
    IReadOnlyList<Node> ParseFragment(string markup, Element context, in HtmlParseOptions options);
}

public readonly record struct HtmlParseOptions(Url DocumentUrl)
{
    public string? TransportEncoding { get; init; }      // charset label from Content-Type, e.g. "iso-8859-1"
    public bool ScriptingEnabled { get; init; }          // HTML "scripting is enabled": <noscript> content is raw text (#1400)
    public bool CollectErrors { get; init; }             // fill HtmlParseResult.Errors
}

public sealed record HtmlParseResult(Document Document, string Encoding, EncodingConfidence Confidence)
{
    public IReadOnlyList<HtmlParseError> Errors { get; init; } = [];
}

public enum EncodingConfidence : byte { Tentative, Certain, Irrelevant }

public readonly record struct HtmlParseError(int Line, int Column, string Code);   // WHATWG parse error codes, e.g. "eof-in-tag"
```

- **Sync:** yes. Core calls it off the engine thread and takes ownership of the returned document (section 2.7). Streaming (incremental) parsing is not in M1 (see Q13).
- **Encoding:** the parser owns the WHATWG encoding sniffing: BOM, then `TransportEncoding`, then the `<meta charset>` prescan, then the default `windows-1252`. Encoding names are WHATWG labels as strings.
- **Errors:** never throws on markup. Parse errors are data in `Errors` when asked for.
- **The result** has `Document.Mode` (quirks) set and `<template>` contents in `TemplateElement.Content`.
- **Scripting (#1400):** `ScriptingEnabled` is HTML's "scripting is enabled" of the document being parsed and ends up on `Document.ScriptingEnabled`. Core sets it per browsing context: a script engine, no iframe `sandbox` without `allow-scripts` (inherited), no enforced CSP `sandbox` without `allow-scripts` (inherited by nested contexts), and no such state on the parent document. A fragment parse (`innerHTML`, `outerHTML`, `insertAdjacentHTML`) takes the context element's document's state; `Document.parseHTMLUnsafe` parses with it off (as `DOMParser` will; it has no binding yet). With it, `<noscript>` content is one text node, layout gives `noscript` no box, the serializer writes its text unescaped, and a document parsed with it off runs no scripts.

**First implementation: `ManagedWebEngine.Html.AngleSharp`** (`src/Html`). AngleSharp's `HtmlParser` builds its own tree; the adapter converts it into our DOM and drops it:

- Decoding: `new TextSource(stream, encoding)` takes a `Stream` over the bytes and the encoding from the transport label (resolved via `CodePagesEncodingProvider` for legacy encodings); AngleSharp handles BOM and `<meta charset>` switching inside `TextSource`. The encoding actually used is read back after parsing (`IDocument.CharacterSet`).
- Parsing: `new HtmlParser(new HtmlParserOptions { IsScripting = options.ScriptingEnabled })`, `ParseDocument(TextSource)`; fragments via `ParseFragment(string, IElement context)` with a context element created in a throw-away AngleSharp document. Parse errors arrive through the parser's `Error` event and are mapped to `HtmlParseError`.
- Conversion: one depth-first walk over `IDocument` creating our nodes with `Document.CreateElementNS`, `SetAttributeNS`, `CreateTextNode`, `CreateComment`, `CreateDocumentType`, and copying `IHtmlTemplateElement.Content` into `TemplateElement.Content`. `IDocument.CompatMode`/quirks maps to `Document.Mode`.
- Cost: the tree is allocated twice. That is accepted for M1; `Html.Native` later builds our DOM directly.

### 4.3 Css (`ManagedWebEngine.Css.Abstractions`)

Project location: `src/Css/ManagedWebEngine.Css.Abstractions`. References: `Dom`.

The module has two contracts (see Q4):

- **`ICssParser`**, a coarse seam: CSS text in, our own stylesheet model out. First implementation: `Css.AngleSharp`.
- **`IStyleEngine`**, the cascade: our stylesheet model plus our DOM in, computed styles on the elements out. It runs only on our own types (selector matching on our DOM is impossible with AngleSharp, whose `ISelector.Match` takes an AngleSharp `IElement`), so its first implementation is our own code from day one. Since #1125 it lives in `ManagedWebEngine.Css.AngleSharp` (`AngleSharpStyleEngine`), next to the parser, see section 9.3.

> **Deviation:** the plan lists `Css.Abstractions`, `Css.AngleSharp` and `Css.Native`. This document first added `ManagedWebEngine.Css.Cascade` (Q4); #1125 put the style engine into `Css.AngleSharp` instead, as the person decided (section 9.3).

#### 4.3.1 Stylesheet model and parser

```csharp
namespace ManagedWebEngine.Css;

public interface ICssParser
{
    StyleSheet ParseStyleSheet(string text, in CssParseOptions options);
    DeclarationBlock ParseDeclarations(string text, in CssParseOptions options);   // style="" attribute
    SelectorList? ParseSelector(string text);                                      // null if invalid (querySelector later)
}

public readonly record struct CssParseOptions(Url BaseUrl, CssOrigin Origin)
{
    public DocumentMode Mode { get; init; }            // quirks: unitless lengths, case-insensitive class/id
}

public enum CssOrigin : byte { UserAgent, User, Author }

public sealed record StyleSheet(IReadOnlyList<CssRule> Rules, Url BaseUrl, CssOrigin Origin);

public abstract record CssRule;
public sealed record StyleRule(SelectorList Selectors, DeclarationBlock Declarations) : CssRule;
public sealed record MediaRule(MediaQueryList Media, IReadOnlyList<CssRule> Rules) : CssRule;
public sealed record ImportRule(Url Url, MediaQueryList Media) : CssRule       // Core fetches and parses the target
{ bool Layered; string? LayerName; }                                              // @import ... layer / layer(name) (#1146); Core puts the target and its own imports into one LayerBlockRule, after the leading @layer statements of the importing sheet
public sealed record SupportsRule(string ConditionText, bool Supported, IReadOnlyList<CssRule> Rules) : CssRule;   // evaluated by the parser: supported = it maps the declaration (#1146)
public sealed record LayerBlockRule(string? Name, IReadOnlyList<CssRule> Rules) : CssRule;  // null = anonymous; dotted = nested (#1146)
public sealed record LayerStatementRule(IReadOnlyList<string> Names) : CssRule;              // @layer a, b; (#1146)
public sealed record FontFaceRule(string Family, IReadOnlyList<FontFaceSource> Sources) : CssRule   // @font-face (#1153)
{
    public int MinWeight { get; init; } = 400;         // font-weight range; a single value has Min == Max
    public int MaxWeight { get; init; } = 400;
    public FontStyle Style { get; init; }
    public int MinStretch { get; init; } = 100;        // font-stretch in percent
    public int MaxStretch { get; init; } = 100;
    public IReadOnlyList<UnicodeRange> UnicodeRanges { get; init; } = [];   // empty: every code point
    public FontDisplay Display { get; init; }
}
public sealed record FontFaceSource(Url? Url, string? LocalName, string? Format);   // url() resolved against the sheet's URL, format() lower case; or local()
public readonly record struct UnicodeRange(int First, int Last);
public enum FontDisplay : byte { Auto, Block, Swap, Fallback, Optional }
public sealed record KeyframesRule(string Name, IReadOnlyList<Keyframe> Keyframes) : CssRule;   // #1184, Q7 lifted for keyframes (9.21)
public sealed record Keyframe(IReadOnlyList<float> Offsets, DeclarationBlock Declarations);       // offsets 0..1; no !important, no animation longhands but the timing function

public sealed record DeclarationBlock(IReadOnlyList<Declaration> Declarations)
{
    public IReadOnlyList<CustomPropertyDeclaration> CustomProperties { get; init; } = [];   // --* in source order (#1144)
}
public readonly record struct Declaration(PropertyId Property, CssValue Value, bool Important);
public readonly record struct CustomPropertyDeclaration(string Name, string Value, bool Important);   // name with "--", value as token text (#1144)

public enum PropertyId : ushort { /* every longhand listed in 4.3.3; shorthands are expanded by the parser */ }
// The full list is in the code. ColumnSpan and RowSpan have none (they come from attributes); border-spacing is one
// property (BorderSpacing) whose value is one length or a CssList of two.
```

Specified values, own types:

```csharp
public abstract record CssValue;
public sealed record CssKeyword(Keyword Value) : CssValue;              // enum of all keywords used by supported properties
public sealed record CssWideKeyword(WideKeyword Value) : CssValue;      // initial, inherit, unset
public sealed record CssLength(float Value, LengthUnit Unit) : CssValue;
public sealed record CssPercentage(float Value) : CssValue;
public sealed record CssNumber(float Value) : CssValue;
public sealed record CssInteger(int Value) : CssValue;
public sealed record CssColorValue(Color Value) : CssValue;              // named, hex, rgb(), hsl() resolved; currentcolor is a CssKeyword
public sealed record CssString(string Value) : CssValue;
public sealed record CssUrl(Url Value) : CssValue;
public sealed record CssList(IReadOnlyList<CssValue> Items, ListSeparator Separator) : CssValue;   // font-family, background layers
public sealed record CssCustomIdent(string Value) : CssValue;             // family names
public sealed record CssFitContent(CssValue Limit) : CssValue;             // fit-content(<length>) (#1143)
public sealed record CssCalc(IReadOnlyList<CssLength> Terms) : CssValue;   // calc() on lengths: the sum of its terms, one per unit (#1125)
public sealed record CssUnresolved(string Property, string Text, Url BaseUrl) : CssValue;   // a value with var(), substituted at computed-value time (#1144)

public enum LengthUnit : byte { Px, Em, Rem, Ex, Ch, Vw, Vh, VMin, VMax, Pt, Pc, Cm, Mm, In, Q }
```

Selectors and media queries, own types:

```csharp
public sealed record SelectorList(IReadOnlyList<ComplexSelector> Selectors);
public sealed record ComplexSelector(IReadOnlyList<CompoundSelector> Compounds, IReadOnlyList<Combinator> Combinators)
{
    public Specificity Specificity { get; }
    public PseudoElement PseudoElement { get; init; }          // None, Before, After (see Q7), Selection (#1183), Marker (#1237); set by the parser, no simple selector carries it
}
public sealed record CompoundSelector(IReadOnlyList<SimpleSelector> Simple);
public enum Combinator : byte { Descendant, Child, NextSibling, SubsequentSibling }

public abstract record SimpleSelector;
public sealed record TypeSelector(string? NamespaceUri, string LocalName) : SimpleSelector;   // "*" = universal
public sealed record IdSelector(string Id) : SimpleSelector;
public sealed record ClassSelector(string ClassName) : SimpleSelector;
public sealed record AttributeSelector(string LocalName, AttributeMatch Match, string? Value, bool CaseInsensitive) : SimpleSelector;
public sealed record PseudoClassSelector(PseudoClass Kind, NthPattern? Nth, SelectorList? Argument) : SimpleSelector   // :not(), :is(), :where(), :has(), :nth-child(an+b of S)
{
    public IReadOnlyList<string>? Values { get; init; }        // the ranges of :lang(), the direction of :dir() (#1234)
}

public enum AttributeMatch : byte { Exists, Equals, Includes, DashMatch, Prefix, Suffix, Substring }
public enum PseudoClass : byte { Root, Empty, FirstChild, LastChild, OnlyChild, FirstOfType, LastOfType, OnlyOfType,
    NthChild, NthLastChild, NthOfType, NthLastOfType, Not, Is, Where, Link, AnyLink, Visited, Hover, Active, Focus,
    FocusVisible, FocusWithin, Defined, Unknown }
public readonly record struct NthPattern(int A, int B);
public readonly record struct Specificity(int Ids, int Classes, int Types) : IComparable<Specificity>;
public enum PseudoElement : byte { None, Before, After, Selection, Backdrop, Unknown, Placeholder }   // Backdrop: #1236, Placeholder: #1234

public sealed record MediaQueryList(IReadOnlyList<MediaQuery> Queries);       // empty = all
public sealed record MediaQuery(bool Not, string MediaType, IReadOnlyList<MediaFeature> Features);
public sealed record MediaFeature(string Name, MediaComparison Comparison, CssValue? Value);   // width, height, aspect-ratio, resolution (also min-/max-), orientation, prefers-color-scheme, prefers-reduced-motion, hover, pointer, any-hover, any-pointer (#1146)
public sealed record CssRatio(float Numerator, float Denominator) : CssValue;  // media query ratio 16/9
public sealed record CssResolution(float Dppx) : CssValue;                      // media query resolution in dppx
```

Dynamic pseudo-classes (`:hover`, `:active`, `:focus`, `:visited`) parse but never match in M1 (no interaction state); `:link` and `:any-link` match `<a href>`. A rule with an `Unknown` pseudo-class or pseudo-element is dropped, as the selector grammar says.

- **Sync:** yes. **Errors:** never throws; invalid declarations and rules are dropped (CSS error recovery).

**First implementation: `ManagedWebEngine.Css.AngleSharp`** (`src/Css`). `new CssParser(new CssParserOptions { ... })`, `ParseStyleSheet(string)` returns `ICssStyleSheet` whose `Rules` hold `ICssStyleRule` (`Selector`, `Style`), media rules and import rules. The adapter maps:

- Selectors through `ISelector.Accept(ISelectorVisitor)`: the visitor's callbacks (`Type`, `Id`, `Class`, `Attribute(name, op, value)`, `PseudoClass`, `PseudoElement`, `Child(name, step, offset, selector)`, `Combinator(selectors, symbols)`, `Many`, `List`) build our `SelectorList`. Specificity is recomputed by our types, not taken from AngleSharp's `Priority`.
- Declarations through `ICssStyleDeclaration` (enumerable of `ICssProperty`): AngleSharp expands shorthands to longhands; each `ICssProperty.Name` maps to `PropertyId`, `IsImportant` to `Important`, and `RawValue` to our `CssValue` by its public value classes (`CssLengthValue` with `Value` and `Type`, `CssPercentageValue`, `CssNumberValue`, `CssIntegerValue`, `CssColorValue`, `CssIdentifierValue`, `CssStringValue`, `CssUrlValue`, `CssListValue<T>`, `CssTupleValue`). Values the adapter cannot map (for example `calc()` with percentages in M1) drop the declaration, see Q7; `calc()` on lengths becomes `CssCalc` (#1125). Custom properties become `CustomPropertyDeclaration`s, and a value with `var()` stays `CssUnresolved` (a longhand of a shorthand with `var()` gets the shorthand's name and text) until the style engine substitutes it (#1144).
- Media queries from the media rule's media list (media type and features) to `MediaQueryList`.
- The work package verifies each property mapping with a contract test (CSS text in, expected own declaration out), so gaps in AngleSharp's value model show up as failing tests, not as silent differences.

#### 4.3.2 Style engine (cascade)

```csharp
public interface IStyleEngine
{
    // Replaces the page's style sheets: user, then author sheets in document order. The engine applies its own
    // embedded UA sheet first (#1125, section 9.3).
    void SetStyleSheets(Document document, IReadOnlyList<StyleSheet> sheets);

    // Replaces the author sheets of one shadow tree (#1243, section 9.64): its <style> and <link rel=stylesheet> sheets
    // in tree order, then its adopted sheets. Required (no default implementation).
    void SetShadowStyleSheets(ShadowRoot root, IReadOnlyList<StyleSheet> sheets);

    // Recomputes the styles of all elements with style dirty flags (all elements on first call),
    // writes them to Element.StyleData and clears the flags. Synchronous, engine thread.
    void UpdateStyles(Document document, in StyleEnvironment environment);
}

public readonly record struct StyleEnvironment(Size ViewportCssPx, float DevicePixelRatio)
{
    public float DefaultFontSizePx { get; init; } = 16;
    public ColorScheme PreferredColorScheme { get; init; }     // for prefers-color-scheme media queries
}

public enum ColorScheme : byte { Light, Dark }

public sealed class ElementStyle                                // the content of Element.StyleData
{
    public ComputedStyle Style { get; }
    public ComputedStyle? Before { get; }                       // ::before, null if content is none (see Q7)
    public ComputedStyle? After { get; }
    public SelectionStyle? Selection { get; }                   // ::selection, null if no ::selection rule matches (#1183)
    public ComputedStyle? Placeholder { get; }                  // ::placeholder of a text control with a placeholder attribute (#1234)
    public ComputedStyle? Backdrop { get; }                     // ::backdrop of an element in the top layer, else null (#1236)
    public ComputedStyle? Marker { get; }                       // ::marker of a list item, only when a ::marker rule matches (#1237)
    public ElementStyle(ComputedStyle style, ComputedStyle? before = null, ComputedStyle? after = null, SelectionStyle? selection = null, ComputedStyle? placeholder = null, ComputedStyle? backdrop = null, ComputedStyle? marker = null);
    public static ElementStyle? Of(Element element);            // typed read of the slot, no interface call
}

// The ::selection properties that apply to selected text, each null if no ::selection rule sets it. The paint phase takes
// each from the nearest ancestor that sets it (highlight inheritance), else the system colours Highlight and HighlightText;
// with only a background set the text keeps its own colour.
public readonly record struct SelectionStyle(Color? Color, Color? BackgroundColor);
```

Writing the slot is a plain assignment, `element.StyleData = new ElementStyle(...)`. In the engine only the style engine does it; tests of layout (section 7) do it by hand to set up styled DOMs without a cascade.

What the style engine does, in this order: collects rules from the sheets (evaluating `@media` against `StyleEnvironment`), matches selectors right-to-left against our DOM (using `Id`, `ClassList`, interned names and a rule hash by id/class/tag), adds the `style` attribute's declarations (parsed with `ICssParser.ParseDeclarations`, which the engine receives in its constructor) and the HTML presentational hints (`width`/`height` on `img`, `td`, `table`; `bgcolor`; `align`; `border`, `cellpadding`, `cellspacing` on tables; `<font color size face>`; `hidden`) as author-level declarations with specificity zero, cascades by origin, importance, specificity and order, resolves inheritance and computes values (em/rem/vw to px, keywords to enums, `currentcolor`). Identical computed styles may be shared between elements (one immutable instance).

The UA style sheet (the HTML standard's "Rendering" section) is CSS text owned by Core and passed in as a `StyleSheet` with origin `UserAgent` (section 4.8).

#### 4.3.3 Computed style

One sealed, immutable record with typed, init-only properties; no string lookups on the hot path. It covers what block, inline, flex and table layout and paint need in M1. Lengths are CSS px (`float`); percentages stay percentages until layout resolves them.

```csharp
public readonly record struct LengthPercentage(float Value, bool IsPercentage);
public readonly record struct LengthPercentageAuto(float Value, LengthKind Kind);     // Auto, Length, Percentage, sizing keywords
public readonly record struct MaxSize(float Value, LengthKind Kind);                  // None, Length, Percentage, sizing keywords
public enum LengthKind : byte { Auto, Length, Percentage, None, Content,    // Content only in FlexBasis
    MinContent, MaxContent, FitContent, FitContentLength }                   // sizing keywords (#1143); FitContentLength: fit-content(<length>), Value in px
public readonly record struct AspectRatio(float Ratio, bool PreferNatural);  // Ratio = width / height, 0 = auto; PreferNatural = "auto <ratio>"

public sealed record ComputedStyle
{
    // Construction: start from Initial (every property at its CSS initial value) and use `with`.
    // The cascade builds styles this way; tests build them the same way by hand.
    public static ComputedStyle Initial { get; }

    // Style of an anonymous box (anonymous block, anonymous table parts, anonymous flex item, list marker):
    // inherited properties from the parent, all others initial, with the given display. CSS 2.2 §9.2.1.1.
    public static ComputedStyle CreateAnonymous(ComputedStyle parent, Display display);

    // Style of a child that is not an element (text): the parent's inherited properties.
    public static ComputedStyle InheritFrom(ComputedStyle parent);

    // The inherited properties: the same set InheritFrom copies; the cascade uses it.
    public static bool IsInherited(PropertyId property);

    // Box generation and positioning
    public Display Display { get; init; }                // outer/inner pair, see below
    public Position Position { get; init; }              // Static, Relative, Absolute, Fixed, Sticky (see Q7; sticky: laid out in flow, moved at paint and hit-test time, #1182)
    public Float Float { get; init; }                    // None, Left, Right (see Q7)
    public Clear Clear { get; init; }
    public LengthPercentageAuto Top { get; init; } /* Right, Bottom, Left */
    public int? ZIndex { get; init; }                    // null = auto
    public Visibility Visibility { get; init; }
    public float Opacity { get; init; }
    public Overflow OverflowX { get; init; } /* OverflowY */

    // Box model
    public BoxSizing BoxSizing { get; init; }
    public LengthPercentageAuto Width { get; init; } /* Height */
    public LengthPercentageAuto MinWidth { get; init; } /* MinHeight; Auto = 0 except for flex items */
    public MaxSize MaxWidth { get; init; } /* MaxHeight */
    public LengthPercentageAuto MarginTop { get; init; } /* MarginRight, MarginBottom, MarginLeft */
    public LengthPercentage PaddingTop { get; init; } /* PaddingRight, PaddingBottom, PaddingLeft */
    public float BorderTopWidth { get; init; } /* ...Right, Bottom, Left; 0 if style none/hidden */
    public BorderStyle BorderTopStyle { get; init; } /* ... */
    public Color BorderTopColor { get; init; } /* ... */
    public CornerRadius BorderTopLeftRadius { get; init; } /* the four corners; CornerRadius(LengthPercentage Horizontal, LengthPercentage Vertical) */

    // Fonts and text
    public IReadOnlyList<string> FontFamily { get; init; }   // generic families as "serif", "sans-serif", "monospace", ...
    public float FontSize { get; init; }
    public int FontWeight { get; init; }                     // 1..1000
    public FontStyle FontStyle { get; init; }                // Normal, Italic, Oblique
    public LineHeight LineHeight { get; init; }              // Normal, Number, Length
    public Color Color { get; init; }
    public TextAlign TextAlign { get; init; }                // Start, End, Left, Right, Center, Justify
    public TextDecorationLine TextDecorationLine { get; init; }  // flags: Underline, Overline, LineThrough
    public Color TextDecorationColor { get; init; }
    public TextDecorationStyle TextDecorationStyle { get; init; }
    public TextTransform TextTransform { get; init; }
    public LengthPercentage TextIndent { get; init; }
    public WhiteSpaceCollapse WhiteSpaceCollapse { get; init; }   // Collapse, Preserve, PreserveBreaks, BreakSpaces
    public TextWrapMode TextWrapMode { get; init; }               // Wrap, NoWrap (white-space longhands)
    public WordBreak WordBreak { get; init; }
    public OverflowWrap OverflowWrap { get; init; }
    public float LetterSpacing { get; init; } /* WordSpacing */
    public VerticalAlign VerticalAlign { get; init; }             // keyword or length/percentage; also used by table cells
    public Direction Direction { get; init; }                     // Ltr, Rtl (see Q16)
    public UnicodeBidi UnicodeBidi { get; init; }                 // not inherited; Normal, Embed, Isolate, BidiOverride, IsolateOverride, Plaintext (#1142)
    public WritingMode WritingMode { get; init; }                 // inherited; HorizontalTb, VerticalRl, VerticalLr, SidewaysRl, SidewaysLr (#1294)
    public TextOrientation TextOrientation { get; init; }         // inherited; Mixed, Upright, Sideways (#1294)
    // The flow-relative longhands (margin-inline-start, padding-block-end, inset-inline-start, inline-size, max-block-size,
    // border-block-start-width, ...) keep their own PropertyId through the cascade and set their physical property by the
    // element's writing-mode and direction (WritingModes.Physical, CSS Logical Properties 1 §4); where both are declared,
    // the one later in cascade order (origin, importance, specificity, order) wins (#1294).

    // Backgrounds (M1: one layer)
    public Color BackgroundColor { get; init; }
    public Url? BackgroundImage { get; init; }                    // url() only; gradients later
    public BackgroundRepeat BackgroundRepeat { get; init; }
    public LengthPercentage BackgroundPositionX { get; init; } /* BackgroundPositionY */
    public BackgroundSize BackgroundSize { get; init; }

    // Lists
    public ListStyleType ListStyleType { get; init; }             // None, Disc, Circle, Square, Decimal, LowerAlpha, UpperAlpha, LowerRoman, UpperRoman
    public ListStylePosition ListStylePosition { get; init; }

    // Flexbox
    public FlexDirection FlexDirection { get; init; }
    public FlexWrap FlexWrap { get; init; }
    public JustifyContent JustifyContent { get; init; }
    public AlignItems AlignItems { get; init; }
    public AlignSelf AlignSelf { get; init; }
    public AlignContent AlignContent { get; init; }
    public float FlexGrow { get; init; } /* FlexShrink */
    public LengthPercentageAuto FlexBasis { get; init; }          // Auto = use width/height; Content = flex-basis: content
    public int Order { get; init; }
    public LengthPercentage RowGap { get; init; } /* ColumnGap */

    // Tables
    public BorderCollapse BorderCollapse { get; init; }
    public float BorderSpacingHorizontal { get; init; } /* BorderSpacingVertical */
    public TableLayout TableLayout { get; init; }
    public CaptionSide CaptionSide { get; init; }
    public EmptyCells EmptyCells { get; init; }
    public int ColumnSpan { get; init; } /* RowSpan: from the colspan/rowspan attributes, carried here so layout does not read attributes */

    // Generated content (only on Before/After styles)
    public IReadOnlyList<ContentItem>? Content { get; init; }     // strings, counter(), counters() and quotes (#1237); empty = none, null = normal
    public IReadOnlyList<CounterChange> CounterReset, CounterIncrement, CounterSet { get; init; }   // as written, empty = none (#1237)
    public StyleImage? ListStyleImage { get; init; }               // url() or gradient, inherited (#1237)
    public IReadOnlyList<string>? Quotes { get; init; }            // open/close pairs; empty = none; null = auto (from lang), inherited (#1237)

    // Replaced elements
    public ObjectFit ObjectFit { get; init; }
    public LengthPercentage ObjectPositionX { get; init; }        // initial 50%
    public LengthPercentage ObjectPositionY { get; init; }        // initial 50%

    // Sizing and text overflow (#1143)
    public AspectRatio AspectRatio { get; init; }
    public TextOverflow TextOverflow { get; init; }               // Clip, Ellipsis

    // Shadows (#1150): first shadow on top, empty = none, colours resolved; TextShadow is inherited
    public IReadOnlyList<Shadow> BoxShadow { get; init; }
    public IReadOnlyList<Shadow> TextShadow { get; init; }

    // Custom properties (#1144): name to token text, var() substituted; inherited, empty and shared by default, compared by content
    public IReadOnlyDictionary<string, string> CustomProperties { get; init; }
    public Appearance Appearance { get; init; }  // form controls: None drops the widget look
}

public readonly record struct Shadow(float OffsetX, float OffsetY, float Blur, float Spread, Color Color, bool Inset, bool IsCurrentColor = false);   // currentcolor inherits as the keyword

public readonly record struct Display(DisplayOutside Outside, DisplayInside Inside, bool ListItem)
{
    public static readonly Display None;      // Outside = None
    public static readonly Display Contents;
}
public enum DisplayOutside : byte { None, Contents, Block, Inline, TableRowGroup, TableHeaderGroup, TableFooterGroup,
    TableRow, TableCell, TableColumnGroup, TableColumn, TableCaption }
public enum DisplayInside : byte { Flow, FlowRoot, Flex, Table }
```

The property enums (`Position`, `Float`, `BorderStyle`, ...) hold the keywords of the respective specifications. Which properties are inherited is part of the type (used by `CreateAnonymous` and `InheritFrom`), so the cascade and the layout's box generation agree on it. The record's generated equality compares `FontFamily` by reference, so `ComputedStyle` overrides `Equals`/`GetHashCode` to compare it by content; then identical styles can be shared. **Blockification** (children of a flex container, `float`, absolute positioning, CSS Display §2.7) happens at computed-value time, so it is the style engine's job: layout sees the blockified `Display`. Properties outside this list are not computed in M1; adding one later is additive.

### 4.4 Text (`ManagedWebEngine.Text.Abstractions`)

Project location: `src/Rendering/ManagedWebEngine.Text.Abstractions`. References: `Dom` (primitives).

```csharp
namespace ManagedWebEngine.Text;

public interface IFontSystem
{
    // Best face for the family list; walks the list, then the generic family, then the system default. Never null.
    FontFace Match(in FontQuery query);

    // A face that has a glyph for the code point, for fallback. Null if no installed face has one.
    FontFace? MatchForCodePoint(int codePoint, in FontQuery query, string? language);

    // Faces from bytes (test fonts; web fonts go through CreatePageFonts). A broken font file throws FontLoadException.
    FontFace Load(ReadOnlyMemory<byte> fontData, int collectionIndex = 0);

    FontFace Get(FontFaceId id);

    // A new, empty set of web fonts for one page, on top of this font system (#1153).
    IPageFontSystem CreatePageFonts();
}

// The fonts of one page: its web fonts (@font-face) on top of the shared font system. The family list is walked in order;
// for each family a web font of that name wins over an installed or embedded font of the same name. Face ids are unique
// across both, so Get answers for either.
public interface IPageFontSystem : IFontSystem, IDisposable
{
    // TrueType, OpenType, WOFF 1.0 or WOFF2 bytes under the descriptor's family, weight, slant and unicode-range.
    // A broken or unsupported font file throws FontLoadException.
    FontFace AddWebFont(ReadOnlyMemory<byte> fontData, WebFontDescriptor descriptor);

    void Clear();                                          // forgets every web font of the page (a new document)
}

public sealed record WebFontDescriptor(string Family)
{
    public int MinWeight { get; init; } = 400;
    public int MaxWeight { get; init; } = 400;
    public FontSlant Slant { get; init; }
    public int MinStretch { get; init; } = 100;
    public int MaxStretch { get; init; } = 100;
    public IReadOnlyList<CodePointRange> UnicodeRanges { get; init; } = [];   // empty: every code point
}

public readonly record struct CodePointRange(int First, int Last);   // unicode-range, both ends included

public readonly record struct FontQuery(IReadOnlyList<string> Families, int Weight, FontSlant Slant, int Stretch = 100);
public enum FontSlant : byte { Upright, Italic, Oblique }
public readonly record struct FontFaceId(int Value);

public sealed class FontFace
{
    public FontFaceId Id { get; }
    public string FamilyName { get; }
    public int Weight { get; }
    public FontSlant Slant { get; }
    public ReadOnlyMemory<byte> Data { get; }              // the font file bytes; shared, never copied per use
    public int CollectionIndex { get; }
    public int UnitsPerEm { get; }
    public IReadOnlyList<CodePointRange> UnicodeRanges { get; init; }   // a web font's unicode-range; empty for every code point
    public bool Covers(int codePoint);                     // UnicodeRanges empty or containing the code point
    public int Stretch { get; init; } = 100;               // width in percent of normal (OS/2 usWidthClass), for font-stretch matching
    public FontMetrics GetMetrics(float sizePx);           // ascent, descent, line gap, x-height, cap height, underline position/thickness
    public FontSynthesis SynthesisFor(in FontQuery query); // bold if query >= 600 and face < 600; oblique if query slanted and face upright

    // Built by the font system; designMetrics in font units, GetMetrics scales them to the size.
    public FontFace(FontFaceId id, string familyName, int weight, FontSlant slant, ReadOnlyMemory<byte> data,
        int collectionIndex, int unitsPerEm, FontMetrics designMetrics);
}

[Flags] public enum FontSynthesis : byte { None = 0, Bold = 1, Oblique = 2 }   // what a renderer fakes (font-synthesis: auto)

public readonly record struct FontMetrics(float Ascent, float Descent, float LineGap, float XHeight, float CapHeight,
    float UnderlineOffset, float UnderlineThickness);

public interface ITextShaper
{
    // Itemizes the text by font fallback and script, shapes each run. Text is one paragraph-level segment of one style.
    ShapedText Shape(ReadOnlySpan<char> text, in ShapeOptions options);
}

public readonly record struct ShapeOptions(FontQuery Font, float SizePx, TextDirection Direction)
{
    public string? Language { get; init; }                 // BCP 47, from lang=""
    public float LetterSpacing { get; init; }
    public float WordSpacing { get; init; }
    public IReadOnlyList<FontFeature>? Features { get; init; }   // OpenType features in order, later wins; small caps synthesized where the face lacks them
}

public readonly record struct FontFeature(string Tag, int Value);   // e.g. ("smcp", 1), ("liga", 0)

public enum TextDirection : byte { Ltr, Rtl }

public sealed record ShapedText(IReadOnlyList<GlyphRun> Runs, float Width);

public sealed record GlyphRun(
    FontFaceId Font, float SizePx, int TextStart, int TextLength,
    ushort[] GlyphIds, float[] Advances, Point[] Offsets, int[] Clusters,   // Clusters: text index of each glyph
    float Width)
{
    public FontSynthesis Synthesis { get; init; }          // what the face lacks for the requested style
}

public interface ILineBreaker
{
    // UAX #14 line break opportunities: result[i] says whether a break is allowed before text[i].
    void FindBreakOpportunities(ReadOnlySpan<char> text, string? language, Span<LineBreakKind> result);
}

public enum LineBreakKind : byte { None, Allowed, Mandatory }

public interface IBidiResolver                                    // #1142
{
    // UAX #9 embedding levels of one paragraph (P2 to I2 and L1): levels[i] for text[i]; null direction = first strong
    // character. Returns the paragraph level.
    byte ResolveLevels(ReadOnlySpan<char> text, TextDirection? baseDirection, Span<byte> levels);
}

public static class BidiReordering                                // rule L2, implementation-independent
{
    public static int[] VisualOrder(ReadOnlySpan<byte> levels);
}
```

- **Sync:** yes, all three. **Thread safety:** `IFontSystem` is thread-safe (fonts are shared across pages); an `IPageFontSystem` (the web fonts of one page), `ITextShaper` and `ILineBreaker` instances are used by one engine thread each. Each page has its own `IPageFontSystem` and its own shaper over it.
- **Errors:** missing fonts are not errors: `Match` always returns a face; a code point without any face shapes as `.notdef` (glyph 0) of the primary face. A broken font file passed to `Load` throws `FontLoadException` (own type).
- **Fonts across Text and Paint:** glyph runs carry a `FontFaceId`, not a font object of a library. The paint backend resolves the id through `IFontSystem.Get` and builds its own typeface from `FontFace.Data` and `CollectionIndex`, so glyph ids from shaping match glyph ids at paint time because both sides read the same font file.
- **Whitespace collapsing, `text-transform` and bidi reordering are not the text module's job:** collapsing and transform are done by inline layout before shaping. Bidi (#1142, after Q16): inline layout builds the paragraph text with the bidi controls of the inline boxes' `unicode-bidi`, gets the levels from `IBidiResolver`, shapes every run of one level in its direction and reorders each line with `BidiReordering` (L2).

**First implementation: `ManagedWebEngine.Text.HarfBuzz`** (`src/Rendering`).

- Shaping with HarfBuzzSharp: `Blob` over the pinned `FontFace.Data` (`new Blob(IntPtr, int, MemoryMode.ReadOnly)`), `new Face(blob, index)`, `new Font(face)` with `SetScale` to the size in 26.6 or units-per-em scale; per run a `Buffer` with `AddUtf16(ReadOnlySpan<char>, start, length)`, `Direction`, `Script`, `Language` (or `GuessSegmentProperties()`), `ClusterLevel = MonotoneCharacters`, then `Font.Shape(buffer, features)`. `GlyphInfos` give glyph id (`Codepoint`) and `Cluster`, `GlyphPositions` give `XAdvance`, `XOffset`, `YOffset`. Metrics from `Font.TryGetHorizontalFontExtents` and the OS/2 table.
- Itemization: split the text where the primary face has no glyph (via `Font.TryGetGlyph`), find a fallback face with `IFontSystem.MatchForCodePoint`, and by Unicode script.
- Font discovery: HarfBuzz has no font enumeration. The implementation uses SkiaSharp's `SKFontManager.Default` (`MatchFamily`, `MatchCharacter`) to find installed fonts and `SKTypeface.OpenStream` to read their bytes into `FontFace.Data`. This is an implementation detail of `Text.HarfBuzz` (allowed: the rule is about contract signatures), so `Text.HarfBuzz` references SkiaSharp too. A later own font discovery (fontconfig files on Linux, the Fonts folder or DirectWrite on Windows) replaces it without touching the contract.
- Line breaking: neither HarfBuzzSharp nor SkiaSharp exposes UAX #14. `ILineBreaker`'s first implementation is therefore our own UAX #14 implementation (pair table plus the line break property data from the Unicode Character Database), in its own project `ManagedWebEngine.Text.Unicode` (`src/Rendering`), a separate implementation of `ILineBreaker` that any text implementation can use, tested against the Unicode `LineBreakTest.txt` (decided in Q17). The same project holds `UnicodeBidiResolver`, the own UAX #9 implementation of `IBidiResolver` (bidi class and paired bracket data generated from the Unicode Character Database), tested against `BidiTest.txt` and `BidiCharacterTest.txt` (#1142).

### 4.5 Layout (`ManagedWebEngine.Layout.Abstractions`)

Project location: `src/Rendering/ManagedWebEngine.Layout.Abstractions`. References: `Dom`, `Css.Abstractions`, `Text.Abstractions`, `Images.Abstractions` (`ImageId`), `Paint.Abstractions` (for the paint phase, 4.5.4).

Layout has no third-party building block (plan: "What remains to be built ourselves is mainly layout"). Its only implementation is `ManagedWebEngine.Layout` (own). The contract is still split into types so that the formatting contexts can be built as separate work packages against the Abstractions (section 7).

#### 4.5.1 Entry point

```csharp
namespace ManagedWebEngine.Layout;

public interface ILayoutEngine
{
    // Builds the box tree from the styled DOM and lays it out into fragments. Synchronous, engine thread.
    // Requires IStyleEngine.UpdateStyles to have run.
    FragmentTree Layout(Document document, in LayoutEnvironment environment);
}

public readonly record struct LayoutEnvironment(Size ViewportCssPx, float DevicePixelRatio);

public interface IImageLookup                          // implemented by Core's image cache: what layout needs to know about images
{
    // Image of a replaced element (<img>): natural size in CSS px and the handle, if decoded. False while loading or broken.
    bool TryGetImage(Element element, out Size naturalSize, out ImageId image);

    // Image of a CSS url() (background-image), resolved against nothing: the Url in ComputedStyle is already absolute.
    bool TryGetImage(Url url, out Size naturalSize, out ImageId image);
}
```

Images reach the display list only through layout. The box tree builder (WP 8) is the only caller of `IImageLookup`: it resolves `<img>` into `ReplacedBox.Image`/`NaturalSize` and `background-image` into `Box.Background`. The formatting contexts and the dispatcher copy these into the fragments (`ImageFragment` for `<img>`, `BoxFragment.Background` for `background-image`, section 4.5.3) and never call the lookup. The paint phase gets no lookup of its own; it works only on fragments. An image that is still loading or broken resolves to nothing: a replaced box keeps its `width`/`height`-given size, a background shows only its colour; when the image arrives, Core marks layout dirty (section 4.8) and the next pass picks it up.

`ILayoutEngine`'s implementation receives its services in its constructor:

```csharp
public sealed record LayoutServices(IFontSystem Fonts, ITextShaper Shaper, ILineBreaker LineBreaker, IImageLookup Images,
    FormattingContextSet FormattingContexts)                      // section 4.5.2
{
    public IBidiResolver? BidiResolver { get; init; }             // #1142
}
```

#### 4.5.2 Box tree and formatting contexts

```csharp
public abstract class Box
{
    protected Box(Node? node, ComputedStyle style, BackgroundImage? background = null);
    public Node? Node { get; }                      // null for anonymous boxes
    public ComputedStyle Style { get; internal set; } // layout swaps in the flow-relative style of a vertical writing mode while it
                                                    // lays the box out, and back afterwards (#1294)
    public BackgroundImage? Background { get; }     // Style.BackgroundImage resolved by the box tree builder through IImageLookup;
                                                    // null if none, loading or broken. Contexts copy it into the BoxFragment.
    public Box? Parent { get; }
    public IReadOnlyList<Box> Children { get; }
    public void AppendChild(Box child);             // used by the box tree builder and by tests; formatting contexts never call it

    // Which formatting context lays out this box's contents; the dispatcher picks the context from it.
    public abstract FormattingContextKind ContentFormattingContext { get; }
}

public enum FormattingContextKind : byte
{
    Block, Inline, Flex, Table,   // laid out by the matching context of FormattingContextSet
    Atom,                         // ReplacedBox, ListMarkerBox: laid out by the dispatcher itself (see "Atoms" below)
    Internal,                     // TextBox, LineBreakBox, InlineBox, table-internal boxes: laid out inside their parent's
                                  // context, never passed to LayoutChild (doing so throws InvalidOperationException)
}

// Every concrete box type has a public constructor (node, style, plus its own values), so tests build box trees by hand.
public sealed class BlockContainerBox : Box        // ContentFormattingContext = Inline if ChildrenAreInline, else Block
{
    public BlockContainerBox(Node? node, ComputedStyle style, bool childrenAreInline, bool establishesBfc);
    public bool ChildrenAreInline { get; }
    public bool EstablishesBfc { get; }
}
public sealed class InlineBox : Box { }               // Internal: <span>, <a>, ...; laid out by the inline context of its block container
public sealed class TextBox : Box { public string Text { get; } }   // Internal; whitespace not yet collapsed
public sealed class LineBreakBox : Box { }            // Internal: <br>
public sealed class ReplacedBox : Box { public ImageId? Image { get; } public Size? NaturalSize { get; } }   // Atom: <img>, resolved through IImageLookup by the builder
public sealed class FlexContainerBox : Box { }        // Flex
public sealed class TableWrapperBox : Box { }         // Table: the whole table, i.e. the table box plus its captions
public sealed class TableBox : Box { }                // Internal: the grid, laid out by the table context as part of the wrapper
public sealed class TableRowGroupBox : Box { } /* TableRowBox, TableColumnBox, TableColumnGroupBox: Internal */
public sealed class TableCellBox : Box { public TableCellBox(Node? node, ComputedStyle style, bool childrenAreInline, BackgroundImage? background = null); public bool ChildrenAreInline { get; } }   // Block or Inline by ChildrenAreInline, like a block container; the table context lays out its contents through LayoutChild
public sealed class TableCaptionBox : Box { public TableCaptionBox(Node? node, ComputedStyle style, bool childrenAreInline, BackgroundImage? background = null); public bool ChildrenAreInline { get; } }   // Block or Inline by ChildrenAreInline; the table context lays it out through LayoutChild
public sealed class ListMarkerBox : Box { public string Text { get; } public Size? ImageSize { get; init; } }   // Atom: outside marker ("•", "1.", or a list-style-image painted as its background, #1237); inside markers are generated as TextBox (an image as ReplacedBox)

// The formatting contexts the dispatcher may use, one per kind. The host's composition root (WP 17) fills it
// through EngineServices with the real contexts; a test fills the kinds it does not test with stubs from tests/ManagedWebEngine.TestDoubles.
public sealed record FormattingContextSet(IFormattingContext Block, IFormattingContext Inline, IFormattingContext Flex, IFormattingContext Table);

public interface IFormattingContext
{
    // Lays out the box's contents under the given constraints. Pure function of box, constraints and the
    // results of child layouts; it does not keep state between calls.
    LayoutResult Layout(Box box, in ConstraintSpace space, ILayoutContext context);

    // Min-content and max-content inline size, for shrink-to-fit, flex basis and table column widths.
    IntrinsicSizes ComputeIntrinsicSizes(Box box, ILayoutContext context);
    // The contents' sizes plus borders and padding, without the box's own width/min-width/max-width (flex item content size, #1129).
    IntrinsicSizes ComputeContentIntrinsicSizes(Box box, ILayoutContext context) => ComputeIntrinsicSizes(box, context);
}

public readonly record struct ConstraintSpace(
    float AvailableInlineSize,                       // definite width the box may use; with IsFixedInlineSize: the box's border-box width
    float? AvailableBlockSize,                       // null = indefinite height; with IsFixedBlockSize: the box's border-box height
    float PercentageResolutionInlineSize,            // the containing block's width
    float? PercentageResolutionBlockSize)            // the containing block's height, null if indefinite
{
    public bool IsFixedInlineSize { get; init; }     // the parent dictates the width (block in flow, flex item, table cell)
    public bool IsFixedBlockSize { get; init; }      // the parent dictates the height (stretched flex item, table cell height)
    public bool IsContentBlockSize { get; init; }    // the parent measures the content height: height/min/max ignored (column flex item, #1129)
}

// The CSS box model, resolved the same way by every context (CSS 2.2 §8, §10). Delivered and unit-tested by WP 0, so the
// four parallel contexts do not each re-implement it and cannot diverge. Plain static code inside Layout.Abstractions.
public readonly record struct BoxEdges(Edges Margin, Edges Border, Edges Padding, AutoMargins AutoMargins);
[Flags] public enum AutoMargins : byte { None = 0, Top = 1, Right = 2, Bottom = 4, Left = 8 }   // auto margins resolve to 0 here; the context distributes them

public static class BoxModel
{
    // Margins, borders and padding; percentages against the containing block's width (also for vertical edges, as CSS says).
    public static BoxEdges ResolveEdges(ComputedStyle style, float percentageBaseInlineSize);

    // Border-box width from width/min-width/max-width and box-sizing; null if width is auto (the context decides).
    public static float? ResolveInlineSize(ComputedStyle style, in BoxEdges edges, float percentageBaseInlineSize);
    public static float ClampInlineSize(ComputedStyle style, in BoxEdges edges, float borderBoxInlineSize, float percentageBaseInlineSize);

    // Border-box height from height/min-height/max-height and box-sizing, given the content height the context measured.
    public static float ResolveBlockSize(ComputedStyle style, in BoxEdges edges, float contentBlockSize, float? percentageBaseBlockSize);
}

public readonly record struct IntrinsicSizes(float MinContent, float MaxContent);

public sealed record LayoutResult(BoxFragment Fragment)
{
    public float? FirstBaseline { get; init; }       // for inline-block, flex and table baseline alignment
    public float? LastBaseline { get; init; }
    public CollapsedMargins CollapsedMarginBefore { get; init; } // block margin collapsing through the boundary: the contents'
    public CollapsedMargins CollapsedMarginAfter { get; init; }  // margins without the box's own (the parent resolves those)
}

// A set of adjoining margins (CSS 2.2 §8.3.1) as its largest positive and most negative margin; Value = Positive + Negative.
public readonly record struct CollapsedMargins(float Positive, float Negative)
{
    public float Value { get; }
    public CollapsedMargins With(float margin);
    public CollapsedMargins With(CollapsedMargins other);
}

public interface ILayoutContext
{
    // Lays out a child box with the context from FormattingContextSet that matches child.ContentFormattingContext (dispatcher).
    LayoutResult LayoutChild(Box child, in ConstraintSpace space);
    IntrinsicSizes GetIntrinsicSizes(Box child);
    IntrinsicSizes GetContentIntrinsicSizes(Box child);   // ComputeContentIntrinsicSizes of the child's context (#1129)
    IFontSystem Fonts { get; }
    ITextShaper Shaper { get; }
    ILineBreaker LineBreaker { get; }
    IBidiResolver? BidiResolver => null;                  // null: no bidi reordering (#1142)
    LayoutEnvironment Environment { get; }
}
```

**Who generates boxes.** The box tree builder (part of `ILayoutEngine`'s implementation, WP 8) is the only owner of box generation. It produces a complete, valid box tree before any formatting context runs:

- one box per element by its computed `Display` (`display: none` makes none, `contents` makes none but keeps the children);
- anonymous block boxes around inline content next to blocks, and the block-in-inline split (CSS 2.2 §9.2.1.1);
- the anonymous table objects of CSS Tables §3.9 ("table fix-up": missing table, row group, row and cell boxes, the table wrapper box);
- anonymous flex items around runs of text directly inside a flex container (the blockification of element children is already in the computed style, section 4.3.3);
- `::before`/`::after` boxes from `ElementStyle.Before`/`After`, and list marker boxes for `display: list-item`;
- anonymous boxes get their style from `ComputedStyle.CreateAnonymous`, text boxes from `ComputedStyle.InheritFrom`.

Formatting contexts receive finished boxes and never change the tree.

**Who sizes what.** Both sides use `BoxModel`, so they compute the same edges:

- The parent's context resolves the child's margins (`BoxModel.ResolveEdges`, auto margins by its own rules: centring in block flow, free space in flex) and, where the parent decides it (blocks in flow, flex items, table cells), the child's border-box width, which it passes as `AvailableInlineSize` with `IsFixedInlineSize`. It positions the returned fragment.
- The child's context (picked by the dispatcher) resolves the child's own borders and padding with the same `BoxModel.ResolveEdges`, lays out the contents inside them, determines the border-box height with `BoxModel.ResolveBlockSize` (unless `IsFixedBlockSize`) and returns the child's `BoxFragment` with `Border`, `Padding`, `Background` and `Size` filled. If the width is not fixed (shrink-to-fit, e.g. inline-block), it uses `BoxModel.ResolveInlineSize` and its own intrinsic sizes.

**Atoms.** The dispatcher (WP 8) lays out boxes of kind `Atom` itself, so no formatting context has to know how and none depends on another's code:

- `ReplacedBox`: replaced element sizing of CSS 2.2 §10.3.2, §10.4, §10.6.2 and §10.7 (natural size and aspect ratio combined with `width`, `height`, `aspect-ratio`, min/max, `box-sizing`; 300×150 default without natural size), then `object-fit`. Layout never reads the `width` and `height` attributes: they reach it only as presentational hints of the cascade (#1340), so an author's `height: auto` wins over the attribute; a canvas's attributes stay its natural size. Returns a `BoxFragment` for the border box with one `ImageFragment` child for the content box (no child if the image is loading or broken). `GetIntrinsicSizes` returns the resolved width as both min- and max-content.
- `ListMarkerBox`: shapes the marker text with the box's style and returns a `BoxFragment` with one `TextFragment` child; the block context places it outside the list item's first line.
- Every context that meets an atom (a block-level `<img>` in block flow, an `<img>` as flex item or in a table cell, an inline `<img>` or inline-block on a line) calls `LayoutChild` and only positions the result. Inline-blocks are kind `Block`/`Inline` (block containers), not atoms, and go through the matching context like any other child.

The formatting contexts of M1 and who builds them (section 7): block flow (`BlockFormattingContext`: block-level children, margins and margin collapsing, `width`/`height`/min/max, `box-sizing`, `overflow` clipping, list marker placement), inline flow (`InlineFormattingContext`: whitespace collapsing, `text-transform`, shaping, line breaking, line boxes, `text-align`, `vertical-align`, `line-height`, placing atomic inlines (inline-blocks and inline replaced elements, laid out through `LayoutChild`) on lines), flex (`FlexFormattingContext`: the CSS Flexbox algorithm, single and multi line), table (`TableFormattingContext`, laying out a `TableWrapperBox`: the wrapper's width (shrink-to-fit of the table), captions sized to the table and placed by `caption-side` (their contents through `LayoutChild`), auto and fixed table layout of the grid on the fixed-up box tree, `colspan`/`rowspan`, `border-spacing`, `border-collapse`, cell contents through `LayoutChild` with fixed sizes). Each implements `IFormattingContext` and depends only on Layout.Abstractions; none of them knows another's class. Floats and positioned layout are not listed (see Q7).

#### 4.5.3 Fragment output

```csharp
public sealed class FragmentTree
{
    public FragmentTree(BoxFragment root, Size documentSize);
    public BoxFragment Root { get; }                 // the initial containing block
    public Size DocumentSize { get; }                // scrollable size
}

public abstract class Fragment
{
    public Point Offset { get; }                     // relative to the parent fragment's border box
    public Size Size { get; }
    public Node? Node { get; }                       // for hit testing and later DevTools; never read by paint
}

public sealed class BoxFragment : Fragment
{
    public Box Box { get; }
    public ComputedStyle Style { get; }
    public Edges Border { get; }
    public Edges Padding { get; }
    public IReadOnlyList<Fragment> Children { get; }
    public bool ClipsOverflow { get; }
    public BackgroundImage? Background { get; }     // copied from Box.Background by the context that builds the fragment
}

public sealed record BackgroundImage(ImageId Image, Size NaturalSize);   // position, size and repeat come from Style; the paint phase computes the tiles

public sealed class LineFragment : Fragment { public IReadOnlyList<Fragment> Children { get; } public float Baseline { get; } }
public sealed class TextFragment : Fragment
{
    public ComputedStyle Style { get; }
    public GlyphRun Glyphs { get; }                  // already shaped; slice of the run for this line
    public float Baseline { get; }
    public bool IsInVerticalLine { get; init; }      // a run of a vertical line (#1294): shaped and placed in the line's horizontal
                                                     // coordinates, painted turned clockwise, upright characters standing in 1em cells
}
public sealed class ImageFragment : Fragment { public ComputedStyle Style { get; } public ImageId Image { get; } public Rect ContentRect { get; } }
```

Every fragment type has a public constructor taking all its properties, so the paint phase's tests (WP 13) build fragment trees by hand. Fragments are immutable once produced. Every layout produces a new fragment tree; the box tree is built again only for the changed subtrees (#1478), so boxes are shared between layouts and an older fragment tree (the last frame's, a print layout's) points to the same boxes, whose `Parent` may lead into the newer tree. The boxes an element no longer shows (under `display: none`, removed) let go of their old parent when their ancestor is built again, so a kept box never holds an old tree alive; only an element's own old boxes are walked for that (with `display: contents`, a slot for example, the element's list holds its children's boxes, which may be in the new tree again).

#### 4.5.4 Paint phase (fragments to display list)

```csharp
public interface IPaintPhase
{
    // Walks the fragment tree in CSS painting order (CSS 2.2 Appendix E) and produces the display list for the viewport.
    // Needs nothing but the fragments: images are already resolved to ImageIds (ImageFragment, BoxFragment.Background).
    DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx);
}
```

> **Refinement:** the plan has no project for the step between layout and the paint backend. Painting order is engine logic, not backend logic, so it lives with layout in `ManagedWebEngine.Layout`, and the backend only executes a flat display list.

- **Sync:** yes. **Errors:** layout never throws for content; a box it cannot lay out (unknown display value) is laid out as block. A missing image lays out as a zero-size or `width`/`height`-sized replaced box.

**First implementation: `ManagedWebEngine.Layout`** (own, `src/Rendering`).

### 4.6 Paint (`ManagedWebEngine.Paint.Abstractions`)

Project location: `src/Rendering/ManagedWebEngine.Paint.Abstractions`. References: `Dom` (primitives), `Text.Abstractions` (`FontFaceId`, `IFontSystem`), `Images.Abstractions` (`ImageId`, `Bitmap`).

#### 4.6.1 Display list

```csharp
namespace ManagedWebEngine.Paint;

public sealed record DisplayList(IReadOnlyList<DisplayItem> Items, Size ViewportCssPx);

public abstract record DisplayItem;                  // coordinates: CSS px in viewport space (scroll already applied)
public sealed record FillRect(Rect Rect, Color Color) : DisplayItem;
public sealed record FillRoundedRect(Rect Rect, CornerRadii Radii, Color Color) : DisplayItem;
public sealed record DrawBorder(Rect Rect, Edges Widths, BorderSide Top, BorderSide Right, BorderSide Bottom, BorderSide Left, CornerRadii Radii) : DisplayItem;
public sealed record DrawGlyphs(FontFaceId Font, float SizePx, Point Origin, ushort[] GlyphIds, Point[] Positions, Color Color) : DisplayItem
{
    public FontSynthesis Synthesis { get; init; }          // from the glyph run: bold drawn emboldened, oblique skewed
}
public sealed record DrawLine(Point From, Point To, float Thickness, Color Color, LineStyle Style) : DisplayItem;   // text decoration
public sealed record DrawImage(ImageId Image, Rect Source, Rect Destination, ImageSampling Sampling) : DisplayItem;
public sealed record DrawImageTiled(ImageId Image, Rect Area, Rect Tile, TileRepeat Repeat) : DisplayItem;          // background-repeat
public sealed record DrawBoxShadow(Rect Rect, CornerRadii Radii, Point Offset, float Blur, float Spread, Color Color, bool Inset) : DisplayItem;   // border box (outer) or padding box (inset); sigma = Blur / 2
public sealed record DrawTextShadow(FontFaceId Font, float SizePx, Point Origin, ushort[] GlyphIds, Point[] Positions, Color Color, float Blur) : DisplayItem;   // Origin includes the offset
public sealed record DrawLineShadow(Point From, Point To, float Thickness, Color Color, LineStyle Style, float Blur) : DisplayItem;   // text-shadow of a decoration line, offset included
public sealed record PushClip(Rect Rect, CornerRadii Radii) : DisplayItem;
public sealed record PopClip : DisplayItem;
public sealed record PushOpacity(float Opacity) : DisplayItem;
public sealed record PopOpacity : DisplayItem;

public readonly record struct BorderSide(Color Color, BorderLineStyle Style);   // Solid, Dashed, Dotted, Double, Groove, Ridge, Inset, Outset
public enum ImageSampling : byte { Smooth, Pixelated }
```

The display list is plain data (records of primitives and ids). That keeps it serializable, so a later out-of-process compositor or GPU process can receive it unchanged, and it lets contract tests compare display lists as values.

#### 4.6.2 Backend

```csharp
public interface IPaintBackend
{
    IRenderSurface CreateSurface(PixelSize size);
    // Rasterizes the display list onto the surface, scaled by devicePixelRatio. Synchronous.
    void Render(DisplayList list, IRenderSurface surface, float devicePixelRatio, IPaintResources resources);
}

public interface IRenderSurface : IDisposable
{
    PixelSize Size { get; }
    // Copies the pixels as BGRA8, premultiplied alpha, rows top to bottom.
    void ReadPixels(Span<byte> destination, int stride);
}

public interface IPaintResources
{
    FontFace GetFont(FontFaceId id);                 // from IFontSystem
    Bitmap GetImage(ImageId id);                     // from Core's image cache
}
```

- **Sync:** yes. **Errors:** an unknown font or image id is a programming error (`KeyNotFoundException` from the resources); a display list is always renderable.
- **Pixel format:** BGRA8 premultiplied everywhere (surface, frames, decoded images). It is the native format of Skia on little-endian machines and of Avalonia's `WriteableBitmap`, so no conversion happens on the way.

> **Refinement:** the plan's engine edge "Out: pixels onto a Skia surface" becomes "out: frames of BGRA8 pixels" in the contract (section 5). The Skia surface exists inside `Paint.Skia`; no host sees a Skia type. See Q9.

**First implementation: `ManagedWebEngine.Paint.Skia`** (`src/Rendering`). `CreateSurface` calls `SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul))`. `Render` takes `surface.Canvas`, scales by the device pixel ratio and maps items: `FillRect`/`FillRoundedRect` to `DrawRect`/`DrawRoundRect` with an `SKPaint`; `DrawBorder` to paths per side; `DrawGlyphs` to an `SKTextBlobBuilder.AllocatePositionedRun(SKFont, count)` filled with glyph ids and positions, then `DrawText(SKTextBlob, ...)`, where the `SKFont` wraps an `SKTypeface.FromData(SKData, index)` created once per `FontFaceId` from `FontFace.Data` and cached; `DrawImage` to `DrawImage(SKImage, src, dest, sampling)` with an `SKImage` created once per `ImageId` from the `Bitmap` pixels (`SKImage.FromPixels`) and cached; `PushClip`/`PopClip` to `Save`/`ClipRect`/`ClipRoundRect`/`Restore`; `PushOpacity` to `SaveLayer` with alpha. `ReadPixels` calls `SKSurface.ReadPixels` into the destination.

### 4.7 Images (`ManagedWebEngine.Images.Abstractions`)

Project location: `src/Rendering/ManagedWebEngine.Images.Abstractions`. References: `Dom` (primitives).

> **Deviation:** the plan lists images under the module "Graphics" but has no project for them in the repo structure. This document adds `ManagedWebEngine.Images.Abstractions` and `ManagedWebEngine.Images.Skia` under `src/Rendering` (see Q15).

```csharp
namespace ManagedWebEngine.Images;

public interface IImageDecoder
{
    // Reads only the header: format and natural size. Null if the format is not recognised.
    ImageInfo? Probe(ReadOnlySpan<byte> data);

    // Decodes the first frame. Null if the data is broken or the format unsupported (a broken image is not an exception).
    Bitmap? Decode(ReadOnlySpan<byte> data, string? mimeTypeHint);
}

public readonly record struct ImageInfo(string Format, int Width, int Height, bool IsAnimated);   // "png", "jpeg", "gif", "webp", "bmp", "ico"

public sealed class Bitmap                          // immutable after creation, safe to share across threads
{
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public ReadOnlyMemory<byte> Pixels { get; }     // BGRA8, premultiplied
    public Bitmap(int width, int height, int stride, byte[] pixels);
}

public readonly record struct ImageId(int Value);    // assigned by Core's image cache
```

- **Sync:** yes, CPU-bound. Core runs decoding off the engine thread; the resulting `Bitmap` is immutable and handed over.
- **Animated images:** first frame only in M1 (`IsAnimated` reports it).
- **As built (#1156): SVG images.** `IVectorImageDecoder.Decode(data, mimeTypeHint)` parses an SVG into an `IVectorImage` (null if broken) with `NaturalDimensions(Width?, Height?, AspectRatio?)` from width, height and viewBox, and `Rasterize(width, height)` into a `Bitmap` of exactly that device size. Core's image cache sniffs SVG (content type `image/svg+xml`, or markup whose first kilobyte holds `<svg`), keeps the parsed image and, after the paint phase, replaces its `DrawImage`/`DrawImageTiled` items with rasters at the destination or tile size times the device scale (`EngineServices.VectorImages`, optional). Layout learns a ratio without natural size through `IImageLookup.GetNaturalRatio` (the size is then reported as 0 by 0): `ReplacedBox.NaturalRatio` fills the containing block's width (300 px while it is unknown), `BackgroundImage.NaturalRatio` sizes an `auto` background as `contain`. Implementation: `ManagedWebEngine.Images.Svg` on Svg.Skia 5.1.1 (MIT; its parser Svg.Custom is MS-PL), the last line on SkiaSharp 3.119; DTDs, external entities, images and elements are not loaded. Inline `<svg>` in HTML is not rendered.

**First implementation: `ManagedWebEngine.Images.Skia`** (`src/Rendering`). `Probe` and `Decode` use `SKCodec.Create(SKData)` over the bytes; `SKCodec.Info` gives width and height, `EncodedFormat` the format, `FrameCount > 1` animation. `Decode` allocates the pixel array and calls `SKCodec.GetPixels(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul), IntPtr)` into it (pinned); a result other than `Success`/`IncompleteInput` returns `null`. Skia's codecs cover PNG, JPEG, GIF, WebP, BMP, ICO.

### 4.8 Core (`ManagedWebEngine.Core`)

Project location: `src/Core/ManagedWebEngine.Core`. References: `Dom`, every `*.Abstractions` of section 4, `Host.Abstractions`. No implementation project.

Core has no abstraction project of its own (plan: Core is "pipeline, event loop, wiring"); it is the consumer of all contracts and the engine side of the host messages.

```csharp
namespace ManagedWebEngine.Core;

public sealed record EngineServices                  // composition root input; no DI container (principle 2)
{
    public required IHttpTransport Http { get; init; }
    public required ICookieStore Cookies { get; init; }      // #1157: shared by all pages of the engine
    public required IHtmlParser Html { get; init; }
    public required ICssParser CssParser { get; init; }
    public required Func<ICssParser, IStyleEngine> StyleEngine { get; init; }
    public required IFontSystem Fonts { get; init; }
    public required Func<IFontSystem, ITextShaper> Shaper { get; init; }   // the shaper of one page, over its IPageFontSystem (#1153)
    public required ILineBreaker LineBreaker { get; init; }
    public IBidiResolver? BidiResolver { get; init; }             // #1142
    public required Func<LayoutServices, ILayoutEngine> Layout { get; init; }
    public required FormattingContextSet FormattingContexts { get; init; }
    public required IPaintPhase PaintPhase { get; init; }
    public required IPaintBackend Paint { get; init; }
    public required IImageDecoder Images { get; init; }
    public Action<PageId, RenderTimings>? Timings { get; init; }   // optional: phase timings before each frame, on the engine thread (#1166)
    public IUrlCheck? UrlCheck { get; init; }      // optional: the host's URL check before every document load (#1194, section 9.42)
}

// Phase durations of a page's navigation, summed over its frames; Total is wall time from the navigation's start (#1166).
public sealed record RenderTimings(TimeSpan Parse, TimeSpan Style, TimeSpan Layout, TimeSpan Paint, TimeSpan Raster, TimeSpan Total);

public static class InProcessEngine
{
    // Starts an engine in this process and returns the host's end of the message channel (section 5).
    public static IEngineConnection Start(EngineServices services);
}
```

Inside Core (not contracts, listed so the wiring work package knows its scope):

- **Event loop skeleton.** One engine thread per page with a task queue and a `SynchronizationContext` that posts continuations back to it, so `await` inside Core returns to the engine thread. After each task, if the document has dirty flags and the host has acknowledged the previous frame, a rendering update runs: `UpdateStyles` → `Layout` → `BuildDisplayList` → `Render` → frame delivery.
- **Resource loader.** `http`/`https` through `IHttpTransport`, following up to 20 redirects; `file:` from the file system (needed by the headless host's reference pages); `data:` decoded in Core; `about:blank`. Charset from `Content-Type` goes to the parser as `TransportEncoding`.
- **Pipeline for one navigation.** Load the document bytes → `IHtmlParser.ParseDocument` (off the engine thread) → hand over the document → collect `<style>` and `<link rel=stylesheet>` in document order, fetch linked sheets and `@import` targets, parse with `ICssParser` → `IStyleEngine.SetStyleSheets` (UA sheet first) → first rendering update → fetch and decode `<img src>` and `background-image` URLs in parallel (decoding off the engine thread), each finished image calls `Document.MarkLayoutDirty()` → load state `Complete` when the document, all style sheets and all images are done or failed.
- **UA style sheet.** The HTML standard's "Rendering" section as an embedded CSS resource in Core.
- **Image cache.** Assigns `ImageId`s, implements `IImageLookup` and `IPaintResources`.
- **Viewport scrolling** from wheel events and the arrow and page keys (Q8, option b).

### 4.9 Host (`ManagedWebEngine.Host.Abstractions`)

Project location: `src/Hosts/ManagedWebEngine.Host.Abstractions`. References: **nothing** (not even `Dom`), so the messages stay plain data and a host does not need the engine's assemblies to talk to an engine in another process later.

```csharp
namespace ManagedWebEngine.Host;

public interface IEngineConnection : IAsyncDisposable
{
    ValueTask SendAsync(HostMessage message, CancellationToken cancellationToken = default);
    IAsyncEnumerable<EngineMessage> ReadMessagesAsync(CancellationToken cancellationToken = default);   // one reader
    IFrameBuffers Frames { get; }
}

public interface IFrameBuffers
{
    // Pixels of a delivered frame. Valid until the host sends FrameAck for it.
    ReadOnlySpan<byte> GetPixels(FrameBufferHandle handle);
}
```

The messages are in section 5. Hosts of M1:

- **`ManagedWebEngine.Host.Headless`** (`src/Hosts`): a library plus a console program. `HeadlessRenderer.RenderToPngAsync(string url, int width, int height, float scale, string outputPath)` creates a page, navigates, waits for `LoadState.Complete` and the next `FrameReady`, and writes the frame as PNG. The console program wraps it (`--url`, `--width`, `--height`, `--out`). Used by the render screenshot tests (section 8).
  > **Refinement:** the plan describes the headless host as "no window, CDP only". CDP is not in M1; in M1 the headless host renders PNGs. CDP is added to the same host later.
- **`ManagedWebEngine.Host.Demo`** (`src/Hosts`): an Avalonia desktop app, one window with an address bar (text box and Go button) and the page view below. On `FrameReady` it copies the pixels into a `WriteableBitmap` (BGRA8 premultiplied, `Lock()` then copy into the locked framebuffer's address), invalidates the view and sends `FrameAck`. Window size changes send `Resize` with the size in device pixels (`Bounds` times `RenderScaling`). Pointer, wheel and key events of the view are translated into input messages. The title bar shows `TitleChanged`. Short name for HuAIBridge: `mwe-demo`. The host ticket adds its build command and output folder to `CLAUDE.md`.
- `Host.Avalonia` (the control for Vandle) is not in M1.

---

## 5. Engine to host messages

All messages are sealed records with only these member types: `int`, `long`, `float`, `bool`, `string`, enums defined in `Host.Abstractions`, `byte[]` (only where noted), other message records, and arrays of plain value records of `Host.Abstractions` (`PageTextLink[]`; such a message compares its arrays by content). No `Stream`, no delegates, no interfaces, no references to engine objects (`Node`, `Document`, `Bitmap`), no `Uri` (URLs are strings). Every message carries the `PageId` it belongs to, so several pages (tabs) can share one connection later.

```csharp
public readonly record struct PageId(int Value);
public readonly record struct NavigationId(long Value);

public abstract record HostMessage(PageId Page);
public abstract record EngineMessage(PageId Page);
```

### 5.1 Host to engine

| Message | Fields | Meaning |
|---|---|---|
| `CreatePage` | `Page`, `int Width`, `int Height`, `float DeviceScale`, `ProxySettings? Proxy` (optional, null) | New page with a viewport in device pixels; every request of the page goes through `Proxy`, or directly when null. |
| `SetProxy` | `Page`, `ProxySettings? Proxy` | The page's proxy from its next navigation (or reload) on; null connects directly. A running navigation keeps its proxy. |
| `ClosePage` | `Page` | Releases the page and its frame buffers. |
| `Navigate` | `Page`, `NavigationId Navigation`, `string Url` | Starts a navigation; the host picks the id so it can match replies. |
| `LoadHtml` | `Page`, `NavigationId Navigation`, `string Html`, `string? BaseUrl` | Shows Html as the page's document without a URL to load it from (#1458), through the srcdoc path of the iframes at the top level: the document's URL is about:blank, its origin opaque (as Chrome's for such content), its relative loads resolve against BaseUrl (a `<base>` element wins; without BaseUrl against about:blank, so they load nothing; scripts' URL reflection such as `img.src` and `document.baseURI` still use the document's URL, as for srcdoc). `NavigationCommitted` names about:blank; a `Reload` (and the process manager's restart after a crash) shows the same Html again. `WebViewCore.LoadHtml(html, baseUrl)` makes a new history entry about:blank that keeps the HTML, so going back or forward to it sends it again. |
| `Reload` | `Page`, `NavigationId Navigation` | Navigates to the current URL again. |
| `Stop` | `Page` | Cancels the running navigation and outstanding loads. |
| `Resize` | `Page`, `int Width`, `int Height`, `float DeviceScale` | New viewport size in device pixels and device pixel ratio. |
| `PointerInput` | `Page`, `PointerAction Action` (Move, Down, Up, Leave), `float X`, `float Y` (device px), `MouseButton Button`, `MouseButtons Buttons`, `Modifiers Modifiers`, `long TimestampMs` | Mouse and pen. |
| `WheelInput` | `Page`, `float X`, `float Y`, `float DeltaX`, `float DeltaY`, `WheelDeltaMode Mode` (Pixel, Line, Page), `Modifiers Modifiers`, `long TimestampMs`, `bool Smooth` (default false) | Scroll wheel and touchpad. `Smooth`: a wheel click the engine animates in a short ease-out (#1459); false applies the deltas at once. |
| `KeyInput` | `Page`, `KeyAction Action` (Down, Up), `string Key` (DOM `key`), `string Code` (DOM `code`), `Modifiers Modifiers`, `bool Repeat`, `long TimestampMs` | Keys, DOM `KeyboardEvent` names so no host key enum leaks in. |
| `TextInput` | `Page`, `string Text` | Committed text (after IME). |
| `PasteText` | `Page`, `string Text` | Clipboard text of a paste (Ctrl+V), read by the host; inserted into the focused text field (#1179). |
| `PasteText` (#1423) | + `string Html` (default empty, the fragment only), `ClipboardFile[]? Files` (`ClipboardFile(Name, Type, byte[] Data)`, a value record; images as image/png) | The clipboard's HTML and files: they reach the page's `paste` event; an editing host takes the sanitized HTML (#1423). |
| `ClipboardReadAnswered` | `Page`, `long RequestId`, `bool Allowed`, `string Text`, `string Html`, `ClipboardFile[]? Files` | The answer to `ClipboardReadRequested` with the same id: refused (the page's promise rejects NotAllowedError) or the clipboard's content. An unknown id is ignored (#1423). |
| `InlineResourceAnswered` | `Page`, `long RequestId`, `string? MimeType`, `byte[]? Data` | The answer to `InlineResourceRequested` with the same id (#1458): the part's Content-Type and bytes; Data null when the host has none, then the load fails and an image stays empty (no error page). An unknown id is ignored. `WebViewCore.InlineResourceResolver` answers with its `WebViewInlineResource`, without a resolver (or when it fails) with none. |
| `CompositionUpdate` | `Page`, `string Text`, `int SelectionStart`, `int SelectionEnd` | IME composition in progress (#1384): the whole composition text as the IME shows it and its caret or selection inside it (UTF-16 units of `Text`). The first update starts the composition at the focused text field's selection; each replaces the composition in the value, painted underlined with the caret inside. Events: `compositionstart` once, then per update `beforeinput` (not cancelable), `compositionupdate`, `input` (`insertCompositionText`, `isComposing` true). |
| `CompositionCommit` | `Page`, `string Text` | The IME committed `Text` (#1384): it replaces the composition (maxlength applies), the caret goes after it; `beforeinput`, `compositionupdate` (if the text changed), `input`, then `compositionend`. Without a composition: typed text (`insertText`). |
| `CompositionCancel` | `Page` | The IME canceled (Esc, #1384): the field gets back its value and selection from before the composition; `beforeinput`, `compositionupdate` and `input` with empty data, then `compositionend`. |
| `GetPageText` | `Page`, `long RequestId` | Asks for the page as text; the engine answers with `PageText` and the same `RequestId` (#1161). |
| `Find` | `Page`, `string Text`, `bool Forward`, `bool MatchCase`, `bool FindNext` | Find in page (#1297): searches the rendered text of the page and its same-process iframes; `FindNext` moves the active match, wrapping around; the engine answers with `FindResult`. An empty `Text` ends the search. |
| `FillLogin` | `Page`, `string FormId`, `string FrameOrigin`, `string? Username`, `string Password` | Password manager hooks (#1392): fills a login form of `LoginFormsFound` as user input (input and change, `:autofill` until the person edits the field; the password reads empty from scripts until a key press or click). Refused when the frame's origin is no longer `FrameOrigin` or the fields are gone. A form of a cross-site frame (`FormId` `p<frame page>/…`) goes to the frame's renderer. Its printed form leaves the values out. |
| `StopFind` | `Page`, `bool KeepSelection` | Ends find in page and its highlights; with `KeepSelection` the active match becomes the selection (#1297). |
| `GetAccessibilityTree` | `Page`, `long RequestId` | Asks for the accessibility tree; the engine answers with `AccessibilityTree` and the same `RequestId`, and from then on sends `AccessibilityTreeChanged` (#1207). |
| `PerformAccessibilityAction` | `Page`, `int Node`, `AccessibilityAction Action` (Focus, Click, ScrollIntoView) | An action on a node of the tree; unknown ids are ignored; the effects come as the usual messages (#1207). |
| `SelectOptions` | `Page`, `long RequestId`, `int Node`, `OptionChoice[] Choices` (`OptionChoice(string Text)`) | Chooses options of the select node as a user does: each choice is an option's value or else its label; a single select takes one, a multiple select exactly the options chosen. The engine fires `input` and `change` at the select if its selection changed and answers with `OptionsSelected` and the same `RequestId` (#1248). |
| `FilesChosen` | `Page`, `long RequestId`, `ChosenFile[] Paths` (`ChosenFile(string Path, string RelativePath)`) | The answer to `FilePickerRequested`: the local paths of the chosen files, empty to cancel. The engine reads them through its file access (a sandboxed renderer through the network process; `IpcEngineConnection` grants exactly these files first), fills the input and fires `input` and `change`; on cancel it fires `cancel` (#1273). |
| `FrameAck` | `Page`, `long FrameId` | The host is done with the frame's buffer; the engine may reuse it and may send the next frame. |
| `SetUserAgentMasks` | `Page`, `UserAgentMaskSite[] Sites` | The host's complete mask list (scheme-less registrable domains); see 9.71 (#1274). |
| `SetUserAgentMaskTest` | `Page`, `bool Enabled` | The page is the split view's test page: masked for all its requests, no mask events (#1274). |
| `ShowUserAgentMaskWarning` | `Page` | Shows the mask warning page in place for the current document (#1274). |
| `JavaScriptDialogClosed` | `Page`, `long RequestId`, `bool Accepted`, `string? Text` | The answer to `JavaScriptDialogRequested` with the same id: OK or Leave (Accepted), Cancel or Stay; Text is what an accepted prompt returns (null: its default). Delivered to the waiting page past the engine thread's queue; see 9.79 (#1271). |
| `AuthenticationAnswered` | `Page`, `long RequestId`, `bool Cancelled`, `string UserName`, `string Password` | The answer to `AuthenticationRequested` with the same id: the credentials the engine retries with, or Cancelled (the server's 401 page is shown). An unknown id is ignored (#1299). |
| `WebAuthnAnswered` | `Page`, `long RequestId`, `string? Error`, `string ErrorMessage`, `byte[]? CredentialId`, `byte[]? AttestationObject`, `byte[]? AuthenticatorData`, `byte[]? Signature`, `byte[]? UserHandle`, `WebAuthnTransports Transports`, `string? Attachment`, `bool Available`, `bool? ResidentKey` | The answer to `WebAuthnRequested` with the same id: Error null with the made credential (create), the assertion (get) or Available (the availability call); otherwise Error is the DOMException's name (NotAllowedError, InvalidStateError, NotSupportedError, ConstraintError, AbortError). An unknown id is ignored (#1386). |
| `RequestClose` | `Page` | The host wants to close the page: `beforeunload` may ask; the engine answers `CloseAllowed` (then the host sends `ClosePage`) or `CloseCancelled` (#1271). |

### 5.2 Engine to host

| Message | Fields | Meaning |
|---|---|---|
| `PageCreated` | `Page` | The page exists and accepts messages. |
| `NavigationStarted` | `Page`, `NavigationId Navigation`, `string Url` | |
| `NavigationCommitted` | `Page`, `NavigationId Navigation`, `string Url` (after redirects), `int HttpStatus` | The new document replaces the old one. |
| `NavigationFailed` | `Page`, `NavigationId Navigation`, `string Url`, `NavigationError Error` (NameResolution, ConnectionFailed, Timeout, Tls, InvalidUrl, UnsupportedScheme, Cancelled, Other), `string Message` | The engine shows nothing new; the host shows the error. |
| `LoadStateChanged` | `Page`, `NavigationId Navigation`, `LoadState State` (Loading, Interactive, Complete) | Interactive: document parsed and first frame painted; Complete: style sheets and images done. |
| `TitleChanged` | `Page`, `string Title` | |
| `FaviconChanged` | `Page`, `string Url`, `byte[] Png` | #1298: the top-level page's icon (link `rel` with the token `icon` by `sizes`/`type` for 32 px at the device scale, SVG first; else `/favicon.ico` on http(s); `file:`, `data:`, `about:` pages only a `data:` icon of a link), fetched with the page's cookies and proxy, at most 64 px, PNG; again when a script changes a link; none without an icon, the host resets on `NavigationCommitted` |
| `FrameReady` | `Page`, `long FrameId`, `int Width`, `int Height`, `float DeviceScale`, `FrameBufferHandle Buffer` | A new frame; pixels via `IFrameBuffers.GetPixels(Buffer)`. |
| `TextInputCaret` | `Page`, `bool Editable`, `float X`, `float Y`, `float Width`, `float Height` (device px of the view) | The caret of the focused text field after a frame in which it moved (#1384), for the IME's composition and candidate window; `Editable` false (empty rectangle) once no text field has the focus. |
| `PageText` | `Page`, `long RequestId`, `string Title`, `string Url`, `string Text`, `PageTextLink[] Links` | The answer to `GetPageText`, read from the fragments of the last frame: the rendered, visible text in reading order, one paragraph per block container, headings marked `#` to `######` by level, each link marked `[n] ` before its text. `PageTextLink(int Index, string Text, string Href, float X, float Y, float Width, float Height)`: Index from 1, Href resolved against the base URL, bounds in document CSS px (union of the link's fragments). All empty without a document (#1161). |
| `FindResult` | `Page`, `int Matches`, `int ActiveMatchOrdinal`, `bool Final` | The state of find in page (#1297): the count and the active match from 1 (0 without matches); again when a new layout or a new document changes the count. `Final` is always true (the search runs at once). |
| `LoginFormsFound` | `Page`, `string FrameId`, `string FrameOrigin`, `bool IsSecure`, `LoginForm[] Forms` | Password manager hooks (#1392): the login forms of a frame (`FrameId` "0" for the page's document), after load and when such fields are inserted, removed or change type (debounced, only when the list changed; an empty list once when the last one went away). `LoginForm`: `FormId`, `ActionOrigin`, `LoginField? Username`, `LoginField[] Passwords`; `LoginField`: `FieldId`, `Kind` (`Username`, `CurrentPassword`, `NewPassword`), `Autocomplete`, `BoxRect Bounds` (border box in the top-level page's viewport, device px). Never a value. |
| `LoginFieldFocused` | `Page`, `string FormId`, `string FrameOrigin`, `LoginField Field` | A field of a login form got the focus (#1392). |
| `LoginSubmitted` | `Page`, `string FrameOrigin`, `string ActionUrl`, `string? Username`, `string? Password`, `string? NewPassword`, `LoginSubmissionKind Kind`, `bool IsSecure` | The person submitted a login (#1392): a form submission, or the SPA pattern (password field removed or hidden, or pushState/replaceState, within 5 s after a fetch/XHR). Only values the person entered or the host filled, once per entered password. Only to the host; its printed form leaves the values out. |
| `AccessibilityTree` | `Page`, `long RequestId`, `AccessibilityNode[] Nodes` | The answer to `GetAccessibilityTree`: every node in tree order (parent before children), the document node first; empty without a document (#1207). |
| `AccessibilityTreeChanged` | `Page`, `AccessibilityNode[] Changed`, `int[] Removed` | The new and changed nodes and the ids of the removed ones since the last tree or update; at most once per frame, only after the host asked for the tree (#1207). |
| `OptionsSelected` | `Page`, `long RequestId`, `string? Error` | The answer to `SelectOptions`: `Error` is null when the options were chosen, else why nothing changed (no select, disabled select or option, no option for a choice, not exactly one choice for a single select) (#1248). |
| `FilePickerRequested` | `Page`, `long RequestId`, `FileAcceptToken[] Accept` (`FileAcceptToken(string Value)`), `bool Multiple`, `bool Directory` | A file input was activated by the user (click, Enter or Space, its label, or the accessibility Click action): the host shows its file dialog and answers with `FilesChosen` and the same `RequestId`; `WebViewCore` cancels without a handler, the headless render always (#1273). |
| `EngineFault` | `Page`, `string Message` | An unexpected error inside the engine for this page (bug), so the host can show it instead of hanging. |
| `UserAgentMaskRequested` | `Page`, `string Site`, `string OwnUserAgent`, `string MaskUserAgent` | "Continue as Firefox" on the mask warning page; the host answers by adding the site to the list (#1274). |
| `UserAgentMaskActive` | `Page`, `string Site`, `string MaskUserAgent` | A top-level document of a listed site committed; the page's requests are masked (#1274). |
| `UserAgentMaskEnded` | `Page`, `string Site` | The masked page left the site, or the site left the list; requests carry the own identity again (#1274). |
| `JavaScriptDialogRequested` | `Page`, `long RequestId`, `JavaScriptDialogKind Kind` (Alert, Confirm, Prompt, BeforeUnload), `string Message`, `string? DefaultText`, `string Origin` | A script called `alert`, `confirm` or `prompt`, or `beforeunload` asks to stay; the page waits for `JavaScriptDialogClosed` with the same id (#1271, 9.79). |
| `AuthenticationRequested` | `Page`, `long RequestId`, `string Url`, `string Origin`, `string Realm`, `string Scheme` ("Basic" or "Digest"), `bool IsSecure` (https or loopback) | A top-level or frame navigation got a 401 with a Basic or Digest challenge and the engine knows no working credentials: the navigation waits, without blocking the engine thread, for `AuthenticationAnswered` with the same id; wrong credentials ask again, at most three times per navigation. Credentials are kept per origin and realm in memory for the engine's lifetime (`IHttpCredentialStore` of the network contract, `EngineServices.HttpCredentials`; out of process the network process keeps them for all renderers) and sent again to the same space (Basic pre-emptively); subresources, fetch and XHR never ask (#1299). |
| `WebAuthnRequested` | `Page`, `long RequestId`, `WebAuthnOperation Operation` (Create, Get, IsUserVerifyingPlatformAuthenticatorAvailable), `string Origin`, `string RpId`, `byte[] ClientDataHash`, `string RpName`, `byte[]? UserId`, `string UserName`, `string UserDisplayName`, `int[]? Algorithms`, `WebAuthnCredentialDescriptor[]? Credentials` (Id, Transports), `string ResidentKey`, `string UserVerification`, `string? Attachment`, `string Attestation`, `int TimeoutMs`, `bool CredProps`, `byte[]? ClientDataJson` (#1387: the clientDataJSON itself, for webauthn.dll) | A page's `navigator.credentials.create`/`get` with publicKey or `isUserVerifyingPlatformAuthenticatorAvailable()`, checked by the engine (RP ID of the page's origin, client data built and hashed): the host asks its authenticator and answers with `WebAuthnAnswered`; a host without one answers NotAllowedError. One request per page at a time (#1386). |
| `WebAuthnCancelled` | `Page`, `long RequestId` | The page no longer waits for that `WebAuthnRequested` (aborted, timed out, navigated, closed): the host cancels its authenticator's operation and sends no answer (#1386). |
| `ClipboardReadRequested` | `Page`, `long RequestId`, `string Origin` | A page called `navigator.clipboard.readText()` or `read()` with user activation: the host asks the person every time (no stored permission) and answers with `ClipboardReadAnswered`; the promise waits without blocking the engine thread (#1423). |
| `InlineResourceRequested` | `Page`, `long RequestId`, `string Url` | The top-level document of the host's HTML (`LoadHtml`) loads a `cid:` URL (#1458; RFC 2392, an embedded part of a mail) as an image, a style sheet or a font (an img, a CSS `url()`, `@font-face`); every other document, a frame, a script's `fetch`/XHR and a navigation get no part without asking (a frame in the same process may still show a part the host's HTML already loaded: the page's image cache is by URL); the resource loader treats `cid:` as a scheme of its own that never goes to the network, so it is no external content (also for the mail mode). The load waits for `InlineResourceAnswered`; a host that sends `LoadHtml` must answer every request; a host that never does (`render`, the CDP and MCP servers, the test browser) never gets one. The process manager answers a request of a cross-site frame's renderer, and one whose URL is no `cid:` URL, with none itself. |
| `CopyToClipboard` (#1423) | + `string Html` (default empty) | The copied selection as an HTML fragment (empty for a text field), or what a canceled `copy`/`cut` listener set, or a page's `navigator.clipboard.write`; the host writes it as CF_HTML on Windows, text/html elsewhere (`ClipboardHtml`). |
| `WebAuthnFieldFocused` | `Page`, `long RequestId`, `string RpId`, `LoginField Field` | A field with the `autocomplete` token `webauthn` of the document of a waiting conditional `WebAuthnRequested` (`Conditional` true) has the focus: the host offers the RP's passkeys at the field and answers the request with the chosen one's assertion (#1427). |
| `CloseAllowed` | `Page` | The answer to `RequestClose`: the page may be closed (#1271). |
| `CloseCancelled` | `Page` | The answer to `RequestClose`: the person chose to stay (#1271). |
| `PageCrashed` | `Page`, `PageCrashReason Reason` (Exited, Unresponsive, OutOfMemory: the renderer ran out of memory under its memory limit and ended with exit code 251, #1466), `string Message` | The page's renderer process died or missed its heartbeat (then it is ended); only this page is gone, until the host sends `Reload` or `Navigate`, which starts a new renderer for it (#1214, see 9.33). |

```csharp
public readonly record struct FrameBufferHandle(int BufferIndex, int Stride, long ByteLength);   // pixel format is always BGRA8 premultiplied
```

### 5.3 Asynchrony and ordering

- Both directions are queues: `SendAsync` returns once the message is queued, never after the engine processed it. Replies are separate messages, matched by `PageId`, `NavigationId` and `FrameId`.
- Order is preserved per direction. There are no request/response calls and no callbacks across the boundary.
- Back-pressure for frames: the engine sends at most one unacknowledged `FrameReady` per page (M1; two with triple buffering later). If the page changes while a frame is unacknowledged, the engine renders once more after the `FrameAck`, so the host always ends with the latest state and a slow host never builds up a backlog.

### 5.4 How a frame reaches the host

- **In-process now.** The engine owns a small pool of pixel buffers per page (two `byte[]` of `Stride * Height`). It renders into the surface, copies the pixels into a free pool buffer (`IRenderSurface.ReadPixels`), and sends `FrameReady` with the buffer's index. `IFrameBuffers.GetPixels` returns a span over that array. The buffer stays untouched until `FrameAck`. The in-process connection is two `System.Threading.Channels` channels; messages are passed as objects without serializing, which is fine because they are plain data.
- **Over shared memory later.** With a process boundary, the pool becomes one shared memory segment per page (a memory-mapped file: named on Windows, an `memfd`/`/dev/shm` file on Linux) with the same slots. `FrameBufferHandle.BufferIndex` addresses the slot; the host's `IFrameBuffers` maps the segment once and returns spans into it. The messages travel serialized over a pipe. Neither the message records nor the host code change: only the `IEngineConnection` implementation is swapped. Zero-copy (rendering straight into the shared slot) is a later optimisation of the same shape.
- **Serializability is tested** (section 8): a contract test serializes every message type to bytes and back and checks it is equal, and fails for any member type outside the allowed list. Since #1213 it uses the wire format of the process boundary (`IpcSerializer`, see Q10 and 9.21).
- **Built (#1213, stage 1 of the process model):** `ManagedWebEngine.Ipc` and the renderer program; see 9.21 for where it differs from the sketch above.
- **Holes (#1201):** `FrameReady.Holes` lists the places (frame pixels) of protected surfaces that never reach the engine; the host shows the operating system's surface over each. See 9.46.

---

## 6. Project dependency graph

```
ManagedWebEngine.Dom                      (no references)

ManagedWebEngine.Net.Abstractions        → Dom
ManagedWebEngine.Html.Abstractions       → Dom
ManagedWebEngine.Css.Abstractions        → Dom
ManagedWebEngine.Text.Abstractions       → Dom
ManagedWebEngine.Images.Abstractions     → Dom
ManagedWebEngine.Paint.Abstractions      → Dom, Text.Abstractions, Images.Abstractions
ManagedWebEngine.Layout.Abstractions     → Dom, Css.Abstractions, Text.Abstractions, Images.Abstractions, Paint.Abstractions
ManagedWebEngine.Script.Abstractions     → Dom, Paint.Abstractions (the 2D canvas surface, #1200), Gpu.Abstractions (the WebGL context, #1220)
ManagedWebEngine.Gpu.Abstractions        → Images.Abstractions (the drawing buffer's Bitmap; #1220)
ManagedWebEngine.Host.Abstractions       (no references)
ManagedWebEngine.UrlCheck.Abstractions   (no references; the host's URL check, #1194)
ManagedWebEngine.WebApi.Abstractions     (no references; the localStorage backend, one area per origin, #1195)
ManagedWebEngine.Media.Abstractions      (no references; the media backend of the video and audio elements, own types only, #1202)
ManagedWebEngine.Wasm.Abstractions       (no references; the WebAssembly engine: compile, validate, instantiate, own types only, #1250)
ManagedWebEngine.Drm.Abstractions        (no references; the key systems of Encrypted Media Extensions, own types only, #1206)

ManagedWebEngine.Net.HttpClient          → Net.Abstractions, Dom
ManagedWebEngine.Net.Cookies             → Net.Abstractions, Dom

ManagedWebEngine.Net.Cache               → Net.Abstractions, Dom
ManagedWebEngine.Html.AngleSharp         → Html.Abstractions, Dom                         + AngleSharp
ManagedWebEngine.Css.AngleSharp          → Css.Abstractions, Dom                          + AngleSharp, AngleSharp.Css
ManagedWebEngine.Text.HarfBuzz           → Text.Abstractions, Dom                         + HarfBuzzSharp, SkiaSharp (font discovery)
ManagedWebEngine.Text.Unicode            → Text.Abstractions, Dom
ManagedWebEngine.Images.Skia             → Images.Abstractions, Dom                       + SkiaSharp
ManagedWebEngine.Paint.Skia              → Paint.Abstractions, Text.Abstractions, Images.Abstractions, Dom   + SkiaSharp
ManagedWebEngine.Layout                  → Layout.Abstractions, Css.Abstractions, Text.Abstractions, Images.Abstractions, Paint.Abstractions, Dom
ManagedWebEngine.Compositor              → Paint.Abstractions, Images.Abstractions, Dom   (ICompositor; rasterizes through the IPaintBackend it is given, #1201)
ManagedWebEngine.Gpu.WebGl               → Gpu.Abstractions, Images.Abstractions          + Avalonia.Angle.Windows.Natives (ANGLE for Windows; EGL and GLES by own P/Invoke, #1220)
ManagedWebEngine.WebApi.Storage          → WebApi.Abstractions   (the in-memory and the file storage backend, #1195)
ManagedWebEngine.Wasm.Compiler           → Wasm.Abstractions   (decoder, validator, compiler from WebAssembly to IL and its runtime; no package, no native code, #1250)
ManagedWebEngine.Drm.ClearKey            → Drm.Abstractions    (Clear Key: JSON license format, cenc and cbcs decryption on the runtime's AES; no package, #1206)

ManagedWebEngine.Accessibility           → Dom, Css.Abstractions, Layout.Abstractions, Host.Abstractions   (a library of the engine, no contract of its own)

ManagedWebEngine.Security                → Dom, Net.Abstractions   (origin, same-site, referrer policy and CORS logic; a library of the engine, no contract of its own)

ManagedWebEngine.Core                    → Dom, all *.Abstractions above, Host.Abstractions, UrlCheck.Abstractions, WebApi.Abstractions, Accessibility, Security

ManagedWebEngine.Sandbox.Abstractions    (no references; the renderer sandbox's options)
ManagedWebEngine.Sandbox.Linux           → Sandbox.Abstractions (seccomp filter, descriptor passing, the namespace launcher's logic; no package)
ManagedWebEngine.Sandbox.Linux.Launcher  → Sandbox.Linux (the launcher program; started by Ipc next to the renderer)
ManagedWebEngine.Ipc                     → Host.Abstractions, Net.Abstractions, Sandbox.Abstractions, Sandbox.Linux (the process boundary; no package)
ManagedWebEngine.Renderer                → Ipc, Sandbox.Linux, Host.Abstractions, Core, all implementations except Net.* (composition root only)
ManagedWebEngine.Network                 → Ipc, Net.Abstractions, Net.HttpClient, Net.Cookies, Net.Cache (composition root only)

ManagedWebEngine.Host.Headless           → Host.Abstractions, Core, all implementations (composition root only), Ipc, Renderer, Network, Sandbox.Linux.Launcher
ManagedWebEngine.Host.Avalonia           → Host.Abstractions, UrlCheck.Abstractions + Avalonia (the WebView control; no engine; its UrlCheck property hands the host's check to the composition root, #1194)
ManagedWebEngine.Host.DevTools.Core      → Host.Abstractions (the framework-neutral inspector logic; no UI framework, no package)
ManagedWebEngine.Host.Avalonia.DevTools  → Host.Abstractions, Host.DevTools.Core + Avalonia (the DevToolsView inspector control; no engine)
ManagedWebEngine.Host.Demo               → Host.Abstractions, Core, all implementations (composition root only), Ipc, Renderer, Network, Sandbox.Linux.Launcher + Host.Avalonia, Host.Avalonia.DevTools, Avalonia
ManagedWebEngine.Host.Web                → Host.Abstractions, Host.Headless (its composition root, PNG encoder and full-page renderer) + ASP.NET Core shared framework (the test browser)
```

Rules (checked by a test in the foundation that reads the project references, or by review until then):

1. An `*.Abstractions` project references only `Dom` and other `*.Abstractions`; never an implementation, never a NuGet package (except BCL packages).
2. **An implementation references only its own abstraction, `Dom`, and the abstractions of the contracts it consumes.** It never references another implementation and never `Core`. (**Refinement** of the ticket's rule "only their abstraction plus Dom/Core abstractions": there is no `Core.Abstractions`; Core is a consumer. The layout and paint implementations consume other contracts and therefore reference those abstractions.)
3. Third-party packages appear only in implementation projects and hosts.
4. `Core` references abstractions only (and the `Accessibility` and `Security` libraries, which are not swappable and have no contract of their own); which implementation is used is decided by the host through `EngineServices`.
5. Hosts reference `Core` and the implementations only in their composition root (a few lines building `EngineServices`); the rest of the host code uses `Host.Abstractions` only.
6. No cycles. `Dom` and `Host.Abstractions` are the two roots.
7. The one exception to rule 2 (#1217): `Ipc` references `Sandbox.Linux`, because the process boundary starts the renderer in the platform's sandbox. A Windows sandbox joins the same way.

---

## 7. Work packages of the first milestone

Every work package (WP) below is one ticket. Each lists its project(s), what it needs, and what it delivers. "Needs" names only Abstractions, the DOM and the shared test doubles of WP 0, never another WP's implementation code, except the integration step WP 17, where that dependency is the point and is stated.

| WP | Ticket | Projects | Needs | Delivers |
|---|---|---|---|---|
| 0 | **Foundation** | solution, `Directory.Build.props`, all `*.Abstractions` of section 4 (incl. `ComputedStyle.Initial`/`CreateAnonymous`/`InheritFrom`, box and fragment types with their constructors, `FormattingContextSet`), `Host.Abstractions`, `Dom` (complete implementation incl. primitives, thread-safe name table, dirty flags), `BoxModel` in Layout.Abstractions with unit tests, `tests/ManagedWebEngine.Contracts.Tests` (the per-implementation pattern with `LineBreakerContract` and `TextShaperContract`, run against the test doubles; public-surface, message serializability and dependency-rule tests), `tests/ManagedWebEngine.TestDoubles`, `tests/ManagedWebEngine.Dom.Tests`, the dependency-rule test | this document | Everything the other WPs compile and test against. |
| 1 | Net.HttpClient | `Net.HttpClient` + its contract tests | Net.Abstractions | `IHttpTransport` |
| 2 | Html.AngleSharp | `Html.AngleSharp` + contract tests + `tests/ManagedWebEngine.Conformance.Html5Lib` with `report.md` | Html.Abstractions, Dom | `IHtmlParser`, html5lib percentage |
| 3 | Css.AngleSharp | `Css.AngleSharp` + contract tests | Css.Abstractions | `ICssParser` |
| 4 | Css.Cascade | `Css.Cascade` + contract tests | Css.Abstractions, Dom; a test `ICssParser` double returning hand-written `StyleSheet` objects | `IStyleEngine`: matching, cascade, computed values, blockification, presentational hints |
| 5 | Text.HarfBuzz and Text.Unicode | `Text.HarfBuzz`, `Text.Unicode` (UAX #14, Q17) + contract tests (incl. `LineBreakTest.txt`) | Text.Abstractions | `IFontSystem`, `ITextShaper` (HarfBuzz), `ILineBreaker` (Unicode); a constructor option of the font system that turns off system fonts and maps the generic families to given font files (used by the render tests, section 8.3) |
| 6 | Images.Skia | `Images.Skia` + contract tests (PngSuite subset as fixtures) | Images.Abstractions | `IImageDecoder` |
| 7 | Paint.Skia | `Paint.Skia` + contract tests, screenshots of hand-built display lists | Paint.Abstractions; fonts and images through a test `IPaintResources` with a test font file | `IPaintBackend` |
| 8 | Layout: box tree and dispatcher | `Layout` (box tree builder with all box generation of section 4.5.2 incl. resolving images through `IImageLookup` into `ReplacedBox` and `Box.Background`, `ILayoutEngine`, `ILayoutContext` dispatcher over `FormattingContextSet`, layout of atoms: replaced sizing and list markers) | Layout/Css/Text/Images Abstractions, Dom; styled DOMs set up by hand (`ElementStyle` from `ComputedStyle.Initial with { ... }`); stub formatting contexts from the test doubles that return fixed-size fragments | `ILayoutEngine`; box trees and atom fragments checked as values |
| 9 | Layout: block flow | `Layout/Block` | Layout Abstractions; hand-built box trees; child layout through a test `ILayoutContext` (fixed sizes for inline content) | `BlockFormattingContext` |
| 10 | Layout: inline flow | `Layout/Inline` | Layout/Text Abstractions; hand-built box trees, the fixed-advance test shaper and a test line breaker | `InlineFormattingContext` |
| 11 | Layout: flexbox | `Layout/Flex` | Layout Abstractions; hand-built box trees, children through a test `ILayoutContext` returning fixed sizes | `FlexFormattingContext` |
| 12 | Layout: tables | `Layout/Table` | as WP 11; box trees already fixed up (as WP 8 will produce them) | `TableFormattingContext` incl. the table wrapper and captions |
| 13 | Paint phase | `Layout/Paint` | Layout + Paint Abstractions; hand-built fragment trees (incl. `ImageFragment` and `BoxFragment.Background`) | `IPaintPhase` (display lists, compared as values) |
| 14 | Core wiring | `Core` | all Abstractions, Host.Abstractions; every contract replaced by test doubles | event loop, loader, pipeline, image cache (`IImageLookup`, `IPaintResources`), UA sheet, in-process connection |
| 15 | Host.Headless | `Host.Headless` | Host.Abstractions; a scripted fake `IEngineConnection` that delivers synthetic frames | PNG rendering library and CLI; a screenshot of a synthetic frame |
| 16 | Host.Demo | `Host.Demo` | Host.Abstractions; the same fake connection | Avalonia window, address bar, frame display, input forwarding, a window screenshot with a synthetic frame, `CLAUDE.md` entry |
| 17 | **Milestone integration** | composition roots of both hosts (building `EngineServices` incl. the real `FormattingContextSet`), `tests/ManagedWebEngine.Render.Tests` with reference pages | **all of WP 1–16** (explicit) | real pages rendering, render screenshots |

Parallelism:

- WP 0 first, alone.
- After WP 0, **WP 1 to 16 can all run in parallel**. Each one compiles only against the Abstractions and the DOM and tests with the test doubles of WP 0 or hand-built inputs.
- The layout WPs 8 to 13 share the project `ManagedWebEngine.Layout`, each in its own folder. They meet only through Layout.Abstractions: the dispatcher (WP 8) knows the formatting contexts only as `IFormattingContext` entries of `FormattingContextSet`; each context (WP 9 to 12) calls other contexts only through `ILayoutContext.LayoutChild`; no WP references another WP's class. Box generation belongs to WP 8 alone, so the contexts can rely on a complete box tree and their tests build such trees by hand. Whichever layout WP starts first creates the project; later merges only combine project file entries.
- WP 17 last. It is the only place where real implementations meet; problems found there come back to the owning WP as tickets.
- The test doubles live in `tests/ManagedWebEngine.TestDoubles`, created by WP 0, so parallel WPs do not write them twice: a fixed-advance text shaper and font system, a line breaker that breaks at spaces, stub formatting contexts returning fixed-size fragments, a test `ILayoutContext`, a test `IImageLookup`/`IPaintResources`, and a scripted `IEngineConnection`.

---

## 8. Test strategy

All test projects use xUnit v3 and live under `tests/`. `dotnet test` runs everything except the conformance projects.

### 8.1 Contract tests (`tests/ManagedWebEngine.Contracts.Tests`)

One abstract test class per contract, with all tests as `[Fact]`s against an abstract factory; one small derived class per implementation. xUnit runs the inherited facts for every derived class, so every implementation runs the same suite and the report shows results per implementation:

```csharp
public abstract class HtmlParserContract
{
    protected abstract IHtmlParser CreateParser();

    [Fact]
    public void Parses_minimal_document_into_html_head_body() { /* ... */ }

    [Fact]
    public void Utf8_bom_wins_over_transport_encoding() { /* ... */ }
}

public sealed class AngleSharpHtmlParserContract : HtmlParserContract
{
    protected override IHtmlParser CreateParser() => new AngleSharpHtmlParser();
}
```

When `Html.Native` arrives, it adds one derived class and inherits the whole suite. WP 0 wrote the pattern with `LineBreakerContract` and `TextShaperContract`, proven against the test doubles; every other contract's abstract class comes with the first implementation WP of that contract (an abstract class without any implementation never runs, so its tests could not be checked in WP 0). Each implementation WP adds its derived class and extends the abstract tests where it finds gaps. Also in this project: the message serializability test of section 5.4 and the "no third-party type in a public contract signature" test (reflection over the public surface of every `*.Abstractions`, `Dom` and `Host.Abstractions` assembly against an allow-list of namespaces: `System`, `System.Collections.Generic`, `System.Threading`, `System.Threading.Tasks`, `System.IO`, `ManagedWebEngine.*`).

### 8.2 Unit tests per project

`tests/ManagedWebEngine.<Project>.Tests` for internals that are not part of a contract: the DOM's mutation algorithms and dirty flags, AngleSharp-to-DOM conversion, selector matching and cascade details, each formatting context, Core's event loop and loader, the PNG encoder of the headless host (Q14).

### 8.3 Render screenshots (`tests/ManagedWebEngine.Render.Tests`)

- Reference pages as HTML fixtures next to the tests, grouped by feature: `fixtures/block/`, `fixtures/inline/`, `fixtures/flex/`, `fixtures/table/`, `fixtures/text/`, `fixtures/images/`, `fixtures/backgrounds-borders/`, plus one page per milestone demo.
- Each test renders one page through `Host.Headless` at a fixed viewport (800×600, scale 1) with the font system restricted to bundled test fonts (the constructor option of `Text.HarfBuzz` that WP 5 delivers, so results do not depend on the fonts installed on the machine) and writes `<results>/screenshots/<feature>/<page>.png`.
- M1 assertions: the PNG exists, is not blank, and a few probe pixels at known positions have the expected colour. Comparison against committed reference images is a later decision (see Q12); since #1186 (Q12 option b) the autotest compares every rendered reference page with its committed reference `tests/reference-pages/<feature>/<page>.png` with a tolerance (see `CLAUDE.md`).
- Started in WP 17, the first point where a whole page can become pixels.
- How the suite runs: `.huaibridge/autotest.json` calls `tests/run-autotest.sh`, which writes `report.md` into the results folder (see `CLAUDE.md`). One PNG per reference page or state, no near-duplicates; until the first one exists, `report.md` says "No renderer yet, no render screenshots".
- Before that, the WPs that produce pixels on their own write screenshots too: WP 7 (hand-built display lists rendered by `Paint.Skia`, `<results>/screenshots/paint/<case>.png`), WP 15 (a synthetic frame written as PNG) and WP 16 (the demo window with a synthetic frame, through Avalonia's headless test platform; the WP verifies that it works with Avalonia 12).
- The layout WPs (8 to 13) and Core (14) change what a person will see, but cannot produce pixels without the other WPs' implementations; they test box trees, fragments and display lists as values. **This deviates from CLAUDE.md** (#1120: every ticket that changes rendering, layout or paint adds screenshot tests); see Q18 and section 9.2.

### 8.4 html5lib-tests (`tests/ManagedWebEngine.Conformance.Html5Lib`)

- Runs the tree-construction tests (`tree-construction/*.dat`) against every `IHtmlParser`, in both scripting modes where the test file asks for it, including the document-fragment cases. Tokenizer tests are not in M1 (no tokenizer contract, see Q13).
- Output: `report.md` with passed/total and the percentage overall and per `.dat` file, written by the run and committed by the WP at each change, so the number is visible in the repository and its history is the curve over time.
- Not part of the regular `dotnet test` run (CLAUDE.md: conformance suites run in their own tickets).
- How the test data gets into the run is Q11.
- **As built (#1124):** the ticket decided differently from Q11 and 8.4: the `.dat` files are vendored under `tests/data/html5lib-tests/` (with the MIT LICENSE and the upstream commit in its README; upstream moved the tree-construction tests to WPT after that commit), the runner is a console program run by `tests/run-autotest.sh` in every autotest run, and `report.md` of the results folder shows passed/total, the percentage and the change against the committed `baseline.txt`; the per-file table is `html5lib/per-file.md` in the results folder. Tests marked `#script-on` count as skipped; the others run with scripting off only. Since #1400 the `#script-on` tests run with scripting enabled; nothing is skipped.

---

## 9. Open questions and deviations

### 9.1 Open questions for the person

Each question has options, the consequence of each, and a recommendation. The sketches above follow the recommendation.

**Decided (2026-12-01):** every recommendation is accepted: Q1 (a), Q2 (a), Q3 (a), Q4 (a), Q5 (a), Q6 (a), Q7 as recommended (M1 list plus `::before`/`::after` string content and relative positioning), Q8 (b), Q9 (a), Q10 (b), Q11 (a), Q12 (a), Q13 (a), Q14 (a), Q16 (a), Q18 (a). Q15: (a), images under `src/Rendering`. Q17: (b), the UAX #14 line breaker gets its own project `ManagedWebEngine.Text.Unicode`.

**Q1. DOM threading model.**
- (a) Single-threaded per page, ownership transfer allowed before attachment (section 2.7). Fast, no locks; parallel style later works only during the read-only rendering phase.
- (b) Thread-safe DOM with locks. Any thread may read and write, but every node access pays for synchronisation, on the hottest path of the engine.
- (c) Immutable/persistent DOM snapshots for style and layout. Allows rendering in parallel with script, at the cost of copying and a much more complex DOM.
- Recommendation: (a), as every major engine does; it matches the HTML event loop model.

**Q2. How style and layout access the DOM.**
- (a) Direct references to the concrete sealed classes (section 3.1). Fastest; the DOM is not swappable.
- (b) Interfaces over the DOM (`IElement`-style). Allows other DOM implementations, costs an interface call per read.
- (c) Integer handles into node arrays. Prepares a shared-memory DOM, costs a lookup per read and loses type safety.
- Recommendation: (a); the plan makes the DOM the core, not a swappable module.

**Q3. Where computed style is stored.**
- (a) One `object?` slot on `Element`, read through a typed accessor (section 2.5). One load and a type check per read.
- (b) A side table (dictionary from element to style) owned by the style engine. Keeps the DOM free of style concerns, costs a hash lookup per read.
- Recommendation: (a).

**Q4. Where the cascade lives.**
- (a) Its own project `Css.Cascade` implementing `IStyleEngine`; AngleSharp only parses (section 4.3). The cascade is written once and kept when `Css.Native` replaces the parser; adds a project the plan does not list.
- (b) Cascade inside `Css.AngleSharp`. Matches the plan's project list; `Css.Native` must later re-implement or copy the cascade.
- Recommendation: (a).

**Q5. Unit of layout coordinates.**
- (a) `float` CSS px everywhere. Simple and fast; tiny rounding drift on very long pages.
- (b) Fixed point (e.g. 1/64 px in an `int`, as Blink's `LayoutUnit`). Exact sums, no drift; one more own numeric type in every layout signature.
- Recommendation: (a) for M1; the change to (b) is mechanical inside `Layout` as long as the fragment output stays `float`.

**Q6. URL type.**
- (a) Own `Url` class whose M1 implementation wraps `System.Uri` internally. Quick; some WHATWG URL edge cases are wrong until an own parser exists.
- (b) Own `Url` with a full WHATWG URL parser in WP 0. Correct from the start; makes the foundation ticket considerably bigger.
- (c) `System.Uri` directly in the contracts. No own type; non-WHATWG behaviour becomes part of every contract.
- Recommendation: (a); the type is ours, so the parser can be replaced later without touching contracts.

**Q7. CSS and layout scope of M1 beyond the ticket's list (block, inline, flex, tables).** Real static pages often use these:
- (a) Floats and clear. (b) Absolute, fixed and relative positioning. (c) `::before`/`::after` with string content. (d) `calc()` and custom properties (`var()`). (e) Web fonts via `@font-face`.
- Options: keep M1 strictly to the ticket's list (computed style carries `position`/`float` anyway, layout treats them as static/none, the rest is dropped), or add any of (a)–(e) as extra work packages.
- Recommendation: keep M1 to the list, but include (c) and relative positioning, which are small; plan floats and absolute positioning as the first post-M1 layout tickets.

**Q8. Interaction in M1.**
- (a) No interaction: the page renders at the top, input messages are accepted and ignored.
- (b) Viewport scrolling with the wheel (and arrow/page keys) in the demo window. Small effort in Core and the paint phase.
- (c) (b) plus following links on click (hit testing on fragments, navigation, address bar update).
- Recommendation: (b); a demo window that cannot scroll shows only the top of a page.

**Q9. The engine's output edge.**
- (a) Frames of BGRA8 pixels in own buffers (section 5.4); hosts never see Skia. Works across processes; costs one copy per frame in-process.
- (b) The plan's wording literally: the host hands a Skia surface into the engine. No copy in-process, but a SkiaSharp type in the host contract, which cannot cross a process boundary.
- Recommendation: (a); the plan's own rule (message-capable host contracts) requires it.

**Q10. Wire format for the later process boundary.**
- (a) Decide now (System.Text.Json or an own binary format). Fixes it before it is used.
- (b) Decide when the process boundary is built; M1 only proves serializability with a test-local serializer.
- Recommendation: (b).
- **Decided with the boundary (#1213):** System.Text.Json with source generation, no new package: one UTF-8 JSON object per message, the message records serialized as their base type (`HostMessage`, `EngineMessage`) with a `"$type"` property holding the record's name; enums as numbers. The polymorphism is configured in `ManagedWebEngine.Ipc` (a resolver modifier), so Host.Abstractions carries no serializer attribute. On the stream each message is a 4-byte little-endian length followed by the JSON. Frames do not go through JSON: their pixels are in shared memory (9.21).

**Q11. How html5lib-tests data gets into the repository's test run.**
- (a) Git submodule of `html5lib/html5lib-tests` at a pinned commit. Exact version, easy updates; contributors need `git submodule update`.
- (b) Download of a pinned commit archive at test time. No submodule; the conformance run needs network.
- (c) Copy of the files into the repo. Simple, but CLAUDE.md allows only fixtures of the automated tests as test data.
- Recommendation: (a).

**Q12. Render screenshots: compare against references or not.**
- (a) M1 only produces PNGs plus probe-pixel assertions (section 8.3). Cheap; regressions are seen by people, not by tests.
- (b) Commit reference PNGs and compare with a tolerance. Catches regressions automatically; references must be regenerated on every intended change.
- Recommendation: (a) in M1, (b) once layout stabilises.

**Q13. HTML parser scope: streaming and tokenizer contract.**
- (a) Whole-document parsing and no tokenizer contract in M1 (section 4.2). Simple; html5lib tokenizer tests wait.
- (b) Add an incremental parse session (feed bytes as they arrive) now. Faster first paint on slow networks; a bigger contract and a harder adapter on top of AngleSharp.
- (c) Add a tokenizer contract now. html5lib tokenizer tests in M1; a contract only tests use.
- Recommendation: (a).

**Q14. PNG encoding in the headless host.**
- (a) A small own PNG encoder (zlib from the BCL's `ZLibStream`, CRC-32 table). No native dependency in the host, deterministic bytes for screenshot comparison.
- (b) SkiaSharp's encoder (`SKImage.Encode`). No own code; ties the headless host to SkiaSharp even when the paint backend changes.
- Recommendation: (a).

**Q15. Images project.**
- (a) `Images.Abstractions` + `Images.Skia` under `src/Rendering` (section 4.7).
- (b) Under a new `src/Graphics` folder, matching the plan's module name "Graphics".
- (c) Image decoding as part of the paint contract. One project less; ties decoding to the paint backend.
- Recommendation: (a) or (b) equally; (a) keeps everything of the rendering path together.

**Q16. Bidirectional text in M1.**
- (a) LTR layout only; runs can be shaped RTL when `direction: rtl` is set, but no UAX #9 reordering. Hebrew/Arabic paragraphs render with wrong order.
- (b) Add an own UAX #9 implementation (Text) and reordering in inline layout. Correct mixed-direction text; another sizable work package.
- Recommendation: (a) for M1, (b) right after.

**Q17. Where the own UAX #14 line breaker lives.**
- (a) Inside `Text.HarfBuzz` for M1 (section 4.4). No extra project; a future text implementation has to move or copy it.
- (b) In its own project (e.g. `Text.Unicode`) as a separate implementation of `ILineBreaker`. Reusable by any text implementation; one project more than the plan lists.
- Recommendation: (b) if the person agrees to one more project, else (a).

**Q18. Screenshots before the integration step (deviation from CLAUDE.md).** CLAUDE.md (#1120) asks every ticket that changes rendering, layout, paint or a host's window for screenshot tests. Until WP 17 no page can become pixels, because that needs the implementations of all WPs together.
- (a) As in section 8.3: Paint.Skia, Host.Headless and Host.Demo write screenshots of their own output (display lists, synthetic frames); the layout WPs and Core test values only, and the full render screenshots start in WP 17. Keeps all WPs parallel; CLAUDE.md gets an exception for these WPs until WP 17 is merged.
- (b) The layout WPs also write screenshots, by rendering their fragments through the paint phase and Paint.Skia. They then depend on WP 7 and WP 13 code, so they can no longer run in parallel with them.
- (c) Move all screenshot work to WP 17, including Paint.Skia's and the hosts'. Simplest, but the WPs that could show pixels do not.
- Recommendation: (a). Host.Demo's window screenshot needs Avalonia's headless test package (`Avalonia.Headless`, MIT) as a test-only dependency.

### 9.2 Deviations from and refinements of the plan and of CLAUDE.md

| Where | Plan | This document | Why |
|---|---|---|---|
| 1, 2.8 | Dom holds "core types of all contracts" | primitives in namespace `ManagedWebEngine.Primitives` in the Dom assembly | clean DOM namespace |
| 4.1 | Net: HTTP transport and TLS contract | no TLS contract in M1; transport does not follow redirects | nothing can implement TLS yet; Fetch handles redirects |
| 4.3 | `Css.Abstractions`, `Css.AngleSharp`, `Css.Native` | plus `Css.Cascade` (Q4) | cascade must run on our DOM |
| 4.4 | Text.HarfBuzz | uses SkiaSharp for font discovery; own UAX #14 in `Text.Unicode` (Q17) | HarfBuzz has neither |
| 4.5.4 | no project between layout and paint backend | paint phase in `Layout` | painting order is engine logic |
| 4.6, 5 | "Out: pixels onto a Skia surface" | out: BGRA8 frames in own buffers (Q9) | host contract must be message-capable |
| 4.7 | images under "Graphics", no project | `Images.Abstractions`, `Images.Skia` (Q15) | needed for M1 |
| 4.9 | Headless: "no window, CDP only" | M1 Headless renders PNG; CDP later | CDP is out of M1's scope |
| 6 | implementations reference only their abstraction plus Dom/Core abstractions (ticket) | plus the abstractions of contracts they consume; no Core.Abstractions exists | layout and paint consume other contracts |
| 7 | — | `tests/ManagedWebEngine.TestDoubles`, `tests/ManagedWebEngine.Render.Tests` | shared doubles for parallel WPs; render screenshots |
| 4.3.3, 4.5.2 | abstraction projects hold the contract | two small pieces of shared static code live in Abstractions: `ComputedStyle.Initial`/`CreateAnonymous`/`InheritFrom` and `BoxModel` (delivered by WP 0) | the cascade, the box tree builder and the four parallel formatting contexts must compute these identically |
| 7, 8.3 | CLAUDE.md (#1120): every rendering, layout, paint or host window ticket adds screenshot tests | layout WPs 8–13 and Core (WP 14) test values only; full render screenshots start with WP 17 (Q18) | no pixels exist before the implementations meet |

### 9.3 Changes found while implementing the foundation (#1122)

Where implementing showed a sketch above to be wrong or incomplete, the code decides and this list says what changed. The sketches above are updated where the change touches a signature.

| Where | Sketch | Code | Why |
|---|---|---|---|
| 2.2 | `HtmlNames` constants | `HtmlNames` (elements) and `AttributeNames` (attributes) as constants; SVG and MathML names are in the frozen seed set without constants | element and attribute names collide (`style`, `title`, ...) |
| 2.7 | `Document.VerifyAccess()` without an owner | owner = the thread that attaches `MutationListener`; `[Conditional("DEBUG")]` | ownership transfer from the parser's thread needs a point where the engine thread takes over |
| 2.8 | `Url.Query`, `Url.Fragment` | without the leading `?`/`#`; `Port` null for the scheme's default port | the URL standard's query and fragment |
| 4.1 | `HttpResponse : IAsyncDisposable` | disposing the response disposes `Body` | the sketch said so in a comment |
| 4.3.1 | `ComplexSelector.PseudoElement { get; }` | `{ get; init; }`; `Specificity` computed from the compounds (Selectors Level 4, incl. `:is`/`:not`/`:where`/`:nth-child(of S)`) plus the pseudo-element | no simple selector type carries a pseudo-element, so the parser must set it |
| 4.3.1 | `Keyword`, `WideKeyword`, `ListSeparator`, `MediaComparison`, `PropertyId` named only | full enums in the code; `MediaComparison` = Boolean, Equal and the range operators, `(min-width: x)` keeps its name with Equal | the sketch left the members open |
| 4.3.3 | `BorderTopLeftRadius` etc. as `LengthPercentage` "horizontal and vertical" | `CornerRadius(LengthPercentage Horizontal, LengthPercentage Vertical)` per corner | one property must carry both radii |
| 4.3.3 | value types of `LineHeight`, `VerticalAlign`, `BackgroundSize` and the property enums | `LineHeight(Kind, Value)`, `VerticalAlign(Kind, Value)`, `BackgroundSize(Kind, Width, Height)`, enums with the keywords of the specifications; `JustifyContent`, `AlignItems`, `AlignContent` have no `Normal` (it computes to its flex behaviour) | the sketch left them open |
| 4.3.3 | `ComputedStyle` overrides `Equals`/`GetHashCode` for `FontFamily` | the list is held in a private field of a struct that compares by content, so the record's generated equality compares it by content | same effect without a hand-written comparison of 100 properties |
| 4.3.3 | which properties are inherited "is part of the type" | `ComputedStyle.IsInherited(PropertyId)` | the cascade needs it as a call |
| 4.4 | `FontFace` without a constructor | public constructor with metrics in font design units | the font system and test doubles must create faces; no delegate in a contract type |
| 4.5.2 | `TableCellBox`, `TableCaptionBox` "Block or Inline by its children" | constructor flag `childrenAreInline`, like `BlockContainerBox` | the builder decides it once, as for block containers |
| 4.5.2 | box constructors "(node, style, plus its own values)" | boxes that can paint a background take an optional `BackgroundImage? background`; `TableWrapperBox`, `TextBox`, `LineBreakBox`, `ListMarkerBox` take none | `Box.Background` must be settable by the builder |
| 4.6.1 | `LineStyle`, `TileRepeat` named only | `LineStyle` = Solid, Double, Dotted, Dashed, Wavy (text-decoration-style); `TileRepeat` = None, X, Y, Both | the sketch left them open |
| 4.8 | Core skeleton | engine thread with task queue and `SynchronizationContext`, in-process connection over two channels, frame buffer pool, rendering pipeline call order; `CreatePage`/`ClosePage`/`Resize` handled; `Navigate` answers `NavigationFailed` until WP 14 wires loading | WP 14 implements the rest against this skeleton |
| 5.1 | `MouseButton`, `MouseButtons`, `Modifiers` named only | `MouseButton` = None, Left, Middle, Right, Back, Forward; `MouseButtons` and `Modifiers` (Shift, Control, Alt, Meta) as flags | the sketch left them open |
| 7, 8.1 | WP 0 writes the abstract contract test classes of every contract | WP 0 writes the pattern with two contracts (line breaker, shaper) against the test doubles; the other abstract classes come with the first implementation of each contract | tests without an implementation never run and cannot be checked |
| 4.3, 6, 7 | `IStyleEngine` in its own project `Css.Cascade` (Q4 a), WP 3 and WP 4 separate | the style engine `AngleSharpStyleEngine` lives in `Css.AngleSharp` next to the parser; it uses the parser only through `ICssParser` | the person decided on #1125: "do as the ticket says" |
| 4.3.2, 4.8 | UA style sheet owned by Core and passed in as the first sheet | embedded in `Css.AngleSharp`; the style engine always applies it first, `SetStyleSheets` takes the page's sheets (sheets with origin `UserAgent` from callers still cascade as UA) | #1125, as the ticket says; Core (WP 14) passes no UA sheet |
| 4.3.1, Q7 | `calc()` not in M1 | `CssCalc(Terms)` for `calc()` on lengths (sums, products and quotients with numbers); with percentages it is still dropped, the computed style has no type for "percentage plus length" | #1125 lists calc() on lengths; the person decided "do as the ticket says" |
| 4.3.1, 4.3.2, Q7 | `@supports` and `@layer` dropped | `SupportsRule` (condition evaluated by the parser), `LayerBlockRule`, `LayerStatementRule`, `ImportRule.Layered`/`LayerName`; the cascade orders layers between the style attribute and specificity (Cascade 5), reversed for `!important`; Media Queries 4 ranges and features with fixed values: light, no-preference, hover, fine | #1146 |
| 4.3.2 | presentational hints (`bgcolor`, `align`, table `border`/`cellpadding`/`cellspacing`, `<font>`, `width`/`height` attributes) | `hidden` (through the UA sheet), `colspan`/`rowspan` (into `ColumnSpan`/`RowSpan`) and, since #1147, the hints of the Rendering section in `PresentationalHints.cs` (colours with the legacy colour parsing, `align`/`valign`/`nowrap`, table `border`/`cellspacing`/`cellpadding`/`width`/`height`, `<font>`, `hr`, `body`, `img`, list `type`; since #1340 `width`/`height` of `img`, `video`, `input type=image`, `embed` and `object` as dimension properties, with `aspect-ratio: auto w / h` for `img`, `video` and `input type=image` when both are non-zero non-percentage dimensions, and `width`/`height` of an outer `<svg>` as SVG presentation attributes), written as CSS and parsed by `ICssParser`; not mapped since #1340: `width`/`height` of a `picture`'s `source` (the style engine does not know which source the img took); not mapped: `ol reversed`, `li value` (list numbering lacks them), `vlink`/`alink` (`:visited`/`:active` never match), the "align descendants" behaviour of `align=center` (only `text-align`) | #1125 did not list the hints; #1147 added them |
| 4.5.4, 4.6.1 | `DrawImage.Source` in image pixels | for a replaced image the paint phase leaves `Source` empty, and `Paint.Skia` reads an empty `Source` as the whole image (#1127) | `ImageFragment` does not carry the image's natural size |
| 4.5.4 | text decorations from font metrics | the paint phase places underline (0.1 em below the baseline), line-through (0.3 em above) and thickness (1/16 em, at least 1 px) from the font size (#1127) | the paint phase gets nothing but the fragments, so no `FontMetrics` |

### 9.4 Changes found while implementing block and inline layout (#1128)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.5.2 | `LayoutResult.CollapsedMarginBefore`/`After` as `float` | `CollapsedMargins(Positive, Negative)` with `Value` and `With(...)`; they hold the contents' margins without the box's own | one number loses the largest positive and the most negative margin when margins of mixed signs collapse through two or more nested boxes (decided by the person in #1128) |
| 4.5.2 | table fix-up by the box tree builder | built in #1128 as designed: `TableWrapperBox` (captions, then the `TableBox`), anonymous rows and cells, anonymous tables around misparented table parts (inline-level inside an inline box); both the wrapper and the table box carry the table element's style | the table ticket relies on fixed-up box trees (decided by the person in #1128) |


### 9.5 Changes found while wiring the pipeline and the headless host (#1131)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.9, 5.2 | the headless host knows only the viewport | new engine message `DocumentSizeChanged(Page, float Width, float Height)`: the scrollable size in CSS px, sent before the frame that shows it | `--full-page` needs the document height; the host resizes the viewport to it |
| 4.9 | `RenderToPngAsync(url, width, height, scale, outputPath)`, console `--url` | plus `fullPage` and a cancellation token, returns `HeadlessRenderResult` (error, PNG written); console `render <url-or-file> --out ... [--width] [--height] [--scale] [--full-page]` | #1131 defines the command; a failed load still writes the error page |
| 5.2 | `NavigationFailed`: the engine shows nothing new | the engine reports `NavigationFailed` and renders its own error page, with load states and frames as for a document | #1131: the error page is rendered by the engine itself |
| 5.2 | `LoadStateChanged(Complete)` when style sheets and images are done | sent right before the frame that shows the complete state, so a host that waits for Complete always gets one more frame | the headless host takes the first frame after Complete |
| 8.3 | `tests/ManagedWebEngine.Render.Tests` with fixtures next to it, 800×600 | the autotest script renders `tests/reference-pages/<feature>/*.html` through the headless console at 1024×768, full page; the end-to-end pixel checks are in `tests/ManagedWebEngine.Host.Headless.Tests` | #1131 defines the render step and the folders |
| 7 | WP 17 composition root with the real `FormattingContextSet` | flex and table entries use the block context until their tickets are merged | the flex and table contexts run in parallel with #1131 |

### 9.6 Changes found while building the demo window (#1132)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.5.1 | hit testing through `Fragment.Node`, no method | `ILayoutEngine.HitTest(FragmentTree, Point)`: the node of the topmost, deepest fragment under a point in document CSS px (nearest ancestor fragment with a node; clipped content is not hit) | link clicks and the hand cursor need it; decided by the person in #1132 |
| 4.8 | viewport scrolling (Q8 b) | Core scrolls from `WheelInput`, `KeyInput` (arrows, PageUp/PageDown, Home/End) and `ScrollTo`; the paint phase gets the viewport at the scroll position, clamped to the document size; a new document starts at the top | #1132 |
| 4.8, Q8 | links not in M1 (Q8 c) | Core hit-tests `PointerInput`: a hand cursor over `<a href>`/`<area href>`, and a left click (press and release on the same link) reports the href resolved against the base URL; the engine does not navigate itself | #1132; history and address bar stay in the host (decided by the person) |
| 5.1 | — | new host message `ScrollTo(Page, float X, float Y)`: scroll position in CSS px | dragging the host's scrollbar |
| 5.2 | — | new engine messages `ScrollPositionChanged(Page, float X, float Y)` (CSS px, before the frame that shows it), `CursorChanged(Page, CursorKind Cursor)` (Default, Pointer) and `LinkClicked(Page, string Url)` | the host's scrollbar, the hand cursor over links and link navigation by the host |
| 4.9 | Demo: text box and Go button, pixels into a `WriteableBitmap` | address bar (Enter navigates), back, forward, reload, loading indicator, scrollbar; the page view draws the frame's `WriteableBitmap` through Avalonia's Skia renderer at the frame's device scale | #1132 |

### 9.7 Changes found while implementing floats (#1138)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.5.2 | floats postponed (Q7); no float state between formatting contexts | new `ExclusionSpace` (immutable list of `Exclusion(Rect MarginBox, Float Side)` with `Band`, `PlaceFloat` after CSS 2.2 §9.5.1, `ClearanceEdge`, `NextBottomBelow`, `Bottom`, `Translate`) in Layout.Abstractions | the block context, the inline context and the float placement share one model of the floats of a block formatting context |
| 4.5.2 | `ConstraintSpace` without floats | `ConstraintSpace.Exclusions` (init, nullable): the floats of the enclosing block formatting context in the frame of the child's border box; a box that establishes a new block formatting context gets none | a block that does not establish a BFC passes the floats on, so the lines of its descendants get shorter next to floats placed outside them |
| 4.5.2 | `LayoutResult` without floats | `LayoutResult.Exclusions` (nullable): for a box that does not establish a BFC, the floats after it (incoming plus those placed inside it) in the frame of its border box | floats placed in one block shorten the lines of the following blocks; a BFC root contains its floats in its height and reports none |
| 4.5.2 | box generation | a float stays inside inline content (it does not make its siblings block-level, so no anonymous blocks around it), floats between block-level boxes stay direct children of the block container, and a float establishes a BFC | CSS 2.2 §9.2.1.1 and §9.5; Css already blockifies floated elements |
| 4.6 | paint order of M1 without floats | floats are painted in their own step after the block backgrounds and before the inline content, each atomically, without the text decorations of their ancestors (CSS 2.2 Appendix E step 5) | #1138 |

### 9.8 Changes found while implementing absolute and fixed positioning (#1139)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.5.1 | `ILayoutEngine.HitTest(FragmentTree, Point)` (9.6) | plus `HitTest(FragmentTree, Point pointCssPx, Point scrollCssPx)`, a default interface method that falls back to the two-argument form; the own layout finds fixed boxes moved by the scroll position and positioned boxes (CSS 2.2 Appendix E step 8) above in-flow content; Core passes its scroll position | fixed boxes are laid out against the viewport at scroll position 0 and painted moved by the scroll position, so the hit test needs it too |
| 4.5.2 | absolute positioning postponed (Q7) | the flow contexts leave an empty placeholder fragment at an out-of-flow box's static position; after the in-flow layout `Positioned/PositionedLayout` lays the box out against its containing block (§10.3.7, §10.3.8, §10.6.4, §10.6.5) and puts its fragment in the placeholder's place, so it stays a child of its parent's fragment; `FragmentTree.DocumentSize` grows by absolute boxes, not by fixed ones | #1139; no new contract type, the fragment tree keeps its shape |
| 4.6 | paint order for M1 without positioned boxes | absolute and fixed boxes are painted in step 8 like relative ones (z-index: auto, tree order); an absolute box is clipped only by its containing block; a fixed box by none, it is painted in the root's step 8 (or in the nearest opacity group's) at its layout position, which is its place in the viewport at every scroll position; the hit test and the scrollable size follow the same clip rules (an absolute box outside a non-positioned overflow box is hit and counts) | #1139; z-index and stacking contexts come with their own ticket |

### 9.9 Changes for the CSS grid formatting context (#1141)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.5.2 | `FormattingContextSet(Block, Inline, Flex, Table)` | a fifth entry `Grid`; new `FormattingContextKind.Grid` and the box `GridContainerBox` (its children are the grid items, text runs wrapped in anonymous block containers); both composition roots pass the `GridFormattingContext` (`Layout/Grid/`) | grid is not in M1; it plugs in like flex (#1141) |
| 4.3.3 | no grid properties | `ComputedStyle`: `GridTemplateColumns`/`Rows` and `GridAutoColumns`/`Rows` (`GridTrackList` of `GridTrackGroup`s: tracks as `GridTrackSize(Min, Max)` of `GridBreadth`, repeat counts or auto-fill/auto-fit, line names), `GridTemplateAreas` (rows, columns and the named rectangles, null = none), `GridAutoFlow`, `GridRowStart`/`End`, `GridColumnStart`/`End` (`GridLine`: auto, line number and/or name, span), `JustifyItems`, `JustifySelf`; the matching `PropertyId`s; lists compare by content | grid layout needs them; the shorthands grid, grid-template, grid-area, grid-row, grid-column and place-* are expanded by the parser |
| 4.3.1 | specified values without functions | new `CssFlex` (fr), `CssFunction(Name, Arguments)` (minmax(), repeat()) and `CssLineNames` ([a b]); grid line and area names are `CssCustomIdent`; keywords `Grid`, `InlineGrid`, `Dense`, `Span`, `MinContent`, `MaxContent`, `AutoFill`, `AutoFit` | track lists cannot be expressed with the M1 values |
| 4.3.3 | `DisplayInside` Flow, FlowRoot, Flex, Table | plus `Grid` (display: grid, inline-grid); children of a grid container are blockified | CSS Display 3, CSS Grid 1 §6.1 |
| 4.3.3 | justify-content: normal computes to FlexStart | `JustifyContent.Normal` (the initial value) and `JustifyContent.Stretch`; the flex context treats both as flex-start | in a grid, normal stretches the auto tracks, which flex-start must not do |
| 4.5.2 | — | out of scope in #1141: subgrid, masonry, fit-content() track sizes (the declaration is dropped), line names in the grid-template shorthand beyond the simple form; baseline alignment of grid items behaves as start; absolutely positioned children of a grid are laid out at the start of its content box (their static position), not in a grid area | the ticket's scope |

### 9.10 Changes found while implementing custom properties and var() (#1144)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.3.1, Q7 | custom properties and `var()` not in M1; declarations with `var()` are dropped | `DeclarationBlock.CustomProperties` (init, default empty) holds the `--*` declarations as `CustomPropertyDeclaration(Name, Value, Important)`: the name case-sensitive with its dashes, the value as trimmed token text, CSS-wide keywords as text. A longhand whose value has `var()` is kept as `CssUnresolved(Property, Text, BaseUrl)`; for a shorthand with `var()` (`margin: var(--pad) 3px`) every longhand carries the shorthand's name and text | #1144: the cascade must see these declarations; the value can only be parsed once the variables are known |
| 4.3.3 | — | `ComputedStyle.CustomProperties`: an `IReadOnlyDictionary<string, string>` from name to token text with `var()` substituted; inherited (`InheritFrom` copies it), one shared empty map when none is set, compared by content | #1144; a style without custom properties costs nothing extra |
| 4.3.2 | — | the style engine cascades custom properties by name in the same order as the longhands (also `!important`; `initial` removes the property, `inherit` and `unset` keep the inherited value), substitutes `var()` inside them (a cycle makes every property of the cycle invalid) and then into each `CssUnresolved` value, which it parses again through `ICssParser.ParseDeclarations` as the value of its property or shorthand. A value that cannot be substituted or does not parse is invalid at computed-value time and computes as `unset`. Not done: `@property`, `env()`, `attr()`, script access | #1144 |

### 9.11 Changes found while implementing calc() with percentages, min(), max() and clamp() (#1145)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.3.1 | `CssCalc(Terms)` on lengths; calc() with percentages dropped (9.3) | new `CssMath(CalcNode Expression)` for calc(), min(), max(), clamp() with percentages or comparison functions; `CalcNode` = `CalcLength(Value, Unit)`, `CalcPercentage(Value)`, `CalcSum`, `CalcProduct(Value, Factor)`, `CalcMin`, `CalcMax` (clamp(a, b, c) is max(a, min(b, c))); a sum of lengths only stays a `CssCalc`; type errors (a length times a length, a length plus a number) drop the declaration | #1145: the computed style needs "percentage plus length" |
| 4.3.3 | `LengthPercentage(Value, IsPercentage)`, `LengthPercentageAuto(Value, Kind)`, `MaxSize(Value, Kind)` | additive: an optional `Calc` (`CalcNode?`, lengths in px, percentages kept) and `float Resolve(float basis)` on all three; a calc() with percentages is `IsPercentage`/Kind `Percentage` with Value 0 and the expression in `Calc`; em, rem, vw, vh are px at computed-value time, a math value without percentages folds to a plain length, one of only percentages to a plain percentage; properties without negative values clamp at 0 (`max(expr, 0px)`) | #1145; layout resolves every length-percentage through `Resolve` |
| 4.3.3 | font-size, line-height | calc(), min(), max(), clamp() resolve in Css: a percentage of font-size is of the parent's font size, of line-height of the element's font size | #1145 |
| 4.3.1 | background-position | AngleSharp.Css 1.6 drops `background-position` with calc() before the mapper sees it, so it does not reach the computed style; the computed side would take it | a limit of AngleSharp.Css |
| 4.5 | table auto layout | a column width that is a calc() with percentages counts as auto in automatic table layout (fixed layout and the table's own width resolve it) | there is no single percentage to reserve, as in browsers |

### 9.12 Changes found while adding the dynamic pseudo-classes (#1148)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 2.4, 2.6 | no element state | new `ElementState` flags (Hover, Active, Focus, FocusVisible, FocusWithin), `Element.State` and `Element.SetState(ElementState, bool)`; a change sets the new `NodeFlags.StateStyleDirty` on the element and ChildStyleDirty on its ancestors; `ClearStyleFlags` clears it too | the DOM does not know which selectors test a state, so it only flags the element; the style engine decides how far to restyle |
| 4.3.1 | `PseudoClass` with Hover, Active, Focus | new `PseudoClass.FocusVisible` and `PseudoClass.FocusWithin` (before Unknown); the parser maps `:focus-visible` and `:focus-within` | :focus-visible only after keyboard focus, :focus-within on the ancestors of the focused element |
| 4.3.2 | dynamic pseudo-classes never match in M1 | :hover, :active, :focus, :focus-visible and :focus-within match `Element.State`. On StateStyleDirty the engine recomputes the element if a selector tests a state in its subject compound, its subtree if one tests a state left of a child or descendant combinator, its following siblings with their subtrees if one tests it left of a sibling combinator (a state inside :not/:is/:where counts as its compound, deeper inside their argument for all three) | a hover move restyles only the elements that enter or leave the hover chain, not the document |
| 4.8 | — | Core keeps the input state per document: the hover chain (hit node and its ancestor elements) from `PointerInput` Move, cleared on Leave; the active chain while the left button is down; on press the focus moves to the nearest focusable ancestor of the hit node (a/area with href, input except hidden, button, select, textarea when not disabled, any element with a valid tabindex), or away; Tab and Shift+Tab move it in tree order through the focusable elements with no negative tabindex and no display: none, wrapping at the ends, and set FocusVisible; Enter on a focused link reports `LinkClicked` | #1148; the focus ring is the UA rule `:focus-visible { outline: auto }`, added when merging with the outline ticket #1152, no :hover on touch |
| 4.9 | Demo: scroll keys only | the demo's page view also forwards Tab, Shift+Tab and Enter and marks them handled, so Tab moves the page's focus instead of Avalonia's (Tab no longer leaves the page view; the address bar is reached by mouse) | testing focus and Enter on a link in the demo window |
| 2.6, 4.3.2, 4.8 | — | known limits: (1) every change of the hover chain marks the document ChildStyleDirty, so a mouse move across an element boundary runs style, layout and paint and delivers a new frame, even when no selector tests a state and nothing visible changes (the style pass itself recomputes nothing then); (2) the three invalidation flags hold for the whole rule set and all states, so one selector with a state on an ancestor (e.g. `li:hover > ul`) makes every hover change restyle the subtree of the changed element; when the pointer enters the page, html and body join the chain and the whole document is restyled once | first step; finer invalidation (per state, per selector) and skipping layout and paint when no style changed come with later performance work |

### 9.13 Changes found while implementing backgrounds (#1149)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.3.3 | `ComputedStyle.BackgroundImage` (`Url?`, url() only), `BackgroundRepeat`, `BackgroundPositionX`/`Y`, `BackgroundSize` | `ComputedStyle.BackgroundLayers`: `IReadOnlyList<BackgroundLayer>`, top layer first, at least one, compared by content; `BackgroundLayer` holds `Image` (`StyleImage?`: `UrlImage(Url)` or `Gradient`), `Repeat`, `PositionX`/`Y`, `Size`, `Clip`, `Origin` (`BackgroundBox`: BorderBox, PaddingBox, ContentBox, Text) and `Attachment` (Scroll, Fixed); the old single-layer properties are gone | several layers, gradients, background-clip/-origin/-attachment (#1149) |
| 4.3.3 | — | `Gradient(GradientKind Kind, bool Repeating, IReadOnlyList<GradientStop> Stops)`: one record for linear, radial and conic with `Angle` (linear direction, conic "from", 0 when not given), `Corner` (`GradientCorner`: linear "to <corner>", resolved against the box at paint time), `Shape`, `Extent`, `SizeX`/`SizeY`, `CenterX`/`CenterY`; `GradientStop(Color, LengthPercentage? Position, bool IsHint)`; conic positions are percentages of the full turn | the computed gradient, resolved against the box only at paint time |
| 4.3.1 | gradients drop the declaration | specified value `CssGradient` (same shape, lengths as `CssLength`/`CssPercentage`) with `CssGradientStop(CssValue? Color, CssValue? Position)`; the background longhands take comma lists (`CssList` with `ListSeparator.Comma`, one layer is the value itself); new `PropertyId.BackgroundClip`, `BackgroundOrigin`, `BackgroundAttachment` and keywords `PaddingBox`, `Text`, `Local` | gradients and layer lists |
| 4.5.2, 4.5.3 | `Box.Background`, `BoxFragment.Background`: `BackgroundImage?` | `IReadOnlyList<BackgroundImage?>`: one entry per layer of `Style.BackgroundLayers` (null for none, a gradient, or an image loading or broken), empty if no layer has an image; the constructors take `IReadOnlyList<BackgroundImage?>? background` | every url layer is resolved |
| 4.6 | `DrawImageTiled` only | new `DrawGradient(Rect Area, Rect Tile, TileRepeat Repeat, GradientPaint Gradient)`; `GradientPaint(GradientPaintKind Kind, IReadOnlyList<GradientColorStop> Stops, bool Repeating)` with `Start`, `End`, `Radii`, `From`, `To` relative to the tile, offsets 0..1 after the colour stop fixup and hints; colours interpolate in sRGB with premultiplied alpha | a gradient display item with own types; the backend needs no CSS |
| 4.6 | — | a plain conic `GradientPaint` spans the whole turn from the gradient's angle (`To` = `From` + 360), so the part before the first stop keeps the first colour; a repeating one spans its first to last stop | |
| 4.6 | — | new `PushGlyphClip(IReadOnlyList<DrawGlyphs> Runs)`, ended by `PopClip`: clips to the glyph outlines | background-clip: text |
| 4.7 | the paint phase paints one image or colour | the colour, clipped like the bottom layer, then one draw per layer from the bottom (last) to the top (first), each clipped to its `Clip` box (rounded with the border radii reduced by border and padding) and positioned in its `Origin` box; fixed layers are positioned in the viewport; gradients without a size fill the positioning area | CSS Backgrounds 3, §3 |
| 4.8 | Core loads `background-image` | Core loads the url of every layer | several layers |

`background` and `background-image` are not expanded by AngleSharp.Css: `AngleSharpCssParser` gives AngleSharp a declaration factory (`BackgroundDeclarationFactory`) that takes both as written, because AngleSharp's expansion loses what the model needs (corner directions become angles, one box keyword sets only the origin, one position is shared by all layers, currentcolor in gradients and `text` drop the declaration). The own code expands the shorthand (CSS Backgrounds 3, §3.10: every longhand of every layer set, omitted ones to their initial values, the colour only on the final layer) and parses gradients from the specified text; colour tokens are parsed by AngleSharp as for `color`. Remaining limits: a length offset from the right or bottom edge (`right 10px`) cannot be one `LengthPercentage` and falls back to the edge (percentage offsets work: `right 10%` is 90%); `background-attachment: local` is treated as scroll (no scroll containers in M1).

### 9.14 Changes found while adding 2D transforms (#1151)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.3.1 | `CssValue` without angles and functions | new `CssAngle(Value, AngleUnit)` (`AngleUnit` = Deg, Rad, Grad, Turn) and `CssFunction(Name, Arguments)`; `transform` is `none`, one `CssFunction` or a space-separated `CssList` of them (names in lower case, e.g. `translatex`); unknown functions (the 3D ones) and wrong arguments drop the declaration | the transform function list needs a specified value |
| 4.3.1 | `PropertyId` | plus `Transform`, `TransformOrigin`, `Translate`, `Rotate`, `Scale` (appended) | #1151 |
| 4.3.3 | `ComputedStyle` without transforms | `Transform` (list of `TransformFunction`: `TranslateTransform(LengthPercentage X, Y)`, `ScaleTransform`, `RotateTransform(Degrees)`, `SkewTransform(XDegrees, YDegrees)`, `MatrixTransform(A..F)`; empty = none, compared by content like `FontFamily`), `TransformOriginX`/`Y` (initial 50% 50%), the individual properties `Translate`, `Rotate`, `Scale` (null = none, 2D only) and `HasTransform`; none of them inherited | translate percentages refer to the border box, so they stay unresolved until paint and hit testing |
| 4.6.1 | display items without transforms | `PushTransform(Matrix2D)` / `PopTransform`; `Matrix2D(A, B, C, D, E, F)` in CSS `matrix()` order with `Identity`, `Translation`, `Then`, `Map` and `TryInvert`; the paint phase composes the matrix with transform-origin in viewport coordinates, the backend concatenates it onto the canvas | the backend must not know CSS; one matrix type for paint and hit testing |
| 4.5.4 | painting order (Appendix E) for relative positioning and opacity | a transformed box (not a non-atomic inline box) is painted atomically in step 4 like a relatively positioned box, wrapped in its transform; translate, rotate, scale, then transform, around transform-origin | a transform creates a stacking context (a trigger in `StackingContexts`, merged with #1140) and is the containing block of its absolute and fixed descendants (merged with #1139) |
| 4.5.1 | `HitTest` on untransformed boxes | the point is mapped through the inverse transform of each transformed box (a non-invertible transform is never hit); the scrollable size grows to the transformed bounds of boxes and their descendants; layout itself is unchanged | clicks land where the element is painted (#1151) |
| 4.3.1 | — | AngleSharp.Css rejects percentages inside `scale()`/`scaleX()`/`scaleY()`, so they drop the declaration; the individual property `scale` accepts them. 3D transforms, perspective, transitions, animations and `will-change` are out of scope | #1151 |

### 9.15 Outline and the cursor property (#1152)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.3 | — | `ComputedStyle` gains `OutlineWidth` (0 for none), `OutlineStyle` (border styles without hidden, plus `Auto`), `OutlineColor` (initial currentcolor; `invert` computes to currentcolor), `OutlineOffset` and the inherited `Cursor` (CSS UI 4 keywords; url() cursors keep only their fallback keyword) | #1152 |
| 4.6 | — | the paint phase draws outlines as `DrawBorder` items at the end of their stacking context (Appendix E step 10; only the root and opacity below 1 form one, so the outlines of inline-blocks and relatively positioned boxes go to the enclosing one): the border box grown by offset plus width, rounded corners grown by the same amount, inside the overflow clips of the box; `auto` is a 2 px solid focus ring | #1152; no new display item |
| 5.2 | `CursorChanged` with Default, Pointer | `CursorKind` holds every CSS cursor keyword except auto (Default and Pointer keep 0 and 1); Core sends the computed cursor of the element under the pointer, and resolves auto to Pointer inside `<a href>`/`<area href>`, Text over text, otherwise Default | #1152 |
| 4.3.2 | — | the user-agent sheet sets `a[href], area[href] { cursor: pointer }` (as Chromium's `a:-webkit-any-link`), so links show the hand also inside an element with a declared cursor | #1152 review |

### 9.16 Cookie jar behind an own contract (#1157)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.1 | the transport does not store cookies; no cookie contract | new contract `ICookieStore` (`GetCookies(url, context)`, `SetCookies(url, responseHeaders, context)`, `Clear()`) with `Cookie`, `CookieContext` and `CookieSameSite` in `Net.Abstractions`; synchronous and thread-safe, because every request asks it and all pages share it | hosts supply their own store (Vandle persists cookies); #1157 |
| 4.1, 6 | — | new implementation `ManagedWebEngine.Net.Cookies` (→ Net.Abstractions, Dom): `InMemoryCookieStore`, RFC 6265bis parsing (Expires, Max-Age wins, Domain, Path, Secure, HttpOnly, SameSite with Lax by default, `__Secure-`/`__Host-` prefixes), domain and path matching, Cookie header order (longer paths, then older), Expires/Max-Age capped at 400 days, at most 50 cookies per registrable domain and 3000 in total (least recently used go first) | #1157 |
| 4.1 | — | SameSite is schemeful (same scheme and registrable domain). A top-level navigation sends Lax and None cookies, Strict only when it is same-site with its initiator; a navigation started by the host or the user counts as same-site. A cross-site subresource sends only None cookies (which must be Secure) and cannot set Lax or Strict ones | #1157 |
| 4.1 | — | public suffixes: a short built-in list of common suffixes (country second levels such as `co.uk`, common hosting suffixes such as `github.io`) plus every top-level label, instead of the full Public Suffix List (MPL-2.0 data, out of scope). A domain cookie on a suffix missing from the list (e.g. `Domain=blogspot.de`) is accepted where a browser would reject it | #1157, open point |
| 4.8 | resource loader without cookies | `EngineServices.Cookies`; the loader adds the `Cookie` header and stores `Set-Cookie` on every hop of a redirect chain; documents load as `CookieContext.Navigation`, style sheets, imports and images as `CookieContext.Subresource(document URL)`; `file:`, `data:` and `about:` never touch the store. Both composition roots use `InMemoryCookieStore` | #1157 |

### 9.17 In-memory HTTP cache (#1158)

New contract `IHttpCache` in `Net.Abstractions`, implemented by the new project `ManagedWebEngine.Net.Cache` (`MemoryHttpCache`); contract tests in `tests/ManagedWebEngine.Contracts.Tests/Net/HttpCacheContract.cs`.

```csharp
namespace ManagedWebEngine.Net;

public interface IHttpCache                                   // a private cache, RFC 9111 subset; thread-safe
{
    CachedResponse? Lookup(HttpRequest request);              // fresh or stale; null on a miss, a Vary mismatch or request no-store
    bool Store(HttpRequest request, HttpResponse response, byte[] body);   // false (and the URL's old entry dropped) if not storable
    void AddConditionalHeaders(CachedResponse stored, HeaderList requestHeaders);   // If-None-Match from ETag, If-Modified-Since from Last-Modified
    CachedResponse Freshen(HttpRequest request, CachedResponse stored, HttpResponse notModified);   // a 304: its headers replace the stored ones
}

public sealed record CachedResponse(Url Url, int Status, string StatusText, HeaderList Headers, byte[] Body)
{
    public bool IsFresh { get; init; }                        // for the request it was looked up for
}
```

- **Stored:** only GET, only the statuses 200, 203, 204, 300, 301, 404 and 410 (redirects are cached per hop, Core's loader follows them); not with `no-store` in the request or the response, not with `Vary: *`. A response with neither explicit freshness (`max-age`, `Expires`) nor a validator (`ETag`, `Last-Modified`) is not stored either, since it could never be used. One response per URL (without fragment); a newer response replaces it.
- **Freshness:** `max-age`, else `Expires` minus `Date` (an invalid `Expires` is expired), else 10 % of `Date` minus `Last-Modified`; `s-maxage` is ignored and `private` is stored (private cache). Age = max(now − `Date`, `Age`) at arrival plus the time since; the response delay counts as zero. Response `no-cache` is always stale. Request directives: `no-cache` and `max-age=0` make it stale, `max-age=N` when older than N seconds, `no-store` bypasses the cache.
- **Vary:** the stored request's values of the named headers must equal the new request's (headers the engine does not send count as absent).
- **Size:** `MemoryHttpCache(long maxBytes = 50 MB, TimeProvider? clock = null)`; an entry counts its body plus its header text; least recently used entries (lookups count as use) go first, an entry larger than the limit is not stored.
- **Core:** `EngineServices.HttpCache` (optional; without it every request goes to the network) is shared by all pages of an engine. The resource loader asks the cache for every hop: a fresh response is used as is; for a stale one it adds the validators, and a 304 becomes the cached body with the updated headers; any other response is stored. `Reload` sends `Cache-Control: max-age=0` on every load of that navigation (document, style sheets, images), so everything is revalidated. Both composition roots use `MemoryHttpCache` with the default limit (the demo since #1431 `FileHttpCache`, section 9.111).
- Not included: disk cache (since #1431 `FileHttpCache`, section 9.111), service workers, stale-while-revalidate, range requests, invalidation by unsafe methods.

### 9.18 Changes for the proxy per page (#1159)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 5.1 | `CreatePage(Page, Width, Height, DeviceScale)` | optional last field `ProxySettings? Proxy = null`; new host message `SetProxy(Page, ProxySettings? Proxy)`, applied from the page's next navigation (a running navigation keeps its proxy) | a proxy per page for Vandle's routing per connection; changing a running navigation's proxy is out of scope |
| 5 | — | new plain record struct `ProxySettings(ProxyScheme Scheme, string Host, int Port, string? User = null, string? Password = null, string? Bypass = null)` (its text, and so that of `CreatePage` and `SetProxy`, masks the password as `***`) and enum `ProxyScheme { Http, Https, Socks5 }`; `Bypass` is one string, patterns separated by commas or semicolons | messages stay plain values with value equality (an array field would compare by reference); the serializability contract test now allows nullable values of allowed types |
| 4.1 | `ProxyRoute? Proxy` on `HttpRequest` | `ProxyRoute(ProxyProtocol Scheme, string Host, int Port)` with `User`, `Password`, `Bypass` (list of patterns); Core splits the message's bypass string at commas and semicolons | the contract type of the request |
| 4.1 | one `HttpClient` over one `SocketsHttpHandler` | plus one pooled client and handler per distinct proxy setting (`IWebProxy` with `NetworkCredential`, bypass by host pattern and loopback); the direct handler uses no system or environment proxy (`UseProxy = false`); `HttpRequestError.ProxyTunnelError` maps to `ConnectionRefused` (so Core reports `ConnectionFailed`). The clients per proxy setting stay until the transport is disposed (their idle connections close after the handler's one-minute idle timeout); a disposed transport throws `ObjectDisposedException` | requests of a page without a proxy connect directly; a failing proxy is a failed connection |
| 8.1 | — | `HttpTransportContract` checks the proxy for every transport: a request with a `ProxyRoute` reaches the target only through the proxy (absolute form), a request without one connects directly, loopback and bypass-list hosts connect directly, HTTP proxy authentication, an unreachable HTTP or SOCKS5 proxy is `ConnectionRefused`. `ProxyRoute`'s text masks the password | the contract change of `HttpRequest` |
| 4.8 | — | the page keeps its proxy; the resource loader sends it with every http and https request of the navigation (document, redirects, style sheets, imports, images) | every request of a page, subresources included, goes through its proxy |

### 9.19 Changes found while adding the CDP server (#1160)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 5.1, 5.2 | — | new host message `SerializeDocument(Page, long RequestId)` and engine message `DocumentSerialized(Page, long RequestId, string Html)`: the shown document (doctype and root element) serialized by Core's HTML serializer, empty before the first document | `DOM.getOuterHTML` of the CDP server |
| 9.2 | CDP postponed | `src/Tooling/ManagedWebEngine.Cdp` (references only Host.Abstractions; Kestrel from the ASP.NET Core shared framework) and the headless console command `serve --cdp-port` | #1160, first step towards Playwright and agent control |

### 9.20 Changes found while laying the JavaScript foundation (#1164)

| Section | Was | Now | Why |
|---|---|---|---|
| 6 | no Script area | `ManagedWebEngine.Script.Abstractions` → Dom; `ManagedWebEngine.Script.Jint` → Script.Abstractions, Dom + Jint; Core → Script.Abstractions; hosts name `JintScriptEngine` in their composition roots | the page's classic scripts run behind an own contract (no Jint type in it) |
| 4.8 | no scripts | `EngineServices.Script` (optional; without it scripts do not run) and `EngineServices.ScriptLimits`; Core collects the scripts after the whole-document parse (Q13), fetches external ones, runs classic scripts in document order, then `defer`, `async` on arrival; owns the timers and the microtask queue (a checkpoint after every script and timer callback); Interactive waits for the blocking and deferred scripts, Complete also for the async ones | ticket #1164 |
| 4.8 | — | promise reactions run in Jint's own job queue at the end of each script or callback, `queueMicrotask` callbacks in Core's checkpoint right after it; the two queues are not interleaved | Jint keeps its promise jobs internal; exact interleaving comes with the own engine |
| 5.2 | — | new engine message `ConsoleMessage(Page, ConsoleLevel Level, string Text, string Source, int Line)` (Log, Info, Warn, Error, Debug) | console output of the page and uncaught script errors reach the host |

### 9.21 DOM bindings on Jint (#1170)

| Section | Was | Now | Why |
|---|---|---|---|
| 3.3 | `ManagedWebEngine.Bindings` planned as its own project | the bindings live in `Script.Jint/Bindings/` (hand-written, one partial file per interface group); no new project, no project reference changes (Script.Jint already references Dom, 9.20), so the dependency graph (section 6) stays as it is | Jint wrappers are Jint types; the IL engine will bring its own generated bindings |
| 2.1, 3.3 | no wrapper slot | `Node.ScriptWrapper` (`object?`): the bindings store the node's wrapper there once, so the same node is always the same JS object (`===`); the DOM never looks into it | identity, as designed in 3.3 |
| 4.8 | the realm knew only the document URL | `ScriptRealmOptions.Document` (`Document?`, init): Core hands the page's document to the realm when it creates it; the realm then defines `document` and the interfaces. Null: a realm without DOM. Chosen over `IScriptRealm.BindDocument` because a realm belongs to exactly one document for its whole life | ticket #1170 |
| 4.8 | — | `IScriptHost.MatchesSelector(Element, string)`, `QuerySelector(Node, string)`, `QuerySelectorAll(Node, string)`: the selector operations Script.Jint cannot reach under the dependency rules. Core implements them with `ICssParser.ParseSelector` and `IStyleEngine.Matches` (last parsed selector text cached); a selector that does not parse is reported by throwing `DomException("SyntaxError")`, which the binding turns into a JS `DOMException` | no copy of the matcher in Script.Jint |
| 4.3.2 | matching only inside the cascade | `IStyleEngine.Matches(SelectorList, Element)`; `AngleSharpStyleEngine` answers it with its `SelectorMatcher` | a small new interface was not needed: the style engine owns the matcher already |
| 2.1 | no cloning, `Document.Title` read-only | `Node.CloneNode(bool deep)` (the standard's "clone a node", template contents included) and a `Document.Title` setter (HTML standard, non-SVG document element) | `cloneNode` and the `document.title` setter |
| 3.3 | — | wrappers are `ObjectInstance` subclasses: `NodeWrapper` for all nodes (prototype per interface), and `NodeListWrapper` (live childNodes, static querySelectorAll), `HtmlCollectionWrapper` (live, recomputed on every access), `NamedNodeMapWrapper`, `AttrWrapper`, `DomTokenListWrapper`. As the DOM has one element class, the wrapper picks the HTML interface prototype by local name (HTMLDivElement, HTMLAnchorElement, HTMLImageElement, HTMLInputElement, ...); an HTML element without an own interface in the table gets HTMLElement (no HTMLUnknownElement yet), non-HTML elements get Element. Interface objects throw "Illegal constructor", so `instanceof` works | ticket #1170 |
| 3.3 | — | the interface attributes reflect content attributes (title, lang, dir, hidden, href and src resolved against the document URL, alt, name, type, rel, target, width/height, disabled, and value/checked until the form state of the epic Interaktion exists). `Attr` is not a `Node` (the DOM keeps attributes as values); its object stays the same per element, namespace and local name | ticket #1170 |
| 3.3 | — | `DOMException` is a JS class (`extends Error`, with `name`, `code` and the legacy constants); every `DomException` of the DOM or the script host becomes one with the same name. EventTarget, events, innerHTML, `element.style` and MutationObserver come with their own tickets (#1171, #1172, #1176) | ticket #1170 |
| 4.8 | — | re-rendering after DOM changes needs no new trigger: the DOM's dirty flags plus the engine thread's render after every task show a change from a script, a microtask or a timer in the next frame (test: `ScriptDomFrameTests` on `tests/reference-pages/script-dom/re-render.html`) | verified, not changed |

### 9.22 Changes found while adding ES modules (#1175)

| Section | Was | Now | Why |
|---|---|---|---|
| 4.x Script | classic scripts only | `IScriptRealm.EvaluateModule(ScriptSource, bool inline = false)`: a module script whose text the host has (external: its URL is its key in the realm's module map; inline: never in the map, imports resolve against the document's URL); `IScriptHost.ResolveModule(specifier, referrerUrl)` (null if it names nothing) and `IScriptHost.LoadModule(url)` (the module's `ScriptSource`, null if it failed to load or did not arrive within the time left of the script time limit); `ScriptSource` gets `string? BaseUrl = null`, the URL a module's relative imports resolve against (the response URL after a redirect; `Url` stays the requested URL, the module map key) | `type=module`, `import`, `export`, dynamic `import()`; Core fetches so the page's proxy, cookies and cache apply, and owns the import map |
| 4.8 | `type=module` skipped with a warning | Core's `ImportMap` (imports and scopes of the document's inline import maps); module scripts deferred unless `async`, in one list with the classic `defer` scripts in document order; `LoadModule` fetches on the thread pool while the engine thread waits, at most the time left of `ScriptLimits.Timeout` of the running script or callback (Jint's loader is synchronous, and the engine thread is shared by every page) | the HTML standard's order of module and classic deferred scripts; no JavaScript parsing in Core to prefetch a graph |

### 9.22a HTML as a string and inline styles from script (#1171)

| Section | Was | Now | Why |
|---|---|---|---|
| 4.8 | — | `IScriptHost.ParseFragment(string markup, Element context)` (a detached `DocumentFragment` of the context's node document; Core calls `IHtmlParser.ParseFragment` with scripting off, as for the document's own parse), `IScriptHost.SerializeNode(Node, bool includeNode)` (Core's `HtmlSerializer`: children only or the node with them) and `IScriptHost.ParseStyleDeclarations(string)` returning `StyleDeclaration(Property, Value, Important)` records: Core splits the block at the top-level semicolons and keeps a declaration when `ICssParser.ParseDeclarations`, the cascade's style attribute parse, keeps it; the last declaration of a name wins | innerHTML, outerHTML, insertAdjacentHTML and `element.style` without a parser or serializer in Script.Jint (dependency rules, section 6) |
| 3.3 | — | `CSSStyleDeclaration` keeps no state of its own: every read parses the `style` attribute, every change writes the serialized block back (`name: value;` joined by spaces), so the style is marked dirty through the attribute path. A property set again moves to the end (so it wins over a shorthand set earlier); values are kept as written (no CSSOM value normalization, shorthands are not expanded into longhands). A camelCase or dashed property key counts as a CSS property when the parser keeps it with `inherit`; other keys stay ordinary properties. `DOMStringMap` maps to the `data-*` attributes. Scripts inserted with innerHTML and its relatives never run: Core runs only the scripts it collects after the document's parse | ticket #1171 |

### 9.23 Form control state and text editing (#1179)

| Section | Was | Now | Why |
|---|---|---|---|
| 2.5 | form controls render from their attributes only (#1155) | a typed slot `Element.FormState` (`FormControlState`, in Dom next to the style slot) created by Core on first use (`GetOrCreateFormState`, from the value attribute with line breaks stripped or a textarea's text with CR LF as LF): the current (dirty) value, the selection start, end and direction (caret and anchor), the caret's blink phase, the used horizontal scroll of a single-line field (`ScrollLeft`, written by layout, marks nothing dirty), and `Checked`/`Selected` for #1180. Every other change marks the document's layout dirty. Without a state layout shows the attributes as before | layout and paint must read the value without referencing Core; a typed class instead of an `object?` slot because Dom owns the type |
| 4.8 | `TextInput` accepted and ignored; arrows always scroll | Core handles `TextInput` and the new host message `PasteText(Page, string Text)` (the host reads its clipboard on Ctrl+V; the Avalonia web view does) in the focused text control: input of type text, search, email, url, tel, password, number (as text) or a missing/unknown type, and textarea. While one has the focus, `KeyInput` edits it: arrows, Home/End (in a textarea by line, Ctrl for the whole value), Ctrl+arrows by word, Shift extends the selection, Backspace/Delete (Ctrl: by word), Ctrl+A/C/X inside the field (a password is never copied), Enter inserts a line feed in a textarea; viewport scrolling keys apply only without a focused field. maxlength cuts inserted text, readonly blocks edits (not caret moves), disabled is not focusable. A left press in a field puts the caret at the pressed character (Shift extends) | #1179 |
| 4.8 | tab order in tree order; pointer focus never focus-visible | sequential focus order: positive tabindex first (ascending, ties in tree order), then 0 and none in tree order; pointer focus on a text control is focus-visible (it takes keyboard input), so the UA sheet's `:focus-visible { outline: auto }` ring shows; `autofocus` focuses the first rendered focusable element with it when the document is shown | HTML 6.6.3 and 6.6.5; CSS Selectors 4 focus-visible heuristics |
| 4.8 | — | `EngineServices.CaretBlinkInterval` (default 530 ms; null keeps the caret on): the caret blinks by toggling the state, so each toggle brings a frame through the normal rendering update. The headless host sets null, so its screenshots never depend on timing | caret blinking by scheduled frames, deterministic screenshots |
| 7 (layout) | — | the text field shows the state's value (bullets for a password) or the placeholder when empty; a value wider than a field with a known content width is clipped (`overflow: clip`) and shifted by an anonymous block with a negative left margin so the caret stays visible. `overflow: clip` no longer drops an inline-block's line baseline (only scroll containers do, CSS Overflow 3) | horizontal scrolling of a long value |
| 7 (paint) | — | the focused field's selection is painted like the page selection (Highlight #0078D7, HighlightText glyphs), its caret (1 px, the field's colour) on top of the glyphs; the generated text's source offsets index the value | the caret and the selection inside a field |
| — | — | not yet: input/change events and preventDefault of keydown/beforeinput (#1172 not merged; the hook is `Page.Edited` in `Page.Forms.cs`), `value`/`selectionStart`/`selectionEnd` bindings (#1170), drag selection and double-click inside a field, IME composition display, undo/redo | out of scope or waiting for the JavaScript tickets |

### 9.24 Changes for inner scroll containers (#1181)

| Section | Was | Now | Why |
|---|---|---|---|
| 4.5.1 | fragments rebuilt on every layout, overflow other than visible only clips | `BoxFragment.IsScrollContainer`, `ScrollableOverflow`, `VerticalScrollbarWidth`, `HorizontalScrollbarHeight`, `Scrollport` and `MaxScrollOffset`; the static `Scrollbars` gives the bar geometry (10 px thick) to the paint phase and to Core | overflow auto, scroll and hidden scroll; the bars take their room from the content (vertical: the width; horizontal: added below the content when the height follows it, else taken from the content height); the scrollable overflow adds the end padding after the in-flow content (a relatively positioned child at its place before the offset) and counts absolute boxes only when the scroll container contains them |
| 4.5.1 / 4.6 | `HitTest(FragmentTree, Point, Point)`, `BuildDisplayList(FragmentTree, in Rect, TextRange?)` | plus overloads with `IReadOnlyDictionary<Node, Point>? scrollOffsets`, default interface methods that ignore the offsets; the own layout moves a container's content by its offset inside its clip and draws the bars right after its background and border | the offsets live in Core per element (fragments are rebuilt), so they are passed in like the viewport scroll position |
| 4.8 | only the viewport scrolls | Core keeps the offsets per element, clamps them after every layout and drops those of elements that are no scroll container any more; the wheel scrolls the innermost container under the pointer that can still move that way, else the next one out, else the viewport; keys (arrows, PageUp/PageDown, Home/End, Space/Shift+Space) the focused or last clicked container, else the viewport; a press on a bar drags its thumb or pages | ticket #1181 |

### 9.25 Transitions and animations (#1184)

| Section | Was | Now | Why |
|---|---|---|---|
| 4.3.1, Q7 | `@keyframes` not in M1, the parser drops it | `KeyframesRule(Name, Keyframes)` and `Keyframe(Offsets, Declarations)`: the name as written (case-sensitive; `none` and an empty name drop the rule), each block's selectors as offsets from 0 to 1 (`from` 0, `to` 1, percentages /100; a block with another selector is dropped), its declarations without `!important` and without the transition and animation longhands, except `animation-timing-function` (CSS Animations 1, §3) | Q7 lifted for keyframes: the animations of #1184 need them |
| 4.3.1 | — | new specified values `CssTime(Milliseconds)`, `CssEasing(EasingFunction)`, `CssIdent(Value)` and the keywords `Infinite`, `Reverse`, `Alternate`, `AlternateReverse`, `Forwards`, `Backwards`, `Running`, `Paused`; `EasingFunction` (`LinearEasing`, `CubicBezierEasing(X1, Y1, X2, Y2)`, `StepsEasing(Steps, StepPosition)`; ease, ease-in, ease-out, ease-in-out, step-start and step-end resolved by the parser) | the values of the new properties |
| 4.3.1, 4.3.3 | — | new longhands `TransitionProperty`, `TransitionDuration`, `TransitionTimingFunction`, `TransitionDelay`, `AnimationName`, `AnimationDuration`, `AnimationTimingFunction`, `AnimationIterationCount`, `AnimationDirection`, `AnimationFillMode`, `AnimationPlayState`, `AnimationDelay`; their specified value is always a comma `CssList`; the shorthands `transition` and `animation` set all their longhands (AngleSharp's own declarations for them are taken out of its factory, `DeclarationMapper` parses them); `ComputedStyle` holds each as a list as written (times in ms, infinite as `float.PositiveInfinity`, `TransitionProperty` empty for none, `AnimationName` null for none), not inherited; the lists are repeated or cut where they are used | CSS Transitions 1, CSS Animations 1, CSS Easing 1 |
| 4.3.4 | — | `IStyleEngine.ResolveKeyframes(Element, string name)` (default method, returns empty) and `ComputedKeyframe(Offset, Style, Properties, Easing)`: the style engine computes each offset's keyframe as the element's cascade with the keyframe's declarations on top (above the normal declarations), so em, %, `var()` and currentcolor resolve as for the element; keyframes of one offset merge; the last `@keyframes` of a name wins | only the style engine can resolve keyframe values; the timeline stays in Core |
| 4.8 | — | Core's `AnimationTimeline` per document runs after `UpdateStyles`: it notices new computed styles, starts transitions (matching `transition-property`, reversing shortened, cancelled when the property leaves the list), runs CSS animations (delay, duration, iteration count, direction, fill mode, play state, keyframe and animation timing functions; missing 0 %/100 % keyframes from the element's style) and writes the animated style over `Element.StyleData` before layout; transitions apply above animations. An animated inherited value restyles the children in a second style pass. Events (transitionrun/start/end/cancel, animationstart/iteration/end/cancel) are collected as data until DOM events exist (#1172) | CSS Transitions 1, CSS Animations 1 |
| 4.8, 4.9 | rendering only on dirty flags | frame clock: while something animates the page asks for a frame about every 16 ms (still gated by `FrameAck`), none while idle; when only paint-only values change (opacity, transforms, box colours, shadows, radii, outline) the rendering update skips layout and reuses the last fragments with the new styles (`RenderedFrame.LaidOut`) until the compositor of #1201; a transform from or to none is laid out (it changes the containing block of fixed descendants), and the document's scrollable size stays the one of the last layout even where a transform animation moves a box beyond it. Before the style engine runs, the timeline puts the elements' own styles back (`RestoreBaseStyles`), so the style engine never compares a new style with an animated one (elements with an animated inherited value keep it, for their restyled children) | smooth animations without relayout |
| 4.9, 4.11 | — | `EngineServices.AnimationTime` (optional `TimeSpan`) and the headless option `--animation-time <ms>`: every transition and animation is sampled that long after it started and no animation frames follow | reproducible screenshots |
| — | out of scope in #1184 | Web Animations API, scroll-driven animations, motion path, `transition-behavior`, `linear()` with stops, animating discrete properties other than visibility, animations of `::before`/`::after` | the ticket's list |

### 9.26 iframes in the same process (#1185)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.8 | one document per page (`Page`) | Core splits what belongs to a document out of `Page` into a browsing context (`BrowsingContext`): document, navigation and resource loader, script runner, style engine and rendering pipeline, fragments, scroll position, viewport and input state (hover, active, focus). A page holds a tree of them: the top-level context keeps today's behaviour, each `<iframe>` of a document gets a nested context when the document is shown (after its style sheets), loading its `srcdoc` (as `about:srcdoc` with the iframe document's base URL), else its `src` (resolved against the base URL), else `about:blank`. Nesting stops at depth 8. The page keeps what the host sees and what one paint backend needs: frame delivery, the surface, the load state, the fonts and the image cache, shared by all its contexts (`ImageCache` resolves `<img src>` against the base URL of the element's own document; the top-level document clears both) | ticket #1185; site isolation (#1218) later puts foreign iframes in their own processes |
| 4.8, 4.1 | — | cookies: the document request of a nested context goes out with `CookieContext(top-level document URL, IsTopLevelNavigation: false)`, its subresources (style sheets, scripts, images, fonts) with the top-level document's URL as the site for cookies, also in a srcdoc document; only the top-level document is a top-level navigation. So SameSite=Strict and Lax cookies are not sent to (or set by) a cross-site iframe | the Net contract's definition of `SiteForCookies`; SameSite protects against embedding |
| 4.8 | — | an iframe whose URL (fragment ignored) a context around it already shows stays `about:blank` (HTML, "process the iframe attributes"), so a page that frames itself loads once; the depth limit 8 stays as the second guard. A nested context forgets its document's base URL in the image cache when the document is replaced or closed | no exponential nesting, no growing tables |
| 4.8 | — | scripts: a context creates its script realm only if `EngineServices.Script` is set; an iframe with a `sandbox` attribute without the `allow-scripts` token runs no scripts, nor does anything nested in it. `window.parent`/`top`/`frames` since #1287, `iframe.contentWindow` and `window[i]` since #1324 (9.81); `contentDocument` and full access for a same-origin frame since #1325 (9.81) | the minimum of the sandbox flags; the bindings come with #1170 |
| 4.5, 4.3 | `<iframe>` laid out as an ordinary element | `<iframe>` is a `ReplacedBox` without image and natural size, so 300×150 by default; its children are never rendered. UA rule `iframe { border: 2px inset; }`; the presentational hints map its `width` and `height` attributes to the dimension properties (below author styles; pixels and percentages) | as browsers (HTML rendering, 15.4.2 and 15.5.12) |
| 4.5.1 | — | new layout input `IFrameLookup` (implemented by Core, `LayoutServices.Frames`, optional): `TryGetFrame(Element, out FrameContent)` with `FrameContent(FragmentTree Fragments, Point Scroll, TextRange? Selection = null)`; the builder puts it into `ReplacedBox.Frame`, and the replaced box gets a `FrameFragment(Offset, Size, Node, Style, Content)` child at its content box, like the `ImageFragment` of an image. Choice: Core lays out each nested document itself, with its own style engine and its own viewport (the iframe's content box of the last layout), and hands the finished fragment tree to the host document's layout through the lookup, instead of laying out nested documents inside the host's layout. Per rendering update Core lays out the nested documents first at their last size, then the host document; if an iframe's content box changed size, its document is laid out again at the new size and the host document once more (an iframe's size never depends on its document, so this settles in one round) | the image cache's pattern (`IImageLookup`); layout stays one document at a time and never reaches into Core |
| 4.6 | — | the paint phase paints a `FrameFragment` in the inline content step of its stacking context: `PushClip` of the content box, `PushTransform` translating to it, the nested fragments' own display list (viewport = content box at `FrameContent.Scroll`, with `FrameContent.Selection`), `PopTransform`, `PopClip`. No new display item; the backend needs nothing new | the nested display list is clipped into the box |
| 4.8, 5.1 | input to the one document | `PointerInput` goes to the innermost context under the pointer: the host document is hit-tested, and where the hit node is an iframe with a laid-out document the point moves into its content box and by its scroll position, and the nested document is hit-tested, and so on. Every context on the way gets its hover chain (the iframe element in the outer ones); the cursor comes from the innermost node; a left press makes the innermost context the focused one. `KeyInput` goes to the focused context (scroll keys, Tab focus, Enter on a link). `WheelInput` scrolls the innermost context under the pointer that can still scroll that way, else the one around it. Each context keeps its own scroll position, focus and text selection (a press starts a selection in the innermost context and clears the one of the previous context; Ctrl+A and Ctrl+C act in the focused context; `FrameContent.Selection` hands a nested selection to the paint phase). `ScrollTo`, `ScrollPositionChanged`, `DocumentSizeChanged`, `PageText` and `SerializeDocument` stay the top-level document's | input reaches the innermost frame |
| 5.2 | every clicked link becomes `LinkClicked` | a link in the top-level document still always becomes `LinkClicked` (the host navigates). A link in an iframe navigates inside the engine: no target or `_self` navigates the iframe itself, `_parent` the iframe around it (the host, through `LinkClicked`, when that is the top-level document); `_top`, `_blank` and any other target name reach the host as `LinkClicked`. Nested navigations send no host messages: no `NavigationStarted`, `NavigationCommitted`, `NavigationFailed`, `LoadStateChanged` or `TitleChanged` (a failed load shows the error page inside the iframe); their console lines still arrive as `ConsoleMessage`, and their changes show in the next `FrameReady` | the host's history and address bar belong to the top-level page |
| 4.8 | — | only a document that is laid out can ask for a frame: the top-level one and a nested one whose iframe has a content box (not display: none, not 0×0) inside a laid-out context. The document of a hidden iframe loads, keeps its dirty flags and is laid out once its iframe gets a size | a hidden iframe (tracking, noscript tags) must not keep the rendering update busy |
| 5.2 | Complete when the document's loads are done | the top-level `LoadState.Complete` waits for the documents of all iframes, nested ones included, to finish their loads; a nested context whose navigation broke counts as loaded. Interactive still follows the top-level document's scripts only | load states of the page as a whole |
| 4.8 | a nested context had no document until its first navigation finished; an iframe without `src` loaded about:blank asynchronously through the resource loader | (#1381; HTML "create a new child navigable") a nested context gets its initial about:blank document synchronously when it is created (`BrowsingContext.ShowInitialDocument`, for parsed and script-inserted iframes alike): parsed from no bytes (`html`, `head`, `body`), of the origin, CSP and referrer policy of the document around it (opaque origin in a sandbox without `allow-same-origin`), its base URL the iframe document's, `readyState` `complete`, its realm made on demand; then `NavigateToContainer` goes on. An iframe without `src`, with `src=about:blank` or with a URL that stays about:blank (CSP `frame-src`, a URL an ancestor shows) keeps its initial document on the insertion: its load is done and `load` fires once at the iframe, as a task of its own (Chrome fires it during the insertion), and what a script wrote into it stays. A `src` or `srcdoc` navigates as before and the loaded document replaces the initial one; a script that later sets `src` to about:blank navigates to a new about:blank document. Site isolation: the document a context shows (at first the initial one) stays in this process until the remote frame's `Loaded`, then goes with its scripts and frames; input over the iframe goes to the remote frame from its start on (the hit test does not descend into a remote frame's kept document) | ad, consent and widget scripts fill an iframe's document right after inserting it |
| 8 | — | Core tests `FrameTests` (nested load states, navigation inside an iframe and `_top`, input routing through the nested hit test, wheel scrolling per frame, selection and copy inside an iframe, sandboxed scripts, no frames asked for by hidden iframes, width and height attributes, the cookie context of iframe requests, a page that frames itself); `PresentationalHintsTests` (iframe width and height); `LayoutEngineContract` (iframe size, children not rendered, nested fragments through the lookup) and `PaintPhaseContract` (nested display list clipped and translated); reference pages `tests/reference-pages/iframe/` (srcdoc, src of a local page, nested iframes; the framed pages live in `frames/`, which the render step does not render on their own) | |
| 8.3 | — | WPT reftests compared per test with main: `flexbox-basic-iframe-horiz-001` and `-vert-001` now pass; `background-margin-iframe-root`, `grid-painting-rtl-001` and `grid-item-margin-box-overflowing-grid-area-paint-001` passed before only because test and reference both showed empty iframes, and now show what is missing inside them (the root background does not extend to the canvas, RTL grid placement). `baseline.txt` is 2371 | the vendored reftests that use iframes now render their documents |
| 4.8, 4.5.1 | — | with #1170, #1175, #1179, #1181, #1183 and #1184 on the branch, each browsing context has its own script realm (module map and import map, DOM bindings on its document), animation timeline, scroll container offsets (`FrameContent.ScrollOffsets` hands a nested document's offsets to the paint phase), key scroll target and autofocus; text fields, Shift+click/arrow selection, triple click, wheel chaining through scroll containers and scrollbar dragging work inside iframes the same way, keys and typed text going to the focused context | everything also in iframes |
| 4.8 | an iframe got a nested context only in the document tree | (#1401) an iframe in a shadow tree, open or closed (by script or declarative), gets its nested context as soon as it is connected (its shadow-including root is the document), and loses it when it is no longer connected; layout, paint, site isolation and input follow its box in the flat tree, as for any iframe (9.104) | Turnstile's widget iframe lives in a closed shadow root |
| — | not included | web fonts per document: the page keeps one font system (one paint backend resolves its font ids), so an `@font-face` of an iframe document also applies to same-named families in the other documents of the page; process separation (#1218), cross-origin access checks (#1191), `postMessage` (#1197), `<frameset>`, scrollbars inside iframes, `name` targets that name an iframe, `loading=lazy`, transforms and fixed positioning when routing into an iframe; iframes added later by script came with #1380 (9.95) | out of scope of #1185 |

### 9.27 The accessibility tree (#1207)

| Section | Was | Now | Why |
|---|---|---|---|
| 6 | no Accessibility area | `src/Accessibility/ManagedWebEngine.Accessibility` → Dom, Css.Abstractions, Layout.Abstractions, Host.Abstractions; Core → Accessibility (the dependency test allows exactly this one non-contract reference of Core) | the plan's Accessibility area; the tree is computed inside the engine and has nothing to swap, so it gets no contract |
| 5.1, 5.2 | — | host messages `GetAccessibilityTree(Page, long RequestId)` and `PerformAccessibilityAction(Page, int Node, AccessibilityAction Action)`; engine messages `AccessibilityTree(Page, long RequestId, AccessibilityNode[] Nodes)` and `AccessibilityTreeChanged(Page, AccessibilityNode[] Changed, int[] Removed)` | the host contract stays message-capable: requests, replies and updates are separate messages |
| 5 | arrays only of plain value records | `AccessibilityNode(int Id, int Parent, int Index, string Role, string Name, string Description, string Value, AccessibilityStates States, int Level, float X, float Y, float Width, float Height)` is a flat record: the children of a node are the nodes whose `Parent` is its `Id`, ordered by `Index`; `int[]` (node ids) is now an allowed member type | a nested record would need an array of itself, which neither compares by value nor fits the allowed member types; flat nodes let an update carry only what changed (a moved node changes its `Parent` or `Index`) |
| 5 | — | `AccessibilityStates` flags: Focusable, Focused, Checked, Mixed, Selected, Expanded, Collapsed, Disabled, Required, Invalid; `Level` is the heading level; Role is the ARIA role name, "document" for the root (named by the title), "text" for a run of text | the states of the ticket as plain values |
| 4.8 | — | Core builds the tree on the engine thread from the DOM, the computed styles and the fragments of the last frame. Node ids stay the same for a DOM node while it lives. Generic, none and presentation elements are left out and their children move up; display: none, aria-hidden="true", the hidden attribute (without style) and never-rendered elements prune their subtree; visibility: hidden hides an element but not a visible descendant. Bounds in document CSS px: an element's box fragments, else the union of its content | a tree an agent and later a screen reader can walk |
| 4.8 | — | after the first `GetAccessibilityTree` the page rebuilds the tree after every rendered frame and sends the difference, so a DOM or state change (focus, attributes, a new document) reaches the host at most once per frame; pages whose host never asked compute nothing | throttling by the frame loop, no timer |
| 4.8 | — | actions: Focus moves the focus as from the keyboard (focus-visible), Click focuses a focusable node and reports `LinkClicked` for a link (no DOM events yet), ScrollIntoView scrolls so the node's bounds are visible. Set value is not there: the form controls have no value state yet | the form ticket that would give controls a value does not exist yet |
| 4.8 | — | with iframes (#1185) on the branch the tree and its actions are the top-level document's (like `PageText`); an action's focus makes the top-level context the focused one, and a focused text field shows its caret (#1179). The documents of iframes are not part of the tree yet | the builder walks one document |
| — | — | roles: the first valid ARIA token wins (abstract roles are invalid, none/presentation are ignored on focusable elements), else HTML-AAM; names and descriptions follow accname 1.2 (aria-labelledby, embedded controls, aria-label, label elements, alt, legend, caption, figcaption, input values, content, title, placeholder); generated content (::before, ::after) is not part of names yet | ticket #1207 |

### 9.28 Changes for the F12 inspector (#1210)

| Section | Was | Now | Why |
|---|---|---|---|
| 2.2 | — | `Element.SourceLine`: the 1-based line of the element's start tag in the document's source, set by the HTML parser (AngleSharp with `IsKeepingSourceReferences`), 0 for elements created otherwise | the lines of a style element's rules count in the document |
| 4.3 | — | `CssParseOptions.FirstLine` (init; 0 or 1 for a sheet of its own): the source line the text starts at; Core passes a style element's `SourceLine`, so the inspector shows "page.html:10" for a rule on line 10 of the page (its text is taken to start on the line of the start tag) | source and line point at the right place for inline style sheets |
| 2.1 | nodes had no id | `Node.NodeId` (long, from 1, unique in the process, never reused, kept when the node moves): the one node id of the engine for the inspector, the accessibility tree and the CDP server | the ticket: define the node ids once |
| 4.3 | `StyleRule(Selectors, Declarations)` | init-only `StyleRule.SelectorText` (the selector list as text) and `StyleRule.Line` (1-based line in the sheet, 0 unknown). AngleSharp.Css keeps no source positions, so `Css.AngleSharp` scans the sheet's text for the preludes of its qualified rules (comments and strings skipped) and matches them in order with AngleSharp's selector text, white space and quotes ignored; a selector AngleSharp serializes differently (e.g. `:before` as `::before`) gets line 0 | the inspector shows the source sheet and line of a rule |
| 4.3.2 | — | `IStyleEngine.GetMatchedRules(Element)` → `MatchedStyleRule(StyleRule? Rule, StyleSheet? Sheet, CssOrigin Origin, IReadOnlyList<MatchedDeclaration>)`, highest precedence first (the style attribute as a rule without selector first), each declaration with `Overridden` from the same cascade as the computed style (presentational hints count, but are not listed) | matched rules with overridden flags; Core references only the contract |
| 5.1 | — | new host messages `SetInspectorEnabled(Page, bool)`, `GetDomChildren(Page, RequestId, ParentNodeId)` (0 is the document; one level, white-space-only text left out), `GetNodeStyles(Page, RequestId, NodeId)`, `GetBoxModel(Page, RequestId, NodeId)`, `HighlightNode(Page, NodeId)`, `ClearHighlight(Page)`, `SetInspectMode(Page, bool)` | the inspector talks to the engine through host messages only, so it works across a process boundary later |
| 5.2 | — | new engine messages `DomChildren` (nodes and their attributes as flat lists), `DomChildrenChanged`, `DomNodeChanged`, `DomDocumentReplaced` (while the inspector is open, for the nodes handed out; Core is the document's `IDomMutationListener` then), `NodeStyles` (matched rules, their declarations as a flat list with `RuleIndex`, computed properties sorted by name), `NodeBoxModel` (margin, border, padding and content box of the element's first box in document CSS px), `NodeInspected` (with the path from the document down to the element). Flat arrays of value-type records, because the message test allows arrays only of plain structs and compares them by content | serializable, comparable messages |
| 4.8 | — | Core paints the highlight as `FillRect`s after the paint phase, on top of the page, in the DevTools colours (content blue, padding green, border yellow, margin orange). In inspect mode the pointer belongs to the inspector: moving highlights the element under it, the next left press selects it (the page gets neither) and ends the mode | the ticket |
| 5 | — | `SetInspectorEnabled(true)` makes an inspector created before by another request the document's mutation listener; `SetInspectMode(false)` without a pick removes the hover highlight. `DevToolsView` keeps the items of nodes that are still there when children change (expanded subtrees and the selection stay) and forgets the removed ones | review of #1210 |
| 6 | — | `ManagedWebEngine.Host.Avalonia.DevTools` → Host.Abstractions + Avalonia (the `DevToolsView` control, a NuGet package like Host.Avalonia); the demo references it. The connection has one reader, so `WebView` got the event `EngineMessageReceived` and the host passes the page's messages to `DevToolsView.HandleMessage` | Vandle embeds the same control as a tab |

Known limits: the box model and the highlight use the element's first box fragment, so inline elements (laid out as line fragments) have none yet; fixed-position boxes and transforms are not taken into account in their coordinates; auto margins count as 0; cascade layers are respected for the overridden flags but not shown; computed values are shown as the engine stores them (lengths in px, keywords from the enums, lists joined). With iframes (#1185) the inspector shows the top-level document (an iframe is its element; inspect mode picks the iframe element over it), and the overlay does not follow the offsets of inner scroll containers (#1181). Editing styles or the DOM in place, Console and Network come later.

### 9.29 The engine in its own process (#1213)

| Section | Was | Now | Why |
|---|---|---|---|
| 6 | no Process area | `src/Process/ManagedWebEngine.Ipc` → Host.Abstractions (no package); `src/Process/ManagedWebEngine.Renderer` → Ipc, Core, all implementations: a composition root like the hosts (its own `RendererEngine.cs`, the same composition as `HeadlessEngine.cs`, as the demo has its own); the headless host and the demo reference both, so the renderer lands next to them | stage 1 of the process model: one engine process per connection |
| 9.1 Q10 | wire format open | System.Text.Json, source generated, `"$type"` discriminator, length-prefixed (see Q10) | the boundary is built |
| 5.4 | one shared memory segment per page, named on Windows | a ring of slots shared by all pages of the connection; each slot is a memory-mapped file `frames-<slot>-<generation>` in the connection's session folder (in `/dev/shm` on Linux, the temporary folder otherwise), opened with delete-on-close; `FrameBufferHandle.BufferIndex` = slot × 65536 + generation; a frame larger than its slot gives the slot a new, larger generation (1 MiB steps), so frames of any size (full page) fit; the host maps a slot's current generation once | .NET supports named memory-mapped files only on Windows; files work the same on both systems and the host deletes the session folder on dispose |
| 5.4 | — | the renderer copies the engine's pixels into the slot and passes the host's `FrameAck` on to the engine, so back-pressure (one unacknowledged frame per page) is unchanged; `ClosePage` frees the page's slots | no backlog, no lost buffers |
| 5.3 | — | messages travel over a named pipe (Windows, created and opened with `CurrentUserOnly`) or a Unix domain socket (Linux, in a session folder only the user can enter); the host listens, starts the renderer with the endpoint and the session folder, and waits for it to connect (30 s); closing the connection ends the renderer | the host owns the renderer's lifetime |
| 5.2 | — | when the renderer ends unexpectedly, `IpcEngineConnection` sends an `EngineFault` for every page the host created (with the exit code), and one for every later message to a page (except `FrameAck` and `ClosePage`), so a host never waits forever | acceptance criterion: a killed renderer is a fault, not a hang |
| 6 | — | the renderer is started from its own executable (apphost) when it is self-contained (the demo's win-x64 bundle) or the host runs on its own executable (then with `DOTNET_ROOT` of the host's runtime), else as its .dll on the host's dotnet; the demo falls back to the in-process engine and shows the reason when the renderer does not start | the demo bundle has no dotnet; a host never crashes on a missing renderer |
| 5, 9.1 Q10 | — | the wire format lists every message of the branch, also those of #1179 (`PasteText`), #1207 (the accessibility messages) and #1210 (the inspector messages); the renderer program takes `--no-caret-blink` and `--animation-time <ms>`, which `HeadlessEngine.StartOutOfProcess` passes, so an out-of-process screenshot is the same as an in-process one (the demo's renderer keeps the blinking caret and real-time animations) | merged with #1179, #1184, #1207 and #1210 |
| 4.8 | — | the phase timings (`EngineServices.Timings`) stay in the renderer process: the headless host's `--timings` prints nothing with `--out-of-process` | timings are a callback, not a message |


### 9.30 Operating form controls and submitting forms (#1180)

| Section | Was | Now | Why |
|---|---|---|---|
| 2.5 | `FormControlState.Checked`/`Selected` unused | the state starts its checkedness and selectedness from the `checked`/`selected` attributes; `Selected` marks layout dirty like the rest; new `Open` and `ActiveOption` (the open drop-down list of a select and its highlighted option), `ValidationMessage` (the shown message bubble) and `Reset(value)` (the reset algorithm: value back, not dirty). `FormControlState.IsChecked(element)` and `IsSelected(option)` give the state's value, else the attribute, so layout, paint and the bindings read one thing | painter and box tree builder read the state instead of the attributes |
| 4.8 | clicks only follow links; Enter in an input does nothing | `Forms.cs` and `Page.Forms.cs`: a click (press and release on the same control) toggles a checkbox, checks a radio button and unchecks its group (same non-empty name and form owner), opens/closes a drop-down and picks a row of its list, selects list box rows (Ctrl adds in a multiple one), runs reset and submit buttons; a label click does that for its control (`for`, else the first labelable descendant) or focuses it. Keys: Space on a checkbox, radio or button (Enter on a button); in a select the arrows, Space/F4/Alt+ArrowDown to open, Enter/Space to pick, Escape to close; Enter in an input or select submits implicitly (the default button, else the form when it has at most one blocking field). Disabled controls (attribute, disabled fieldset, disabled optgroup) do nothing | HTML 4.10 |
| 4.8 | no form submission | the entry list of the successful controls (name, not disabled, checked checkboxes/radios with value or "on", selected options, the submitter's value, `_charset_`, the `form` attribute for the owner, line breaks as CRLF) is encoded as application/x-www-form-urlencoded, multipart/form-data or text/plain (always UTF-8); `formaction`/`formmethod`/`formenctype`/`formtarget`/`formnovalidate` of the submitter win over the form's attributes. Constraint validation (required, type email, type url checked with the own `Url` parser without a base, number/range min/max/step, pattern) runs unless `novalidate`/`formnovalidate`: the first invalid control gets the focus and a simple message bubble (layout: an absolutely positioned box below the control; while it shows, a list box or a scrolled text field clips its content in an inner box instead of clipping itself, so the bubble is not cut off), which goes away with the next press, key or edit. The top-level page sends `FormSubmitted`; an iframe with no target or `_self` navigates itself with the method and body, `_parent` its parent, everything else goes to the host | HTML 4.10.21 |
| 4.8 | the loader sends every request as GET | `ResourceLoader.LoadAsync(..., DocumentRequest?)`: a document navigation can carry method, body and content type (sent as `Content-Type`); 301/302 after POST and 303 (but HEAD) continue as GET without body, 307/308 keep method and body; only GET goes through the HTTP cache. The context keeps the request of its document (`CurrentRequest`), so `Reload` posts again; a POST answered through a redirect to a GET reloads that GET | Fetch, HTTP-redirect fetch |
| 5 | `Navigate(Page, Navigation, Url)` | `Navigate(Page, Navigation, Url, Method = null, Body = null, ContentType = null)` (null method: GET), and the new engine message `FormSubmitted(Page, Url, Method, Body, ContentType)`: the engine asks the host to navigate, like `LinkClicked` for links. Both compare `Body` by content. The web view, the MCP server (`click` reports and follows a submitted form), the CDP server and the test browser follow it with a `Navigate` that carries method and body; the wire format lists the new message | the host keeps the history; messages stay plain and serializable |
| 7 (layout) | drop-down and list box show the `selected` attributes | they show the selectedness of the state; an open drop-down gets its options as an absolutely positioned box right below the control (the control becomes `position: relative` while open, the list has the largest `z-index`, at least the control's width), the highlighted row in #1E90FF; the rows' node is their option, so a click hits it | the drop-down list drawn by the engine as an overlay |
| 8 (script) | `checked` and `value` of input reflect the attributes | `input.value` (value mode "value"), `input.checked`, `textarea.value` and `option.selected` read and write the state (selecting an option of a single select deselects the others) | #1170 is merged |
| — | — | not yet: input/change/submit/reset/invalid events and `preventDefault` of submit (#1172 is not merged), the radio group in the `checked` setter of the bindings, arrow keys inside a radio group, Shift ranges in a list box, image buttons (`input type=image`), file upload, date and colour pickers, datalist, autofill. Long list boxes do not scroll: the list box is no scroll container of #1181 yet. Back and forward in the hosts load a POST result again by GET (their history keeps URLs only); reload posts again | out of scope or waiting for other tickets |

### 9.31 Events (#1172)

| Section | Was | Now | Why |
|---|---|---|---|
| 2.1, 3.3 | `Node` the root class; `Node.ScriptWrapper` | `EventTarget` (Dom, `Events.cs`) is the base class of `Node`, as planned in 3.3; `ScriptWrapper` moved up to it (source compatible). `EventTarget` is concrete: the window is a plain `EventTarget` in `Document.DefaultView` (set by the realm of the document; null without one) | events on nodes and the window |
| 2.1 | — | `EventTarget.AddEventListener(type, IEventListener?, EventListenerOptions)` (capture, once, passive, signal), `RemoveEventListener`, `DispatchEvent` with the standard's dispatch: path from the target by "get the parent" (a node's parent node, a document's window except for `load`), capture listeners top down with the target's capture listeners first, then the target's other listeners and bubbling; a clone of the list per target, so listeners removed during the dispatch do not run and added ones wait for the next; `stopPropagation`, `stopImmediatePropagation`, `preventDefault` (only cancelable, not in a passive listener). No shadow trees, retargeting or activation behaviour | ticket #1172 |
| 2.1 | — | listener callbacks are objects of the script layer behind the one-method interface `IEventListener` (`HandleEvent(Event)`): opaque to the DOM, which only calls them; the script layer keeps one object per script function (identity for remove) and reports what a listener throws itself. Chosen over an `object` callback plus an invoker, because a listener then always runs in the realm it came from (iframes of the same page) | the DOM must not know Jint |
| 2.1 | — | `Event` and `CustomEvent`, `UIEvent`, `MouseEvent`, `PointerEvent`, `WheelEvent`, `KeyboardEvent`, `FocusEvent`, `InputEvent` as Dom classes with init-only attributes; `IsTrusted` is settable (the binding's `dispatchEvent` clears it, the engine creates its events trusted); `AbortSignal` (aborted, reason, abort algorithms, `abort` event) for the `signal` option | Core creates the events, the bindings expose them |
| 2.1 | — | `Document.EventHandlerAttributeChanged` (`Action<Element, string, string?>`): called after an attribute without namespace whose name starts with "on" changed; the realm turns event handler content attributes into handlers through it (the mutation listener slot is the inspector's) | inline `onclick="..."` |
| 3.3 | — | Script.Jint bindings (`Bindings/EventBinding.cs`): EventTarget (constructible), Event and its subinterfaces (constructible with their init dictionaries), AbortController/AbortSignal (needed to use `signal` from script; the controller's signal lives in its wrapper, not in a script property), `Window` (the global object's prototype, plus `addEventListener`, `removeEventListener`, `dispatchEvent` as own properties of the global, as Jint's global scope does not look up its prototype chain), the `on*` properties on HTMLElement, Document and the window for the handlers of the engine's events and the common GlobalEventHandlers, body's window-reflecting handlers (onload, onfocus, onblur, onerror, onresize, onscroll) on the window. A handler is one listener registered at its first value; an attribute body is compiled on first use as `function (event) { body }` with the document and the element in scope (`with`), after a check that the body alone is one function body (a body that closes the function early is a syntax error and never runs); `return false` cancels. Errors in listeners go to the console as `Uncaught ...`, as script errors do; a listener called by the engine runs under the full script limits, one inside a script (`dispatchEvent`) under that script's | ticket #1172 |
| 4.8 | — | Core fires, from the input messages, in this order: pointerdown, mousedown (not after a canceled pointerdown), focus (blur, focusout, focus, focusin from `InputState`), pointerup, mouseup, click at the nearest common ancestor of the press and release targets (detail = click count; two clicks within the selection's double-click time and distance), dblclick on every second click, contextmenu after a right-button release; pointermove and mousemove on moves; keydown and keyup at the focused element (else body); wheel at the element under the pointer; beforeinput (`insertText`, `insertFromPaste`) at the focused text field before text is inserted. Coordinates are CSS px in the viewport of the hit context. After each input message the page's microtask checkpoint runs | ticket #1172 |
| 4.8 | — | default actions honour `defaultPrevented`: a canceled click follows no link (no `LinkClicked`) and runs no form control activation of #1180, Enter on a focused link fires a click first; a canceled mousedown keeps the focus, the selection and the caret (`:active` still applies); a canceled keydown skips the key's default (field editing, form keys of #1180, scrolling, Tab) and the text input that follows it; a canceled beforeinput inserts nothing; a canceled wheel does not scroll. Default actions added later (form submit, epic Interaktion) check `Event.DefaultPrevented` the same way | ticket #1172 |
| 4.8 | — | DOMContentLoaded at the document (bubbles to the window) right after the deferred scripts; load at the window after the document's own loads (style sheets, scripts, images, web fonts; nested documents load on their own). Simplification: the load event's target is the window, not the document (no legacy-target-override). A document without scripts but with event handler attributes gets its realm too | ticket #1172 |
| — | — | not in this ticket: input/change of form controls (epic Interaktion), resize/scroll/popstate (window APIs), touch events, mouseover/mouseout/mouseenter/mouseleave, `HTMLElement.click()`/`focus()`, `document.readyState`, the default passive listeners for wheel on window/document/body | scope of #1172 |
| 8 | — | `tests/reference-pages/events/load-and-handlers.html` (loading events, rendered by the autotest) and `interactive.html` (click counter, a link whose listener cancels its navigation, an inline onclick, the last key with key, code and modifiers) for testers; `EventScreenshotTests` in the headless tests drives the interactive page with real pointer and key input and writes `screenshots/events/interactive-after-input.png` | the events need a page a person can use |

### 9.32 MutationObserver (#1176)

| Section | Was | Now | Why |
|---|---|---|---|
| 2.6 | "later for `MutationObserver`" through the one `IDomMutationListener` | the DOM queues the records itself, at the same mutation points and right after the listener call: `Dom.MutationObserver` (registrations, transient registrations of removed subtrees, record queue, `Observe`, `Disconnect`, `TakeRecords`, `TakeRecordsForNotify`), `MutationObserverOptions` (the options after `observe()`'s defaults), `MutationRecord`. A mutation checks one per-document count of observed nodes (it moves with a node on adoption); only with observers does it walk the ancestors | the one listener slot belongs to Core (the inspector) and cannot be shared; records need the whole operation (one record for a fragment insert, `replaceChild` and `textContent`), which the per-node listener calls do not show; the count keeps a page without observers at its old cost (benchmark in the PR of #1176) |
| 3.3 | — | `MutationObserver` is a JS class (constructible, the options dictionary with the defaults and `TypeError`s of `observe()`) over the engine-side observer in a private field; `MutationRecord` an interface with a wrapper per record. Delivery: when an observer gets its first record (or transient registration) since its last notify, the bindings queue one "notify mutation observers" microtask through `IScriptHost.QueueMicrotask`; it calls the pending observers in creation order, each with its records; one that gets records during the step (also one created in a callback) gets a microtask queued anew. A callback that throws is reported to the console and the others still run; one stopped by a limit ends the step, and the observers not called yet stay pending in a new microtask. The realm numbers the microtasks it hands to the host; when it is entered for a script, a timer or a microtask queued after the notify microtask while that one is still outstanding, the host dropped it (Core drops all queued microtasks past the time limit), and the pending observers get a new one | the standard's notify step; delivery never stalls for the life of a page; no new host member was needed |
| 3.3 | — | mutation events stay out | deprecated (out of scope of #1176) |

### 9.33 A renderer process per page (#1214)

| Section | Was | Now | Why |
|---|---|---|---|
| 5.2 | a dead renderer was an `EngineFault` for every page of the connection | new engine message `PageCrashed(Page, PageCrashReason Reason, string Message)`, `PageCrashReason` Exited or Unresponsive (byte enum) | stage 2 of the process model: a crash belongs to one page, and the host shows a crash page instead of an error |
| 5.3 | one renderer for all pages of a connection (`IpcEngineConnection`) | `RendererProcessManager` (in `ManagedWebEngine.Ipc`) is an `IEngineConnection` with one `IpcEngineConnection`, so one renderer process, per page: `CreatePage` starts the page's process (in the background; messages to the page queue meanwhile), `ClosePage` ends it; a process serves only its page, never another one (no reuse across pages). `GetProcessId(page)` names it. A missing renderer program throws when the manager is created; a renderer that does not start is a `PageCrashed` of its page | crash isolation per tab |
| 5.4 | frame handles of one connection | each page's frames stay in its own process's shared memory; the manager hands out its own `BufferIndex` per frame and maps it to the page's connection until the host's `FrameAck` (or the crash or close of the page) | one `IFrameBuffers` for all pages |
| 5.3 | — | heartbeat: the host's connection sends a control message `Heartbeat` (internal to the wire format, never seen by host or engine) every `RendererProcessOptions.HeartbeatInterval` (the manager's default 1 s); the renderer's `IpcEngineServer` answers from its message loop with `HeartbeatReply`; no reply within `HeartbeatTimeout` (default 10 s; until the renderer's first message, while it builds its engine, at least 30 s) ends the process and makes the page `PageCrashed` Unresponsive. The check runs on its own timer and never waits for a write: a hung renderer stops reading, so writes to it (a heartbeat, the host's input) block once the pipe is full; a heartbeat goes out only when the previous one did, ending the process breaks every blocked write, and the manager cancels a page's blocked writes on `ClosePage` and dispose. `IpcEngineConnection` sends no heartbeat unless asked (unchanged for the headless host) | a hung renderer is detected, not waited for |
| 5.3 | — | after `PageCrashed` the manager answers requests to the page (`GetPageText`, `SerializeDocument`, the accessibility and inspector requests) with an `EngineFault` and drops input; `Reload` starts a new process, sends the page's `CreatePage` with its last viewport and proxy (from `Resize` and `SetProxy`), then `Navigate` to its last URL (the committed one) with the reload's `NavigationId`; `Navigate` does the same with its own URL; an open inspector (`SetInspectorEnabled`, `SetInspectMode`) is switched on again in the new renderer and the host gets `DomDocumentReplaced`, so `DevToolsView` asks for the new tree; a page that never navigated comes back empty (the web view does not show it as loading). The accessibility tree's updates (after `GetAccessibilityTree`) are not restored: the host asks again | the ticket: Reload restarts the process and navigates to the last URL |
| — | — | test hook: a renderer started with `--test-hooks` stops reading and answering on the internal control message `HangForTest` (sent by the manager's internal `HangForTestAsync`), so a test can make a renderer hang | acceptance criterion: a hung renderer is detected |
| — | — | resource limits as options: `RendererProcessOptions.MemoryLimitBytes` puts the renderer into a job object with a per-process memory limit on Windows (closed with the connection, which also ends the process) and sets RLIMIT_DATA with `prlimit` on Linux (committed private memory; RLIMIT_AS would count the runtime's reserved address space and stop .NET from starting). A renderer over the limit fails an allocation and ends: a `PageCrashed` OutOfMemory since #1466 (9.127), Exited before | the ticket's limits per renderer |
| Hosts | — | `WebView` shows a crash page over the page (heading "This page crashed", "This page is not responding" or, since #1466, "This page ran out of memory", the reason, a Reload button) with `IsCrashed` and the event `Crashed`; `Reload()` and a navigation hide it. The demo's `--out-of-process` uses `RendererProcessManager`; the Testbrowser shows the same crash page in its client for a `PageCrashed` (it still runs its one in-process engine, so it gets none yet) | the ticket: WebView shows the crash state, demo and Testbrowser follow |

The gap of cookies and the HTTP cache per renderer process is closed by the network process (9.34): the manager's renderers share one. Also: the heartbeat checks the renderer's message loop, not the engine thread; a long script on the engine thread is bounded by the script engine's time limit, not by the heartbeat. Sandboxing and site isolation are not part of this stage.

### 9.34 The network process (#1215)

| Section | Was | Now | Why |
|---|---|---|---|
| 6 | Ipc → Host.Abstractions; the renderer names the Net implementations | Ipc → Host.Abstractions, Net.Abstractions (still no package); a new composition root `src/Process/ManagedWebEngine.Network` (the network program) → Ipc, Net.Abstractions, Net.HttpClient, Net.Cookies, Net.Cache; the renderer no longer references any Net implementation; the headless host and the demo reference the network program so it lands next to them | stage 2 of the process model: all network access of the renderers goes through one network process, a renderer needs no network access (the sandbox later) |
| 4.1, 5.3 | one transport, cookie jar and cache per renderer process | one per engine, in the network process: `NetworkServer` serves `IHttpTransport`, `ICookieStore` and `IHttpCache` to every renderer that connects (a Unix domain socket in the engine's session folder, or a named pipe with `CurrentUserOnly`); the renderer's `NetworkClient` implements the three contracts as proxies; `IpcEngineConnection.Start` takes a `NetworkProcess` several connections share, or starts and owns one itself | cookies and the HTTP cache are shared across pages and renderers again |
| 4.1 | — | wire format: binary, a 4-byte length, kind, request id and payload per message; requests run at once on one stream; a response's head, then its body in chunks of up to 64 KiB, then its end (or a failure with the `NetErrorKind`); disposing an unread body or cancelling stops the request in the network process; the cookie and cache calls stay synchronous for the engine (one message, one reply) | streaming bodies without waiting for the last byte; chunks over the pipe, measured below, no shared memory |
| 4.1 | — | the proxy settings per page still apply: `HttpRequest.Proxy` travels with the request and the network process's transport routes it | proxy per page (#1159) unchanged |
| 5.2 | — | `NetworkProcess` starts the network program (like the renderer: executable or .dll on the host's dotnet), waits for its "listening" line and starts it again on the same endpoint when it ends unexpectedly; pending requests of the renderers fail with `NetException` of kind `ConnectionReset` (the page's `NavigationFailed` says `ConnectionFailed`), and the next request connects to the new process (waiting up to 10 s); the new process starts with an empty cookie jar and cache (both are in memory); the network program ends when its standard input closes | a crashed network process is a failed connection, not a hang |
| 5.3 | — | `RendererProcessManager` (9.33) starts one `NetworkProcess` when it is created (the network program next to the renderer) and passes it to every page's `IpcEngineConnection`, so the renderers of all pages share it; it ends with the manager | one network process per engine also with a renderer per page |
| 8.1 | — | the HTTP transport, cookie and cache contract suites run once more through the proxies (`Net/NetworkProxyContracts.cs`: the server in the test process on a real endpoint, with the real implementations behind it) | acceptance criterion |
| — | — | measured with `NetworkBenchmarks` (BenchmarkDotNet short job, agent container, local HTTP server, 50 MB read to the end): in process about 40 to 55 ms (about 1 GB/s), through the network process about 140 to 165 ms (about 300 to 350 MB/s), 2× the allocations (each chunk is copied once into a message and once out of it) | the PR's throughput numbers; enough for pages, shared memory for large bodies can follow when a ticket needs more |


### 9.35 Window and layout APIs (#1173)

| Section | Was | Now | Why |
|---|---|---|---|
| 2.1 | `Document.Url` read-only | settable: it changes without a new document with `history.pushState`/`replaceState`, fragment navigations and `PopState`, which Core sets | the history API |
| 2.1 | — | `PopStateEvent` (`State`, the entry's state as JSON) and `HashChangeEvent` (`OldUrl`, `NewUrl`) as Dom event classes; the bindings expose `PopStateEvent.state` (parsed) and `HashChangeEvent.oldURL`/`newURL`, both constructible | popstate and hashchange |
| 3.3 | `IScriptRealm.Invoke(callback)` | `Invoke(callback, arguments = null)`: arguments replace the callback's own (the animation frame time stamp) | rAF callbacks get the frame's time |
| 3.3 | — | new `IScriptHost` members, answered by Core (`ScriptRunner.Window.cs`) from the browsing context: `GetComputedStyle` (every `ComputedStyle` property as text by dashed name, as the inspector shows it, `display` as its keyword, custom properties; `::before`/`::after`), `GetElementLayout` (`ElementLayout`: client rects relative to the viewport, offset parent and offset rect, client rect, scroll offset and size), `ScrollElement`, `ScrollIntoView`, `GetViewport` (`ScriptViewport`), `ScrollViewport`, `RequestAnimationFrame`/`CancelAnimationFrame`, `MatchMedia`, `DocumentUrl`, `Navigate`, `Reload`, `PushHistory`, `TraverseHistory`, `HistoryLength`, `HistoryState`. Every member that reads style or layout first styles and lays out the dirty part of the page synchronously (`Page.UpdateLayoutNow`, the same layout as the rendering update, which then paints it) | the ticket: scripts ask for layout and style |
| 3.2 | — | `IStyleEngine.MatchesMedia(MediaQueryList, StyleEnvironment)` (default: an empty list matches), implemented by the AngleSharp style engine with the evaluator `@media` uses; `matchMedia` parses the query as `@media <query> {}` with the CSS parser | one media evaluation for CSS and script |
| 3.3 | — | Script.Jint (`Bindings/WindowBinding.cs`): `getComputedStyle` (a live, read-only `CSSStyleDeclaration`; writes throw `NoModificationAllowedError`), `Element.getBoundingClientRect`/`getClientRects` (`DOMRect`, `DOMRectReadOnly`, `DOMRectList`), `clientTop/Left/Width/Height`, `scrollTop/Left` (settable), `scrollWidth/Height`, `scrollTo/scroll/scrollBy`, `scrollIntoView`, `HTMLElement.offsetParent/offsetTop/Left/Width/Height`; on the window `innerWidth/innerHeight` (outer* the same), `devicePixelRatio`, `scrollX/scrollY` (`pageXOffset/pageYOffset`), `scrollTo/scroll/scrollBy`, `requestAnimationFrame`/`cancelAnimationFrame` (own properties of the global object, see 9.31), `matchMedia` (`MediaQueryList`, an `EventTarget` with `matches`, `media`, `onchange`, `addListener`/`removeListener`; `change` fires when a `resize` changed the outcome), `navigator` (userAgent, appName, appVersion, language(s), platform, onLine true, cookieEnabled), `location` (every part, `assign`, `replace`, `reload`, setting `href` or a part) and `history` (`pushState`, `replaceState`, `back`, `forward`, `go`, `length`, `state`, `scrollRestoration`). DOMRect, Location, History, Navigator and MediaQueryList are small JS classes over native functions. The history state is serialized as JSON (the structured clone approximated); a cross-origin `pushState` URL is a `SecurityError` | the ticket's API list |
| 4.8 | — | the rendering update, before style and layout, per document with scripts: `resize` at the window if its viewport changed since the last frame, `scroll` at the document (bubbles to the window) if the viewport scrolled and at every scroll container that scrolled, then the animation frame callbacks queued before this frame (each once, with the frame's time in ms since the document's realm started; callbacks queued inside run in the next frame), then a microtask checkpoint. A frame still waits for the host's `FrameAck`, so callbacks run once per frame | the ticket: rAF before the frame, once per frame |
| 4.8 | — | `location` changes that differ from the document's URL only in the fragment are fragment navigations in the engine: the URL changes, the host gets `HistoryEntryChanged`, the viewport scrolls to the element with that id (or the `a` with that name), and `hashchange` fires as its own task; a navigation to the URL the document already has replaces the current entry (HTML) and fires no `hashchange`; every other `location` change goes to the host as `NavigationRequested` (top-level) or navigates the iframe itself | the engine never navigates the page on its own |
| 5.1 | — | host messages `PopState(Page, Url, State)` (the host went back or forward to an entry of the shown document: the URL and state change, `popstate` fires, `hashchange` when only the fragment changed) and `SetHistoryLength(Page, Length)` (`history.length`; the engine counts a pushed entry on top until the host says the new length) | the host keeps the history |
| 4.8 | — | declarative refresh (#1293): `<meta http-equiv="refresh" content="5; url=/next">` and the `Refresh` response header (HTML "shared declarative refresh steps": delay, `;` or `,`, optional `url=`, quoted or not, resolved against the document; no URL reloads the same document) navigate with history handling "replace" after the delay, which starts when the document's own load has finished (its iframes do not delay it); the first valid declaration of a document counts (the header first, then the meta elements in tree order, a meta a script inserts or changes later too); the top-level context sends `NavigationRequested(Page, Url, Replace = true)` (at once for a delay of 0), an iframe navigates itself; any navigation of the context or the unloading of its document cancels the pending refresh; `javascript:` and other schemes the navigation does not fetch are ignored. An iframe without `allow-scripts` still refreshes (the engine has no sandboxed-automatic-features flag). The headless render follows up to five navigations the page starts itself | the ticket |
| 5.2 | — | engine messages `NavigationRequested(Page, Url, Replace)` (`location.assign`/`replace`/`reload`/`href`; Replace for `replace` and `reload`), `HistoryEntryChanged(Page, Url, State, Replace)` (pushState, replaceState, fragment navigations; State as JSON, null for none) and `HistoryTraversalRequested(Page, Delta)` (`history.back`/`forward`/`go`; 0 reloads). All in the IPC serializer; the message contract tests cover them | the ticket's messages |
| Hosts | — | `WebView`, the Testbrowser and the MCP server keep, per history entry, its state and the number of its document: a new entry of the same document (`HistoryEntryChanged`) changes only history and address; back/forward (also from `HistoryTraversalRequested`) to an entry of the shown document sends `PopState`, to any other loads it; `NavigationRequested` loads a new entry or replaces the current one; each sends `SetHistoryLength` after every change of its history (also when the count stays the same: after going back, a pushed entry replaces the forward ones while the engine counted it on top), and the web view also right after `CreatePage` and after the `Reload` or `Navigate` that restarts a crashed page. The MCP server follows what a script asked for after a `click`. The CDP server follows `NavigationRequested` like links, takes the URL of `HistoryEntryChanged` for its target and ignores `HistoryTraversalRequested` (it keeps no history) | the ticket: the hosts handle the new messages |
| — | — | not in this ticket: IntersectionObserver and ResizeObserver (later work), `screen`, `visualViewport`, smooth scrolling (`behavior: smooth` jumps), `scrollIntoView` of inner scroll containers (only the viewport scrolls), used values in `getComputedStyle` (width and height are the computed values, `auto` stays `auto`), transforms in the geometry (rects are the untransformed border boxes), `media` change events from a device pixel ratio change without a resize | scope of #1173 |
| 8 | — | `WindowApiTests` (Core, real stack) check every API against hand-built layouts and the messages; `WebViewTests` checks pushState, back with popstate and location in the web view's history; the reference page `tests/reference-pages/script-dom/window-apis.html` shows the values a script read | the ticket's acceptance criteria |

### 9.36 fetch, XMLHttpRequest, AbortController (#1174)

| Section | Was | Now | Why |
|---|---|---|---|
| 4.x Script | — | `IScriptHost.Fetch(ScriptRequest, ScriptCallback completion, CancellationToken abort)` returning `Task<ScriptResponse>`: `ScriptRequest(Method, Url, Headers, Body, ScriptCredentials)` (`Omit`, `SameOrigin`, `Include`), `ScriptResponse(Status, StatusText, Url, Redirected, Headers, Body)`. The task holds the outcome (faulted: network error, canceled: aborted); once it is complete the host runs `completion` as a task of its own on the engine thread (`IScriptRealm.Invoke`, then a microtask checkpoint), never inside the call that started the request | promise resolution back on the engine thread in a task; the realm never touches threads |
| 4.8 | — | Core sends through `ResourceLoader` (cookies, HTTP cache, the page's proxy; redirects followed). `DocumentRequest` gets `Headers` (sent on every hop; Content-Type dropped when a redirect turns the request into a GET) and `Credentials` (`Func<Url, bool>`, asked per hop: false sends no Cookie header and stores no Set-Cookie); `LoadedResource` gets the final response's `Headers` and `StatusText` (from the cache too). `SameOrigin` sends and stores cookies only while every hop so far stayed at the document's origin (scheme, host, port): a redirect to another origin ends them for the rest of the chain. **A file: URL is a network error unless the document is a file: document itself** (a web page cannot read local files; Fetch: "when in doubt, return a network error"). **No CORS, same-origin check or CSP connect-src yet: every other URL the loader can load is allowed** (epic Security) | ticket #1174 |
| 4.8 | — | Load state Complete does not wait for pending fetches or XHRs, as in browsers: requests are not part of the document's loads, and their completions run whenever they arrive | ticket #1174 |
| 3.3 | — | Script.Jint `Bindings/NetworkBindings.cs`, in realms with a document: fetch, Headers, Request, Response (text, json, arrayBuffer, blob, bytes; `body` is always null, no streams), FormData (also from a form element's controls), URLSearchParams, URL (parsing with the engine's `Url`), Blob and File in memory, TextEncoder, TextDecoder (utf-8, utf-16le/be, windows-1252 as Latin-1), ProgressEvent, XMLHttpRequest (asynchronous only: `open(..., false)` throws `InvalidAccessError`; readystatechange 1-4, loadstart, progress, load/error/abort/timeout, loadend; responseType text, json, arraybuffer, blob; no upload events). Request headers have the Fetch standard's `request` guard: the forbidden request headers (Cookie, Host, Content-Length, Origin, Referer, `Sec-*`, `Proxy-*`, ...) are dropped silently, in `Headers` of a `Request` and in `setRequestHeader`. Written in JavaScript (parsed once per process) on top of the DOM bindings' EventTarget, Event, AbortController and DOMException; bytes cross to C# as binary strings. fetch rejects with the signal's reason (AbortError) at once on abort and with `TypeError: Failed to fetch` on a network error | ticket #1174 |
| 8 | — | `ScriptEngineContract` (fetch through a recording host, synchronous XHR, URL and text interfaces) and `FetchTests` in Core.Tests against `LocalHttpServer`: GET/POST with JSON, FormData and URLSearchParams, redirects, cookies sent and stored, same-origin credentials ending at a cross-origin redirect, the status text of a cached response, file: refused for an http page, abort, network error, XHR states and events in order, all after Complete | acceptance criteria |

### 9.37 The renderer sandbox on Windows (#1216)

| Section | Was | Now | Why |
|---|---|---|---|
| 6 | no sandbox | `src/Process/ManagedWebEngine.Sandbox.Abstractions` (no references, no package): `IProcessSandbox` (`ChannelIdentity`, `Start(SandboxStartInfo)` → `SandboxedProcess(int ProcessId, IDisposable? Confinement)` (only BCL types of the allowed namespaces, as every contract)); `src/Process/ManagedWebEngine.Sandbox.Windows` → Sandbox.Abstractions (P/Invoke, no package): `AppContainerSandbox`; Ipc → Host.Abstractions, Net.Abstractions, Sandbox.Abstractions; the demo references Sandbox.Windows in its composition root (`DemoEngine.cs`) | stage 3 of the process model: an OS sandbox around the renderers, chosen by the host |
| 5.3 | the renderer opened the host's pipe by name | `RendererProcessOptions.Sandbox` (null: no sandbox, for debugging): with a sandbox on Windows the host connects both ends of the renderer's pipe itself and hands the client end over as an inherited handle (`--endpoint-handle <handle>`, `PROC_THREAD_ATTRIBUTE_HANDLE_LIST`, no other handle is inherited); the network process's pipe grants the AppContainer SID (`--allow <sid>` of the network program) read and write and carries the low integrity label; its owner is the token's owner as for .NET's own `CurrentUserOnly` pipes (the Administrators group in an elevated process), because a `CurrentUserOnly` client compares the pipe's owner with its token's owner. The client end handed to the renderer is created not inheritable; the sandbox makes it inheritable only around the renderer's `CreateProcess`, so a process another thread starts meanwhile (the network process's restart) does not inherit it, so a sandboxed renderer can open it by name, also again after a restart of the network process | the renderer may open nothing by name except what grants it access |
| 5.4 | — | the frames stay memory-mapped files in the connection's session folder: the sandbox gives the AppContainer modify rights and the low integrity label on that folder only (`SandboxStartInfo.WritableFolders`) instead of passing a handle per segment, because the renderer creates a new segment whenever a frame outgrows its slot; the wire format is unchanged | no new frame protocol; the renderer can write nowhere else |
| — | — | `AppContainerSandbox` (the profile `ManagedWebEngine.Renderer` of the current user, created on first use): `CreateProcess` with `SECURITY_CAPABILITIES` (the AppContainer SID, **no capability**), suspended, put into a job object, then resumed; the AppContainer runs at low integrity by itself, so no separate low integrity token is needed. The job: one active process (no child processes), all UI restrictions (`JOB_OBJECT_UILIMIT_*`: foreign USER handles, clipboard, system parameters, display settings, global atoms, desktops, log off), die on unhandled exception, kill on job close (the job lives as long as the connection), and `MemoryLimitBytes` as its per-process memory limit | Chromium's renderer sandbox (sandbox/win) as reference |
| — | — | the renderer's program folder and the runtime it runs on (the dotnet host's folder or `DOTNET_ROOT`) get read and execute rights for the AppContainer SID (`SandboxStartInfo.ReadableFolders`); a folder that already lets every AppContainer (ALL APPLICATION PACKAGES, `S-1-15-2-1`) read and run, as Program Files does for the runtime, is left as it is (also when the process could change its ACL, as an administrator), and so is one whose ACL the user may not change. Requirement for an installation: the renderer's folder must be one the user may change the ACL of, or one that grants ALL APPLICATION PACKAGES read and execute | the .NET runtime and the renderer files must be readable from inside |
| — | — | the renderer's environment gets `DOTNET_EnableDiagnostics=0`: the runtime's diagnostics server would need a named pipe of its own and lets a debugger or profiler in; to debug a renderer, turn the sandbox off | debugging and the sandbox exclude each other |
| — | — | fonts: the embedded fonts need nothing; the system fonts (`C:\Windows\Fonts`) are readable by every AppContainer, the sandbox test reads one from inside | font access checked, no font data from the host needed |
| — | — | test hook: a renderer with `--test-hooks` answers the internal control message `ProbeSandboxForTest` with `SandboxProbeResult` (read a user file, start a process, connect to a loopback port, read a system font) | acceptance criterion: proven from inside |
| 8 | — | `WindowsSandboxTests` (Host.Headless.Tests): a sandboxed renderer renders a page fetched by the network process, and its probe shows that the user file, the process and the socket all fail and the system font is readable; the same probe without the sandbox succeeds; a `CurrentUserOnly` client of the same user connects to the pipe shared with the AppContainer. Windows CI only: `tests/run-autotest.sh` leaves the class out by name with `--filter-not-class` | the ticket: tests in the Windows CI job |

What the sandbox allows, and why:

- reading and running the files of the renderer's folder and of its .NET runtime: the program has to start and load its assemblies and native libraries (SkiaSharp, HarfBuzz);
- reading the system fonts: `--system-fonts` and font fallback; nothing is written there;
- creating, writing and deleting files in its own session folder: the frames in shared memory;
- its inherited pipe to the host: the host messages;
- opening the engine's network process's pipe: all its requests, cookies and cache go there (the renderer itself has no network, not even loopback);
- dynamic code (no mitigation policy against it): the .NET JIT and scripts compiled to IL need executable memory it writes itself, which is also why the renderer cannot be Native AOT;
- memory up to `MemoryLimitBytes`, when the host sets one.

Not allowed: the user's files and every other folder it has no ACL entry for, starting processes, network connections, foreign windows, the clipboard, desktops and global atoms, objects of other processes by name, and debugging (`DOTNET_EnableDiagnostics=0`).

Known limits: a `file:` page outside the renderer's program folder cannot be read by a sandboxed renderer (it reads `file:` URLs itself); the headless host's `--out-of-process` and the Testbrowser start their renderer without a sandbox; Linux has its own sandbox (9.38); site isolation and a GPU process are not part of this stage.

### 9.38 The renderer sandbox on Linux (#1217)

| Section | Was | Now | Why |
|---|---|---|---|
| 6 | — | new `ManagedWebEngine.Sandbox.Abstractions` (`SandboxOptions` with `Enabled`, default true, and `Fallback`, `SandboxFallback` Warn (default) or Refuse; `SandboxLevel` None, FilterOnly, Full) `ManagedWebEngine.Sandbox.Linux` (a library) and its program `ManagedWebEngine.Sandbox.Linux.Launcher`; `Ipc` references the first two (rule 7 of section 6), the renderer references `Sandbox.Linux`, the headless host and the demo reference the launcher like the renderer, so it lands next to it (a library referencing a program would build it twice in a Windows publish) | stage 3 of the process model; next to the Windows sandbox's `IProcessSandbox` (9.37) in the same project |
| 5.3 | a renderer had the user's rights | `RendererProcessOptions.LinuxSandbox` (default on; `RendererProcessOptions.Sandbox` stays the Windows sandbox, 9.37). The memory limit (`MemoryLimitBytes`) is set by the launcher for the renderer before it starts, not on the launcher. On Linux (x86-64, arm64) `IpcEngineConnection.Start` (and so `RendererProcessManager`) starts the renderer through the launcher `ManagedWebEngine.Sandbox.Linux.Launcher` next to it: own user, network, PID, mount and IPC namespaces, a minimal mount view (an empty read-only root with `/usr`, `/lib*`, `/bin`, `/sbin`, `/etc`, the system's font cache `/var/cache/fontconfig` where it exists (#1462), the runtime and the renderer's folder read-only, the session folder read-write, `/proc` of the new PID namespace, a private `/tmp`, `/dev` with only null, zero, random and urandom; the home folder is not there, and a folder that exists in the view only as the way to a mounted one, e.g. `$HOME` when the app or the runtime lives below it, has mode 0111: it can be passed through, not listed; the runtime is mounted too when it lives outside `/usr`: `DOTNET_ROOT` and the installation a framework-dependent host runs on, only when its runtime folder really is `…/shared/Microsoft.NETCore.App/<version>`; a self-contained host's runtime is in its own folder, and nothing above it is mounted). The private `/tmp` is mounted before the session folder, so a session below `/tmp` (no `/dev/shm`) stays visible; the probe uses the same place for its session and checks that it is visible, no capabilities (SECBIT_NOROOT), no_new_privs and SIGKILL as parent-death signal. `IpcEngineConnection.Sandbox` says what the renderer got | the ticket: a compromised renderer reaches no network, no user files, no other process |
| 5.3 | — | the launcher is a normal .NET program (no C, no Native AOT: both need a C toolchain on the build machines, decided in the ticket). A .NET process always has several threads, and only a single-threaded process may unshare a user namespace, so it clones a child into the new namespaces (clone may do that from any process); the child is a copy of the main thread that only waits for its user mapping and executes the launcher again, with no managed allocation, no GC transition and no symbol binding in between (its calls are bound before the clone with `Marshal.PrelinkAll`, a no-GC region is held around it); it dies with the launcher (parent-death signal, and it closes its copy of the pipe's write end, so a launcher that died before it wrote is seen as the pipe's end). That second launcher, PID 1 and root of the new namespaces, builds the mount view and executes the renderer | how to get into the namespaces without a native helper |
| 5.3 | — | fallback: before it uses the namespaces the host runs the launcher's probe (`--probe` with the arguments of a real start, once per launcher and renderer): it does every step of a start (namespaces, user mapping, the whole mount view, the program, its .dll and its runtime visible in it) except executing the renderer. Where that fails (unprivileged user namespaces disabled, Ubuntu's AppArmor rule `apparmor_restrict_unprivileged_userns` that lets clone through but not the mounts, a container with a masked /proc, a runtime that cannot be mounted), `SandboxFallback.Warn` writes one warning with the reason to standard error and runs renderers with the seccomp filter only; `Refuse` fails the start with an `IOException` (for `RendererProcessManager`: a `PageCrashed` of the page). A missing launcher program is named as such | the ticket: a host option, default warn; a system that allows only part of the sandbox falls back instead of failing every start |
| 5.3 | — | the renderer connects to its host's message endpoint and to a broker endpoint (`broker.sock` in the session folder), builds its engine, then installs the seccomp filter (no_new_privs, TSYNC for every thread) before it serves. From then on it creates no socket: each connection to the network process comes from the host over the broker, a connected Unix domain socket passed as a file descriptor (SCM_RIGHTS); after a restart of the network process the renderer asks again, so it reconnects as before (9.34) | the ticket: no socket other than the inherited ones, connections passed as descriptors; decided in the ticket: the host hands over the new connection |
| 5.4 | frames in memory-mapped files of the session folder | a sandboxed renderer creates no frame files: each segment is an anonymous shared memory file (memfd_create, ftruncate, mmap) whose descriptor it passes to the host over a third socket (`frames.sock`, connected before the filter is on) with the segment's buffer index, before the frame that names it; the memfd is sealed against shrinking and growing (a renderer that shrank a mapped segment would crash the host with SIGBUS), the host maps only sealed ones, read-only (it waits up to 5 s for one still on its way). Without the sandbox (Windows, or disabled) the files stay | the ticket: shared memory passed as file descriptors |
| 4.8, 4.1 | the renderer read file: URLs from the file system itself | a sandboxed renderer (full or filter only) reads no files itself: `EngineServices.LoadFilesThroughHttp` sends its file: requests to the transport, the network process. The network process reads a file only for a connection bound to a renderer token and only when the file's real path (links resolved) lies below a folder granted to that token. The host binds: the broker writes `Bind(token)` as the first message of each connection it hands to the renderer (the renderer never sees its token). The host grants: before it forwards a `Navigate` to a file: URL, `IpcEngineConnection` grants the file's folder (with its subfolders) over its own control connection to the network process (`Control(secret)` first; the secret is the network program's first line on standard input, so no renderer can grant), and waits for the reply. `NetworkProcess` keeps the grants and sends a token's grants again with every new connection the broker hands out, so a restarted network program has them. Without the sandbox file: stays in the renderer | decided in the ticket: the network process loads file://, but only from the folder of the file the host opened, with its subfolders; local pages with their images and style sheets work, other user files stay out of reach |
| 5.3 | in the filter-only level the renderer could open and list every file of the user (`openat`, `getdents64`), and write wherever the user may | Landlock (#1462): where the kernel has it (ABI 1 or later, Linux 5.13) a sandboxed renderer runs under a Landlock ruleset at either level. The launcher applies it, with own P/Invoke (`Landlock`, the calls `landlock_create_ruleset`, `landlock_add_rule`, `landlock_restrict_self`, 444 to 446 on x86-64 and arm64), to the thread that then executes the renderer: a Landlock domain belongs to that thread and survives execve, so the renderer and every thread it starts are under it, and the runtime's threads of the launcher never matter (`landlock_restrict_self` alone would cover only the calling thread of a .NET process). Handled are all file rights of the kernel's ABI (ABI 1: execute up to make_sym; 2: refer; 3: truncate; 5: ioctl_dev); allowed are only read file, read folder and execute below the system folders (`/usr`, `/lib*`, `/bin`, `/sbin`, `/etc`), the runtime and the renderer's folders (the same read-only folders as the mount view), the session folder (read only: a sandboxed renderer's frames and GPU segments are memfds, 5.4), `/proc` and the system's font cache `/var/cache/fontconfig` (without it fontconfig scans every font file itself, and the renderer with `--system-fonts` ended with SIGSEGV in the agent container; the full sandbox's mount view therefore has it too, read-only, where it exists), and read of `/dev/null`, `zero`, `random`, `urandom`. So the renderer reads the runtime, the app, the system fonts and its shared memory and nothing of the user's, and writes nowhere (not even the private `/tmp` of the full sandbox; the runtime's diagnostics are off, `DOTNET_EnableDiagnostics=0`, as in the full sandbox). Full level: the launcher's second launcher applies it in the mount view after `pivot_root` (`--landlock`). Filter-only level: the host starts the renderer through the launcher too, with `--no-namespaces --landlock`: no clone, no mount view, only the memory limit and the ruleset, then the launcher executes the renderer in its own place (same process, no parent-death signal). Then the renderer connects and installs its seccomp filter as before; the filter keeps denying the landlock calls (they are needed only before it, in the launcher). Where the kernel has no Landlock, or the launcher is missing, the renderer starts as before (filter-only: directly, without the launcher) and the host writes one warning on standard error. `IpcEngineConnection.Landlock` says whether the renderer got it (next to `Sandbox`, which keeps its three levels); `/proc` shows the other processes in the filter-only level, but Landlock keeps a sandboxed process from their ptrace-guarded files (`environ`, `mem`, `fd`, …); fontconfig's user folders below `$HOME` are not read, as in the full sandbox | the CEO's point 3 (check and harden the sandbox): the renderer reads only what it needs and writes nowhere, also without user namespaces |
| 5.3 | the filter checked arguments of six calls on their lower 32 bits; `openat`, `sendto` unchecked; calls for files the renderer no longer writes still allowed | #1463: every check on all 64 bits; 17 calls removed, `open`/`openat` only for reading, `sendto` only without a target address, `prlimit64` only reading (the list and the remaining limits below) | the CEO's point 3: each allowed call reviewed |
| 5.3 | the demo's `--no-sandbox` turned off only the Windows AppContainer | `--no-sandbox` (`DemoEngine.StartOutOfProcess(sandbox: false)`) sets `RendererProcessOptions.LinuxSandbox.Enabled` to false too, so on Linux the renderers start without namespaces, seccomp filter and Landlock (`SandboxLevel.None`); the demo writes that to its log (`mwe-demo.log` and standard error). The Avalonia and the WinForms demo use it (the WPF demo runs the engine only in its own process and has no `--out-of-process`) (#1463) | the ticket: debugging the renderer on Linux |
| — | — | test hook: a renderer with `--test-hooks` answers the internal control message `SandboxProbeForTest` with `SandboxProbeReply` after it tried to create a TCP socket, to list `$HOME`, to write a file into `$HOME`, the temporary folder and its session folder (#1462) and to execute `/bin/true` | acceptance criterion: socket, $HOME, writing and execve fail |
| 8 | — | `SandboxTests` (headless tests): a sandboxed renderer renders a page; a page's image in its own folder is drawn, one in the folder beside it is refused (file: through the network process) (over the brokered network connection) and the hook shows socket and execve fail; the `$HOME` test needs the full sandbox and is skipped where user namespaces are disabled (so in the agent container, named in report.md under "Left out"); with Refuse the start fails there. With Landlock (#1462; skipped where the kernel has none, and then the test writes its reason as `left-out-landlock.md` into the reports folder, which report.md lists under "Left out") a renderer at either level, in the agent container the filter-only one, renders text in a system font into its frames, cannot list `$HOME` and cannot write a file anywhere. `SeccompFilterTests` runs the BPF program for x86-64 and arm64 through a small interpreter (the landlock calls are denied too) | the ticket's tests |

The filter (`SeccompFilter`, assembled in C#): another architecture's call ends the process; on x86-64 x32 calls are denied; `clone3` fails with ENOSYS (its flags are in memory, which a filter cannot read; the C library then uses `clone`); the calls below are allowed, every other one fails with EPERM. Denied in particular: socket, socketpair, connect, bind, listen, accept, accept4, execve, execveat, ptrace, process_vm_readv/writev, mount, umount2, pivot_root, chroot, unshare, setns, fork, vfork, wait4, kill, bpf, perf_event_open, keyctl, userfaultfd, io_uring and the module and kexec calls. Every argument check covers all 64 bits of its argument (the upper half must be 0, then the lower half is checked; before #1463 only the lower 32 bits were checked).

Reviewed one by one in #1463 (the CEO's point 3): of the 138 calls, 17 are gone because a sandboxed renderer needs them no more (it creates, writes, deletes, renames and copies no file since its frames are memfds, 5.4, and Landlock allows reading only, #1462; .NET sends with `send`/`sendmsg`, not the batch calls; the renderer never changes its folder): `mkdirat`, `unlink`, `unlinkat`, `renameat`, `renameat2`, `fallocate`, `fsync`, `fdatasync`, `fchmod`, `umask`, `utimensat`, `copy_file_range`, `sendfile`, `sendmmsg`, `recvmmsg`, `chdir`, `fchdir`. Narrowed: `open` and `openat` only for reading (no `O_WRONLY`, `O_RDWR`, `O_CREAT`, `O_TRUNC`, `O_APPEND`, `O_TMPFILE`), so also without Landlock and in the filter-only level the renderer opens no file for writing; `sendto` only without a target address (`dest_addr` NULL, as `send` calls it); `prlimit64` only reading (new limit NULL). `flock` only `LOCK_SH` and `LOCK_UN` (each also with `LOCK_NB`): no exclusive lock on a file of the user. RealSites runs its sites with `--out-of-process` in the sandboxed renderer too (`RunOptions.OutOfProcess`); `RunTests` renders a local page that way in every autotest run. `SeccompFilterTests` checks each of these, the upper halves too.

Remaining limits (what the filter cannot close):

- The JIT needs the W^X switch: `mmap` and `mprotect` must allow `PROT_EXEC`, and `memfd_create` stays for the runtime's double-mapped code pages (writable view and executable view of the same memory). A renderer that runs own machine code can therefore map executable memory; the filter cannot tell the JIT's switch from an attacker's.
- `sendmsg`'s target address lies in memory (`msghdr.msg_name`), which a filter cannot read. It stays unchecked; what keeps it harmless is that the renderer cannot create a socket (`socket`, `socketpair`, `connect` are denied), so only its connected Unix domain sockets exist.
- `getdents64`, `openat` (for reading), `readlinkat` and the stat calls name paths in memory; which files the renderer sees is decided by the mount view (full level) and Landlock (#1462), not by the filter.
- `FilterOnly` runs without namespaces: the renderer shares the user's network namespace, PID namespace (it sees the other processes in `/proc`) and file system view. The filter keeps it from creating sockets, from signals to other processes and from ptrace, Landlock keeps it from the user's files where the kernel has it; without Landlock it can read every file the user may read.
- `ioctl` is limited to its five requests, but not to particular descriptors; `tkill` is allowed only to the main thread (its id is the process id); `clone` is checked by its flags, `clone3` falls back to it.

| Allowed call | Why the renderer needs it |
|---|---|
| `read` | files opened for reading, the existing sockets and pipes |
| `write` | the existing sockets, pipes, eventfds and standard error (no file is open for writing, see openat) |
| `readv` | vectored reads of files and the existing sockets |
| `writev` | vectored writes to the existing sockets and standard error |
| `pread64` | positioned reads (assemblies, fonts) |
| `pwrite64` | positioned writes (the runtime's RandomAccess); only descriptors open for writing: memfds |
| `preadv` | positioned vectored reads |
| `pwritev` | positioned vectored writes; only descriptors open for writing: memfds |
| `open` | only for reading (x86-64 only): as openat |
| `openat` | only for reading (no O_WRONLY, O_RDWR, O_CREAT, O_TRUNC, O_APPEND, O_TMPFILE), as Landlock allows: the runtime, the app, fonts, /proc |
| `close` | closing descriptors |
| `close_range` | closing descriptors |
| `stat` | file status (x86-64 only) |
| `lstat` | file status (x86-64 only) |
| `fstat` | file status |
| `newfstatat` | file status |
| `statx` | file status |
| `statfs` | file system status (the runtime's cgroup and mount checks) |
| `fstatfs` | file system status |
| `lseek` | file positions |
| `access` | file checks (x86-64 only) |
| `faccessat` | file checks |
| `faccessat2` | file checks |
| `readlink` | resolving links (x86-64 only; /proc/self/exe) |
| `readlinkat` | resolving links |
| `getcwd` | the current folder (relative paths of the runtime) |
| `getdents64` | listing folders (probing assemblies, fontconfig); which folders: the mount view and Landlock |
| `ftruncate` | sizing the memfds of the frames and GPU segments |
| `fadvise64` | read-ahead hints of file reads |
| `flock` | only LOCK_SH and LOCK_UN, each also with LOCK_NB (all 64 bits): the shared locks of the runtime's FileStream on files opened for reading |
| `fcntl` | descriptor flags (close-on-exec, non-blocking) |
| `dup` | duplicating descriptors |
| `dup2` | duplicating descriptors (x86-64 only) |
| `dup3` | duplicating descriptors |
| `pipe` | the thread pool's wake-up pipes (x86-64 only) |
| `pipe2` | the thread pool's wake-up pipes |
| `eventfd2` | wake-up events |
| `epoll_create` | the socket engine's event port (x86-64 only) |
| `epoll_create1` | the socket engine's event port |
| `epoll_ctl` | the socket engine's event port |
| `epoll_wait` | the socket engine's event port (x86-64 only) |
| `epoll_pwait` | the socket engine's event port |
| `epoll_pwait2` | the socket engine's event port |
| `poll` | waiting for descriptors (x86-64 only) |
| `ppoll` | waiting for descriptors |
| `select` | waiting for descriptors (x86-64 only) |
| `pselect6` | waiting for descriptors |
| `mmap` | memory: the GC heap, the JIT's code (with exec: W^X double mapping), mapped files and the frames' memfds |
| `munmap` | memory |
| `mprotect` | memory protection: the JIT switches its pages between writable and executable (with exec) |
| `mremap` | memory |
| `madvise` | memory hints of the GC |
| `mincore` | memory residency checks of the runtime |
| `msync` | flushing mapped views (the runtime's MemoryMappedViewAccessor.Flush) |
| `brk` | the C heap |
| `memfd_create` | the runtime's double-mapped executable memory (W^X) and the frames' and GPU segments' shared memory |
| `membarrier` | the runtime's process-wide memory barrier (thread suspension) |
| `get_mempolicy` | the GC's NUMA query |
| `futex` | locks, waits and thread joins |
| `futex_waitv` | waits on several futexes |
| `set_robust_list` | thread start (C library) |
| `get_robust_list` | thread start (C library) |
| `set_tid_address` | thread start (C library) |
| `rseq` | restartable sequences (C library) |
| `arch_prctl` | thread-local storage (x86-64 only) |
| `sched_yield` | spinning locks |
| `sched_getaffinity` | the number of processors |
| `sched_getparam` | thread priorities |
| `sched_getscheduler` | thread priorities |
| `sched_get_priority_max` | thread priorities |
| `sched_get_priority_min` | thread priorities |
| `getpriority` | thread priorities |
| `getcpu` | the current processor (GC heap balancing) |
| `rt_sigaction` | signal handlers of the runtime |
| `rt_sigprocmask` | signal masks |
| `rt_sigreturn` | returning from a signal handler |
| `rt_sigtimedwait` | the runtime's signal handling thread |
| `sigaltstack` | the runtime's stack overflow handling |
| `restart_syscall` | restarting an interrupted call |
| `nanosleep` | sleeping |
| `clock_nanosleep` | sleeping |
| `clock_gettime` | clocks |
| `clock_getres` | clocks |
| `gettimeofday` | clocks |
| `time` | clocks (x86-64 only) |
| `getrandom` | random numbers (hash seeds, crypto random) |
| `getpid` | own process id |
| `getppid` | parent process id |
| `gettid` | own thread id |
| `getuid` | own user |
| `geteuid` | own user |
| `getgid` | own group |
| `getegid` | own group |
| `getresuid` | own user |
| `getresgid` | own group |
| `getgroups` | own groups |
| `getpgrp` | own process group (x86-64 only) |
| `getpgid` | own process group |
| `getsid` | own session |
| `getrlimit` | own resource limits (x86-64 only) |
| `getrusage` | own resource usage |
| `times` | own processor times |
| `sysinfo` | memory size (GC limits) |
| `uname` | system name and version |
| `sendto` | only without a target address (dest_addr NULL): writing to the existing connected sockets (send) |
| `recvfrom` | reading from the existing sockets |
| `sendmsg` | writing to the existing sockets and passing frame memfds; its target is in memory, which a filter cannot read: no socket can be created, so only the connected ones exist |
| `recvmsg` | reading from the existing sockets, and receiving the network connection's descriptor |
| `shutdown` | closing the existing sockets |
| `getsockopt` | options of the existing sockets |
| `setsockopt` | options of the existing sockets |
| `getsockname` | addresses of the existing sockets |
| `getpeername` | addresses of the existing sockets |
| `exit` | ending a thread |
| `exit_group` | ending the process |
| `clone` | only with CLONE_THREAD, without namespace flags and with the upper 32 bits clear: new threads, no processes |
| `ioctl` | only FIONREAD, FIONBIO, FIOCLEX, TCGETS and TIOCGWINSZ (all 64 bits): the runtime's descriptor and console queries |
| `prctl` | only PR_SET_NAME, PR_GET_NAME, PR_SET_VMA, PR_GET_DUMPABLE and PR_SET_DUMPABLE (all 64 bits): thread and memory names |
| `tgkill` | only to threads of the own process (all 64 bits): the GC suspends threads with signals |
| `tkill` | only to the main thread (its id is the process id; all 64 bits) |
| `prlimit64` | only for the own process (pid 0) and only reading (new limit NULL), all 64 bits: the runtime's resource limits |

Not covered here: site isolation, a GPU process, Flatpak and snap. The namespace part could not run in the agent container (unshare: Operation not permitted), only the filter part and the frames and network connections passed as descriptors did. A launcher without native code was chosen because the ticket ruled out C, and Native AOT needs a C linker on the build machine as well; bubblewrap (an installed system tool) remains the alternative if the managed clone proves unreliable on some system.

### 9.39 Site isolation (#1218)

| Section | Was | Now | Why |
|---|---|---|---|
| 4.1 | the public suffix list was internal to the cookie jar | `PublicSuffixes` moves from `Net.Cookies` to `Net.Abstractions` (public, same list), with `Site(Url)`: scheme + `://` + registrable domain, or the whole host where it has none (an IP address, `localhost`); the cookie jar uses it as before | the ticket: site = scheme + registrable domain from the cookie jar's list; Core may reference only contracts |
| 4.8 | every iframe gets a nested context in the process | `EngineServices.SiteIsolation` (default off): an iframe whose `src` (http or https) is of another site than the nearest document around it that is not `about:` becomes a remote frame: its nested context loads nothing, keeps `RemoteFrame` (an id per page) and counts as loading until the process manager says it loaded. Same-site iframes, `srcdoc` and `about:blank` stay in the process. Only the renderer program with `--site-isolation` turns it on, and only `RendererProcessManager` starts its renderers with it; the in-process engine, the headless host and `IpcEngineConnection` keep every iframe in the process | stage 4 of the process model |
| 5.2 | — | new engine messages, sent only with site isolation on and consumed by the process manager (a host never sees them): `RemoteFrameChanged(Page, Frame, Url, X, Y, Width, Height, ClipX, ClipY, ClipWidth, ClipHeight)` after every layout that moved the iframe (its content box and the visible part of it in CSS px of the page's viewport, through the viewports of the iframes around it; transforms are not followed), right before the frame; `RemoteFrameRemoved(Page, Frame)`; the input of the frame as plain data: `RemoteFramePointer`, `RemoteFrameWheel` (coordinates moved into the frame's viewport, device px), `RemoteFrameKey`, `RemoteFrameText(…, Paste)`. New host message `RemoteFrameStateChanged(Page, Frame, RemoteFrameState Loaded \| Crashed)` (byte enum) | messages stay plain data (no nested messages, `MessageSerializabilityTests`) |
| 4.8, 5.1 | — | input: a pointer or wheel input whose hit test ends on a remote frame's iframe inside its visible box goes to the frame; the page around it only hovers the iframe element and fires none of its own events; the frame the pointer left gets a `Leave`; a press makes the remote frame the focused context, so key, text and paste input go to it until a press elsewhere | input routing with coordinate transforms |
| 5.2 | — | load states: the top-level Complete waits for remote frames as for nested contexts (`Loaded` arrives when the frame's document is Complete, or failed and shows its error page); `Crashed` counts as loaded | load-state aggregation |
| 5.3, 5.4 | the manager hands every page's frames through | `RendererProcessManager` starts its renderers with `--site-isolation` and runs each remote frame as an internal frame page (negative `PageId`, never seen by the host) in a renderer process of its own, at the iframe's content box in device px (CSS px × the page's device scale) with the page's scale and proxy, so its viewport is the content box in CSS px as for an iframe in the process; it resizes it when the place or the page's scale changes (a `Resize` of the page with another scale reaches its frame pages and theirs), navigates it when the URL changes and ends it on `RemoteFrameRemoved`, `ClosePage` or a crash of the page. A frame page's followed link (`LinkClicked`) or form (`FormSubmitted`) navigates the frame page in its own process; its console lines and cursor reach the host as the top-level page's; its own navigation messages do not. Composition: frame-level in the manager (no compositor with external surfaces exists): the frames of a page with remote frames are copied out of shared memory and acknowledged by the manager, the last pixels of each frame page are copied over them at the iframe's content box, inside its visible part, and the composite goes to the host as a frame of the manager's own (its `FrameId` and buffer; the host's `FrameAck` releases it). One composite per page waits for the host's `FrameAck` at a time; pixels that arrive meanwhile go out in one composite after it, so a frame that animates does not flood the host. A frame page's composite goes into the page around it the same way, so remote frames nest. `GetFrameProcessIds(page)` (internal) names the frame pages' processes | the ticket's frame tree across processes |
| 5.2 | — | a frame page whose process dies is no `PageCrashed`: the manager tells the page `Crashed`, the page's context shows a "This frame crashed" document (the engine's error page) in the iframe's box, in the page's own process, and keeps running | the ticket: a crashed frame inside the parent |
| — | — | not included: process reuse (every remote frame gets a new process, also two iframes of the same site), out-of-process `<embed>`/`<object>` (out of scope), `postMessage` (does not exist yet, #1197), Tab focus traversal into and out of a remote frame (a click gives it the focus), `_top`/`_blank` targets inside a remote frame (they navigate the frame), what the page paints over a remote frame's box (the frame covers it), the inspector and the accessibility tree inside remote frames | |
| 8 | — | `SiteIsolationTests` (headless tests): one local server as two sites (`127.0.0.1` and `localhost`); a page with a cross-site iframe renders pixel-identical to the same page with a same-site iframe (in the process), at device scale 1 and 2, the cross-site one has its own process and the same-site one none, a click inside it reaches its document, killing its process shows the crashed frame while the page keeps answering and rendering (`screenshots/site-isolation/crashed-frame.png`); `FrameTests` (Core): which iframes become remote frames (another site, the same site, inside a srcdoc document), their place, Complete after `Loaded`, pointer and key routing, the crash; `InMemoryCookieStoreTests`: `PublicSuffixes.Site`. For testers: `tests/reference-pages/site-isolation/frames/cross-site.html` (a same-site srcdoc frame and a cross-site frame of example.com, which needs the internet; in `frames/`, so the render step does not render it) | acceptance criteria |

### 9.40 CDP Runtime and Playwright connectOverCDP (#1177)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 3.3 Script | `Evaluate` returns only an error | `IScriptRealm.EvaluateValue(expression, ScriptValueOptions)` and `CallFunction(functionDeclaration, ScriptArgument this, arguments, options)` return `Task<ScriptEvaluation>` (value or `ScriptError` with the thrown value); `GetProperties(objectId, ownProperties, group)`, `ReleaseObject`, `ReleaseObjectGroup`. Own types: `ScriptValue` (CDP RemoteObject: type, subtype, class name, description, JSON value, unserializable value, object id), `ScriptArgument`, `ScriptProperty`, `ScriptValueOptions(ReturnByValue, AwaitPromise, ObjectGroup)`. The task completes at once, or with `AwaitPromise` when the promise settles (a later task of the engine thread); a disposed realm fails the waiting ones with "Execution context was destroyed." Object ids are "realm.number", unique in the process | CDP Runtime.evaluate/callFunctionOn/getProperties/releaseObject(Group) |
| 3.3 Script | — | `IScriptHost.ElementFromPoint(x, y)` (viewport CSS px; default null) for `document.elementFromPoint`/`elementsFromPoint` (the hit element and its ancestors); the realm also defines `performance` (since #1288 with User Timing and PerformanceObserver, `PerformanceBindings`) and `Element.checkVisibility()` | Playwright's actionability and hit-target checks |
| 3.3 Script.Jint | — | Jint runs promise jobs after a script but not after a call: the realm runs them (`Advanced.ProcessTasks`) after every callback (timers, animation frames, microtasks) and every tool evaluation, so a promise a timer resolves settles in that task | before, its reactions waited for the next script |
| 5.2 | — | host messages `EvaluateScript`, `CallScriptFunction` (with `RemoteArgument`s), `GetRemoteProperties`, `ReleaseRemoteObjects`, `SetInitScripts` (scripts every new top-level document runs before its own); engine messages `ScriptEvaluated` (`RemoteValue` or `RemoteException`, 0-based position) and `RemoteProperties`, each answer with the request id of its request as `SerializeDocument`. The renderer process manager keeps `SetInitScripts` for a restart and answers evaluation requests of a crashed page with `EngineFault` | Core answers them in the realm of the top-level document; a document without scripts gets its realm on the first request |
| 9.19 Cdp | `Runtime.evaluate` "JavaScript not available yet" | Runtime: `enable` (with `executionContextCreated` per world), `evaluate`, `callFunctionOn`, `getProperties`, `releaseObject(Group)`, `consoleAPICalled` from `ConsoleMessage` (its text as one string argument), `exceptionThrown` for an uncaught error; new contexts on every commit (`executionContextsCleared`, then created). Page: `addScriptToEvaluateOnNewDocument`/`remove…`, `createIsolatedWorld`, `getLayoutMetrics`, `frameStartedLoading`/`frameStoppedLoading`, lifecycle `commit`. DOM: `resolveNode`, `describeNode`, `getBoxModel`, `getContentQuads`, `scrollIntoViewIfNeeded`, `querySelector(All)` (a node id stands for a remote object; the methods call functions on the node). `Target.setAutoAttach` (browser: a session per page target), `getBrowserContexts`, `getTargetInfo`, `Browser.getWindowForTarget`, `setDownloadBehavior`; the set-up calls that change nothing here (Emulation overrides, Network/Log/Fetch enable, …) succeed. Runtime methods need a page session | Playwright's `connectOverCDP` (tested with Microsoft.Playwright 1.64.1: connect, new page, goto, click, evaluate, console, screenshot) |
| 9.19 Cdp | isolated worlds | an isolated world is its own execution context id on the page's one realm (no separate global), as Playwright needs only the context | the ticket allowed a separate realm "if Playwright needs them"; it does not |
| 9.19 Cdp | own user agent | `CdpServerOptions.UserAgent` (default: the engine's own identity, `UserAgents.Own(new UserAgentOptions())`); the headless `serve` passes the own identity of `HeadlessEngine.UserAgent`, so `Browser.getVersion`, `/json/version` and the HTTP `User-Agent` header are one string (#1274, section 9.71) | #1177, #1274 |
| — | — | open: an async function evaluated through Playwright (`page.evaluate(async () => …)` with a timer inside) does not answer yet; awaited promises over raw CDP do | follow-up |

### 9.41 Origin model and CORS (#1191)

| Section | Was | Now | Why |
|---|---|---|---|
| 2 Primitives | only `CdpTarget.Origin` as a string helper | `Origin` next to `Url`: tuple (scheme, host in lower case, port or null for the default) or opaque (same origin only with itself, serialized "null"); `Url.Origin` is a tuple for http, https, ws and wss, else a new opaque origin (data:, file: as in Chrome, about:); `Document.Origin` is the URL's origin unless the engine sets another | ticket #1191 |
| 6 | — | new library `ManagedWebEngine.Security` (→ Dom, Net.Abstractions, no package), used by Core: `Sites.IsSameSite` (schemeful, registrable domain from `PublicSuffixes`, which already lived in Net.Abstractions and is shared, not copied), `ReferrerPolicy` and `Referrers` (token and header parsing, `Compute`), `Cors` (safelisted methods and request headers, `NeedsPreflight`, `Check`, `CheckPreflight`, `ExposedHeaders`), `CorsPreflightCache` (per origin, URL and credentials; max-age default 5 s, at most 2 h). `DependencyRuleTests` checks its references | ticket #1191 |
| 4.1 | `HttpRequest(Url, Method, Headers)` with Body, Timeout, Destination, Proxy | also `Mode` (`RequestMode`: NoCors, Cors, SameOrigin, Navigate), `Credentials` (`RequestCredentials`: Include, SameOrigin, Omit), `Origin` and `Referrer` (strings or null). The transport sends `Origin` and `Referrer` as the Origin and Referer headers and carries the rest; the policy lives in Core and Security. The network process's wire carries all four. Contract test in `HttpTransportContract` (also through the IPC proxy) | ticket #1191 |
| 4.8 | `DocumentRequest.Credentials` (`Func<Url, bool>`) | removed: `ResourceLoader.LoadAsync` takes a `RequestPolicy` (origin, mode, credentials mode, referrer URL and policy). Per hop: same-origin mode may not leave the origin; the response tainting moves from basic to cors (cors mode) or opaque (no-cors) at the first cross-origin hop and stays; cookies by the credentials mode (same-origin: only while basic); Referer by the referrer policy; Origin for cors requests and methods other than GET and HEAD; a preflight (OPTIONS, no cookies) for a cors request that is not simple unless the preflight cache allows it; the CORS check on every response of a cors request, redirects included; a redirect from a cross-origin URL to another origin taints the origin (Origin "null" from then on). `LoadedResource.Tainting` tells basic, cors and opaque apart. Document navigations carry no policy (no Origin, no Referer) | ticket #1191 |
| 4.8 | no Referer, no Origin | the document's referrer policy: `<meta name=referrer>`, else the `Referrer-Policy` header of its response, else its parent's for about: documents, else strict-origin-when-cross-origin; a `referrerpolicy` attribute of img, script and link wins | ticket #1191 |
| 4.8 | every subresource no-cors | fetch and XMLHttpRequest are cors requests (a script sees only the exposed headers of a cors response; a denied one is a network error); module scripts and their imports cors with same-origin credentials; img, script and link with `crossorigin` cors (`use-credentials`: include, else same-origin); **fonts cors with same-origin credentials, so a cross-origin font without `Access-Control-Allow-Origin` no longer loads, as in browsers**; everything else no-cors, which still renders an opaque response. An image URL loads once per document with the CORS settings of its first img element (the image cache holds one image per URL) | ticket #1191 |
| 4.8 | — | the engine's own pages (error page, crashed frame) get an opaque origin and the default referrer policy, never the parent's origin or an earlier response's policy | review of #1191 |
| 4.8 | — | about:blank and about:srcdoc documents of a nested context inherit the origin and the referrer policy of their parent's document | ticket #1191 |
| — | — | not done: `mode: 'no-cors'` of fetch (the script request carries no mode, so every fetch is cors: stricter, never more open), opaque origins of sandboxed iframes (#1185 not merged), SecurityError on cross-origin `contentWindow`/`contentDocument` (#1185 and #1170 not merged), Origin and Referer of form submissions and iframe navigations, the vendored WPT `fetch/api/cors` subset (its pages need wptserve's Python handlers and a second host, which the static WPT runner does not serve) | follow-up |
| 8 | — | `tests/ManagedWebEngine.Security.Tests` (origins, same-site, every referrer policy, CORS logic, preflight cache) and `CorsTests` in Core.Tests (the loader against two local servers: allowed, denied, preflight and its cache, credentials, exposed headers, a redirect to another origin with the tainted origin, no-cors and same-origin modes); `FetchTests` reads an allowed and a denied cross-origin response from a page; `EndToEndTests` renders a page with a web font and an `<img crossorigin>` from a second server, each once allowed and once refused (screenshot `security/cors-fonts-and-images.png`) | ticket #1191 |

### 9.42 The host's URL check (#1194)

The engine ships only the contract; the host fills it in (Vandle: Google Safe Browsing, closed source, its keys and terms of use) or leaves it empty. The repository has no implementation, only the test double `ScriptedUrlCheck` (`tests/ManagedWebEngine.TestDoubles`), which runs the contract tests (`Contracts.Tests/Security/UrlCheckContract.cs`).

| Where | Sketch | Code | Why |
|---|---|---|---|
| 6 | — | new contract `src/Security/ManagedWebEngine.UrlCheck.Abstractions` (namespace `ManagedWebEngine.UrlCheck`, no references, no package): `IUrlCheck.CheckAsync(string url, CancellationToken) → ValueTask<UrlVerdict>`, `UrlVerdict { Safe, Malware, Phishing, UnwantedSoftware, Unknown }` | own types only; the URL as an absolute string so the Avalonia control can name the contract without the DOM assembly |
| 4.8 Core | — | `EngineServices.UrlCheck` (optional). Before the document request of every top-level and iframe navigation to an `http`/`https` URL, the navigation waits for the verdict, at most **2 s** (`BrowsingContext.UrlCheckTimeout`). Timeout, `Unknown`, `Safe` and a check that throws load the document (**fail open**); a timeout or exception also writes a warning console line. Other schemes (`file:`, `about:`, `data:`, srcdoc) are not checked. Every redirect target of the document request is checked the same way before it is requested (`ResourceLoader.LoadAsync`'s `beforeRedirect`), so a short link or an open redirect to a flagged URL shows the warning page for the target. Without a check nothing waits | the ticket; a check before each request, not in parallel with it, so a flagged site is never contacted |
| 4.8 Core | — | a dangerous verdict reports `NavigationFailed` with the new `NavigationError.UnsafeUrl` (top level) and commits the engine's warning page (`UrlWarningPage.cs`, red, with the threat, the URL, "Back to safety" and "Continue anyway") instead of the document; the URL is not requested | like the error page, so hosts keep their history entry and address |
| 5 | — | the buttons are links to `about:unsafe-url-back` and `about:unsafe-url-continue`, acted on only while the frame shows its warning page. "Continue anyway" → engine message `UnsafeUrlContinueRequested(Page, Url, UrlThreat)`; the host decides and answers with host message `ContinueToUnsafeUrl(Page, Url)`: every frame showing the warning for that URL loads it without asking the check again, the top level under the blocked navigation's id (a flagged redirect target with GET). "Back to safety" in the top-level frame → engine message `UnsafeUrlBackRequested(Page, Url)`: the host leaves the page (the web view goes back, or replaces the entry with about:blank when there is none before it); in an iframe the frame shows about:blank itself | the ticket: continuing goes through the host; only the host knows its position in its history (`SetHistoryLength` gives the length only) |
| 5 | — | new enum `UrlThreat { Malware, Phishing, UnwantedSoftware }` in Host.Abstractions | Host.Abstractions references nothing, so it cannot use `UrlVerdict` |
| Host.Avalonia | — | `WebView.UrlCheck` (an `IUrlCheck` the host's composition root passes as `EngineServices.UrlCheck`; the view holds no engine) and the event `UnsafeUrlContinueRequested` (Handled: the host decides; otherwise the view sends `ContinueToUnsafeUrl`) | the ticket |
| — | — | open: out of process (renderer program) and in site-isolated remote frames the host's check does not reach the engine, as `IUrlCheck` is not carried over the process boundary; only an in-process engine (the demo's `DemoEngine.Start(urlCheck)`) uses it | the ticket names the composition root only |

### 9.43 Dedicated workers and postMessage (#1197)

| Where | Sketch | Code | Why |
|---|---|---|---|
| plan, project list | `ManagedWebEngine.WebApi.Workers` | no such project: the worker runtime lives in Core (`DedicatedWorker`, `ScriptRunner.Workers.cs`, `ScriptMessagePort`), as it reuses Core's `EngineThread` and `ScriptRunner`, and section 6 forbids an implementation project to reference Core | #1197 |
| 3.3 Script | flat values and `ScriptFunction` only | structured clone in the contract: `IScriptRealm.Serialize(value, transfer)` gives a `StructuredData` (own neutral graph: null, `ClonedUndefined`, bool, double, string, `BigInteger`, `ClonedObject`, `ClonedArray`, `ClonedDate`, `ClonedRegExp`, `ClonedMap`, `ClonedSet`, `ClonedArrayBuffer`, `ClonedTypedArray`, transferred `IScriptMessagePort`s; a shared or cyclic object is one instance), `IScriptRealm.Deserialize(data, options)` recreates it in another realm (also on another thread). Transferred ArrayBuffers are detached in the sender (`ArrayBuffer.prototype.transfer`); functions, symbols, DOM nodes and every other host object throw a `DomException` named `DataCloneError`. DataView, Error objects and the primitive wrapper objects are not cloned yet. IndexedDB (#1196) reuses it | HTML StructuredSerializeWithTransfer |
| 3.3 Script | — | `ScriptRealmOptions.Worker` (`ScriptWorkerScope(port, name)`): a worker's global scope without document: `self` (no `window`), `name`, `postMessage`, `onmessage`, `close`, `importScripts`, the event interfaces (global interface `DedicatedWorkerGlobalScope`) and the network interfaces (`fetch`, `XMLHttpRequest`, …). `ScriptRealmOptions.Cancellation`: canceled, the running script stops at once as a limit ("The script was terminated.") | `terminate()` stops a busy loop |
| 3.3 Script | — | `IScriptHost.StartWorker(url, ScriptWorkerOptions(Module, Name), onError)` → `IScriptWorker` (`Port`, `Terminate()`), `CreateMessageChannel()`, `StartPort(port, onMessage)` (null pauses), `ImportScript(url)`, `CloseWorker()`, all with default bodies for hosts without workers; `ReportError(error)` (an uncaught error of a listener the realm called, by default the console line it was before, in a worker also the error event at the Worker object). `IScriptMessagePort.PostMessage(StructuredData)`/`Close()` are thread-safe; a message callback gets the `StructuredData` through `IScriptRealm.Invoke` | Worker, MessageChannel, MessagePort, MessageEvent, ErrorEvent |
| Core | one engine thread | every worker has its own `EngineThread` (no rendering) and its own `ScriptRunner` with a realm from the page's `IScriptEngine`, the page's script limits, timers and microtasks. Messages are tasks on the receiving thread, in order. Its main script, its imported modules (resolved as URLs: a worker has no import map), `importScripts` (the worker's thread waits, at most the time left of its script's limit) and its `fetch`/XHR start on the page's engine thread through the page's loader; console lines and uncaught errors are posted to the page: the console names the worker's script URL, the error fires an `ErrorEvent` at the Worker object. A worker ends with `terminate()`, `close()` or its document | contracts.md Q1 a: the DOM stays single-threaded |
| 4.2 Net | "engine threads of all pages" | thread safety: the cookie store and the HTTP cache are safe for concurrent use (both lock); a worker's requests still start on the page's engine thread, because the loader's own state belongs to it. The `ICookieStore` comment says so | #1197 |
| Core | HTML: worker scripts only same-origin (and `data:`/`blob:`) | a worker script, its modules and `importScripts` load from any origin the loader can load (a `file:` URL only from a `file:` page), as `fetch` does: the same-origin check comes with the epic Security | #1197 |
| Core | — | a message already handed to the receiving thread whose task has not run when its port is paused or transferred goes back to the port's waiting messages, in order, and arrives in the realm the port went to | HTML moves a port's queued messages with it |
| — | `window.postMessage` between the page and its same-process iframes (if #1185 is merged) | done for the in-process engine: a frame posts to `parent`/`top` (#1287), the page to `iframe.contentWindow` or `frames[i]` (#1324), same-origin or not; not for a frame in another renderer (site isolation), see 9.81 | #1287, #1324 |

### 9.44 WebSockets (#1198)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.1 Net | no WebSocket transport | `IWebSocketTransport.ConnectAsync(WebSocketRequest, CancellationToken)` returns `IWebSocketConnection`: `WebSocketRequest(Url)` with `Subprotocols`, `Headers` (handshake headers) and `ProxyRoute? Proxy`; the connection has `Subprotocol`, `Extensions`, `ResponseHeaders` (of the 101), `SendAsync(WebSocketMessageType Text/Binary, bytes)`, `ReceiveAsync` (whole messages; a `Close` message with `CloseCode` (null: none) and `CloseReason` ends it, whoever started the closing handshake), `CloseAsync(int? code, reason)`; disposing aborts. Failures (no 101, unknown subprotocol, refused, lost) are `NetException`s. Own types only | the plan puts WebSockets in WebApi; the network contract had no WebSocket transport |
| 4.1 Net | cookies in the transport | the transport stays cookie-free, as the HTTP transport: Core sends the `Cookie` header of `ICookieStore` (for the http/https equivalent of the URL, as a subresource of the document) and the document's `Origin`, and stores the handshake response's `Set-Cookie` headers | one cookie policy for every request; works unchanged through the network process |
| 4.1 Net.HttpClient | — | `ClientWebSocketTransport` on `ClientWebSocket`: the route as `ClientWebSocketOptions.Proxy` (`ProxyRouteWebProxy`, so loopback and the bypass list connect directly; ws: through an HTTP proxy is a CONNECT tunnel), no system proxy without a route, the User-Agent Core sets on the handshake (the composition root's own identity, `ClientWebSocketTransport.UserAgent`, only as fallback, #1274), 30 s for the handshake, no per-message deflate (ClientWebSocket's default). ClientWebSocket cannot send a close frame without a code: a close without one sends 1000 | ticket #1198 |
| 5.3, 9.34 | — | the network process serves WebSockets too: wire kinds `WebSocketConnect`, `WebSocketSend`, `WebSocketClose` (renderer to network process, in order per connection) and `WebSocketOpened`, `WebSocketMessage`, `Failed` back; `Cancel` aborts a connection. `NetworkClient.WebSockets` is the renderer's proxy, `NetworkServer.ServeAsync` takes the transport (`webSockets`), the network program passes `ClientWebSocketTransport` | out-of-process renderers (and the sandbox, which forbids sockets) get WebSockets through the network process like every other request |
| 4.8 Core | — | `EngineServices.WebSockets` (optional; without it every connection fails); the headless host, the demo and the renderer program wire it in. The connection goes through the proxy of the page's current navigation (#1159). Each document's runner keeps its connections and aborts them when the document goes (navigation, closed page) without events | proxy per page; no connection outlives its document |
| 3.3 Script | — | `IScriptHost.OpenWebSocket(url, protocols, ScriptCallback onEvent)` returns `IScriptWebSocket` (`Send(text, bytes)`, `Close(code?, reason)`); the host invokes `onEvent` as tasks of their own on the engine thread: ("open", protocol, extensions), ("message", "text"/"binary", data as text or binary string), ("sent", bytes), then ("error", text) for a failed or lost connection and ("close", code, reason, wasClean) once (1005 for a close frame without code, 1006 after a failure) | events on the engine thread, never inside the constructor's call |
| 3.3 Script.Jint | — | `WebSocket` in `NetworkBindings` (realms with a document): `url`, `readyState` and its constants, `protocol`, `extensions`, `binaryType` (`blob`/`arraybuffer`, other values ignored), `bufferedAmount` (bytes queued until the host reports them sent; after `close()` sends only count), `send` (string, Blob, ArrayBuffer, views), `close`, `onopen`/`onmessage`/`onerror`/`onclose`; `MessageEvent` and `CloseEvent`. Errors as in browsers: `SyntaxError` for an invalid URL, another scheme (http/https become ws/wss), a fragment, an invalid or duplicated subprotocol and a reason over 123 bytes; `InvalidStateError` for `send` while connecting; `InvalidAccessError` for a close code other than 1000 or 3000-4999; `close()` while connecting fails the connection (error, then close 1006). No same-origin or CSP check (epic Security) | ticket #1198 |
| 8 | — | `WebSocketTransportContract` (in process and through the network process) against a local Kestrel echo server (`Net/LocalWebSocketServer.cs`): text, binary and a 200 kB message, close codes both ways, subprotocol negotiation, handshake headers, refused handshake, unreachable server, through an HTTP proxy (CONNECT tunnel) and directly; `ScriptEngineContract` for the event order and the errors; `WebSocketTests` in Core.Tests on a real page (events in order, cookies, a failed connection, the page's proxy) | acceptance criteria |
| — | — | out of scope: WebTransport, the WebSocketStream API, per-message deflate | ticket #1198 |

### 9.45 Canvas 2D on Skia (#1200)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.6 Paint | display list only | `ICanvas2DBackend.CreateSurface(width, height, IFontSystem, ITextShaper)` and `ICanvas2DSurface` (Canvas.cs): `Fill`, `Stroke`, `Clip`, `ClearRect`, `DrawText`, `MeasureText`, `DrawImage(Bitmap, source, destination)`, `GetImageData`/`PutImageData` (RGBA straight alpha), `Snapshot` (BGRA premultiplied `Bitmap`), `EncodePng`, `IsPointInPath`/`IsPointInStroke`, `Save`/`Restore`/`Reset`. Own types: `CanvasPath` of commands (move, line, quadratic, bezier, arcTo, ellipse/arc, rect, roundRect, close, addPath with a matrix), `CanvasDrawState` (transform, style, globalAlpha, the 26 `CanvasCompositeOperation`s, line width/cap/join/miter, dash and offset, shadow, `CanvasFont`, text align/baseline/direction, image smoothing), `CanvasStyle` (`CanvasColor`, linear, radial (two circles) and conic gradients, `CanvasPattern` with repeat and matrix), `CanvasTextMetrics`. The surface keeps only the clip; the context's state comes with each call | the ticket put the contract next to the display list; no Skia type crosses it |
| 4.6 Paint.Skia | — | `SkiaCanvas2DBackend`/`SkiaCanvas2DSurface`: a raster `SKBitmap`; a composite operation other than source-over draws into a layer composited with the operation over the clip, so the unbounded operators (copy, source-in, source-out, destination-in, destination-atop) clear outside the shape; shadows are drop-shadow image filters (offset and blur mapped back through the transform, as they ignore it); text shaped by the page's `ITextShaper` and drawn as glyph runs of its faces (synthetic bold/oblique as the paint backend); PNG by Skia's encoder | — |
| 6 | Script.Abstractions → Dom | Script.Abstractions → Dom, Paint.Abstractions | `IScriptHost.GetCanvas2D(canvas)` hands the bindings the canvas's surface (default null: getContext returns null), `CanvasDrawn(canvas)`, `GetCanvasImageSource(element)` (decoded img, a vector image rasterised at its natural size, or a canvas's snapshot), `ParseCanvasColor(text)` (the CSS parser's colour) |
| 4.5 Layout | canvas laid out as an ordinary element | a `ReplacedBox` with the natural size of its width and height attributes (rules for non-negative integers, 300×150 by default), the bitmap's `ImageId` once drawn; fallback content is never rendered | HTML §4.12.5 |
| 4.8 Core | — | `EngineServices.Canvas`; `CanvasElements` keeps one surface per canvas element (created on getContext, created anew when width or height changed); before a frame a drawn canvas's snapshot replaces its bitmap in the image cache under a per-element id (`ImageCache.SetElementImage`), so the existing `DrawImage` paints it. A frame asked for only by drawn canvases keeps the last layout (`RenderingPipeline.LayOut(…, reuseLayout)`); every frame is still rastered whole until the compositor (#1201) | no new display item, no layout for drawing |
| 3.3 Script.Jint | — | `CanvasBindings`: the interfaces in JavaScript on a few native operations (as the network bindings): HTMLCanvasElement `getContext('2d')` (the same context each time; other ids null), `toDataURL` (PNG; `data:,` for an empty canvas), `toBlob` (PNG Blob in a task); setting width or height, also to the same value, resets bitmap and context. CanvasRenderingContext2D with state and save/restore stack, transforms, paths (points of the current path are transformed when added), fill/stroke/clip with fill rules, isPointInPath/Stroke, line styles and dashes, gradients and patterns, shadows, globalAlpha, composite operations, fillText/strokeText/measureText (font shorthand parsed, sizes relative to 10px), drawImage (3, 5 and 9 arguments) from img, canvas and ImageBitmap, createImageData/getImageData/putImageData. Path2D (copy, SVG path data, addPath), ImageData, CanvasGradient, CanvasPattern (setTransform), TextMetrics, ImageBitmap and `createImageBitmap` (img, canvas, ImageBitmap, ImageData, with a crop rectangle) | — |
| — | — | not done: OffscreenCanvas, WebGL and WebGPU contexts, `ctx.filter`, canvas in workers (out of scope); `letterSpacing`/`wordSpacing`/`fontKerning` of the context, `currentcolor` (black), `image/jpeg` and `image/webp` for toDataURL (PNG instead, as the spec allows), the colour of the canvas's `direction: inherit` comes from the nearest `dir` attribute | follow-up |
| tests/data/wpt | — | the `html/canvas/element` subset (compositing, conformance requirements, drawing images and rectangles, fill and stroke styles, line styles, path objects, pixel manipulation, shadows, text, canvas state, transformations; README) at the vendored commit: its 32 reftests run in the default reftest run, its 946 testharness.js pages in the nightly run of all pages. Today every testharness.js page of the engine ends in a harness error, these as the `dom/events` ones: testharness.js walks `window.parent`, which the window bindings do not have yet | the acceptance criterion "if #1178 exists, vendor a WPT html/canvas/element subset" |
| Core | — | a canvas that gets (or loses) its id in the image cache after the last layout (getContext in a timer, after fetch, on a click) makes the frame lay out again; only canvases shown in a document of the page keep a bitmap in the image cache, surfaces live as long as their element (`ConditionalWeakTable`) | review of #1200 |

### 9.46 The compositor: layers and external surfaces (#1201)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.6 Paint | the display list is drawn by the paint backend as it is | the compositor contract lives in `Paint.Abstractions` (no own abstraction project): `ICompositor.Composite(DisplayList, IRenderSurface, devicePixelRatio, IPaintResources, ISurfaceProvider?)` returns a `CompositedFrame(Holes)`. `DisplayList.Layers` holds `CompositorLayer(LayerId, Items)` with `Bounds` (the border box, for transform-origin), `Transform` (null: none), `Opacity` and `Clip` (null: none); a `DrawLayer(LayerId)` item stands in the list (or in another layer) where the layer is drawn, so its z-order is its place in paint order and the clips and transforms around it apply. The compositor draws a layer as clip, transform, opacity around its items, exactly the items the paint phase emits for a stacking context without layers | the plan's `ManagedWebEngine.Compositor`; pixel-identical frames |
| 4.6 Paint | — | external surfaces: `DrawSurface(SurfaceId, Destination)` (destination rect = place and size, CSS px); the compositor asks the `ISurfaceProvider` for the surface's current `Bitmap` at composition time and draws it as an image (ids below Core's image ids); no pixels: nothing is drawn. `Protected` surfaces (content that never reaches the engine) draw nothing and come back as `SurfaceHole(SurfaceId, Rect)`: the bounding box after the transforms and rectangular clips around it, viewport CSS px | canvas bitmaps and video frames update without a new paint; DRM frames never pass through Skia |
| 4.5.4 Layout | `IPaintPhase.BuildDisplayList` without layers | `BuildDisplayList(…, scrollOffsets, IReadOnlyDictionary<Node, LayerId>? layers)`: a stacking context of an element in `layers` (not an inline box) paints into its own layer; its transform and opacity become the layer's properties, a `DrawLayer` takes its place. An element with a second stacking context fragment inside the first (a table: wrapper and grid share the element and its transform) gets no layer: it is painted inline as without layers, and its changes always paint. The compositor keeps the first layer of an id that appears twice. `UpdateLayers(DisplayList previous, IReadOnlyDictionary<LayerId, ComputedStyle> styles)` returns the list with the layer properties of the new styles, or null when a change needs a new paint (a layer not in the list, a transform that appears or goes, opacity reaching or leaving 1). Both have defaults (no layers; always null), so other paint phases keep working | the split belongs where stacking contexts are known |
| 4.8 Core | paint-only animation frames ran the paint phase on restyled fragments | `EngineServices.Compositor` (required; the composition roots pass `new LayerCompositor(paint)` with the same `SkiaPaintBackend`). The rendering pipeline gives a layer to every element whose last paint-only change touched only transform, translate, rotate, scale, transform-origin or opacity (that is, a running transform or opacity animation or transition); the next frames whose changes are only these values on elements with a layer, for the same viewport, scale, scroll, scroll offsets and selection and without the inspector's highlight, are composited from the last display list with `UpdateLayers`, without the paint phase. The pipeline collects what every layout since the last frame changed (a script that reads layout lays out between two frames): a layout that ran, or a change of anything but these values, makes the next frame paint; the new layer styles of several layouts add up, the latest wins. The fragments are still restyled (hit testing sees the new transform). A page with iframes always paints (the nested documents are painted into its display list). Vector images in layers are rasterised as before | frames without a new paint for transform/opacity animations |
| 4.8 Core | — | `RenderTimings.CompositedFrames`: the frames of the navigation composited without the paint phase (their paint time is 0) | the test hook of the ticket |
| 5.2 Host | — | `FrameReady.Holes`: `FrameHole(Surface, X, Y, Width, Height)` in frame pixels (rounded outwards, inside the frame); empty for almost every frame. The engine paints the page beneath a hole; the host draws the OS surface over it. No host draws them yet, and the process manager's composited frames of cross-site iframes (#1218) carry the top frame's holes only | the host message for protected content; OS surfaces are the Media backends' work |
| — | — | not in #1201: layers cached as bitmaps and GPU compositing (the CPU compositor redraws every layer's items, which is what keeps it pixel-identical), OS surface implementations, canvas and video elements that register surfaces, layers for fixed and sticky content (scrolling paints anyway, so they bring nothing yet) | the ticket's scope |

### 9.47 Console and Network in the inspector (#1211)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 5.1 | — | host messages `SetNetworkEnabled(Page, bool)` (the network events of the page on or off; off drops the kept bodies) and `GetResponseBody(Page, RequestId, NetworkRequestId)` | the events are sent only while a host asked for them, as the ticket says |
| 5.2 | — | engine messages `NetworkRequestStarted` (id unique in the page, method, URL, `NetworkResourceType` Document/Stylesheet/Script/Image/Font/Fetch/Other, initiator = the URL of the asking document, empty for a navigation, Unix time in ms), `NetworkResponseReceived` (URL after redirects, status, status text, MIME type, headers as `NetworkHeader[]`), `NetworkRequestFinished` (body size in bytes, `WaitMs` to the response headers of the last hop, `DurationMs` to the end of the body), `NetworkRequestFailed` (error text, `Cancelled`, `DurationMs`), `ResponseBody` (answer with `Found`, MIME type and the bytes) | the Network tab and the CDP Network domain |
| 4.8 Core | — | `ResourceLoader` reports every load to the page's `NetworkLog` (one per page, shared by its browsing contexts): one request per `LoadAsync`, redirects included (the response is that of the last hop); http, https, file: and data: alike; a fresh cache hit counts as a response. While the events are on the log keeps each finished body in memory for `GetResponseBody` (until they are switched off) | the loader is the one place every request of a page passes |
| 5 Ipc | — | the renderer process manager keeps `SetNetworkEnabled` for a restarted renderer, like the inspector state | a crash does not silently stop the events |
| 6 DevTools | — | `DevToolsView` has three tabs: Elements (as before), Console (`ConsoleMessage` lines filtered by level, a source link per line that raises `SourceLinkClicked(Url, Line)` for the host, which shows sources; an input line with history (Up/Down) that sends `EvaluateScript` in the object group "console"; objects of a result expand through `GetRemoteProperties`; Clear releases the group) and Network (a table in start order with name, method, status, type, size and time, a filter by type, Preserve log (otherwise `NavigationStarted` clears the table), Clear, and a detail pane with general data, timing, response headers and the response as text or image through `GetResponseBody`). Opening the inspector sends `SetNetworkEnabled(true)`, closing it `false` | the ticket |

Done in 9.89 (#1309); was: the CDP server does not map the network events to the CDP Network domain yet (its `Network.enable` still succeeds without events); that needs `requestWillBeSent`/`responseReceived`/`loadingFinished`/`loadingFailed` and `Network.getResponseBody` on top of these messages, a follow-up. The request headers are not reported (the loader adds cookies per hop); requests of documents in other processes (site isolation) show under their own frame page, not in the inspector of the top-level page. Throttling, request blocking, HAR export and the debugger are out of scope.

### 9.48 Content Security Policy (#1192)

| Section | Was | Now | Why |
|---|---|---|---|
| 6 Security | origin, same-site, referrer and CORS logic | also `ContentSecurityPolicy.cs`: `CspPolicy.ParseHeader` (one policy per comma, enforced or report-only, Chrome's warnings for unknown and duplicate directives), `CspPolicy.ParseMeta` (one policy, without frame-ancestors, report-uri and sandbox), and `CspList` (the document's policies) with `CheckFetch(CspFetch, url, self, nonce, parserInserted, redirected)` (a nonce of the asking element, a script or a linked style sheet, matches any directive) by effective directive and fallback list (script-src-elem, style-src-elem, img-src, font-src, connect-src, media-src, frame-src → child-src, worker-src → child-src → script-src, object-src, each → default-src), `CheckInline` (script, event handler attribute, style, style attribute: nonces, sha256/384/512 hashes, 'unsafe-inline' only without nonce or hash, 'unsafe-hashes', 'strict-dynamic'), `CheckEval` ('unsafe-eval'), `CheckBaseUri`, `CheckFormAction`, `CheckFrameAncestors` and `Upgrade` (upgrade-insecure-requests). Source expressions: 'self' (with secure upgrades of the same host), '*', scheme sources, host sources with wildcard host, port and path (paths ignored after a redirect), 'none'. A `CspResult` says whether an enforced policy blocks and carries one console message per violation, worded as Chrome words them, report-only ones with "[Report Only] " | ticket #1192 |
| 3.6 Script | — | `IScriptHost.CheckStringCompilation()` (null allows; else the message of the `EvalError` that eval and the Function constructors throw; Jint: a `Host` whose `EnsureCanCompileStrings` asks it) and `IScriptHost.AllowsEventHandlerAttribute(Element, source)` (false: the handler stays null and never runs). Both default to allow. Contract tests in `ScriptEngineContract` | the ticket: "a Jint option or a hook through the Script contract" |
| 3.5 Css | — | `IStyleEngine.SetStyleAttributeFilter(Document, Func<Element, string, bool>?)`: the cascade applies a style attribute only while the filter allows it (default: no filter). Contract test in `StyleEngineContract` | CSP style-src-attr; the style engine reads style attributes itself |
| 4 Core | — | each shown document gets its CSP list: the `Content-Security-Policy` and `-Report-Only` headers of its response plus the `<meta http-equiv="Content-Security-Policy">` elements that are children of its head (a report-only meta is ignored with Chrome's warning); about:srcdoc and about:blank documents of nested contexts inherit the parent's list and add their own meta policies; the engine's own pages have none. Checkpoints: inline and external scripts (nonce of the element), module imports and worker scripts, inline event handlers, eval and Function, style elements, linked and imported style sheets, style attributes (checked once per element and text), images (img and backgrounds), fonts, fetch and XMLHttpRequest (a refused request is a network error), WebSockets, iframe documents (frame-src; a refused frame stays about:blank), form submissions (form-action), the base element (base-uri; a refused one is ignored) and frame-ancestors of a nested document's response (refused: the engine's error page in the frame). The final URL after a redirect is checked again. Every violation is a console error; report-only policies only log. No reports are sent | ticket #1192 |
| — | — | not done: a meta policy applies to the whole document, also to the elements before it (the engine processes the parsed document as a whole); frame-ancestors of a cross-site frame in another process (site isolation); a policy of its own for workers (a worker's realm is not checked for eval); CSSOM changes through `element.style` count as style attribute changes; object, embed and media elements load nothing yet, so object-src and media-src are parsed and matched but have no checkpoint; reporting (report-uri, report-to), Trusted Types and the sandbox directive are out of scope | follow-up |
| 8 | — | `ContentSecurityPolicyTests` in Security.Tests (parsing, meta limits, every kind of source expression, fallbacks, nonces, hashes, 'strict-dynamic', eval, base-uri, form-action, frame-ancestors, upgrade-insecure-requests) and `CspTests` in Core.Tests (local pages: a blocked inline script, a nonce allows and blocks, inline handler blocked, eval and Function blocked, a cross-origin image blocked and never requested, report-only only logs, a meta policy, connect-src and base-uri with the refused base element ignored, a srcdoc frame with inherited and own meta policies); the reference page `security/csp.html` (a meta policy: probes for nonce and plain style elements, a style attribute, nonce and plain scripts, an inline handler, eval, and an own and a foreign image; every probe green when the policy works) gives the screenshot `screenshots/security/csp.png` and a page testers open | ticket #1192, review |

### 9.49 Web storage and document.cookie (#1195)

| Where | Sketch | Code | Why |
|---|---|---|---|
| plan, project list | `ManagedWebEngine.WebApi.Abstractions`, `ManagedWebEngine.WebApi.Storage` | new contract `src/WebApi/ManagedWebEngine.WebApi.Abstractions` (namespace `ManagedWebEngine.WebApi`, no references, no package): `IStorageBackend.Open(string origin)` → `IStorageArea` (`Origin`, `Quota`, `Usage`, `Keys` in the order first set, `Get`, `Set` (false and no change beyond the quota), `Remove`, `Clear`), `StorageQuota` (`DefaultBytes` 5 MiB, `SizeOf` two bytes per UTF-16 code unit of key and value). `src/WebApi/ManagedWebEngine.WebApi.Storage`: `MemoryStorageBackend` and `FileStorageBackend(folder)` (one JSON file per origin, the origin escaped as the file name, written through a temporary file after every change) | the host fills the persistence (Vandle stores its data itself); the origin is a string (the serialized origin, `"file://"` for file: documents), so the contract needs no reference |
| 4.8 Core | — | `EngineServices.Storage` (optional; null: `localStorage` throws SecurityError). Areas are keyed by the document's serialized origin; every file: document shares `"file://"` (as in Chrome); other opaque origins have no storage (SecurityError). `sessionStorage` lives in memory per page and origin (shared by the page's frames). A change fires a storage event at every other document of the origin that sees the area: localStorage in every page of the engine, sessionStorage in the same page, each as a task of its own | the plan's per-origin storage on the origin model of #1191 |
| 3.3 Script | — | `IScriptHost.GetStorage(session)` → `IScriptStorage` (`Keys`, `GetItem`, `SetItem` false beyond the quota, `RemoveItem`, `Clear`), `SetStorageListener(callback)` (("local"/"session", key, old, new, url)), `GetCookie()`, `SetCookie(text)`; all with defaults, so other hosts are unchanged. Script.Jint: `StorageBindings` (JavaScript on native operations): `Storage` with getItem/setItem/removeItem/clear/key/length and named properties (a Proxy), QuotaExceededError, `StorageEvent`, `onstorage`, `document.cookie` | the bindings reach the areas only through the host, as fetch and WebSocket do |
| 4.1 Net | — | `CookieContext.FromScript` (and `CookieContext.Script(topLevelUrl)`): the store leaves out HttpOnly cookies, ignores a cookie with HttpOnly and one that would replace an HttpOnly cookie (RFC 6265bis "non-HTTP API"); carried over the network process's wire | the HttpOnly rules belong in the store, which alone knows the stored cookies |
| hosts | — | headless host (so the MCP server and the test browser) and the renderer program: `MemoryStorageBackend`; demo: `FileStorageBackend` under `%LOCALAPPDATA%/ManagedWebEngine/Storage` (`~/.local/share/...` on Linux) | the ticket |

Not done: out of process each renderer has its own in-memory localStorage, so pages in different renderer processes neither share items nor get each other's storage events. IndexedDB, the Cookie Store API and partitioned storage are out of scope.

### 9.50 Media contract, video and audio elements with controls (#1202)

| Where | Was | Now | Why |
|---|---|---|---|
| 6 | — | new contract project `ManagedWebEngine.Media.Abstractions` (no references, own types only), referenced by Core; in the dependency rule test's graph and in the public surface test | the ticket: one contract, two OS implementations (#1203, #1204) |
| Media | — | `IMediaBackend.CanPlayType(mime)` (`MediaSupport` No/Maybe/Probably) and `CreatePlayer(IMediaByteSource, IVideoFrameSink)`. The player is not opened by `CreatePlayer`: the caller subscribes to `EventRaised`, then calls `Load()` (so no event is lost). `IMediaPlayer`: `Play`, `Pause`, `Seek(seconds)`, `Rate`, `Volume`, `Muted`, `State` (Opening, Paused, Playing, Ended, Failed), `Duration` (NaN unknown, +∞ stream), `CurrentTime`, `Buffered` (`MediaTimeRange`s), `VideoSize`; events `MediaPlayerEvent(Kind)` (DurationChanged, MetadataLoaded, FirstFrameLoaded, CanPlay, CanPlayThrough, Progress, Waiting, TimeUpdate, SeekCompleted, Ended, Error with `MediaErrorKind` network/decode/not supported), raised on any thread. `IMediaByteSource` (MIME type, length once known, `ReadAsync(offset, buffer)`): the backend never fetches itself. `IVideoFrameSink.Present(VideoFrame)` (BGRA premultiplied, stride, presentation time) or `PresentSurface(MediaSurfaceHandle)` for protected content | the ticket's list |
| TestDoubles | — | `TestMediaBackend`/`TestMediaPlayer`: plays the format `MWETEST <w> <h> <seconds>\n…` (`video/x-mwe-test`, `audio/x-mwe-test` probably, `video/mp4` maybe), reads the header and the last 16 bytes (two ranged reads), generates solid frames whose colour depends on the time; time runs only with `Advance(seconds)`. `MemoryMediaByteSource`, `RecordingFrameSink` | contract and Core tests without an OS player |
| 8.1 | — | `MediaBackendContract` (abstract; the OS backends derive from it) with `TestMediaBackendContractTests` | — |
| 4.5 Layout | video/audio laid out as ordinary elements | `IMediaLookup` (Core) in `LayoutServices.Media`; video is a `ReplacedBox` with `Media` (`MediaBoxContent`): natural size of the video once a frame shows, else of the poster (`poster` resolved through `IImageLookup` like an img's `src`), else none (300×150); children never rendered. Audio is a 300×54 replaced box. Layout puts the poster `ImageFragment` (object-fit) and a `MediaFragment` (object-fit rectangle, state, the controls' time label shaped in the box tree builder) into the content box. `MediaControlsLayout` (Layout.Abstractions) is the controls' geometry, shared by paint and Core's hit test | — |
| 4.5.4 Paint | — | `MediaFragment`: `DrawSurface(SurfaceId)` into the object-fit rectangle, clipped to the content box (`Protected` for an OS surface: a hole), then the controls: a bar (bottom 40 px of a video, the whole audio box) with play/pause, the time ("m:ss / m:ss", "--:--" unknown), the timeline with buffered ranges and position, mute, volume and, for video, fullscreen; parts that do not fit (narrow boxes) are left out | — |
| UA sheet | — | `video { object-fit: contain }`, `audio:not([controls]) { display: none }`, `audio { width: 300px; height: 54px }` | HTML rendering §15.4.3 |
| 4.8 Core | — | `EngineServices.Media` (optional; without it every media element fails with error 4 and shows poster and controls). `MediaElements` (per page; `IMediaLookup`, `ISurfaceProvider` handed to the compositor) and `MediaElement` (HTML §4.8.11): network/ready state, load algorithm (abort, emptied), resource selection (`src`, else the first `<source>` whose `type` is empty or `CanPlayType` not ""), `preload=none` waits for `play()` (suspend), autoplay only while muted, play/pause/seek/volume/muted/rates, loop, ended, errors; with error 4 (no supported source, also without a backend) `play()` and the play button change nothing and the promise rejects with NotSupportedError (§4.8.11.8). Before each frame an element that left its document pauses (removal steps; one never inserted, `new Audio()`, plays on), and one whose document its context no longer shows (a replaced iframe document) stops its player and goes. The poster loads like an img without crossorigin (no-cors, credentials include), whatever the video's `crossorigin` says. State changes at once; events are queued as engine-thread tasks in the standard's order (loadstart, durationchange, loadedmetadata, loadeddata, progress, canplay, canplaythrough; play, waiting/playing; timeupdate, pause; seeking, timeupdate, seeked; timeupdate, pause, ended). The player's events are marshalled to the engine thread; those of an earlier load are ignored. The media elements of a document start after its parser-blocking scripts, before DOMContentLoaded, and do not delay the load event. `MediaByteSource`: every read a `Range: bytes=a-b` request through the context's `ResourceLoader` (proxy, cookies, cache, the element's CORS mode by `crossorigin`); until the first answer shows whether the server honours Range, reads go one at a time; a 200 (Range ignored, or a cached full response) is kept and served from memory, so such a resource is limited to what a byte array holds; the reads are cancelled with the element's load (a new load, the element's end). A new frame needs no layout (the compositor reads it from the surface); the first frame, metadata and time updates lay out again (poster to video, the controls' time) | the ticket |
| 4.8 Core | — | the controls: a left click (after the DOM events, unless the click was cancelled) that the hit test puts on a video or audio with `controls` is mapped by `MediaControlsLayout.HitTest` to a part: play/pause, seek to the fraction of the timeline, mute, volume, fullscreen | hit testing through `ILayoutEngine.HitTest` |
| 5.2 Host | — | `MediaFullscreenRequested(Page, Fullscreen)`: the fullscreen button asks the host (true, then false on the next press); the engine does not change its viewport; a frame page's request reaches the host as the top-level page's | "fullscreen as a host message" |
| 3.3 Script.Jint | — | `IScriptHost.GetMediaState`, `MediaCommand` (`ScriptMediaCommand`), `CanPlayMediaType`; `MediaBindings`: HTMLMediaElement's constants, `error` (MediaError), `src` (as before), `currentSrc`, `crossOrigin`, `networkState`, `preload`, `buffered`/`played`/`seekable` (TimeRanges), `load()`, `canPlayType()`, `readyState`, `seeking`, `currentTime`, `fastSeek()`, `duration`, `paused`, `defaultPlaybackRate`, `playbackRate`, `ended`, `autoplay`, `loop`, `play()` (a promise: rejected with NotSupportedError when no source is supported, else resolved), `pause()`, `controls`, `volume` (IndexSizeError outside 0..1), `muted`, `defaultMuted`; HTMLVideoElement `videoWidth`, `videoHeight`, `poster`; `new Audio(src)` | — |
| — | — | not done: inserting `<source>` does not restart the load by itself (`load()` or `play()` does; setting `src` does since #1205), `played` stays empty, `resize` is not fired, `requestFullscreen()` and the keyboard of the controls, dragging the timeline or volume (a click seeks or sets), media controls inside scroll containers or transforms are hit-tested at their unscrolled place; the composition roots of the hosts set no backend until #1203/#1204 | follow-ups |
| Media (#1205) | — | the segment mode of Media Source Extensions: `IMediaBackend.CanPlaySegments(mime)` and `CreateSegmentPlayer(IVideoFrameSink)` → `IMediaSegmentPlayer : IMediaPlayer` with `AddTrack(mime)` (an `IMediaTrackBuffer` per SourceBuffer; `NotSupportedException` for a type it does not take), `RemoveTrack`, `SetDuration`, `EndOfStream`. `IMediaTrackBuffer`: `MimeType`, `TimestampOffset`, `Buffered`, `AppendAsync(bytes)` (initialization or media segments, also split over appends; `InvalidDataException` if they do not parse, cancelled = abort), `RemoveAsync(start, end)` and `ResetParser()` (abort: a partly appended segment is dropped). The player's `Buffered` is the intersection of its tracks'; MetadataLoaded once every track has its initialization segment, FirstFrameLoaded/CanPlay once the position is buffered, Waiting when playback runs out of appended data, Ended only after `EndOfStream`; the duration is the page's, else the initialization segment's, else +∞, growing with the segments, and the end of the buffered ranges after `EndOfStream` | the ticket: "a source mode for appended segments" |
| Media (#1205) | — | GStreamer and Media Foundation: `SegmentedPlayer` (in the GStreamer project, linked as source into the Media Foundation one) parses fragmented MP4 (`video/mp4`, `audio/mp4`) in managed code and hands the backend's own byte-source player (appsrc of playbin; the Media Engine's byte stream) one fragmented MP4 snapshot of all tracks: the track IDs renumbered per SourceBuffer in tkhd, trex and tfhd (every buffer's init segment usually calls its track 1, as dash.js, Shaka and hls.js do), the moov merged (next_track_ID, duration in mvhd/mehd), the media segments in time order. Every media segment belongs to the initialization segment it was appended after; a different one (a quality switch) starts a new group, a snapshot takes per buffer only the group at its position, and playback reaching its end opens the next group's snapshot there; the same init segment appended again keeps the group. When playback reaches the end of a snapshot and more was appended, or a seek leaves it, a new snapshot opens at that position. A new segment replaces the buffered ones whose start it covers (neighbours overlapping by a few milliseconds, as audio and video of a muxed segment do, stay); `ResetParser` (abort) drops a partly appended segment. Limits: removal works on whole segments; nothing is evicted on its own (no QuotaExceededError, no automatic cleanup), and every snapshot copies the segments of its group, so memory and the cost of a reopen grow with a long stream until the page calls `remove()`; `CanPlaySegments` (so `MediaSource.isTypeSupported` and `addSourceBuffer`) answers by the container only: every `video/mp4` or `audio/mp4` type the backend's `CanPlayType` takes counts as supported, whatever its codecs parameter (GStreamer: maybe for any codecs, so also `av01` or `hvc1` without a decoder installed), so an adaptive player may pick a rendition the system cannot decode and fail instead of falling back to `avc1`. The track buffers change their segments and init segments only under the player's lock, which the backend's event thread (GStreamer's bus, Media Foundation's notify thread) also takes when it reads them on Ended and builds a new snapshot; `mode = 'sequence'` is kept but not applied; WebM segments are not taken. The ticket's background names Media Foundation's own MSE extension (`IMFMediaSourceExtension`); it is not used, both backends share the one managed path | one path for both backends, testable on Linux without an OS player |
| TestDoubles (#1205) | — | `TestSegmentPlayer`/`TestTrackBuffer`: segments are the lines `MWEINIT <w> <h>` and `MWESEG <start> <end>` (`TestMediaBackend.InitSegment`, `MediaSegment`); `Advance` plays within the buffered ranges, then Waiting or (after `EndOfStream`) Ended | — |
| 8.1 (#1205) | — | `MediaBackendContract` gets the segment mode (types, metadata and buffered range, playing across two segments with a seek to the end, waiting without end of stream, timestamp offset and remove, bytes that are no segment), each backend with its segments: the test backend's lines, GStreamer a fragmented QuickTime file of qtmux (Motion JPEG), Media Foundation its H.264 test video as fragmented MP4 of the sink writer (`MFTranscodeContainerType_FMPEG4`, a key frame every half second), generated at test time | — |
| 3.3 Script (#1205) | — | `IScriptHost.IsMediaSourceTypeSupported`, `CreateMediaSource(onEvent)` → `IScriptMediaSource` (`ReadyState`, `Duration`, `AddSourceBuffer(type, onEvent)` → `IScriptSourceBuffer` with `Updating`, `TimestampOffset`, `Buffered`, `AppendBuffer`, `Remove`, `Abort`; `RemoveSourceBuffer`, `EndOfStream(error)`), `CreateObjectUrl(source)` (a `blob:<origin>/<uuid>` URL), `RevokeObjectUrl`. `MediaBindings`: `MediaSource` (constructor, `isTypeSupported`, `sourceBuffers`, `activeSourceBuffers`, `readyState`, `duration`, `addSourceBuffer`, `removeSourceBuffer`, `endOfStream`, `onsourceopen`/`onsourceended`/`onsourceclose`), `SourceBuffer` (`mode`, `updating`, `buffered`, `timestampOffset`, `appendBuffer`, `remove`, `abort`, `onupdatestart`/`onupdate`/`onupdateend`/`onerror`/`onabort`), `SourceBufferList` (length, index, `onaddsourcebuffer`/`onremovesourcebuffer`), `URL.createObjectURL(mediaSource)` and `URL.revokeObjectURL`, with the standard's InvalidStateError, NotSupportedError and TypeError checks | — |
| 4.8 Core (#1205) | — | `Document.MediaSrcChanged` (Dom): setting or changing the `src` attribute of an HTML video or audio element runs its load algorithm (set by the browsing context once the document is parsed; the document's load starts only the elements no script loaded already), so a MediaSource attaches also when a player sets `src` after the load. `MediaElements.ObjectUrls`: a media element whose selected URL is a `blob:` URL of an unattached MediaSource gets a segment player (`CreateSegmentPlayer`) and attaches the source ("open", sourceopen); a new load or the element's end detaches it ("closed", sourceclose). Appends and removes run on the track; updatestart, update (or error, then `endOfStream('decode')`) and updateend are tasks of the engine thread; an append to an ended source opens it again; `abort()` always resets the track's parser; `endOfStream('network'|'decode')` fails the element with error 2 or 3 | — |


### 9.51 IndexedDB (#1196)

| Where | Was | Now | Why |
|---|---|---|---|
| WebApi | — | `IIndexedDbBackend.Open(origin)` → `IIndexedDbOrigin` (`Databases` (name, version), `Open(name)` (version 0 until a version change commits), `Delete(name)`); `IIndexedDbDatabase` (`Version`, `Stores`, `Begin(versionChange)`); `IIndexedDbTransaction`: schema changes (version change only: `SetVersion`, `CreateStore`/`DeleteStore`/`RenameStore`, `CreateIndex` with the entries the engine computed (false for a unique violation), `DeleteIndex`/`RenameIndex`), `GenerateKey` (from 1, null past 2^53), `Put(key, bytes, index keys per index, noOverwrite)` → `IndexedDbPutResult` (Stored, KeyExists, IndexConstraint; a number key moves the generator), `Delete(range)`, `Clear`, `GetAll`/`Count` on a store or index with a range and `IndexedDbDirection`, `Next` (one cursor step after a position, with continue/continuePrimaryKey targets; unique directions, prevunique takes a key's first record), `Commit`, `Abort` (undoes data, schema and generators). Own types: `IndexedDbKey` (number, date, string, binary, array; `Compare` as the specification), `IndexedDbKeyRange`, `IndexedDbKeyPath`, store and index schemas, `IndexedDbRecord`. Values are opaque bytes | the ticket: an IndexedDB backend contract with own types only, per origin like localStorage |
| WebApi.Storage | — | `MemoryIndexedDbBackend` (sorted sets per store and index, an undo list per transaction) and `FileIndexedDbBackend(folder)`: the same in memory plus one append-only log per database (`<folder>/<hex SHA-256 of the origin>/<hex SHA-256 of the name>.idblog`); each committed transaction appends one block (length, the first four bytes of its SHA-256, its changes in binary) and flushes it; a cut or damaged block ends the replay; deleting a database deletes its log; never compacted | the ticket: in memory plus a file-based one, without a native dependency (no SQLite) |
| 3.3 Script | — | `IScriptHost.GetIndexedDb()` → `IIndexedDbOrigin?` (default null); Script.Abstractions references WebApi.Abstractions for it (dependency rule test updated) | the bindings reach the databases only through the host |
| 3.3 Script.Jint | — | `IndexedDbBindings` (JavaScript on native operations): IDBFactory (`indexedDB.open`, `deleteDatabase`, `databases`, `cmp`), IDBDatabase, IDBObjectStore, IDBIndex, IDBTransaction, IDBRequest, IDBOpenDBRequest (upgradeneeded, blocked), IDBVersionChangeEvent, IDBCursor, IDBCursorWithValue, IDBKeyRange, DOMStringList. Key paths are evaluated in script on the clone; keys are converted to `IndexedDbKey` natively. Values are stored as the realm's structured clone (`JintRealm.SerializeValue`, the one clone of postMessage) in the bytes of `StructuredDataCodec`. Requests run one per task; a transaction stays active for the task that made it active and its microtasks (so promise wrappers work), then runs its next request or commits; an error event that is not cancelled aborts it. Transactions of a database are scheduled in creation order (overlapping scopes wait when either writes) | the ticket's list |
| 4.8 Core | — | `EngineServices.IndexedDb` (optional; null: `open` throws SecurityError), keyed by the document's storage origin like localStorage (`"file://"` for file: documents, none for other opaque origins) | — |
| hosts | — | headless host (MCP server, test browser) and renderer: `MemoryIndexedDbBackend`; demo: `FileIndexedDbBackend` under `%LOCALAPPDATA%/ManagedWebEngine/IndexedDB` | as localStorage |
| review | — | file backend: a block cut short, damaged or not fitting the blocks before it is cut off the log when it is read, so later commits are appended after the last good block; log and origin folder names are the lower-case hex SHA-256 of the name (the log's header holds the name), so names differing only in case get their own files on Windows; a commit the log cannot take (`IOException`) undoes the transaction, and the script sees an abort with UnknownError. Testers: `tests/reference-pages/web-apis/indexeddb.html` (`IndexedDbScreenshotTests` reloads it and writes `screenshots/web-apis/indexeddb-after-reload.png`) | rework of the review |

Not done: connections, versionchange/blocked and transaction scheduling are coordinated per realm, so two documents of the same origin share the data but do not see each other's versionchange or blocked events and their transactions are not scheduled against each other; out of process each renderer has its own in-memory databases. No IndexedDB in workers. An exception thrown by a success or error handler does not abort the transaction. A bubbling error or abort event is dispatched again at the transaction and the database (its `target` then is the current one). No quota, storage buckets or persistence prompts. WPT: the testharness.js pages of `IndexedDB/` are vendored and run in the nightly run; its `.any.js` tests (nearly all of it) need the WPT server's generated wrapper pages and are listed in `needs-javascript.txt`.

### 9.52 Service workers and the Cache API (#1199)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 9.49 WebApi | the storage contract of #1195 (`IStorageBackend`) | `ManagedWebEngine.WebApi.Abstractions` also holds `ICacheStore` (`CacheNames`, `HasCache`, `OpenCache`, `DeleteCache`, `Put`, `Match`, `Delete`, `Keys` per serialized origin, entries keyed by the request URL without fragment, GET only, thread-safe) and `CachedResponse(RequestUrl, Status, StatusText, ResponseUrl, Headers, Body)`; `ManagedWebEngine.WebApi.Storage` implements it as `MemoryCacheStore` and `FileCacheStore(folder)` (one JSON file per origin, named by the SHA-256 of the origin, bodies in base64; read once per origin and kept in memory, written whole after each change, so a put into a cache of several MB costs a full rewrite). The service worker runtime lives in Core, as the dedicated workers do (9.43), not in a `ManagedWebEngine.WebApi.Workers` project | the ticket puts the cache store on the storage contract of the localStorage ticket |
| 4.8 Core | — | `EngineServices.CacheStore` (optional; without it `caches` is missing). The headless host, the demo and the renderer program pass a `MemoryCacheStore` (the renderer's sandbox has no folder to write to); a host that wants the cache to survive a restart passes a `FileCacheStore` | |
| Core | — | `ServiceWorkers`, one per engine (only when the engine runs scripts): registrations by scope (longest-prefix match), kept in memory for the engine's lifetime; jobs per registration one after the other; `register` (same origin, scope under the script's directory, no `Service-Worker-Allowed`), update (byte comparison of the script, which each version keeps), `unregister`; lifecycle installing → installed (waiting) → activating → activated, redundant; a waiting worker activates when there is no active one, after `skipWaiting()`, or when the active one controls no client any more; `clients.claim()`. Only secure contexts: https, and http on `localhost`, `*.localhost` or a loopback address | the ticket's rule for secure contexts |
| Core | — | a version runs on a `DedicatedWorker` without a page (own thread and realm with the worker scope of 9.43) and gets the service worker globals; it starts when an event is to be dispatched and stops after `IdleTimeout` (30 s) without events, on the clock `ServiceWorkers.Time` (a `TimeProvider`, the system clock by default; tests move their own); a restart runs the kept script again (no install). Its own requests (script, `importScripts`, `fetch`, `cache.add`) go through loaders of the `ServiceWorkers` (one per request: a loader's preflight cache is not thread-safe) with the engine's transport and cookies, never intercepted; the main script of register and of the update check bypasses the HTTP cache (updateViaCache "imports"), `importScripts` uses it; worker scripts (main script and `importScripts`) load only from http and https (never a `file:` URL, as for dedicated workers and `fetch`), with the worker's origin as mixed content client (#1193); `importScripts` loads on the thread pool while the worker's thread waits, so the loader's continuations never wait for that blocked thread; its console lines go to the pages in its scope | |
| Core | — | interception: a top-level GET navigation in the scope of a registration with an active worker goes to its fetch event first; the loaded document becomes a client (`ServiceWorkerClient`) controlled by that worker (its successor if it was replaced meanwhile) only if the document's own URL, after redirects or the URL of the worker's response, is still in that worker's registration; else it has no controller (a navigation the worker let through and the server redirected to another origin is never handed to it), and the update check runs then; the old document stays a client until then, so a waiting worker stays waiting through a reload; an engine error page is no client. Every http(s) request of a controlled top-level document but the document itself (`ResourceLoader.Intercept`: subresources, `fetch`, XHR) goes to the controller's fetch event, except a cross-origin resource of an element (image, style sheet, font: a no-cors request), which stays with the network because the worker's `fetch` sends cors requests only (no `mode` in `ScriptRequest`), and a URL that is no secure context (the mixed content check of #1193 applies); no `respondWith` sends it to the network, a rejected one or a value that is no Response is a network error. The URL a worker gives for its response (`response.url`, which its script can set) becomes the resource's URL only within the request's origin, otherwise the request's URL stays, so a worker can never make a document of another origin; for a navigation a different response URL (the worker's own `fetch` followed redirects) first goes through the host's URL check (#1194), which shows its warning page as for a redirect. Only that final URL is checked, not each hop of the worker's redirects, and the worker's loader applies no HSTS (no opaque redirects for navigations yet). The fetch event's request carries method, URL, headers (with the Content-Type of a body), the body of a POST/PUT/PATCH of `fetch` or XHR, the credentials mode (`omit`, `same-origin`, `include`), `mode` and `destination`, so `fetch(e.request)` sends what the page sent. iframes are no clients | |
| 3.3 Script (Jint) | — | `JintRealm` runs Jint's promise jobs after a host call (`Invoke`, a fetch completion, CDP calls) by evaluating an empty prepared script instead of `Advanced.ProcessTasks()`: outside a running script that ran them without an execution context, and a resumed async function that called a function with a default parameter naming a binding (`init = EMPTY` in the network bindings) threw a NullReferenceException inside Jint, which ended the timer loop of the page (its timers stopped for good). Contract test `An_async_function_resumed_by_a_callback_can_call_a_function_whose_default_parameter_names_a_binding` | found with the service worker tests, where a page waits with `setTimeout` and then fetches |
| 3.3 Script | — | no contract change: the interfaces are JavaScript in Core (`ServiceWorkerScripts`: `navigator.serviceWorker` with `register`, `getRegistration`, `ready`, `controller`, `controllerchange`; `ServiceWorkerRegistration` with `scope`, `installing`, `waiting`, `active`, `update`, `unregister`; `ServiceWorker` with `scriptURL`, `state`, `statechange`; in the worker `ExtendableEvent.waitUntil`, `FetchEvent.request`/`respondWith`, `oninstall`/`onactivate`/`onfetch`, `registration.scope`, `skipWaiting`, `clients.claim`; `caches`, `CacheStorage`, `Cache` with `match`, `put`, `add`, `addAll`, `delete`, `keys`) over host functions defined with `IScriptRealm.DefineGlobal`; Core calls back into script through hidden globals run as scripts (`__swDispatch`, `__swSettle`, `__swNotify`), not with `Invoke` | the script contract already has what this needs |

Not done (out of scope or later): push, background sync, navigation preload, periodic sync (out of scope); `postMessage` to and from a service worker, `clients.matchAll` (empty), `Clients.get/openWindow`, `getRegistrations`, `Cache.matchAll`, `ignoreSearch`/`ignoreVary`, module service workers, `Service-Worker-Allowed`, keeping registrations across engine restarts (the file store keeps only the caches), a service worker for iframes and dedicated workers.

### 9.53 Media: GStreamer backend (Linux) (#1203)

| Section | Before | Now | Why |
|---|---|---|---|
| Media | — | `MediaPlayerEvent.MissingPlugin` (`MediaMissingPlugin(Description, InstallPage)`): an error because the OS player lacks a codec plugin, with the absolute URL of the installation page; `ErrorKind` is `SourceNotSupported` | the ticket: a hint instead of a black box |
| 6 | — | new implementation `ManagedWebEngine.Media.GStreamer` (references only `Media.Abstractions`, no package): own P/Invoke to libgstreamer-1.0, libgstapp-1.0, libgobject-2.0, libglib-2.0 (system libraries, LGPL, loaded dynamically, not shipped). `GStreamerMediaBackend.TryCreate()` is null off Linux or without GStreamer (core, app library, playbin, appsrc, appsink) | the plan: Linux → GStreamer |
| Media.GStreamer | — | a `playbin` per player: `appsrc://` source fed on its streaming thread from the `IMediaByteSource` (random access when the length is known, else a stream), an `appsink` with `video/x-raw,format=BGRA` as video sink (preroll and samples to the `IVideoFrameSink`), audio to playbin's default sink; decoders by rank, so hardware decoders where the system has them; no DRM. A bus thread maps messages (`BusMessages`): the first ASYNC_DONE → MetadataLoaded, FirstFrameLoaded, Progress, CanPlay, CanPlayThrough; a later one after a seek → SeekCompleted; DURATION_CHANGED, EOS → Ended, BUFFERING → Waiting/Progress; an error with the codec-not-found or missing-plugin code becomes a `MissingPlugin` (described by the element messages `missing-plugin` before it; such a message alone, of an optional stream playbin plays without, changes no later error) with the page of the distribution from /etc/os-release (Ubuntu, Debian, Fedora, Arch, openSUSE; else GStreamer's Linux page); resource errors → Network, unrecognised streams → SourceNotSupported, others → Decode. A timer raises TimeUpdate while playing | the ticket |
| 4.5 Layout | — | `MediaContent.Notice` (`MediaNotice(Message, Link)`): two shaped 12 px lines (`MediaBoxContent`/`MediaFragment.NoticeLines`) in a dark panel (`MediaControlsLayout.Notice`), the link light blue and underlined: on a video above the controls bar, on an audio element in place of the time and the timeline (not drawn then; play/pause, mute and volume stay) | — |
| Tests | — | `MediaBackendContract` gains `LackingPlugin()` and the test that a resource without its codec plugin reports `SourceNotSupported` with `MissingPlugin` (description, absolute https installation page) and `Failed`; derived classes for the test backend (told to lack a plugin) and `GStreamerMediaBackendContractTests` (clip generated with videotestsrc, Motion JPEG in AVI; the lacking resource is that clip with its FourCC renamed; plus red pixels probed after loading and a seek), left out by name in `tests/run-autotest.sh` where GStreamer or an element is missing and in `ci.yml` on Windows. `PaintPhaseContract` checks the notice panel and the audio layout | CLAUDE.md test rules |
| 4.8 Core | — | without a backend an element with a source shows the notice "Media not available" (error 4 as before); a `MissingPlugin` error shows "Missing codec plugin: …" and the link; a left click on that notice publishes `LinkClicked` with the installation page | the ticket |
| Hosts | — | the headless host's and the demo's composition roots set `EngineServices.Media = GStreamerMediaBackend.TryCreate()` (so also the web host and the MCP server); the renderer program (out of process) has no media backend yet | — |

### 9.54 Media Foundation backend (#1204)

| Where | Was | Now | Why |
|---|---|---|---|
| Media | — | new implementation `src/Media/ManagedWebEngine.Media.MediaFoundation` (references only `Media.Abstractions`, no package, `[SupportedOSPlatform("windows")]`, builds on Linux): `MediaFoundationBackend` (`CanPlayType` asks a media engine without a source, created for the call and shut down after it; Media Foundation starts on first use, missing it answers No / reports error 4) and `MediaFoundationPlayer` on `IMFMediaEngineEx` | the plan: Windows plays through the Media Foundation Media Engine (hardware decoding, A/V sync) |
| interop | — | own source-generated COM wrappers (`[GeneratedComInterface]`/`[GeneratedComClass]`, `StrategyBasedComWrappers`); placeholders for vtable slots never called; the four Direct3D 11 calls (CreateTexture2D, Map, Unmap, CopyResource) through their vtable slots | the ticket: own wrappers instead of a package |
| bytes | — | `MediaByteStream`: the engine's `IMediaByteSource` as a readable, seekable `IMFByteStream` (sync `Read`, `BeginRead` on the thread pool completed with `MFInvokeCallback`), handed to `SetSourceFromByteStream` with a URL whose extension follows the MIME type (MP4 when unknown) | contract: the backend never fetches |
| frames | — | frame-server mode (`MF_MEDIA_ENGINE_VIDEO_OUTPUT_FORMAT` BGRA) on a D3D11 device (hardware with video support, else WARP) behind a DXGI device manager; `TransferVideoFrame` into a BGRA render target, copied to a staging texture and read back into the frame sink's BGRA buffer. One thread per player takes the `IMFMediaEngineNotify` events in order and polls `OnVideoStreamTick` every 8 ms while playing; the first frame and the frame after a seek are presented before FirstFrameLoaded and SeekCompleted | the ticket |
| state | — | CurrentTime is kept stable while paused, ended or failed (the position at the pause, seek or end; a seek while opening keeps its target), live from the engine while playing | HTML's official playback position; the contract's pause check |
| hosts | — | the demo's composition root sets it on Windows (in-process engine); the renderer program and the headless host set no backend yet | the ticket |
| 8 | — | `MediaFoundationBackendContractTests` (Contracts.Tests, Windows CI only, left out by name in `tests/run-autotest.sh` with the reason in report.md): the contract plus the decoded colours at the start and after a seek, on an H.264 MP4 the sink writer writes at test time (`Media/TestVideo.cs`) | the ticket: no binary fixtures |

Not done: MSE and EME/PlayReady (own ticket), protected surfaces (`PresentSurface`), audio-only engines without a Direct3D device, a byte stream that reports itself as remote (buffering events).

### 9.55 The JavaScript debugger (#1212)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4 Script | — | the debugger contract in `ManagedWebEngine.Script.Abstractions` (`Debugger.cs`), without Jint types: `ScriptRealmOptions.Debugger` (an `IScriptDebugHost`) gives a realm a debugger, `IScriptRealm.Debugger` (`IScriptDebugger`, null without a host): `Scripts` (`ScriptInfo` id, URL, source, line offset), `SetBreakpoint`/`RemoveBreakpoint`/`ClearBreakpoints` by URL, line and column (1-based; column 0 is the whole line; the first statement at or after it, else the first one on a later line; breakpoints for scripts not parsed yet wait for them), `PauseOnExceptions` (`None`/`Uncaught`/`All`) and the thread-safe `RequestPause`. The host learns `ScriptParsed` and gets `Paused(IScriptPause)`: the reason (breakpoint, step, `debugger` statement, exception, requested), the call frames innermost first (function name, script id, URL, line, column, `this`, scopes as remote objects of the object group of the pause) and `EvaluateOnFrame`; the call blocks the script and returns `Resume`, `StepOver`, `StepInto` or `StepOut`. The remote objects of the pause are released when it returns, and the time limit counts again from there | the ticket: the own IL engine can implement the same contract later |
| 4 Script.Jint | — | a realm with a debug host runs Jint in debug mode (statements about half as fast in a tight loop, and about four times the allocations per function call, which counts against the memory limit) and listens to Jint's `Skip` event only while it has something to stop for: Jint's own breakpoints need the exact column and its step modes are not used, so the realm resolves breakpoints on the statement starts of the parsed AST and steps by the depth of the call stack. Pausing on exceptions stops before a `throw` statement (uncaught: no frame of the stack is inside the block of a `try` with `catch`); errors Jint raises itself (a TypeError of a call) do not pause, and the exception value is not known yet (null). The innermost frame evaluates in its own context (assignments work); an outer frame evaluates on a copy of its variables (read only), as the object of a `with` statement in a script the realm prepares, not through `eval`, so a page's Content Security Policy against eval (#1192) does not stop the debugger; the time limit restarts for every evaluation on a frame | Jint's debugger API |
| 4.8 Core | — | only the realm of a top-level document created while the page's debugger is on (`SetDebuggerEnabled`) gets the page's debug host (`Page.DebugHost`); other realms run without Jint's debug mode, so a page loaded before the inspector opened is debugged after a reload (always on, the extra allocations of the debug mode stopped the script of `canvas/image` at the memory limit). The debug host keeps the breakpoints and the exception state for every new document. While the page is paused, the engine thread stays inside `Paused`: the event loop runs no other task (no timers, input, rendering, frames or navigation), but `Engine.Enqueue` hands the debugger messages, `EvaluateScript` (on the innermost frame), `GetRemoteProperties` and `ReleaseRemoteObjects` to the paused loop instead of the engine thread's queue; everything else waits in that queue until the script goes on. `PauseScript` reaches the realm directly, so a running script stops too. `ClosePage`, closing the engine and `SetDebuggerEnabled(false)` resume a paused page | the ticket: blocks script, still answers debugger messages |
| 5 Host | — | host messages `SetDebuggerEnabled` (on: the documents created from then on are debuggable, `DebuggerScriptParsed` for every script of the current document so far, if it is debuggable, and each later one; off: breakpoints and the exception state cleared, a paused page resumed), `SetBreakpoint`/`RemoveBreakpoint(Url, Line, Column)`, `SetPauseOnExceptions`, `PauseScript`, `ResumeScript(ResumeAction)` and `EvaluateOnCallFrame` (answered with `ScriptEvaluated`); engine messages `DebuggerScriptParsed`, `DebuggerPaused` (reason, `DebugCallFrame[]`, `DebugScope[]` flat with the index of their frame, exception) and `DebuggerResumed` | the inspector and later the CDP server |
| 6 DevTools | — | a fourth tab, Sources: the scripts of the page (inline scripts by their first line; without scripts a hint asks to reload the page, since only pages loaded while the inspector is open are debuggable), the source with line numbers (a click sets or removes a breakpoint), Pause/Resume (F8), Step over (F10), Step into (F11), Step out (Shift+F11), pause on exceptions, a banner while paused, the current line, the call stack and the scopes of the selected frame (they expand through `GetRemoteProperties`). While paused, the console evaluates on the selected frame. Opening the inspector sends `SetDebuggerEnabled(true)` (and the view's breakpoints again), closing it `false` | the ticket |

Not done: the CDP server does not map these messages to the CDP `Debugger` domain yet (`Debugger.enable`, `scriptParsed`, `setBreakpointByUrl`, `paused`/`resumed`, `resume`, `stepOver`/`stepInto`/`stepOut`, `evaluateOnCallFrame`, `setPauseOnExceptions`); the messages are shaped so that this is a mapping (lines there are 0-based). Only the top-level document is debugged: scripts of iframes and workers are not; event handler attributes and `setTimeout` strings are not listed as scripts. The renderer process manager does not restore the breakpoints for a restarted renderer (the inspector sets them again when it is opened). Source maps, conditional breakpoints and logpoints are out of scope; Jint's breakpoints know a condition, so conditional breakpoints would be a small follow-up.

### 9.56 WebGPU over wgpu-native (#1219)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.x Gpu (new) | — | the contract `src/Gpu/ManagedWebEngine.Gpu.Abstractions` (namespace `ManagedWebEngine.Gpu`, Gpu.cs): `IGpu` (`PreferredCanvasFormat`, `RequestAdapter(GpuRequestAdapterOptions)` — null without a usable adapter —, `CreateCanvasContext(width, height)`), `IGpuAdapter` (`Info`, `IsFallbackAdapter`, `Limits`, `RequestDevice`), `IGpuDevice` (buffers, textures, samplers, WGSL shader modules, bind group layouts, pipeline layouts, bind groups, render and compute pipelines (a null layout is `layout: 'auto'`, `GetBindGroupLayout`), command encoders, `PushErrorScope`/`PopErrorScope`, `UncapturedError`, `Lost`, `Destroy`), `IGpuQueue` (`Submit`, `WriteBuffer`, `WriteTexture`, `WaitIdle`), `IGpuBuffer` (`Map`/`ReadMapped`/`WriteMapped`/`Unmap`), `IGpuTexture`/`IGpuTextureView`, `IGpuCommandEncoder` (render and compute passes, the four copies, `Finish`), `IGpuRenderPassEncoder`, `IGpuComputePassEncoder` and `IGpuCanvasContext` (`Configure`, `GetCurrentTexture`, `Present`: the frame drawn since the last present as a BGRA8 premultiplied `Bitmap`). Enumerations are their WebGPU IDL strings, usage and visibility flags the IDL numbers (`GpuBufferUsage`, `GpuTextureUsage`, `GpuShaderStage`); the API's asynchronous calls are synchronous here (they wait for the GPU), the bindings wrap them in promises. References Dom and Images.Abstractions only; no Silk.NET type | the ticket: own types only, a thin pass-through that follows webgpu.h and the JS API |
| 4.x Gpu.WebGpu (new) | — | `WgpuGpu` on Silk.NET.WebGPU 2.23.0 with the wgpu-native binaries of Silk.NET.WebGPU.Native.WGPU (linux-x64, win-x64 and more), loaded through the runtime's probing (`NativeLibrary.Load` with the assembly), as Silk.NET's own loader does not search `runtimes/<rid>/native` of a build output. One wgpu instance, started by the first `RequestAdapter`; callbacks of webgpu.h are waited for with `wgpuDevicePoll`. `new WgpuGpu(disabled: true)` never finds an adapter (the forced no-adapter case). The canvas context renders into a texture of the canvas's size (its usage plus RENDER_ATTACHMENT and COPY_SRC); `Present` copies it into a buffer (rows padded to 256 bytes), maps it and converts rgba8unorm to BGRA, alpha forced to 255 for `alphaMode: 'opaque'` | the ticket: wgpu (MIT/Apache-2.0), not Dawn |
| 6 | Script.Abstractions → Dom, Paint.Abstractions | Script.Abstractions → Dom, Paint.Abstractions, Gpu.Abstractions; Gpu.Abstractions → Dom, Images.Abstractions | `IScriptHost.Gpu`, `GetGpuCanvas(canvas)`, `GpuCanvasDrawn(canvas)` (defaults: null, null, nothing) |
| 4.8 Core | — | `EngineServices.Gpu`; `CanvasElements` keeps one WebGPU context per canvas element besides the 2D surfaces (a canvas has one of them; the other getContext returns null). `getCurrentTexture()` marks the canvas drawn; before the next frame the context presents and its bitmap replaces the canvas's image in the image cache, as a 2D canvas's snapshot does | see the deviation below |
| 3.3 Script.Jint | — | `GpuBindings`: `navigator.gpu` (`requestAdapter`, `getPreferredCanvasFormat`, `wgslLanguageFeatures`), GPUAdapter (`info`, `limits`, `features`, `isFallbackAdapter`, `requestDevice`), GPUDevice (an EventTarget: `uncapturederror` with `onuncapturederror`, `lost`, `queue`, `limits`, the create methods and their async variants, `pushErrorScope`/`popErrorScope` with GPUValidationError, GPUOutOfMemoryError and GPUInternalError, `destroy`), GPUBuffer (`mapAsync`, `getMappedRange`, `unmap` writes the ranges back, `mapState`, mappedAtCreation), GPUTexture, GPUQueue (`submit`, `writeBuffer` and `writeTexture` from ArrayBuffer or views, `onSubmittedWorkDone`), the encoders and passes, GPUCanvasContext (`configure`, `unconfigure`, `getConfiguration`, `getCurrentTexture`) and the flag namespaces. The interfaces in JavaScript over native pass-through operations; a descriptor the backend refuses (an unknown enum string) is a TypeError | the ticket |
| Hosts | — | headless (and with it the MCP server and the test browser, which use its composition root) and the demo window pass `Gpu = new WgpuGpu()`. The renderer program (out of process) does not: its seccomp filter does not allow a GPU driver's system calls, and a GPU process is a separate ticket | the ticket's composition roots |
| — | the ticket: "each frame the canvas texture is … handed to the compositor as an external surface" | the bitmap goes to the image cache under the canvas element, the way the 2D canvas's does (#1200), and is painted by the existing `DrawImage`; no `DrawSurface` | when #1219 was built Core had no producer of `DrawSurface` (#1201 left "canvas and video elements that register surfaces" open), and the 2D canvas path already updates a canvas without a new layout. The video element (#1202, merged meanwhile) now draws its frames as surfaces; moving WebGPU canvases onto that path is a follow-up |
| — | — | not done: GPU-side compositing, a GPU process, WebGPU in workers, `importExternalTexture` (out of scope); optional features and limits on `requestDevice`, query sets, render bundles, indirect draws, stencil state, `getCompilationInfo` messages (always empty), detaching mapped ArrayBuffers on `unmap`. wgpu-native aborts the process on some invalid arguments instead of reporting a validation error (an invalid `rowsPerImage` was one; 0 is now mapped to "undefined") | follow-up |
| Tests | — | `GpuContract` (contract tests: clear, triangle, compute writing a storage buffer, texture upload and sample, error scope, canvas present, each read back; used-up, ended and released objects refused; a canvas texture held after present destroyed, so using it is a validation error; a released device refusing calls) with `WgpuGpuContract`. It needs a WebGPU adapter: `tests/webgpu-probe.sh` asks the engine (`tests/webgpu-probe.html` through the headless host) and uses a driver of the machine, or SwiftShader, the software Vulkan driver of Playwright's Chromium in the agent image; with no adapter the class is left out by name and report.md says so. The Windows CI job leaves it out by name (an adapter on windows-latest is not verified). `WgpuGpuWithoutAdapterTests` and the binding tests `GpuTests` (Core.Tests, over a test double: no adapter resolves to null and the page goes on, pass-through of descriptors, data and error scopes, the presented frame on screen and the canvas's new size, the device released when the page goes) run everywhere. Reference pages `tests/reference-pages/webgpu/` (triangle; textured cube with a depth buffer and a compute pass that fills its matrix, at a fixed frame) with two references each: `<page>.png` (drawn; rendered on SwiftShader, `<meta name=fuzzy>` for the differences between software drivers) and `<page>.no-adapter.png`, which the render comparison takes when the probe found no adapter (`MANAGEDWEBENGINE_REFERENCE_VARIANT=no-adapter`, `RenderComparison.ReferenceFor`) | the acceptance criteria; review of #1219: the references must fit every machine |
| 4.x Gpu.WebGpu | — | released and used-up objects are refused (`InvalidOperationException`, in the bindings a JavaScript Error) instead of passing a freed or null handle to wgpu: a command buffer after submit, a pass after `end()`, an encoder after `finish()` or while a pass is open, any object after it was released, a released device. A canvas texture is destroyed, not released, on present, resize and configure (the script may still hold it; wgpu reports its use as a validation error; the garbage collector releases it). Callbacks made from delegates are disposed after use (Silk.NET keeps them rooted until then); the queue reference `wgpuDeviceGetQueue` adds is released with its device, and the queue refuses calls after that | review of #1219 |
| 3.3 Script.Jint | — | `GpuBindings` owns the adapters and devices its realm requested and releases them when the realm is disposed (a navigation), devices first; device events do not reach a realm that is going away | review of #1219: no device leaks per page |
| Hosts | — | `WebGpuSample.html` (rotating textured cube with a compute pass for its matrix every frame, and a compute shader whose buffer is read back with `mapAsync`) next to `StartPage.html` in the demo window and the test browser, linked from the start page; it logs `webgpu-sample: …` console lines, and `WindowScreenshotTests` opens it from the demo's output folder in the demo window, waits for the compute result and three drawn frames (or "no adapter") and saves `screenshots/demo/webgpu-sample.png` | the ticket's goal: a sample a tester can open; review of #1219: the tester's path is tested |

### 9.57 WebGL 1 on Mesa and ANGLE with an own validation layer (#1220)

| Where | Was | Now | Why |
|---|---|---|---|
| 6 | no Gpu area | new `ManagedWebEngine.Gpu.Abstractions` (→ Images.Abstractions; the WebGPU ticket was not merged first, so this ticket creates it) with `IWebGlBackend.CreateContext(width, height, WebGlContextAttributes)` (null when the platform makes none) and `IWebGlContext`: the WebGL 1 calls with GL's enum values as ints and own types (`IWebGlObject` with `WebGlObjectKind`, `WebGlActiveInfo`, `WebGlShaderPrecisionFormat`, `WebGlPixels` for DOM sources as RGBA8 with a premultiplied flag, `WebGlArrayType` for the kind of an ArrayBufferView), `GetError`, `Warning` (console text), `Resize`, `Snapshot`/`Present` (BGRA8 premultiplied `Bitmap`), extensions, `LoseContext`/`RestoreContext`. `Script.Abstractions` → `Gpu.Abstractions`: `IScriptHost.GetWebGl(canvas, attributes)` (default null) | the ticket's contract with own types only |
| 6 | — | new `ManagedWebEngine.Gpu.WebGl`: `WebGlBackend.TryCreate()` loads EGL by own P/Invoke (no Silk.NET, so no new licence): `libEGL.so.1` and `libGLESv2.so.2` (Mesa) on Linux with `EGL_MESA_platform_surfaceless` when the client extensions offer it, `av_libglesv2.dll` of `Avalonia.Angle.Windows.Natives` on Windows with `EGL_PLATFORM_ANGLE_ANGLE`/D3D11. Avalonia's ANGLE build loads outside Avalonia: the DLL exports its EGL entry points as `EGL_Name` (ANGLE's internal names that its libEGL shim forwards to) and the GLES ones as `glName`, so the loader maps `eglX` to `EGL_X`; no other ANGLE build is shipped. One GLES 2 context per canvas that shares nothing (WebGL objects never cross contexts); surfaceless with `EGL_KHR_surfaceless_context`, otherwise a 1×1 pbuffer; made current on the engine thread before each call | the person's decision: Mesa on Linux, ANGLE from Avalonia's package on Windows |
| 4.8 Core | — | `EngineServices.WebGl`; `CanvasElements` keeps a canvas's WebGL context beside the 2D surfaces (a canvas has one or the other: the other `getContext` returns null), resizes it with the canvas's width and height, and before a frame hands every canvas that drew (clear and draw calls) its read-back drawing buffer to the image cache, like a 2D canvas's snapshot. Without preserveDrawingBuffer the buffer is cleared before the next drawing call after that. WebGL's warnings go to the console as warnings. A page keeps at most 16 contexts, as Chrome: creating the 17th disposes the oldest (its GL context and drawing buffer are freed, it reports isContextLost, and Chrome's warning "WARNING: Too many active WebGL contexts. Oldest context will be lost." goes to the console; no webglcontextlost event is sent for it). The composition roots (headless, demo, renderer) pass `WebGlBackend.TryCreate()`: null without EGL and GLES, then `getContext('webgl')` returns null | the ticket said external surface; the canvas path of #1200 (bitmap in the image cache under the element) is what the compositor draws today, as no paint phase emits `DrawSurface` yet, so WebGL takes the same path and frames still need no layout |
| Gpu.WebGl | — | `WebGlContext`, the validation layer (WebGL 1.0, section 6) over `Gles` (the raw GLES 2 calls; `NativeGles` holds the driver's function pointers, the tests fake it): objects carry their context and its generation (another context's object, or one of the context before a lost context, is INVALID_OPERATION "object does not belong to this context"; a deleted one "attempt to use a deleted object"); buffers keep their size and target (no buffer for both ARRAY and ELEMENT_ARRAY), element buffers a copy of their indices; drawArrays/drawElements check the program, the framebuffer and that every enabled array the program reads holds the vertices (and instances) the draw reads, including the largest index; texImage2D/texSubImage2D check target, level, size, power of two above level 0, format = internalformat, the type for the format, the ArrayBufferView's kind and size with UNPACK_ALIGNMENT, and convert DOM sources by UNPACK_FLIP_Y_WEBGL and UNPACK_PREMULTIPLY_ALPHA_WEBGL; framebuffer completeness by WebGL's rules (attachments and their formats, equal sizes, one of DEPTH/STENCIL/DEPTH_STENCIL) before the driver's; shaders are checked by `GlslValidator` before the driver sees them (character set outside comments, identifiers up to 256 characters, no `webgl_`/`_webgl_` prefix, no `__`, no reserved words, only enabled extensions in `#extension`), with an ANGLE-worded log; uniforms check the program in use, type, count and sampler units, attributes the index, size, stride ≤ 255 and alignment; readPixels only RGBA/UNSIGNED_BYTE, leaving the bytes outside the framebuffer alone. Every resource starts defined (WebGL 1.0, section 4.1): texImage2D without pixels (and copyTexImage2D's zero image) lets the driver allocate the image and writes zeros into it in blocks of rows from one buffer of at most 1 MiB, so no managed buffer of the image's size is made, new renderbuffer storage is cleared before the first draw, clear, read or copy of its framebuffer, copyTexImage2D gives zero texels where the source is outside the framebuffer (copyTexSubImage2D copies only the inside part), and bufferData by size writes zeros; bufferData checks target, binding and usage before it allocates, and a size above 2³¹−1 bytes (or one the process cannot allocate for an index buffer's copy) is OUT_OF_MEMORY, never an exception. The drawing buffer is kept within the driver's MAX_RENDERBUFFER_SIZE and MAX_VIEWPORT_DIMS and at most 4096×4096 pixels, scaled down with the canvas's aspect ratio kept as Chrome does (WebGL 1.0, section 2.2); drawingBufferWidth/Height report its size, and `IWebGlContext.Resize` recreates it only when the canvas's size changed (it returns whether it did), so a huge canvas never makes an oversized buffer or read-back. Errors: the first is kept for `getError`, each is a console warning as Chrome words it (`WebGL: INVALID_OPERATION: drawArrays: attempt to access out of range vertices in attribute 0`), the 32nd followed by Chrome's "too many errors" line | the ticket: Mesa does not validate like a browser |
| 3.3 Script.Jint | — | `WebGlBindings`: `getContext('webgl')`/`'experimental-webgl'` (the same context each time; context attributes alpha, depth, stencil, antialias, premultipliedAlpha, preserveDrawingBuffer), WebGLRenderingContext with all WebGL 1 methods and constants (on the interface and its prototype), WebGLBuffer/Framebuffer/Program/Renderbuffer/Shader/Texture/UniformLocation (one wrapper per object), WebGLActiveInfo, WebGLShaderPrecisionFormat, WebGLContextEvent (webglcontextlost/restored from WEBGL_lose_context, in a task); typed array arguments cross as bytes with their kind. Extensions where the driver has them: OES_texture_float, OES_element_index_uint, OES_standard_derivatives, ANGLE_instanced_arrays, EXT_texture_filter_anisotropic; WEBGL_lose_context always | — |
| — | — | not done: antialias (the drawing buffer has no multisampling, so getContextAttributes reports antialias false), compressed textures (no WEBGL_compressed_texture_* offered), ImageBitmap and video as texImage2D sources, toDataURL of a WebGL canvas (returns `data:,`), the three.js scene of the reference page (no three.js in the repository and no network in the agent container); WebGL 2, a GPU process, GPU-side compositing, OffscreenCanvas and WebGL in workers are out of scope | follow-up |
| tests | — | `tests/ManagedWebEngine.Gpu.WebGl.Tests`: the validation layer on a fake GL (out-of-range draws and indices, incomplete framebuffer, invalid enums, deleted and cross-context objects, lost context, invalid shader sources, texture formats, uniform and attribute limits, the warning limit) and `WebGlIntegrationTests` on the real GL (clear, triangle, textured quad, depth test, read back). The agent container has no Mesa EGL: they are skipped there and report.md says so; the Linux CI job installs Mesa (llvmpipe), the Windows CI job runs them on ANGLE. `CanvasTests` checks that without a backend `getContext('webgl')` is null. `tests/reference-pages/webgl/webgl.html` (triangle, textured cube at a fixed frame) has no committed reference image yet: rendered without GL it shows its "not available" state, and a reference from that would fail where GL is present | the acceptance criteria |

### 9.58 The GPU process for WebGPU and WebGL (#1222)

| Where | Was | Now | Why |
|---|---|---|---|
| 6 | Ipc → Host, Net and Sandbox contracts, Sandbox.Linux | Ipc also → `Gpu.Abstractions` and `Images.Abstractions` | the GPU process serves the GPU contracts, the renderer's proxies implement them; frames are image bitmaps |
| 6 | — | new composition root `ManagedWebEngine.GpuProcess` (→ Ipc, Gpu.Abstractions, Gpu.WebGpu, Gpu.WebGl): one `WgpuGpu` and one `WebGlBackend` per engine, served on one endpoint; prints `listening`, ends when its standard input closes, `--allow` for the Windows sandbox's identity, as the network program | a driver crash takes down this process, not the pages; the renderer needs no driver access |
| 4.x Gpu | — | `IWebGlContext.Lost`: raised on the engine thread when the context was lost from outside (its GPU process ended); `WebGlContext` in the GPU's own process never raises it | the page needs webglcontextlost for a lost GPU process; WebGPU already had `IGpuDevice.Lost` |
| Ipc | — | `GpuWire` (binary, as the network wire: length, kind, payload): a `Run` is a batch of commands (`GpuOp`, the length of its arguments and its arguments, objects by handles the renderer allocates; a command that fails, also halfway through its arguments, is skipped whole and the batch goes on), answered by a `Reply` with the events (uncaptured errors, lost devices, WebGL warnings), the status and the last command's result; `Segment` hands over the connection's shared memory (a memfd over SCM_RIGHTS on Linux, also from a sandboxed renderer; a file in the renderer's session folder on Windows). Data of at least 4 KiB (buffer and texture uploads, read-backs, canvas frames as BGRA bitmaps) goes through the segment, smaller data inline | one message per batch; uploads and frames without copying them through the socket |
| Ipc | — | `GpuClient` (renderer: `IGpu` and `IWebGlBackend`), `GpuChannel`, the WebGPU proxies (`GpuProxies.cs`) and `WebGlContextProxy`; `GpuServer` (GPU process) | commands without a result are collected and sent with the next call that needs one (mapAsync, ReadMapped, popErrorScope, readPixels, getError, getParameter and the other getters, a frame's present or snapshot) or when the batch passes 1 MiB, so a task's commands travel as one message, at the latest with the frame; the encoder, pass and command buffer states and a released device are checked in the renderer, so misuse throws at once as in process |
| Ipc | — | `GpuProcess` (host) starts the GPU program on the first request of any renderer and again on the next request after it ended; `GpuBroker`: each renderer gets a broker connection (`--gpu-broker`; in the Windows AppContainer sandbox, which may not open the host's pipe by name, the inherited client end of a connected pipe pair, `--gpu-broker-handle`, as its main channel), asks with one byte and gets a connected socket as a descriptor (Linux) or the pipe name (Windows); `RendererProcessManager` owns one `GpuProcess` per engine | start on first use; a sandboxed renderer may not create sockets |
| Ipc | — | `RendererProcessOptions.GpuInProcess`: the renderers keep `WgpuGpu` and `WebGlBackend` in their own process (a sandboxed renderer then has WebGL only, as before); a host without a process model (`InProcessEngine`) is unchanged | debugging, hosts without a process model |
| Script.Jint | — | the WebGL bindings listen to `Lost`: `webglcontextlost` (cancelable); a page that prevents its default gets `RestoreContext` (a new context in the restarted GPU process, the old objects are refused as another context's) and `webglcontextrestored`; WebGPU devices get `device.lost` with reason "unknown"; both arrive in a task of their own (a zero-delay host timer), because the loss comes from outside any script and the promise's reactions run only at a task's microtask checkpoint | the page keeps running when the GPU process ends |
| tests | — | `IpcWgpuGpuContract`: the GPU contract through `GpuClient` and `GpuServer` over a real socket, plus ending the connection loses the device and a new adapter connects anew; left out by name with `WgpuGpuContract` where there is no adapter. WebGL has no contract suite of its own (its integration tests need Mesa, which the agent container does not have), so `IpcWebGlTests` runs the WebGL proxies against the validation layer over the fake GL of its unit tests in the server: calls and errors, readPixels and frames through shared memory, an ended connection loses the context (`CONTEXT_LOST_WEBGL` once from getError) and RestoreContext makes a new one that refuses the old objects, and a command that fails before it read its arguments is skipped whole; real GL runs only in the CI jobs. `GpuProcessTests` (Host.Headless.Tests) end to end: a page in its renderer gets a WebGPU device through the real GPU process; killing that process gives the page `device.lost` ("unknown"), its timers keep running in the same renderer, and its next adapter starts the GPU process again (skipped without an adapter) | contracts.md section 8 |
| — | — | the WebGL frame time in process vs. through the GPU process is measured by a person on a machine with Mesa (Linux) or ANGLE (Windows) and given in the PR, as decided in #1222: the agent container has no Mesa EGL/GLES, so the WebGL reference scene does not run there (as the WebGL tests with real GL of #1220 run only in the CI jobs). Not done: GPU-side compositing across processes and sandboxing the GPU process (out of scope) | |

### 9.59 WebGL 2 on GLES 3.0 (#1221)

| Where | Was | Now | Why |
|---|---|---|---|
| Gpu.Abstractions | `IWebGlBackend.CreateContext` and `IWebGlContext` (WebGL 1) | new `IWebGl2Context : IWebGlContext` (WebGl2.cs) with the WebGL 2 calls in own types: indexed buffer bindings, `CopyBufferSubData`/`GetBufferSubData`, vertex array objects, integer attributes, `DrawRangeElements`, `DrawBuffers`, `ClearBuffer*`, `ReadPixels` into a pack buffer, `BlitFramebuffer`, `FramebufferTextureLayer`, `Invalidate(Sub)Framebuffer`, `ReadBuffer`, `GetInternalformatParameter`, `RenderbufferStorageMultisample`, `TexStorage2D/3D`, `TexImage3D`/`TexSubImage3D`/`CopyTexSubImage3D`, unsigned and non-square matrix uniforms, uniform blocks, samplers, queries, sync objects and transform feedback; `IWebGlBackend.CreateContext2` (a default interface method returning null, so a backend without WebGL 2 stays valid); `WebGlObjectKind` gains `VertexArrayObject`, `Sampler`, `Query`, `Sync`, `TransformFeedback`. Delete and isX of the new objects go through the existing `Delete`/`IsObject`; in a WebGL 2 context `DrawArraysInstanced`, `DrawElementsInstanced` and `VertexAttribDivisor` need no extension | WebGL 2 extends WebGL 1 (WebGL 2.0, section 3), so its context is a WebGL 1 context with more calls |
| Script.Abstractions | `IScriptHost.GetWebGl(canvas, attributes)` | `GetWebGl(canvas, attributes, webgl2 = false)`: `getContext('webgl2')` asks for a WebGL 2 context; a canvas keeps the kind it got first (the other `getContext` returns null) | one host call for both kinds |
| Gpu.WebGl | GLES 2 config and context | EGL chooses a second config with `EGL_OPENGL_ES3_BIT` and creates a client version 3 context for WebGL 2; `NativeGles` resolves the GLES 3.0 entry points (NativeGles.Gles3.cs) and `CreateContext2` refuses a driver that lacks one (`HasGles3`) | llvmpipe and ANGLE have GLES 3.0 |
| Gpu.WebGl | `WebGlContext` checks WebGL 1.0, section 6 | the same class with a WebGL 2 flag: WebGL 2.0's rules are branches of the WebGL 1 checks plus WebGlContext.WebGl2.cs, .Formats.cs and .Textures3.cs: the buffer kind restriction (element array buffers only on ELEMENT_ARRAY_BUFFER and the copy targets, the copy targets leave the kind open), transform feedback conflicts (a buffer captured into by an active, unpaused transform feedback may not be a vertex, element, uniform, pack or copy buffer; mode must match, no drawElements, no useProgram, bindTransformFeedback or bindBufferBase while active), uniform blocks need a large enough buffer at their binding, ES 3.0's format/type table (table 3.2) for texImage/texSubImage/texStorage, immutable textures, any size with mipmaps, readPixels formats by the read buffer's kind and into PIXEL_PACK_BUFFER (an ArrayBufferView while one is bound, and an offset without one, are INVALID_OPERATION), separate read and draw framebuffers, COLOR_ATTACHMENTn, DEPTH_STENCIL_ATTACHMENT setting DEPTH and STENCIL, completeness without the WebGL 1 size rule but with depth ≠ stencil unsupported, GLSL ES 3.00 (`#version 300 es`, its own reserved words; refused by a WebGL 1 context with ANGLE's message), the WebGL 2 parameters. Uninitialized storage stays invisible: texStorage and texImage3D without data are zeroed, never-written color renderbuffers are cleared through clearBuffer of their kind per draw buffer | one validation layer, so WebGL 1's checks keep applying |
| Gpu.WebGl | — | the WebGL 2 pixel store parameters (UNPACK_ROW_LENGTH, _IMAGE_HEIGHT, _SKIP_*, PACK_ROW_LENGTH, _SKIP_*) are kept by the context: client data is cut out with them before it reaches the driver (whose own values stay 0), readPixels places rows by them, and for a pack buffer they are set on the driver around the one call | the size checks always know what the driver reads or writes |
| Gpu.WebGl | — | extensions of a WebGL 2 context: EXT_color_buffer_float and OES_texture_float_linear where the driver has them, EXT_texture_filter_anisotropic, WEBGL_lose_context; OES_texture_float, OES_element_index_uint, OES_standard_derivatives and ANGLE_instanced_arrays are core and not offered | WebGL 2.0, section 5.1 and the extension registry |
| Gpu.WebGl | — | `MAX_CLIENT_WAIT_TIMEOUT_WEBGL` is 0: `clientWaitSync` with a timeout is INVALID_OPERATION, `waitSync` takes only TIMEOUT_IGNORED; invalidateFramebuffer and invalidateSubFramebuffer are checked and then not passed on (a hint; nothing undefined becomes readable) | the engine thread never blocks on the GPU |
| 3.3 Script.Jint | — | `WebGlBindings`: `WebGL2RenderingContext` (every WebGL 1 method, the WebGL 2 overloads with srcOffset/length for bufferData, bufferSubData, getBufferSubData, texImage3D, texSubImage3D, readPixels, uniform*v and clearBuffer*v, readPixels into a pack buffer by offset, all WebGL 2 methods and constants), `WebGLVertexArrayObject`, `WebGLSampler`, `WebGLQuery`, `WebGLSync`, `WebGLTransformFeedback` | — |
| Gpu.Abstractions, Gpu.WebGl | — | review of #1221: uploads from a PIXEL_UNPACK_BUFFER (`TexImage2D`, `TexSubImage2D`, `TexImage3D`, `TexSubImage3D` with a byte offset: an unpack buffer must be bound, the offset aligned to the type, the bytes of the unpack parameters inside the buffer, no flipY or premultiply, no transform feedback writing into it; the driver reads it with the page's unpack parameters set for that call only) and DOM sources with an explicit size (`TexImage2D`/`TexSubImage2D`/`TexImage3D`/`TexSubImage3D` with a `WebGlPixels`: the rectangle starts at UNPACK_SKIP_PIXELS/ROWS, 3D images lie one below the other UNPACK_IMAGE_HEIGHT rows apart, outside the source is INVALID_OPERATION). DOM sources take every format of WebGL 2's TexImageSource table (the normalized and float color formats with UNSIGNED_BYTE, HALF_FLOAT, FLOAT and the packed types, the 8-bit unsigned integer formats with UNSIGNED_BYTE) | the ticket asks for all WebGL2RenderingContext methods |
| Gpu.WebGl | — | review of #1221: `getQueryParameter(QUERY_RESULT)` asks the driver for QUERY_RESULT_AVAILABLE first and reads the result only when it is there (otherwise 0 or false), so the engine thread never waits for the GPU | glGetQueryObjectuiv(QUERY_RESULT) blocks until the GPU is done |
| — | — | not done: the vertex attribute base type check against the shader (integer vs float), transform feedback overflow counting, compressed 3D textures (none offered); query availability and sync status come from the driver at once, not only after the current task (WebGL 2.0, sections 5.24 and 5.27) | each is a separate rule of WebGL 2.0 |
| Hosts | — | review of #1221: `WebGl2Sample.html` (the scene of the reference page, with `webgl2-sample: drawn` or `not available` console lines) next to `StartPage.html` in the demo window and the test browser, linked from the start page; `WindowScreenshotTests` opens it in the demo window and saves `screenshots/demo/webgl2-sample.png` | a tester sees the scene in the Windows demo bundle (ANGLE), where the agent image has no Mesa EGL |
| tests | — | `WebGl2ValidationTests` (fake GL: buffer kinds, copyBufferSubData, VAO state, core instancing, uniform block sizes, transform feedback conflicts, the format/type table and immutable textures, texImage3D, readPixels into a pack buffer, GLSL ES 3.00 only in WebGL 2, queries, sync); `WebGl2IntegrationTests` on llvmpipe or ANGLE (VAO draw, UBO, instanced draw, MRT, 3D texture sample, transform feedback capture, each read back; skipped without EGL and GLES); `CanvasTests.WebGL2_context_has_its_interface_objects_and_validation`; the reference page `tests/reference-pages/webgl/webgl2.html` (instanced quads coloured from a uniform buffer; a 3D texture drawn into two targets and blitted) | — |

### 9.60 Selectors: form states, :target, :lang(), :dir(), :has() and ::placeholder (#1234)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.3.1 | `PseudoClass` up to FocusWithin, Unknown | new `PseudoClass` values after Unknown: Checked, Indeterminate, Default, Disabled, Enabled, Required, Optional, ReadOnly, ReadWrite, PlaceholderShown, Valid, Invalid, InRange, OutOfRange, UserValid, UserInvalid, Target, Lang, Dir, Has; `PseudoClassSelector.Values` (init) for the ranges of :lang() and the direction of :dir(); `ComplexSelector.Leading` (init, `Combinator?`) for the leading combinator of a relative selector in :has(); `PseudoElement.Placeholder`. Specificity: :has() as :is() (its most specific argument), the others one class | Selectors 4; the values go after Unknown so the existing ones keep their numbers |
| 4.3.1 | the visitor maps AngleSharp's selector | AngleSharp.Css 1.6 drops `:user-valid`, `:user-invalid`, `::placeholder` and `:lang()` with several ranges, and serialises `:has()` without the combinators of its relative selectors. The adapter hides them first (`SelectorEncoding`): each becomes a class `._mwe_<hex of the original text>` in the style rules' preludes (a small scan that skips strings, comments and declaration blocks) and in selector strings; the mapper parses such a class back, and the rule's `SelectorText` shows the original | a limit of AngleSharp.Css |
| 2.4, 2.6 | `ElementState` Hover … FocusWithin | new flags `FormState` (only ever in `ChangedState`: the checkedness, selectedness or value changed, set by `FormControlState` through the new `Element.NoteFormStateChanged()`; a changed selectedness also notes it on the option's select), `Target` and `UserInteracted` (both set by Core); `Document.ContentLanguage` (the Content-Language header when it names one language) | the style engine restyles only as far as the sheets' selectors test them, as for :hover |
| 2.4 | form facts in Core | new public `FormValidation` in Dom: input types, disabledness, form owner, radio groups, options, the value of a text control without creating its state, and the static constraint validation of #1180 (now also minlength/maxlength of a value the user edited); Core's `Forms` and `TextFields` call it | the style engine (Css → Dom only) and Core need the same answers |
| 4.3.2 | — | :has() is re-checked only on elements whose descendants changed (ChildStyleDirty) and, when an argument looks at siblings, on the children of such an element; the engine keeps per element which :has() compounds it matched and restyles the element, its subtree or its following siblings only where that result changed (by where the compound sits in the selectors). A :has() inside :is()/:not()/:where() counts for all three | no full restyle on DOM changes |
| 4.8 | — | Core sets `Target` on the element the URL's fragment names when a document is shown, on every fragment navigation and when going back or forward changes the fragment (PopState), and `UserInteracted` when the user types into, clicks or picks in a control (a radio button's whole group) and on every control of a form whose submission was refused as invalid | :target, :user-valid, :user-invalid |
| 9.3 | — | UA rule `input::placeholder, textarea::placeholder { color: #757575 }` (by tag, so it is no candidate for every element); layout draws the placeholder text in the colour of `ElementStyle.Placeholder` | the earlier fixed placeholder colour, now styleable |
| — | known limits | :valid/:invalid do not match form and fieldset elements; :indeterminate does not see a checkbox's indeterminate IDL attribute (a script API, out of scope); :dir(auto) looks at the first strong character of the text only (Hebrew and Arabic blocks are right-to-left) | left for later tickets |

### 9.61 Interaction: pointer-events and details/summary (#1235)

| Where | Was | Now | Why |
|---|---|---|---|
| 3.2 Css.Abstractions | no pointer-events | `PropertyId.PointerEvents`, `ComputedStyle.PointerEvents` (inherited, initial `Auto`) with `enum PointerEvents { Auto, None }`; the SVG values (`visiblePainted`, `fill`, `stroke`, `all`, ...) compute to `Auto` (the mapper's choice, `DeclarationMapper`) | the ticket allows treating the SVG values as auto or none |
| 3.2 Css.Abstractions | — | `ListStyleType.DisclosureOpen`/`DisclosureClosed` and `Keyword.DisclosureOpen`/`DisclosureClosed` (appended at the end of `Keyword`); the user-agent style sheet makes `details` and `summary` blocks and the first summary of a details element a list item with `list-style: disclosure-closed inside` (`disclosure-open` while `[open]`) | the disclosure triangle is the summary's list marker |
| 5 Layout | — | hit testing (`StackingContexts`) skips a box, text, image, frame or media fragment with `pointer-events: none` and goes on to what is painted below; a descendant with `auto` is hit again. Every pointer path uses it: mouse events, hover, cursor, link clicks, `elementFromPoint`, the MCP click. `BoxTreeBuilder` builds only the first summary of a closed details element (an anonymous "Details" legend without one) and draws the disclosure triangle as an empty inline-block whose borders meet at the tip, in the marker's colour, always at the start of the summary's line (the embedded fonts have no triangle glyphs) | the content of a closed details element is not rendered |
| 2 Dom | — | `ToggleEvent` (`OldState`, `NewState`); `Document.DetailsOpenChanged(Element, bool)` after the open attribute of an HTML details element was added or removed, and `Document.DetailsGroupChanged(Node)` after an element was inserted or the name of a details element changed (one callback each per document, set by Core after parsing); the open attribute of a details element restyles its subtree | the engine's details behaviour lives in Core, the DOM only reports |
| 4.8 Core | — | `Details` and `BrowsingContext`: a click on the summary (not on a link inside it), Enter or Space on the focused summary (a cancelable synthetic click first) toggles `open`; the summary is focusable; a change of `open` queues one toggle task per element (changes before it runs fold into one event with the first old state); opening closes the open details elements of the same non-empty name in the same tree; after parsing only the first open one of a group stays open, an inserted or renamed open one closes when its group already has an open one. Tab skips the hidden content of a closed details element | HTML 4.11.1 |
| 3.3 Script.Jint | — | `HTMLDetailsElement` with `open` and `name` (reflected), `ToggleEvent` with `oldState`/`newState` | — |
| Accessibility | — | the summary of a details element reports Expanded/Collapsed by its details element's `open`; the hidden content of a closed details element is not in the tree | — |
| — | — | not done: the `::marker` pseudo-element selector (the triangle takes the summary's colour and size; custom markers by `list-style: none` and `::before`), find-in-page auto-expansion, a toggle event for an `open` attribute that the parser sets, SVG-geometry values of pointer-events | out of scope or follow-up |

### 9.62 Changes found while implementing dialog, popover and inert (#1236)

| Where | Sketch | Code | Why |
|---|---|---|---|
| 2.4, 2.6 Dom | — | `ElementState.Modal` and `ElementState.PopoverOpen` (bits 8 and 9 after the flags of #1234, so `ElementState` is a `ushort` now); `Document.TopLayer` with `AddToTopLayer`/`RemoveFromTopLayer`, `Document.BlockingModal` and `Document.IsInert(node)` (the inert attribute, or outside the topmost modal dialog and the top-layer elements above it); `Dialogs` (show, showModal, close, requestClose, returnValue) and `Popovers` (show, hide, toggle, the auto popover stack, light dismiss) with `ToggleEvent`; the focus hooks `Document.FocusedElement`, `FocusRequested` and `IsFocusable`, which Core sets | the bindings, Core and the accessibility tree all need the same behaviour, and only Dom is shared by all of them |
| 4.3.1 | `PseudoClass`, `PseudoElement` | new `PseudoClass.Modal`, `PseudoClass.PopoverOpen` (before Unknown), `PseudoElement.Backdrop`; `ElementStyle.Backdrop` | `:modal`, `:popover-open` and `::backdrop` of the UA style sheet |
| 4.4, 4.7 Layout | — | the box tree builds the top-layer elements after the root (each after its ::backdrop box), not in place; their boxes are stacking contexts painted after every layer of the root stacking context, in top-layer order; a hit on a ::backdrop hits its element; inert nodes are never hit, the hit test goes on below them | CSS Position 4, §3 |
| — | — | not done: the cancel and close events and the toggle events fire at once instead of from a queued task; `closedby`, `popover=hint` (behaves as manual), anchor positioning and `interestfor` are out of scope | the ticket leaves them out |

### 9.63 Filter effects and compositing (#1238)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.3 Css | no filter, blend or isolation properties | `PropertyId.Filter`, `BackdropFilter`, `MixBlendMode`, `Isolation`; `ComputedStyle.Filter` and `BackdropFilter` (`IReadOnlyList<FilterFunction>`, empty = none), `MixBlendMode` (`BlendMode`: normal, the separable and the non-separable modes of Compositing 1) and `Isolation` (`Auto`, `Isolate`); `FilterFunction(FilterKind, Amount)` with `Shadow` for drop-shadow (blur as the standard deviation in px, hue-rotate in degrees, the others as factors, grayscale/invert/opacity/sepia clamped to 1); the blend mode keywords in `Keyword`. A `url()` reference makes the whole filter none (SVG `<filter>` is out of scope) | the CSS-side value model of the effects |
| 4.5 Layout | stacking contexts from position + z-index, opacity, transform | also from filter, backdrop-filter, mix-blend-mode other than normal and isolation: isolate. The paint phase emits around a stacking context, after its `PushTransform`: `DrawBackdrop` (backdrop-filter), then the groups `PushBlend` (mode), `PushOpacity`, `PushFilter` (outermost first, so opacity and blending take the filtered result), or `PushBlend(Normal)` as an isolated group for a stacking context below the root with a blended child stacking context or with isolation: isolate | Filter Effects 1 and Compositing 1 painting order |
| 4.6 Paint | `PushOpacity`/`PushClip`/`PushTransform` | new `PushFilter(IReadOnlyList<FilterOperation>)`/`PopFilter`, `PushBlend(PaintBlendMode)`/`PopBlend` and `DrawBackdrop(Rect, CornerRadii, IReadOnlyList<FilterOperation>)`; `FilterOperation(FilterOperationKind, Amount)` with `Offset` and `Color` for drop-shadow (sigma Amount / 2, as box-shadow). `CompositorLayer` gains `Filter`, `BlendMode`, `Backdrop` and `Isolated`; the compositor draws clip, transform, backdrop, blend, opacity, filter around the layer's items. `IPaintPhase.UpdateLayers` also takes the filter (a change that adds or removes it paints again), and Core composites a filter animation without the paint phase | own types, as the architecture rules demand; the backend must not know CSS |
| Paint.Skia | — | `PushFilter` is a save layer with an image filter chain (blur and drop-shadow as Skia image filters with transparent edges, the colour functions as colour matrices on unpremultiplied colour); `PushBlend` a save layer with Skia's blend mode; `DrawBackdrop` a clip to the rounded rectangle and a save layer whose backdrop is the filtered layer below (blur edges clamped) | — |
| 4.8 Core | — | `filter` interpolates in transitions and keyframes (function by function, the shorter list padded with the functions' initial values, different kinds change at the midpoint) | — |
| — | — | not done: SVG filter elements, `background-blend-mode`, the canvas `filter` property; the backdrop is drawn outside the element's opacity group, so an opacity below 1 does not fade the filtered backdrop | out of scope or a follow-up |

### 9.64 Shadow DOM (#1243)

Shadow roots, slots, the flat tree, event retargeting and the scoping cascade (DOM standard 4.2.2, 4.8, 2.9; CSS Scoping 3).
Out of scope: declarative shadow DOM, `::part`/`exportparts` (since #1306, section 9.88), form-associated custom elements, custom element definitions.

| Section | Contract change | Where and how | Notes |
|---|---|---|---|
| 2 Dom | new public surface | `ShadowRoot : DocumentFragment` (`Host`, `Mode` open/closed, `DelegatesFocus`, `SlotAssignment` named/manual, `AdoptedStyleSheets` of `ConstructedStyleSheet`s, `GetElementById`, `MarkStyleSheetsDirty`); `Element.AttachShadow(mode, delegatesFocus, slotAssignment)` and `Element.ShadowRoot`; `SlotElement` (`SlotName`, `AssignedNodes`, `FlattenedAssignedNodes()`, `Assign()` for manual assignment, `slotchange`); `Node.AssignedSlot`, `Node.GetRootNode(composed)`, `Node.ContainingShadowRoot`, `Node.IsShadowIncludingInclusiveAncestorOf`; `Document.HasShadowRoots` (the fast path of documents without shadow roots) | IDs in shadow trees stay out of `Document.GetElementById`; `querySelector` does not cross shadow boundaries |
| 2 Dom | flat tree | `Node.FlatTreeChildren` (a host's shadow root's children, a slot's flattened assigned nodes or its fallback children, else the children) and `Node.FlatTreeParent` (a slotted node's slot, a shadow tree's top node's host; null for a host's child in no slot) | style inheritance, the box tree, focus order, the accessibility tree, link detection, text selection and its order (`TextRange.CompareTreeOrder`) walk it |
| 2.9 Events | retargeting | `EventTarget.DispatchEvent` builds the composed path (through slots; a not `Composed` event stops at its shadow root), retargets the target and the related target (`MouseEvent.RelatedTarget`, `FocusEvent.RelatedTarget`) per path entry, does not dispatch an event whose related target is, retargeted, the target itself, ends the path at the related target seen from outside, and clears target and related target when they stay in a shadow tree; `Event.ComposedPath()` hides closed trees from outside; focus events of `InputState` are composed | `EventTarget.Retarget(a, b)` is the standard's "retarget" |
| 4.3.2 Css | `IStyleEngine.SetShadowStyleSheets` | `AngleSharpStyleEngine`: a rule set per shadow root, `:host`, `:host()`, `:host-context()`, `::slotted()` (`ComplexSelector.Slotted`; the parser rewrites `::slotted(x)`, which AngleSharp drops, into an internal marker before parsing), the scoping cascade (normal rules: the outer context wins; `!important`: the inner), inheritance along the flat tree, `slot { display: contents }` in the UA sheet; a shadow root's dirty flags are cleared with its host's children | documents without shadow roots check one flag more |
| 4.8 Core | shadow tree sheets | `BrowsingContext.UpdateShadowStyleSheets` (from `RenderingPipeline` before the cascade): for every shadow root whose sheets are dirty its `<style>` (with its `@import`s) and `<link rel=stylesheet>` sheets in tree order, then its adopted sheets; each load once per document (by URL, a style with imports by its text), every shadow root that asked meanwhile collects again when it arrives, a canceled or failed load is tried again | `document.adoptedStyleSheets` is not there |
| 3.3 Script.Jint | — | `ShadowDomBinding`: `attachShadow`, `shadowRoot`, `ShadowRoot` (`innerHTML`, `host`, `mode`, `delegatesFocus`, `slotAssignment`, `adoptedStyleSheets`), `HTMLSlotElement` (`assignedNodes`, `assignedElements`, `assign`), `assignedSlot`, `getRootNode({composed})`, `CSSStyleSheet` (constructor, `replace`, `replaceSync`) | |
| 4.8 Core | DevTools | `DomInspector`: a host's shadow root is its first child in the Elements tab, `#shadow-root (open)`/`(closed)` (`DomNodeKind.Other`); paths and lookups cross shadow roots | no new host message |
| tests | — | `ShadowDomTests` (Dom: slotting, retargeting, related targets), `ScopingTests` (Css: scoping cascade, restyles inside a shadow tree), `InspectorTests`, `LinkAndScrollTests` (Core), `ShadowDomScreenshotTests` (Headless: the click retargeted on `web-components/shadow-dom`, a sheet linked from several instances), the demo's `inspector-shadow-root.png`; WPT `shadow-dom/` and `css/css-shadow/` (`css/css-scoping/` moved there upstream) | |

### 9.65 Custom elements (#1244)

| Section | Was | Now | Why |
|---|---|---|---|
| 2.1 Dom | every element plain | `Element.CustomElementState` (`CustomElementState`: Uncustomized, Undefined, Failed, Custom; Undefined for an HTML element with a valid custom element name or an is value; a change marks the style dirty), `Element.CustomElementDefinition` (the bindings' object), `Element.IsValue` (kept by `cloneNode`), `Element.IsValidCustomElementName(name)` | HTML 4.13: upgrades and `:defined` need the state on the element |
| 2.6 Dom | — | `Document.CustomElementReactions` (`ICustomElementReactions`: `Connected(node)` after an insert into a connected parent, `Disconnected(node)` after a removal from one, `Adopted(node, oldDocument)`, `AttributeChanged(...)` of a custom element), set by the realm's DOM bindings; told synchronously, it only enqueues | the one mutation listener slot is the inspector's (as for mutation observers) |
| 4.3 Css | — | `PseudoClass.Defined` (before Unknown); the mapper maps `:defined`, the matcher takes Uncustomized and Custom; contract tests `CssParserContract.Defined_pseudo_class` and `StyleEngineContract.Defined_matches_by_the_custom_element_state` | `:not(:defined)` hides elements before their upgrade |
| 2.2 Html.AngleSharp | — | the parser sets the is value from the `is` attribute of an HTML element | customized built-ins in markup |
| 3.3 Script.Jint | HTML element interfaces throw "Illegal constructor" | `customElements` (`define`, `get`, `getName`, `whenDefined`, `upgrade`); the HTML element constructors construct a defined custom element or hand out the element being upgraded (construction stack), so `class extends HTMLElement` with `super()` works in Jint unchanged (the constructor is a plain function returning the wrapper); `createElement(name, {is})`/`createElementNS` construct synchronously, `cloneNode` enqueues upgrades, insertion upgrades connected elements (parser, `innerHTML`); every binding method is [CEReactions] once a definition exists, reactions of the engine's own mutations run from the backup element queue in a microtask; constructor and callback errors are reported to the console (the element is failed; a failed synchronous construction in `createElement` is an `HTMLUnknownElement`, the only use of that interface so far: other unknown names still get HTMLElement); the registry's JS helpers use the realm's intrinsics captured once (`Promise`, `Reflect.construct`, `Array.from`, `String`) | ticket #1244 |
| — | — | not done: form-associated custom elements, `ElementInternals`, scoped registries, shadow DOM (own ticket); `:defined` restyles the element's subtree only (not later siblings) | scope of #1244 |
| 8 | — | `tests/reference-pages/web-components/custom-elements.html` (a counter element and a customized built-in button, styled with `:defined`) with its reference image; `CustomElementClickTests` in the headless tests clicks the counter; WPT `custom-elements/` vendored (its `.window.js` tests in `needs-javascript.txt`) | the ticket |

### 9.66 IntersectionObserver, ResizeObserver and requestIdleCallback (#1245)

| Where | Was | Now | Why |
|---|---|---|---|
| 3.3 | — | new `IScriptHost` members with defaults (nothing is observed, ids 0), answered by Core (`ScriptRunner.Observers.cs`): `CreateIntersectionObserver(ScriptIntersectionOptions, callback)`, `ObserveIntersection`, `UnobserveIntersection`, `DisconnectIntersectionObserver`, `TakeIntersectionRecords`; `CreateResizeObserver(callback)`, `ObserveResize(observer, target, ScriptResizeBox)`, `UnobserveResize`, `DisconnectResizeObserver`; `RequestIdleCallback(callback, timeout)`, `CancelIdleCallback`. New types `ScriptMarginLength`, `ScriptIntersectionOptions` (root null/document/element, root margin, sorted thresholds), `ScriptIntersectionEntry`, `ScriptResizeBox`, `ScriptResizeEntry`. The host calls an observer's callback with one argument, the entry list; an idle callback with didTimeout and the idle time left | the ticket: the observations are Core's |
| 4.8 Core | — | `Page.RenderIfNeeded` runs the observer steps after layout (HTML "update the rendering"): every document's resize observations (gather by depth, broadcast, lay out again, repeat; changes left over write "ResizeObserver loop completed with undelivered notifications." to the console as an error), then the intersection observations (the target's border box clipped by the scroll containers and clipping boxes between it and the root, and for the implicit root through the iframes of the same process to the top-level viewport; edge-adjacent counts as intersecting; an entry when the threshold index or isIntersecting changed, the first always); then lays out again if a callback changed a document. Intersection callbacks run in a task of their own after the frame. Idle callbacks run in a task behind the queued ones when no timer is due (deadline: the next timer, at most 50 ms); one whose timeout passed runs first with didTimeout | the ticket |
| 2.1 Dom | — | `Document.ImageSourceChanged` (one callback per document): called when an HTML img's src or srcset changes; Core loads the image of a parsed document's img whose source a script set and fires `load` or `error` at it (it does not delay the load event) | lazy loading sets src from an IntersectionObserver callback; before, only the images of the parsed document loaded |
| 3.3 Script.Jint | — | `Bindings/ObserverBinding.cs`: IntersectionObserver (`root`, `rootMargin` in px and %, `thresholds`, `observe`/`unobserve`/`disconnect`/`takeRecords`), IntersectionObserverEntry, ResizeObserver (`box` option), ResizeObserverEntry (`contentRect`, `borderBoxSize`, `contentBoxSize`, `devicePixelContentBoxSize`), ResizeObserverSize, `requestIdleCallback`/`cancelIdleCallback`, IdleDeadline; JS classes over native functions | the ticket's API list |
| Hosts | — | `HeadlessRenderer` with full page: after the viewport grew to the document, it writes the last frame once no frame came for 300 ms (at most 3 s), so work the resize started (images an IntersectionObserver loads) is in the image | the lazy-load reference page shows its images loaded |
| — | — | not done: IntersectionObserver v2 (`trackVisibility`), `loading="lazy"`, cross-process iframes (their targets see no root), the loop error as an `error` event at the window (console only), `scrollMargin` | out of scope or left for later |

### 9.67 Web Crypto (#1246)

| Where | Was | Now | Why |
|---|---|---|---|
| 3.3 Script | a realm knew nothing about secure contexts | `ScriptRealmOptions.SecureContext` (`bool`, init, default false): the host says whether the realm is a secure context; only then does the realm define `crypto.subtle`, `SubtleCrypto` and `CryptoKey` (`isSecureContext` reports it) | Script.Jint may reference only contracts, so the Secure Contexts rule (`MixedContent.IsPotentiallyTrustworthy` in ManagedWebEngine.Security) stays in Core |
| 3.3 Script | — | `ClonedCryptoKey(type, extractable, algorithm, usages, data)` in the `StructuredData` graph: the algorithm as a graph value, the key material as raw bytes (secret), SubjectPublicKeyInfo (public) or PKCS #8 (private) | CryptoKeys are structured-cloneable (postMessage, workers, IndexedDB) |
| 4.8 Core | — | `ScriptRunner.SecureContextOf(url, context, ownerIsSecure)`: the document's or worker's URL is potentially trustworthy, so is the document of every ancestor frame, and a dedicated worker's owner is secure (an https or srcdoc frame in an http page is not secure) | Secure Contexts, "is a secure context" |
| 3.3 Script.Jint | — | `CryptoBindings` (JavaScript on native operations of the runtime's `System.Security.Cryptography`, no package, no `*.Abstractions` contract, as TextEncoder on the runtime's encodings), in windows and workers: `crypto.getRandomValues` (integer typed arrays, 65536 bytes, `QuotaExceededError`, `TypeMismatchError`) and `randomUUID` everywhere; `SubtleCrypto` with digest (SHA-1/256/384/512), HMAC, AES-GCM/CBC/CTR/KW, PBKDF2, HKDF, ECDSA and ECDH on P-256/384/521, RSASSA-PKCS1-v1_5, RSA-PSS and RSA-OAEP: generateKey, importKey/exportKey (raw, jwk, spki, pkcs8), encrypt/decrypt, sign/verify, deriveBits/deriveKey, wrapKey/unwrapKey; errors as the specified DOMExceptions. The promises settle on the engine thread in a microtask after the arguments were copied (as the GPU bindings' promises), so a page's chain settles before its next frame. A CryptoKey's [[algorithm]] and [[usages]] are internal copies; `algorithm` and `usages` (frozen) are cached views, so changing them changes nothing. `JintRealm`'s structured clone and `StructuredDataCodec` write and read `ClonedCryptoKey` | the ticket |
| — | — | not done: AES-GCM with an iv other than 12 bytes or a tag under 96 bits, RSA-PSS with a salt other than the hash length, RSA-OAEP with a label, RSA keys with a public exponent other than 65537 (the runtime has no API for them; the operation fails with OperationError or NotSupportedError); Ed25519, X25519, Ed448, X448 (out of scope, they would need a package) | runtime limits |
| tests | — | `CryptoTests` (Core): RFC and NIST vectors (SHA, RFC 4231, RFC 6070, RFC 5869, SP 800-38A, GCM, RFC 3394, RFC 5903, RFC 6979), Wycheproof vectors for RSA, round trips, error names, tampered `usages`/`algorithm`, keys through postMessage, IndexedDB and a worker, an http page and its srcdoc frame without `subtle`; `ScriptEngineContract`: `subtle` only with `SecureContext`; reference page `web-apis/crypto.html`; WPT's WebCryptoAPI tests listed in `needs-javascript.txt` (the directory has no runnable `.html` page) | acceptance criteria |

### 9.68 WebAssembly: contract and IL compiler (#1250)

| Where | Was | Now | Why |
|---|---|---|---|
| 6 | no Wasm area | new `ManagedWebEngine.Wasm.Abstractions` (no reference, no package) and `ManagedWebEngine.Wasm.Compiler` (→ Wasm.Abstractions only). Nothing references them yet: the JS API and the wiring into the engine are their own ticket | the owner's decision: an own compiler from WebAssembly to IL, RyuJIT makes the machine code, no native building block |
| Wasm.Abstractions | — | `IWasmEngine`: `Compile(bytes)` → `IWasmModule` (throws `WasmCompileError`), `Validate(bytes)` → null or the error, `Instantiate(module, WasmImportResolver, WasmInterrupt?)` → `IWasmInstance`, and `CreateFunction`/`CreateMemory`/`CreateTable`/`CreateGlobal` for what JS creates itself (`WebAssembly.Memory`, `.Table`, `.Global`, imported JS functions). `IWasmModule`: `Imports` (`WasmImportDescriptor`: module, name, type), `Exports` (`WasmExportDescriptor`), `CustomSections`. `IWasmInstance`: `Exports` by name as `IWasmExtern` (`IWasmFunction` with `Invoke(params ReadOnlySpan<WasmValue>)` → results, `IWasmMemory` with limits, `Shared`, `Pages`, `Length`, `Grow` and `GetSpan(offset, length)` — offset is a long so memories beyond 2 GiB stay reachable; a span is valid until the memory grows —, `IWasmTable`, `IWasmGlobal`, `IWasmTag`), `Interrupt`. Types: `WasmValueType` (kind i32, i64, f32, f64, v128 or ref; a reference type is a `WasmHeapType` — func, extern, any, eq, i31, struct, array, none, nofunc, noextern, exn or a concrete type index — plus nullability), `WasmFunctionType` (structural equality), `WasmTableType`, `WasmMemoryType` (limits in pages, `Shared`), `WasmGlobalType`, `WasmTagType`, `WasmLimits`. `WasmValue` holds a number's bits, a v128 as two 64-bit halves, or a reference (an `IWasmFunction`, any host object for externref, null; a GC reference — struct, array, i31 — is an opaque object of the engine that the host may hold, pass back as a reference of its type and test with `WasmValue.IsNull`, #1257; a reference passed in must be a value of the parameter's type, else `ArgumentException`). Host functions are `WasmHostCallback(ReadOnlySpan<WasmValue> arguments, Span<WasmValue> results)`; their exceptions pass through the WebAssembly frames unchanged | the ticket's contract |
| Wasm.Abstractions | — | errors: `WasmCompileError` with `Kind` (`Malformed` for decoding, `Invalid` for validation — the specification's two categories, `Reason` in the wording of the spec tests — and `Unsupported` with `Feature`), `WasmLinkError`, `WasmRuntimeError` with `WasmTrapKind` (unreachable, memory and table out of bounds, integer divide by zero and overflow, invalid conversion to integer, indirect call type mismatch, null reference, call stack exhausted, and for GC (#1257) array out of bounds, cast failure and array too large; a null struct, array, i31 or function reference is `NullReference` with the specification's message), `WasmExhaustionError` (a RuntimeError in JS) and `WasmInterruptedError`. `WasmInterrupt`: `Request()` from any thread stops the running call at its next loop back-edge or call; it stays requested until `Reset()`; one interrupt may serve all instances of a realm (Script.Jint will connect it to `ScriptLimits.Timeout`) | the ticket |
| Wasm.Abstractions | — | threads: the engine is thread-safe, a module is immutable and may be instantiated on several threads (workers); an instance runs on the thread that calls it, one call at a time, unless its memory is shared; only its interrupt is for other threads | the ticket |
| Wasm.Compiler | — | `WasmCompilerEngine`: `ModuleDecoder` (all sections, including data count; section order, sizes, LEB128 limits, UTF-8 names), `ModuleValidator` (limits, constant expressions, segments, start, exports, the declared function references) and `FunctionCompiler`, which validates a body with the specification's algorithm (type stack, control frames, stack polymorphism after unconditional branches) and emits its IL in the same pass. Each function is a collectible `DynamicMethod` (first argument the instance), so a module is unloaded with the last reference to it. Every operand stack slot is an IL local per height and CLR type, so branches only copy the label's values; calls to own functions are direct IL calls, imports, `call_indirect` and `call_ref` go through a typed delegate of the function type. Every type has a canonical key (`ModuleTypes`: iso-recursive equivalence, each type its own recursion group until GC brings `rec`; a reference to an earlier type is that type's key, to itself `rec.0`), equal keys of one module are one string, so the signature check of `call_indirect` is a reference comparison there and a string comparison across modules and host functions; function imports match by key, so types that name other types compare by structure, not by index. Typed function references (#1257): `(ref ht)`/`(ref null ht)` over func, extern and type indices, subtyping in validation (`(ref $t)` <: `(ref func)`, non-null <: nullable), `call_ref`, `return_call_ref`, `ref.as_non_null`, `br_on_null`, `br_on_non_null` (a null reference traps with `NullReference`), `ref.func` of type `(ref $t)`, non-nullable locals checked for initialisation per block, and tables with an initialiser expression (required for non-nullable element types). GC (#1257): recursion groups, declared subtypes (`sub`, `final`, checked structurally), struct and array types (packed i8/i16 fields), the abstract heap types any, eq, i31, struct, array, none, nofunc, noextern with their subtyping, the struct, array, i31 and cast instructions, `br_on_cast`/`br_on_cast_fail`, `any.convert_extern`/`extern.convert_any` (the same object), `ref.eq` (i31 by value), extended constant expressions (i32/i64 add, sub, mul, the allocations, global.get of earlier globals); function-index element segments are `(ref func)`. Structs and arrays are CLR objects (`GcStruct`, `GcArray`: a byte array for numbers, an object array for references) that the .NET GC collects, no own collector; i31 values from -1024 to 1023 are preallocated, others allocate. Each type has a run-time type (`Rtt`: canonical key, kind, declared supertype, field layout); a key is a hash of its recursion group's text (references into the group `rec.i`, to earlier groups their keys), so keys stay short however deep types nest; casts, `call_indirect` (a subtype check) and imports (functions by subtype, immutable globals covariant, mutable globals and tables invariant) walk the supertypes and compare keys, within and across modules. Multi-value results travel as an object array. `return_call` and `return_call_indirect` leave the call depth and call with the IL `tail.` prefix, which CoreCLR honours on every platform .NET runs on (a jump where the arguments fit the caller's frame, its tail call helpers otherwise), so the stack stays constant; a large-frame function's wrapper tail-calls its body, which leaves the depth itself. The compiler keeps no static caches: the delegate types are the BCL's Func/Action (beyond 16 parameters System.Linq.Expressions creates and keeps them), host adapters are made per host function, so a module leaves nothing behind | — |
| Wasm.Compiler | — | the runtime: linear memory always in native memory (`NativeMemory`, up to the 4 GiB of a 32-bit memory, so memories beyond 2 GiB need no second path) with an explicit check of the 33-bit effective address against the length on every load, store and bulk operation; tables, globals, element and data segments (active ones at instantiation, elements before data, a trap fails the instantiation); float semantics: `min`/`max` propagate NaN as an arithmetic NaN and order −0 below +0, `nearest` rounds half to even, `neg`/`abs`/`copysign` work on the sign bit, u64 to float rounds once, the trapping conversions trap on NaN and outside the range, the saturating ones clamp. The call depth and the stack check belong to the thread, not to an instance: calls between instances go straight from frame to frame and a trap unwinds them all, so `IWasmFunction.Invoke` (the only way in from the host) saves the depth and restores it however the call ends. Every call counts the depth (at most 20,000 frames) and compares the stack pointer with the thread's stack bottom (asked once per thread from the OS: `GetCurrentThreadStackLimits` on Windows, `pthread_getattr_np` on Linux) plus a reserve of 256 KB. A function whose estimated frame (16 bytes per local, 32 per operand stack height, 1 KB more) exceeds 16 KB is entered through a small wrapper that checks the frame plus the reserve before the body's frame exists. Where the stack bottom is unknown, every call asks `RuntimeHelpers.TryEnsureSufficientExecutionStack`, and frames above 64 KB are refused as exhaustion. Deep recursion is a `WasmExhaustionError`, never a stack overflow of the process. A table's initial size above 10,000,000 elements (the JS API's limit) is an invalid module | the ticket |
| Wasm.Compiler | — | the features not compiled yet fail with `WasmCompileError` of kind `Unsupported`, `Feature` naming them (SIMD since #1254, exception handling since #1255, tail calls, typed function references and GC since #1257 are compiled): shared memory limits and the 0xFE opcodes ("threads"), the legacy exception handling form ("legacy exception handling"), the noexn heap type ("exception handling (noexn)", the contract has no heap kind for it), and memory64 limits ("memory64", out of scope). `CreateMemory` with `Shared` throws `ArgumentException` for now | the ticket |
| Wasm.Abstractions | — | how the later tickets extend the contract without a breaking change: SIMD reads and writes v128 through `WasmValue.V128`/`AsV128` as they are; exception handling adds the engine's tag creation (`CreateTag(WasmTagType)`) and an exception type carrying the tag and its payload, and exnref values travel as references of heap type exn; threads use `WasmMemoryType.Shared` and `IWasmMemory` as is (a shared memory never moves, so its spans stay valid) and allow a shared memory's instances on several threads; GC (#1257) kept the contract as it was apart from the trap kinds and `WasmValue.IsNull`: GC references travel as opaque `WasmValue` references of the GC heap types, concrete reference types carry their type index in `WasmHeapType`; the host's functions, tables and globals may use the abstract GC heap types but no concrete types (the type section is still not part of the module descriptor); memory64 (out of scope) would add an `Index64` flag to `WasmMemoryType` with a default. New interface members get default implementations that throw `NotSupportedException`, so the contract's implementations keep compiling | the ticket's open point |
| tests | — | `tests/ManagedWebEngine.Contracts.Tests/Wasm`: `WasmEngineContract` and `WasmCompilerEngineContractTests` on modules built in code with `WasmModuleBuilder` in TestDoubles (no binary fixtures): every instruction group, every trap kind, imports and exports of every kind and link errors, start functions, segments, memory and table growth, the interrupt from another thread, exhaustion, multi-value returns, tail recursion of 10 million calls (`return_call` and `return_call_ref`) and mutual tail calls through a table on a 1 MB stack, typed function references (`call_ref`, the null traps, `br_on_null`/`br_on_non_null`, initialisation of non-nullable locals, tables with an initialiser, type matching across two modules by structure), GC (`WasmEngineContract.Gc.cs`, modules as WAT through `ManagedWebEngine.Wasm.Text`: structs with packed and reference fields, arrays with data and element segments, fill and overlapping copy, i31, casts and branches on casts along declared subtypes, casts and imports across two modules with equivalent types, opaque references through the host and externref, allocation-heavy loops that do not leak and a released list whose memory falls back after a collection, validation), a module shared by instances on several threads, and the unsupported features. `tests/ManagedWebEngine.Wasm.Compiler.Tests`: decoder and validator tests for malformed and invalid modules with the specification's categories and wording; `GcSpecTests` runs the GC, function-references and tail-call files of the spec suite (29 files) with the runner of `ExceptionHandlingSpecTests`, which knows the GC results (ref.struct, ref.array, ref.i31, ref.eq, ref.any) and the spec interpreter's `spectest` module. `WasmBenchmarks` in `tests/ManagedWebEngine.Benchmarks`: a bitwise CRC-32 over 64 KiB as a module built in code against the same loop in C# | the acceptance criteria |

### 9.69 WebAssembly: exception handling (#1255)

| Where | Was | Now | Why |
|---|---|---|---|
| Wasm.Abstractions | `IWasmTag` without a way to make one; `WasmTagType` unused | `IWasmEngine.CreateTag(WasmTagType)` (WebAssembly.Tag in JS; a type with results throws `ArgumentException`); `WasmTagException : WasmException` (WebAssembly.Exception in JS) with a public constructor `(IWasmTag tag, params ReadOnlySpan<WasmValue> payload)` that checks the payload against the tag's parameters, `Tag` and `Payload`; `WasmValueType.ExnRef` ((ref null exn)); `WasmTrapKind.NullReference` also for a null exnref in `throw_ref` ("null exception reference"). Tags compare by reference: a catch clause matches an exception whose `Tag` is the same object | the JS API throws and inspects WebAssembly exceptions from the host side; design of 9.68 |
| Wasm.Abstractions | host exceptions pass through | unchanged: WebAssembly code catches only `WasmTagException` (by tag identity, or with `catch_all`/`catch_all_ref`); traps (`WasmRuntimeError`, `WasmExhaustionError`), `WasmInterruptedError` and every host exception pass every try_table unchanged, so the JS API can map them (a JS exception that wasm shall catch is a `WasmTagException` of the JS API's own tag) | the specification: traps are not catchable; the ticket |
| Wasm.Compiler | tag section, tag imports and exports, exnref and the exception opcodes `Unsupported` | decoded and compiled: the tag section (attribute 0, a function type without results, else "non-empty tag result type"), tag imports (matched by type, any `IWasmTag`) and exports, a module's own tags new per instance; `exnref`, `(ref null exn)` and `(ref exn)` as value types with (ref exn) <: exnref in the validator (the other typed references stay "GC"); `throw` (the payload boxed to `Ops.Throw`), `throw_ref`, `try_table` with `catch`, `catch_ref`, `catch_all`, `catch_all_ref`. A try_table with clauses is a CLR try region catching `WasmTagException`: its handler leaves to a dispatch after the region that restores the thread's call depth (the unwound frames ran no epilogue), tests the clauses in order, copies payload and exception into the target label's slots and branches, or throws the exception again; branches out of the region (`br`, `br_if`, `br_table`, `return`) become `leave`. Functions without try_table compile to the same IL as before | the ticket |
| Wasm.Compiler | — | with #1257 (merged after this ticket): tags carry the run-time type of their function type and import by equivalent types (canonical keys, as the spec's tag.wast requires), host tags by the key of their type; a `return_call*` inside a try_table leaves the try regions first and tail-calls after the body (IL allows no tail call in a protected region, and the callee's exceptions must not reach the function's own catch clauses); exnref is the exn hierarchy of the type system (any non-null exnref is a `WasmTagException`) | the specification |
| Wasm.Compiler | — | the legacy form (`try`, `catch`, `catch_all`, `rethrow`, `delegate`) stays `Unsupported` ("legacy exception handling"): the .NET 11 browser-wasm runtime's `dotnet.native.wasm` (microsoft.netcore.app.runtime.mono.browser-wasm 11.0.0) compiles in V8 with the legacy opcodes turned off (`--no-experimental-wasm-legacy-eh`) and fails without exnref, so it uses only the new form | the ticket's open point |
| tests | — | `WasmEngineContract`: throw and catch across functions and instances (tag identity), payloads of every type both ways (NaN bits kept), catch_ref/throw_ref rethrowing the same object, catch_all, a null exnref, traps and host exceptions through catch_all, the call depth after catching from deep recursion, tag imports. `ExceptionHandlingSpecTests` (Wasm.Compiler.Tests, through Wasm.Text): tag.wast, throw.wast, throw_ref.wast and try_table.wast; modules that need GC types or tail calls (the main module of try_table.wast uses `return_call`) are skipped with their commands and listed in the test output | the ticket |

### 9.70 clip-path and masks (#1239)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.3.1 | — | `PropertyId` plus `ClipPath`, `MaskImage`, `MaskPositionX`/`Y`, `MaskSize`, `MaskRepeat`, `MaskMode`, `MaskComposite`, `MaskClip`, `MaskOrigin` (appended); keywords for the boxes, `no-clip`, `closest-side`/`farthest-side`, the fill rules, the mask modes and composite operators (appended). `clip-path`, `mask` and `mask-*` are taken out of AngleSharp's declaration factory and parsed by `DeclarationMapper` (Masking part), the `-webkit-` aliases too (`-webkit-mask-composite` also with source-over, source-in, source-out, xor). A shape is a `CssFunction` with normalised arguments (inset/rect/xywh: four values and eight radii; circle/ellipse: radii and centre; polygon/path: the fill rule first) | CSS Masking 1, CSS Shapes 1 |
| 4.3.3 | — | `ComputedStyle.ClipPath` (`ClipPath(BasicShape? Shape, ShapeBox Box)`, null = none) with `InsetShape` (rect() and xywh() compute to it, offsets from the far edge as calc()), `CircleShape`, `EllipseShape` (`ShapeRadius`: length, closest-side, farthest-side), `PolygonShape`, `PathShape` (SVG path data as written); `ComputedStyle.MaskLayers` (`MaskLayer`: image, repeat, position, size, `MaskBox` clip and origin, `MaskMode`, `MaskComposite`; top first, at least one, compared by content) and `HasMask`. The SVG boxes (fill-box, stroke-box, view-box) compute to border-box | |
| 4.5 | — | `Box.Mask`: the mask layers' url images, resolved like `Box.Background` by the box tree builder; Core loads the mask images like the background images | |
| 4.6 | clips to (rounded) rectangles and glyphs | new `PushPathClip(PaintPath)`, ended by `PopClip`: `PaintPath(Commands, PaintFillRule)` with `PathMoveTo`, `PathLineTo`, `PathQuadTo`, `PathCubicTo`, `PathArcTo` (SVG arc parameters) and `PathClose`; new `PushMask(IReadOnlyList<MaskLayerPaint>)` / `PopMask`: `MaskLayerPaint(DisplayItem? Image, MaskLayerMode, MaskCompositeMode)`, the image a `DrawImageTiled` or `DrawGradient` already placed and clipped | own path types as `CanvasPath`; the backend needs no CSS |
| Paint.Skia | — | the path clip anti-aliased (`ClipPath` with antialias); a mask opens a save layer for the group and on its pop draws the layers into a DstIn layer, bottom first, each in its own layer with the composite as blend mode (add source-over, subtract source-out, intersect source-in, exclude xor) and for luminance Skia's luma colour filter | |
| 4.5.4, 4.5.1 | — | `clip-path` and a mask image create a stacking context; the paint phase wraps the stacking context in the path clip and the mask, inside its transform, blending and opacity groups and around its filter group (filter, then clip-path, then mask, then opacity: Filter Effects 1, §2); in a compositor layer of its own the clip and mask stay among the layer's items, so there the layer's filter applies outside them; hit testing maps the point through the transform and then tests the clip outline (curves flattened, by the fill rule): outside it nothing of the box is hit | |
| 4.8 Animations | — | `clip-path` interpolates when both shapes are of the same kind with the same reference box (polygons: same fill rule and vertex count); otherwise it is discrete | |
| — | — | not done: `clip-path: url(#…)` and `mask: url(#…)` referencing SVG elements of the document (out of scope), the old `clip` property (out of scope), `mask-border`, `-webkit-mask-clip: text`; `margin-box` falls back to the border box (fragments keep no margins); `path()` data is not validated at parse time, an error ends the path as in SVG | |

### 9.71 3D transforms (#1240)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.6.1 | `PushTransform(Matrix2D)` only | new `PushTransform3D(Matrix3D)`, popped by `PopTransform`; `Matrix3D` (16 floats in CSS `matrix3d()` order) with `Identity`, `From(Matrix2D)`, `Translation`, `Perspective`, `Then`, `Flatten`, `Map`/`Map4`, `TryUnproject`, `TryInvert`, `IsBackFacing`, `Is2D`/`ToMatrix2D`. The paint phase emits it only where the matrix is not 2D affine (so `translate3d(x, y, 0)` and `translateZ(0)` stay `PushTransform`); the Skia backend concatenates the flattened projective 3x3 (`SKMatrix` with perspective) | the 2D path stays unchanged where it suffices; flattening at every item is what CSS does at every flat element |
| 4.6.1 | `CompositorLayer.Transform` | plus `CompositorLayer.Transform3D`, drawn instead of `Transform` when set; the compositor tracks the transforms in `Matrix3D` (flattened) for the holes' bounds | a layer of a 3D transformed box keeps compositing |
| 3 CSS | 2D functions, `rotate`/`translate`/`scale` 2D | `TranslateTransform.Z`, `ScaleTransform.Z`, `RotateTransform` with an axis, `PerspectiveTransform`, `Matrix3DTransform`; `ComputedStyle.TransformOriginZ`, `Perspective`, `PerspectiveOriginX/Y`, `TransformStyle`, `BackfaceVisibility` (`PropertyId.Perspective`, `PerspectiveOrigin`, `TransformStyle`, `BackfaceVisibility`) | the ticket's functions and properties |
| 4.6 Layout | `Transforms.Of` gave a `Matrix2D` | public `TransformMatrices` in Layout.Abstractions (the matrix of a box's transform and of a parent's perspective), shared by paint, hit testing and Core's `getBoundingClientRect` (bounds of the projected border box; the matrix stays 3D inside a preserve-3d context and is flattened where it ends, as in paint). A child box takes its parent's perspective into its matrix; a `preserve-3d` box (without grouping: overflow visible, opacity 1) starts or extends a 3D rendering context whose planes (the box itself, each stacking entry, preserve-3d entries recursively) are painted back to front by the depth of their centres, each through its accumulated matrix, no plane splitting; `backface-visibility: hidden` leaves out back-facing planes, and outside a 3D rendering context every box whose own transform (with its parent's perspective) faces backwards (such a box gets no layer, so a new transform can show it again); hit testing walks the same planes front to back and unprojects the point onto each plane. A box in its parent's perspective or in a 3D rendering context paints without a layer (its matrix depends on more than its own style). `perspective` and `preserve-3d` create a stacking context | CSS Transforms 2, §5 and §6 |
| 4.8 Core | 2D matrix decomposition | lists with 3D functions interpolate as 4x4 matrices (decomposed into translation, scale, skew, perspective and a quaternion, slerped, recomposed, CSS Transforms 2, §16); `rotate` about different axes as quaternions; `perspective` (two lengths; none against a length is discrete), `perspective-origin` and the z of `transform-origin` interpolate | 3D transforms animate |
| — | — | not done: `perspective(none)` inside `transform` (AngleSharp.Css drops the declaration before the mapper sees it), clips between a preserve-3d box and its 3D entries, plane splitting, GPU compositing of 3D layers | out of scope / follow-up |

### 9.72 structuredClone, BroadcastChannel and EventSource (#1247)

| Where | Was | Now | Why |
|---|---|---|---|
| 3.3 Script | — | new `IScriptHost` members with defaults (they throw `NotSupportedException`, so other hosts are unchanged): `OpenBroadcastChannel(name, onMessage)` → `IScriptBroadcastChannel` (`PostMessage(StructuredData)`, `Close()`), the host delivering every message to the other open channels of the same name and origin as a task of the receiving realm; `FetchStream(ScriptRequest, onEvent)` → `IScriptStream` (`Close()`), the request through the page's loader like `Fetch` without the HTTP cache, reported as ("response", status, content type), ("data", binary string) per chunk while the response is open, then ("end") or ("error", text) | EventSource needs the body while the response is open; `Fetch` and `ScriptResponse` keep the whole body for fetch and XMLHttpRequest |
| 4.8 Core | the loader collected every body | `DocumentRequest.Streamed` (init): an http request skips the HTTP cache, and after redirects, cookies and the CORS check the loader hands the final URL, status, headers and the open body stream to it; other schemes and service-worker responses still collect the body (Core then streams it as one chunk). `ScriptRunner.FetchStream` reads the body in chunks on the page's thread and posts each chunk to the requesting realm's thread (a worker's request goes through the page, as its fetch does). The network contract and the network process are unchanged: the transport and `NetworkClient` already hand the body over as it arrives | the smallest change that streams; no streaming body API for scripts (out of scope) |
| 4.8 Core | — | `BroadcastChannels`, one per engine like the storage events' `WebStorage` (9.49): the open channels of every page, frame and worker (thread-safe), keyed by the origin that keys storage (`StorageOrigin`; an opaque origin reaches nobody); a runner closes its channels when it is disposed | the ticket |
| 3.3 Script.Jint | — | `MessagingBindings`: `structuredClone(value, {transfer})` (serialize and deserialize with the realm's structured clone, transferred ports neutered as by postMessage) and `BroadcastChannel` (`name`, `postMessage`, `close`, `onmessage`, `onmessageerror`; `InvalidStateError` after close) in windows and workers. `NetworkBindings`: `EventSource` (`url`, `withCredentials`, `readyState`, `onopen`, `onmessage`, `onerror`, named events, `close`): GET with `Accept: text/event-stream` and `Last-Event-ID`, credentials included or same-origin; the body decoded as UTF-8 across chunks and parsed as it arrives (BOM, CR/LF/CRLF, comments, event, data, id, retry); a status other than 200 or another MIME type fails the connection, the end of the stream or a network error reconnects after the retry time | the ticket |
| — | — | not done: BroadcastChannel across renderer processes (`--out-of-process`): each renderer has its own engine, as storage events do not cross processes either; SharedWorker, WebTransport and streamed bodies for fetch | out of scope or left for later |
| tests | — | `BroadcastChannelTests` (Core: structuredClone, channels between two pages and a worker, not to another origin), `EventSourceTests` (Core, against Kestrel: fields, a split event, reconnect with Last-Event-ID, an open stream in a worker, CORS) | the ticket |

### 9.73 WebAssembly: the JavaScript API in windows and workers (#1253)

| Where | Was | Now | Why |
|---|---|---|---|
| 6 | nothing referenced the Wasm area | `Script.Abstractions` → `Wasm.Abstractions` (the `WebAssembly` global passes through to the host's engine), Core → `Wasm.Abstractions`; the composition roots (headless host and through it the MCP server and the web host, demo, renderer program) create `Wasm.Compiler`'s `WasmCompilerEngine` | the ticket |
| Wasm.Abstractions, Wasm.Compiler | linear memory always in native memory, up to 4 GiB (9.68) | linear memory in a pinned managed array on the pinned object heap (`GC.AllocateArray(pinned: true)`), so its address never moves; new `IWasmMemory.Bytes` hands out that array, exactly `Length` long (default implementation throws `NotSupportedException`). Growing allocates a new array and copies. A memory has at most `Array.MaxLength / 65536` = 32,767 pages (just under 2 GiB): a larger minimum throws `OutOfMemoryException` (a RangeError in JS), growing beyond returns -1 | Jint's `ArrayBuffer` can only sit on a managed byte array, and `Memory.buffer` must be the memory itself, not a copy (Emscripten, Rust and .NET write through views of it). The product owner chose this over a patched Jint in the ticket's thread; the usual toolchains (Blazor too) limit memory to 2 GiB |
| Core | — | `EngineServices.Wasm` (`IWasmEngine?`, null: no `WebAssembly` global); `IScriptHost.Wasm`, `IScriptHost.CompileWasm(bytes, completion)` (compiles on the thread pool, the completion runs as a task of its own on the realm's thread, as `Fetch`'s does) and `IScriptHost.CheckWasmCompilation()`; `ScriptRunner` passes the engine to window, dedicated worker and service worker realms | the ticket: compilation runs off the event loop's thread and the promises resolve on it |
| Security | — | `CspList.CheckWasmEval()`: compiling a module is allowed by `'wasm-unsafe-eval'` or `'unsafe-eval'` in script-src (or default-src), else a `CompileError` with Chrome's message and a violation in the console; `validate` is not checked; worker realms are not checked (as for eval) | Chrome's behaviour |
| Script.Jint | — | `Bindings/WasmBindings.cs` and `.Source.cs`: the `WebAssembly` namespace, `Module` (`exports`, `imports`, `customSections`), `Instance` (frozen null-prototype `exports`), `Memory`, `Table`, `Global`, `Tag`, `Exception` (`is`, `getArg`, `traceStack`; after merging #1255 a `Tag` is the engine's tag from `IWasmEngine.CreateTag` and an `Exception` a `WasmTagException`, so modules import and export tags, an exception thrown by WebAssembly reaches JavaScript as the same `WebAssembly.Exception` object each time, and a `WebAssembly.Exception` thrown by a JavaScript import is caught by the module's `catch` of its tag; any other JavaScript exception passes through the WebAssembly frames unchanged; exnref values cannot cross to JavaScript, a TypeError as in the JS API), `CompileError`, `LinkError`, `RuntimeError`; buffer sources copied as module bytes; the import object read in the module's import order (TypeError for a missing module object, LinkError for a value of the wrong kind); ToWebAssemblyValue and ToJSValue (i64 as BigInt, v128 a TypeError, externref any JS value with null as the null reference, funcref exported functions, GC references opaque wrappers); exported functions are JS functions with `length` and a `name` (the export's name: the contract does not tell the function index), one per wasm function; a JS function that is an exported function links as that function. `Memory.buffer` is an ArrayBuffer over `IWasmMemory.Bytes`: every `Memory.grow` (also by 0 pages) detaches the old one and gives a new one; when the memory grew by `memory.grow` in wasm, the next `buffer` read does; `compileStreaming`/`instantiateStreaming` take a `Response` or a promise of one and check `application/wasm`, an ok status and an unused body (TypeError) | the ticket |
| Script.Jint | — | limits: every instance of a realm shares one `WasmInterrupt`; since #1258 the outermost call into wasm arms a timer with `ScriptLimits.WasmCallTimeout` (new in #1258, default 30 s, longer than the 5 s of `ScriptLimits.Timeout` as the owner decided: alone the longest wasm call of a Blazor start takes 1.6 s, on a machine under heavy load (two cores, four busy loops beside the test, or the full autotest run) the same call took over 5 s of wall time), counting only its wasm time (the timer stops while an imported script runs and runs on, with what is left, when that script calls back into wasm, so an endless loop in a nested call is stopped too), which requests the interrupt; an interrupted call ends the script with its own console error ("The WebAssembly code ran longer than the time limit and was stopped."). The script's own limit (`ScriptTimeLimit`, a Jint constraint in place of `TimeoutInterval`) counts the script's time without the wasm time inside it; scripts called from wasm count to the script around the call (Jint's resets inside them are ignored), so a wasm loop that calls a script each turn is still stopped; the realm's own setup (the bindings' install scripts) is not under it (#1520), so a short limit on a busy machine cannot fail the navigation that creates the realm. Traps are `RuntimeError`s carrying the JS stack, and an uncaught one shows the stack in its console line | the ticket |
| Script.Abstractions, Script.Jint | — | structured clone: `ClonedWasmModule` carries the compiled module itself (the bindings keep every WebAssembly wrapper object with its contract object in a C# table, so the clone looks a module up without calling into the script), so a `WebAssembly.Module` posted to a worker is the same compiled module (no recompilation); storing it (IndexedDB) fails with DataCloneError, the other WebAssembly objects are not serializable. A shared `Memory` is left to the threads ticket (the compiler refuses shared memory yet; Jint 4.6 has no public way to put a `SharedArrayBuffer` on existing bytes), decided in the ticket's thread | the ticket and its thread |
| tests | — | `tests/ManagedWebEngine.Host.Headless.Tests/WasmTests.cs`: a module written as text (`ManagedWebEngine.Wasm.Text`) served by a local HTTP server: imports, exports, memory from JS and its growth, a trap as RuntimeError with a stack, `instantiateStreaming` and the MIME check, a module posted to a worker, CSP with and without `'wasm-unsafe-eval'`, and the time limit stopping an endless loop. Contract tests: `WasmEngineContract` (`Bytes` is the memory for wasm code and `GetSpan`; growing, also by `memory.grow`, replaces it with a longer copy and leaves the old array as it was) and `ScriptEngineContract` (the `WebAssembly` global over `IScriptHost.Wasm` and none without it, `compile` through `CompileWasm` resolving in the host's completion, a refusal of `CheckWasmCompilation` as CompileError, a Module cloned into another realm, a Memory not cloneable). Unit tests: `CspList.CheckWasmEval` (Security.Tests) and the memory limit and `Base` after growing (Wasm.Compiler.Tests). Reference page `tests/reference-pages/web-apis/wasm.html`: a module computes a Mandelbrot set into its memory, drawn into a canvas | the acceptance criteria |

### 9.74 The host core: framework-neutral web view logic (#1261)

| Where | Was | Now | Why |
|---|---|---|---|
| 6 Hosts | all web view logic in `ManagedWebEngine.Host.Avalonia` (`WebView`, `PageSurface`, `NavigationHistory`, the automation peers) | new `ManagedWebEngine.Host.Core` (NuGet, → Host.Abstractions only, no package, no UI framework; namespace `ManagedWebEngine.Host`): `WebViewCore` owns the connection and page (CreatePage with the first viewport, Resize, the read loop), the frames (copied out of the engine's buffer into `Frame`, a `WebViewFrame` of BGRA8 premultiplied pixels with size and device scale, then `FrameAck`; `FrameReceived`), the back/forward history (`NavigationHistory`, moved), link and navigation decisions (`LinkClicked` and `UnsafeUrlContinueRequested` with `Handled`, `NavigationRequested`, `HistoryEntryChanged`, `HistoryTraversalRequested`, `FormSubmitted`, "Back to safety"), zoom (0.25–5, the scroll position kept proportionally), load state, title, cursor, scroll position and document size, the crash state with its texts and `Reload`, the commands `Navigate`, `GoBack`, `GoForward`, `Reload`, `Stop`, `ScrollTo`, and every event of the former `WebView` plus `StateChanged`, `ScrollChanged`, `CursorChanged`, `CopyRequested`, `PasteRequested`. The event args (`WebView*EventArgs`) moved with it | the owner's decision: WPF and WinForms controls on a shared core with thin wrappers ("WebView2 style"), every new feature built once |
| Host.Core | — | neutral input: `WebViewPointerInput`, `WebViewWheelInput` (DOM sign), `WebViewKeyInput` (DOM key names), `SendText` for typed and IME-committed text; positions in view units (DIPs), sent in device pixels (the view's scale, without zoom). Ctrl+V raises `PasteRequested`, the wrapper answers with `Paste(text)` | the host messages stay as they are (out of scope); they carry no IME preedit and no focus, so the IME composition stays in the framework's IME and the keyboard focus (the focus proxy) in the wrapper |
| Host.Core | — | `WebViewScrollbar`: the vertical scrollbar's range in CSS px for native scrollbar controls, and thumb geometry, hit testing (`ScrollbarPart`), page steps on the track and thumb dragging for drawn ones | wrappers draw it natively |
| Host.Core | — | `AccessibilityMirror` (`WebViewCore.Accessibility`): the engine's tree with every change applied, children in order, document node, focused node; `Changed` names a new document, the nodes whose children changed, the updated nodes (old and new) and a focus change. Filled only after `EnableAccessibility()` (as before: only when a screen reader reaches the view). `NodeBounds` gives a node's bounds scrolled and zoomed in view coordinates, `PerformAccessibilityAction` sends the node actions | wrappers map it onto their automation APIs |
| Host.Core | — | threading: the core raises every event on the `SynchronizationContext` it was given (null: the current one when `StartReading` is called); messages read on another thread are posted there and handled one after the other | — |
| 6 Hosts | — | new `ManagedWebEngine.Host.Skia` (NuGet, → Host.Abstractions, Host.Core, SkiaSharp of `Directory.Packages.props`): `WebViewSkiaPainter.Paint(core, canvas)` draws the frame, the scrollbar strip and the crash page into an `SKCanvas`; `ScrollbarTrack` and `ReloadButton` for the integration's hit testing. Its public surface names SkiaSharp on purpose; `PublicSurfaceTests` allows that namespace for this assembly only | the raw host for custom integrations |
| Host.Avalonia | `WebView` held the logic | `WebView` keeps its public API (Avalonia properties, methods and events forward to the core, with the view as sender) and gains `Core`; `PageSurface` maps Avalonia's pointer, wheel, key and text events onto the core and copies its frames into a `WriteableBitmap`; the native `ScrollBar` takes the core's range; the automation peers read the core's mirror. Kept in the wrapper as Avalonia-specific: the key and cursor mappings, the clipboard, the focus proxy | Vandle's code does not change |
| tests | — | `tests/ManagedWebEngine.Host.Core.Tests`: the core against the scripted engine connection on a queue synchronisation context, no UI framework (viewport and page creation, input mapping, history, link handling, zoom, frames and acks, crash state, events, the accessibility mirror, scrollbar geometry), the logic tests moved from the Avalonia tests (history, pushState and location, "Back to safety", form submissions, link and warning page decisions, zoom with the scroll position, reload, stop, faults, a crashed page without URL, passing messages on), and the Skia painter drawing a frame pixel for pixel. The Avalonia tests keep what tests the wrapper (surface size, properties and forwarded events, crash page, clipboard, automation peers, focus proxy, input mapping); the demo tests stay as they were | the acceptance criteria |

### 9.75 The framework-neutral DevTools core (#1262)

| Where | Was | Now | Why |
|---|---|---|---|
| 6 | the inspector's logic inside the Avalonia control | new `ManagedWebEngine.Host.DevTools.Core` (NuGet, namespace `ManagedWebEngine.Host.DevTools`, → Host.Abstractions only, no package): `DevToolsInspector(Action<HostMessage> send)` with `Page`, `IsOpen` (opening sends `SetInspectorEnabled`, `SetNetworkEnabled`, `SetDebuggerEnabled`, the breakpoints and the exception choice; nothing is sent while closed), `HandleMessage(EngineMessage)` and `Execute(command)`; the models `Elements` (`DomTreeNode` tree with `Children`, `IsExpanded` — expanding loads the children —, `HasUnloadedChildren`; `Select`, `Hover`/`EndHover`, `Styles`, `BoxModel`, `InspectMode`, `Revealed` for an inspected element), `Console` (`Entries` of `ConsoleEntry` with `RemoteObjectNode` previews that load their own properties when expanded, `LevelFilter`, `Input`, `History`, `Submit`, `StepHistory`, `Clear`; while paused it evaluates on the selected frame), `Network` (`Rows` of `NetworkRequestRow` with their texts and `Details()`, `TypeFilter`, `PreserveLog`, `SelectedRow`, which fetches the body) and `Sources` (`Scripts`, `Breakpoints`, `ShownScript`, `Paused`, `SelectedFrame`, `Scopes`, `PauseOnExceptions`, `ToggleBreakpoint`, `ResumeOrPause`, `Step`, `SelectFrame`); `DevToolsCommands` names the commands and maps F8, F10, F11 and Shift+F11 (`ForKey`); `DevToolsText` holds the texts the views show | the owner wants WPF and WinForms inspectors with the scope of the Avalonia one on a shared core |
| 6 | — | the models are observable with the BCL's `INotifyPropertyChanged` and `ObservableCollection<T>`, which Avalonia, WPF and WinForms bind to; the public-surface test allows `System.ComponentModel` and `System.Collections.ObjectModel` for that and covers the new package | no own observer type, no third-party type |
| 6 DevTools | — | `DevToolsView` keeps its public API (`Connection`, `Page`, `IsInspectorOpen`, `SelectedNodeId`, `HandleMessage`, `SourceLinkClicked`) and builds the same controls as before from the core's models; it holds no inspector state of its own beyond its controls | no visible change |
| Tests | — | `tests/ManagedWebEngine.Host.DevTools.Core.Tests`: the models against the scripted engine connection without UI; the text logic test moved there from the Avalonia tests | — |

Not done: WPF and WinForms inspectors (own tickets).

### 9.76 Persistent cookies (#1268)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.1, 6 Net.Cookies | only `InMemoryCookieStore`: every restart logs the user out | new `FileCookieStore(folder, time?) : ICookieStore, IDisposable`: the in-memory jar's behaviour (it wraps an `InMemoryCookieStore`, which tells it of every change) plus one file, `cookies.json` in the folder (`{"version": 1, "cookies": [{name, value, domain, path, hostOnly, expires, secure, httpOnly, sameSite, created, lastAccess}]}`, dates ISO 8601). Only persistent cookies (`Expires` or `Max-Age`) are written; session cookies end with the store. Read on start, expired cookies dropped; written at most every 2 s after a change (a change and a read of a persistent cookie, whose last access changed) and on `Dispose`, through `cookies.json.tmp` and a rename, serialised, so concurrent changes leave a valid file. A file that cannot be read is moved to `cookies.json.damaged-<UTC time>` with a warning on standard error, and the store starts empty. Creation and last-access times are kept, so the Cookie header order and the least-recently-used eviction (50 per registrable domain, 3000 in total) go on across restarts. `cookies.lock`, opened unshared while the store lives, guards the folder: a second store on it throws `IOException` ("in use by another engine"). Not encrypted | the owner uses the engine for everyday browsing; localStorage and IndexedDB already persist |
| 9.34 Ipc, Network | the network program's cookie jar is in memory | `ManagedWebEngine.Network --cookies <folder>` opens a `FileCookieStore` there (disposed when the program ends, which writes the file); a folder in use falls back to the in-memory jar with a warning. `NetworkProcess.Start(..., cookieFolder)` passes it, also to a network program it starts again; `RendererProcessOptions.CookieFolder` hands it to the network process of `RendererProcessManager` and of `IpcEngineConnection.Start` without a network process | the out-of-process engine keeps cookies too |
| Host.Demo | `InMemoryCookieStore` | `DemoEngine.CookieFolder` (`ManagedWebEngine/Cookies` in the local app-data folder): in process one `FileCookieStore` per process, shared by its engines and disposed when the process ends; out of process the network process's `--cookies`. When another demo has the folder, the cookies stay in memory (logged). The WPF and WinForms samples share `DemoEngine.cs` and get the same. The headless host, MCP server, test browser and renderer stay in memory | persistent cookies in the demo and for Vandle |
| — | — | not done (out of scope): a persistent HTTP cache, a UI to view or clear cookies, encryption of the cookie file (an option for Vandle: DPAPI on Windows, `ProtectedData` with the user's scope, around the file's bytes), import from other browsers | ticket |
| tests | — | `FileCookieStoreTests` (Net.Cookies.Tests): persistent cookies survive a dispose and reopen with every attribute, session cookies do not; expired cookies vanish on load; a damaged file is moved aside; concurrent writes leave a valid file; the delayed write; one store per folder; the last access survives so eviction works. The cookie contract runs against `FileCookieStore` directly (`FileCookieStoreContract`) and through the network proxies (`IpcFileCookieStoreContract`). `NetworkProcessTests`: a persistent login cookie set by a local server is still sent after the network process starts again on the same folder | acceptance criteria |

### 9.77 Browser identity: own name by default, Firefox mask per site (#1274)

The engine no longer poses as Chrome. It names itself to websites under its own name; a foreign identity (Firefox) only goes to a site the host put on the page's mask list after the person's consent, and to the split view's test page. Firefox rather than Chrome, because sites expect no Client Hints from Firefox. This reverses the plan's "carry Chrome/… and Safari/…" (plan, "Acceptance by websites").

| Where | Sketch | Code | Why |
|---|---|---|---|
| 4.9 Host | — | `UserAgentOptions` (`HostProduct`, `Version? HostVersion`, `int FirefoxVersion` default `UserAgentOptions.DefaultFirefoxVersion` = 157, `string? MaskUserAgent`; `EngineVersion` = "0.1", one constant, not the assembly version) and `UserAgents.Own/Masked(options[, platform, architecture])` → `UserAgentIdentity(UserAgent, AppVersion, Platform, Oscpu)`. Own: `<HostProduct>/<HostVersion> ManagedWebEngine/0.1 (<Linux\|Windows>; <x86_64\|aarch64>)`, versions Major.Minor below 1.0 and Major only from 1.0 on (the host's too), the architecture of the operating system; no Mozilla/Gecko/AppleWebKit/KHTML/Chrome/Safari token. Masked: `Mozilla/5.0 (X11; Linux <arch>; rv:N.0) Gecko/20100101 Firefox/N.0` or `Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:N.0) Gecko/20100101 Firefox/N.0`, or `MaskUserAgent` | in Host.Abstractions, so Core, Ipc and Cdp share one builder; `FirefoxVersion` lets a host raise the version without an engine release |
| 4.8 Core | — | `EngineServices.UserAgent` (default `new UserAgentOptions()`). Core sets `User-Agent` itself on every request: `ResourceLoader.UserAgent` is asked per http hop (redirects included) and for preflights; the WebSocket handshake takes the page's identity. Documents, subresources, fetch/XHR, beacons, workers, media and iframes all go through the context's loader. A script's own `User-Agent` header is dropped. The header is added after the CORS preflight check (it is no author header). No `Sec-CH-UA*` header anywhere | the mode is always Core's decision, never a transport default |
| 4.8 Core | — | per page (`Page.UserAgent.cs`): the host's mask list (scheme-less registrable domains, `Sites.SiteOf`) and the test flag. Masked while the committed top-level document's site is listed or the page is the test page; then every request of the page carries the masked UA, third-party hosts and iframes too. A top-level document request (and each redirect hop) is decided by its target's site, so leaving a masked site sends the own UA. Service workers follow the site of their scope (the script's URL for the script) against the engine-wide list (the last `SetUserAgentMasks` of any page); dedicated workers follow their owning document | the ticket |
| 4.4 Script | — | `IScriptHost.Navigator` → `ScriptNavigator(UserAgent, AppVersion, Platform, Oscpu)`; Script.Jint has no UA constant any more. `navigator.userAgent` is the header of the document's identity of now; `appName` Netscape, `appCodeName` Mozilla, `product` Gecko, `productSub` 20100101, `vendor` "", `appVersion` `5.0 (<Platform>)` (own) or `5.0 (X11)`/`5.0 (Windows)` (masked), `platform` `Win32`/`Linux <arch>`; `oscpu` only in the masked identity (`Linux <arch>` / `Windows NT 10.0; Win64; x64`, defined when the document's realm is created); no `userAgentData` | the ticket; on Linux aarch64 the masked platform and oscpu name aarch64, as the masked header does |
| 5 | — | host → engine: `SetUserAgentMasks(Page, UserAgentMaskSite[] Sites)` (`UserAgentMaskSite(string Site)`, as message arrays hold value records of Host.Abstractions; the complete list, to each page at creation and on every change), `SetUserAgentMaskTest(Page, bool Enabled)` (before the first navigation; no events), `ShowUserAgentMaskWarning(Page)`. Engine → host: `UserAgentMaskRequested(Page, Site, OwnUserAgent, MaskUserAgent)` ("Continue as Firefox"), `UserAgentMaskActive(Page, Site, MaskUserAgent)` (on every commit of a listed site's top-level document, and when the shown document's site enters the list), `UserAgentMaskEnded(Page, Site)` (the page committed another site's document, or the site left the list; nothing is reloaded). All registered in `IpcSerializer` | the ticket's proposal, names kept |
| 4.8 Core | — | the mask warning page (`UserAgentMaskWarningPage.cs`, embedded `Pages/ua-mask-warning.de.html` (the design) and `.en.html`, German when `CultureInfo.CurrentUICulture` is German): committed in place in the top-level frame for the shown http(s) document's URL and site, without navigation messages, so the host's history entry stays. Its `data-slot` elements are filled HTML-encoded (`site`, `own-name` = host product or ManagedWebEngine, `mask-name` = Firefox, `own-ua`, `mask-ua`). Core recognises `#ua-mask-accept` and `#ua-mask-cancel` on its own warning page only, in the activation of a button (mouse and Enter/Space), so scripts are not needed. Accept sends `UserAgentMaskRequested`; once the site enters the list the page loads the warning's URL masked (under the current navigation id, like `ContinueToUnsafeUrl`). Cancel loads the URL again in place with the page's identity (own, since the site is not listed), without an event | the ticket |
| Ipc | — | `RendererProcessOptions.UserAgent`: the renderer gets `--user-agent <json>` (`IpcSerializer.SerializeUserAgent`) for its `EngineServices.UserAgent`; `NetworkProcess.Start(…, userAgent)` passes the same argument to the network program, whose transports send the own UA when a request names none. `RendererProcessManager` keeps each page's list and test flag for restarts and passes a page's mask on to its frame pages (site isolation, 9.39) as `SetUserAgentMaskTest`, from the host's test flag and the renderer's `UserAgentMaskActive`/`UserAgentMaskEnded` | the frame pages of a masked page are masked for all their requests and report nothing |
| 4.1 Net.HttpClient | — | `HttpClientTransport.UserAgent` and `ClientWebSocketTransport.UserAgent` are init properties the composition root fills with the own identity (fallback only; null sends none); the Chrome constant is gone | the ticket |
| — | — | open: the split view, the indicator, storing the list, `WebViewCore`/Avalonia `WebView` events, popups of a masked tab and `navigator` in workers are separate tickets; CDP `Emulation.setUserAgentOverride` stays acknowledged and ignored | out of scope |

### 9.78 WebAssembly threads and cross-origin isolation (#1256)

| Where | Was | Now | Why |
|---|---|---|---|
| Wasm.Abstractions | `WasmTrapKind` without the threads traps | `WasmTrapKind.UnalignedAtomic` ("unaligned atomic"), `ExpectedSharedMemory` (wait on an unshared memory), `WaitNotAllowed` (wait on a thread that may not block); `WasmThread.MayBlock` (thread-static, default true): the host clears it on a window's thread | the threads proposal; browsers refuse to block the main thread |
| Wasm.Compiler | shared memories and the 0xFE opcodes were `Unsupported` | a shared memory (must have a maximum; imports match only shared with shared) stays in native memory (no `IWasmMemory.Bytes`, which throws `NotSupportedException`; the unshared memories keep the pinned array of 9.73) and is allocated at its maximum, at most the 32,767 pages of 9.73 (on Windows calloc commits all of it; the GC is told of the pages in use), so its base never moves and instances on several threads use one block; growing moves only its length (locked, volatile write). All atomic loads, stores, read-modify-write and cmpxchg operations, sequentially consistent through `Interlocked`/`Volatile`, alignment exactly natural (validation) and trapping when the address is unaligned; `memory.atomic.wait32`/`wait64` (0 woken, 1 not equal, 2 timed out; negative timeout waits forever; the instance's interrupt ends a wait), `memory.atomic.notify` (oldest waiters first, 0 on an unshared memory), `atomic.fence` | the ticket |
| Wasm.Compiler | call_indirect outside its table trapped with "out of bounds table access" | same trap kind (`TableOutOfBounds`), the spec tests' message "undefined element" | the spec suite's imports.wast |
| 3.3 Script | — | `ScriptRealmOptions.CrossOriginIsolated` (`bool`, init, default false): a window or worker realm defines `crossOriginIsolated` from it and has `SharedArrayBuffer` on its global only when isolated (Chrome); a window realm's `Atomics.wait` throws a TypeError; posting a `SharedArrayBuffer` is a DataCloneError unless isolated; from an isolated realm `ClonedArrayBuffer.Shared` (new, default false) carries the buffer's memory itself, and the receiving realm (isolated too) gets a `SharedArrayBuffer` over the same bytes, so `Atomics.wait`/`notify` meet across threads. Jint's SharedArrayBuffer type, its constructor over given bytes and the bytes are internal: `JintSharedBuffers` reaches them by reflection (the owner's decision: no change to Jint; a Jint update can break it, the end-to-end test of a worker waiting on a posted buffer catches that). IndexedDB's clone goes through the stored form, so a `SharedArrayBuffer` cannot be stored (DataCloneError) | Chrome's behaviour |
| Security | — | `CrossOriginIsolation`: `ParseOpenerPolicy`/`ParseEmbedderPolicy` (structured-header tokens, parameters ignored, unknown values are `unsafe-none`), `IsIsolated(secure, coop, coep)`, `AllowsResponse(origin, url, corp, coep, credentials)` (the CORP check: `same-origin`/`same-site`/`cross-origin`; without a header a cross-origin response is blocked under `require-corp`, under `credentialless` only with credentials) | HTML and Fetch |
| 4.8 Core | — | the browsing context parses COOP and COEP of the document response (about:srcdoc takes its parent's COEP); under a parent with a COEP a frame's document needs a COEP of its own and, from another origin, a CORP that lets the parent embed it, else it is blocked (console error, error page); a remote frame of site isolation is not checked yet (its document loads in another renderer that does not know the parent's policy); a top-level document is isolated with COOP `same-origin` and a COEP in a secure context, a frame with an isolated parent and a COEP of its own, a cross-origin frame only with `allow="cross-origin-isolated"` (the permissions policy's default allowlist is 'self', as in Chrome); dedicated workers inherit; no-cors requests carry the document's embedder policy (`RequestPolicy.EmbedderPolicy`) and the loader blocks a response that fails the CORP check; under `credentialless` cross-origin no-cors requests go without credentials | the ticket |
| tests | — | `ScriptEngineContract`: `crossOriginIsolated`, `SharedArrayBuffer` and `Atomics.wait` in window and worker realms, isolated or not; a shared buffer serializes as `ClonedArrayBuffer.Shared` and deserializes as the same memory, not into a realm that is not isolated. `WasmEngineContract`: atomics on two threads, wait/notify with and without timeout, misaligned atomics, shared limits. Core `CrossOriginIsolationTests`: pages with and without COOP/COEP from a local server (isolation, a shared memory a worker waits on, images and frames blocked under COEP, the permissions policy of cross-origin frames); the headless end-to-end screenshot `security/coep-images-and-frames.png`; `ThreadsSpecTests` (Wasm.Compiler.Tests) runs atomic.wast, exports.wast and imports.wast of the threads proposal (no thread blocks are vendored; the proposal's pre-2.0 "multiple tables" assertions left out) | acceptance criteria |

### 9.79 Encrypted Media Extensions with an own Clear Key (#1206)

| Where | Was | Now | Why |
|---|---|---|---|
| 6 | no DRM area | new contract `ManagedWebEngine.Drm.Abstractions` (no reference, no package) and implementation `ManagedWebEngine.Drm.ClearKey` (→ Drm.Abstractions only, no package); Core references the contract; the headless and demo composition roots set `EngineServices.KeySystems = [new ClearKeySystem()]`; in the dependency rule test's graph | the ticket: the EME machinery later key systems plug into |
| Drm.Abstractions | — | `IKeySystem` (`Name`, `SupportsInitDataType`, `SupportsSessionType`, `CreateSession(KeySessionType)`), `IKeySession` (`SessionId`, `KeyStatuses`, `GenerateRequest(initDataType, initData)` → `KeyMessage(KeyMessageType, bytes)`, `Update(response)`, `Remove()`, `Close()`, `TryDecrypt(EncryptedSample, Span<byte>)`), `KeyStatus(KeyId, KeyStatusKind)`, `EncryptedSample(EncryptionScheme Cenc/Cbcs, KeyId, Iv, Subsamples, CryptByteBlock, SkipByteBlock)`. Malformed data is an `ArgumentException` (a TypeError for the page), an unsupported type a `NotSupportedException`. A key system decrypts samples; finding them in the container is the engine's | the ticket: sessions, license request/response messages and key status in own types |
| Drm.ClearKey | — | `ClearKeySystem` (`org.w3.clearkey`, init data types `cenc` (pssh boxes of the common system id, version 1), `keyids` and `webm`, temporary sessions only); license request `{"kids":[...],"type":"temporary"}`, response a JWK set of `oct` keys (base64url, 128 bits); `cenc` as AES-128 CTR over the protected parts of all subsamples as one key stream (an 8-byte IV is the upper half of the 128-bit counter), `cbcs` as AES-128 CBC with the crypt:skip pattern, the IV again at every subsample, partial blocks in clear (0:0 = every whole block) | EME 9.1, ISO/IEC 23001-7 |
| Core | — | the MSE path decrypts: every SourceBuffer append goes through `Mp4Decryption` (own parsing of `tenc` in `sinf/schi` of `encv`/`enca`, `senc`, `saiz`/`saio` relative to the base data offset, `pssh`, `trex`/`tfhd`/`trun` sample sizes). The init segment is rewritten to the clear format (the entry's original format from `frma`; `sinf` and `pssh` become `free`), fragments are decrypted sample by sample with the element's MediaKeys and their `senc`/`saiz`/`saio` become `free`; sizes never change, so offsets stay valid. Boxes split over appends are held until complete (a moof until its mdat); bytes whose first box is no top-level MP4 box pass unchanged, so other formats and the test backend's segments are untouched. An init segment with pssh boxes fires `encrypted` (`MediaEncryptedEvent`, a new DOM event class, "cenc" and the pssh boxes) | the ticket: decryption in the MSE path before the backend, own box parsing |
| Core | — | a fragment whose key is missing fires `waitingforkey`, and the append (so `updating`) waits until `setMediaKeys` or an `update()` of the element's MediaKeys brings keys, then goes on; EME would end the append and let playback wait. Only appended MSE data is decrypted; a `src` URL of an encrypted file plays as before (fails in the backend) | follow-up if a page needs it |
| Script | — | `IScriptHost.RequestMediaKeySystemAccess(keySystem, configurations)` (Core's "get supported configuration": init data types the system takes, `distinctiveIdentifier`/`persistentState` "required" refused and "not-allowed" in the result, session types the system has, at least one capability, content types the backend plays (segments or files) with empty robustness), `CreateMediaKeys(keySystem)` → `IScriptMediaKeys` (`CreateSession(type, onEvent)`, `SetServerCertificate` → false), `IScriptKeySession` (`GenerateRequest`, `Update`, `Close`, `Remove`, `KeyStatuses`), `SetMediaKeys(element, keys)` (`InvalidOperationException` if another element uses them → QuotaExceededError). Jint: `navigator.requestMediaKeySystemAccess`, `MediaKeySystemAccess`, `MediaKeys`, `MediaKeySession` (`sessionId`, `expiration` NaN, `closed`, `keyStatuses`, `generateRequest`, `load` (TypeError for temporary, else NotSupportedError), `update`, `close`, `remove`, `message`, `keystatuseschange`), `MediaKeyStatusMap`, `MediaKeyMessageEvent`, `MediaEncryptedEvent`, `HTMLMediaElement.mediaKeys`, `setMediaKeys`, `onencrypted`, `onwaitingforkey`; configurations cross as JSON, bytes as binary strings. Not in secure-context checks (every page sees the API) | the ticket's Script.Jint list |
| tests | — | `tests/ManagedWebEngine.Contracts.Tests/Drm`: `KeySystemContract`, the abstract contract suite of `IKeySystem`/`IKeySession` every key system runs (a derived class gives the key system, init data naming a key id, the content key and the license response to a request): own session ids, a license request message, `ArgumentException` for init data and responses that do not parse, `NotSupportedException` for an unknown init data type and an unsupported session type, no status and an unchanged sample without the key, the key "usable" after the license, cenc (subsamples) and cbcs (1:9 pattern) samples encrypted in the test with the content key decrypted in place, `Remove` and `Close` drop the keys; `ClearKeySystemContractTests` runs it against Clear Key | review of #1206: CLAUDE.md test rules |
| tests | — | `tests/ManagedWebEngine.Drm.ClearKey.Tests` (NIST SP 800-38A F.5.1 CTR and F.2.1 CBC vectors, subsamples, patterns, the license JSON of EME's example); Core.Tests `Mp4DecryptionTests` (a fragmented MP4 built in code, encrypted with the test-time encryptor `CencEncryptor` of Contracts.Tests) and the page flow in `MediaTests`; Contracts.Tests `Encrypted_segments_play_after_clear_key_decryption` in the GStreamer and Media Foundation contract classes (the backend's own fragmented clip encrypted at test time, decrypted with `Mp4Decryption` linked as source, played to the end) | the ticket's acceptance criteria |
| WPT | — | the Clear Key pages of `encrypted-media/` that need no playback of encrypted media files are vendored (README), reported in the nightly run of every page; the playback pages need the encrypted media files of `encrypted-media/content/` and a real backend, not vendored | the ticket: "if the runner exists" |
| Core | — | malformed or unsupported encryption fails the append as invalid data (the SourceBuffer's `error`, then `endOfStream('decode')`) instead of passing encrypted bytes on: a trun sample count larger than its box or the fragment allows, a sample of an encrypted track outside its fragment, a senc with more entries than samples, an absolute base data offset in the tfhd of an encrypted track, and a protection scheme other than `cenc` and `cbcs`. `abort()` also ends the pass-through of bytes that were no MP4 | review of #1206 |
| Demo | — | `EncryptedMediaSample.html`, linked from the start page (and served by the web host): on opening the Clear Key license exchange up to the key status "usable", then "Load" plays the encrypted test video of WPT `encrypted-media/content` (its key id and key from `content-metadata.js`) through MSE; its screenshot test runs the exchange with the test media backend (`demo/encrypted-media-sample.png`). `DemoEngine.Services()` gives the test the demo's services | review of #1206 |
| out of scope | — | PlayReady, Widevine, persistent sessions (`persistent-license` is refused by Clear Key), key rotation through `seig` sample groups, `cens`/`cbc1` | the ticket |

### 9.80 Multi-column layout (#1241)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.3.3 (Css) | no multi-column properties | `PropertyId.ColumnCount`, `ColumnWidth`, `ColumnFill`, `ColumnSpan`, `ColumnRuleWidth`, `ColumnRuleStyle`, `ColumnRuleColor`, `BreakBefore`, `BreakAfter`, `BreakInside` (AngleSharp expands `columns` and `column-rule`); `ComputedStyle.ColumnCount` and `ColumnWidth` (null = auto), `ColumnFill`, `ColumnSpanAll` (the table cell's colspan keeps the name `ColumnSpan`), `ColumnRuleWidth` (0 when the rule style is none or hidden), `ColumnRuleStyle`, `ColumnRuleColor` (currentcolor resolved), `BreakBefore`, `BreakAfter` (`BreakBetween`), `BreakInside`, `ColumnGapIsNormal` (column-gap: normal is 0 in flex and grid but 1em in multicol) and `IsMulticolContainer`; new keywords `balance`, `balance-all`, `avoid`, `avoid-page`, `avoid-column`, `page`, `recto`, `verso` | CSS Multicol 1 and the column values of CSS Fragmentation 3 |
| 4.5.2 | five formatting contexts | unchanged `FormattingContextSet`: the own layout's dispatcher picks its internal multicol context for a block container with column-count or column-width (which establishes a block formatting context); it lays the contents out with the block or inline context as one column and cuts that flow into columns at the breaks between blocks and lines, so the shared block and inline layout stay as they are | no new entry the hosts have to fill |
| 4.5.3 | a box has one fragment, an inline box one per line | a box cut by a column break has one fragment per column (sliced: the top border and padding only in the first, the bottom ones only in the last), so hit testing, selection and getClientRects see every piece; `BoxFragment.ColumnRules`: the rule rectangles of a multi-column container, relative to its border box | fragments per column |
| 4.5.4 | — | the paint phase draws each column rule as a border line (`DrawBorder` with only the left side, as wide as the rule) in column-rule-style and column-rule-color, after the container's border and before its content | CSS Multicol 1, 4.2 |
| — | — | not yet: nested fragmentation beyond one level (a nested multi-column container is monolithic in the outer one), widows and orphans, pagination, `::column` | out of scope of #1241 |

### 9.81 New windows and popups: window.open, target=_blank, opener (#1270)

| Where | Was | Now | Why |
|---|---|---|---|
| 5 | `CreatePage(Page, Width, Height, DeviceScale, Proxy)` | `CreatePage(…, Proxy = null, Opener = null, OpenerRequest = null)`: a popup the host accepted names the page that asked and the request id; in the same engine the new page becomes the window `window.open` returned (its name, `window.opener`). An unknown opener or request makes a page without opener | the engine never creates pages on its own: the host creates them |
| 5.1 | — | `DeclineNewWindow(Page, RequestId)`: the host opens no window for the request (no handler, or declined); the returned window reports `closed` | without a handler the request is declined, as blocked |
| 5.2 | `LinkClicked`/`FormSubmitted` for `_top`, `_blank` and every other target in a frame | decided: a link or form whose target is another window does **not** carry the target in `LinkClicked`/`FormSubmitted`; it becomes `NewWindowRequested(Page, RequestId, Url, Name, Features, NoOpener, UserGesture, Method = null, Body = null, ContentType = null)` for `_blank` or a name no window of the engine has, and `NavigationRequested` (a form with POST: `FormSubmitted`) of the named window's page when the engine has one. `_self`, `_parent` and `_top` stay as before (`LinkClicked`/`FormSubmitted` of the page); `<base target>` is the default target. `WindowFeatures(Left, Top, Width, Height, Popup)` carries the size and position of `window.open`'s features (CSS px, null: not given); nothing else of the features | one message for every way a page asks for a window; the host answers it the same way |
| 5.2 | — | `WindowCloseRequested(Page)`: `window.close()` of a window a script may close (opened by a link, form or script of a page, or with one history entry); the host closes the window and the page | the host owns its windows |
| 3.3 Script | — | `IScriptHost.OpenWindow(url, target, features)`, `OwnWindow`, `Opener`, `DisownOpener()`, `WindowName` (get/set), `ListenWindowMessages(callback)` (data, sender origin, sender window); `IScriptWindow` (`Closed`, `Name`, `Opener`, `Close()`, `Navigate(url)`, `PostMessage(data, targetOrigin)`), one object per window and realm so the realm keeps identity. All default to no windows | the realm stays engine-agnostic |
| Script.Jint | — | the window realm defines `open`, `opener` (setting null disowns it), `name`, `closed`, `close`, `focus`/`blur` (no-ops), `postMessage(message, targetOrigin \| {targetOrigin, transfer}, transfer)` (structured clone with transfer; "/" is the own origin, "*" any, an invalid one a SyntaxError) and `onmessage`; another window is a small frozen WindowProxy: `closed`, `close()`, `focus()`, `blur()`, `name`, `opener`, `location` (href/assign/replace navigate it), `postMessage`, `window`/`self`. Its document is not reachable (no same-origin access through the proxy). Placed in the messaging bindings, which own `MessageEvent` and the structured clone | the ticket's login popups need messages and close, not DOM access |
| 4.8 Core | — | `Windows`: one `WindowHandle` per page (name, opener, opened by script, closed) and the popups waiting for the host's answer; target names are found among all top-level windows of the engine (not among iframes). Transient user activation: a pointer press, a key press (not a lone modifier or Escape) or an accessibility Click; it lasts 5 s and a popup consumes it. A new window without it is blocked with the console warning "Blocked opening '<url>' in a new window because the request was made without a user gesture (popup blocked)." and no message. A `target=_blank` link opens without opener unless `rel=opener`; `rel=noopener`/`noreferrer` and the features `noopener`/`noreferrer` too (`window.open` then returns null). `window.open` in a frame opens its popups from the page's top-level window. A named window that still waits for its page keeps the last navigation asked of it and gets it once the host created the page. A frame has its own window for `_self` and `postMessage` to itself; since #1287 `window.open(url, '_parent')` from a frame navigates the parent and returns `window.parent`, and a frame's message to its parent or `top` carries the frame as `event.source` (a restricted WindowProxy of the frame in the receiver's realm). Out of process every renderer keeps its own windows: a named target finds only windows of the same renderer, so there a name opens a new window each time | HTML's rules for choosing a navigable, Chrome's popup blocker |
| 3.3 Script | — | `IScriptHost.ParentWindow`, `TopWindow` (default: `OwnWindow`), `FrameCount` (default 0) and `FrameElement` (default null); `IScriptWindow.Parent` and `Top` (default null: the window itself). Script.Jint defines `window.parent`, `frames` (replaceable), `top` (not replaceable), `length` and `frameElement`: the window itself on a top-level page; in a frame `parent` and `top` are the small WindowProxy of the embedding and the top-level window (the realms of different documents are separate engines; since #1325 a same-origin frame reaches its parent's and top's document and globals through the forwarding layer between realms, a cross-origin one does not), `frameElement` the `<iframe>` element when the embedding document is of the same origin. A frame whose parent lives in another renderer is the top of its own page there and gets its own window | testharness.js walks `w.parent` to `top` on every result dispatch; without them no WPT testharness page reported a result (#1287) |
| 3.3 Script | — | `IScriptHost.ContentWindow(iframe)` and `FrameAt(index)` (default null: a host without frames); `IScriptWindow.Length` (default 0). Script.Jint defines `HTMLIFrameElement.prototype.contentWindow` (the same small WindowProxy as a frame's `parent`: `postMessage`, `location` with `href`/`assign`/`replace` navigating the frame, `closed`, `name`, `parent`, `top`, `frames`, `length`, `window`/`self`; one object per frame and realm, also after the frame navigated) and `contentDocument` (null until #1325, see the next row), and `window[i]`/`frames[i]` through an object between `Window.prototype` and `EventTarget.prototype` (where browsers keep the named properties object; Jint's global object cannot answer index keys itself). Core: the frames of a document are its nested contexts whose iframe is still in it, in document order (since #1401 only those in its document tree, HTML's "document-tree child navigables": an iframe in a shadow tree has its `contentWindow`, but is not in `frames`, `length` or `window[i]`, 9.104); `contentWindow` is null for an iframe not in the document or without a context (beyond the nesting limit; since #1380 an iframe a script inserts gets one at once, 9.95), `length` no longer counts a removed iframe, and the window of a removed frame reports `closed`. A message to a frame arrives with the page's origin and the page's window as `event.source`, which is the frame's `window.parent`; the frame's reply through it names the frame's `contentWindow` as source. A frame in another renderer (site isolation) has no document here: its window is `closed` false and `postMessage` to it delivers nothing (no relay through the host) | embedded widgets talk to their frame through `iframe.contentWindow.postMessage` (#1324) |
| 3.3 Script | — | `IScriptWindow.SamePage` (default false) and `IScriptWindow.SameOriginRealm` (default null) (#1325): whether a window is of the realm's own page's frame tree, and the realm of its current document while that document is of the same origin and in this process; asked on every access, so a kept window is checked again after its frame navigated. Core: a frame's window (`ContextWindow`) and the page's top-level window (`ScriptWindow` of the same page) answer with the context's `ScriptRunner.Realm`, created on this first access for a document without scripts of its own; a document in an iframe with `sandbox` without `allow-same-origin`, or nested in one (`BrowsingContext.SandboxedOrigin`), counts as of an opaque origin here: it reaches no other document (also no `frameElement`) and no other document reaches it, whatever its URL's origin. Script.Jint: `iframe.contentDocument` is the frame's document while it is of the same origin (null otherwise), and a window of the frame tree (`contentWindow`, `frames[i]`, `parent`, `top`) is a forwarder: same-origin, every property reads, writes and calls the frame's global object (`window`, `self`, `frames`, `parent`, `top`, `opener` and `postMessage` stay the restricted window's, so identity holds and a message still comes from the sender); cross-origin, the restricted properties of #1324 answer, `then` and symbols are undefined, and everything else throws a `SecurityError` DOMException "Blocked a frame with origin \"<origin>\" from accessing a cross-origin frame." (Chrome's wording). The forwarding layer (`JintRealm.Forwarding.cs`; Jint 4.6.2 has no public API for several realms in one engine): primitives pass as they are; nodes, events and event targets become the receiving realm's own wrapper of the same DOM object (each realm keeps its own wrapper: the first wrapper takes `ScriptWrapper`, other realms keep theirs in a table of their bindings, so a frame's wrapper and its expandos stay when the page touches the node); another realm's global object becomes the forwarder of that window; functions and other objects become one JS `Proxy` per target and realm (get, set, has, delete, call, construct) whose traps run in the owning engine: its time limit starts when the call enters a realm that runs nothing, the caller's limit does not count that time (as WebAssembly time, #1258), and what the owner throws (a limit included) comes back as an error of the caller's realm with the same name and message. Layout, style and scroll calls on a node (`getBoundingClientRect`, `getComputedStyle`, `offset*`, `client*`, `scroll*`) go to the host of the node's document's realm, so a frame's node answers from the frame's layout, in the frame's viewport. A listener of the page on a frame's node is called in the page's engine (listeners live on the DOM target). Limits: identity holds within a realm only (a node or object is a different script object in each realm, expandos on a node's wrapper are not seen in the other realm, `instanceof` uses the accessing realm's prototypes; a proxy's prototype and own keys are not forwarded); since #1381 every frame has a document from its creation on (its initial about:blank document, 9.26), so `contentDocument` is there right after the insertion; a remote frame's window throws as a cross-origin one once its document loaded in the other renderer; a function of a realm that is gone throws a TypeError; recursion that bounces between realms is limited by each engine's own recursion limit only; the debugger pausing inside a frame function called from the page was not tried. Not: `document.domain`, frames in another renderer process, `<object>`/`<embed>` | same-origin editors, embedded apps and Speedometer's runner reach their frame's document and functions (#1325) |
| 3.3 Script | `contentDocument` null until the frame's first document loaded | (#1381) the forwarding layer works unchanged on a frame's initial about:blank document (9.26): `iframe.contentWindow` is non-null and `iframe.contentDocument` (same origin as the page) is there synchronously right after the iframe was inserted, by the parser (an inline script after it sees it) or by a script, `contentWindow.document === contentDocument`, and what a script writes into it (`body.innerHTML`, `appendChild`) is rendered in the frame; the frame's realm is made on that first access. With a `src` the loaded document replaces it (the same `contentWindow`, a new `contentDocument`). A sandboxed iframe without `allow-same-origin`: `contentDocument` null. Site isolation: with a cross-site `src`, the page reaches the initial document until the remote frame reports its document loaded (`RemoteFrameState.Loaded`, the only news of the remote renderer); from then on `contentDocument` is null and `contentWindow` is the cross-origin window. Not: `document.open`/`write`/`close` (the engine has no `document.write`) | ad, consent and widget scripts create an iframe and fill its document at once |
| 4.8 Core | — | `EngineServices.PopupsWithoutOpener` (init, default false): every popup opens as with noopener. The renderer program sets it: out of process every page has its own renderer, so a popup cannot reach its opener (the relay through the host is not built, as the ticket's open point says) | the ticket |
| Host.Core | — | `WebViewCore.NewWindowRequested` (`WebViewNewWindowRequestedEventArgs`: Url, Name, Features, NoOpener, UserGesture, `NewWindow`): a handler sets `NewWindow` to the core of a new view (of any wrapper, not shown yet); the core takes it over on its own connection (a page id from 2^30 upwards, `CreatePage` with the opener, the navigation with a form's method and body) and passes it its page's messages, because a connection has one reader. When the reading core stops reading (its window closes) or its page closes while popups are open, the first popup takes the read loop over and passes the messages on to the others (and to the opener's view while its page is open); a closed popup's own popups go to its opener. Left null, the core declines. `WindowCloseRequested` event and `ClosePage()`. The Avalonia `WebView` forwards both events | once for Avalonia, WPF and WinForms |
| hosts | — | demo: a popup opens a new `MainWindow` sized by the features (page area plus the toolbar), placed at left/top, closed on `WindowCloseRequested`; test browser: a popup becomes another page of the session (shown at once, a page switcher above the page, closed on `WindowCloseRequested`); CDP: a popup becomes a new target with `openerId`, auto-attached, so Playwright's popup event fires, and its `window.close()` closes the target; MCP: a click that opens a new window declines it and navigates the session's page to it, saying so; a new window asked for outside a click (a timer) is declined at once; headless render: popups are declined | the ticket |

### 9.82 Script dialogs: alert, confirm, prompt and beforeunload (#1271)

The engine and the controls stay UI-free: the engine asks the host with a message and waits; the host core offers an event whose
handler answers, at once or later; without a handler the defaults apply (alert OK, confirm false, prompt null, beforeunload leave).

The flow of a dialog: a script calls `confirm("Sure?")` → `IScriptHost.ShowDialog` → Core publishes
`JavaScriptDialogRequested(Page, RequestId, Confirm, "Sure?", null, Origin)` and the engine thread waits in
`Page.ScriptDialogHost.Show` → the host shows its dialog and sends `JavaScriptDialogClosed(Page, RequestId, Accepted, Text)` →
`Engine.Enqueue` hands it to the waiting page on the host's thread (like the paused debugger, 9.55) → the script goes on with
the answer. While it waits the engine thread runs no other task (no timers, input, rendering, navigation: HTML "pause"), so the
last frame stays; every other message waits in the queue. `ClosePage` (or the engine's end) ends the wait with the defaults.

The flow of leaving a page: `Navigate`, `Reload` and `RequestClose` first fire `beforeunload` (`BeforeUnloadEvent`, cancelable)
at the top-level document's window. When it was canceled (`preventDefault()`, a non-empty `returnValue`, or an `onbeforeunload`
handler that returned a value) and the document has sticky user activation (a mouse button or key was pressed in the page since
it was shown), the engine asks with `JavaScriptDialogRequested(…, BeforeUnload, "", null, Origin)`. Leave goes on; Stay ends
the navigation with `NavigationFailed(Cancelled)` before `NavigationStarted` (the host core then restores its history entry and
address), or answers `RequestClose` with `CloseCancelled`. A page without handlers, or one the person never used, leaves at once.

| Where | Sketch | Code | Why |
|---|---|---|---|
| 5 | — | host → engine `JavaScriptDialogClosed`, `RequestClose`; engine → host `JavaScriptDialogRequested`, `CloseAllowed`, `CloseCancelled`; `JavaScriptDialogKind` (byte). All in `IpcSerializer` | the ticket; "answered by permission" is `CloseAllowed` |
| 3.3 Script | — | `IScriptHost.ShowDialog(ScriptDialogKind, message, defaultText)` → `ScriptDialogAnswer(Accepted, Text)` (default implementation: the defaults). Jint defines `alert`, `confirm`, `prompt` and `print` (a no-op) on windows only, not in workers; the time a dialog was open does not count against the script's time limit (the constraints restart) | the ticket |
| 2 Dom | — | `BeforeUnloadEvent` (`ReturnValue`), `Document.HasStickyUserActivation`; the bindings: the `BeforeUnloadEvent` interface (not constructible), `onbeforeunload` on the window and `<body onbeforeunload>` (window-reflecting), the "OnBeforeUnloadEventHandler" return value rule | HTML |
| 4.8 Core | — | `Page.Dialogs.cs` (`ScriptDialogHost`, `MayLeave`), `ScriptRunner.Dialogs.cs`. A cross-origin iframe gets no dialog (the defaults and a console warning), as Chrome does. Only the top-level document's `beforeunload` is fired; iframes' are not yet. Hidden pages: the engine has no visibility state, so a page's dialog is always asked (the host decides when it shows it) | Chrome |
| Ipc | — | no change: the renderer's heartbeat is answered by `IpcEngineServer`'s read loop, not by the engine thread, so a renderer whose page waits for a dialog does not count as hung, and the answer reaches `Engine.Enqueue` from that loop | the ticket's open point |
| in-process | — | the engine thread is shared by the pages of an in-process engine: while one page waits for a dialog, the other pages of that engine wait too (out of process each page has its own renderer) | known limit |
| Host.Core | — | `WebViewCore.JavaScriptDialogRequested` (`WebViewJavaScriptDialogEventArgs`: `Kind`, `Message`, `DefaultText`, `Origin`, `Handled`, `Accept(text?)`, `Dismiss()`, only the first answer counts), `RequestCloseAsync()`; the Avalonia `WebView` forwards both | the ticket |
| hosts | — | the demo window shows a small modal box over the window (title with the origin, "This page" for an opaque one); the test browser an HTML `<dialog>` over the frame; headless `render` answers with the defaults and prints `[dialog.confirm] … -> false` with `--console`; CDP `Page.javascriptDialogOpening`/`javascriptDialogClosed` and `Page.handleJavaScriptDialog` (without a client with Page enabled the defaults answer at once; `Target.createTarget` for about:blank now answers after its document committed, as in Chrome, so a client's first evaluation or navigation is not cut off by it); MCP reports the dialog in the tool's result, `handle_dialog(accept, text?)` answers it, other tools fail naming it | the ticket |
| tests | — | Core `ScriptDialogTests` (confirm, prompt, the script waits, beforeunload stays and leaves, no handler or no activation leaves at once, `RequestClose`), Host.Core `JavaScriptDialogTests` (defaults, answers later, history restored, `RequestCloseAsync`), the headless end-to-end test (in and out of process), MCP `handle_dialog`, a Playwright dialog test, the web host's dialog message and the demo screenshot `screenshots/demo/js-dialog.png` | acceptance criteria |

### 9.83 Downloads and blob URLs (#1272)

| Where | Was | Now | Why |
|---|---|---|---|
| 5 Messages | — | `DownloadId` (`long`, numbered by the engine). Engine → host: `DownloadStarted(Page, Download, Url, SuggestedFileName, MimeType, TotalBytes?)`, `DownloadData(Page, Download, byte[] Chunk)` (at most `DownloadData.MaxChunk` = 64 KiB, in order, compared by content), `DownloadFinished(Page, Download, bool Failed, string Reason)`. Host → engine: `AcceptDownload(Page, Download)`, `CancelDownload(Page, Download)`. `NavigationError.Download` | the engine fetches a download with the page's cookies, proxy and network process; the host, not the sandboxed renderer, writes the file |
| 5 Messages | — | the flow: the engine sends `DownloadStarted` and waits. `AcceptDownload` → `DownloadData` chunks, one per engine task, then `DownloadFinished(Failed: false)`. `CancelDownload` (before or between chunks) → no more data, `DownloadFinished(Failed: true, "Cancelled.")`. Closing the page fails every open download. `DownloadFinished` is always the last message of a download. A top-level navigation that turns out to be a download sends `DownloadStarted`, then `NavigationFailed(Download, "The URL is a download.")` and `LoadStateChanged(Complete)` for it: the document is not replaced, nothing is committed | the page stays on its document and the host's history is unchanged |
| 4.8 Core | a navigation response that is not HTML showed the error page "cannot be shown" | it is a download on `Content-Disposition: attachment`, or for a content type a browser neither renders nor shows inline (everything but HTML, `text/plain`, `text/css`, `text/javascript`, `application/javascript`, `application/json`, `text/xml`, `application/xml`, `*+xml`, `*+json`, `image/*`, `audio/*`, `video/*`); those keep the error page. file: URLs of `.zip` and `.pdf` get their type | the ticket: zip, pdf, exe arrive as files |
| 4.8 Core | `<a download>` navigated | `<a download[=name]>` downloads its href with the given name when it is same-origin, `data:` or `blob:` (the document stays, no `LinkClicked`); a cross-origin one navigates (as Chrome). The file name: `Content-Disposition` (RFC 6266, `filename*` of RFC 8187 in UTF-8 or ISO-8859-1 before `filename`), else the attribute, else the URL's last path segment, else "download"; sanitised (no path, no `\ / : * ? " < > |` or control characters, no leading or trailing dots and spaces, Windows device names prefixed with `_`, at most 200 characters) | — |
| 4.8 Core, 3.3 Script | `URL.createObjectURL` took only a `MediaSource` | `IScriptHost.CreateBlobUrl(bytes, type)` (default: `NotSupportedException`); `URL.createObjectURL(blob)` makes `blob:<origin>/<uuid>`, `revokeObjectURL` removes it. The page's blob URL store keeps each URL with the document's or dedicated worker's runner that made it and drops them when it ends (a worker's URLs are its own); a service worker has none. The resource loader reads `blob:` URLs from it, so `fetch`, XHR, `<img>`, `<a>` and navigations load them; a revoked or unknown one is a network error | File API 8 |
| Host.Core | — | `WebViewCore.DownloadRequested` (`WebViewDownloadRequestedEventArgs.Download`, a `WebViewDownload` with `Url`, `SuggestedFileName`, `MimeType`, `TotalBytes`): the handler accepts with `Accept(Stream)` (the host keeps and disposes the stream) or `Accept(path)` (the core writes the file and deletes it again on failure or cancel), or calls `Cancel()`, now or later (after a save dialog); without a handler the core cancels. Then `DownloadProgressChanged` (`ReceivedBytes`) and `DownloadCompleted` (`State`: Completed, Cancelled, Failed, with `Reason`). A navigation that turns out to be a download restores the history and the address it had before | the owner's decision of #1261: new web view features land in the core |
| Host.Avalonia | — | `WebView.DownloadRequested`, `DownloadProgressChanged`, `DownloadCompleted` forward the core's; without a handler on the view the download is cancelled | the ticket; WPF and WinForms reach it on `Core` |
| Hosts | — | the demo window asks with the storage provider's save dialog (the Downloads folder first) and shows a line below the page with progress and Cancel; the headless `render` command fails with "the URL is a download (name, type)"; the MCP server answers `navigate` with the file's name, type and size and does not save it; the test browser's server accepts every download, collects it and sends it to the client as a `download` message followed by its bytes, which the person's browser saves | — |
| Cdp | `Browser.setDownloadBehavior` was accepted and ignored | `allow` saves into `downloadPath` under the suggested name, `allowAndName` under the guid (as Playwright asks), with `Browser.downloadWillBegin` and `Browser.downloadProgress` (`inProgress`, `completed`, `canceled`) to the client that set it; otherwise downloads are refused. A navigation that is a download fails with `net::ERR_ABORTED` | Playwright's `waitForEvent('download')` |
| tests | — | Core: an attachment (in chunks, `filename*`), a zip by its type with cancel, `<a download>` of a same-origin, a `data:` and a script-made `blob:` URL, a blob URL fetchable until revoked, cancel between two chunks, file names and download types; host core (no handler: cancelled; accept to a stream with progress; a file removed on cancel; the history after a download); message round trips; Playwright's download; the web host's download; the demo window's download line (`screenshots/demo/download.png`) | the acceptance criteria |

### 9.84 Smooth scrolling and CSS scroll snap (#1292)

| Where | Was | Now | Why |
|---|---|---|---|
| 2 CSS | `scroll-behavior` and the scroll snap properties were dropped | `PropertyId.ScrollBehavior`, `ScrollSnapType`, `ScrollSnapAlign`, `ScrollSnapStop`, `ScrollPaddingTop/Right/Bottom/Left`, `ScrollMarginTop/Right/Bottom/Left`; `ComputedStyle.ScrollBehavior` (`Auto`, `Smooth`), `ScrollSnapAxis` (`None`, `X`, `Y`, `Block`, `Inline`, `Both`), `ScrollSnapStrictness` (`Proximity`, `Mandatory`), `ScrollSnapAlignBlock`/`ScrollSnapAlignInline` (`None`, `Start`, `End`, `Center`), `ScrollSnapStop` (`Normal`, `Always`), `ScrollPadding*` (`LengthPercentage`, auto is 0) and `ScrollMargin*` (px); none inherited. The shorthands `scroll-padding`, `scroll-margin` and their `-block`/`-inline` forms and the logical longhands map to the physical sides of horizontal-tb, left-to-right writing | the ticket |
| 3.3 Script | `ScrollElement(element, left, top)`, `ScrollIntoView(element, alignToTop)`, `ScrollViewport(x, y)` | each takes the call's `ScriptScrollBehavior` (`Auto`, `Instant`, `Smooth`, from the options' `behavior`); `ScrollElement` and `ScrollViewport` also `relative` (scrollBy). The bindings read `behavior` from the options object of `scrollTo`, `scrollBy`, `scroll` (window and elements) and `scrollIntoView`; `onscrollend` is an event handler | the ticket: `behavior: 'smooth'` was ignored |
| 4.8 Core | every scroll was instant | per browsing context `ScrollAnimations` (a time-based ease-in-out, its duration `15 ms × √distance`, at most 700 ms; a new target retargets from the current position) and scroll snap (`ScrollSnap`, CSS Scroll Snap 1): script scrolls snap and animate with `behavior: 'smooth'` or `auto` on a scroller with `scroll-behavior: smooth` (the viewport takes the root element's properties), so fragment navigations and `location.hash` animate on such pages. Wheel, keys and scrollbar paging over a snap container animate to the snap position in their direction (the next item even for a short wheel step; from the target of a running animation, so steps add up), the end of a scrollbar drag snaps to the nearest one; mandatory always snaps, proximity within a third of the snapport; `scroll-snap-stop: always` stops a scroll there. A layout that moves the areas a scroller snapped to (a resize) re-snaps it to them, a layout that leaves them in place changes nothing; a scroll that does not snap (a thumb drag, the host's viewport scrollbar, the selection's auto-scroll) forgets them. Shift with a vertical-only wheel scrolls horizontally. `scroll` fires on every animation frame, `scrollend` where a scroller stopped moving (after an instant scroll, or the last frame of a smooth one). The host's own viewport scrollbar (`ScrollTo`) stays instant and does not snap | the ticket |
| tests | — | CSS: parsing of every property (a `calc()` with spaces in `scroll-padding`); Core: the re-snap after a layout, positions on a fake clock, retargeting, mandatory and proximity, `scroll-snap-stop`, padding and margin; Script contract: the `behavior` option; headless end to end: Shift+wheel over a mandatory carousel animates to the next item, a thumb drag on a snapped carousel is kept and its release snaps to the nearest item, a resize re-snaps, a fragment jump animates; the reference page `scroll-snap/snap.html` (a carousel and full-height sections after a scripted scroll) | the ticket |

### 9.85 Find in page (#1297)

| Where | Was | Now | Why |
|---|---|---|---|
| 5.2 Host | — | `Find(Page, Text, Forward, MatchCase, FindNext)`, `StopFind(Page, KeepSelection)`, `FindResult(Page, Matches, ActiveMatchOrdinal, Final)` (tables above) | the ticket |
| 4.5.4 Layout | — | `TextHighlight(TextRange Range, bool Active)`; `IPaintPhase.BuildDisplayList(…, layers, IReadOnlyDictionary<Node, IReadOnlyList<TextHighlight>>? highlights)` paints a background under the characters of each highlight of a text node (yellow, the active one orange), under the selection; the text keeps its colour. The default ignores them. `FrameContent.Highlights` carries a nested document's | highlights per node, so the paint phase does not walk ranges |
| 4.8 Core | — | `FindInPage` searches a document's fragments as a copy reads them (inline boxes joined, white space as laid out, blocks and forced breaks separate), skipping `visibility: hidden` and inert text; `Page.Find` merges the contexts' matches in document order, scrolls the active one into view (scroll containers inside out, the viewport, the iframe in its parent; centred when off screen), searches again after a layout that changed the fragments, and ends the search on a new top document | the ticket |
| Host.Core | — | `WebViewCore.Find(text, FindOptions)`, `FindNext(forward)`, `StopFind(keepSelection)`, `FindResultChanged` (`WebViewFindResultEventArgs`); the Avalonia, WPF and WinForms web views forward them | the ticket |
| — | — | not in #1297: text inside form fields' values, cross-site iframes in other renderer processes, accent-insensitive matching, regex, `::search-text` | not cheap here, or out of scope |

### 9.86 WebAssembly: a shared Memory's buffer, posting shared Memories, Atomics across JavaScript and wasm (#1312)

| Where | Was | Now | Why |
|---|---|---|---|
| Wasm.Abstractions | `IWasmMemory.Bytes` exactly `Length` long; a shared memory had none | a shared memory's `Bytes` is one array for its whole life, as long as its maximum (capped at the 32,767 pages of 9.73): its first `Length` bytes are the memory, growing makes more of it the memory, the rest is zero unless a host wrote there. New `IWasmMemory.WaiterList` (`IWasmWaiterList?`, default getter null, default setter throws `NotSupportedException`) and `IWasmWaiterList` (`Add(address)` → waiter, `Wait(waiter, milliseconds)` → notified, `Remove(address, waiter)` → notified, `Notify(address, count)` → woken; a waiter that leaves without having been woken but was notified passes the notify on): the waiters a shared memory's wait and notify instructions use once a host sets them, set once | the JS API's `buffer` of a shared memory is a SharedArrayBuffer over the memory itself, and Jint's can only sit on a managed array; Atomics of JavaScript and wasm on the same bytes must wake each other |
| Wasm.Compiler | a shared memory in native memory (`NativeMemory.AllocZeroed` at its maximum) | a pinned managed array of its maximum (`GC.AllocateArray(pinned: true)`), so the base still never moves; growing moves only the length (locked, volatile write). With a waiter list, `memory.atomic.wait32`/`wait64` add the waiter to it before comparing the value and wait there (the interrupt still ends a wait); a waiter that returns not-equal, timed-out or interrupted after a notify picked it passes that notify on to the next waiter; `memory.atomic.notify` wakes the memory's own waiters first, then the list's. On Linux the array's untouched pages take no memory: a shared memory with a 1 GiB maximum and 1 page added about 6 MB to the resident set; on Windows the whole array is committed (not measured here) | the ticket |
| Script.Jint | posting a shared `WebAssembly.Memory` was a DataCloneError | `Memory.prototype.buffer` of a shared memory is a frozen SharedArrayBuffer over `Bytes` (byteLength the memory's length, maxByteLength the array's length, the realm's SharedArrayBuffer prototype also where the global has none), the same object until the memory grew, a new one after every `grow` (the old one stays). Its maxByteLength makes it growable (`growable` is true): a script that calls `buffer.grow(n)` gets a view past the memory's length without growing the memory, and what it writes there shows in the pages a later `memory.grow` adds (browsers hand out a fixed-length buffer; the ticket asked for maxByteLength the array's length). A shared memory that reaches JavaScript gets `JintSharedBuffers.WaiterList(bytes)`: Jint's process-wide Atomics waiters of that array, by reflection, so `Atomics.wait`/`notify` and the wasm instructions wake each other. The structured clone posts a shared Memory as `ClonedWasmMemory` (Script.Abstractions) between cross-origin isolated realms only, as a SharedArrayBuffer (DataCloneError otherwise); the receiving realm wraps the same memory; storing it fails (StructuredDataCodec) | the ticket; the owner allowed the reflection on #1256 also for the JS API's shared memories |
| tests | — | `WasmEngineContract`: a shared memory's array of its maximum, written and grown into; wait and notify through a host's waiter list; a notify of count 1 that picked a wasm waiter that then does not wait (different value, timeout) is passed on. `ScriptEngineContract`: a shared Memory serializes as `ClonedWasmMemory` between isolated realms and is the same memory there; a realm that is not isolated can neither post nor receive it. `WasmTests` (Host.Headless.Tests): in an isolated page a shared memory's buffer, writes both ways, grow from JavaScript and wasm, an exported shared memory; posted to a worker as the same memory with `Atomics.wait` woken by wasm's notify and `memory.atomic.wait32` woken by `Atomics.notify`; without isolation the buffer is still a SharedArrayBuffer but posting the Memory is a DataCloneError | the ticket |

### 9.87 Declarative shadow DOM (#1305)

| Section | Was | Now | Why |
|---|---|---|---|
| 4.2 Html | AngleSharp's document parse attached `<template shadowrootmode>` roots in its own tree, and the conversion dropped them with their content | `HtmlParseOptions.AllowDeclarativeShadowRoots` (fragment parse only; a document parse always allows them). The document parse records every template AngleSharp creates and matches its detached ones to the hosts of AngleSharp's shadow roots by source position (AngleSharp drops `shadowrootdelegatesfocus`, `shadowrootclonable` and `shadowrootserializable`); the conversion attaches them with `Element.AttachDeclarativeShadow`, or keeps an ordinary template where our DOM cannot host the root. A fragment parse with declarative roots allowed attaches them while converting (a template with a valid mode whose parent can host a root and has none) | AngleSharp attaches them itself and has no switch to turn it off; the whole document is parsed at once, so there is no streaming case |
| 4.1 Dom | `ShadowRoot(Mode, DelegatesFocus, SlotAssignment)` | `ShadowRoot.Clonable`, `Serializable`, `IsDeclarative`; `Element.AttachShadow(…, clonable, serializable)` returns a declarative root of the same mode emptied and no longer declarative; `Element.AttachDeclarativeShadow` (the root is available to element internals), `Element.CanHostShadowRoot`; `CloneNode` clones a clonable shadow root with its children | DOM standard "attach a shadow root" and "clone a node" |
| 4.8 Script | `IScriptHost.ParseFragment(markup, context)` | `ParseFragment(markup, context, bool allowDeclarativeShadowRoots = false)` (`setHTMLUnsafe`), `Document ParseHtmlUnsafe(string)` (`Document.parseHTMLUnsafe`: a new document at about:blank, nothing runs), `string GetHtml(Node, bool serializableShadowRoots, IReadOnlyCollection<ShadowRoot>)` (`getHTML`: a serialized shadow root is a `<template shadowrootmode>` first in its host); innerHTML and outerHTML keep ignoring shadow roots | parsing and serialization stay Core's (section 6) |

### 9.88 CSS Shadow Parts: ::part() and exportparts (#1306)

`::part()` and `exportparts` (CSS Shadow Parts, now in `css/css-shadow`). Out of scope: `::theme`, declarative shadow DOM.

| Section | Was | Now | Why |
|---|---|---|---|
| 2.1 Dom | — | `Element.Part` (`ClassList` of the `part` attribute); a changed `exportparts` attribute marks the subtree style dirty | the cascade and the bindings read the part names |
| 4.3 Css | no `::part` | `ComplexSelector.Part` (`PartSelector(Names, PseudoClasses)`, null without): the names of `::part(ident+)` and the pseudo-classes after it; a pseudo-element after it stays in `ComplexSelector.PseudoElement`. Specificity: `::part()` counts as a pseudo-element. The mapper hides `::part(...)` from AngleSharp as an encoded class (`SelectorEncoding`, as `:has()`); after it only pseudo-classes and one pseudo-element are valid, `::part()` may only end the selector | the ticket |
| 4.3.2 Css | — | `AngleSharpStyleEngine`: an element of a shadow tree matches the `::part()` rules of its own tree (`:host::part()`), of its host's tree and, with the part names mapped through each host's `exportparts` (`a`, `a: b`), of the trees further out; `exportparts="::before: name"` exposes an element's pseudo-element as a part. Each tree further out is one cascade context further out (normal: outer wins; `!important`: inner wins). Pseudo-classes after `::part()` test the part element; structural ones, `:has()` and `:host` never match there. The inspector's matched rules include them | CSS Shadow Parts 4.1, 4.2 |
| 3.3 Script.Jint | `DOMTokenList` only for `classList` | `element.part` is a live `DOMTokenList` of the `part` attribute (`[PutForwards=value]`) | the ticket |
| tests | — | `PartTests` (Css: parsing, matching, exportparts over two levels, cascade, pseudo-classes, pseudo-element forwarding), `DomBindingTests.Part_is_a_live_DOMTokenList_of_the_part_attribute` (Core), reference page `web-components/themed-button` | — |
| — | — | not in #1306: the serialisation of escaped part names in `selectorText` | follow-up |

### 9.89 CDP Network and Fetch domains, request interception (#1309)

| Where | Was | Now | Why |
|---|---|---|---|
| 5.1 | — | host messages `SetRequestInterception(Page, bool)` (pauses every http and https request of the page before it goes out; off lets the waiting ones continue), `ResolvePausedRequest(Page, InterceptId, PausedRequestAction Continue/Fulfill/Fail, Url?, Method?, Headers?, PostData?, Status, StatusText?, ResponseHeaders?, Body?, Error?)`, `SetExtraRequestHeaders(Page, NetworkHeader[])` (never a User-Agent, #1274) and `SetCacheDisabled(Page, bool)` | the Fetch domain needs a hook in the engine; Playwright's `route`, `setExtraHTTPHeaders`, `Network.setCacheDisabled` |
| 5.2 | `NetworkRequestStarted` without headers and body | engine message `RequestPaused(Page, InterceptId, NetworkRequestId, Method, Url, Type, Headers, PostData)`; `NetworkRequestStarted` gets optional `Headers` (the request's own, not those added per hop) and `PostData` | `Fetch.requestPaused`, `requestWillBeSent`'s headers and post data, `Network.getRequestPostData` |
| 4.8 Core | — | `NetworkLog` holds the page's interception, extra headers and cache bypass; `ResourceLoader.LoadAsync` pauses (only while intercepting) before the first hop and fails, fulfils or changes the request; the engine hands `ResolvePausedRequest` to the page's log on the host's thread (`Engine.Enqueue`), so a load the engine thread waits on (synchronous XHR) can go on | normal browsing pays nothing; no deadlock |
| 5 Ipc | — | the renderer process manager keeps the interception, extra headers and cache bypass for a restarted renderer | as `SetNetworkEnabled` |
| Cdp | `Network.*`/`Fetch.*` no-ops | `CdpNetwork` per target: the Network events, `getResponseBody`, `getRequestPostData`, `setExtraHTTPHeaders`, `setCacheDisabled`; `Fetch.enable` patterns matched in the CDP server (a request that matches none continues at once), `continueRequest`, `fulfillRequest`, `failRequest`; events only to sessions that enabled the domain. `Network.setUserAgentOverride` stays a no-op | the identity rules of #1274/#1275 |
| tests | — | message round trips; Core: interception continue/fulfill/fail, extra headers, off again (`NetworkEventTests`); CDP: patterns, paused POST, post data, response body (`CdpNetworkTests`); a client that disconnects while intercepting lets the requests continue; Playwright in and out of process (`PlaywrightNetworkTests`) | the acceptance criteria |

Not done: response-stage interception (`route.fetch`, changing a real response), `Fetch.continueWithAuth`, redirect events and extra-info events, service workers' own requests and cross-site frames in their own process are not intercepted.

### 9.90 WebAssembly: legacy exception handling (#1311)

| Where | Was | Now | Why |
|---|---|---|---|
| Wasm.Compiler | the legacy form (`try`, `catch`, `catch_all`, `rethrow`, `delegate`) `Unsupported` ("legacy exception handling", 9.69) | decoded, validated and compiled (opcodes 0x06, 0x07, 0x09, 0x18, 0x19): a try's body is a CLR try region catching `WasmTagException` only, as a try_table's (traps, host exceptions and `WasmInterruptedError` pass); its handler leaves to a dispatch after the region that restores the call depth; each `catch x` tests the tag there and its handler code follows the test (the payload in the label's slots), `catch_all` follows without a test, and without a match the exception is thrown again. `delegate l` (label of the context outside the try) leaves the region's handler to the delegate target of frame l and throws there: inside l's own open try region (a legacy try's body, a try_table with clauses), else after l's end (for the function's label: to the caller). `rethrow l` (label l must be a catch or catch_all handler, else "invalid rethrow label") throws the caught exception object again. Branches out of a try body become `leave`, a `return_call*` inside one leaves first (as for try_table), loops keep their interrupt check | the ticket; the ticket asked for filters on the exception type, done as the same catch-and-dispatch as try_table (the catch clauses follow the body one by one in the binary, so a filter would need them all before the body is closed); the behaviour is the same, an unmatched exception is thrown again unchanged |
| Script.Jint | any JavaScript exception other than a `WebAssembly.Exception` passed every try_table and catch_all (9.69) | a `WebAssembly.Exception` thrown by a JavaScript import is its `WasmTagException`, as before; any other JavaScript exception of an import (also a TypeError of converting its arguments or results) becomes a `WasmTagException` of the realm's own JS tag (type `(param externref)`, the JS API's JSTag, not exposed as `WebAssembly.JSTag`) with the thrown value as its payload, so `catch_all`, `catch_all_ref` and the legacy `catch_all` catch it, a `catch` of a module's tag does not; when it leaves WebAssembly uncaught or rethrown, JavaScript gets the same value again. The script time limit and the other engine exceptions stay uncatchable | the ticket's goal "as in Chrome and Firefox", decided by the product owner in the ticket (for both forms) |
| tests | — | `LegacyExceptionHandlingTests` (Wasm.Compiler.Tests): catch by tag with values, catch_all, delegate to an outer try, a block and the caller, rethrow from catch and catch_all (the same object), a host exception caught by catch_all and a module's exception reaching the host, traps, host exceptions and interrupts passing, a tail call in a try, legacy try and try_table in one module. `tests/data/wasm-spec/legacy/` vendored from the same commit; Wasm.Text reads the legacy instructions in folded and flat form; `ExceptionHandlingSpecTests` and the spec runner (feature row "legacy") run its files. `WasmEngineContract`: the theory of features of later tickets (whose only entry was the legacy try, "legacy exception handling") becomes a test that the same kind of module compiles and its catch_all catches a host's exception | the ticket |

### 9.91 F12 figures: performance and memory on request (#1326)

| Where | Was | Now | Why |
|---|---|---|---|
| 5.1 | — | host message `GetPerformanceMetrics(Page, RequestId)` | the Performance and Memory tabs and CDP ask for a snapshot |
| 5.2 | — | engine message `PerformanceMetricsReported(Page, RequestId, PerformanceCounters, FramePhaseTimings LastFrame, LongTask[] LongTasks, PageContentCounts Content, EngineProcessMemory Process)`. `PerformanceCounters(long TimestampMs, Frames, CompositedFrames, StyleRecalcs, float StyleMs, Layouts, LayoutMs, PaintMs, RasterMs, ScriptMs, TaskMs)`: cumulative over the page's lifetime (a navigation does not reset them), the timestamp monotonic in ms of the engine process; `FramePhaseTimings(StyleMs, LayoutMs, PaintMs, RasterMs)` of the latest frame (style and layout since the frame before); `LongTask(Id, StartMs, DurationMs, LongTaskKind Script/StyleLayout/Paint/Parse/Other, Source)`: the last up to 50 tasks of the page over 50 ms, oldest first, the kind that took most of the task, the script's URL or empty; `PageContentCounts(Documents, DomNodes, EventListeners, Workers, DecodedImages, long? DecodedImageBytes, Canvases, long? CanvasBytes)` (null: not to be had cheaply); `EngineProcessMemory(WorkingSetBytes, PrivateBytes, ManagedHeapBytes, TotalAllocatedBytes, Gen0/1/2Collections, float GcPauseTimePercent)` of the engine's process (the host's in process, the renderer's out of process). Durations as float ms, as the network messages | live figures first, a timeline later (CEO) |
| 4.8 Core | phase timings only through the in-process `EngineServices.Timings` callback | `PagePerformance` per page: additions per phase (`Page.LayOutDocument`, `AddStyleTime`, `AddParseTime`, the frame), a Stopwatch timestamp pair per task (`EngineThread` hands the task's start to the rendering hook; `Engine.RenderPages` ends the task for every page: a page that worked in the task, i.e. ran script, parsed, styled, laid out, painted or got a host message, counts the task up to the rendering update plus its own update), nothing allocated except a long task. The content is counted on request by walking the page's documents (shadow trees and template contents included; listeners on nodes and windows); decoded images are the image cache's images by URL (vector images: their rasters), canvas bytes width × height × 4 of 2D, WebGL and WebGPU canvases | counting must cost next to nothing when nobody asks |
| 4.8 Script | — | `IScriptHost.ScriptRan(long startTimestamp, long endTimestamp, string? scriptUrl)` (default: nothing): the realm reports every outermost script, callback (timer, microtask, animation frame) and event listener the host called, with the URL of its script (a listener or callback: the script that was running when it was handed over). Core adds the time of a document's runner to its page; a worker's is not counted | the event listeners run inside the DOM's dispatch, only the realm sees them |
| 2.1 Dom | — | `EventTarget.EventListenerCount` | the listener count of the Memory tab |
| 5 Ipc | — | both messages in `IpcSerializer`; the request goes to the page's renderer like the other requests, and a crashed page answers it with `EngineFault` | the same fields in and out of process |
| 6 DevTools | — | `DevToolsInspector(send, TimeProvider? time = null)`, `Performance` (`PerformanceModel`) and `Memory` (`MemoryModel`), both `MetricsModel` with `IsActive`: a view sets it while its tab is selected; while active and open the model sends `GetPerformanceMetrics` at once and then once per second, at most one request outstanding, given up on `PageCrashed` or `EngineFault` of the page (a crashed renderer never answers it; the ticks are posted to the synchronization context that activated the model). `PerformanceModel`: `FramesPerSecond` and ms per second of script, style, layout, paint and raster from the latest two snapshots, `LastFrame`, `LongTasks` newest first (at most 100, by id once; a counter that went back, a restarted renderer, starts over) and `Clear`; `MemoryModel`: `Process`, `Content` and the rows `ProcessFigures`/`PageFigures` (`MemoryFigure(Name, Value)`, bytes by `DevToolsText.Bytes`, counts by `DevToolsText.Count`, `DevToolsText.Percent`) | the views (Avalonia, WPF, WinForms) and CDP only show or forward them (separate tickets) |
| tests | — | `PerformanceMetricsTests` (Core: a 200 ms click handler is one script long task with its script URL, a requestAnimationFrame loop's frame rate matches the frames the host got, document, node and listener counts of a page with an iframe), `MessageSerializabilityTests.Performance_metrics_…` (round trip), `OutOfProcessTests.Performance_metrics_answer_with_the_same_figures_in_and_out_of_process`, `MetricsModelTests` (DevTools.Core: polling only while active and open with one request outstanding, a crash or fault gives the request up, rates, long tasks once, capped and cleared, memory texts) | — |

Timing overhead (#1326): `tests/run-benchmarks.sh --filter '*FullRender*'` (the benchmark that runs through the engine thread, the page and the script realm; Parse, Style, Layout and PaintAndRaster call the pipeline directly and do not pass the new counters) on main and on the branch, one after the other in the agent container: 131 pages, geometric mean of the per-page mean time 0.92 of main (branch faster, within noise), allocations equal (ratio 1.0007). The two largest pages, measured again twice in turn on both: generated/paragraphs-10000 6.71 s and 5.95 s on main, 6.66 s and 6.32 s on the branch; generated/table-2000-rows 2.56 s and 2.55 s on main, 2.44 s and 2.60 s on the branch: no measurable regression.

Not in #1326: the tabs in the views and the CDP domains (separate tickets), a recorded timeline, heap snapshots of the script engine. The listener count includes the engine's own: the script bindings' `resize` listener of `matchMedia` on every window whose document ran a script (one per such window).

### 9.92 CDP Performance and Memory domains (#1330)

| Where | Was | Now | Why |
|---|---|---|---|
| Cdp | `Performance.enable` a no-op, no `Performance.getMetrics`, no `Memory` domain | `CdpPerformance` per target: `Performance.getMetrics` and `Memory.getDOMCounters` send `GetPerformanceMetrics` (9.91) for the target's page and await the `PerformanceMetricsReported` with the same RequestId. `Performance.enable`/`disable` switch the session's metrics: before `enable` (and after `disable`) `getMetrics` answers an empty list, as Chrome does | Puppeteer's `page.metrics()`, agents and own scripts read the page's figures |
| Cdp | — | `getMetrics` names, Chrome's where the engine has the figure: `Timestamp` (`TimestampMs` in seconds, the engine process's monotonic clock), `Documents` and `Frames` (both `Content.Documents`: the page's documents, frames in this process included), `JSEventListeners` (`Content.EventListeners`), `Nodes` (`Content.DomNodes`), `LayoutCount`, `RecalcStyleCount`, `LayoutDuration`, `RecalcStyleDuration`, `ScriptDuration`, `TaskDuration` (cumulative, in seconds), `JSHeapUsedSize` and `JSHeapTotalSize`: both `Process.ManagedHeapBytes`, the managed heap of the engine's process, as the script engine (Jint) has no heap of its own. Four metrics have names of the engine's own, not Chrome's (`Frames` already means documents there), and come after Chrome's: `PaintDuration` and `RasterDuration` (`PaintMs` and `RasterMs`, cumulative, in seconds, like `LayoutDuration`), `FrameCount` (`Frames`: frames delivered to the host) and `CompositedFrameCount` (`CompositedFrames`: frames composited from the last display list without the paint phase, e.g. after a transform animation only) Chrome's other metrics (e.g. `AdSubframes`, `LayoutObjects`, `MediaKeySessions`, `Resources`, `ProcessTime`) are left out, not reported as 0. `Memory.getDOMCounters`: `documents`, `nodes`, `jsEventListeners` of the same content counts | the ticket |
| Cdp | no browser sessions | `Target.attachToBrowserTarget` gives a browser session: its commands are the browser connection's; a target it attaches (`Target.attachToTarget`) gets its `Target.attachedToTarget` in that session, not on the root | Playwright's `newCDPSession` attaches through a browser session |
| tests | — | `CdpPerformanceTests` (empty before enable and after disable, the names, the counts of a page with an iframe, `getDOMCounters`), `PlaywrightTests.Playwright_reads_the_performance_metrics_and_dom_counters_in_a_cdp_session` (`newCDPSession`, `Performance.getMetrics`) | — |
| — | — | not in #1330: `Performance.metrics` events, `Tracing.*`, `HeapProfiler.*`, `Memory.*` beyond `getDOMCounters`, `Target.detachFromTarget` | the ticket |

### 9.93 Frames without a dirty document reuse the last layout (#1341)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.8 Core | every frame asked for with `RequestFrame` (scroll, scroll animations, the frame clock, `requestAnimationFrame`, input) styled and laid out every document again; only a frame asked for by drawn canvases alone kept the last layout (9.45) | `Page.RenderIfNeeded` keeps the last fragments of every document when no laid-out document is dirty (`RenderingPipeline.NeedsUpdate`: layout or style dirty flags) and no canvas got or lost its image id; `RenderingPipeline.LayOut(…, reuseLayout)` still lays a document out again when it is dirty, an animation needs layout, or the viewport or the device pixel ratio differ from its last layout. A frame asked for only by a scroll, a `requestAnimationFrame` callback that changed nothing or the frame clock runs no layout: the paint phase applies the scroll position, the scroll containers' offsets (collected again from the kept fragments with the current offsets) and sticky offsets. The second layout after the observer steps lays out only the documents a callback changed | scrolling and rAF loops without a full layout per frame |
| 4.8 Core | — | whoever needs a new layout without changing the DOM marks the document with `Document.MarkLayoutDirty()`. Audit of the frame requests: state changes that change styles or layout already mark the document dirty (`:hover`/`:focus`/`:active` through `Element.SetState`, form control values and the file input's label through `FormControlState`, loaded images and web fonts, `<details>`, dialogs and popovers, media controls, a new document, the end of print through `EndPrint`); viewport and iframe resizes are caught by the viewport and device pixel ratio comparison; scroll offsets, selection, find highlights, the inspector's overlay, observer registration, load events and video frames are paint-only | the ticket |
| 4.8 Core | — | an iframe's content is copied into its parent's fragments at the parent's layout (`IFrameLookup`, 9.26): when a nested document shows other content than the parent's last layout holds (its fragments, its viewport's scroll position, its selection or find highlights), the parent is laid out again (`BrowsingContext.ContentInParentLayout`), as before #1341 | a reused parent layout must not show a stale iframe |
| tests | — | `LayoutReuseTests` (a scroll without a DOM change counts a skipped layout and no layout in the performance counters; a rAF callback that changes nothing gives a frame without layout, one that changes a style a frame with layout; a changed device pixel ratio or viewport lays out again); `ScrollFrameBenchmarks` in `tests/ManagedWebEngine.Benchmarks` (scroll by 100 px plus two animation frames per step at 1280 × 900) | — |
| Host.Web | the client drew each frame over the canvas's last one | the client clears its canvas before it draws a frame: a frame is transparent where the page paints no background (no background on html or body), and the canvas's white shows there instead of the frame before (or the page before); `ClientScreenshotTests.A_scrolled_page_without_a_background_shows_no_trace_of_the_previous_frame`, `LayoutReuseTests.A_scrolled_frame_without_layout_matches_the_frame_after_a_layout` | the review of #1341: scrolled text lay over itself in the test browser |
| — | — | not in #1341: reusing the display list on scroll (the paint phase still runs per frame), the CDP mouseWheel fix | the ticket |

### 9.94 Scroll frames composite the last display list (#1343)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.6 Paint (`Compositing.cs`) | a compositor layer had a clip, a transform, opacity, filter, blend mode and backdrop | `CompositorLayer.ScrollOffset` (`Point`, zero: not moved): the compositor draws the layer's items moved back by it (`PushTransform` of its negation) after the layer's clip and before its transform; the holes of protected surfaces follow it like any transform (`Track`). A scroll layer is an ordinary layer with this property set, no new layer kind: print and PDF lists (`BuildPrintDisplayList`) and lists without scroll layers are unchanged, and a consumer that ignores layers never sees one (they come only from the new build overload) | a scroll is a layer property, so a scrolled frame needs no new paint |
| 4.5 Layout (`IPaintPhase`) | `UpdateLayers` reused the last list only for new transforms, opacities and filters | `BuildDisplayList(…, highlights, bool scrollLayers)`: the document is painted at scroll position 0 with every scroll container at offset 0, its content (all but the canvas background) in a root scroll layer, the content of every scroll container (its flow and each positioned box inside it, under the clips around it) in a scroll layer of its own, each fixed box in a layer that moves it back by the page scroll, each sticky box in a layer whose offset is its sticky offset, each scrollbar thumb of a scroll container in a layer moved along its track; the layers' offsets are then set for the frame's scroll. `UpdateScroll(previous, scroll, scrollOffsets)` sets them again for a new page scroll and new offsets, the sticky offsets recomputed with `StickyPosition` (in Layout); null for a list without scroll layers. The defaults paint no scroll layers and return null, so other paint phases (and test doubles) keep working | the ticket |
| 4.5 Layout (`PaintPhase`) | — | the paint-phase layers get ids from -1 down (Core's layer ids count up from 1). What each one shifts lives in a `ScrollPlan` kept beside the returned list (a weak table, the list stays plain data); `UpdateLayers` keeps the plan for the list it returns. Where the paint depends on the scroll in a way no shift expresses, the paint phase paints the tree a second time without scroll layers: `background-attachment: fixed`, a 3D rendering context, a fixed box inside a scroll container or a sticky box, a float inside a scroll container and an outline (focus ring) inside a scroll container or on a fixed or sticky box (both are painted after their scroll layer ended). Selection and find highlights move with the content and need nothing. Before it paints with scroll layers the paint phase walks the fragment tree without painting (`MayNeedPaintWithoutScrollLayers`, a sound over-approximation of these cases: a fixed background layer in any style, a box that preserves 3D, a float inside a scroll container, a fixed box inside a scroll container, a fixed or a sticky box, an outline on or inside a scroll container, a fixed or a sticky box, a nested document). A tree without any of them always gets scroll layers. A document that fell back is remembered (a weak table keyed by the tree's root node, so over its layouts and restyles): while its trees still hold one of them, they are painted once without scroll layers, also scroll frames that bring a new layout (a scroll listener that sets a style). So a fallback paints twice once, then never again until a tree of the document comes without any of them | a frame of such a page paints once, as before, with the same pixels; the review of #1343: every scroll frame with a new layout of such a page was painted twice |
| 4.8 Core (`RenderingPipeline.PaintFrame`) | the last list was reused only when nothing but layer styles changed (`PaintInputs.SameFrameAs`) | when nothing but the page scroll and the scroll containers' offsets changed (`PaintInputs.SameFrameButScrollAs`) and no paint is needed, the frame is `UpdateScroll` of the last list, then `UpdateLayers` with the layer styles of the same frame; such frames count as composited (`PaintedFrame.Composited`, `RenderTimings.CompositedFrames`, `PagePerformance`) with no paint time. A page with iframes (`allowCompositing` false) builds without scroll layers and paints every frame, as before. The inspector's overlay still paints every frame. | the ticket |
| tests | — | `ScrollLayerTests` (Core.Tests): for `scroll/`, `sticky/`, `position/fixed-header.html`, `scroll-snap/` and a page with a nested scroll container inside a scroll container inside the scrolled page, frames composited by `UpdateScroll` at four page and element positions draw the same pixels as fresh paints without scroll layers; the sticky header sticks and a scrollbar thumb moves in composited frames; on pages with a fixed background, a 3D rendering context, a float, an outline or a fixed box in a scroll container the first paint falls back (two paint passes, `PaintPhase.PaintPasses`, a test hook) and scroll frames that each bring a new layout paint once, not composited; a page whose fixed background goes away composites its scroll frames again; the holes of protected videos (`IMediaLookup` and the compositor's `ISurfaceProvider`) follow a page scroll and a scroll container's offset in composited frames, clipped to the container; on the real engine (in process), `element.scrollTop` from a script gives a composited frame without paint time in the performance counters, and so does a page scroll from the host (`ScrollTo`, in `LayoutReuseTests.A_scroll_without_a_dom_change_paints_the_last_layout`). `CompositorContract`: a scroll layer's items and the holes of its protected surfaces follow its offset and the clips around it. `ScrollFrameBenchmarks` prints the paint and raster time per frame and the composited frames of each case at its end | — |
| benchmark | — | `ScrollFrameBenchmarks` (agent container, 2 cores, short job; frames of the steps, the load left out), main before → #1343: bare 400 p 96 frames, 0 composited, paint 4.96 ms/frame, raster 3.72 → 124 frames, 62 composited, paint 4.02 ms/frame (composited 0, painted 8.05), raster 3.66; sticky + backdrop-filter 60 frames, 0 composited, paint 4.35, raster 4.65 → 60 frames, 30 composited, paint 3.33 (painted 6.66), raster 5.03; raf only 4.34 / 3.16 → 5.80 / 3.64 (no scroll, every frame painted). Each step is a scroll frame (now composited) and an unchanged animation frame, which still paints (`SameFrameAs` with no layer styles builds a new list); building with scroll layers costs about 0.15 ms more per paint of the bare page (0.25 → 0.39 ms with the fixed-advance font). https://qsp.app/ (a one-off case, not committed: it needs the network): 16 frames, 0 composited, paint 4.99 ms/frame, raster 152 ms/frame → 16 frames, 16 composited, paint 0, raster 154 ms/frame (raster is what remains) | the ticket |
| — | — | not in #1343: pages with iframes, raster culling and layer bounds, caching layers as bitmaps, reusing the list for an animation frame in which nothing changed | the ticket |

### 9.95 Iframes inserted, re-pointed or removed by script (#1380)

| Section | Was | Now | Why |
|---|---|---|---|
| 4.2 Dom | — | three per-document callbacks, like `ImageSourceChanged`: `Document.FrameInserted(Node)` after an element entered the document tree (the inserted element, which may hold iframes: innerHTML, `insertAdjacentHTML`, a fragment or an appended subtree are found through it), `FrameRemoved(Node)` after an element left the document tree, `FrameSourceChanged(Element)` after the `srcdoc` of an HTML iframe in the document tree was set, changed or removed, or its `src` while it has no `srcdoc` (HTML: srcdoc wins). Unset they cost nothing | Core reacts to iframes the way it reacts to images, links and meta refreshes |
| 4.8 Core | a nested context only for the iframes of the parsed document | `BrowsingContext.CreateFrames` is the one path for the iframes the parser left and for every iframe a script inserts later (each without a context gets a new one, none beyond `MaxDepth`), through `NavigateToContainer` as before: srcdoc, src, about:blank, CSP `frame-src`, a frame of its own URL, mixed content, site isolation; `sandbox` is read from the element as before. A `src`/`srcdoc` change navigates the frame again (a remote frame ends with its renderer first and a new one is attached for a document of another site; a frame that becomes cross-site drops its document, scripts and frames here). A removed iframe's context is disposed (loads, scripts, timers and its own frames stop, a remote frame sends `RemoteFrameRemoved` so the process manager ends its renderer) and leaves `Children` and the page's frame map, so `contentWindow` is null, its old window reports `closed` and neither the document's load nor the top-level Complete waits for it. Inserting the same element again creates a new context (moving an iframe reloads it, as in Chrome) | many sites insert their iframes by script (embeds, consent banners, captchas, payment and comment widgets); Speedometer's runner does |
| 4.8 Core | no `load` at the iframe element | after the frame's window `load`, `load` fires at its iframe in the document around it, then that realm's microtasks (HTML "iframe load event steps"), for parsed and inserted iframes and again after every navigation of the frame; for a remote frame when the process manager reports `Loaded`. A document's window `load` now waits until every nested context of it has loaded, also one a script inserted meanwhile (HTML: iframes delay the load event), so a parsed iframe's `load` comes before the page's window `load`, as in Chrome. A frame whose navigation broke or turned into a download counts as loaded without `load` at the element | the ticket; the HTML standard |
| 3.3 Script | `srcdoc` was no property | Script.Jint reflects `HTMLIFrameElement.srcdoc` | setting it from script is the common way to fill an inserted frame |
| — | not included | — | the synchronous initial about:blank document right after insertion (since #1381, 9.26), moving an iframe while keeping its context, `document.write` into frames, `loading=lazy`. An iframe inserted without `src` fires `load` as a task after the insertion (Chrome fires it during the insertion) |
| 8 | — | Core `FrameTests`: inserted with src, srcdoc, innerHTML, `insertAdjacentHTML` and in a subtree (load at the element once, `contentDocument`, `contentWindow`, before the window load; a parsed iframe's load before the window load); Speedometer's pattern (appended without src, then src, src again, srcdoc, srcdoc removed); removal (the interval stops, `closed`, a removed slow frame does not hold Complete, inserted again it loads); sandbox, CSP `frame-src`, mixed content and the nesting limit for inserted iframes; with site isolation an inserted cross-site iframe is a remote frame, fires load on `Loaded`, re-pointed same-site and cross-site again, removed. `WindowApiTests`: an iframe inserted again gets a new window. `ChangeNotificationTests` (Dom): the three callbacks. `SiteIsolationTests` (headless): a cross-site iframe inserted after the first layout runs in its own renderer, fires load, and its removal ends the renderer. Reference page `tests/reference-pages/iframe/inserted.html` (a frame appended without src and given one, a srcdoc frame through `insertAdjacentHTML`, a frame inserted and removed again; the page shows which loads it heard) | acceptance criteria |

### 9.96 Selection and Range API for scripts (#1383)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.1 DOM | no Range, no Selection | `AbstractRange`, `StaticRange` and the live `Range` (DOM standard 5): boundary points with `SetStart`/`SetEnd`/`…Before`/`…After`, `Collapse`, `SelectNode(Contents)`, `CompareBoundaryPoints`, `ComparePoint`, `IsPointInRange`, `IntersectsNode`, `CloneRange`, `DeleteContents`, `ExtractContents`, `CloneContents`, `InsertNode`, `SurroundContents`, `ToString`. The document keeps its live ranges (weak references); the live range steps run in `Node.InsertSingle`/`RemoveCore`, `CharacterData.ReplaceData`, the new `Text.SplitText` and `Node.Normalize`. `Document.Selection` (Selection API): none or one range and a direction, anchor and focus, the API's methods; `SelectAcrossTrees` takes a user selection whose ends lie in shadow trees (they move out to their hosts). Every change, also of the range's points by a mutation, counts up `Selection.Version` and calls `Document.SelectionChanged` | every contenteditable editor reads and sets the selection through this API |
| 4.8 Core | `TextSelection` held the user's selection alone | the document's `Selection` is the source of truth: `TextSelection` writes the user's selection into it and reads a change made there back (`Version`), the range's element boundary points mapped to the next text after the start and the last text before the end (`TextSelection.ToText`); painting, Ctrl+C, the context menu and find in page's `StopFind(keepSelection)` go through it as before. `BrowsingContext` repaints on `SelectionChanged` and queues one `selectionchange` task per burst; a new user selection (press, double and triple click, Ctrl+A) fires the cancelable `selectstart` first, a canceled one leaves the selection empty | the ticket |
| Script contract | — | `IScriptHost.GetRangeTextRects(Range)` (default: none): the rectangles of the text a range selects, one per text fragment, viewport coordinates | `Range.getClientRects`/`getBoundingClientRect` |
| Script.Jint | — | `RangeBinding.cs`: `AbstractRange`, `StaticRange` (constructor), `Range` (constructor and the API of the ticket, `createContextualFragment` through `IScriptHost.ParseFragment`), `Selection`, `document.createRange()`, `getSelection()` on window and document, `Text.splitText`, `Node.normalize`, `onselectstart`/`onselectionchange` | the ticket |
| tests | — | `RangeTests` (Dom.Tests, the live range steps and the operations), `SelectionApiTests` (Core.Tests: a script selection painted and copied, a mouse selection in `getSelection()`, one `selectionchange` per burst, a canceled `selectstart`, one client rect per line of wrapped text); WPT `dom/ranges` and `selection` vendored, their testharness.js pages in the nightly run of every page | — |
| — | — | not in #1383: selection inside text controls through `getSelection`, `Selection.modify`, the Highlight API, editing; `getComposedRanges` returns the range as it is (no rescoping into shadow roots); a range in a node that moves to another document follows the mutations of its first document only | the ticket |

### 9.97 IME composition in text fields (#1384)

| Where | Was | Now | Why |
|---|---|---|---|
| 5.2 Host messages | only committed text (`TextInput`); the composition stayed in the host's IME window | host messages `CompositionUpdate(Page, Text, SelectionStart, SelectionEnd)`, `CompositionCommit(Page, Text)`, `CompositionCancel(Page)`; engine message `TextInputCaret(Page, Editable, X, Y, Width, Height)` (device px), sent after a frame when the focused field's caret moved; the remote frame input `RemoteFrameComposition(Page, Frame, CompositionAction Update \| Commit \| Cancel, Text, SelectionStart, SelectionEnd)` (byte enum), turned back into the three host messages by the process manager. No clause segments yet | the ticket; the contenteditable ticket of the epic reuses the messages |
| 4.8 Core, Dom | `InputEvent.IsComposing` always false; no `CompositionEvent` | `FormControlState.CompositionStart`/`CompositionEnd` (-1 without one) mark the composition in the value; `CompositionEvent` (`data`) in the DOM and the bindings (no `oncomposition*` handlers, Chrome has none); during a composition keydown has key `Process` (keyCode 229) and `isComposing`, keyup `isComposing`, and keys do not edit the field; a focus change ends the composition with its text (`compositionend`); a script value change ends its range | UI Events 5.7, Input Events 2, as Chrome |
| 4.6 Paint | — | the composition in a focused text field is underlined (text colour, the run's underline position and thickness) with the caret inside it | the ticket |
| Hosts | committed text only | `WebViewCore.UpdateComposition`, `CommitComposition`, `CancelComposition`, `TextInputCaret` (view units) and `TextInputCaretChanged`. Avalonia: the page surface's `TextInputMethodClient` (preedit text and cursor, `CursorRectangle` at the caret; a preedit that ends without TextInput cancels). WPF: `TextInputStart`/`TextInputUpdate` (the composition text; the caret stays at its end, WPF's `TextComposition` has no cursor), `TextInput` commits (empty: cancels), `ImmSetCompositionWindow`/`ImmSetCandidateWindow` through the window's HwndSource. WinForms: `WM_IME_SETCONTEXT` without the IME's own composition window, `GCS_COMPSTR`/`GCS_CURSORPOS`, `GCS_RESULTSTR` commits, `WM_IME_ENDCOMPOSITION` without a result cancels, the IME windows at the caret. Web host: the hidden textarea's `input` events while composing (its value and caret are current only there; `compositionupdate` fires before the textarea changes), `compositionend` commits or cancels, the textarea placed at the caret | the ticket |

### 9.98 WebAuthn: the authenticator contract and navigator.credentials (#1386)

| Where | Was | Now | Why |
|---|---|---|---|
| new contract `ManagedWebEngine.Auth.Abstractions` (no reference) | no WebAuthn | `IAuthenticator` (`IsAvailable`, `IsUserVerifyingPlatformAuthenticatorAvailableAsync`, `MakeCredentialAsync`, `GetAssertionAsync`, each with cancellation) with own types: `RelyingParty`, `UserEntity`, `CredentialDescriptor`, `AuthenticatorSelection` (resident key, user verification, attachment), `AttestationPreference`, `MakeCredentialRequest` (client data hash, COSE algorithms, excludeCredentials, timeout, credProps, since #1387 the clientDataJSON itself), `GetAssertionRequest` (allowCredentials, empty: discoverable; clientDataJSON), `MakeCredentialResult`, `GetAssertionResult`, `AuthenticatorException` with `AuthenticatorErrorKind` (NotAllowed, InvalidState, NotSupported, Constraint, Abort → the DOMException's name); `Cbor` (encode, decode; integers, byte and text strings, arrays, `CborMap` in order, booleans, null; definite lengths, no tags) and `AuthenticatorData.Parse` (RP ID hash, flags, counter, attested credential data with the COSE key) | the plan's "Passkeys": the authenticator runs on the host side (renderers are sandboxed); the Windows and Linux authenticators implement this contract in their own tickets |
| 4.3 Script (`IScriptHost.WebAuthn`, Jint `CredentialBindings`) | — | in a document realm of a secure context only: `navigator.credentials` (`CredentialsContainer`: create and get for publicKey, other credential types, `store` and conditional mediation NotSupportedError, `preventSilentAccess`), `Credential`, `PublicKeyCredential` (id, rawId, type, response, authenticatorAttachment, getClientExtensionResults with credProps, toJSON, static isUserVerifyingPlatformAuthenticatorAvailable, isConditionalMediationAvailable false, parseCreationOptionsFromJSON, parseRequestOptionsFromJSON with EncodingError for bad base64url), `AuthenticatorAttestationResponse` (attestationObject, getTransports, getAuthenticatorData, getPublicKey as SPKI, getPublicKeyAlgorithm), `AuthenticatorAssertionResponse`; AbortSignal rejects with its reason and cancels the operation. The options reach the host as JSON (BufferSources as base64url), the result comes back as `ScriptCredential`, a failure as `ScriptCredentialException` (the DOMException's name); null: no WebAuthn (NotAllowedError) | [SecureContext] as in Chrome: an http page has neither `navigator.credentials` nor `PublicKeyCredential` |
| 4.8 Core (`ScriptRunner.WebAuthn`, `Page.WebAuthn`) | — | the origin must be https or http on localhost, never an IP address (SecurityError); the RP ID defaults to the origin's host and must equal it or be a registrable suffix of it that is no public suffix (`PublicSuffixes`; SecurityError); clientDataJSON is built here (type, challenge as base64url, origin, crossOrigin false) and only its SHA-256 goes to the host; pubKeyCredParams empty → ES256 and RS256, none of type public-key → NotSupportedError; the timeout (default 5 min, at most 10) ends in NotAllowedError; one pending request per page (another one: NotAllowedError); abort, timeout, navigation and close send `WebAuthnCancelled` and free the page at once; same-origin frames ask through their page, cross-origin frames get NotAllowedError (in their own renderer the process manager answers it; since #1426 a cross-origin frame the Permissions Policy allows asks too, section 9.113) | the engine, not the host, guarantees that a credential is only used for the page's own domain |
| 5 Messages | — | `WebAuthnRequested` and `WebAuthnCancelled` (engine → host), `WebAuthnAnswered` (host → engine), `WebAuthnOperation`, `WebAuthnCredentialDescriptor`, `WebAuthnTransports` (flags); registered in `IpcSerializer` | in process and out of process alike, pattern of `AuthenticationRequested`/`AuthenticationAnswered` (#1299) |
| Host core (`WebViewCore.Authenticator`) | — | `IAuthenticator?`, null by default: every request NotAllowedError, availability false; otherwise the request is mapped onto the authenticator, `WebAuthnCancelled` cancels its operation; the Avalonia, WPF and WinForms `WebView`s forward the property; the CDP server, the MCP server, the web host and the headless renderer answer NotAllowedError | the host decides which authenticator a page may use |
| tests | — | `SoftwareAuthenticator` (TestDoubles: ES256 with `ECDsa`, attestation none, resident keys in memory); `WebAuthnTests` (Core.Tests: register and sign in end to end on https://login.example.com with the signatures verified, RP ID checks, http page, InvalidStateError, NotSupportedError, abort, timeout, a second request, no authenticator, the JSON round trip of a SimpleWebAuthn response), `WebAuthnTests` (Host.Core.Tests), `AuthenticatorContract` and `CborTests` (Contracts.Tests), `WebAuthnProcessTests` (Host.Headless.Tests: the request crosses the process boundary) | |
| — | — | not in #1386: the Windows and Linux authenticators, WebAuthn in cross-origin iframes (permissions policy), conditional mediation, hybrid transport, large blob and PRF, the CDP WebAuthn domain, the WPT webauthn tests | the ticket |

### 9.99 Own JavaScript parser and its AST (#1390)

`src/Script/ManagedWebEngine.Script.Parser` (namespace `ManagedWebEngine.Script.Parser`, no reference besides the runtime, no
third-party type in its public API) is the parser of the own JavaScript engine (Script.IL): ECMAScript 2025 source text in,
an own AST out. The engine's compiler (the skeleton ticket of the epic) compiles this AST; nothing else uses it yet, Jint
keeps Acornima.

| Where | What |
|---|---|
| entry | `JavaScriptParser.ParseScript(source, options)` and `ParseModule(source, options)` return a `ParseResult`: the `Program`, or the first `SyntaxError` (`Message` in Chrome's wording, e.g. "Unexpected token ')'", "Unexpected end of input", "Identifier 'x' has already been declared", "Invalid regular expression: /(/: Unterminated group"; `Position`). Thread-safe, one parser state per call. `ParserOptions.Strict` starts in strict mode (modules always are); `ParserOptions.HtmlComments` (default on) allows Annex B's `<!--` and `-->` comments, only ever for classic scripts. |
| positions | every node has `Start` and `End` (`SourcePosition`: UTF-16 offset, line 1-based, column 0-based in UTF-16 code units, `End` just after the last character), as ESTree and Acornima count them; CR LF, CR, LF, U+2028 and U+2029 end a line, also inside templates, strings (line continuations) and comments. A `SyntaxError`'s position is the offending token's start. |
| AST | immutable records in ESTree's shape (`Ast.cs`): `Program` (body, `SourceType`, `Strict`, `Scope`), the statements and declarations, `FunctionDeclaration`/`FunctionExpression`/`ArrowFunctionExpression` (all `IFunction`: params, body as `FunctionBody` or an expression, generator, async, strict, scope), classes (`ClassBody` with `MethodDefinition`, `PropertyDefinition`, `StaticBlock`, `PrivateIdentifier`), modules (`ImportDeclaration` with attributes, `ExportNamedDeclaration`, `ExportDefaultDeclaration`, `ExportAllDeclaration`, string export names), expressions (`Literal` with `LiteralKind`, the value as string, double, `BigInteger`, bool or null, and `RegExpValue` pattern and flags; `TemplateLiteral` with cooked (null for an invalid escape in a tagged template) and raw chunks; `ChainExpression` around an optional chain; `ImportExpression` with options; `MetaProperty` for `new.target` and `import.meta`) and patterns (`ArrayPattern`, `ObjectPattern`, `AssignmentPattern`, `RestElement`). Unlike Acornima, parentheses stay as `ParenthesizedExpression`, and directives are `ExpressionStatement`s with `Directive` set. Nodes compare by reference. Function bodies are parsed eagerly; lazy parsing later can keep the shape (a body is one node with its span). |
| scopes | `ScopeInfo` on `Program`, every function, `BlockStatement` (null for a function body or a catch body, which share the function's or the catch clause's scope), `SwitchStatement`, the three for statements, `CatchClause`, `StaticBlock` and a class field's initializer (`PropertyDefinition.ValueScope`): `Kind`, `Parent`, `Declarations` (`DeclaredName`: name, `DeclarationKind` var/let/const/function/class/parameter/catch parameter/import, lexical or not; var-scoped names only on function, script and module scopes, a function declaration in a block is lexical there), `VarNames`, `LexicalNames`, `ParameterNames`, `HasSimpleParameters`, `UsesThis` and `UsesArguments` (on the function that owns them and on every arrow between), `HasDirectEval` (a direct `eval(...)` here or inside), `ContainsAwait`, `ContainsYield` (of the function's or the module's own code). |
| syntax | all of ECMAScript 2025: ASI, hashbang, strict mode (directive prologues checked before the body is read, so a legacy octal before `"use strict"` is an error), numeric separators, BigInt, legacy octal and Annex B in sloppy scripts, templates, regular expressions with their pattern and flags validated (u and v flags with set operations and `\q{}`, named groups incl. duplicates in different alternatives, lookbehind, modifiers `(?i:)`, Unicode property names and General_Category values; Script values only by their form), destructuring, spread/rest, defaults, arrows, async functions and arrows, generators, `for await`, classes with fields, private names and `#x in o`, static blocks, accessors, `super`, `new.target`, `import.meta`, optional chaining, `??`, logical assignment, `**`, labels, `with`, modules with attributes, dynamic `import()` with options, top-level await. Early errors as test262 checks them (redeclarations, assignment targets, `await`/`yield` in the wrong context, duplicate `__proto__`, duplicate private names and constructors, `arguments` in class fields and static blocks, undefined exports, invalid regular expressions, ...). Out of scope: stage-3 syntax (decorators, `using`, import defer, source phase imports). The structure follows acorn (MIT), ported to C#. |
| limits | nesting deeper than the thread's stack allows ends with the SyntaxError "Maximum call stack size exceeded" (`RuntimeHelpers.TryEnsureSufficientExecutionStack`), never with a stack overflow of the process: every recursive path checks the stack (statements, assignment and unary expressions, `new`, classes, binding patterns and the checks over them, and in a regular expression's pattern its groups, lookarounds and the v flag's nested classes, there as "Invalid regular expression: /…/: Maximum call stack size exceeded"). `ParserTests` covers 100 000-deep arrays, parentheses, objects, var/let/parameter/assignment patterns, regex groups, lookaheads and v-flag classes, blocks, templates, arrows, unary operators, `new`, class heritage and `**` chains. |
| test262 | `tests/ManagedWebEngine.Conformance.Test262 --parser` (`ParserConformance.cs`): each file of `test/language` and `test/built-ins` parsed with the goal its flags give (module; onlyStrict; noStrict and raw sloppy; otherwise sloppy and strict); a positive test passes when it parses in every mode, a `negative: phase: parse` test when it is rejected in every mode; stage-3 syntax beyond ES2025 is skipped. Baseline `baseline-parser.txt`: 46732 of 46740 (99.98 %, 957 skipped); the 8 failures are the Unicode 17.0 identifier tests (`language/identifiers/*-unicode-17.0.0*`): the runtime's character data predates Unicode 17. `tests/run-autotest.sh --test262` runs it after the Jint run (row "test262 syntax (own parser)" in report.md); the Jint run and its baseline are unchanged. |
| tests | `tests/ManagedWebEngine.Script.Parser.Tests` (`ParserTests`): positions of nodes and errors (also after multi-line templates and CRLF), every syntax area, Chrome-like messages, strict mode rules and directives, literal values, the declared names and scope facts, the nesting limit. |
| benchmark | `ParserBenchmarks` in `tests/ManagedWebEngine.Benchmarks` (`tests/run-benchmarks.sh artifacts/benchmarks --filter '*ParserBenchmarks*'`; Acornima 1.2 through Jint, in the benchmark project only). Agent container, 2 cores, short job (3 iterations; Acornima's codemirror run had a standard deviation of 64 ms), own parser → Acornima: codemirror bundle (1.9 MB, module) 68 ms / 19.6 MB → 129 ms / 23.2 MB; news-nuxt entry (0.8 MB, module) 26 ms / 11.6 MB → 36 ms / 11.4 MB; react-stockcharts chunk (0.6 MB, script) 61 ms / 20.1 MB → 57 ms / 18.5 MB. Cross-check with the median of 40 parses each after 5 warm-ups (Stopwatch, same container, two runs): codemirror 80/72 ms against 68/74 ms, news-nuxt 30/29 ms against 38/36 ms, react-stockcharts 61/57 ms against 62/62 ms: not slower than Acornima. Before the review of #1390 the own parser was 25–35 % slower on codemirror and react-stockcharts in that cross-check; the causes, fixed since: every identifier walked the scope stack up to three times for its yield/await checks (now only for the names yield and await), every identifier was looked up twice (keyword table and name pool; now one pool that also holds the keywords' token types), every assignment expression allocated its cover-grammar error record (now reused per nesting level), every function in strict code allocated a set for duplicate parameter names (now only for two or more parameters or a pattern) and every scope a declaration list (now on the first declaration). Up to 9 % more allocations remain on react-stockcharts: the AST keeps `ParenthesizedExpression` nodes and two full positions (offset, line, column) per node, and lists are built in a `List<T>` and copied to an array. |

### 9.100 Password manager hooks for hosts (#1392)

| Where | Was | Now | Why |
|---|---|---|---|
| 5 Host messages | — | `LoginFormsFound`, `LoginFieldFocused`, `LoginSubmitted` (engine to host), `FillLogin` (host to engine), `LoginForm`, `LoginField`, `LoginFieldKind`, `LoginSubmissionKind`; registered in `IpcSerializer`. `LoginSubmitted` and `FillLogin` print without their values | a host (Vandle) builds its password manager on the engine; the store, encryption, sync and UI are the host's (CEO) |
| 4.8 Core (`Page.Logins.cs`) | — | after each frame's layout the page scans its documents for login forms (at most every 100 ms, only when the DOM changed), reports focus on a login field, and the SPA pattern; `Submit` reports a login after `Forms.Plan` and the CSP form-action check, so the button, Enter, `requestSubmit()` and `submit()` all count. Values the person typed (`Edited`) or the host filled are kept per field; a value a script set does not match and is not reported | the ticket |
| 4.8 Core (fill) | — | `FillLogin` sets the values with `FormControlState.SetValue`, `UserChanged`, input (`insertReplacementText`) and change, and `ElementState.Autofill`; `FormControlState.ValueHiddenFromScript` makes the password's `value`, its entry in `new FormData(form)` and its `selectionStart`/`selectionEnd` read empty (0) until `NoteUserActivation` (key or pointer down); the submission sends the real value. No fill into a document with an opaque origin (file, data:, sandboxed) | as Chrome; an opaque origin names no site |
| 4.3 CSS | — | `PseudoClass.Autofill` for `:autofill` and `:-webkit-autofill` (hidden from AngleSharp by `SelectorEncoding`) | the ticket |
| 4.8 Core (`NetworkLog`) | every request body was logged and shown to the interceptor | a request body that holds a password the person entered or the host filled (as is or form-encoded) is empty in `NetworkRequestStarted` and in `RequestPaused` (CDP `Network.requestWillBeSent`, `Network.getRequestPostData`, `Fetch.requestPaused`); a paused request continued without a new body still sends the real one | no password in the Network log or CDP |
| 9.x Process boundary | a cross-site frame's renderer reached the host only with its console, cursor, fullscreen and context menu | `RendererProcessManager` forwards the three login messages as the top-level page's: `FrameId`, `FormId` and `FieldId` get the prefix `p<frame page id>/`, the boxes move by each iframe's place; `FillLogin` with such a `FormId` goes to that frame's renderer without the prefix. A login message whose `FrameOrigin` is of another site (registrable domain) than the URL the manager itself sent the frame page to is dropped (`SameSite`) | cross-site iframes in their own renderer; a compromised renderer cannot claim another site's logins |
| Host core | — | `WebViewCore.LoginFormsFound`, `LoginFieldFocused`, `LoginSubmitted` (boxes in view coordinates) and `FillLogin(...)`; the Avalonia, WPF and WinForms `WebView`s forward them. `render`, CDP, MCP and the web host ignore the messages | the ticket |
| Demo | — | `SessionLogins`: a test of the hooks, in memory for the session: the bar "Passwort für <Site> für diese Sitzung merken?" (Merken / Nein), then the site's login forms are filled; nothing is remembered or filled for an opaque origin ("null") | the ticket |
| tests | — | `LoginHookTests` (Core.Tests), `SiteIsolationTests.A_login_form_in_a_cross_site_iframe_is_found_filled_and_its_submission_reported` and the site check (Host.Headless.Tests), `CdpNetworkTests.A_password_the_person_typed_appears_in_no_network_or_fetch_event` (Cdp.Tests), the demo's `screenshots/demo/password-bar.png` and `password-filled.png` (the form filled after "Merken" and a reload) | the ticket |
| — | — | not in #1392: a password in the URL of a GET login form stays in the Network log's URL; `navigator.credentials`, HTTP auth, card and address autofill | out of scope |

### 9.101 contenteditable: editing hosts, editing commands, beforeinput with target ranges (#1385)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.1 DOM (`ContentEditable`) | contenteditable was only a name constant and a `:read-write` loop of its own | `ContentEditableState` (Inherit, True, False, PlaintextOnly; empty and "true" are True, an invalid value inherits), `ContentEditable.StateOf`, `Get`/`TrySet` (the `contentEditable` member: "inherit" removes the attribute, other values than the four are a SyntaxError in the binding), `EditingHostOf(node)` (the outermost element of the chain of editable ancestors; `contenteditable=false` cuts the chain; nothing inside a text control), `IsContentEditable`, `IsEditingHost`, `IsPlaintextOnly`. `:read-write` uses `IsContentEditable`. Inert content is not refused here but by Core, as focus and selection are | HTML 6.8.1 |
| 4.1 DOM (`Document.Editing`, `EditingMarks`) | — | the caret (a DOM position, in a text node or at an element without text) and its blink state, and the IME composition's text range, of the focused editing host; set by Core, a change marks layout dirty | paint draws what the engine decides, as with `FormControlState` |
| 4.1 DOM (`InputEvent.TargetRanges`) | — | `IReadOnlyList<StaticRange>`, empty by default; Jint's `getTargetRanges()` returns them as `StaticRange`s | Input Events 2 |
| 4.8 Core (`InputState`) | — | an editing host is focusable (click and Tab; never when inert) and focus-visible on a click, as a text control | the ticket |
| 4.8 Core (`Editing/RichTextEditing`, `Page.Editing.cs`) | — | while an editing host has the focus, `TextInput`, `PasteText`, the keys (after keydown, `EditingKey` after `FieldKey`) and the composition messages edit its DOM through the document's selection: insertText (into the text node at the caret, a new one where there is none, replacing a placeholder `br`; a selection is deleted first, a selection across blocks joins them), deleteContentBackward/Forward (a grapheme cluster), deleteWordBackward/Forward (Ctrl), deleteByCut (Ctrl+X copies first), insertParagraph (Enter splits the caret's block: a `p`, `div` or `li` into its own kind with its attributes but the id, other blocks into a `div`, the host's own text into a `div`; an empty half keeps a `br`), insertLineBreak (Shift+Enter, and Enter in plaintext-only: a line feed in plaintext-only or where `white-space` keeps line feeds, else `br`, two at a block's end), Backspace at a block's start and Delete at its end join two blocks, insertFromPaste (plain text; several lines become paragraphs, in plaintext-only line feeds), insertCompositionText. Each fires a cancelable `beforeinput` at the host (not cancelable while composing) with `inputType`, `data` and one target range, then `input` only if the DOM changed (Delete at the end of the last block fires no `input`); a canceled one changes nothing. Space, PageUp and PageDown stay with the editor (the page does not scroll; the space arrives as typed text). Ctrl+A selects the host's content; Left/Right (Ctrl: word) through the rendered text, Up/Down by line (hit test), Home/End to the line's ends, Shift extends; all stay inside the host. The composition: `compositionstart` (data: the replaced selection), per update `beforeinput`, `compositionupdate`, the text in place, `input`, then `compositionend`; `TextInputCaret` follows the host's caret. Blocks are the HTML block elements by name | the ticket; Chrome's default editing behaviour |
| 4.3 Script (Jint `DocumentBinding`) | — | `document.execCommand` and `document.queryCommandSupported` return false | the ticket: no execCommand formatting and no designMode |
| 4.4 Layout (`PaintPhase`) | — | the caret of `Document.Editing` (1 px, the text colour; `caret-color` is not parsed) on top of the text fragment that shows its offset, or at the content start of an element without text; the composition underlined in the text colour | as the caret and composition of a text control |
| 5 Messages (`AccessibilityStates`) | Focusable … Invalid | new flags Editable (a text field that is not read-only or disabled, an editing host) and Multiline (a textarea, an editing host unless `aria-multiline=false`; `aria-multiline=true` too) | screen readers need to know what can be edited |
| Accessibility | — | an editing host without a role is a `textbox`; its children stay in the tree (a text field's do not) | HTML-AAM |
| Hosts | read-only and the Value pattern from the role | WPF and Avalonia `PageNodeAutomationPeer`: the Value pattern also for a node with the Editable state (an editing host with a role of its own), `IsReadOnly` false for it; WinForms: a heading, paragraph, text or image with the Editable state is not ReadOnly | the ticket |
| Context menu, MCP | — | `ContextMenuRequested.IsEditable` is true inside an editing host (a right press focuses it); MCP `type` takes a node with the Editable state | the ticket |
| tests | — | `ContentEditableTests` (Core.Tests, screenshots `contenteditable/caret.png` and `caret-and-selection.png`), `TreeTests.An_editing_host_is_an_editable_multiline_textbox_whose_content_stays_visible`, `BrowserToolsTests.Type_by_ref_edits_a_contenteditable_editing_host`, the peers' `Editing_hosts_are_not_read_only_also_with_a_role_of_their_own` (Avalonia, WPF) and `An_editing_host_is_not_read_only_also_with_a_static_role` (WinForms) | the ticket |
| — | — | not in #1385: `execCommand` formatting and `designMode`, an undo stack, rich (HTML) paste, drag and drop of text, spell checking, vertical writing modes in editing hosts, `DataTransfer` on beforeinput (the pasted text is its `data`), `caret-color` | out of scope |

### 9.102 Script.IL: the own JavaScript engine, its architecture and the walking skeleton (#1391)

`src/Script/ManagedWebEngine.Script.IL` (namespace `ManagedWebEngine.Script.IL`, references only `Script.Abstractions` and
`Script.Parser`) is the own JavaScript engine that compiles JavaScript to IL (browser-engine-plan.md, "JavaScript engine").
`ILScriptEngine` implements `IScriptEngine` for realms **without a document**. No host, renderer or composition root
references it: Jint stays the engine everywhere until a later ticket switches. This section is the architecture the following
tickets of the epic build on; "now" is what the skeleton does, "later" what is decided but not built.

| Point | Decision |
|---|---|
| value representation | Now (#1419): a value is a CLR `object`: `double` (every number), `string`, `bool`, `Undefined.Value` (a singleton), `null` (JS null), a `JsSymbol` (#1406: identity by reference, the [[Description]] a string or undefined; the well-known symbols are static and shared by every realm, the `Symbol.for` registry is per realm, since no object crosses realms in the contract) or a `JsObject`. **Numbers without boxing where it counts**: `Operations.Num` boxes a number, the integers 0 to 32767 (not -0) as one shared box each, made on first use (loop counters, indices, lengths, small sums allocate nothing; `ToNumeric` of a number keeps its box, so `++`/`--` allocate nothing for them); a tree of `+ - * / %` (`Compiler.Arithmetic`) tests each operand for a number once and computes on unboxed doubles, boxing only the tree's result, any other operand takes the operator's full semantics at its node in the same order of evaluation; comparisons and other booleans are the two shared boxes `Operations.True`/`False`. **Strings that concatenate lazily**: `name += x` as an expression statement on a local, non-constant variable (not in eval or script completion code) appends with `Runtime.Append`: a result of 256 characters or more is a `JsRope` (a `StringBuilder` that the next append extends in place while the rope is its newest one, else a copy) kept in the variable's `Env` slot; every read of a variable (compiled reads, `with`/eval lookups, mapped `arguments`, imports) flattens it once (`Runtime.Flat`, the flat string cached in the rope), so no operator, built-in or host ever sees a rope. Later: the `JsValue` struct (a double plus an object reference, NaN-boxing is not possible in safe .NET) for locals and slots, decided per function by the compiler once type feedback exists (the tiering ticket). `Hole.Value` marks a let/const/class binding in its temporal dead zone and an array hole. A BigInt is a boxed `System.Numerics.BigInteger` (#1413, section 9.113). |
| object model | Now (#1419): **hidden classes**. A `Shape` (`Values.cs`) is the string keys of an object's named properties in creation order, each key's index in the object's slot array (`PropertySlot[]`: value or getter/setter, writable/enumerable/configurable; attributes stay in the slot, so changing them keeps the shape); objects that get the same keys in the same order share their shapes, the transition that adds a key is cached on the parent shape (locked: shapes are shared by every realm and thread) and held **weakly**, so a shape that no object and no inline cache uses any more is collected with its realm's objects; the transitions of collected shapes are pruned whenever a shape's table has doubled since its last pruning, so the shape tree stays proportional to what is alive. Shapes hold no prototype. Exotic objects (arrays, String objects, errors, typed arrays, mapped arguments, module namespaces, proxies: own properties besides the slots) start from `Shape.ExoticRoot`, whose shapes are never cached. **Dictionary mode**: an object with more than 64 named properties (`Shape.MaxProperties`), that gets a new property by a computed key (`m[k] = v` through `Operations.SetIndexed`: an object used as a hash map, so `m['id' + n] = …` makes no shape per key; `o['x']` with a constant key is a named site) or that loses a key other than its last (deleting the last key goes back to the parent shape) keeps its named properties in an `OrderedDictionary<string, PropertySlot>` for good and never hits an inline cache. The symbol-keyed properties stay in a second `OrderedDictionary<JsSymbol, PropertySlot>`, made on first use (#1406; since OrdinaryOwnPropertyKeys lists every symbol after every string, the order is integer indices ascending, strings, then symbols, each in creation order). `JsArray` keeps dense elements in a `List<object>` apart from the named properties and falls back to the named storage for non-default attributes. **Inline caches** (`PropertyCache.cs`): every named property site of compiled code (`o.x` reads, `o.x = v` and compound writes, `o.x(...)` calls) has its cache object, loaded as a constant; an entry maps a receiver `Shape` (one reference compare) to a slot of the receiver, to a slot of an object on its prototype chain (valid while the receiver's prototype is the same and `Shape.Epoch` has not moved), or for a write to the transition that adds the property; one entry is monomorphic, up to 4 polymorphic, a fifth shape makes the site megamorphic, which does the plain lookup from then on. `Shape.Epoch` rises on every structural change of an object that is some object's prototype (a key added or deleted, an attribute change, its prototype set, dictionary mode), which invalidates the prototype hits and adds. Entries are replaced as a whole, since compiled code is shared by the realms of an engine; a stale entry of the same shape (an older epoch) is replaced and does not count toward the 4. An entry holds the prototype and the holder it names only weakly (a `WeakReference`), so the compiled code, which outlives its realms, keeps no realm's objects alive; an entry whose objects were collected never hits again. **Internal methods** (#1415; the layer the object model ticket keeps): `JsObject` has ECMA-262's internal methods as virtual members, `GetPrototypeOf`, `SetPrototypeOf`, `IsExtensible`, `PreventExtensions`, `GetOwnProperty` (`GetOwnKey`), `DefineOwnProperty` (with a `PropertyDescriptor` whose fields may be absent; the ordinary one is `PropertyDescriptor.ValidateAndApply`), `HasProperty`, `Get` and `Set` with a receiver, `Delete` and `OwnPropertyKeys`, ordinary in `JsObject`, exotic in `JsProxy` and `JsCallableProxy` (a callable target; `JsFunction`'s `Call` and `Construct` are [[Call]] and [[Construct]]). The built-ins (Object, Reflect, JSON, Array, for-in, spread, rest, `instanceof`) call these, never the prototype and extensible fields, where a proxy can be the object. The property access of compiled code (the inline caches, `Operations.Get`, `Set`, `HasProperty`) keeps its fast paths for ordinary objects and hands over to the internal methods at the first object with `IsProxy` on the prototype chain, one field read per step; the shapes sit below this layer and exotic objects bypass the caches. |
| compilation pipeline | `Script.Parser` AST (with its `ScopeInfo` per scope) → **scope analysis** in the compiler (`CompileScope`: each function, block, catch and for head that declares names becomes a runtime `Env`; a name resolves at compile time to (hops, slot) or to the global scope) → **expression trees** (`System.Linq.Expressions`) → `LambdaExpression.Compile()`, which emits IL into an anonymously hosted, **collectible `DynamicMethod`** that RyuJIT compiles; a realm's code is collected with its last function object, as the WebAssembly compiler's `DynamicMethod`s are. Expression trees are the IL emitter of the skeleton because they bring correct IL for try/catch/finally, jumps out of protected regions and stack spilling; the cost (compile time about 1 ms per function, no sequence points in `DynamicMethod`s) is why the plan keeps a direct `ILGenerator` back end, as in `WasmCompilerEngine`, as the replacement once the debugger needs sequence points. **Lazy compilation per function**: a script's top level is compiled at once; each function literal becomes a `FunctionTemplate` whose body compiles on its first call (`Lazy<FunctionCode>`), so code never called is never compiled. Compiled code holds no realm: the realm is a thread-static of the running thread (`Operations.CurrentRealm`), so `ILScriptEngine` shares the parsed and compiled scripts across its realms by their text (up to 256 scripts; the test262 harness compiles once per run, not per test). Later: tiering (a cheap first compile, recompilation with inline caches and type feedback for hot functions; on-stack replacement is not planned). |
| environments and closures | Every scope that declares names is an `Env` (`object[] Slots`, `Parent`); the compiled code reads a variable of its own function through a local holding that scope's `Env` and an outer variable through `Parent` hops fixed at compile time; a closure keeps the `Env` it was created in (`ScriptFunctionObject.Closure`). `let` in a for head gets a fresh copy of its `Env` per iteration, so each closure sees its own `i`. TDZ: lexical slots start as `Hole`, a read or write checks. Global `var` and function declarations are properties of the global object, global `let`/`const` live in the realm's declarative record (`GlobalLexicals`) across scripts. `this` is the hidden slot `%this` of the nearest non-arrow function (arrows read it through the scope chain), `arguments` an unmapped object created only when the parser's `ScopeInfo.UsesArguments` says so. Later: variables no closure captures become IL locals instead of slots (the parser's scope facts suffice for that); direct `eval` and `with` keep their function in a dynamic mode with dictionary environments. |
| exceptions | A JS `throw` is a .NET exception: `JsThrow` carries the thrown value, `try`/`catch`/`finally` compile to .NET protected regions (catching `JsThrow` only). .NET exceptions are slow to throw (microseconds), which is acceptable for JS, where exceptions are exceptional too; the alternative (a completion flag after every call) would slow every call. The limits throw `ScriptLimitException`, which no script `catch` matches, so a limit unwinds through every frame (the `finally` blocks run). Errors the runtime raises (TypeError, ReferenceError, RangeError) are `JsThrow`s with an error object of the realm. **Completions through finally (#1408)**: expression trees cannot leave a .NET finally, so a JS `finally` is not compiled to one but **lowered** (decided over the direct `ILGenerator` back end, which stays the plan for sequence points and generators): the `try` block and its `catch` clause run in a .NET `try` that catches every exception into a pending variable; a `return`, `break` or `continue` to a target outside sets a completion variable (the return value in a second one) and jumps to the finally block, which is ordinary code after it; after the finally block a dispatch rethrows the pending exception (`ExceptionDispatchInfo`, stack kept) or makes the pending jump, which in nested `try` statements passes through each outer finally block the same way (`Compiler.Completions.cs`, `FinallyFrame`). A jump out of the finally block itself drops a pending JavaScript exception (`return` in `finally` overrides a `throw`), but a pending limit (`ScriptLimitException`) or engine error is rethrown instead, so a script still cannot swallow a limit. Every `try` with a `finally` is lowered, with or without jumps: one path, and the cost is two locals and a compare. |
| generators and async functions | Compiled as **state machines**, as C# does. Now (#1411) async functions, async arrows and async methods of object literals and classes: `Compiler.Async.cs` (`ResumableLowering`) lowers the function's expression tree, each `await` a numbered resume point; `Coroutine.cs` keeps the state, the value it suspended with and resumes with, and the locals. Expression trees cannot jump into an expression or a try block, so an `await` inside an expression is spilled (the operands before it go to temporaries, as Roslyn does), a try block with a resume point starts with a `switch` of its own that the outer `switch` jumps in front of, a catch clause with an `await` runs after the .NET try (the handler only stores the exception), and the .NET finally of for-of (the iterator close) does not run while the code unwinds to suspend. JavaScript `finally` blocks are ordinary code after the try already (Compiler.Completions.cs), so `await` in `finally` needs nothing more. Every variable of the lowered code (the `Env` locals, temporaries, completion records) lives in a `StrongBox<T>` in `Coroutine.Locals`. An async function is a coroutine driven by promise reactions (`AsyncFunctionRun`): every resume runs from a promise job, so 10 000 sequential awaits never grow the stack. Promise jobs go to `IScriptHost.QueueMicrotask` as `ScriptCallback`s, and the host's event loop runs them with `IScriptRealm.Invoke`, as with Jint — the engine never runs anything on its own. Now (#1414) generators too: generator functions and methods and async generators reuse `Coroutine` and the lowering with `yield` as further kinds of suspension point (`Coroutine.YieldMarker`, `YieldDelegateMarker` for each step of `yield*`, `StartMarker` after the parameters, so a generator call binds its parameters and throws their errors at once); `return()` resumes the code with a `GeneratorReturn` .NET exception that no JavaScript `catch` matches, so it unwinds through the lowered `finally` blocks and closes the iterators of enclosing for-of loops, and a `return`, `break` or `continue` out of a `finally` block overrides it as it overrides a pending throw (`Runtime.RethrowIfNotScript`); each `next()` resumes and returns at the next yield, so iterating never grows the stack (`Generators.cs`, `Compiler.Generators.cs`, `Realm.Generators.cs`). Async generators keep a request queue (`GeneratorRun.Enqueue`), driven by promise reactions as async functions are; `for await` awaits each `next()` and wraps a sync iterable in `%AsyncFromSyncIteratorPrototype%`. Not yet: leaving a `for await` early calls the iterator's `return()` without awaiting its promise (an `await` cannot stand in the .NET finally of the state machine). |
| limits | `ScriptLimits.Timeout` and `MaxStatements`: the compiled code calls `Runtime.Tick` on every loop back-edge and every call (a counter; the clock is read every 256 ticks), the realm throws `ScriptLimitException`, reported as `ScriptErrorKind.Limit`; `ScriptRealmOptions.Cancellation` is checked there too. `MaxRecursionDepth`: a depth counter per realm on every script function call, plus `RuntimeHelpers.TryEnsureSufficientExecutionStack`, both throw a catchable `RangeError` "Maximum call stack size exceeded"; the realm resets the depth after every evaluation, so it stays usable. `MaxMemoryBytes` (#1420): an allocation budget per evaluation (reset at each outermost evaluation or callback, as Jint resets its constraint), the limit error "The script used more memory than allowed and was stopped." (`ScriptErrorKind.Limit`), the realm stays usable; the GC heap itself cannot be limited per realm. **Decided: counting growth since the last GC**, not a recount from reachable roots (the compiled code's locals are no roots the runtime can walk). The allocations are counted by the runtime's counter of the script's thread (`GC.GetAllocatedBytesForCurrentThread`), which covers every allocation site at once (objects, arrays and their growing element lists, boxed numbers, strings, rope builders, ArrayBuffers and typed arrays) at no cost per allocation; `Realm.Tick` reads it every 256 ticks, with the clock. After every garbage collection the realm's memory is recounted: what it kept is at most what the GC heap grew by since the evaluation began (`GC.GetGCMemoryInfo`, heap size less fragmentation) and never more than it allocated itself; a heap below the starting heap means memory from before the evaluation was freed, and the baseline goes down by it. The estimate is the kept memory plus what the thread allocated since. Over the budget a full blocking collection confirms it before the script stops (at most once per eighth of the budget the thread allocates, so a realm near its budget does not collect at every check). Large allocations are checked directly, before the memory is taken (`Realm.ChargeAllocation`, from 1 MB): an ArrayBuffer (so every typed array) and its resize, `String.prototype.repeat`, `padStart`/`padEnd`, an array's length growing, and a rope (#1419) when it is flattened. **Its error**: a realm may exceed its budget by up to an eighth before it stops (the throttled confirmation), plus the allocations since the last collection; another thread's heap growth is counted to the realm up to its own allocations (too much), and garbage from before the evaluation that is collected while it runs, or memory another thread frees then, hides as much of the realm's memory (too little); a whole-process figure cannot tell realms apart. `LimitTests`: an endless array of buffers, of objects and an endless string stop at the budget within 25 %, a single allocation over it stops before it is made, ten times the budget in short-lived objects and dropped buffers does not stop (the class runs alone: a whole-process figure). test262 (own engine) unchanged in `built-ins/Array`, `ArrayBuffer`, `TypedArray`, `TypedArrayConstructors` and `String`; `JavaScriptBenchmarks` (own engine) at or below before, the largest difference +4 % (string join) within the short job's noise; `Tick` keeps its common path small, the checks of every 256th tick (clock, cancellation, memory) are a method of their own. WebAssembly memories keep their own maximum. |
| regular expressions | #1412: **translated to .NET `Regex`**, as the CEO decided (no own regex engine; one comes only if test262 shows the need). `RegExp/RegExpTranslator.cs` walks the pattern the own parser validated (`JavaScriptParser.ValidateRegExp`, the same early errors as literals) and writes a .NET pattern, without `RegexOptions.ECMAScript` (too limited): `\d`, `\w`, `\s` as explicit ASCII (and JavaScript white space) classes, `\b`/`\B` as lookarounds over `[0-9A-Z_a-z]`; `.` without `s` excludes `\n \r \u2028 \u2029`; `^`/`$` are lookarounds (without `m` the input's ends, so `$` never matches before a final `\n`; with `m` JavaScript's four line terminators); with `u`/`v` a surrogate pair is one code point for `.`, classes (astral ranges become surrogate-pair alternatives, negated classes a lookahead in front of any code point), quantified literals and `\u{...}`, and a lone surrogate never matches half of a pair; every capture group becomes a .NET group named `g<index>`, so numbering and duplicate names stay JavaScript's, and a backreference is `(?(gN)\k<gN>|)` (a group that did not take part matches empty; `\k<name>` over all groups of the name); `i` without `u`/`v` uses JavaScript's Canonicalize (simple uppercase, no non-ASCII to ASCII) through own case classes, so `/\u212A/i` does not match `k`; with `u`/`v` .NET's invariant case equivalence (`RegexOptions.IgnoreCase | CultureInvariant`), plus `\w` with ſ and K; Annex B without `u`: legacy octal escapes, `\8`/`\9`, `\c` without a letter, lone `{`, `}`, `]`, `\k` without named groups; modifiers `(?ims-ims:...)` (i as .NET's inline option, m and s in the translation); the `v` flag's nested classes, `&&`, `--` and `\q{...}` as code point set operations (strings as alternatives, longest first); `\p{...}` from own Unicode 17.0.0 tables (the version of the vendored test262; `RegExp/UnicodeProperties.Generated.cs`, generated from the UCD and the emoji data files, parsed on first use, `RegExp/UnicodeProperties.cs`): General_Category by every name and alias, Script and Script_Extensions by every name and alias, every binary property of ECMAScript's table, and with `v` the properties of strings (Basic_Emoji, Emoji_Keycap_Sequence, the RGI_Emoji_* sequences and RGI_Emoji, as alternatives longest first); an astral set becomes surrogate pairs grouped by high surrogate (one alternative per run of high surrogates with the same low surrogates); sticky as `\G(?:...)` with `Regex.Match(input, lastIndex)`. Programs are cached per realm by pattern and flags (512 at most, then the cache is cleared); a program executed 64 times is rebuilt once with `RegexOptions.Compiled`, and a translated pattern longer than 2000 characters (a Unicode property's classes) is compiled at once. A match runs under the realm's time limit: the `Regex` (a `TimedRegex` subclass) gets the rest of the script's time as its match timeout before every match, and a `RegexMatchTimeoutException` becomes the limit error (`ScriptErrorKind.Limit`), so catastrophic backtracking cannot hang the page and no catch in the script can swallow it; when the realm can be cancelled (`ScriptRealmOptions.Cancellation`), a match runs in slices (50 ms, doubled each time, at most the rest of the time) and the token is checked after each slice that timed out, so cancelling stops a match too (a long match costs at most about twice its time). **Known gaps** (what .NET cannot express): captures inside a quantified group are not reset per iteration (.NET keeps the last successful capture, JavaScript clears them: `/(?:(a)|b)+/.exec('ab')[1]` is `a`, not undefined), which also affects backreferences to them and duplicate named groups in repeated alternatives; a backreference under `i` compares with .NET's case equivalence, not JavaScript's Canonicalize (without `u`, `/(k)\1/i` matches `k` followed by the Kelvin sign); with `u`/`v` case-insensitive matching is .NET's invariant case equivalence, not full or simple case folding everywhere (`\u0390` vs `\u1fd3`); the `v` flag's case-insensitive complement of classes; a `u`-mode lastIndex inside a surrogate pair starts at the low half. |
| debugger | Later, the F12 Sources tab's `IScriptDebugger` (Jint's today, contracts.md 9.55) gets the same contract: the parser's exact positions give the **sequence points** (one per statement start); the compiler emits a debug check at each when the realm has a debugger (`ScriptRealmOptions.Debugger`): a call to a hook with the statement's id, which compares with the breakpoint table and the stepping mode (in, over, out by call depth) and blocks the engine thread in `IScriptDebugHost` as Jint does; scopes for the Variables pane come from the `Env` chain and the `CompileScope` names kept with each template. Code compiled without a debugger has no checks; setting the first breakpoint recompiles lazily (templates drop their code). |
| DOM and Web API bindings | Later (epic "Own JavaScript engine: DOM and Web API bindings"): the Jint bindings in `Script.Jint/Bindings` are Jint-specific (Jint's `ObjectInstance`, `ClrFunction`, `PropertyDescriptor`). The new engine gets its own binding layer: host objects as `JsObject` subclasses wrapping the DOM node (one wrapper per node per realm, kept in a weak table), WebIDL operations and attributes as native functions and accessors on prototype objects built once per realm from a table of the interface, the conversions of WebIDL (DOMString, unsigned long, callback functions as `ScriptCallback`) in one place. The binding logic that is not Jint-specific (what an operation does with `IScriptHost`) moves into engine-neutral classes both engines call, so the two can run side by side until the switch. Until then a realm with `ScriptRealmOptions.Document` gets no DOM: `document` is not defined. |
| contract members the skeleton cannot do | `EvaluateValue` and `CallFunction` return a `ScriptEvaluation` with an error "... is not supported yet"; `GetProperties` returns null; `Serialize`/`Deserialize` throw the `DataCloneError` the contract names for what cannot be cloned; `Debugger` is null. Syntax the compiler does not have (BigInt literals; regular expression literals compile since #1412) fails with `ScriptErrorKind.Syntax`, name SyntaxError, "<construct> is not supported yet" (inside a function: when the function is first called). |
| modules (#1416) | `EvaluateModule` runs a module graph as Cyclic Module Records (ECMAScript 2025, 16.2.1.6; `Realm.Modules.cs`, `Modules.cs`). **Module map**: per realm, keyed by URL and `type`; each request is resolved with `IScriptHost.ResolveModule` (referrer: the module's URL, its `BaseUrl` after a redirect) and fetched with `IScriptHost.LoadModule` once per realm, a failed load is kept as its error and not fetched again; an inline module (`inline`) stays out of the map. Loading, linking (Tarjan's DFS of InnerModuleLinking) and the start of the evaluation run synchronously in `EvaluateModule`; a resolution, network, syntax or link error anywhere in the graph (missing or ambiguous export: SyntaxError) and a synchronous throw come back as `ScriptResult.Error` once. **Compilation**: a module is compiled at once (`Compiler.Modules.cs`) into one scope with an `Env` the record owns from the start, so imports can point into it before it runs: its vars, functions, lexical declarations, `*default*` (an anonymous `export default`) and its imports. An import is a lexical constant whose slot holds an `ImportBinding` (the exporting module's `Env` and slot index): `Runtime.CheckInitialized` reads through it, so imports are live bindings with the exporter's temporal dead zone and an assignment is the TypeError of a constant; a namespace import holds the namespace object. The compiled code called with `[env, true]` only instantiates the hoisted functions (InitializeEnvironment, so a cycle can call them before the module ran), with `[env]` it runs the body. **Namespace objects** (`ModuleNamespace`): sorted export names, values read live, null prototype, not extensible, `@@toStringTag` "Module"; an exotic object on the internal methods of #1415 (`IsProxy`). **Top-level await**: a module body with `await` is compiled as the resumable state machine of async functions (#1411); evaluation follows InnerModuleEvaluation with [[AsyncEvaluation]], the async parent modules and the pending dependency count, and the asynchronous parts finish in promise jobs through the host's microtasks; a rejection after `EvaluateModule` returned goes to the host as an unhandled rejection of the graph's promise, not into the `ScriptResult`. **`import()`** (from scripts, referrer the running script's URL, and from modules) returns a promise and loads, links and evaluates in a later promise job (as HostLoadImportedModule completes in a host), so it never preempts the evaluation that asked; a module already evaluated gives its namespace. **`import.meta`**: an object with a null prototype, `url` and `resolve(specifier)` (through `ResolveModule`). **JSON modules**: `with { type: 'json' }` in static imports, re-exports and `import(x, { with: { type: 'json' } })` loads the text through `LoadModule` and parses it with the engine's JSON parser into a synthetic module with one export, `default`; another `type` is a TypeError, another attribute key a SyntaxError (static) or TypeError (`import()`). Not here: import maps (the host resolves), source phase imports and import defer. |

**Direct eval, indirect eval, `with` and Annex B (#1417).** Every `Env` knows its `CompileScope` (the names of its slots), so
names can be found at run time. A scope where names can appear at run time is *dynamic*: a `with` statement's scope (its `Env`
holds the object), the function scope of a sloppy function with a direct eval (its vars land in the `Env`'s `Extra`
dictionary) and the root of eval code (the caller's environments). A name whose compile-time lookup passes a dynamic scope
before it is found compiles to a run-time lookup (`Runtime.LookupGet`/`LookupSet`/`LookupCallee`/..., Runtime.Dynamic.cs:
with object, then the slot names, then `Extra`, then the global scope); every other name keeps its fixed slot, so a function
without direct eval or `with` (and a strict function's own names) compiles exactly as before
(`FunctionTemplate.UsesDynamicLookups` says which code has run-time lookups; Compiler.Dynamic.cs). `eval(...)` with the
realm's `%eval%` as callee is a direct eval: the text is parsed by `Script.Parser` (strict when the caller is), compiled as
eval code whose free names are all run-time lookups (so the compiled code does not depend on the caller and is kept in a
small LRU of 64 texts per engine, not in the script cache) and run with the caller's `Env`; sloppy eval code declares its vars
and functions in the nearest function's `Env` (or as deletable globals; a let of the same name in between is a SyntaxError),
strict eval code in its own `Env`; the completion value is the last expression statement's value. The global `eval` is the
indirect eval (global scope). Before compiling, the realm asks `IScriptHost.CheckStringCompilation` (CSP 'unsafe-eval', as
Jint's `CompilationCheckingHost` does) and throws an EvalError with the host's message when it refuses. Annex B in sloppy
code: a sloppy function with a simple parameter list gets a mapped `arguments` object (`MappedArguments`, indices alias the
parameter slots until deleted or redefined), and a function declared in a block is also a var of the enclosing function (a
global in a script) that gets its value when the declaration is reached (Compiler.AnnexB.cs). test262 (own engine) after
#1417: **10135 of 17556** (57.7 %, +725, no test that passed before fails); `language/statements/with` 157 of 158,
`built-ins/eval` 8 of 8, `language/eval-code` 168 of 324 (the failures are almost all generator and async function variants,
which the skeleton does not compile yet; `annexB` is not vendored in `tests/data/test262`). Not yet: eval in parameter
defaults gets no separate var environment, the `@@unscopables` of with objects (not read yet), the debugger's evaluation in
a paused frame.

RegExp (#1412, the row "regular expressions" above, `RegExpTests`): regular expression literals (a new object per evaluation, the translated program cached), `RegExp` (called and constructed, IsRegExp through `@@match`, `@@species`), `exec`, `test`, `toString`, `compile` (Annex B), the getters `flags`, `source` (EscapeRegExpPattern), `hasIndices`, `global`, `ignoreCase`, `multiline`, `dotAll`, `unicode`, `unicodeSets`, `sticky`, `lastIndex` semantics of the g and y flags, the match array with `index`, `input`, `groups` (duplicate names: the group that took part) and `indices` for d, `@@match`, `@@matchAll` with the RegExp String Iterator, `@@replace` (GetSubstitution with `$n`, `$nn`, `$<name>`), `@@search`, `@@split` (the built-in splitter searches forward instead of a sticky match per position), and `String.prototype.match`, `matchAll`, `replace`, `replaceAll`, `search`, `split` dispatching through them (only for objects, as ES2025). test262 since #1412: the `regexp-*` features (not `legacy-regexp`), `String.prototype.matchAll` and `Symbol.match`, `matchAll`, `replace`, `search`, `split` are off `FeatureSkipList.OwnEngine`; the whole own-engine run after merging #1411, #1413 and #1415: **29458 of 30643** (96.1 %, 16933 skipped by feature, 27.3 min on 2 cores; the 613 generated property-escape tests build strings of up to a million code points twice each and take most of the time). `built-ins/RegExp`: 1805 of 1817 (99.3 %, `property-escapes` 611 of 613); the RegExp-based String methods (`String/prototype/match`, `matchAll`, `replace`, `replaceAll`, `search`, `split`): 336 of 339 (99.1 %); together 2141 of 2156 (99.3 %). The RegExp failures left: captures in quantified groups not reset per iteration (duplicate named groups, `lookahead-quantifier-match-groups`, `nullable-quantifier`, `S15.10.2.5_A1_T4`, `S15.10.6.2_A1_T6`), full case folding, and two property-escape tests (Decimal_Number, Other_Number) at the runner's 10 s limit on 2 cores. `JavaScriptBenchmarks` "regex tokenizer" (a global token regex over 100 KB of source, without the memory limit, which only this workload drops): Jint about 4.1 s, the own engine about 50 ms per run (BenchmarkDotNet short job, in-process, 2 cores; Jint's regex goes through its own conversion per exec).

What the skeleton runs (`tests/ManagedWebEngine.Script.IL.Tests`, `LanguageTests` and `LimitTests`): numbers, strings,
booleans, undefined, null; var/let/const with TDZ; function declarations and expressions, closures, `this`, `arguments`,
arrow functions, default parameters, named function expressions; object literals (computed keys, getters, setters, methods,
`__proto__`) and array literals with holes; property get/set/delete; every operator of the scope (arithmetic, bitwise,
comparison, equality, logical, `??`, typeof, void, in, instanceof, conditional, assignment and compound/logical assignment,
update); template literals; if/for/for-in/while/do/switch/break/continue/labels; throw/try/catch/finally; the Error
constructors; the standard library the test262 harness needs (Object: create, defineProperty/defineProperties,
getOwnPropertyDescriptor, getOwnPropertyNames, keys, getPrototypeOf/setPrototypeOf, freeze, preventExtensions, is; the
Object.prototype methods; Function.prototype.call/apply/bind/toString; Array: isArray, push, pop, indexOf, join, slice, forEach,
map, concat; String: fromCharCode, length, charAt, charCodeAt, indexOf, slice, substring, split, case conversion; Number and
Boolean basics; Math basics; parseInt, parseFloat, isNaN, isFinite), console, timers and `queueMicrotask` through the host.
`$262` and `print` come from the runner's prelude through `DefineGlobal`, as for Jint.

Symbol and the iterator protocol (#1406, `IterationTests`): `typeof` "symbol"; ToPrimitive asks `Symbol.toPrimitive` first,
`Object.prototype.toString` reads `Symbol.toStringTag`, `instanceof` calls `Symbol.hasInstance` (`Function.prototype` has it,
OrdinaryHasInstance follows bound functions); ToString and ToNumber of a symbol throw a TypeError, `String(symbol)` gives its
descriptive string. Built-ins: `Symbol` (not a constructor; `for`, `keyFor`, `prototype.description`, `toString`, `valueOf`,
`@@toPrimitive`, `@@toStringTag`, the thirteen well-known symbols), `Object.getOwnPropertySymbols`, `%IteratorPrototype%`, the
array iterator (`keys`, `values`, `entries`, `@@iterator` of arrays and of the arguments object) and the string iterator (by
code points), `Array.from` (iterables, then array-likes), `Array.of`, `Object.fromEntries`, `Object.groupBy`, `AggregateError`.
The iterator protocol is `Iteration` (GetIterator, IteratorStepValue, IteratorClose; an `IteratorRecord` is done once the
iterator is exhausted or its `next` threw). The compiler's own partial files: `Compiler.Iteration.cs` (for-of, spread in array
literals, calls and `new`) and `Compiler.Destructuring.cs` (array and object patterns in var/let/const, assignments, parameters,
catch parameters and for-in/for-of heads, with defaults, holes, nesting, rest elements and rest parameters; object spread is
`CopyDataProperties`). for-of evaluates its right side with the loop's names in their TDZ and gets a fresh scope per
iteration; the loop body sits in a protected region whose catch closes the iterator on a thrown JavaScript value (the thrown
value wins over errors of `return()`) and whose finally closes it on break, return, or a labelled jump out (errors of
`return()` propagate); an exhausted iterator or one whose `next` threw is not closed. Array patterns do the same around their
elements and close the iterator afterwards if it is not done. A `ScriptLimitException` marks the iterator done without running
`return()`, so no script runs while a limit unwinds. A member target of a destructuring assignment evaluates its object and key
before the value is fetched (the spec's order); a function, arrow or method under a computed key (a symbol gives
`[description]`) gets its name at run time. A parameter list with defaults, patterns or a rest parameter keeps its names in
their TDZ until each is initialized, in order (`function f(a = b, b) {}` throws a ReferenceError). A String object
(`JsStringObject`, from ToObject or `new String`) has its characters as own enumerable read-only index properties and an own
`length`, so object spread, `Object.keys` and `Object.getOwnPropertyNames` see them.

The iterator helpers (#1418, `Builtins/IteratorBuiltins.cs`, `IteratorHelperTests`): `Iterator` is an abstract constructor
(`new Iterator()` throws, a subclass constructs) whose prototype is %IteratorPrototype%, with `constructor` and
`@@toStringTag` as accessors that ignore assignments to the prototype itself. `map`, `filter`, `take`, `drop` and `flatMap`
return an Iterator Helper: without generators in the compiler it is a CLR object with a step function and a generator state
(start, yielded, running, done; `next` while running is a TypeError), which pulls one value of the underlying iterator per
`next`; its `return` closes flatMap's inner iterator, then the underlying one (in the start state only the underlying one).
A throwing callback closes the underlying iterator, a throwing `next` of it does not; a non-callable argument or a bad limit
closes the receiver before `next` is read (test262's current argument validation). `Iterator.from` returns an iterator that
inherits from Iterator.prototype as is and wraps any other in %WrapForValidIteratorPrototype%. `Intl.Segmenter`
(`Builtins/Intl/Segmenter.cs`) computes a string's boundaries once per Segments object: graphemes are .NET's text elements;
words and sentences apply the UAX #29 rules to those clusters (so WB4/SB5 and the emoji and regional indicator rules hold),
with the break classes from the Unicode categories and short code point lists; without ICU's dictionary, a run of Han, of
Hiragana or of Katakana is one word. `isWordLike` is true when a segment holds a letter, digit, kana or ideograph (ICU's
rule status); a cluster that starts with Extend, Format or ZWJ (a soft hyphen after a letter) joins the one before it, as
WB4 and SB5 say. `Intl.supportedValuesOf` names only what the own constructors accept: the calendars gregory and iso8601,
no collation, the numbering system latn. Most test262 tests of `built-ins/Iterator` build their iterators with generator functions, which the compiler
does not have yet: they fail with "A generator function is not supported yet".

The acceptance criterion of #1418, at least 90 % of `built-ins/Iterator` pass, is measured without the tests that need
generator syntax, as the ticket owner decided (generators are another piece of the language core, as classes were for
#1406): 270 of 273 pass (98.9 %); with them 270 of 411 (65.7 %). The 3 other failures need regular expression literals
in the harness; Iterator.zip (`joint-iteration`, not in ECMAScript 2025) is skipped like
Iterator.concat.

Temporal, part 1 (#1471, `Builtins/Temporal/*.cs`, `TemporalTests`): `Temporal.Duration`, `Instant`, `PlainDate`,
`PlainTime`, `PlainDateTime`, `PlainYearMonth`, `PlainMonthDay` and `Temporal.Now` (without `zonedDateTimeISO`) in the ISO
8601 calendar, after the current proposal text. Values are CLR objects (`JsTemporalDuration` with its ten fields as
doubles, `JsTemporalInstant` with its epoch nanoseconds as `BigInteger`, the Plain types with an `IsoDate` and `IsoTime`
and the calendar id); time durations and epoch nanoseconds are exact `BigInteger` arithmetic, and every rounding
(RoundNumberToIncrement, NudgeToCalendarUnit, NudgeToDayOrTime, BubbleRelativeDuration) compares exact integer
fractions, so no double rounding reaches a result; `total` divides exactly and rounds once (`TemporalMath.Divide`). The
ISO calendar's date arithmetic is own code (days from civil, month and year balancing, ISO weeks); .NET is used only for
named time zones (`TimeZoneInfo`) in `Temporal.Now` and `Instant.prototype.toString`'s `timeZone`, which accept UTC,
offsets and the system's IANA zones. The strings are parsed by an own parser of the Temporal grammar
(`TemporalParser.cs`: dates, times, offsets, annotations with the critical flag, the ambiguity rules of times without
`T`, durations with fractional hours and minutes). Property bags are read in code unit order and each field converted
right away, as PrepareCalendarFields does; options are read before any validation. A non-ISO calendar is a RangeError,
a `relativeTo` with a time zone too (both part 2). Where the spec text and test262 disagree, test262 wins: a rounding
window whose end is clamped to a shorter month moves on by one step (`rounding-window.js`), and `PlainYearMonth.add`
rejects units below months. test262 (until #1472): `Temporal` stayed on the own engine's skip list, but
`FeatureSkipList.RunsAnyway` ran the tests below `built-ins/Temporal/` except `ZonedDateTime/` and
`Now/zonedDateTimeISO/`. Of those tests 3478 of 3705 pass (93.9 %); the failures use
`Temporal.ZonedDateTime`, `toZonedDateTime`, `toZonedDateTimeISO` or a zoned `relativeTo`, which part 2 brings.

Temporal, part 2 (#1472, `Builtins/Temporal/TemporalZonedDateTimeBuiltins.cs`, `TemporalTimeZones.cs`,
`Builtins/IanaTimeZones.cs`, `TemporalTests`): `Temporal.ZonedDateTime` (`JsZonedDateTime`: epoch nanoseconds as `BigInteger`,
the time zone and calendar ids) with all its getters and methods, `Temporal.Now.zonedDateTimeISO`,
`Instant.prototype.toZonedDateTimeISO`, `PlainDate`/`PlainDateTime.prototype.toZonedDateTime`, the other types' `from`
of a ZonedDateTime and a ZonedDateTime `relativeTo` of `Duration.compare`, `round` and `total` (RoundRelativeDuration
takes the zone's epoch function, so days are wall-clock days: NudgeToZonedTime and a day as an irregular unit).
GetPossibleEpochNanoseconds asks the offsets a day before and after a wall-clock time, so a gap gives none and an
overlap two; disambiguation (`compatible`, `earlier`, `later`, `reject`) and the `offset` option (`prefer`, `use`,
`ignore`, `reject`) follow InterpretISODateTimeOffset, a string's offset matching to the minute only when it has no
seconds part. Time zones: UTC and offsets are computed. Named zones on Linux: the zone's TZif file (RFC 8536, read by
`IanaTimeZones`) gives the offsets, exact to the second (local mean time, Africa/Monrovia's -00:44:30 until 1972, which
`TimeZoneInfo` cuts to whole minutes), and the transitions up to its last offset change; after it `TimeZoneInfo` (the
TZ string's rules) is sampled day by day, at most 400 days from the last explicit change, and the change found to the
second. The names and links of `tzdata.zi` resolve names whose files a distribution leaves out (Debian's tzdata without
tzdata-legacy: `Asia/Calcutta` keeps its name with `Asia/Kolkata`'s rules), for Temporal and for `Intl`'s
`DateTimeFormatter.FindZone` alike. On Windows (no TZif files, no `tzdata.zi`) `TimeZoneInfo` with ICU's mapping is all
there is (a zone that abolished daylight saving time ends its transitions with the end of its last rule with it): whole minutes and Windows' history, so the years before about 1970 differ from Linux; the named-zone test of
`TemporalTests` (2024 rules of Vienna and New York) runs in the Windows job too, the sub-minute test only where TZif
files exist. `TimeZoneInfo` covers the years 1 to 9999, after them a zone keeps its edge offset. `timeZoneId` keeps the
name as given (in the data's spelling, no canonicalisation); `equals` treats UTC's aliases as one zone and, with
`tzdata.zi`, a link as its zone; without it (Windows) only the name decides, since `TimeZoneInfo` maps different IANA
zones to one Windows zone. Intl keeps its own canonicalising lookup otherwise (`Intl.DateTimeFormat` still turns UTC's
aliases into `UTC`, which three canonical-tz tests of intl402 reject). The ISO 8601 calendar only: test262's
`built-ins/Temporal` needs no other; intl402's calendars and Temporal's intl402 formatting are not in the own engine.
test262: `Temporal` and `canonical-tz` are off the own engine's skip list (`RunsAnyway` is gone); `built-ins/Temporal`
passes 4626 of 4626, the own engine's run 46039 of 46784, intl402 1094 of 3207 (its Temporal tests fail on the
non-ISO calendars and the formatting, which are not in this ticket).

Round 2, #1408: **optional chaining** (`a?.b`, `a?.[k]`, `f?.()`; `Compiler.Chains.cs`): a `ChainExpression` compiles its
links innermost first, each passing its value on to the rest of the chain, so a `?.` whose left side is null or undefined
skips the whole chain (a conditional, no jump out of an expression); a call keeps its member's object as `this`, also
through parentheses (`(a?.b)()`), and `delete a?.b` is true when it short-circuits. **Tagged templates**: the tag is called
with the site's template object and the substitutions (a member tag with its object as `this`); the template object
(`Runtime.GetTemplateObject`) holds the cooked strings, undefined for an invalid escape, and as its non-enumerable `raw` the
raw strings, both frozen, and is cached per realm (`Realm.TemplateObjects`) and per site, the parsed `TemplateLiteral` node,
which is one per source location (compiled scripts are shared by their text, so the same text evaluated again in a realm
gets the same objects; an `eval` would differ, eval is round 3). `String.raw`. `return`/`break`/`continue` out of `finally`
blocks and out of `try` with a `finally` (the exceptions row). `debugger` is a no-op (no debugger in the skeleton).
test262 since #1408: `optional-chaining` and `tagged-template` are off `FeatureSkipList.OwnEngine`; of the 147 tests that run
in `language/expressions/optional-chaining`, `tagged-template`, `template-literal`, `built-ins/String/raw` and with those
features elsewhere, 128 pass (87.1 %; 90.1 % without the 5 that need `eval`, round 3: the count the ticket's 90 % target is measured by, as
the product owner decided); the other 14 fail on what later
tickets bring (classes, async functions, for-of, spread, `Reflect`, the Function constructor).

test262: `tests/ManagedWebEngine.Conformance.Test262 --engine il` runs the same runner against the own engine with its own
skip list (`FeatureSkipList.OwnEngine`: the contract's own limits as for Jint, and the features the skeleton does not have) and
its own baseline `baseline-il.txt`: **24618 of 27223** passed (90.4 %, 20353 skipped by feature, 5.1 min on 2 cores, measured
by #1413 alone with the keyed collections, binary data and BigInt, section 9.113; #1409 alone: 12664 of 17641, 71.8 %, 29935
skipped by feature, 1.6 min, with the standard library part 1, section 9.106; the tickets of the epic were measured each on its own and the
package's run gives the count of all together); #1407 alone: 12276 of 20094, 61.1 %, 27482 skipped by feature, 121
Atomics/agent, 2.4 min on 2 cores, with classes, the Function constructor and indirect eval; #1406 alone: 12251 of 21180, 57.8 %,
26396 skipped by feature, 1.9 min; #1408 alone: 9512 of 17596, 54.1 %, 29980 skipped by feature, 1.8 min;
the skeleton alone: 9410 of 17556). #1406 took Symbol, Symbol.iterator, Symbol.toPrimitive, Symbol.toStringTag,
Symbol.hasInstance, destructuring-binding, destructuring-assignment, object-spread, object-rest, rest-parameters, for-of and
array-grouping off the skip list (the other well-known symbols stay: species, unscopables, isConcatSpreadable, asyncIterator
and the RegExp ones need constructs the engine does not have yet). The tests of these features and of the for-of folders: 2587
of 3654 run pass (70.8 %); of the 1067 failures, 661 use class syntax (another ticket of the epic; without them 86.4 %), 307
need built-ins the engine does not have yet (Date, Promise, Map, Set, WeakMap, ArrayBuffer, DataView, RegExp, JSON, typed
arrays), 70 call methods of existing built-ins it lacks (String trimStart/trimEnd/replaceAll, Array find/flatMap, Object
assign/entries/values/hasOwn, `__defineGetter__`, `__proto__`), 25 need other missing syntax (eval, generators, regular
expression literals, BigInt), and 4 are left: the mapped arguments object (for-of over aliased `arguments`), two argument-order
details of `toPrecision` and `split`, and a bound function's length. `tests/run-autotest.sh --test262` runs it after the Jint
run and the parser run (section "test262 (own engine)" in
report.md). Jint's run, list and baseline are unchanged (`--engine jint` is the default). The most frequent failures name the
next steps: built-ins not there yet (Date, Promise, ArrayBuffer, RegExp, JSON, Map), regular
expression literals, harness helpers calling methods the skeleton lacks, and `return` out of a `finally` block (compiled since
#1408). The runner
names a test that runs longer than a minute on stderr (the first full run found a prototype cycle that made a lookup loop
forever; `Object.setPrototypeOf` now refuses cycles).

The acceptance criterion of #1406, at least 85 % of the tests of its features and of the for-of folders pass, is measured
without the tests that need class syntax, as the ticket owner decided (classes are another ticket of the epic): 2587 of 2993
pass (86.4 %).

Classes (#1407, `Compiler.Classes.cs`, `ClassRuntime.cs`, `ClassTests`): declarations and expressions, constructors, methods,
getters and setters, static members, computed keys, public and private instance and static fields, private methods and
accessors, `#x in obj`, static blocks, `extends` (also `null` and the built-in constructors, which take their prototype from
new.target, so `class X extends Array` keeps a tracking `length`, `extends Error` an `[[ErrorData]]` and `extends Function`
makes functions), `super(...)`, `super.x` (also in object literal methods through their [[HomeObject]]), `new.target`, the
class TDZ, the this TDZ of derived constructors and `Function.prototype.toString` with the source text of classes, methods
(without `static`) and functions. A class body is a scope of its own: the inner class binding and one slot per private name,
which holds a fresh Private Name each time the class is evaluated; private elements live in a dictionary per object
([[PrivateElements]]), brand checks throw Chrome's TypeErrors ("Cannot read private member #x from an object whose class did
not declare it"). Every non-arrow function keeps itself and new.target in two slots of its scope, so arrows find
[[HomeObject]], the class for `super(...)` and new.target lexically. Error objects have V8's own `stack`, made when it is first
read (so a subclass can set `name` after `super(...)`): the name and message, then one `at <anonymous>` line, as there are no
stack frames yet. For the class tests that build code from strings, the ticket also brings the Function constructor
(`Realm.Function.cs`; compiled at once, so syntax the engine lacks is its SyntaxError) and the global `eval` called indirectly
(PerformEval with direct false: global var and function declarations, deletable and checked first; let, const and class in
their own scope; strict eval code entirely in its own scope; the completion value of the last top-level expression
statement); both ask `IScriptHost.CheckStringCompilation()` first and throw its EvalError when the host refuses. Since #1417
the global `eval`, direct and indirect, is #1417's (Realm.Eval.cs, below), which replaced this indirect eval. Not yet: generator and async methods (they fail
with "... is not supported yet"), decorators. test262 of the class features (`class`, `class-fields-*`,
`class-methods-private`, `class-static-*`, `super`, `new.target`): **2195 of 2538** run pass (86.5 %), 3158 more are skipped
for features on the list (generators, async iteration, destructuring, Symbol.iterator). The 343 failures, grouped: direct
`eval` 141, generator methods 96, async methods 46, Symbol 14, Promise 11, destructuring 7, Proxy 6, spread 4, Reflect 4,
`__lookupGetter__`/`__lookupSetter__` 4, Unicode 17 identifiers of the parser 4, modules 2, regular expression literals 2,
tagged templates 1, `for-of` 1: none of them a class construct of this ticket.

Proxy and Reflect (#1415, `JsProxy.cs`, `Builtins/ProxyBuiltins.cs`, `Builtins/ReflectBuiltins.cs`, `ProxyTests`): the Proxy
constructor (only with `new`, no `prototype` property) with all 13 traps and their invariant checks (ECMA-262 10.5, V8's
TypeError texts "'get' on proxy: ..."), `Proxy.revocable`, callable proxies (a function target: `typeof` gives "function") and
constructible ones (a constructor target), and every function of `Reflect`. The traps sit behind the internal methods of the
object model row above, so the language and the built-ins observe them as the spec says: property access, `super.x` and `super.x = v` ([[Get]] and [[Set]] on the home object's [[GetPrototypeOf]] with `this` as the receiver), `bind` (the bound function's prototype from [[GetPrototypeOf]]), `in`, `delete`,
`instanceof`, `with`, for-in (ownKeys, getOwnPropertyDescriptor per key, getPrototypeOf; a proxy is asked once per key, as
EnumerateObjectProperties does), spread and rest (CopyDataProperties), Object's functions (keys, entries, assign,
defineProperty, freeze, seal, getPrototypeOf, ...), JSON.parse's reviver and JSON.stringify, `Array.isArray`, `concat`, `flat`
and Object.prototype.toString (IsArray sees through a proxy). The argument lists of `Reflect.apply`, `Reflect.construct` and the keys of an ownKeys trap longer than 10,000,000 are a RangeError. Object.prototype is an immutable prototype exotic object. test262
(`--engine il`) with `Proxy`, `Reflect`, `Reflect.construct`, `Reflect.set` and `Reflect.setPrototypeOf` off the skip list:
`built-ins/Proxy` **265 of 271** (97.8 %; the 6 failures need regular expression literals or modules), `built-ins/Reflect`
**153 of 153**; the whole run **21772 of 25209** (86.4 %, 22367 skipped by feature, 3.2 min on 2 cores), main before the
ticket 20974 of 24346, and no test that passed on main fails (compared test by test). The benchmark below, alternating main
and the ticket with 20 iterations twice each: every workload of the own engine within the run-to-run spread of main (array
sum 1.18 to 1.26 ms against 1.32 to 2.17 ms, fib(20) 2.68 to 2.98 ms against 2.99 to 3.14 ms, property loop 2.09 to 2.11 ms
against 2.03 to 2.50 ms, string concatenation 2.02 to 2.29 ms against 2.63 to 3.06 ms); the fast paths check one `IsProxy`
field per prototype step and keep the non-virtual own-property lookup.

Benchmark (`JavaScriptBenchmarks` in `tests/ManagedWebEngine.Benchmarks`, `tests/run-benchmarks.sh artifacts/benchmarks --filter
'*JavaScriptBenchmarks*'`): the same scripts on Jint and on Script.IL, each workload a function called through
`IScriptRealm.Invoke` after a first call (parsing and compiling are not measured). Agent container, 2 cores, short job
(3 iterations), measured while the test262 run used the other core, so the spread is large; mean (median) times:

| Workload | Jint | Script.IL | Script.IL against Jint |
|---|---:|---:|---|
| fib(20), recursive | 313.6 ms (318.6) | 20.0 ms (8.9) | faster, about 16× (calls are direct delegate calls of compiled code; Jint interprets every call) |
| property read/write loop over 100 objects of one shape, 100 rounds | 49.1 ms (48.9) | 9.9 ms (11.6) | faster, about 5×, without inline caches (dictionary lookups) |
| array sum over 10 000 elements | 37.7 ms (48.5) | 10.4 ms (5.9) | faster, about 4× (the dense array fast path), but 5× the allocations: every double is boxed |
| string concatenation, 2000 appends | 3.3 ms (2.8) | 15.1 ms (16.1) | **slower**, about 5×, and 108× the allocations: `+=` copies the whole string each time, Jint keeps a string builder (a rope or builder string type is a planned step of the value representation) |

The planned next steps follow from it: a `JsValue` struct to stop boxing numbers, strings that concatenate lazily, then
hidden classes and inline caches.

**Object model and value representation (#1419).** The rows "value representation" and "object model" above are now built:
shapes with cached transitions, slot arrays, dictionary mode, inline caches at the named property sites, shared boxes for
small integers, unboxed arithmetic trees and lazily concatenated strings (`ObjectModelTests`). `JavaScriptBenchmarks` gained
a polymorphic site (4 shapes), a megamorphic site (20 shapes, made by named adds of a subset of five keys: a computed key
would put the objects in dictionary mode), object creation in a loop (10 000 literals of 3 properties)
and string building by `+=` (20 000 appends, `s += 'item ' + i + ', '`) and by `join` (20 000 parts). Agent container,
2 cores, short job, quiet machine; mean time and allocated bytes per call, before (the engine of #1418) and after:

| Workload | Jint | Script.IL before | Script.IL after | after against Jint |
|---|---:|---:|---:|---|
| fib(20) | 13.9 ms, 3685 KB | 2.68 ms, 3164 KB | 2.28 ms, 1882 KB | about 6× faster |
| property loop | 7.40 ms, 310 KB | 2.16 ms, 1892 KB | 1.72 ms, 232 KB (12 % of before) | about 4× faster |
| array sum | 4.75 ms, 309 KB | 1.53 ms, 1641 KB | 1.24 ms, 229 KB (14 % of before) | about 4× faster |
| string concat (2000 appends) | 0.63 ms, 189 KB | 4.46 ms, 20 439 KB | 0.19 ms, 270 KB | about 3× faster (before: 7× slower) |
| string `+=` (20 000 appends) | 6.16 ms, 2917 KB | 3955 ms, 4 359 715 KB | 3.41 ms, 4103 KB | about 1.8× faster (before: 570× slower) |
| string `join` | 14.7 ms, 4401 KB | 20.8 ms, 7128 KB | 6.16 ms, 3517 KB | about 2.4× faster |
| polymorphic site | 4.65 ms, 306 KB | 1.42 ms, 1657 KB | 1.04 ms, 219 KB | about 4.5× faster |
| megamorphic site | 4.24 ms, 306 KB | 1.38 ms, 1657 KB | 1.13 ms, 219 KB | about 3.7× faster (after the second review: the workload rebuilt, all three runs anew) |
| object creation | 4.46 ms, 3673 KB | 2.81 ms, 5938 KB | 2.22 ms, 2735 KB | about 2× faster |
| 10000 awaits | 921 ms, 25 708 KB | 10.5 ms, 22 659 KB | 10.9 ms, 15 471 KB | about 85× faster |
| regex tokenizer | 3310 ms | 42.9 ms, 57 594 KB | 35.5 ms, 42 569 KB | about 90× faster |
| generator 100000 | 119 ms, 78 589 KB | 45.3 ms, 71 879 KB | 32.9 ms, 46 103 KB | about 3.6× faster |

The allocations left in the loops are the boxes of numbers above 32767 (the running sums); the `JsValue` struct for locals
and slots stays with the tiering ticket. test262 `--engine il` (test/language and test/built-ins) before and after on the
same machine: 39706 and 39710 of 40437 passed, no test that passed before fails; the four new passes are tests that hit the
runner's time limit before (three generated property-escape tests, which build their strings with `+=`, and
`decodeURI/S15.1.3.1_A2.5_T1`). After the review (weak transitions, dictionary mode on a new property by a computed key, weak cache entries, stale
entries that no longer count toward the 4) the benchmark numbers stayed within the spread of the table, and test262 `built-ins/Object` and
`language/expressions` (14 545 tests) again have no test that passed before the ticket and fails now.

**Promise and async functions (#1411).** `Builtins/PromiseBuiltins.cs`: `Promise` complete as ECMAScript 2025 has it
(the constructor, then/catch/finally with SpeciesConstructor, thenables through NewPromiseResolveThenableJob,
resolve/reject/all/allSettled/any/race/withResolvers/try, `Symbol.species`), each job a `PromiseJob` queued with
`IScriptHost.QueueMicrotask`. `await` is Await of the specification: PromiseResolve(%Promise%, value) and a reaction of the
engine's own (no function object) that resumes the coroutine (contracts.md 9.102, "generators and async functions"). An async
function is no constructor, has no `prototype` and its [[Prototype]] is %AsyncFunction.prototype% (`[Symbol.toStringTag]`
"AsyncFunction"; the AsyncFunction constructor itself, which compiles text, is not there yet). Unhandled rejections: Jint
reports none to the host (its realm only words a rejected promise of `EvaluateValue` as "Uncaught (in promise) ..."), so the
own engine uses the same wording on the host path for uncaught errors: a promise rejected without a handler is remembered
(HostPromiseRejectionTracker), and a timer of delay 0 (`IScriptHost.SetTimer`, so after the microtask checkpoint, as HTML's
"notify about rejected promises") reports each one still without a handler once through `IScriptHost.ReportError` with the
message `(in promise) <error>`, which the default prints as the console error `Uncaught (in promise) <error>`. What the
lowering does not take: an `await` inside a .NET finally or fault block or a filtered catch (the compiler makes none from
JavaScript) and in a value position the lowering does not know (a SyntaxError "await in this position is not supported yet").
test262 (`--engine il`): `Promise`, `Promise.allSettled`, `Promise.any`, `Promise.prototype.finally`,
`promise-with-resolvers`, `promise-try` and `async-functions` are off the own engine's skip list; the whole run **22323 of 25172** (88.7 %, was 12664 of
17641 in `baseline-il.txt`, 22404 skipped by feature, 6.2 min on 2 cores while other builds ran), `built-ins/Promise` **607 of
683** (88.9 %; 69 of its 76 failures are the `await-dictionary` proposal `Promise.allKeyed`/`allSettledKeyed`, which neither
engine has, the others BigInt, Proxy and Promise.try's wrapping), `language/statements/async-function` 72 of 72,
`language/expressions/async-function` 87 of 89 (sloppy reassignment of the function's own name throws), `async-arrow-function`
57 of 58, `await` 18 of 18, `built-ins/AsyncFunction` 10 of 16 (no AsyncFunction constructor). Unit tests:
`AsyncTests` (microtasks before timers, await in loops, catch and finally, rejection through await, async methods and arrows,
an unhandled rejection reported once, 10 000 sequential awaits and 10 000 chained thens, the Promise statics). Benchmark:
`JavaScriptBenchmarks` has the workload "10000 awaits" (an async function awaiting 10 000 times; the measurement includes
running the queued jobs). Agent container, 2 cores, short job (3 iterations), mean (median): Jint 1142 ms (1178 ms), Script.IL
45.3 ms (52.9 ms), about 25× faster, 0.88× the allocations (22.0 MB against 25.1 MB).

Generators and async iteration (#1414): `generators`, `async-iteration`, `Symbol.asyncIterator` and `Array.fromAsync` are off the own
engine's skip list; the whole run **35814 of 37753** in `baseline-il.txt` (94.9 %, was 24618 of 27223; 9823 skipped by feature,
8.8 min on 2 cores while other builds ran). The tests whose path names generators, async generators, `yield`, `for await`, the
async iterator prototypes or `Array.fromAsync`: **5668 of 5732** (98.9 %); `built-ins/Array/fromAsync` 82 of 95 (9 of the 13 failures
load the harness `temporalHelpers.js`, which needs regular expression literals; 3 never finish within 10 s).
`built-ins/GeneratorFunction` and `AsyncGeneratorFunction` 11 of 21 each: there is no GeneratorFunction constructor yet (the
Function constructor still refuses generator and async source). Unit tests: `GeneratorTests` (next/return/throw, generator
methods of objects and classes, `finally` on an early `return()` and on `break`, `yield*` to a generator and to a plain
iterator with `return`/`throw` forwarding, `for await` over an async generator and an array of promises, `Array.fromAsync`,
100 000 values and deep `yield*` recursion). Benchmark: `JavaScriptBenchmarks` has the workload "generator 100000" (a for-of
over a generator of 100 000 values).

### 9.103 reportError and a constructible DocumentFragment for GitHub's sign-in page (#1402)

| Where | Was | Now | Why |
|---|---|---|---|
| 3.3 Script.Jint (`MessagingBindings`) | no `reportError`; the global's `onerror` of a worker missing | `self.reportError(e)` in windows and workers (HTML "report an exception"): a cancelable `ErrorEvent` at the global (`message` `"Uncaught "` and the value as a string, `filename`, `lineno` and `colno` of the calling script, `error`); not canceled, `JintRealm.ReportException` hands it to `IScriptHost.ReportError` as an uncaught exception (the console line, in a worker also the error event at the Worker object). The worker global gets `onerror` | GitHub's bundle calls `reportError` (bot-check investigation #1389) |
| 3.3 Script.Jint (`EventBinding`, `MessagingBindings`) | the global's `onerror` was called with the event | the global's `onerror` is an `OnErrorEventHandler`: an `ErrorEvent` calls it with message, filename, lineno, colno and error, and `true` cancels | HTML 8.1.8.1 |
| 3.3 Script.Jint (`DocumentBinding`) | `DocumentFragment` threw "Illegal constructor" and was no constructor, so `class extends DocumentFragment` failed with "super class is not a constructor" | `new DocumentFragment()` (DOM 4.7): a fragment of the realm's document with the prototype of `new.target`, so subclasses work | GitHub's bundle extends `(globalThis.DocumentFragment \|\| EventTarget)`, found with a temporary diagnostic on github.com/login |
| tests | — | `DomBindingTests.A_class_extends_DocumentFragment_as_in_GitHubs_bundle_and_new_DocumentFragment_works`, `DomBindingTests.ReportError_fires_a_cancelable_error_event_at_the_window_and_logs_unless_canceled`, `WorkerTests.ReportError_in_a_worker_fires_a_cancelable_error_event_at_its_global_and_logs_unless_canceled` (Core.Tests) | the ticket |
| — | — | not in #1402: the other interface objects without a constructor (`Node`, `Element`, `Text`, `Comment`, `AbortSignal`, ...) are still no constructors, so `class extends` them fails as before (in Chrome every interface object is a constructor); uncaught exceptions of scripts do not fire an `ErrorEvent` at the window yet | out of scope |

### 9.104 Iframes in shadow trees (#1401)

| Section | Was | Now | Why |
|---|---|---|---|
| 4.2 Dom | `Document.FrameInserted`, `FrameRemoved` and `FrameSourceChanged` (9.95) only for the document tree | they follow "connected" (DOM: the shadow-including root is the document): `FrameInserted` after an insertion into a connected parent, also into a shadow root of a connected host (an `attachShadow` root, open or closed, or a declarative one); `FrameRemoved` after a connected element was removed, also from a shadow tree; `FrameSourceChanged` for a connected iframe. A removed shadow host takes the iframes of its shadow trees with it | Cloudflare Turnstile appends its challenge iframe into a closed shadow root (docs/investigations/bot-checks.md) |
| 4.8 Core | `CreateFrames` walked the document tree | it walks the shadow-including tree (a host's shadow tree before its children), for the parsed document (declarative shadow roots), an inserted subtree and an inserted shadow host; `RemoveFrames` already ended every context whose iframe is not connected. Such a frame loads, fires `load` at its iframe, delays the document's load and is a remote frame with site isolation like any other; its rectangle comes from the fragments, which follow the flat tree, so layout, paint, hit testing, input and `RemoteFrameChanged` need no change | an iframe in a shadow root must work as one in the document |
| 3.3 Script / Core | `frames`, `length`, `window[i]` and `iframe.contentWindow` used the same list of frames | `frames`, `length` and `window[i]` count only the iframes in the document tree (HTML "document-tree child navigables"); `iframe.contentWindow`/`contentDocument` and a frame window's `closed` take every connected iframe, also one in a shadow tree; `parent` and `top` from inside work as before | HTML |
| — | not included | — | a frame in another renderer (site isolation) still gets no `postMessage` relay to or from the page (9.81); Turnstile's challenge iframe is cross-site, so with site isolation its messages to the page do not arrive. In process (without site isolation) they do |
| 8 | — | Core `FrameTests`: same-origin iframes in an open, a closed and a declarative shadow root load, fire `load`, have `contentWindow` and `contentDocument`, are not counted in `window.length`, and removing the host ends the frame; Turnstile's pattern in process (closed shadow root, cross-site iframe, `postMessage` to the page, a click and a key reach the frame). Host.Headless `SiteIsolationTests`: a cross-site iframe in a closed shadow root runs in its own renderer, fires `load`, is painted at its place and gets a click. Reference pages for testers: `tests/reference-pages/iframe/shadow-roots.html` (rendered and compared: declarative, open and closed shadow roots and Turnstile's pattern with `postMessage`, clicks and keys) and `tests/reference-pages/site-isolation/frames/shadow-root.html` (example.com in a closed shadow root, for the demo with `--out-of-process`; not rendered) | the ticket's acceptance |

### 9.105 innerText and outerText (#1403)

| Where | Was | Now | Why |
|---|---|---|---|
| Script contract | — | `IScriptHost.GetInnerText(Element)` (default: the element's `TextContent`, as for an element that is not being rendered): the element's text as rendered | the getters of `innerText` and `outerText` |
| 4.8 Core | — | `RenderedText`: HTML's rendered text collection steps over the flat tree with the computed style the layout uses, after the layout is brought up to date (as `getComputedStyle`): display none, script and style, the contents of replaced elements, text that is not visible and the hidden part of a closed details element left out; a line break around block-level boxes, `<option>` and `<optgroup>`, a blank line around `<p>`, `<br>` and table rows as line feeds, tabs between table cells; CSS Text 3 white-space processing and text-transform as the inline layout applies them; an element that is not being rendered gives its text content | the ticket |
| Script.Jint | — | `HTMLElement.innerText` and `outerText`: the getters through the host, the setters by the "set the inner text" and "set the outer text" steps (text nodes and a `<br>` per LF, CR or CR LF; outerText replaces the element, merges the neighbouring text nodes, `NoModificationAllowedError` without a parent; null as the empty string) | the ticket |
| tests | — | `ScriptEngineContract` (the getters through the host, the setters), Core `WindowApiTests` (script and style, display none, visibility, nested blocks, a table, `<br>`, text-transform, pre, a closed details element, a display none subtree, the setters); WPT `html/dom/elements/the-innertext-and-outertext-properties`: 264 of 272 subtests (was 10) | the ticket |
| — | — | not in #1403: `content-visibility` (the engine has no such property), `::first-line` and `::first-letter` styles, `Selection.toString()` | the ticket |

### 9.106 Script.IL: the standard library part 1 (#1409)

The own engine's core built-ins per ECMAScript 2025, as far as they need neither Symbol/iterators nor RegExp. Each built-in
lives in its own file under `src/Script/ManagedWebEngine.Script.IL/Builtins/` (a part of the partial `Realm`), and
`Realm.Globals.cs` only registers them and keeps the shared helpers, so the parallel tickets of the epic touch different files.

| Built-in | What it has |
|---|---|
| Object (`ObjectBuiltins.cs`) | assign, entries, values, hasOwn, getOwnPropertyDescriptors, seal/isSealed/freeze/isFrozen/preventExtensions/isExtensible beside the skeleton's members; Annex B `__proto__`, `__defineGetter__`/`__defineSetter__`/`__lookupGetter__`/`__lookupSetter__`. Not here: fromEntries and groupBy (iterators), getOwnPropertySymbols (Symbol ticket). |
| Function (`FunctionBuiltins.cs`) | The Function constructor: as the spec does, the parameters are checked on their own and the body on its own (each in a function declaration of its own that must parse and end where the text ends, so a comment or brace cannot reach from one into the other, e.g. `Function('/*', '*/){')` is a SyntaxError); then the source text the spec assembles (`function anonymous(params\n) {\nbody\n}`) goes through the own parser like any script (same engine, so the same cache and the realm's limits when it runs). `Function.prototype.toString` returns the source text of script functions (each function template keeps the text of its script; for methods, getters and setters of object literals the whole method definition, `foo() {}`, `get x() {}`) and `function name() { [native code] }` for native ones. Function.prototype has the throwing `caller`/`arguments` accessors; sloppy functions have own `caller`/`arguments` null, as in V8. |
| Array (`ArrayBuiltins.cs`) | Every member except the iterator-based ones (keys, values, entries, `@@iterator`) and Array.from over iterables (it takes array-likes and strings): splice, sort (a stable merge sort, comparator NaN counts as equal, undefined last, holes removed), reverse, shift/unshift, lastIndexOf, includes (SameValueZero), find/findIndex/findLast/findLastIndex, filter, reduce/reduceRight, some/every, fill, copyWithin, flat/flatMap, at, toReversed/toSorted/toSpliced/with, Array.of, generic over array-likes with the length semantics of the spec (2^53-1 checks). Species is not consulted (no Symbol): results are plain arrays. |
| String (`StringBuiltins.cs`) | padStart/padEnd, trim/trimStart/trimEnd (and trimLeft/trimRight), repeat, startsWith/endsWith/includes, at, codePointAt, fromCodePoint, raw, normalize, isWellFormed/toWellFormed, concat, lastIndexOf, substr, replace/replaceAll/split with string patterns (`$$`, `$&`, `` $` ``, `$'`), localeCompare and the toLocale*Case members as the ordinal fallback. String objects are their own type (`JsStringObject`: read-only length and index properties). match, matchAll, search and the RegExp forms of replace/split come with the RegExp ticket. |
| Number and Boolean (`NumberBuiltins.cs`) | toFixed, toExponential and toPrecision exact (the double as a fraction of BigIntegers, ties to the larger n as the spec says); toString(radix) with V8's digits (DoubleToRadixCString); the shortest round-trip digits for toString(); the constants, isFinite, isInteger, isSafeInteger, Number.parseFloat/parseInt (the global functions). |
| Math (`MathBuiltins.cs`) | All functions and constants of ES2025 (f16round and sumPrecise are separate features, still skipped); log1p and expm1 with Kahan's correction, exact to about an ulp near 0. |
| JSON (`JsonBuiltins.cs`) | An own strict JSON reader (SyntaxError with V8-like messages), parse with reviver (InternalizeJSONProperty), stringify with a replacer function or property list, indent (number or string, at most 10), toJSON, boxed primitives, TypeError "Converting circular structure to JSON", lone surrogates escaped (well-formed stringify). |
| Error (`ErrorBuiltins.cs`) | The cause option (InstallErrorCause); `stack` as an own non-enumerable data property as Chrome has it (an error object is a `JsError` of #1407, which makes the text when it is first read), `Name: message` followed by one frame line `    at <anonymous>`: the engine keeps no call frames yet, so it cannot list the real ones. |
| recursion | The recursive built-ins (JSON.parse, JSON.stringify, the reviver, Array.prototype.flat/flatMap) check the stack on every level (`Realm.EnsureStack`, `RuntimeHelpers.TryEnsureSufficientExecutionStack`) and throw the RangeError "Maximum call stack size exceeded" as script calls do, so deep or cyclic input never ends the process with a StackOverflowException. |
| global (`GlobalBuiltins.cs`) | encodeURI/encodeURIComponent/decodeURI/decodeURIComponent (UTF-8, URIError on lone surrogates and bad sequences, the reserved set kept by decodeURI), escape/unescape (Annex B), parseInt, parseFloat, isNaN, isFinite, globalThis. |

test262 (`--engine il`, baseline-il.txt): **12664 of 17641** passed (71.8 %, was 9410 of 17556), 29935 skipped by feature, 1.6
min on 2 cores; `change-array-by-copy` is off the own engine's skip list. Per folder of the ticket (passed of run): Array 2529
of 2664 (94.9 %), Boolean 42 of 46 (91.3 %), Error 38 of 40 (95.0 %), Function 392 of 434 (90.3 %), JSON 110 of 111 (99.1 %),
Math 268 of 268, NativeErrors 81 of 81, Number 310 of 313 (99.0 %), Object 2929 of 3204 (91.4 %), String 854 of 1022 (83.6 %;
132 of its 168 failures are in match, search, split and replace with a RegExp, without them 854 of 890, 96.0 %),
encodeURI/encodeURIComponent/decodeURI/decodeURIComponent 169 of 169, parseInt/parseFloat/isNaN/isFinite 121 of 121, global
16 of 29 (55.2 %, below the ticket's 85 %). The 13 failing tests of built-ins/global, each with what it needs: eval, which the
compiler does not have (the global `eval` function and direct eval): `S10.2.3_A1.1_T2`, `S10.2.3_A1.2_T2` (the global object
has an `eval` property), `S10.2.3_A1.3_T1` to `_T4` and `S10.2.3_A2.3_T1` to `_T4` (call `eval`); Date, out of scope of this
ticket (the Date/Intl ticket): `S10.2.3_A1.1_T3`, `S10.2.3_A1.2_T3`, `global-object.js` (the global object has `Date`). The failures left need what other tickets bring: Date (112 Object tests), RegExp, eval, `with`, classes,
generators, Proxy, BigInt and the iterator-based members (Object.fromEntries, Array.from over iterables). Unit tests:
`StandardLibraryTests` (sort stability, JSON round trips and errors, number formatting, the string, URI and error edge cases,
the Function constructor's early-close check).

### 9.107 Permissions Policy (#1425)

| Where | Was | Now | Why |
|---|---|---|---|
| Security | — | `PermissionsPolicy`: the policy of a document (`Create(origin, inherited, header)`), `IsEnabled(feature[, origin])` ("is feature enabled in document for origin": inherited policy, then the declared allowlist, else the default allowlist), `Allowlist(feature)`, `ForFrame(containerPolicy)` (Chrome's `InheritedValueForFeature`, per feature one allowlist the child's origin must match), `ParseContainerPolicy(allow, allowfullscreen, self, src)` (the iframe's `allow` directives, `*`/`'self'`/`'src'`/`'none'`/origins, an empty allowlist is `'src'`, the first directive of a feature wins; `allowfullscreen` adds fullscreen for `*` unless named), `ParseHeader(header, self)` (the `Permissions-Policy` header as an RFC 8941 dictionary: `*`, `self`, origin strings, inner lists; a malformed header declares nothing; unknown features and parameters are ignored), `Serialize` (an inherited policy as header text), `Features` (the known features with Chrome's default allowlist: `*` for `attribution-reporting`, `browsing-topics`, `ch-ua`, `ch-ua-mobile`, `ch-ua-platform`, `join-ad-interest-group`, `picture-in-picture`, `private-aggregation`, `run-ad-auction`, `shared-storage`, `shared-storage-select-url`, `storage-access`, `sync-xhr`, `unload`; `'self'` for the others); `PermissionsAllowlist` (`Everyone`, `Nobody`, `Of(origins)`, `Matches`, `Intersect`); an internal structured field dictionary parser | the ticket: the policy model in Security |
| 4.8 Core | the "cross-origin-isolated" check read only the iframe's allow attribute | every document a browsing context shows gets its policy when its policies are adopted: a top-level document inherits nothing (or, in a remote frame's page, what the process manager passed), a nested one inherits from the document around its iframe and the iframe's `allow`/`allowfullscreen`; the document response's `Permissions-Policy` header is its declared policy (about:blank, about:srcdoc and the engine's own pages declare none). The legacy `Feature-Policy` header is not read | the ticket; Chrome applies `Permissions-Policy` only |
| Host | — | `RemoteFrameChanged.FramePolicy` and `Navigate.FramePolicy` (`string?`, init, in `Navigate`'s equality): the inherited policy of a remote frame as header text (per feature the origins it is enabled for). The page sends it with every `RemoteFrameChanged`; the process manager keeps it per frame page and puts it on every navigation of the frame page (the first one, a changed URL, a followed link or form, a restart); the frame page keeps the last one it got and its top-level documents inherit it, so frames in frames inherit across processes. A changed allow attribute applies from the frame's next navigation on | the ticket: "pass it to remote frames with the existing frame messages" |
| 3.3 Script | — | `IScriptHost.PolicyFeatures` (null: no `document.featurePolicy`, as in a worker) and `AllowsFeature(feature, origin)`; the Jint bindings define `FeaturePolicy` and `document.featurePolicy` (Chrome's: `allowsFeature(feature[, origin])`, `features()`, `allowedFeatures()`), each document's answered by its own realm's host | the ticket |
| Core | — | the checks: entering fullscreen with the media controls' button needs `fullscreen` (leaving does not); the autoplay attribute starts a muted element only with `autoplay` (HTML's "eligible for autoplay"; Chrome lets muted autoplay play regardless); `navigator.credentials.create`/`get` reject NotAllowedError without `publickey-credentials-create`/`-get` before the host is asked (the cross-origin frame restriction of 9.98 stays until its own ticket; #1426 lifted it, section 9.113); `crossOriginIsolated` needs `cross-origin-isolated` in the document, top-level too. There is no Fullscreen API (`requestFullscreen`), no async Clipboard API and no Web Share in the engine yet, so `clipboard-read`/`-write` and `web-share` are only reported | the ticket: "the existing features check it ... where present" |
| tests | — | Security.Tests `PermissionsPolicyTests` (header, allow, defaults, inheritance, the text form); Core.Tests `PermissionsPolicyTests` (header, allow, allowfullscreen and a frame in a frame in one process), `MediaTests` (fullscreen button and autoplay under `fullscreen=(), autoplay=()`), `WebAuthnTests` (create and get under the header); Host.Headless.Tests `SiteIsolationTests` (a cross-site frame and its own cross-site frames in their processes) | |
| WPT | — | `permissions-policy/`: the testharness.js pages that need no WPT server feature (no `.sub.`, no https, no tentative), with the resources they load; their pages run in the nightly run of every page: 2 of 9 subtests pass (`baseline-testharness-all.txt` now 14330 of 52377). The others test the spec's `document.permissionsPolicy`, which Chrome does not have (the engine follows Chrome's `document.featurePolicy`), opaque-origin frames that report through it, or a `.headers` file the static server does not send | the ticket |

### 9.108 Passkey autofill: conditional mediation (#1427)

| Where | Was | Now | Why |
|---|---|---|---|
| Auth.Abstractions (`IAuthenticator`) | no listing | default members `CanListDiscoverableCredentials` (false) and `GetDiscoverableCredentialsAsync(rpId)` (empty), record `DiscoverableCredential(CredentialId, UserEntity User)`; the chosen passkey completes the get through `GetAssertionAsync` with only its ID in AllowCredentials | default members, so the existing authenticators stay as they are |
| Auth.Windows | — | `WebAuthNGetPlatformCredentialList` and `WebAuthNFreePlatformCredentialList` from API version 4 (NTE_NOT_FOUND: none); the libfido2 authenticator keeps the default (a key lists its credentials only with the PIN) | the ticket |
| 4.3 Script (`CredentialBindings`) | conditional mediation NotSupportedError, `isConditionalMediationAvailable()` false | `get` with `mediation: 'conditional'` is `ScriptCredentialOperation.ConditionalGet`, `isConditionalMediationAvailable()` asks the host (`IsConditionalMediationAvailable`); conditional `create` stays NotSupportedError | conditional create is out of scope |
| 4.8 Core (`Page.WebAuthn`, `ScriptRunner.WebAuthn`) | one pending request per page | a conditional get waits in a slot of its own without timeout, beside the availability requests; a modal create or get cancels it with AbortError (`WebAuthnCancelled`), as Chrome; abort, navigation and close end it as before; after each frame a focused input or textarea of its document with the `autocomplete` token `webauthn` is reported on each new focus and on each press into it (`WebAuthnFieldFocused`, its bounds as the login fields' of #1392), also when the field had the focus before the request began; as Chrome shows its list on each focus and click | the engine reports, the host shows the choice (decided in the ticket) |
| 5 Messages | — | `WebAuthnRequested.Conditional`, `WebAuthnOperation.IsConditionalMediationAvailable`, `WebAuthnFieldFocused` (registered in `IpcSerializer`); hosts without an authenticator (CDP, MCP, web host, headless renderer) answer NotAllowedError as before, so a conditional get rejects there and the availability is false | — |
| Host core (`WebViewCore`) | — | a conditional request waits in the core without asking the authenticator; `WebAuthnFieldFocused` lists the passkeys (filtered by allowCredentials) and raises `PasskeysOffered` (RP ID, the field's bounds in view coordinates, `WebViewPasskey` list) when there is at least one; `ChoosePasskeyAsync` signs with the chosen one and answers; a failed choice (the person cancelled Windows Hello) leaves the request waiting; `IsConditionalMediationAvailable` is true for an available authenticator that can list (false on Linux). The Avalonia, WPF and WinForms `WebView`s forward the event and the method | — |
| Demo | — | `PasskeyList`: a simple list of the offered passkeys right under the field ("Passkey für <RP ID>", name and account); a click signs in, Esc, a click into the page or a navigation closes it | the ticket |
| tests | — | Core.Tests `WebAuthnTests` (conditional get pending, field focus offers the passkeys, the chosen one resolves with an assertion that verifies, abort, a modal get cancels it, conditional create rejected), Host.Core.Tests `WebAuthnTests` (offer, choice, cancelled request, false on Linux), Auth.Windows.Tests (listing over the faked webauthn.dll), Demo.Tests `screenshots/demo/passkey-list.png` (a second press offers again, the choice resolves the page's promise) | — |
| — | — | not in #1427: conditional create (automatic passkey upgrade), passkeys of security keys and phones in the list, closing the demo's list when the field loses the focus by keyboard (Tab) | the ticket |

### 9.109 CDP WebAuthn domain: virtual authenticators (#1428)

| Where | Was | Now | Why |
|---|---|---|---|
| new project `ManagedWebEngine.Auth.Virtual` (references only Auth.Abstractions, no package) | the software authenticator only as a test double (`SoftwareAuthenticator`, TestDoubles) | `VirtualAuthenticator : IAuthenticator` with `VirtualAuthenticatorOptions` (`Protocol` ctap2 or u2f, `Transport` usb/nfc/ble/cable/internal, `HasResidentKey`, `HasUserVerification`, `IsUserVerified`, `AutomaticPresenceSimulation`; U2F only usb/nfc/ble, without resident keys and user verification): ES256 keys on the runtime's `ECDsa`, attestation none, AAGUID zero, credentials (`VirtualCredential`: ID, RP ID, P-256 key, user handle, resident, signature counter, user names) in memory; `AddCredential`, `GetCredential`, `RemoveCredential`, `ClearCredentials`, the events `CredentialAdded` (made by an operation) and `CredentialAsserted`. Create: ES256 needed (NotSupportedError), excluded credential InvalidStateError, a required resident key or user verification the authenticator lacks ConstraintError, a required verification that does not succeed NotAllowedError; resident when the authenticator has resident keys and the RP does not discourage them. Get: a credential of the RP (allowed, or resident without allow list), a required verification must succeed (NotAllowedError). UV flag when verification was asked for (not discouraged) and succeeded; a preferred one that fails only leaves the flag off. Without presence simulation an operation waits until it is cancelled. Attachment platform for internal, else cross-platform; transport "cable" is reported as "hybrid" | a shipped authenticator the CDP server can use; the test double stays for the Core tests (it holds and counts operations) |
| Cdp (`CdpWebAuthn` per target, `CdpClient`, `CdpTarget`) | every `WebAuthnRequested` NotAllowedError | `WebAuthn.enable`/`disable` (disable removes every authenticator of the target), `addVirtualAuthenticator` (only while enabled, else an error as in Chrome; `hasLargeBlob`, `hasCredBlob`, `hasMinPinLength`, `hasPrf` true are refused), `removeVirtualAuthenticator`, `addCredential` (base64 ID, user handle and PKCS#8 P-256 key; a resident credential needs an authenticator with resident keys and a user handle), `getCredentials`, `getCredential`, `removeCredential`, `clearCredentials`, `setUserVerified`, `setAutomaticPresenceSimulation`; the events `WebAuthn.credentialAdded` and `credentialAsserted` (authenticatorId, credential) go to the target's sessions that enabled the domain. While enabled with an authenticator the target answers the page's requests with them: a registration with the first (in the order added) whose transport fits the requested attachment, a sign-in with the first that holds a matching credential (else the first); availability (`isUserVerifyingPlatformAuthenticatorAvailable`) is true with an internal authenticator that has user verification. The answer runs beside the target's message pump; `WebAuthnCancelled` (abort, timeout, navigation) ends it without an answer. Without the domain or an authenticator: NotAllowedError as before | passkey sign-in flows of sites and own apps tested with Playwright as with Chrome |
| tests | — | `PlaywrightWebAuthnTests` (Cdp.Tests: register and sign in on http://localhost through `newCDPSession` and a virtual authenticator, `getCredentials`/`getCredential` and the events, `setUserVerified(false)` fails a UV-required get, `clearCredentials`, `disable`; an added credential signs in, unknown authenticator and not-enabled errors, no presence until the page's timeout); `VirtualAuthenticatorContractTests` (Contracts.Tests: the authenticator contract) | — |
| — | — | not in #1428: the WPT webauthn tests (testdriver), large blob, credBlob, minPinLength, PRF, `WebAuthn.setResponseOverrideBits`, `setCredentialProperties`, the events `credentialDeleted` and `credentialUpdated`, backup flags | the ticket |

### 9.110 Web Animations API (#1429)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.2 Css contract | `ResolveKeyframes` only | `IStyleEngine.ComputeKeyframes(element, (offset, declarations)[])` (a script's keyframes computed against the element's own style like a rule's, one result per entry, same offsets not merged) and `ParseEasing(text)`, both with defaults | `element.animate` keyframes and easings |
| Script contract | — | `Animations.cs`: `ScriptKeyframe`, `ScriptEffectTiming`, `ScriptComputedTiming`, `IScriptAnimationEffect` (target, timing, computed timing, composite, iteration composite, keyframes) and `IScriptAnimation` (the playback model of Web Animations 1: start and current time, playback rate, play state, pending, replace state, play, pause, reverse, finish, cancel, updatePlaybackRate, persist, commitStyles; notices for the realm's promises and events, `Listener`); `IScriptHost.CreateKeyframeEffect`, `CreateAnimation`, `GetAnimations(root, subtree)`, `AnimationTimelineTime` (defaults: none) | the ticket |
| 4.8 Core (`Animations/`) | `AnimationTimeline` with its own CSS animation and transition records | `WebAnimation` (playback model, pending play and pause tasks resolved in the frame's timeline update, the finished state with its notification), `KeyframeEffect` and `EffectTiming` (Web Animations 1, §4.6 to §4.9: phases, fill, iteration start, directions, easing with the before flag); `CssAnimation` and `CssTransition` are `WebAnimation`s; per element the effect stack is the own style, the CSS animations, the script animations in creation order, then the transitions (their cascade origin is above the animations'); finished fill animations replaced entirely by later ones are removed; `Interpolation.Add` (numbers, lengths and colours sum, transform lists concatenate; other properties replace); opacity and transform animations keep the paint-only path (no layout) | one engine for CSS and script animations |
| 4.8 Core (`ScriptRunner.Animations`) | — | the host methods above; the animations' notices go to their listeners in the rendering update before the animation frame callbacks (update animations and send events); `getAnimations` updates style and layout first | the ticket |
| Script.Jint | — | `AnimationBindings.cs` (JavaScript over a native bridge): `Animation` (an `EventTarget`; `ready` and `finished` promises, `onfinish`/`oncancel`/`onremove`, `id`, `effect`, `timeline`), `AnimationEffect`, `KeyframeEffect` (both keyframe forms, its copy constructor, getKeyframes/setKeyframes, getTiming/updateTiming/getComputedTiming, composite, iterationComposite), `AnimationTimeline`, `DocumentTimeline`, `AnimationPlaybackEvent`, `CSSAnimation`, `CSSTransition`; `Element.animate`/`getAnimations({subtree})`, `Document.getAnimations`/`timeline`; finish, cancel and remove events are dispatched in a task after the promise | the ticket |
| tests | — | `WebAnimationTests` (Core.Tests: a script animation samples like the same CSS animation, finish notice, pausing and seeking a CSS animation from getAnimations, composite add, replacement and commitStyles, reverse/finish/cancel/playback rate, computed timing), `AnimationFrameTests` (the API end to end in a page: promises, events, commitStyles, `CSSAnimation.pause()`), reference page `animations/web-animations.html`; WPT `web-animations/` vendored | the ticket |
| — | — | not in #1429: scroll-driven animations, `GroupEffect`/`SequenceEffect`, view transitions (out of scope); pseudo-element targets; non-animatable properties in script keyframes (only the engine's animatable properties animate); `accumulate` on transform lists concatenates as `add` does; composite add on shadows, filters and other list values replaces; a CSS animation's keyframe easings read back as `linear`; `document.timeline.currentTime` runs on the timeline's clock and advances within a task | |

### 9.111 Persistent HTTP cache on disk (#1431)

The HTTP cache survives restarts: `FileHttpCache` keeps cacheable responses in a folder the host names, by the same rules as
`MemoryHttpCache`, and the cache is partitioned by top-level site and frame site, as in Chrome, so a site cannot probe what
another site loaded. The persistent cookie store (section 9.76) is the pattern: folder named by the host, atomic writes off
the request path, damaged files ignored, one engine per folder by a lock file, the network program takes the folder.

| Where | Was | Now | Why |
|---|---|---|---|
| 4.1 Net.Abstractions | `HttpRequest` without a partition; `IHttpCache` with four calls | `HttpRequest.TopLevelSite` and `HttpRequest.FrameSite` (sites as `PublicSuffixes.Site` writes them, null: no partition; the transports ignore them); `IHttpCache.Clear(string? site = null)`: all entries, or those whose URL is of the site or that were stored for a top-level document of the site, over http and https alike | partitioning and clearing are the cache's, not the host's |
| 9.7 Net.Cache | `MemoryHttpCache` only, keyed by URL | the RFC 9111 rules moved to an internal `CacheRules` that both caches apply (storable statuses and directives, freshness lifetime and age, `Vary`, the headers a 304 replaces); the key is `"<top-level site> <frame site> <URL without fragment>"` (the URL alone without a partition). New `FileHttpCache(folder, maxBytes = 256 MB, clock?) : IHttpCache, IDisposable`: one file per body under `bodies/` (a random name) and `index.json` (`{"version": 1, "entries": [{key, url, topLevelSite, frameSite, status, statusText, headers, vary, lifetime, initialAge, responseTime, file, length, sha256}]}`, most recently used first, so the least-recently-used order goes on across restarts). `Store` only updates the in-memory index and hands the body to a writer of its own (a channel, one task): the body is served from memory until it is on disk (`bodies/<name>.tmp`, flushed, renamed); the index is written 2 s after a change (a store, a 304, a removal; a lookup only moves the entry to the front in memory, so browsing from the cache writes nothing, and the order goes into the next write) and on `Dispose`, through `index.json.tmp` and a rename, and names only bodies already on disk. A 304 changes the entry's headers and freshness in place, the body file stays. On open, entries whose body is missing or of another length are dropped, body files the index does not name are deleted, and the cache is evicted down to its limit; on lookup a body whose length or SHA-256 differs from the index is dropped, never served. An index that cannot be read is moved to `index.json.damaged-<UTC time>` with a warning on standard error, and the cache starts empty. `cache.lock`, opened unshared while the cache lives, guards the folder: a second cache throws `IOException`; `FileHttpCache.OpenOrInMemory(folder, maxBytes)` falls back to a `MemoryHttpCache` with a warning instead. Not encrypted | a second start loads sites from disk |
| 4.7 Core | requests carried no partition | the resource loader sets `TopLevelSite` (this hop's URL for a top-level navigation, else the site for cookies) and `FrameSite` (the requesting document's origin, `"null"` for an opaque one; this hop's URL for a navigation) on every http hop. Under site isolation a cross-site iframe runs as a frame page in a renderer of its own, which alone would take its own site for the top-level one: the process manager passes the top-level page's URL in the frame page's `CreatePage(..., TopLevelUrl)` (also for frames in frames), the engine keeps its site as `Page.EmbedderTopLevelSite`, and the frame page's loaders take it as `TopLevelSite` of all its requests. New host message `ClearHttpCache(PageId, string? Url = null)`: the engine clears `EngineServices.HttpCache` (all, or the site of `Url`) | the partition key of the ticket |
| 9.34 Ipc, Network | the network program's cache is in memory | `ManagedWebEngine.Network --cache <folder> [--cache-size <bytes>]` opens a `FileHttpCache` there (disposed when the program ends); a folder in use falls back to memory with a warning. `NetworkProcess.Start(..., cacheFolder, cacheMaxBytes)` passes them, also to a network program it starts again; `RendererProcessOptions.CacheFolder` and `CacheMaxBytes` hand them over like `CookieFolder`. The wire carries the two sites of a request and a new `CacheClear` message (a nullable site) | the out-of-process engine shares the disk cache across its renderers |
| Host.Core, web views | — | `WebViewCore.ClearHttpCache(string? url = null)`, forwarded by the Avalonia, WPF and WinForms `WebView`s: sends `ClearHttpCache` for the view's page (the cache is the engine's, so every page of the engine is affected) | hosts can clear it |
| Host.Demo, Headless | `MemoryHttpCache` | `DemoEngine.CacheFolder` (`ManagedWebEngine/Cache` in the local app-data folder): in process one `FileHttpCache` per process, shared by its engines and disposed when the process ends; out of process the network process's `--cache`. The demo's menu "⋮" has "Cache leeren" (clears all). `HeadlessEngine.Start(..., httpCache)` takes a cache the caller owns, `StartOutOfProcess(..., cacheFolder)` a folder; their default stays in memory | the demo uses it, the tools choose |
| — | — | not done (out of scope): the Cache API's storage (`CacheStore`), back/forward cache, preloading; pack files (one file per body is enough for 256 MB); encryption | ticket |
| RealSites | — | `--cache <folder>`: each site's engine gets a `FileHttpCache` there (kept across sites and runs, as in the demo); the worker closes it before "done" and reports the GET requests that went to the network and those the cache answered fresh (`networkRequests`, `cacheHits` in `results.json`, a sentence in `summary.md`). `RunTests` runs a local page twice on one folder: the second run sends two requests fewer. Measured in the agent container (2 cores, 2026-12-17), five sites of `tests/real-sites.txt` twice in a row: first run 543 requests to the network, 0 from the cache; second run 296 to the network, 248 from the cache (wordpress-news 147 → 2, microsoft-learn 25 → 3, heise 98 → 39, github 57 → 36; wikipedia 216 → 216, it timed out in both runs) | acceptance criterion: fewer requests on a second start |
| tests | — | `FileHttpCacheContract` runs the whole cache contract on disk, the contract gained the partition (a response cached under site A is not served to site B, nor to another frame site) and `Clear` (one site, all) for all three implementations (memory, disk, over IPC); `FileHttpCacheTests` (Contracts.Tests): served from disk after a restart; `no-store` never reaches the disk; a 304 updates the entry on disk; the size limit evicts the least recently used, also after a restart; a damaged index is moved aside; a changed or missing body is dropped; a second cache on the folder falls back to memory; the partition survives a restart. `SiteIsolationTests` (Host.Headless.Tests): a cross-site iframe in its own renderer caches its style sheet under the embedding page's site, so the same frame in another page of that site loads it from the network process's cache and the frame's site as a top-level page does not | acceptance criteria |

### 9.112 Script-inserted scripts and style sheets, DOM traversal, DOMParser (#1432)

TinyMCE 6 (tests/data/tinymce) needs them to start: it adds its theme, model, icons and plugins as script elements and its
skin as a link, parses with `DOMParser` and `document.implementation`, walks with `TreeWalker` and `NodeIterator`, and binds
methods that are bound already.

| Where | Was | Now | Why |
|---|---|---|---|
| 4.1 DOM (`Element.ScriptStarted`, `Document.ScriptInserted`) | Core ran only the scripts it collected after the document's parse (row 3.3 of #1171 above) | the "already started" flag of a script element (set for parsed scripts, prepared ones, scripts of markup a script parsed and of `DOMParser`/`createHTMLDocument` documents; a clone keeps it) and a callback after an element was inserted into the document tree | HTML "prepare the script element" |
| 4.8 Core (`BrowsingContext.RunInsertedScripts`) | a script element a script inserted never ran | an external one is fetched (CSP as not parser-inserted) and runs when it arrives, then `load` fires at it, `error` when it did not load or was refused; an inline one runs as a task of its own right after the inserting script (a browser runs it during the insertion); import maps and data blocks never run; an inline script without text starts once it gets its text (`textContent`, `appendChild`). Inserted before the document's load, the script delays it (`load` and `LoadState.Complete` wait for it, and for the scripts it inserts in turn). Not yet: `async = false` ordering (all run as they arrive), a `src` set after the insertion | loaders (TinyMCE, script loaders of sites) insert their scripts and wait for `load` |
| 4.8 Core (`BrowsingContext.LoadInsertedStyleSheetAsync`) | a style sheet link a script inserted never loaded | it loads when it is inserted or its `href` changes, applies after the parsed sheets (in the order they arrive) and fires `load` at the link, `error` when it did not load; inserted before the document's load, it delays it. Not yet: a removed link's sheet stays applied, a parsed link whose `href` a script changes keeps its old sheet next to the new one, an inserted `<style>` | TinyMCE waits for its skin's `load` |
| 3.3 Script (`TraversalBindings`) | no `NodeFilter`, `TreeWalker`, `NodeIterator` | the DOM standard's interfaces and `document.createTreeWalker`/`createNodeIterator`, in JavaScript on the node bindings. Not yet: a NodeIterator's reference node does not follow removals | TinyMCE, DOMPurify |
| 3.3 Script (`DOMParser`, `document.implementation`) | — | `parseFromString` for text/html (XML types are a TypeError: no XML parser) and `createHTMLDocument(title)`, both through `IScriptHost.ParseHtmlUnsafe`; `hasFeature()` true | TinyMCE's parser and undo manager |
| 3.3 Script (`BoundFunctionBind`) | Jint 4.6.2 throws a TypeError without a message when a bound function is bound again | the realm's `Function.prototype.bind` binds a bound function's target with its this value and arguments plus the new ones (same calls and constructs) and names the result "bound " + the name | TinyMCE binds its walker's bound methods |

### 9.113 Script.IL: keyed collections, binary data and BigInt (#1413)

| Where | What it has |
|---|---|
| value representation, `Operations.cs` | A BigInt is a boxed `System.Numerics.BigInteger` (literals from the parser's value, `typeof` "bigint", ToBoolean, ToString, ToObject and the `BigInt.prototype` lookup of primitives). The operators take ToNumeric: `+ - * / % ** & \| ^ << >>`, unary `-` and `~`, `++`/`--` (`Compiler.BigInt.cs`) on two BigInts give a BigInt; a BigInt mixed with a Number is the TypeError "Cannot mix BigInt and other types, use explicit conversions", `>>>` a TypeError, `/` and `%` by `0n` and a negative exponent a RangeError, a result above 2^30 bits the RangeError "Maximum BigInt size exceeded". Comparisons and `==` compare a BigInt with a Number exactly (no rounding) and with a string through StringToBigInt; ToNumber of a BigInt is a TypeError, `Number(big)` rounds to nearest, ties to even. JSON.stringify of a BigInt is a TypeError. |
| BigInt (`BigIntBuiltins.cs`) | `BigInt()` (not a constructor; a non-integral Number is a RangeError, a bad string a SyntaxError), `asIntN`, `asUintN`, `toString(radix)`, `toLocaleString`, `valueOf`. |
| Map, Set (`Collections/MapSetBuiltins.cs`, `OrderedTable.cs`) | Insertion order by SameValueZero (-0 stored as +0). A deleted entry leaves a hole, so a running iterator or `forEach` sees entries added after it started and skips deleted ones; when holes pile up the table is compacted and the live iterators' indices move with it (they are tracked weakly). Constructors from iterables (closing the iterator on an error), the Map and Set iterators, `Map.groupBy`, the ES2025 Set methods (`union`, `intersection`, `difference`, `symmetricDifference`, `isSubsetOf`, `isSupersetOf`, `isDisjointFrom` over a set-like's `size`, `has` and `keys`), `Symbol.species` getters. |
| WeakMap, WeakSet, WeakRef, FinalizationRegistry (`Collections/WeakBuiltins.cs`) | Weak tables on `ConditionalWeakTable`, so an entry goes with its key; keys are objects and symbols not in the `Symbol.for` registry. WeakRef keeps its target alive until the job ends (`_keptAlive`, cleared after every outermost script or callback). FinalizationRegistry: a watcher object per target lives as long as the target (the weak table's value); its finalizer, on the GC's finalizer thread, only queues the dead cells; after the next outermost script or callback the realm hands the cleanup to the host as a task (`IScriptHost.SetTimer` with delay 0), which calls the cleanup callback once per cell still registered. The callback never runs on the GC thread. `unregister` by token. |
| ArrayBuffer (`Binary/ArrayBufferBuiltins.cs`) | Fixed-length and resizable (`maxByteLength`, `resize`, `resizable`), `slice` with the species constructor, `transfer` and `transferToFixedLength` (the old buffer is detached), `detached`, `isView`. At most 0x7FFFFFC7 bytes (the largest .NET array), above that a RangeError. Immutable ArrayBuffers (a later proposal) are not there. |
| typed arrays (`Binary/TypedArrayBuiltins.cs`, `BinaryObjects.cs`) | %TypedArray% with `from`/`of` and every prototype member of ES2025, the eleven element types plus Float16Array (`Half`) and `Math.f16round`; elements read and written little-endian with `BinaryPrimitives` in the buffer's byte array; the integer-indexed exotic behaviour (numeric keys never reach the prototype, invalid indices are absent, writes convert first). Length-tracking views of resizable buffers; a view whose buffer is detached or shrank below it is out of bounds (length 0, the methods throw the TypeError). |
| DataView (`Binary/DataViewBuiltins.cs`) | All get/set methods including `getFloat16`/`setFloat16` and the BigInt ones, length-tracking views; `byteLength` and `byteOffset` of a detached or out-of-bounds view are 0, as the current spec and test262 have it. |

Off the own engine's skip list: `Map`, `Set`, `set-methods`, `WeakMap`, `WeakSet`, `WeakRef`, `FinalizationRegistry`,
`ArrayBuffer`, `resizable-arraybuffer`, `arraybuffer-transfer`, `TypedArray`, `DataView`, `Float16Array`, `BigInt`
(SharedArrayBuffer and Atomics stay). test262 (`--engine il`, baseline-il.txt): **24618 of 27223** passed (90.4 %, was 12664 of
17641), 20353 skipped by feature, 5.1 min on 2 cores. The built-ins folders of the ticket (passed of run): ArrayBuffer 158 of 180,
BigInt 70 of 70, DataView 477 of 492, FinalizationRegistry 40 of 40, Map 155 of 155, Set 324 of 362, TypedArray 1260 of 1282,
TypedArrayConstructors 499 of 523, WeakMap 96 of 96, WeakRef 22 of 22, WeakSet 80 of 80: together 3181 of 3302 (96.3 %). Of the failures,
46 use immutable ArrayBuffers (`transferToImmutable`, `sliceToImmutable`, a proposal), 41 generator functions (the Set
methods' set-likes), 17 Proxy or Reflect, 11 regular expression literals, 4 a second realm (`$262.createRealm`), and 2 others
(a sort comparator that detaches the buffer on every call, a test that needs a missing global). Unit tests: `CollectionsBinaryBigIntTests` (Map
iteration while mutating, WeakMap entries collected after a GC, the FinalizationRegistry callback through the host's task
queue, typed array views over a resized buffer, BigInt arithmetic and comparisons with Numbers). Jint is unchanged.

### 9.114 Undo and redo in editing hosts and text fields (#1422)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.8 Core (`Editing/UndoStack`) | no undo | one history per document (its editing hosts) and one per text control, at most 1000 steps. A step of an editing host is a transaction of the DOM changes of one edit, recorded from the document's `IDomMutationListener` while the edit runs (the inspector's listener still hears them), with the selection before and after; undo replays it backwards, redo forwards, on the same nodes. A text control's step is its value and selection before and after. Typing merges into the open step until a word ends (a non-space after a space), the caret moved, another kind of edit came or a pause of more than a second; consecutive Backspace or Delete merge alike; an IME composition is one step; paste, Enter, cut and every execCommand command are steps of their own; a new edit drops the redo steps | the ticket; Chrome's undo stack |
| 4.8 Core (`Page.Undo.cs`, `FieldKey`, `EditingKey`) | — | Ctrl+Z undoes, Ctrl+Y and Ctrl+Shift+Z redo in the focused text control or editing host; a cancelable `beforeinput` (`historyUndo`/`historyRedo`, no data, no target ranges) at the step's host or control first, a canceled one changes nothing; then `input` | Input Events 2 |
| 4.8 Core (`ExecCommand`, `QueryCommand`) | — | `undo` and `redo` run on the focused text control's history if the document's focus is in one, else on the document's; true when a step ran; `queryCommandEnabled` is true while there is a step | the ticket |
| Script changes | — | a value a script sets in a text control makes its history stale: the next undo or redo that meets it clears the control's history; script changes of the DOM keep the document's history, and a step skips the changes a script made impossible (a node moved elsewhere); a step whose host left the document clears the history | as Chrome |
| Context menu | — | unchanged: the hosts' menus list no Undo or Redo | the ticket: only if the menu lists them |
| Web host client (`wwwroot/app.js`) | Ctrl+Z and Ctrl+Y also ran the hidden textarea's own history, whose `input` sent earlier typed text to the page again | the keydown of Ctrl+Z/Ctrl+Y (Ctrl+Shift+Z) still goes to the page, the textarea's default is prevented, and an `input` of the textarea's own `historyUndo`/`historyRedo` sends no text | the page's history is the only one |
| tests | — | `UndoRedoTests` (Core.Tests), `ClientScreenshotTests.Ctrl_z_and_ctrl_y_undo_and_redo_in_the_page_not_in_the_hidden_textarea` (Host.Web.Tests, Playwright's Chromium) | the ticket |

### 9.115 WebAuthn in cross-origin iframes allowed by Permissions Policy (#1426)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.8 Core (`ScriptRunner.WebAuthn`) | a cross-origin frame got NotAllowedError | the Permissions Policy of 9.107 decides alone: a cross-origin frame without `allow="publickey-credentials-create"`/`"publickey-credentials-get"` still gets NotAllowedError before the host is asked. A document not same-origin with all its ancestors (WebAuthn 5.1.3/5.1.4 sameOriginWithAncestors false) gets `"crossOrigin":true,"topOrigin":"<top-level origin>"` in its clientDataJSON (in this order after origin); in one process the ancestors' documents are compared, a remote frame's page always counts as cross-origin with the top-level origin from `CreatePage.TopLevelUrl` (`Page.EmbedderTopOrigin`). `create` there needs the frame's own transient user activation (a click or key press of the last 5 s into the frame or a frame inside it, or into a same-origin ancestor; `Page.ConsumeActivation(context)`), consumed for the whole page, else NotAllowedError, as in Chrome: a click in the embedding page outside the frame does not count, and without an activation of its own the frame takes none of the page's. `get` needs none. `window.open`'s popup check keeps the page-wide activation. The RP ID is still checked against the frame's own origin | the ticket; WebAuthn L3 and Chrome |
| 9.x Process boundary (`RendererProcessManager.FramePageMessage`) | a frame renderer's `WebAuthnRequested` was answered NotAllowedError | it goes to the host as the top-level page's request under a negative request id of the manager's own; the host's `WebAuthnAnswered` goes back to the frame's renderer with the frame's id, a `WebAuthnCancelled` of the frame is passed on, and the host hears the cancel when the frame page ends or crashes. The manager refuses (NotAllowedError) a request whose origin is not of the frame's site or whose RP ID is neither the origin's host nor a suffix of it that is no public suffix and no IP address (the engine's own rule, `RendererProcessManager.RpIdOf`). A conditional get of a frame (passkey autofill) is not forwarded; it waits until it is aborted | the ticket: "forward the WebAuthn request to the top page and the answer back" |
| 3.3 Script.Jint (`JintRealm.CallListener`) | the promise jobs a listener the engine called queued (an `await` it resolved) waited for the realm's next script or callback | they run right after the listener (the microtask checkpoint after a callback with an empty stack); a click into an iframe that resolves a promise resumes its awaits at once. A listener called inside a running script (`dispatchEvent`) keeps the old order: listener, the rest of the script, then the microtasks | the click that gives the frame its activation |
| Hosts | — | unchanged: the authenticator gets the frame's origin and RP ID (the Windows dialog names the frame's RP) | the ticket |
| tests | — | Core.Tests `WebAuthnTests` (https://top.example.org embeds https://login.example.com: with allow NotAllowedError for create without a click, SecurityError for the top's RP ID, register after a click and sign in with the software authenticator, exact clientDataJSON with crossOrigin and topOrigin, RP ID hash and signature; a click in the embedding page outside the frame gives create NotAllowedError; without allow NotAllowedError for both and no host request); Core.Tests `EventTests` (microtasks after each listener of a click, and after the script of a `dispatchEvent`); Host.Headless.Tests `SiteIsolationTests` (the same with the frame in its own renderer: the host is asked as the top-level page's, for the frame's origin and RP ID; the process manager's RP ID check refuses public suffixes and other sites) | acceptance criteria |
| — | — | not in #1426: storage access for iframes; the manual check with webauthn.io embedded in a local page on Windows is a person's | the ticket |

### 9.116 Clipboard: ClipboardEvent, DataTransfer, HTML copy, sanitized HTML paste and navigator.clipboard (#1423)

| Where | Was | Now | Why |
|---|---|---|---|
| 5 Messages | `CopyToClipboard(Page, Text)`, `PasteText(Page, Text)` | `CopyToClipboard` + `Html`, `PasteText` + `Html` and `Files` (`ClipboardFile`), `RemoteFrameText` passes them on; `ClipboardReadRequested` (engine → host) and `ClipboardReadAnswered` (host → engine); registered in `IpcSerializer` | the ticket; pattern of `AuthenticationRequested`/`AuthenticationAnswered` (#1299) |
| 4.1 DOM (`DataTransfer`, `DataTransferItem`, `DataTransferMode`, `ClipboardEvent`) | — | the drag data store of HTML 6.11: string items (one per type) and file items (`SelectedFile`), modes read/write, read-only and protected; `getData`/`setData` take "text" as text/plain and "url" as text/uri-list (the first URL); shared with drag and drop later | the ticket |
| 4.8 Core (`Page.Clipboard.cs`) | Ctrl+C/X published the selected text | Ctrl+C and Ctrl+X fire a cancelable, trusted `copy`/`cut` (bubbles, composed) with a read/write `clipboardData` at the focused text field or editing host, else the element where the selection starts, else the body; not canceled: the selection's text and HTML (its cloned contents inside clones of its inline formatting ancestors) go to the host and a cut deletes the selection (`deleteByCut`); canceled: the listeners' text/plain and text/html go instead (nothing when they set nothing) and a cut deletes nothing. `PasteText` fires `paste` with a read-only `clipboardData` holding text, HTML and files; not canceled: a text field takes the text, an editing host the sanitized HTML as insertHTML inserts it (beforeinput `insertFromPaste`), a plaintext-only host or a paste without HTML the text. After its dispatch the data is protected | Clipboard API 5; Chrome |
| 4.8 Core (`Editing/PasteSanitizer`) | — | pasted HTML loses script, style, link, meta, base, title, head, noscript, template, iframe, frame, frameset, object, embed, applet and portal elements, comments, `on*` and `srcdoc` attributes and URL attributes with a `javascript:` or `vbscript:` URL (ASCII whitespace and controls ignored); formatting stays | Chrome's paste sanitization (decided in the ticket) |
| 4.8 Core (`ScriptRunner.Clipboard`) | — | `navigator.clipboard` needs transient user activation (not used up) and a top-level document or a same-origin frame; a cross-origin frame (also one in a renderer of its own) gets NotAllowedError; reading asks the host each time | the ticket; Permissions Policy for clipboard-read/-write comes with the passkeys round 2 epic |
| 3.3 Script (`IScriptHost.ClipboardDenied`, `ClipboardWrite`, `ClipboardRead`, `ScriptClipboardData`) | — | defaults: no clipboard (NotAllowedError) | other script hosts keep compiling |
| 3.3 Script (`NetworkBindings` DataTransfer, `EventBinding` ClipboardEvent, `ClipboardBindings`) | `DataTransfer` held files only (#1273) | `DataTransfer` (`getData`, `setData`, `clearData`, `types`, `files`, `items`, `dropEffect`, `effectAllowed`), `DataTransferItemList` (`length`, indexed, `add`, `remove`, `clear`), `DataTransferItem` (`kind`, `type`, `getAsString`, `getAsFile`) over the engine's data transfer; `ClipboardEvent` with `clipboardData`, `oncopy`/`oncut`/`onpaste`; in a secure context `navigator.clipboard` (`Clipboard`: `readText`, `read`, `writeText`, `write` of text/plain and text/html, one item) and `ClipboardItem` (`types`, `getType`, `supports`) | the ticket |
| Host core (`WebViewCore`, `ClipboardHtml`) | `CopyRequested` with the text, `Paste(text)` | `WebViewClipboardEventArgs.Html`, `Paste(WebViewClipboardContent)`, `ClipboardReader` (set by the wrappers), `ClipboardReadRequested` (`WebViewClipboardReadEventArgs`: `Origin`, `Allow`, deferral; without a handler or reader the page is refused); `ClipboardHtml.ToCfHtml`/`FromCfHtml` | the host owns the clipboard and the person's consent |
| Avalonia, WPF, WinForms web views | text only | copy writes text and HTML (Windows: CF_HTML "HTML Format"; Avalonia on Linux: text/html); paste and `ClipboardReader` read text, HTML and an image (as PNG) | the ticket |
| Host.Demo (`ClipboardDialog`) | — | "<Site> möchte die Zwischenablage lesen" with Zulassen and Blockieren, every time | the ticket |
| — | — | not done (out of scope): drag and drop, custom clipboard formats (`web ` prefix); writing images with `navigator.clipboard.write` (NotAllowedError, type not supported) | ticket |

### 9.117 Drag and drop: DragEvent, the drag state machine and drops from the operating system (#1424)

| Where | Was | Now | Why |
|---|---|---|---|
| 5 Messages | — | `ExternalDrag(Page, Action, X, Y, Allowed, Modifiers, Text, Paths)` (host → engine; `ExternalDragAction` Enter, Over, Leave, Drop; the files' local paths as `ChosenFile`; while the drag moves the page sees their names and types only, on Drop the engine reads them as a file input's, through `BrowsingContext.ReadChosenFileAsync`; `IpcEngineConnection` grants a sandboxed renderer exactly the dropped files, as for `FilesChosen`) and `DropEffectChanged(Page, Effect)` (engine → host, `DragEffects` flags None, Copy, Move, Link); registered in `IpcSerializer` | the ticket: OS file drops, read as file inputs read; no file bytes in a message, no reading on the UI thread |
| 4.1 DOM (`DragEvent`, `DataTransfer`, `Draggable`) | `DataTransfer` of the clipboard | `DragEvent : MouseEvent` with `DataTransfer`; `DataTransfer.DropEffect`, `EffectAllowed` (changes only in read/write mode), `SetDragImage(element, x, y)`; `Draggable.Of` (draggable="true"/"false", else img and a[href]) | HTML 6.11 |
| 4.8 Core (`Page.Drag.cs`) | — | a left press (no modifier, mousedown not canceled) on a draggable element or inside the selection, then 4 device px of movement, fires `dragstart` (read/write; a link's URL as text/uri-list and text/plain, an image's URL, the selection's text and HTML); canceled: no drag. Running: `pointercancel` at the source, then per move `drag` (canceled: the drag is canceled), `dragenter`/`dragleave` on a change of target, `dragover` (dropEffect from effectAllowed; uninitialized: move for a selection of an editing host, link for a link, else copy); only a canceled dragover, or a text field or editing host for text, accepts the drop, with an effect effectAllowed permits. Below the threshold the moves reach the page as usual. Release: `drop` (read-only) or `dragleave`, then `dragend` (protected) with the effect. A drop not canceled inserts text into a text field (`insertFromDrop`) or an editing host at the drop point, a moved selection of an editing host is deleted first (`deleteByDrag`). No mouseup or click after a drag; a press inside the selection without a drag puts the caret there on release. Cursor: copy, alias (link), default (move), no-drop. The drag image: the page's picture of the source's (or setDragImage's) box, translucent, under the pointer, for elements of the top-level document | the ticket |
| 3.3 Script (`EventBinding` DragEvent, `NetworkBindings` DataTransfer, `HtmlElementBinding`) | `dropEffect`/`effectAllowed` kept in script, `setDragImage` did nothing | `DragEvent` with `dataTransfer`, the drag event handlers (`ondragstart` …); `dropEffect`, `effectAllowed` and `setDragImage` on the engine's data store; `HTMLElement.draggable` | the ticket |
| Host core (`WebViewCore`) | — | `DragFromSystem(action, x, y, paths, allowed, text, modifiers)` passes the fully qualified paths of files (folders left out), reads nothing, and returns `DropEffect`, the engine's last answer (None again on Enter and Leave) | the wrappers' OS drag events are synchronous |
| Avalonia, WPF, WinForms web views; web host | — | the page surface accepts drops (Avalonia `DragDrop`, WPF `AllowDrop`/`DragEnter`/`DragOver`/`DragLeave`/`Drop`, WinForms `AllowDrop`/`OnDragEnter`/`OnDragOver`/`OnDragLeave`/`OnDragDrop`; Copy, Move and Link of the source pass) and give back the last answered effect; the web host (`app.js`) sends one entry without a path per file while the drag moves; on the drop the server answers `drop-upload` with an `/upload/<token>` address, the client uploads the files there as multipart over HTTP (as the file picker's uploads, up to 2 GB), and the server writes them to the tab's upload folder and passes them by path; a failed upload (`drop-failed`) ends the drag with a leave; the demo's `DragAndDropSample.html` (upload by drop, sortable list, moving text), linked from the start page | the ticket |
| — | — | not done: dragging out of the page to other applications and between pages (out of scope); drags into frames of another renderer (no target there); the drag image of a selection and of elements in frames; Esc does not cancel a drag; as in Chrome, drags from the operating system are no user activation | ticket / later |

### 9.118 Print preview: page images and the document's page count for hosts (#1456)

| Where | Was | Now | Why |
|---|---|---|---|
| 5 Messages | `PrintToPdf` printed; `PrintFinished.PageCount` counted the written pages only; `PrintBand.PageIndex` among the written pages | `PrintToPdf.PreviewPages` (init, null: print): the 1-based document pages to paint ("2-4"; empty: all) among those `PageRanges` selects, as `PrintBand`s at `RasterScale` (1 when 0); a selection without pages is no error. `PrintFinished.TotalPages` (init): the document's pages in this print layout, for every print. `PrintBand.PageNumber`, `PageWidth`, `PageHeight` (init): the page's number in the document and its size in CSS px. `EndPrintPreview(Page)` (host to engine) ends the preview session; registered in `IpcSerializer` | a host's preview dialog needs the page count and the pages' images; the PDF and the printer have them from the same code |
| 4.8 Core (`Page.Print.cs`) | beforeprint and afterprint around every print | the first preview request of a document fires beforeprint and opens its session (`Page._previewDocument`); its next requests and printing during the session fire neither event; `EndPrintPreview` fires afterprint (only while the session's document is still shown). `matchMedia('print')` matches through the session. Preview and raster print share `Print` and `RasterBands`: page N of the preview at scale s is page N of the raster print at s, pixel for pixel | Chrome fires the events once per preview, not per page image |
| 4.8 Core | — | no layout is held across preview requests: each request lays the document out for its options, paginates and paints only the pages asked for, and the screen layout comes back after it, as for printing. Measured (Core.Tests, Release, a document of 400 paragraphs, one page per request): 170 to 400 ms per request, mostly the print layout. Holding the print layout would keep the document's style in print media between requests, which the screen frames in between share, and need its own invalidation when scripts change the document; a later ticket can add it if the preview dialog needs faster option changes | the open point of the ticket, decided by the developer |
| 9.x Process boundary | — | unchanged: `RendererProcessManager` forwards the preview request and `EndPrintPreview` like every message; a crashed page answers a preview with `PrintFinished` and its error, and drops `EndPrintPreview` | — |
| Host core (`WebViewCore`) | — | `RenderPrintPreviewAsync(PdfPrintOptions?, scale, pages)` → `PrintPreview(TotalPages, Pages)` with `PrintPreviewPage(Number, WidthMm, HeightMm, PixelWidth, PixelHeight, Pixels)` (BGRA8 premultiplied); `EndPrintPreview()` | the ticket |
| tests | — | Core.Tests `PrintTests` (preview page N pixel-equal to raster print page N at the same scale; paper, orientation, margins, scale, backgrounds and page ranges change the pages and the total; beforeprint once per session, afterprint at its end, printing in the session fires neither); Host.Core.Tests `PrintTests` (the request's pages and scale, bands assembled into pages equal to the raster print's, the total, `EndPrintPreview`, a crash); Host.Headless.Tests `OutOfProcessTests` (the preview through the renderer equals the raster print's page); Contracts.Tests `MessageSerializabilityTests` | acceptance criteria |
| — | — | not in #1456: the preview dialog in Avalonia, printer choice, copies, duplex, colour | the ticket |

### 9.119 CSSOM core: document.styleSheets, cssRules, insertRule/deleteRule, the rule classes; document.domain (#1452)

| Where | Was | Now | Why |
|---|---|---|---|
| Design | constructed sheets kept only their text | **Mutable rule model, the text parsed again.** The DOM keeps a mutable rule model per sheet (`CssStyleSheet` with `CssRuleModel`s: prelude, declaration text, child rules), split from the text at the top level without validation; a change through CSSOM (insertRule, deleteRule, selectorText, style, media, disabled, replaceSync) bumps the sheet's `Version` and marks its scope dirty (`Document.MarkDocumentStyleSheetsDirty` for the document tree, `ShadowRoot.MarkStyleSheetsDirty` for a shadow tree and the adopters). Before the next style update Core collects the document's sheets again in tree order and parses each changed sheet's serialized text (cached per version); the style engine's own `StyleSheet` records stay immutable. Invalidation: the whole scope restyles, as for a new sheet | one parser for the cascade, no second model in the style engine; CSS-in-JS inserts many rules between two frames and pays one parse per sheet and frame |
| 4.1 DOM (`CssStyleSheet.cs`, `Element.CssSheet`, `Document`) | `ConstructedStyleSheet` | `CssStyleSheet` (constructed or of a style/link element, `OwnerNode`, `Href`, `OriginClean`, `Disabled`, `Rules`, `InsertRule`/`DeleteRule` with CSSOM's IndexSizeError, SyntaxError and HierarchyRequestError, `OfStyleElement`: a new sheet when the element's text changes); a style element inserted, removed or changed in the document tree marks the document's sheets dirty | CSSOM 6.1, 6.4 |
| 4.8 Core (`BrowsingContext`) | the document's sheets fixed after the load (script-inserted links appended at the end) | the loaded sheets per style and link element (`ElementSheets`); `CollectDocumentSheets` in tree order, so a script-inserted style element applies too and a removed one stops applying; a link's CSSOM sheet once loaded, not origin-clean when its response is opaque (cross-origin without CORS at any hop; the response's tainting decides, not the `crossorigin` attribute, which a script may change while the request runs); the sheet's `href` is the request URL before redirects (a cross-origin redirect's target stays hidden, as in Chrome), its rules resolve against the response URL; the sheet is set only while the link's href is still the text it had when the load started; a style element a script inserts or changes loads its `@import` targets and applies them once they arrive; a removed style element and one whose text changes lose their sheet with its CSSOM changes; a changed `media` attribute of a style or link element collects the sheets again; a constructed sheet's media applies as a media rule around its rules; a style element whose text changes after a CSSOM change gets its new text applied | the ticket: changes apply at once |
| 3.3 Script (`CssomBinding.cs`, `IScriptHost.IsValidSelector`, `IScriptHost.SetDocumentDomain`) | `CSSStyleSheet` with `replace`/`replaceSync` | `StyleSheet`, `CSSStyleSheet` (`cssRules`/`rules`, `insertRule`, `deleteRule`, `addRule`, `removeRule`, `ownerNode`, `href`, `title`, `media`, `disabled`; `cssRules` and the changes throw SecurityError on a sheet that is not origin-clean), `StyleSheetList` (`document.styleSheets`, `shadowRoot.styleSheets`), `style.sheet`, `link.sheet`, live `CSSRuleList`, `MediaList`, `CSSRule` and `CSSGroupingRule`, `CSSConditionRule`, `CSSStyleRule` (`selectorText`, `style` as the element style's `CSSStyleDeclaration` over the rule's declarations), `CSSMediaRule`, `CSSSupportsRule`, `CSSContainerRule`, `CSSLayerBlockRule`, `CSSLayerStatementRule`, `CSSImportRule`, `CSSFontFaceRule`, `CSSKeyframesRule`/`CSSKeyframeRule`, `CSSPageRule`, `CSSNamespaceRule`; `document.domain`: the host; the setter throws SecurityError unless the value is the host or a suffix of it that is no public suffix, and otherwise changes nothing (Chrome's origin-keyed agent clusters) | the ticket |
| Conformance | WPT reftests 4572 (baseline) | 4581 of 11209 (`baseline.txt`); against a run of origin/main on the same machine (4596): `filter-effects/background-image-blur-repaint` newly passes; 16 `css-values/urls/referrer-policy/*` tests and `selectors/invalidation/lang-pseudo-class-in-has-multiple-document-elements` no longer pass: their scripts insert a style element, which main ignored, and their reference `css/reference/ref-filled-green-100px-square.xht` renders without its square (its style's CDATA wrapper is not applied), so test and reference matched only while the inserted style did nothing; the rest are 5 s timeouts that differ between runs. Acid2 unchanged (7272 differing pixels, as on main) | the ticket: report the numbers; no baseline gets worse |
| — | — | not done: a link that was print-only when it was parsed or inserted does not load when its media changes, `CSSImportRule.styleSheet` (null), nested style rules inside a style rule are kept in its text (`CSSStyleRule.style` keeps them) but not shown as `cssRules`, `@import` rules inserted by script are not fetched, CSSOM changes of a link's sheet in a shadow tree do not apply yet, and of two links of the same URL in shadow trees only the first gets a `sheet` (the load is shared per document and URL), selectors the engine's selector parser does not know (`::-webkit-scrollbar`, `::first-line`, `:fullscreen`, …) make insertRule throw a SyntaxError and selectorText ignore them where Chrome accepts them, the cssText of at-rules other than style and grouping rules is the text as written (whitespace collapsed) | later |

### 9.120 Printing: @page margin boxes, headers and footers (#1455)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.2 Css contract (`StyleSheets.cs`, `StyleEngine.cs`) | `PageRule` without margin boxes; `PageStyle` with size and margins | `PageRule.MarginBoxes` (init, `PageMarginRule(PageMarginBoxName, DeclarationBlock)`), the enum `PageMarginBoxName` of the 16 boxes; `PageStyle.MarginBoxes` (init, `PageMarginBox(Name, ComputedStyle)`): the generated boxes of the page, cascaded over the applying @page rules as their margins are, computed with the root element's style as parent; a box whose content is none or normal is not generated | CSS Paged Media 3, §4.2 |
| Css.AngleSharp (`PageRules`) | margin boxes dropped | the nested blocks of an @page block are read as margin box rules; an unknown name drops that box only; `GetPageStyle` gives each box the user agent's `text-align` and `vertical-align` of §5.3 (table 1) unless a rule sets them, so they do not inherit from the root | the ticket |
| 4.4 Paint contract | `IPaintBackend.CreatePdf(output)` | `CreatePdf(output, title)` (default: without title); Paint.Skia writes it into the PDF's metadata | the PDF's title |
| 4.8 Core (`Page.PrintMargins.cs`, `RenderingPipeline.PaintPrintedPage`) | only the content was painted | each printed page's display list ends with its margin items in page coordinates: the margin boxes (one line each, `counter(page)`/`counter(pages)` in decimal, roman and alpha, other counters 0; font, colour, `text-align` and `vertical-align` (`start`/`end` by `direction`); the boxes of an edge share it in thirds with its middle box, else in halves, a single one takes all of it; their overflow is visible, so long text runs past its box and is not cut) and, with `HeadersAndFooters`, Chrome's headers and footers (8pt sans-serif black: date left and title centred at the top, URL left and "page/pages" right at the bottom, centred in the margin; a title or URL too long for its room ends with "…"). A header or footer needs a margin of twice its font size (about 5.6 mm) and gives way on an edge where the page has a margin box. The PDF and the raster bands of the system print dialog paint the same lists | the ticket |
| 5 Messages | — | `PrintToPdf.HeadersAndFooters` and `PrintToPdf.HeaderDate` (init; the host formats the date) | the ticket |
| 4.2 Css contract (`CounterFormat`) | `BoxTreeBuilder.FormatCounter` in Layout | `CounterFormat.Format(value, ListStyleType)`, used by the layout's counters and markers and by the margin boxes | one place for both |
| Host core | — | `PdfPrintOptions.HeadersAndFooters`, `SystemPrintOptions.HeadersAndFooters` (off by default; the Windows and portal printers pass it on); `WebViewCore` sends today's date as short date ("d") in the host's current culture, from its internal `Clock` | the ticket |
| Demo | — | the check entry "Kopf- und Fußzeilen" in the menu "⋮" (off at start): every print and print to PDF of the window asks for headers and footers while it is checked | testers can switch them on |
| tests | — | Css.AngleSharp.Tests `PrintStyleTests` (margin boxes, cascade, unknown box, `content: none`); Core.Tests `PrintTests` (the new reference page `tests/reference-pages/print/margin-boxes.html` with `margin-boxes.print-page-1.png` and `-2.png`, counters, headers and footers on, off, with small margins and beside a margin box, raster bands equal to the printed pages, PDF title); Host.Core.Tests `PrintTests` (the date in the host's culture) | the ticket |
| — | — | not in #1455: print preview and its page images, printer options; margin boxes are one line each (no wrapping, no `width`/`height`, no backgrounds or borders of the boxes), the size of the boxes of an edge does not follow their content (§5.3.2) | the ticket |

### 9.121 Smooth wheel scrolling: animated wheel clicks, precise touchpad pixels (#1459)

| Where | Was | Now | Why |
|---|---|---|---|
| 5 Messages | `WheelInput(…, TimestampMs)`, `RemoteFrameWheel(…, TimestampMs)` | a last `bool Smooth = false` on both (the process manager passes it on to a frame in another renderer) | the host knows whether a delta is a wheel click; existing senders (WPF, WinForms, CDP, MCP, web host) stay instant |
| 4.8 Core | every non-snapping user scroll was instant | `BrowsingContext.UserScrollBy(container, delta, smooth)`: a smooth wheel animates from the target of a running animation (so quick clicks extend it and never jump back) to that target plus the delta, clamped, with `ScrollAnimations.StartWheel`: an ease-out of `WheelDuration` (130 ms) from where the scroller is. A scroller at its end in that direction still returns false, so scroll chaining, nested scrollers and `preventDefault` on `wheel` work as before; a snap container keeps its snap animation; an instant scroll (a touchpad delta, keys, the host's scrollbar) stops the animation | the ticket: wheel clicks animated as in Chrome |
| Avalonia (`PageSurface`, `WebView`) | every wheel delta went as `Line` | deltas go as `Pixel` (device px, 40 DIPs per Avalonia delta unit, the engine's line step at zoom 100%), so the DOM `WheelEvent` has deltaMode 0 and CSS px as in Chrome. A whole delta (a wheel click) is `Smooth` unless `WebView.IsSmoothWheelScrollingEnabled` is false (default true); a fractional one (XInput2 smooth scroll of a touchpad, a precise wheel on Windows) applies at once. Avalonia 12.1.3 has no touchpad flag: on X11 its `XI2Manager` turns scroll valuator motion into `(old − new) / increment` (one increment per wheel click, fractions from a touchpad) and drops emulated buttons 4 to 7; without XInput2, `X11Window` makes ±1 per button 4 to 7; the pointer is the mouse for both | the ticket |
| tests | — | Core: the wheel ease-out on a fake clock and a second click extending it; two smooth clicks end at 80 px without going back, a precise delta moves at once, a canceled `wheel` does not animate. Avalonia (headless): clicks as smooth pixels, fractions as precise pixels, the option off | the ticket |
| — | — | not in #1459: kinetic scrolling after the touchpad is let go, frame timing by VSync, native Wayland; a touchpad step that is exactly one increment animates like a click | out of scope, or Avalonia gives no way to tell |

### 9.122 Input latency: key, wheel and pointer to the drawn frame (#1460)

| Where | Was | Now | Why |
|---|---|---|---|
| 5.1 | inputs carried only `TimestampMs` (the host's, used for double clicks), `TextInput` nothing | `PointerInput`, `WheelInput`, `KeyInput` and `TextInput` get `long Sequence { get; init; }` (0: not numbered); `WebViewCore` numbers every input it sends, per page. New host message `FramePresented(Page, FrameId, InputSequence, float HostMs)`: the host drew a frame with new input, HostMs from the arrival of the first frame with that input at the host (before the UI thread's queue) to its drawing; sent once per such drawing, never for frames without new input | the latency from an input to the frame that shows it, split into engine and host, measured (CEO point 2: smooth scrolling and typing with measured latencies) |
| 5.2 | `FrameReady` had no time | `FrameReady` gets `InputSequence` (the last numbered input the engine processed), `InputReceivedUs` (the arrival at the engine of the oldest input this frame is the first to show, 0 if none) and `ReadyUs`, microseconds on the engine process's Stopwatch clock. `PerformanceMetricsReported` gets `InputLatency[] InputLatencies { get; init; }`: `InputLatency(InputKind Kind, LatencyStats Engine, LatencyStats Host)`, `InputKind { Key, Wheel, Pointer }` (Key also for committed text), `LatencyStats(int Count, float P50Ms, float P95Ms, float MaxMs)` of the last 200 samples per kind and part, only kinds with samples | the metrics carry both parts, so F12, CDP and any host read them with one request; the engine keeps them, the host only reports its part back |
| 4.8 Core (`PagePerformance`, `Engine`, `Page`) | — | the arrival is taken in `Engine.Enqueue`, before the engine thread's queue; per kind the oldest input no frame showed yet; the frame takes one engine sample per kind it shows; a rendering update that finds nothing to show (also while the last frame is not acknowledged) drops the waiting inputs, so input that changes nothing has no sample; `FramePresented` adds one host sample per kind of the frames up to its sequence (a frame the host skipped is shown by the drawn one); at most 64 frames wait for it | the overhead is measured (see below): well under 1 % |
| Host core (`WebViewCore`), Avalonia (`PageSurface`) | — | the arrival of a frame is taken in the core's read loop, before the UI thread's queue, and handed to the core of the frame's page (`HandleAsync(message, arrived)`, so a popup's frame is measured by the popup's core); a frame with lower id than the waiting one (a restarted renderer) drops the waiting one. `WebViewCore.FramePresented()` (internal): the wrapper calls it after drawing the page; Avalonia's `PageSurface.Render` raises `FrameRendered` after drawing the bitmap (the drawing is recorded there; the compositor presents it on its own thread right after) | the end of the host part as close to the screen as the wrapper sees it; it covers both copies of the frame (WebViewCore's and the wrapper's) |
| 6 DevTools | — | `PerformanceModel.InputLatencies`; the Avalonia Performance tab shows "Input latency: keys / wheel / pointer" as "engine p50 / p95 / max ms · host p50 / p95 / max ms" | visible in F12 of the demo |
| Benchmarks | — | `InputLatencyBenchmarks` (headless engine, 1280 × 900): "typing" types into a textarea of a medium page (key down, text, key up), "wheel" scrolls a long page by 100 px; the benchmark plays the host (copies each frame as WebViewCore does, acks it, sends `FramePresented`); `tests/run-benchmarks.sh` puts its "Input latency" lines into `summary.md` | repeatable numbers in the container |
| Benchmarks | — | `InputLatencyBenchmarks` with `Measured` false sends the same inputs unnumbered (no latency, no `FramePresented`); `InputLatencyRecordingBenchmarks` measures `PagePerformance`'s bookkeeping alone (Core gives the benchmarks its internals) | the overhead criterion (under 1 %) measured, not only estimated |

Overhead (same run, agent container): the bookkeeping of one numbered input (the arrival's timestamp, `Input`, the frame's `FrameInputs` with its timestamp, `Presented`) takes 103 ns, the latency part of one metrics answer with full windows 7.0 µs (the F12 tab asks once a second): against a step of 15 to 19 ms that is about 0.0007 % per input. End to end, measured against unmeasured (numbered inputs and one `FramePresented` per drawn frame with input against none): typing 18.39 ms and 18.88 ms per input, wheel 16.08 ms and 14.74 ms; the BenchmarkDotNet error of these short runs is 14 to 35 ms, so the difference is noise, not the measurement.

First numbers (headless, agent container, `tests/run-benchmarks.sh artifacts/benchmarks --filter '*InputLatency*'`, last 200 of 800 steps, p50 / p95 / max): typing (Key) engine 17.8 / 27.3 / 34.7 ms, host 0.50 / 0.70 / 1.48 ms; wheel engine 12.9 / 20.1 / 27.1 ms, host 0.47 / 0.67 / 1.56 ms. The host part here is the frame copy only (no window); under X11 in the demo it adds the wrapper's copy and the drawing. Target values follow from these numbers (CEO).

Not in #1460: the WPF, WinForms and raw Skia wrappers do not call `FramePresented` yet (their metrics show the engine part only), nor do the headless, web and CDP hosts (they send unnumbered input, which is not measured); a frame composited by the process manager from several renderers (site isolation) carries no input fields; the optimisations (one of the two frame copies, frames on VSync) are follow-ups.

### 9.123 Script limits: a catchable RangeError for deep recursion, a stack-sized call depth, the memory a script holds (#1450)

| Where | Was | Now | Why |
|---|---|---|---|
| 3.3 Script (`ScriptLimits` defaults) | `MaxRecursionDepth` 256, `MaxMemoryBytes` 256 MB allocated per evaluation | `MaxRecursionDepth` null by default: the thread's stack bounds the depth and deep recursion is a `RangeError` "Maximum call stack size exceeded" the page catches, the script goes on; set explicitly it stays a hard limit in Script.Jint (`ScriptErrorKind.Limit`, test262 runner 2000) and a catchable RangeError in Script.IL. `MaxMemoryBytes` still 256 MB, but of memory held, not allocated | Microsoft's sign-in (`getStackSize` recurses on purpose until the error) and Google's identifier page (bot-checks.md, 17.12.2026, follow-ups 5 and 6) |
| Script.Jint (`ScriptStackLimit`, `JintRealm`) | `LimitRecursion(256)`: Jint's `RecursionDepthOverflowException` ended the whole script, uncatchable | Jint's stack guard on call expressions (`Constraints.MaxExecutionStackCount = 0`: never continue on another thread's stack, throw a RangeError as soon as `RuntimeHelpers.TryEnsureSufficientExecutionStack` fails) and an own constraint before every statement, which throws the realm's RangeError as a `JavaScriptException` while 1 MB of the stack is still free (at most an eighth of the thread's stack; measured against the thread's stack bounds from the operating system, `StackBounds` of Wasm.Compiler linked as source; where they are unknown, the runtime's check of about 128 KB decides), so host work a statement starts near the limit (layout, serialisation) still has stack; Jint turns it into a throw completion, so `try`/`catch` sees it. Getters (also arrow getters), `valueOf`, proxy traps and constructors end in the RangeError too. No Jint patch. Limit: Jint's own recursion over data (`JSON.stringify` of an array nested a million deep) has no stack check and still overflows the stack, as before | the ticket; Jint 4.6.2's recursion limit cannot be caught, its stack guard can |
| Script.Jint (`ScriptMemoryLimit`) | Jint's `LimitMemory`: `GC.GetAllocatedBytesForCurrentThread()` minus its value at the constraint's reset (every evaluation and host call into script), so every byte allocated, garbage included, counted against the 256 MB | an own constraint in its place that estimates the memory held: how much the managed heap grew since the reset (`GC.GetTotalMemory(false)`, which counts large blocks at once), at most what the script's thread allocated itself. Before every statement, as Jint did, the cheap check: the last estimate plus the thread's allocations since (one statement may allocate a large block); only when that exceeds the budget the heap is read, and over the budget a full collection confirms it (at most once per eighth of the budget allocated), then `MemoryLimitExceededException`, the same console error as before. Not the heap figure of the last collection as Script.IL (9.102): a background collection's figure may predate large blocks allocated while the script ran and wiped them from the estimate (an endless allocation of 16 MB blocks ran to twice its 64 MB budget); Script.IL's rule has the same weakness. Error bounds: another thread's heap growth counts up to the script's own allocations (too much); garbage from before the reset that is collected while the script runs hides as much (too little) | Google's identifier page churns more than 256 MB in one evaluation while holding far less; an endless allocation still stops, also in large blocks |
| 4.8 Core (`EngineThread`) | the default thread stack (1.5 MB on Linux, 1 MB on Windows) | 16 MB for the engine thread and every dedicated worker's thread (`EngineThread.StackSize`): about 15,000 calls of a simple function before the RangeError (Jint about 1 KB a frame), as in Chrome; the stack is reserved, not committed | a browser-like depth without a stack overflow of the process |
| 3.3 Script (`MediaBindings`) | no `Image` | the named constructor `new Image(width, height)`: an `img` element with the width and height given, `Image.prototype` is `HTMLImageElement.prototype` (as `new Audio`) | Microsoft's sign-in page preloads its background with it ("Image is not defined" once its script ran past `getStackSize`) |
| 3.3 Script (`document.domain`) | — | not done here: the getter (the origin's host, "" for an opaque origin) was added in #1450 first and is now #1452's (9.119, with Chrome's setter checks); #1450 found it as the cause of Microsoft's generic error view | Microsoft's sign-in writes its test cookie for `document.domain.split(".")` inside a `try` whose `catch` switches the page to its generic error view ("Something went wrong …") |
| tests | — | `ScriptExecutionTests.Deep_recursion_on_the_engine_thread_is_a_range_error_the_page_catches_at_a_browser_like_depth` (Core, the real engine thread); `ScriptEngineContract.New_image_makes_an_img_element_with_width_and_height`; `ScriptEngineContract.Deep_recursion_is_a_range_error_the_script_catches_and_goes_on` (on a thread with the engine thread's 16 MB: depth at least 10,000, a recursive arrow getter caught too); `JintMemoryLimitTests` (runs alone): an endless array stops at 64 MB held, an endless allocation of 16 MB blocks stops within a few blocks of the 64 MB budget, ten times a 16 MB budget in short-lived objects does not stop | the acceptance criteria |

### 9.124 The network and GPU processes in the Linux sandbox (#1464)

| Section | Was | Now | Why |
|---|---|---|---|
| 5.3 | the network and GPU programs started with a plain `Process.Start`, with the user's rights | on Linux (x86-64, arm64) `NetworkProcess.Start` and `GpuProcess` start their program like a renderer (9.38): the host chooses the level with the renderer's logic (`RendererProcessOptions.LinuxSandbox`, passed on by `IpcEngineConnection.Start` and `RendererProcessManager`; a directly started `NetworkProcess` or `GpuProcess` takes a new `SandboxOptions` parameter, default on with Warn), runs the launcher's probe with the process's profile, and starts it through the launcher in its namespaces, or without them under its Landlock ruleset only (`--no-namespaces --landlock`), or with the filter only where the kernel has no Landlock. The program gets `--sandbox full\|filter` and installs its own filter (`SeccompFilter.Install(SandboxProfile.Network\|Gpu)`, no_new_privs, TSYNC): the GPU program as its first step, before it loads a driver; the network program right after it made its Unix domain sockets (new public `NetworkSockets.Open`: its endpoint listening and its one connection to the host's file socket, passed to `NetworkServer.ServeAsync` as `sockets`, which serves on them and disposes them; the network program keeps its references, as the dependency rules want), as its filter allows it no new Unix domain socket and no listen. Both get the host's environment without `DBUS_SESSION_BUS_ADDRESS`, `DISPLAY`, `XAUTHORITY`, `WAYLAND_DISPLAY` and `SSH_AUTH_SOCK` (the launcher passes on exactly the program's environment) | point 3 of the CEO: TLS and HTTP, and the native GPU drivers, wgpu and ANGLE, are attack surface too |
| 5.3 | — | fallback as the renderer's: `Warn` writes one warning per process kind on standard error ("the network process's namespace sandbox is not available …; it runs with the seccomp filter only", the same for the GPU process and for Landlock) and runs it at the lower level; `Refuse` throws `IOException`: the network process then does not start (and so the engine connection or `RendererProcessManager` does not either), the GPU process does not start and the renderers get no GPU (their adapter request fails) | acceptance criterion |
| — | — | `SandboxProfile` (`Sandbox.Linux`): Renderer, Network, Gpu. `NamespaceLauncher.AddRenderer` and `IsAvailable` take it (default Renderer, probes are kept per profile); the launcher takes `--profile network\|gpu`. Network: user, PID, mount and IPC namespaces but the host's network namespace; the mount view adds the folder of the resolver's configuration where `/etc/resolv.conf` links out of `/etc` (systemd-resolved's `/run/systemd/resolve`). GPU: all five namespaces (no network); the view adds `/sys` read-only (libdrm and Mesa find the GPUs and their PCI ids there), `/dev/dri` and NVIDIA's `/dev/nvidia*` read-write, and the Vulkan driver manifests named in `VK_ICD_FILENAMES`, `VK_DRIVER_FILES` or `VK_ADD_DRIVER_FILES` with the library each names as a path (`ICD.library_path`) and the Vulkan loaders (`libvulkan.so*`) in the folders of `LD_LIBRARY_PATH` (how `tests/webgpu-probe.sh` makes Chromium's SwiftShader visible), as single files (a link as itself and as its target; bound read-only one by one in the mount view), not their folders | each process only the rights it needs |
| — | a Landlock ruleset only allowed reading | `Landlock.RestrictThread` takes writable folders (read, make and write files, folders and sockets, rename, remove, truncate; no devices, no links, no execute) and devices (read, write and, from ABI 5, ioctl). The renderer still writes nowhere; the network process writes its session folder (its endpoint), its cookie and its cache folder (created by the host before the start, so they are in its view); the GPU process its session folder. Both read the system folders, their program and runtime, /proc, the four devices and the font cache, as the renderer, plus their profile's folders above | the endpoint socket, the cookie file and the disk cache are written by these processes |
| 4.8 | the network process read file: URLs below the folders granted to it itself | on Linux the host keeps the grants (`NetworkProcess` holds a `FileGrants` of its own, filled by `GrantAsync`) and listens on a file socket of its own (`files.sock` in the network process's session folder, passed as `--files`). The network program connects there once, before its filter; for each file: request of a renderer it sends `OpenFile` over that connection (new `NetworkMessageKind` 29: the control secret, the renderer's token, the path), one request at a time; the host checks secret and grant (the real path below a granted folder, or the granted file itself), opens the file read-only, without blocking (a FIFO cannot hold the answer) and without following a link at its end, and hands over only a regular file (`DescriptorPassing.OpenForReading`, statx: a folder's descriptor would let the network process walk up the host's file system with `openat("..")` past its mount view where no Landlock holds); it answers with the descriptor (SCM_RIGHTS, `DescriptorPassing`), or with none and the value 1 (granted, but missing, unreadable or no regular file: "cannot be read") or 0 (not granted). The network process waits at most 30 s for an answer (its side of the socket not blocking meanwhile); after a missed answer it does not use the connection again. The file's time comes from the descriptor. On Windows the network process still reads the granted files itself. The grants are still sent to the network process (unused on Linux) | decided in the ticket's thread: the network process sees no user files, no restart per grant, connections and cookies stay |
| 8 | — | `SeccompFilterTests` runs both profiles' programs through the BPF interpreter (which now knows `and`): the network filter allows connect, bind, accept4, IPv4, IPv6 and routing netlink sockets, denies Unix domain sockets, other netlink protocols, AF_PACKET, AF_ALG, listen, socketpair, execve, ptrace, mount, kill, a process clone and DRM ioctls; the GPU filter allows Unix stream sockets, bind, listen, accept4 and the ioctls of DRM, dma-buf, sync files and NVIDIA, denies Unix datagram sockets, IPv4 and IPv6 sockets, connect, execve, TIOCSTI and a loop device's ioctl; every allowed call of every profile has a reason and its numbers. `NetworkProcessTests` and `GpuProcessTests` check that the started program (or its child in the namespaces) runs with `Seccomp: 2` and no_new_privs; `FileGrantsTests` checks the host's file socket: a granted file comes back opened with its time, a folder below the grant and a missing file "cannot be read", a file outside the grant, another renderer's token and a wrong secret get nothing; `Refusing_the_fallback_starts_the_network_process_only_in_its_namespaces` and `…_GPU_process_…` check `Refuse` (in the agent container: the start fails and names the process; the GPU broker then answers with no GPU), and `SandboxTests.Refusing_the_fallback_runs_only_fully_sandboxed_renderers` passes a network process that falls back, so it still sees the renderer's refusal; `SandboxTests.Landlock_lets_the_network_and_gpu_profiles_write_only_their_writable_folders` starts a shell through the launcher as the network or GPU process is started without namespaces: it cannot list or write `$HOME` but writes its writable folder, and with the GPU profile reads the SwiftShader driver and loader the environment names; `GpuProcessTests.Killing_the_GPU_process_…` skips only where this process itself finds no WebGPU adapter, so a sandboxed GPU process that loses the machine's adapter fails it | acceptance criteria |

What each profile allows besides the renderer's list (9.38; `SeccompFilter.NetworkAllowed`, `SeccompFilter.GpuAllowed`):

| Profile | Allowed call | Why |
|---|---|---|
| Network | `socket` | only AF_INET and AF_INET6 (HTTP, WebSocket and DNS connections) and AF_NETLINK with NETLINK_ROUTE (the C library's address checks); no Unix domain socket |
| Network | `connect` | connecting to web servers and the DNS resolver (only Internet sockets can be created) |
| Network | `bind` | the netlink socket of the address checks (a filter cannot read the address family of bind): a TCP socket cannot serve, as listen is denied, but a UDP socket bound to a port of the host can answer datagrams |
| Network | `accept`, `accept4` | the renderers' connections on the endpoint that listens before the filter |
| Network | `mkdir` | the folders of the cookie jar and the disk cache (x86-64 only) |
| Network | `rename` | replacing the cookie file and cache entries (x86-64 only) |
| Network | `rmdir` | removing cache folders (x86-64 only) |
| Network | `mkdirat` | the folders of the cookie jar and the disk cache |
| Network | `renameat`, `renameat2` | replacing the cookie file and cache entries |
| Network | `unlink`, `unlinkat` | removing cache entries and folders and the endpoint's old socket file (`unlink` x86-64 only) |
| Network | `fsync`, `fdatasync` | flushing the cookie file and cache entries |
| Network | `sendmmsg`, `recvmmsg` | the C library's resolver sends its A and AAAA queries in one call; receiving several datagrams of its UDP sockets |
| Network | `open`, `openat`, `write` | also for writing (the renderer's are read-only since #1463, 9.38): the cookie file and the cache entries; Landlock limits where |
| Network | `flock` | every operation: the cookie jar and the disk cache lock their files exclusively |
| Network | `sendto` | also to an address: the Internet sockets it creates (DNS over UDP) |
| GPU | `socket` | only AF_UNIX with SOCK_STREAM: the renderers' endpoint (no datagram socket, which could send to /dev/log or the journal without connect) |
| GPU | `bind`, `listen` | the renderers' endpoint |
| GPU | `accept`, `accept4` | the renderers' connections |
| GPU | `unlink`, `unlinkat` | the endpoint's old socket file, replaced before bind (`unlink` x86-64 only) |
| GPU | `ioctl` | besides the runtime's five requests, every request of the types DRM (`'d'`, with the drivers' own commands), dma-buf (`'b'`), sync files (`'>'`) and NVIDIA (`'F'`): the GPU drivers on their device files |

Neither process may start a program (execve, execveat, fork, a clone without CLONE_THREAD), trace or signal other processes, mount or enter namespaces; the GPU process creates no network socket and no Unix datagram socket and connects nowhere; the network process creates no Unix domain socket (so it reaches neither the session's D-Bus, X11, the ssh agent nor abstract sockets, also in the host's network namespace) and listens on nothing new.

Not in #1464: Windows (the network and GPU processes there run as before). Not tried here: a hardware GPU driver in the full sandbox (the agent container has no user namespaces and no GPU; it runs both processes with the filter and Landlock). Where a driver does not run in the sandbox, the finding and the options go to the PR; the sandbox is not switched off for it.

### 9.125 System print dialog with the preview's options (#1484)

| Where | Was | Now | Why |
|---|---|---|---|
| Host core (`SystemPrintOptions`) | `OwnerWindow`, `Title`, `PrintBackground`, `HeadersAndFooters` | also `PaperSize` (A4), `Orientation` (portrait), `Margins` (null: the page's @page margins, else 1 cm), `Scale` (1), `PageRanges` (empty: all), as in `PdfPrintOptions`. Paper, orientation and pages preset the dialog; what the person chooses there wins. Margins, scale, backgrounds and headers and footers go into the printed pages as set | CEO decision 21.12.2026: first the own preview, then the system dialog for printer, copies, duplex and colour (also in Flatpak and Snap) |
| Linux (`PortalPrinter`) | PreparePrint with empty settings and page setup; of the answer only the page setup's Width, Height, Orientation and the token | PreparePrint gets settings (`orientation`, `paper-format` as PWG name `iso_a4`, `na_letter` or `custom_mwe_<w>x<h>mm`, `paper-width`, `paper-height` in mm, `print-pages` `all` or `ranges`, `page-ranges` counted from 0 as the portal documents them, an open end up to page 9999; pages past 9999 are refused with `InvalidOperationException` in both dialogs) and a page setup (`Name`, `DisplayName`, `Width`, `Height`, `Orientation`, the margins when set). The answer: the page setup's paper and orientation, else the settings' `paper-width`, `paper-height` and `orientation`, else the preview's. The scale is not preset: it is in the PDF, and the print system would apply it a second time. Pages, copies, duplex and colour stay in the token's settings, applied by the print system; the PDF holds every page | the ticket |
| Windows (`WindowsPrinter`, `WindowsPrintJob`) | `hDevMode` freed unread; no preset | `PrintDlgEx` with `PD_RETURNDEFAULT` first gives the default printer's DEVMODE and DEVNAMES (none: `NotAvailable`); `WindowsDevMode.Preset` sets its dmOrientation and dmPaperSize (`DMPAPER_A4`/`DMPAPER_LETTER`, else 0 with dmPaperLength and dmPaperWidth in 0.1 mm), and both handles and the page ranges (`PD_PAGENUMS`, at most 32) preset the dialog, which takes a DEVMODE only with its printer's name. The returned DEVMODE is read (`WindowsDevMode.Read`, `WriteCopies` on the `DEVMODEW` structure, testable without Windows): copies the driver makes (dmCopies above 1) are not printed again by the app; duplex with copies the app would make hands them to the driver (dmCopies, dmCollate, `ResetDC`), so no copy starts on the back of another; black and white (dmColor monochrome) sends the pages in grey (BT.601 luma) | the ticket |
| tests | — | Host.Core.Tests `SystemPrintTests`: `PortalPrinter.PrintAsync` against a fake session bus (`FakePortalBus`: a Unix socket of its own, the SASL handshake, the bus's methods, PreparePrint and Print answered with their Response signal): the preset settings and page setup as read from the wire, the dialog's paper and orientation in the PDF request with the preview's margins and scale, Print with the token, and a cancelled dialog that prints nothing; the portal's preset settings and page setup, its answer (page setup wins, settings as fallback, the preview's margins and scale stay, page ranges left to the print system), the DEVMODE preset, read and copies written, page ranges, the copies, duplex and colour of the DEVMODE mapped to the job, the grey page | acceptance criteria |
| — | — | unchanged: without a portal or printer `NotAvailable`. Not in #1484: the preview dialog, an own printer list (CUPS) | the ticket |

### 9.126 document.createEvent and initEvent; the URL parts of a and area (#1517)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.1 DOM (`Events.cs`) | an `Event`'s type, bubbles and cancelable fixed at construction | `Event.Initialized` (init, true for every constructed event) and `Event.InitEvent(type, bubbles, cancelable)` (DOM 2.2 "initialize": nothing while dispatched; else sets the initialized flag, clears the propagation and canceled flags, isTrusted and the target, sets type, bubbles and cancelable); `DispatchEvent` throws InvalidStateError for an uninitialized event | DOM standard; Knockout's `triggerEvent` on Microsoft's sign-in |
| 3.3 Script (`DocumentBinding.cs`, `EventBinding.cs`) | — | `document.createEvent(name)`: an uninitialized event (type "") of the interface of the legacy name, ASCII case-insensitive: `Event`, `Events`, `HTMLEvents`, `SVGEvents` → Event; `CustomEvent`; `UIEvent(s)`; `MouseEvent(s)`; `KeyboardEvent`; `FocusEvent`; `CompositionEvent`; `DragEvent`; `HashChangeEvent`; `BeforeUnloadEvent` (windows); any other name throws NotSupportedError. `Event.prototype.initEvent(type, bubbles = false, cancelable = false)`; `dispatchEvent` of an uninitialized event throws InvalidStateError | the ticket |
| 3.3 Script (`HtmlElementBinding.cs`) | `a.href` and `area.href` only | HTMLHyperlinkElementUtils on `HTMLAnchorElement` and `HTMLAreaElement`: `origin` (a blob: URL's inner origin), `protocol`, `username`, `password`, `host`, `hostname`, `port`, `pathname`, `search`, `hash` with setters, and `toString()` (the href). The url is the href attribute parsed as the `href` getter does (against the document's URL); without one, or one that does not parse, the parts are empty (`protocol` ":") and the setters change nothing. A setter changes its part, parses the result and writes its serialization to the href attribute; a protocol setter does not switch between special and non-special schemes, username, password and port do nothing without a host or on file:, host, hostname and pathname nothing on a URL without an authority (mailto:, javascript:) | Microsoft's sign-in computes its `postMessage` target origin from `a.protocol` and `a.host` |
| tests | — | Contracts.Tests `ScriptEngineContract` (createEvent names, NotSupportedError, uninitialized dispatch, initEvent before, during and after a dispatch; the URL parts of a and area read and written, mailto:) | acceptance criteria |
| — | — | not in #1517: `initCustomEvent`, `initUIEvent`, `initMouseEvent`, `initKeyboardEvent`; createEvent of MessageEvent, StorageEvent, TouchEvent, TextEvent, DeviceMotionEvent and DeviceOrientationEvent (NotSupportedError); the url is parsed against the document's URL, not its base URL (`<base>`), as the `href` getter is | the ticket |

### 9.127 The page's image cache under a limit; a renderer out of memory (#1466)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.8 Core (`ImageCache`, `Page`, `BrowsingContext`) | the decoded images loaded by URL and the vector rasters stayed until the next top-level navigation | one byte limit (`ImageCache.DefaultLimitBytes`, 128 MiB per page) over the pixels of the decoded images loaded by URL and of the vector rasters, least recently drawn first out; an image keeps its encoded data and is decoded again (`EngineServices.Images`) when it is drawn or read after that; the display list holds the whole document, so only what the paint backend asks for (`GetImage`, only for what reaches the frame) counts as drawn and is spared for that frame, decoded or rasterised again there if the limit had dropped it; `RasterizeVectorImages` starts each frame and trims to the limit; a vector drawn at a new size drops its rasters at the other sizes. Canvas bitmaps and inline SVG are not counted | long-lived pages (SPAs, galleries, zooming) no longer grow without a bound; 128 MiB hold about 16 full-HD or 128 one-megapixel images, the order of Chromium's budget for decoded software images |
| Paint (`SkiaPaintBackend`) | the Skia copy of every image drawn once stayed while the same `IPaintResources` was passed in | an image keeps its Skia copy only while each render draws it; the others are let go at the end of the render and copied again when drawn again | the cache's dropped pixels are not kept alive in the backend |
| 5.2 | `PageCrashReason` Exited or Unresponsive | `PageCrashReason.OutOfMemory` (last value of the byte enum, the others keep their numbers) | the host names the reason |
| 5.3 Ipc, renderer | — | the renderer program ends with exit code 251 (`IpcEngineServer.OutOfMemoryExitCode`) when an `OutOfMemoryException` goes unhandled (`IpcEngineServer.EndOnOutOfMemory`) or the engine thread caught one in a task, a rendering update, a navigation or a script evaluation of the host (`EngineServices.OutOfMemory`, `IpcEngineServer.ExitOutOfMemory`); `IpcEngineConnection.IsOutOfMemory` is set for that exit code and the manager sends `PageCrashed` OutOfMemory ("The renderer process ran out of memory and ended."); the Linux launcher passes the code on | the memory limit (job object, RLIMIT_DATA) ends the renderer through a failed allocation |
| — | — | test hook: a renderer started with `--test-hooks` allocates on a thread of its own until its memory limit ends it on the internal control message `ExhaustMemoryForTest` (the manager's internal `ExhaustMemoryForTestAsync`) | acceptance criterion in Host.Headless.Tests |
| Hosts | — | `WebViewCore.CrashHeading` "This page ran out of memory" for OutOfMemory (every wrapper and the raw Skia host show it), and the Testbrowser's crash page the same | the crash page names the reason |

Not in #1466: an `OutOfMemoryException` inside an async task of the engine (for example an image decoded on the thread pool) stays in its task; it ends the renderer only when the memory runs out on the engine thread itself or nothing handles it. The encoded data of the images stays until the next top-level navigation. Font caches.

### 9.128 The object element: its data as an image, a nested document or its fallback content (#1483)

| Where | Was | Now | Why |
|---|---|---|---|
| 4.5.1 Layout (`IFrameLookup`) | one member, `TryGetFrame(Element, out FrameContent)`: the laid-out nested document of an iframe | second member `bool HasFrame(Element element)`, a default method over `TryGetFrame`; Core's `Page` answers it from its registered contexts, so it is true as soon as a nested context exists, also before its document is laid out | an object showing a document becomes a replaced element (300×150 by default, as an iframe) from the moment its context exists; only then does its content box exist, which gives the nested document its viewport (`Page.LayOut`). Waiting for `TryGetFrame` would keep the object at its fallback content forever |
| 4.5.1 Layout (`BoxTreeBuilder`) | an object was laid out by its display like any element | an object whose data loaded as an image (found through `IImageLookup` under the element) is a replaced box showing it; one with a nested context (`HasFrame`) a replaced box with that context's frame (none while it is not laid out); otherwise its children render, its fallback content | HTML §4.8.6; Acid2's eyes |
| 4.8 Core (`BrowsingContext`) | iframes were the only containers of nested contexts | `LoadObjectAsync` loads an object's `data` when the document loads (CSP `object-src`, before and after redirects); the type is the response's Content-Type, else the `type` attribute: `image/*` decodes into the page's image cache under the element, HTML, XHTML, XML and text become a nested context (`AddChild`, shared with iframes; the context navigates to `data`, `srcdoc` does not apply; the iframe rules for nested contexts hold: depth limit, CSP `frame-src`, self-embedding, mixed content, site isolation, inherited sandbox); anything else, an error status or a failed load leaves the fallback content | the same path as iframes and images, no new loader |

Not in #1483: an object a script inserts later, or whose `data` a script changes, does not load (it keeps showing its fallback content); every object of the document loads, also one inside another object's fallback content that is not shown; an object showing a document loads its `data` twice (once to choose the type, once as the nested context's navigation).

### 9.129 The media process: the media backend outside the renderer (#1486)

| Where | Was | Now | Why |
|---|---|---|---|
| Media | — | unchanged: `IMediaBackend` and its players cross the process boundary as they are (no new member) | the ticket: the contract stays |
| 6 | the renderer program had no media backend (9.53) | new program `ManagedWebEngine.MediaProcess` (not packable; → Ipc, Media.Abstractions, Media.GStreamer, Media.MediaFoundation): `--endpoint <name> [--allow <sid>]`, prints `listening`, ends when its standard input closes; its composition root builds `MediaFoundationBackend` on Windows, `GStreamerMediaBackend.TryCreate()` elsewhere (null: every type is "" and every player fails with SourceNotSupported). Ipc references Media.Abstractions | the CEO's decision of 21.12.2026: renderer processes can become the default while their sandbox stays narrow; the base of the later WebRTC process |
| Ipc | — | `MediaWire` (length-prefixed binary messages: kind, id, payload, as the network process's), `MediaServer` (the media process's side: players and track buffers per connection by the renderer's ids), `MediaClient` (the renderer's `IMediaBackend` as proxies), `MediaProcess` (the host's keeper; it and `GpuProcess` are now both a `HelperProcess`, the former body of `GpuProcess`, parametrised with the name: endpoint prefix and errors; `HelperProcess.Confine` lets `GpuProcess` start through its Linux sandbox of #1464 (9.124), the media process starts without one, which this ticket leaves out). The media server answers `ReadReply`, `FrameDone`, `Segment` and `Cancel` on its read loop and runs every call into the backend in order on a worker per connection: GStreamer's `Load` reads the first bytes inside the call (the engine's byte source has no length before its first read), so a `Load` on the read loop would wait for itself. Any other exception of a call on the worker (a COM error of Media Foundation, for example on a negative rate) ends the connection like a broken one, so the renderer's players report the media process's error and no synchronous call waits for an answer forever. An append's or remove's cancellation is made when its message arrives, so an early `Cancel` is not lost. While a larger segment is asked for, no frame goes into the old one. The byte source stays in the renderer: the media process asks with `Read` (offset, at most 1 MiB), the renderer's byte source answers (`ReadReply` with the length). Frames: a shared memory segment per player that the renderer creates on the media process's `NeedSegment` (memfd passed with SCM_RIGHTS on Linux, taken only when sealed against shrinking and growing, as the renderer creates it, so a renderer cannot crash the media process with SIGBUS; a path is refused there; on Windows a file in the session folder, which the unsandboxed media process opens only as `media-…` directly in a `managedwebengine-…` folder of the temporary folder and without links, so a compromised renderer cannot make it write frames into another file of the user; the GPU process's `Segment` of #1222 still opens any path the renderer names, a follow-up); `Frame` says a frame is in it, `FrameDone` frees it; meanwhile only the newest frame waits, and the player's events wait behind it, so `SeekCompleted` never overtakes the frame of the new position. Every event and frame carries the player's properties (state, duration, position, size, buffered), which the proxy answers from; rate, volume and mute are kept locally. `AddTrack`, `SetDuration`, `EndOfStream`, append and remove are round trips (append and remove return the track's buffered ranges; a cancelled append sends `Cancel`). `PresentSurface` is passed on as the handle value and size (no backend calls it yet; a protected surface across processes is a follow-up together with a hardware key system) | the ticket |
| Ipc | `GpuBroker` handed out the GPU process (renderer arguments `--gpu-broker`/`--gpu-broker-handle`, endpoint `gpu.sock`) | renamed `ProcessBroker` (`ConnectGpu`, `ConnectMedia`; arguments `--process-broker`/`--process-broker-handle`, endpoint `processes.sock`): the same connection hands out both processes, request byte 1 = GPU process, 2 = media process (answer "none" for a process the host does not keep); `IpcEngineConnection.Start(..., media)`, the renderer gets `--media-process` (and `--gpu-in-process` when only the media process uses the broker). The sandboxed renderer only receives a descriptor and maps memfds, as for the GPU process and its frames: no new system call in its seccomp filter, no new folder | the ticket: the renderer sandbox stays unchanged |
| Ipc | — | `RendererProcessManager.Media` (null with `RendererProcessOptions.MediaInProcess`, for debugging: the renderer then builds the backend itself, none when sandboxed), started on the first use, again after it ended. When the media process ends, every player of the broken connection raises `Error` with `MediaErrorKind.Decode` ("The media process ended.", as Chrome's MEDIA_ERR_DECODE when its media process is gone) and the next player connects again. Out of process without a backend in the media process (no GStreamer) the renderer's backend is still the proxy: an element fails with error 4 and "The media process has no media backend on this system." instead of Core's "Media not available" notice, which needs a null backend | the ticket: "an error as in Chrome" |
| Hosts | — | the headless host and the Avalonia, WPF and WinForms demos reference the media program, so it lands next to the renderer and the GPU program (also in their publish output) | the ticket's publish path |
| tests | — | `MediaBackendContract` runs through the wire against the test backend (`TestMediaBackendThroughProcessContractTests`, in-test server) and behind the real program against GStreamer and Media Foundation (`...ThroughProcessContractTests`, skipping themselves off Windows or without GStreamer and the elements `tests/run-autotest.sh` asks for), plus a test whose backend reads inside `Load` from a source of unknown length; Host.Headless.Tests `MediaProcessTests`: a video plays out of process, killing the media process gives MEDIA_ERR_DECODE, a new playback starts it again | the ticket |
| — | — | not done: a sandbox of the media process, camera and microphone, WebRTC, hosts out of process by default (out of scope) | the ticket |

### 9.130 Script.IL: Symbol.species, Symbol.unscopables, Symbol.isConcatSpreadable, legacy RegExp, json-superset (#1467)

| Where | Was | Now | Why |
|---|---|---|---|
| Script (contract) | — | unchanged | the ticket: language and library of the own engine only |
| Script.IL, `Builtins/ArrayBuiltins.cs` | `map`, `filter`, `slice`, `splice`, `concat`, `flat`, `flatMap` made a plain array; `concat` spread arrays only; no `Array[Symbol.species]`, no `Array.prototype[Symbol.unscopables]` | ArraySpeciesCreate (10.4.2.3) for these seven (the intrinsic `Array` with its own species getter takes the short way, a plain array without calling the getter); `concat` spreads by IsConcatSpreadable (`Symbol.isConcatSpreadable`, else IsArray); the `Array[Symbol.species]` getter; `Array.prototype[Symbol.unscopables]`, a null-prototype object with the sixteen names of ES2025 | Symbol.species, Symbol.isConcatSpreadable, Symbol.unscopables |
| Script.IL, `Runtime.Dynamic.cs` | a with object bound every name it has | HasBinding of an object environment asks `Symbol.unscopables` (a truthy entry hides the name); GetBindingValue and SetMutableBinding check the binding again, a binding gone meanwhile is a ReferenceError in strict code (undefined, or a new property, in sloppy code) | Symbol.unscopables |
| Script.IL, `Builtins/RegExpBuiltins.cs` | `compile` on every RegExp | the legacy static properties of the RegExp legacy features proposal (Annex B): `RegExp.input`/`$_` (get and set), `lastMatch`/`$&`, `lastParen`/`$+`, `leftContext`/`` $` ``, `rightContext`/`$'`, `$1` to `$9`, accessors on `RegExp` itself only (another receiver is a TypeError); every successful RegExpBuiltinExec of a RegExp made by `RegExp` itself (or a literal) updates them, kept lazily as the last match; a match of a subclass instance invalidates them (reading is a TypeError until the next match), and `compile` refuses a subclass instance ([[LegacyFeaturesEnabled]]) | legacy-regexp |
| Script.Parser | U+2028 and U+2029 in string literals | unchanged: the parser had json-superset already | json-superset |
| tests | five features on `FeatureSkipList.OwnEngine` | off it: `Symbol.species`, `Symbol.unscopables`, `Symbol.isConcatSpreadable`, `legacy-regexp`, `json-superset` | the ticket |

test262 (`--engine il`, `baseline-il.txt`): **40077 of 40780** passed (was 39691 of 40437), 6796 skipped by feature, 22.9 min
on 2 cores (while builds ran). The gate against the previous `baseline-il-passed.txt`: **0 regressions**, 386 newly passed
(Array.prototype 124, TypedArray.prototype 110, RegExp.prototype 27, `language/statements/with` 11, the `Symbol.species`
getters of every constructor and others; the diff of `baseline-il-passed.txt` lists them per test). Of the 366 vendored tests
that name one of the five features, 343 run (23 need a second realm or SharedArrayBuffer and stay skipped) and 339 pass; the
four failures are three tests of immutable ArrayBuffers (`transferToImmutable`, a proposal, not in the scope) and
`language/statements/with/unscopables-inc-dec.js`: `x++` in a with block resolves the name twice (once to read, once to
write), so the `Symbol.unscopables` getter runs twice. No vendored test names `legacy-regexp` (they are in `test/annexB`,
which is not vendored), so the legacy static properties are covered by `RegExpTests.LegacyFeatures`; the Array protocols by
`StandardLibraryTests.ArraySymbolProtocols`, with by `EvalAndWithTests.WithHonoursSymbolUnscopables`. Jint is unchanged.

`JavaScriptBenchmarks` (`tests/run-benchmarks.sh artifacts/benchmarks --filter '*JavaScriptBenchmarks.Own*'`), the own engine
on main and on this ticket, agent container, 2 cores, short job (3 iterations), one run each right after the other; mean time and
allocated bytes per call. Only the tokenizer touches a changed path (every `exec` keeps its match for the legacy properties);
the allocations are the same in every workload, and the times move within the short job's spread (its error column is
larger than every difference):

| Workload | main | #1467 |
|---|---:|---:|
| fib(20) | 2.47 ms, 1882 KB | 2.10 ms, 1882 KB |
| property loop | 1.28 ms, 233 KB | 1.53 ms, 233 KB |
| array sum | 1.32 ms, 229 KB | 1.14 ms, 229 KB |
| string concat | 0.25 ms, 271 KB | 0.19 ms, 271 KB |
| string `+=` | 2.92 ms, 4104 KB | 3.56 ms, 4104 KB |
| string `join` | 7.70 ms, 3517 KB | 8.78 ms, 3517 KB |
| polymorphic site | 1.05 ms, 219 KB | 1.01 ms, 219 KB |
| megamorphic site | 1.14 ms, 219 KB | 1.01 ms, 219 KB |
| object creation | 2.31 ms, 2735 KB | 2.52 ms, 2735 KB |
| 10000 awaits | 22.5 ms, 18 283 KB | 15.6 ms, 18 283 KB |
| generator 100000 | 32.3 ms, 46 107 KB | 33.5 ms, 46 107 KB |
| regex tokenizer | 52.3 ms, 42 573 KB | 43.8 ms, 42 573 KB |

### 9.131 Script.IL: the library proposals RegExp.escape, Math.sumPrecise, Uint8Array Base64, Error.isError, upsert, JSON.parse with source, Iterator.concat and zip (#1468)

| Where | What it has |
|---|---|
| RegExp (`RegExpBuiltins.cs`) | `RegExp.escape`: a leading ASCII letter or digit as `\xNN`, the syntax characters and `/` with a backslash, the control escapes `\t \n \v \f \r`, the other punctuators, white space, line terminators and lone surrogates as `\xNN` or `\uNNNN`; a non-string is a TypeError. |
| Math (`MathBuiltins.cs`) | `Math.sumPrecise`: the iterable's Numbers summed exactly as a `BigInteger` in units of 2^-1074 and rounded once (ties to even); -0 for no value or only -0, NaN and the infinities as the proposal has them; a non-Number closes the iterator with a TypeError. |
| Uint8Array (`Binary/Uint8ArrayBase64.cs`) | `Uint8Array.fromBase64`, `fromHex`, `prototype.toBase64` (`alphabet`, `omitPadding`), `toHex`, `setFromBase64` and `setFromHex` (answer `{ read, written }`, the bytes before an error are written); the options `alphabet` (`base64`, `base64url`) and `lastChunkHandling` (`loose`, `strict`, `stop-before-partial`), ASCII white space skipped; a bad encoding is a SyntaxError. |
| Error (`ErrorBuiltins.cs`) | `Error.isError`: true for an object with [[ErrorData]] (every native error, not an object that only inherits from `Error.prototype`). |
| Map, WeakMap (`Collections/`) | `getOrInsert` and `getOrInsertComputed` (upsert): the callback gets the key (−0 as +0 for Map) and its value is set even when the callback added the key itself. |
| JSON (`JsonBuiltins.cs`) | `JSON.parse` keeps a parse record per value when it has a reviver; the reviver gets a third argument, the context, with `source` (the value's source text) for a primitive that is still the parsed one. `JSON.rawJSON` (a frozen null-prototype object with `rawJSON`; no object or array, no leading or trailing white space) and `JSON.isRawJSON`; `JSON.stringify` writes a raw JSON object's text as it is. |
| Iterator (`IteratorBuiltins.cs`) | `Iterator.concat` (iterator sequencing) and `Iterator.zip`, `Iterator.zipKeyed` (joint iteration, modes `shortest`, `longest` with `padding`, `strict`): Iterator Helper objects whose `return()` closes the open iterators, last first (IteratorCloseAll). |

Off the own engine's skip list: `RegExp.escape`, `Math.sumPrecise`, `uint8array-base64`, `Error.isError`, `upsert`,
`json-parse-with-source`, `iterator-sequencing`, `joint-iteration`. test262 (`--engine il`, baseline-il.txt): **40013 of 40761**
passed (was 39691 of 40437), no test that passed before fails (322 newly passed, all of them in the folders below), 21.9 min on
2 cores. The full run passed 26 more, all `RegExp/property-escapes/generated` (12 `General_Category_-_*`, 14
`Script_Extensions_-_*`), which this ticket does not touch: their large patterns run close to the realm's 10 s limit, and run on
their own (`--only`) one of them still timed out (`General_Category_-_Cased_Letter`), so they stay out of the list of the passed
tests, as a slower run would count them as regressions. The folders of the ticket
(passed of run): `built-ins/Uint8Array` 68 of 70 (the two failures need immutable ArrayBuffers, a later proposal),
`RegExp/escape` 19 of 19, `Math/sumPrecise` 10 of 10, `Error/isError` 10 of 10, `Map/prototype/getOrInsert*` 33 of 33,
`WeakMap/prototype/getOrInsert*` 39 of 39, `built-ins/JSON` 163 of 164 (`JSON[Symbol.toStringTag]` failed before),
`Iterator/concat` 40 of 40, `Iterator/zip` and `zipKeyed` 82 of 82. `toBase64` and `toHex` check the length of the string
before they copy (beyond the longest string a RangeError "Invalid string length", as `String.prototype.repeat`) and charge the
copy and the string to the realm's memory budget; the strict mode of `Iterator.zip` checks the other iterators with IteratorStep,
without reading `value`. Not in this ticket: Intl.DurationFormat, Intl.Locale info,
Temporal, SharedArrayBuffer.

### 9.132 Script.IL: SharedArrayBuffer and Atomics (#1469)

| Where | What it has |
|---|---|
| SharedArrayBuffer (`Binary/SharedArrayBufferBuiltins.cs`, `BinaryObjects.cs`) | A `JsArrayBuffer` over a `SharedBlock`: the bytes, the length, the lock of the atomic operations and the waiter list, shared by every SharedArrayBuffer over the same memory in any realm or thread (Script.IL's counterpart of Jint's `JintSharedBuffers`, 9.86). Fixed-length and growable (`maxByteLength`, `growable`, `grow`; a growable buffer takes its maximum at once, so its bytes never move while another thread works on them), `byteLength`, `slice` with the species constructor, `Symbol.species`. The length of a shared buffer changes only through its block (`JsArrayBuffer.ByteLength` refuses a set). The ArrayBuffer methods refuse a SharedArrayBuffer (TypeError); typed arrays and DataView work on both. As in Chrome and the Jint realm only a cross-origin isolated realm (`ScriptRealmOptions.CrossOriginIsolated`) has the constructor on its global object; the isolation itself is Core's. |
| Atomics (`Binary/AtomicsBuiltins.cs`) | `add`, `and`, `compareExchange`, `exchange`, `isLockFree` (1, 2, 4, 8), `load`, `or`, `store`, `sub`, `xor` on the integer typed arrays (also over an ArrayBuffer), under the block's lock, so they are atomic across threads; `wait` (blocks on the block's lock until `notify` or the timeout; checks the realm's time limit and cancellation every 50 ms), `waitAsync` (`{ async, value }`; the promise settles as a job of its realm on `notify`, its timeout through the host's timer), `notify` (in the order of waiting; 0 on a non-shared buffer), `pause`. [[CanBlock]]: `Atomics.wait` throws the TypeError in the realm of a document (`ScriptRealmOptions.Document`, a window's main thread, as in browsers) and blocks in a worker or a realm without a document. |
| Script contract (`IScriptHost.QueueMicrotask`) | A `notify` in another agent settles a `waitAsync` promise of this realm through this realm's host's `QueueMicrotask`, called on the notifying thread. The contract now says so: a host whose realms share memory accepts that call from any thread. Core's `ScriptRunner` keeps its microtasks in a plain queue; it has to become thread-safe when Core runs Script.IL realms that share memory (Core does not use Script.IL yet). The test262 runner's host does (a concurrent queue). |
| structured clone (`Realm.Clone.cs`) | `IScriptRealm.Serialize`/`Deserialize` (before: "not supported yet"): primitives and BigInt, plain objects, arrays (holes stay holes), Date, RegExp, Map, Set, ArrayBuffer (copied, or moved and detached when in the transfer list), typed arrays and SharedArrayBuffer, with cycles; a SharedArrayBuffer travels as its memory itself (`ClonedArrayBuffer.Shared`, the form Jint uses), only from and into a cross-origin isolated realm, and the receiving realm finds the same `SharedBlock` by its bytes (a weak table), so `wait` and `notify` meet across realms and threads; memory from elsewhere (Jint, a WebAssembly memory) gets a block of its own. A message callback gets the value through `IScriptRealm.Invoke` with a `StructuredData` argument, as the contract describes. Functions, symbols, proxies, other host objects and message ports (Script.IL has none yet) are a DataCloneError. The values come by handle: `EvaluateValue` now evaluates (an indirect eval) and returns an object as a handle (no `ReturnByValue` and no `AwaitPromise` yet: an error), `ReleaseObject` drops it; `CallFunction` and `GetProperties` stay unsupported. |
| test262 runner (`Agents.cs`, `Test262Runner.cs`) | `Test262Runner(..., sharedMemory: true)` for `--engine il`: cross-origin isolated realms, and `$262.agent` (INTERPRETING.md): `start` runs the source in a realm of its own on a thread of its own and returns once it ran; `broadcast(buffer, id)` takes the buffer by its handle, serializes it in the main realm and hands it with the number to every agent that called `receiveBroadcast` (its callback invoked with the `StructuredData`), waiting until each took it; `report`/`getReport` through a concurrent queue; `sleep`, `monotonicNow`, `leaving`. An agent runs its jobs until it called `leaving` (a notify of another thread may still settle its waitAsync), an async test with agents waits for `$DONE` even while its queues are empty; both within the 10 s limit. Only the CanBlockIsFalse tests stay skipped (the main realm can block). `SharedArrayBuffer`, `Atomics` and `Atomics.waitAsync` are off the own engine's skip list. Jint's run is unchanged (its realms get no agents). |
| test262 | `--engine il`, baseline-il.txt: **40249 of 41027** passed (main had 39691 of 40437): 558 newly passed and none lost (the per-test diff is the one of `baseline-il-passed.txt`), 2 CanBlockIsFalse tests skipped, 22.2 min on 2 cores. built-ins/Atomics 353 of 387 with the agent tests: of the 34 failures 9 use immutable ArrayBuffers (a proposal the engine does not have) and 25 are waitAsync tests that measure their timeout (`lapse >= TIMEOUT`, "Test timed out"): the runner's host runs timers in the order of their delay without waiting for it, which the other tests rely on. built-ins/SharedArrayBuffer 94 of 94; the other newly passed are typed array, DataView and ArrayBuffer tests that use a SharedArrayBuffer. The run also passed 26 tests of `built-ins/RegExp/property-escapes/generated`, which have nothing to do with shared memory: they take about the runner's 10 s limit and pass or fail with the machine's load (two of three failed when run again alone), so they are left out of the list of passed tests (and of the count), so that the gate does not report them on a slower night. Unit tests: `SharedMemoryTests` (the global only when isolated, growing with a length-tracking view, the atomic operations, wait in a document realm and outside, waitAsync, a notify that wakes a waiter of another realm on another thread after the buffer went over the structured clone, and the clone of a graph with a transferred buffer and its DataCloneErrors); `Test262RunnerTests` (an agent test with broadcast, wait, notify and getReport). |

### 9.133 Script.IL: explicit resource management and decorators (#1470)

| Where | Was | Now | Why |
|---|---|---|---|
| 9.99 Script.Parser (`Ast.cs`) | `VariableKind` Var, Let, Const; classes and their elements without decorators | `VariableKind.Using` and `VariableKind.AwaitUsing` (appended, the others keep their numbers); `Decorators` (init-only, empty by default) on `ClassDeclaration`, `ClassExpression`, `MethodDefinition` and `PropertyDefinition`, `PropertyDefinition.Accessor` for an auto-accessor (`accessor x = 1`); the record constructors are unchanged | the syntax of ECMAScript 2026's explicit resource management and of the decorators proposal, both in test262 |
| 9.99 Script.Parser | `@`, `using` and `accessor` were no syntax | `using x = …` and `await using x = …` in blocks, function bodies, class static blocks, module top level and the heads of `for`, `for-of` and `for await` (not at the top level of a script or eval code, not directly in a case clause, not as a single statement, not in for-in; binding identifiers only, each with an initializer outside for-of; `using` followed by `in`, `instanceof`, a line break or, in a for head, `of` without `=` stays an identifier); decorators `@a.b.#c`, `@a(…)`, `@(expr)` before `class` (also with `export` and `export default` on either side) and before class elements other than the constructor and static blocks; `accessor` before a field name on the same line | the ticket; test262 parse-only (baseline-parser.txt) runs both features since |
| 9.102 Script.IL | both features on the own engine's feature skip list | `using` / `await using`: a block, function body, module body, `for` statement with one in its head, or each iteration of a `for-of` / `for await` with one in its head is a disposal scope, compiled like a `try` with a lowered finally block (`Compiler.Disposal.cs`, `FinallyFrame`): the resources (`DisposeCapability`, `Disposal.cs`) are disposed in reverse order on every exit (normal, throw, return, break, continue, a generator's `return()`), a disposal error after another becomes a `SuppressedError`, an `await using` scope awaits each `[Symbol.asyncDispose]` result (and once for null/undefined values) on the async state machine; a limit or engine error skips the disposal. Built-ins (`Builtins/DisposableBuiltins.cs`): `Symbol.dispose`, `Symbol.asyncDispose` (well-known symbols), `SuppressedError`, `DisposableStack`, `AsyncDisposableStack`, `%Iterator.prototype%[@@dispose]`, `%AsyncIteratorPrototype%[@@asyncDispose]`. Decorators (`ClassDecorators.cs`, `ClassBuilder`): evaluated before each element's key (the class's before its definition), applied last first once all elements are defined (static methods and accessors, instance ones, static fields, instance fields, then the class), with a context object (`kind`, `name`, `static`, `private`, `access` get/set/has, `addInitializer`); a returned function replaces a method or accessor half, a returned initializer transforms a field's value, a class decorator may return a new constructor (the class binding is it); extra initializers run for static elements before the static fields, for instance elements before the fields, for a field after it is defined, for the class after its static elements. Auto-accessors: a getter and setter over a private storage field. | the ticket; the CEO's point 5 (the same tests as Jint) |
| tests | — | test262 (own engine): `explicit-resource-management` and `decorators` off the own engine's skip list, 39691 → 40138 of 40884 (baseline-il.txt and its list of passed tests): every one of the 447 tests of the two features that run passes, 7 are skipped for other features (cross-realm and the like); 0 regressions in a full run (`--gate`). 26 generated RegExp property-escape tests that passed in that run too, close to the runner's 10 s per test, are not added to the list; parse-only: 46732 → 47186 of 47194, 0 regressions. `ResourceManagementAndDecoratorTests` (Script.IL.Tests), parser tests of both syntaxes | acceptance criteria |
| — | — | not in #1470: decorator metadata (`context.metadata`, `Symbol.metadata`, feature `decorator-metadata`), which test262 does not test under `decorators` either | the ticket names classes, methods, accessors, fields and `accessor` |

### 9.134 Incremental layout, part 1: layout flags per node, the box tree built again only for changed subtrees (#1478)

| Where | Was | Now | Why |
|---|---|---|---|
| Dom | `NodeFlags.LayoutDirty` on the document only ("lay out everything", 2.6 and the M1 note above) | new flags `SelfLayoutDirty` (this node's boxes are built again) and `ChildLayoutDirty` (a flat-tree descendant has `SelfLayoutDirty`), propagated upwards along the style traversal's tree as the style flags; `Node.MarkSelfLayoutDirty(bool layout = true)` sets them and, unless `layout` is false, the document's `LayoutDirty`; `Node.ClearLayoutFlags()`; the `Node.LayoutData` slot the M1 note announced (only the layout reads and writes it). Inserting or removing a child marks the parent (and the inserted node), an attribute, text, form state (`FormControlState`), ARIA reflection (`ElementInternals`), custom element state, a shadow root and its slot assignment mark their node, the top layer marks the element. `Document.MarkLayoutDirty()` stays for changes outside the DOM (an image or a web font arrived), which lay out again without building boxes the DOM did not change | the ticket |
| Css | — | the style engine marks an element whose computed style (or a pseudo-element's) changed with `MarkSelfLayoutDirty`; an unchanged recomputed style marks nothing. `Element.StyleData` marks the element (without `LayoutDirty`) whenever another style object is written, so Core's animated styles are in the next layout's boxes and a paint-only animation still needs no layout | the ticket: a style change that matters for layout marks the node |
| Layout | `ILayoutEngine.Layout` built the whole box tree on every call | `Layout` keeps per document, in each element's `LayoutData`, the boxes the element generated, and on the next call gives an element without layout flags whose `ElementStyle` and parent style are unchanged its boxes again (moved into the new boxes of its ancestors with the internal `Box.DetachFromParent`); it clears the flags of the nodes it built. The engine itself stays without state: the state of each document lives on its nodes, so nested documents and print layouts need nothing more. Not kept, built new on every call with their ancestors as before (the non-local cases): a subtree that uses counters or quotes (counter-reset/increment/set, list items and their markers, `counter()`, `counters()`, quotes), url images (backgrounds, masks, img, svg, canvas, object), nested documents (iframe, object), media (video, audio), form controls (their state and the text measured with the fonts, which a web font changes), shadow hosts and slots (their flat tree changes without a mark below them), and every element while the document has a top layer (it moves elements out of their place and changes their style). Vertical writing modes need nothing: the layout puts every box's physical style back after it laid it out (#1294) | the ticket; the laying out itself stays whole (part 2) |
| tests | — | Layout.Tests `IncrementalBoxTreeTests` (counts the boxes built new: a text change builds its paragraph, its text and the ancestors; list markers after an insertion, counters and quotes in generated content after an insertion, anonymous table rows and anonymous blocks around kept boxes, form controls, the top layer, a kept vertical box, the kept boxes of a hidden element letting go of the old tree, a rebuilt `display: contents` element and a slot whose kept children keep the parents of their boxes); Css `A_changed_style_marks_the_element_for_layout_and_an_unchanged_one_does_not`; the Dom flag tests with the new flags | the ticket |
