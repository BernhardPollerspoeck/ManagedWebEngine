# ManagedWebEngine: Contracts of the first milestone

Status: design for review, no code exists yet. As of: 2026-11-30.

This document fixes the own DOM, every contract of the first milestone, the messages between engine and host, the project dependency graph and the cut into work packages. The foundation ticket implements the Abstractions and the DOM from it; the work packages in section 7 implement the rest.

Input: `browser-engine-plan.md` (cited as "the plan") and the rules in `CLAUDE.md`. Where this document refines or deviates from the plan, it says so in a box marked **Refinement** or **Deviation**; all of them are collected again in section 9.2. Decisions the plan leaves open are not settled silently: they are listed in section 9.1 with options and a recommendation. The sketches below use the recommended option and are marked "(see Q*n*)" where an open question decides them.

**First milestone (M1):** a static page (HTML, CSS, text, images, no JavaScript) renders in an Avalonia demo window with an address bar, and as PNG in a headless host. Layout covers block, inline, flexbox and tables. html5lib-tests come with the HTML parser. First implementations: AngleSharp (HTML, CSS), HarfBuzzSharp (text), SkiaSharp (paint, image decoding), the runtime's HttpClient (net), Avalonia (demo host). Stack: .NET 11 (`net11.0`), C#, xUnit v3.

The C# below are signature sketches: they fix names, shapes, ownership and sync/async. Doc comments, argument validation, `IDisposable` plumbing and obvious overloads are left out. Members marked `// M1: unused` exist so that the shape does not change later; implementations may ignore them in M1.

Building block versions checked for this document (NuGet cache, public API by reflection): AngleSharp 1.5.0, AngleSharp.Css 1.0.0-beta.157, HarfBuzzSharp 8.3.1.5, SkiaSharp 3.119.4 (4.x exists too), Avalonia 12.1.3. The foundation ticket pins the versions.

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
    public Document OwnerDocument { get; }          // a Document returns itself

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
    public string CharacterSet { get; }             // WHATWG encoding name, e.g. "UTF-8"
    public string ContentType { get; }              // "text/html" in M1
    public DocumentMode Mode { get; set; }          // set by the parser (quirks)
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
- **Namespaces** follow the DOM standard. HTML elements created by the HTML parser are in `Namespaces.Html`; `<svg>` and `<math>` subtrees get their namespaces and the parser's attribute adjustments (needed by html5lib-tests, not rendered in M1).

### 2.3 Tree mutation API

Mutation methods follow the DOM standard's algorithms ("pre-insert", "remove", "replace", "adopt") including their validity checks. The parser uses the same public API as everyone else; there is no hidden parser-only insertion path that skips invalidation, except that the parser may insert into a `Document` before it is handed to Core (see threading, section 2.7), when no listener is attached.

- Inserting a node that has a parent removes it from the old parent first. Inserting a `DocumentFragment` moves its children.
- A node from another `Document` is adopted (its `OwnerDocument` changes).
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
- **Layout boxes deliberately do not attach to nodes in M1.** The box tree and the fragment tree point to their nodes (`Box.Node`, `Fragment.Node`), not the other way round. M1 lays out the whole document after every change, so it never needs node-to-box lookups. Incremental layout and later APIs such as `getBoundingClientRect` and hit-testing from script add a `LayoutData` slot on `Node`; adding a field does not change any existing signature.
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
    LayoutDirty     = 1 << 3,   // M1: set on the Document only ("layout everything")
}

public abstract partial class Node
{
    public void MarkStyleDirty();            // sets StyleDirty and ChildStyleDirty on ancestors
    public void MarkSubtreeStyleDirty();
    public void ClearStyleFlags();           // called by the style engine after recomputing
}
```

   Rules the DOM applies: inserting or removing a child marks the parent `SubtreeStyleDirty` (conservative: covers `:empty`, `:first-child`, sibling combinators); changing `id`, `class` or `style` marks the element `SubtreeStyleDirty`; changing any other attribute marks it `StyleDirty`; changing text data marks the document `LayoutDirty`. Every mutation marks the document `LayoutDirty`. These rules are deliberately coarse in M1; finer invalidation (selector-based invalidation sets) is a later refinement of the style engine, not of the DOM contract.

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
- Debug builds check thread affinity on mutation (`Document.VerifyAccess()`); release builds do not.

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

What style and layout must not do: mutate the DOM, keep references to nodes beyond the next rendering update without the DOM's knowledge (the box tree is rebuilt in M1), or rely on `IDomMutationListener` (that is Core's).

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
}

public enum RequestDestination : byte { Document, Style, Image, Font, Other }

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
- **TLS contract:** not created in M1. The plan's second network contract ("secure connection") only matters once the own HTTP stack exists, because HttpClient does not accept an injected TLS implementation (plan, "Networking"). A placeholder interface would have no implementation and no caller, so it is left out until `Net.Native` starts.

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
    public bool ScriptingEnabled { get; init; }          // affects <noscript>; false in M1 (no JS)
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

**First implementation: `ManagedWebEngine.Html.AngleSharp`** (`src/Html`). AngleSharp's `HtmlParser` builds its own tree; the adapter converts it into our DOM and drops it:

- Decoding: `new TextSource(stream, encoding)` takes a `Stream` over the bytes and the encoding from the transport label (resolved via `CodePagesEncodingProvider` for legacy encodings); AngleSharp handles BOM and `<meta charset>` switching inside `TextSource`. The encoding actually used is read back after parsing (`IDocument.CharacterSet`).
- Parsing: `new HtmlParser(new HtmlParserOptions { IsScripting = options.ScriptingEnabled })`, `ParseDocument(TextSource)`; fragments via `ParseFragment(string, IElement context)` with a context element created in a throw-away AngleSharp document. Parse errors arrive through the parser's `Error` event and are mapped to `HtmlParseError`.
- Conversion: one depth-first walk over `IDocument` creating our nodes with `Document.CreateElementNS`, `SetAttributeNS`, `CreateTextNode`, `CreateComment`, `CreateDocumentType`, and copying `IHtmlTemplateElement.Content` into `TemplateElement.Content`. `IDocument.CompatMode`/quirks maps to `Document.Mode`.
- Cost: the tree is allocated twice. That is accepted for M1; `Html.Native` later builds our DOM directly.

### 4.3 Css (`ManagedWebEngine.Css.Abstractions`)

Project location: `src/Css/ManagedWebEngine.Css.Abstractions`. References: `Dom`.

The module has two contracts (see Q4):

- **`ICssParser`**, a coarse seam: CSS text in, our own stylesheet model out. First implementation: `Css.AngleSharp`.
- **`IStyleEngine`**, the cascade: our stylesheet model plus our DOM in, computed styles on the elements out. It runs only on our own types (selector matching on our DOM is impossible with AngleSharp, whose `ISelector.Match` takes an AngleSharp `IElement`), so its first implementation is our own code from day one, `ManagedWebEngine.Css.Cascade`.

> **Deviation:** the plan lists `Css.Abstractions`, `Css.AngleSharp` and `Css.Native`. This document adds `ManagedWebEngine.Css.Cascade` as the first (and own) implementation of `IStyleEngine`, so the cascade is not written twice. Decided in Q4.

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
public sealed record ImportRule(Url Url, MediaQueryList Media) : CssRule;       // Core fetches and parses the target
// @font-face, @keyframes, @supports, @layer: not in M1 (see Q7); the parser drops them.

public sealed record DeclarationBlock(IReadOnlyList<Declaration> Declarations);
public readonly record struct Declaration(PropertyId Property, CssValue Value, bool Important);

public enum PropertyId : ushort { /* every longhand listed in 4.3.3; shorthands are expanded by the parser */ }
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

public enum LengthUnit : byte { Px, Em, Rem, Ex, Ch, Vw, Vh, VMin, VMax, Pt, Pc, Cm, Mm, In, Q }
```

Selectors and media queries, own types:

```csharp
public sealed record SelectorList(IReadOnlyList<ComplexSelector> Selectors);
public sealed record ComplexSelector(IReadOnlyList<CompoundSelector> Compounds, IReadOnlyList<Combinator> Combinators)
{
    public Specificity Specificity { get; }
    public PseudoElement PseudoElement { get; }                // None, Before, After (see Q7)
}
public sealed record CompoundSelector(IReadOnlyList<SimpleSelector> Simple);
public enum Combinator : byte { Descendant, Child, NextSibling, SubsequentSibling }

public abstract record SimpleSelector;
public sealed record TypeSelector(string? NamespaceUri, string LocalName) : SimpleSelector;   // "*" = universal
public sealed record IdSelector(string Id) : SimpleSelector;
public sealed record ClassSelector(string ClassName) : SimpleSelector;
public sealed record AttributeSelector(string LocalName, AttributeMatch Match, string? Value, bool CaseInsensitive) : SimpleSelector;
public sealed record PseudoClassSelector(PseudoClass Kind, NthPattern? Nth, SelectorList? Argument) : SimpleSelector;   // :not(), :is(), :where(), :nth-child(an+b of S)

public enum AttributeMatch : byte { Exists, Equals, Includes, DashMatch, Prefix, Suffix, Substring }
public enum PseudoClass : byte { Root, Empty, FirstChild, LastChild, OnlyChild, FirstOfType, LastOfType, OnlyOfType,
    NthChild, NthLastChild, NthOfType, NthLastOfType, Not, Is, Where, Link, AnyLink, Visited, Hover, Active, Focus, Unknown }
public readonly record struct NthPattern(int A, int B);
public readonly record struct Specificity(int Ids, int Classes, int Types) : IComparable<Specificity>;
public enum PseudoElement : byte { None, Before, After, Unknown }

public sealed record MediaQueryList(IReadOnlyList<MediaQuery> Queries);       // empty = all
public sealed record MediaQuery(bool Not, string MediaType, IReadOnlyList<MediaFeature> Features);
public sealed record MediaFeature(string Name, MediaComparison Comparison, CssValue? Value);   // width, min-width, max-width, height, orientation, prefers-color-scheme
```

Dynamic pseudo-classes (`:hover`, `:active`, `:focus`, `:visited`) parse but never match in M1 (no interaction state); `:link` and `:any-link` match `<a href>`. A rule with an `Unknown` pseudo-class or pseudo-element is dropped, as the selector grammar says.

- **Sync:** yes. **Errors:** never throws; invalid declarations and rules are dropped (CSS error recovery).

**First implementation: `ManagedWebEngine.Css.AngleSharp`** (`src/Css`). `new CssParser(new CssParserOptions { ... })`, `ParseStyleSheet(string)` returns `ICssStyleSheet` whose `Rules` hold `ICssStyleRule` (`Selector`, `Style`), media rules and import rules. The adapter maps:

- Selectors through `ISelector.Accept(ISelectorVisitor)`: the visitor's callbacks (`Type`, `Id`, `Class`, `Attribute(name, op, value)`, `PseudoClass`, `PseudoElement`, `Child(name, step, offset, selector)`, `Combinator(selectors, symbols)`, `Many`, `List`) build our `SelectorList`. Specificity is recomputed by our types, not taken from AngleSharp's `Priority`.
- Declarations through `ICssStyleDeclaration` (enumerable of `ICssProperty`): AngleSharp expands shorthands to longhands; each `ICssProperty.Name` maps to `PropertyId`, `IsImportant` to `Important`, and `RawValue` to our `CssValue` by its public value classes (`CssLengthValue` with `Value` and `Type`, `CssPercentageValue`, `CssNumberValue`, `CssIntegerValue`, `CssColorValue`, `CssIdentifierValue`, `CssStringValue`, `CssUrlValue`, `CssListValue<T>`, `CssTupleValue`). Values the adapter cannot map (for example `calc()` as `CssCalcValue`, `var()` as `CssVarValue` in M1) drop the declaration, see Q7.
- Media queries from the media rule's media list (media type and features) to `MediaQueryList`.
- The work package verifies each property mapping with a contract test (CSS text in, expected own declaration out), so gaps in AngleSharp's value model show up as failing tests, not as silent differences.

#### 4.3.2 Style engine (cascade)

```csharp
public interface IStyleEngine
{
    // Replaces the style sheets that apply to the document: UA, then user, then author sheets in document order.
    void SetStyleSheets(Document document, IReadOnlyList<StyleSheet> sheets);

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
    public static ElementStyle? Of(Element element);            // typed read of the slot, no interface call
}
```

What the style engine does, in this order: collects rules from the sheets (evaluating `@media` against `StyleEnvironment`), matches selectors right-to-left against our DOM (using `Id`, `ClassList`, interned names and a rule hash by id/class/tag), adds the `style` attribute's declarations (parsed with `ICssParser.ParseDeclarations`, which the engine receives in its constructor) and the HTML presentational hints (`width`/`height` on `img`, `td`, `table`; `bgcolor`; `align`; `border`, `cellpadding`, `cellspacing` on tables; `<font color size face>`; `hidden`) as author-level declarations with specificity zero, cascades by origin, importance, specificity and order, resolves inheritance and computes values (em/rem/vw to px, keywords to enums, `currentcolor`). Identical computed styles may be shared between elements (one immutable instance).

The UA style sheet (the HTML standard's "Rendering" section) is CSS text owned by Core and passed in as a `StyleSheet` with origin `UserAgent` (section 4.8).

#### 4.3.3 Computed style

One sealed, immutable class with typed properties; no string lookups on the hot path. It covers what block, inline, flex and table layout and paint need in M1. Lengths are CSS px (`float`); percentages stay percentages until layout resolves them.

```csharp
public readonly record struct LengthPercentage(float Value, bool IsPercentage);
public readonly record struct LengthPercentageAuto(float Value, LengthKind Kind);     // Auto, Length, Percentage
public readonly record struct MaxSize(float Value, LengthKind Kind);                  // None, Length, Percentage
public enum LengthKind : byte { Auto, Length, Percentage, None }

public sealed class ComputedStyle
{
    // Box generation and positioning
    public Display Display { get; }                // outer/inner pair, see below
    public Position Position { get; }              // Static, Relative, Absolute, Fixed, Sticky (see Q7)
    public Float Float { get; }                    // None, Left, Right (see Q7)
    public Clear Clear { get; }
    public LengthPercentageAuto Top { get; } /* Right, Bottom, Left */
    public int? ZIndex { get; }                    // null = auto
    public Visibility Visibility { get; }
    public float Opacity { get; }
    public Overflow OverflowX { get; } /* OverflowY */

    // Box model
    public BoxSizing BoxSizing { get; }
    public LengthPercentageAuto Width { get; } /* Height */
    public LengthPercentageAuto MinWidth { get; } /* MinHeight; Auto = 0 except for flex items */
    public MaxSize MaxWidth { get; } /* MaxHeight */
    public LengthPercentageAuto MarginTop { get; } /* MarginRight, MarginBottom, MarginLeft */
    public LengthPercentage PaddingTop { get; } /* PaddingRight, PaddingBottom, PaddingLeft */
    public float BorderTopWidth { get; } /* ...Right, Bottom, Left; 0 if style none/hidden */
    public BorderStyle BorderTopStyle { get; } /* ... */
    public Color BorderTopColor { get; } /* ... */
    public LengthPercentage BorderTopLeftRadius { get; } /* the four corners, horizontal and vertical radius */

    // Fonts and text
    public IReadOnlyList<string> FontFamily { get; }   // generic families as "serif", "sans-serif", "monospace", ...
    public float FontSize { get; }
    public int FontWeight { get; }                     // 1..1000
    public FontStyle FontStyle { get; }                // Normal, Italic, Oblique
    public LineHeight LineHeight { get; }              // Normal, Number, Length
    public Color Color { get; }
    public TextAlign TextAlign { get; }                // Start, End, Left, Right, Center, Justify
    public TextDecorationLine TextDecorationLine { get; }  // flags: Underline, Overline, LineThrough
    public Color TextDecorationColor { get; }
    public TextDecorationStyle TextDecorationStyle { get; }
    public TextTransform TextTransform { get; }
    public LengthPercentage TextIndent { get; }
    public WhiteSpaceCollapse WhiteSpaceCollapse { get; }   // Collapse, Preserve, PreserveBreaks, BreakSpaces
    public TextWrapMode TextWrapMode { get; }               // Wrap, NoWrap (white-space longhands)
    public WordBreak WordBreak { get; }
    public OverflowWrap OverflowWrap { get; }
    public float LetterSpacing { get; } /* WordSpacing */
    public VerticalAlign VerticalAlign { get; }             // keyword or length/percentage; also used by table cells
    public Direction Direction { get; }                     // Ltr, Rtl (see Q16)

    // Backgrounds (M1: one layer)
    public Color BackgroundColor { get; }
    public Url? BackgroundImage { get; }                    // url() only; gradients later
    public BackgroundRepeat BackgroundRepeat { get; }
    public LengthPercentage BackgroundPositionX { get; } /* BackgroundPositionY */
    public BackgroundSize BackgroundSize { get; }

    // Lists
    public ListStyleType ListStyleType { get; }             // None, Disc, Circle, Square, Decimal, LowerAlpha, UpperAlpha, LowerRoman, UpperRoman
    public ListStylePosition ListStylePosition { get; }

    // Flexbox
    public FlexDirection FlexDirection { get; }
    public FlexWrap FlexWrap { get; }
    public JustifyContent JustifyContent { get; }
    public AlignItems AlignItems { get; }
    public AlignSelf AlignSelf { get; }
    public AlignContent AlignContent { get; }
    public float FlexGrow { get; } /* FlexShrink */
    public LengthPercentageAuto FlexBasis { get; }          // Auto = use width/height; content keyword later
    public int Order { get; }
    public LengthPercentage RowGap { get; } /* ColumnGap */

    // Tables
    public BorderCollapse BorderCollapse { get; }
    public float BorderSpacingHorizontal { get; } /* BorderSpacingVertical */
    public TableLayout TableLayout { get; }
    public CaptionSide CaptionSide { get; }
    public EmptyCells EmptyCells { get; }
    public int ColumnSpan { get; } /* RowSpan: from the colspan/rowspan attributes, carried here so layout does not read attributes */

    // Generated content (only on Before/After styles)
    public string? Content { get; }                         // M1: string content only (see Q7)

    // Replaced elements
    public ObjectFit ObjectFit { get; }
}

public readonly record struct Display(DisplayOutside Outside, DisplayInside Inside, bool ListItem)
{
    public static readonly Display None;      // Outside = None
    public static readonly Display Contents;
}
public enum DisplayOutside : byte { None, Contents, Block, Inline, TableRowGroup, TableHeaderGroup, TableFooterGroup,
    TableRow, TableCell, TableColumnGroup, TableColumn, TableCaption }
public enum DisplayInside : byte { Flow, FlowRoot, Flex, Table }
```

The property enums (`Position`, `Float`, `BorderStyle`, ...) hold the keywords of the respective specifications. Properties outside this list are not computed in M1; adding one later is additive.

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

    // Faces from bytes (web fonts later; test fonts now).
    FontFace Load(ReadOnlyMemory<byte> fontData, int collectionIndex = 0);

    FontFace Get(FontFaceId id);
}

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
    public FontMetrics GetMetrics(float sizePx);           // ascent, descent, line gap, x-height, cap height, underline position/thickness
}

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
}

public enum TextDirection : byte { Ltr, Rtl }

public sealed record ShapedText(IReadOnlyList<GlyphRun> Runs, float Width);

public sealed record GlyphRun(
    FontFaceId Font, float SizePx, int TextStart, int TextLength,
    ushort[] GlyphIds, float[] Advances, Point[] Offsets, int[] Clusters,   // Clusters: text index of each glyph
    float Width);

public interface ILineBreaker
{
    // UAX #14 line break opportunities: result[i] says whether a break is allowed before text[i].
    void FindBreakOpportunities(ReadOnlySpan<char> text, string? language, Span<LineBreakKind> result);
}

public enum LineBreakKind : byte { None, Allowed, Mandatory }
```

- **Sync:** yes, all three. **Thread safety:** `IFontSystem` is thread-safe (fonts are shared across pages); `ITextShaper` and `ILineBreaker` instances are used by one engine thread each.
- **Errors:** missing fonts are not errors: `Match` always returns a face; a code point without any face shapes as `.notdef` (glyph 0) of the primary face. A broken font file passed to `Load` throws `FontLoadException` (own type).
- **Fonts across Text and Paint:** glyph runs carry a `FontFaceId`, not a font object of a library. The paint backend resolves the id through `IFontSystem.Get` and builds its own typeface from `FontFace.Data` and `CollectionIndex`, so glyph ids from shaping match glyph ids at paint time because both sides read the same font file.
- **Whitespace collapsing, `text-transform` and bidi reordering are not the text module's job:** collapsing and transform are done by inline layout before shaping; bidi reordering is not in M1 (see Q16), only the run direction is passed.

**First implementation: `ManagedWebEngine.Text.HarfBuzz`** (`src/Rendering`).

- Shaping with HarfBuzzSharp: `Blob` over the pinned `FontFace.Data` (`new Blob(IntPtr, int, MemoryMode.ReadOnly)`), `new Face(blob, index)`, `new Font(face)` with `SetScale` to the size in 26.6 or units-per-em scale; per run a `Buffer` with `AddUtf16(ReadOnlySpan<char>, start, length)`, `Direction`, `Script`, `Language` (or `GuessSegmentProperties()`), `ClusterLevel = MonotoneCharacters`, then `Font.Shape(buffer, features)`. `GlyphInfos` give glyph id (`Codepoint`) and `Cluster`, `GlyphPositions` give `XAdvance`, `XOffset`, `YOffset`. Metrics from `Font.TryGetHorizontalFontExtents` and the OS/2 table.
- Itemization: split the text where the primary face has no glyph (via `Font.TryGetGlyph`), find a fallback face with `IFontSystem.MatchForCodePoint`, and by Unicode script.
- Font discovery: HarfBuzz has no font enumeration. The implementation uses SkiaSharp's `SKFontManager.Default` (`MatchFamily`, `MatchCharacter`) to find installed fonts and `SKTypeface.OpenStream` to read their bytes into `FontFace.Data`. This is an implementation detail of `Text.HarfBuzz` (allowed: the rule is about contract signatures), so `Text.HarfBuzz` references SkiaSharp too. A later own font discovery (fontconfig files on Linux, the Fonts folder or DirectWrite on Windows) replaces it without touching the contract.
- Line breaking: neither HarfBuzzSharp nor SkiaSharp exposes UAX #14. `ILineBreaker`'s first implementation is therefore our own UAX #14 implementation (pair table plus the line break property data from the Unicode Character Database), placed in `Text.HarfBuzz` for M1 and tested against the Unicode `LineBreakTest.txt` (see Q17).
