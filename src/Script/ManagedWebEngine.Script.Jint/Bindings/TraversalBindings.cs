using Jint;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// DOM traversal (#1432, DOM standard section 6): <c>NodeFilter</c>, <c>TreeWalker</c> and <c>NodeIterator</c> with
/// <c>document.createTreeWalker</c> and <c>document.createNodeIterator</c>, written in JavaScript on top of the node bindings,
/// as the canvas interfaces are. Not yet: a NodeIterator's reference node does not follow the removal of nodes around it.
/// </summary>
internal sealed class TraversalBindings
{
    /// <summary>The script URL of the traversal interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:traversal-bindings";

    private const string Source = """
        (function () {
          'use strict';
          const g = globalThis;
          const define = (o, name, value) => Object.defineProperty(o, name, { value, writable: true, enumerable: false, configurable: true });
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });
          const ACCEPT = 1, REJECT = 2, SKIP = 3;
          const NodeFilter = {};
          for (const [name, value] of [['FILTER_ACCEPT', 1], ['FILTER_REJECT', 2], ['FILTER_SKIP', 3], ['SHOW_ALL', 0xFFFFFFFF],
            ['SHOW_ELEMENT', 0x1], ['SHOW_ATTRIBUTE', 0x2], ['SHOW_TEXT', 0x4], ['SHOW_CDATA_SECTION', 0x8],
            ['SHOW_ENTITY_REFERENCE', 0x10], ['SHOW_ENTITY', 0x20], ['SHOW_PROCESSING_INSTRUCTION', 0x40], ['SHOW_COMMENT', 0x80],
            ['SHOW_DOCUMENT', 0x100], ['SHOW_DOCUMENT_TYPE', 0x200], ['SHOW_DOCUMENT_FRAGMENT', 0x400], ['SHOW_NOTATION', 0x800]]) {
            Object.defineProperty(NodeFilter, name, { value, writable: false, enumerable: true, configurable: false });
          }
          define(g, 'NodeFilter', NodeFilter);

          const priv = new WeakMap();
          const P = (o) => { const s = priv.get(o); if (s === undefined) throw new TypeError('Illegal invocation'); return s; };
          let internal = false;
          const make = (C, state) => { internal = true; try { const o = new C(); priv.set(o, state); return o; } finally { internal = false; } };

          // DOM "filter": whatToShow first, then the filter (a function, or an object with acceptNode), never re-entered.
          const filterNode = (s, node) => {
            if (s.active) throw new DOMException('The filter is already running.', 'InvalidStateError');
            if (((1 << (node.nodeType - 1)) & s.whatToShow) === 0) return SKIP;
            if (s.filter === null) return ACCEPT;
            s.active = true;
            try {
              const f = s.filter;
              let result;
              if (typeof f === 'function') {
                result = f.call(undefined, node);
              } else {
                const accept = f.acceptNode;
                if (typeof accept !== 'function') throw new TypeError("The provided callback is no function and has no 'acceptNode'.");
                result = accept.call(f, node);
              }
              return (Number(result) >>> 0) & 0xFFFF;
            } finally {
              s.active = false;
            }
          };

          const state = (root, whatToShow, filter, method) => {
            if (!(root instanceof Node)) {
              throw new TypeError(`Failed to execute '${method}' on 'Document': parameter 1 is not of type 'Node'.`);
            }
            return { root, whatToShow: whatToShow === undefined ? 0xFFFFFFFF : Number(whatToShow) >>> 0,
              filter: filter === undefined || filter === null ? null : filter, active: false };
          };

          const traverseChildren = (s, first) => {
            let node = first ? s.current.firstChild : s.current.lastChild;
            while (node !== null) {
              const result = filterNode(s, node);
              if (result === ACCEPT) { s.current = node; return node; }
              if (result === SKIP) {
                const child = first ? node.firstChild : node.lastChild;
                if (child !== null) { node = child; continue; }
              }
              while (node !== null) {
                const sibling = first ? node.nextSibling : node.previousSibling;
                if (sibling !== null) { node = sibling; break; }
                const parent = node.parentNode;
                if (parent === null || parent === s.root || parent === s.current) return null;
                node = parent;
              }
            }
            return null;
          };

          const traverseSiblings = (s, next) => {
            let node = s.current;
            if (node === s.root) return null;
            for (;;) {
              let sibling = next ? node.nextSibling : node.previousSibling;
              while (sibling !== null) {
                node = sibling;
                const result = filterNode(s, node);
                if (result === ACCEPT) { s.current = node; return node; }
                sibling = next ? node.firstChild : node.lastChild;
                if (result === REJECT || sibling === null) sibling = next ? node.nextSibling : node.previousSibling;
              }
              node = node.parentNode;
              if (node === null || node === s.root) return null;
              if (filterNode(s, node) === ACCEPT) return null;
            }
          };

          class TreeWalker {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
            get root() { return P(this).root; }
            get whatToShow() { return P(this).whatToShow; }
            get filter() { return P(this).filter; }
            get currentNode() { return P(this).current; }
            set currentNode(node) {
              const s = P(this);
              if (!(node instanceof Node)) throw new TypeError("Failed to set the 'currentNode' property on 'TreeWalker': The provided value is not of type 'Node'.");
              s.current = node;
            }
            parentNode() {
              const s = P(this);
              let node = s.current;
              while (node !== null && node !== s.root) {
                node = node.parentNode;
                if (node !== null && filterNode(s, node) === ACCEPT) { s.current = node; return node; }
              }
              return null;
            }
            firstChild() { return traverseChildren(P(this), true); }
            lastChild() { return traverseChildren(P(this), false); }
            previousSibling() { return traverseSiblings(P(this), false); }
            nextSibling() { return traverseSiblings(P(this), true); }
            previousNode() {
              const s = P(this);
              let node = s.current;
              while (node !== s.root) {
                let sibling = node.previousSibling;
                while (sibling !== null) {
                  node = sibling;
                  let result = filterNode(s, node);
                  while (result !== REJECT && node.lastChild !== null) { node = node.lastChild; result = filterNode(s, node); }
                  if (result === ACCEPT) { s.current = node; return node; }
                  sibling = node.previousSibling;
                }
                if (node === s.root || node.parentNode === null) return null;
                node = node.parentNode;
                if (filterNode(s, node) === ACCEPT) { s.current = node; return node; }
              }
              return null;
            }
            nextNode() {
              const s = P(this);
              let node = s.current;
              let result = ACCEPT;
              for (;;) {
                while (result !== REJECT && node.firstChild !== null) {
                  node = node.firstChild;
                  result = filterNode(s, node);
                  if (result === ACCEPT) { s.current = node; return node; }
                }
                let sibling = null;
                for (let temporary = node; temporary !== null; temporary = temporary.parentNode) {
                  if (temporary === s.root) return null;
                  sibling = temporary.nextSibling;
                  if (sibling !== null) break;
                }
                if (sibling === null) return null;
                node = sibling;
                result = filterNode(s, node);
                if (result === ACCEPT) { s.current = node; return node; }
              }
            }
          }
          tag(TreeWalker, 'TreeWalker');
          define(g, 'TreeWalker', TreeWalker);

          const following = (node, root) => {
            if (node.firstChild !== null) return node.firstChild;
            for (; node !== null; node = node.parentNode) {
              if (node === root) return null;
              if (node.nextSibling !== null) return node.nextSibling;
            }
            return null;
          };
          const preceding = (node, root) => {
            if (node === root) return null;
            let previous = node.previousSibling;
            if (previous === null) return node.parentNode;
            while (previous.lastChild !== null) previous = previous.lastChild;
            return previous;
          };
          const traverse = (s, next) => {
            let node = s.reference;
            let before = s.before;
            for (;;) {
              if (next) {
                if (!before) { node = following(node, s.root); if (node === null) return null; } else { before = false; }
              } else if (before) {
                node = preceding(node, s.root); if (node === null) return null;
              } else {
                before = true;
              }
              if (filterNode(s, node) === ACCEPT) break;
            }
            s.reference = node;
            s.before = before;
            return node;
          };

          class NodeIterator {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
            get root() { return P(this).root; }
            get referenceNode() { return P(this).reference; }
            get pointerBeforeReferenceNode() { return P(this).before; }
            get whatToShow() { return P(this).whatToShow; }
            get filter() { return P(this).filter; }
            nextNode() { return traverse(P(this), true); }
            previousNode() { return traverse(P(this), false); }
            detach() { P(this); }
          }
          tag(NodeIterator, 'NodeIterator');
          define(g, 'NodeIterator', NodeIterator);

          define(Document.prototype, 'createTreeWalker', function createTreeWalker(root, whatToShow, filter) {
            const s = state(root, whatToShow, filter, 'createTreeWalker');
            s.current = root;
            return make(TreeWalker, s);
          });
          define(Document.prototype, 'createNodeIterator', function createNodeIterator(root, whatToShow, filter) {
            const s = state(root, whatToShow, filter, 'createNodeIterator');
            s.reference = root;
            s.before = true;
            return make(NodeIterator, s);
          });
        })
        """;

    // Parsed once per process: every realm with a document evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    public TraversalBindings(Engine engine)
    {
        var install = engine.Evaluate(Prepared);
        engine.Call(install);
    }
}
