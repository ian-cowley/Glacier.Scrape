# Explanation: Architecture Rationale

This document explains why `Glacier.Scrape` separates zero-allocation tokenization, Structure-of-Arrays (SoA) storage, and right-to-left selector evaluation.

---

## Why `ref struct` Tokenizers Use `SearchValues<T>`

Traditional scrapers allocate one `Token` object and one `Dictionary<string, string>` per HTML start tag. On a 100 KB HTML document, object-per-tag allocation creates thousands of short-lived Gen0 objects and triggers frequent GC pauses.

`HtmlSpanTokenizer` and `HtmlCharSpanTokenizer` live exclusively on the stack as `ref struct` values. They call `SearchValues<byte>` and `SearchValues<char>` to scan across plain text runs using AVX2, AVX-512, or ARM Neon vector instructions. Attribute enumeration yields stack-only `HtmlAttributeSpan` views into the original input buffer, achieving zero managed heap allocation in steady state.

---

## Why `CompactHtmlDocument` Uses Structure-of-Arrays (SoA)

When callers need a full DOM tree for CSS selectors, `CompactHtmlDocument` packs tree topology into parallel `int[]` arrays (`_parents`, `_firstChild`, `_nextSibling`, `_elementChildIndex`). Tag names, text slices, and attribute values live inside one contiguous `char[]` arena, and attributes live in one flat `CompactAttributeSlice[]` array.

This layout removes per-node object headers, improves CPU cache locality during document-order scans, and eliminates per-element dictionary allocations.

---

## Why `CssSelectorEngine` Matches Right-to-Left

Evaluating `div.card > ul li.active` from left to right requires branching into every `div.card` subtree and tracking partial match sets. Matching from right to left inspects only nodes whose tag and classes already match `li.active`, then walks upward through parent or prior-sibling indices. Because nodes in `CompactHtmlDocument` sit in pre-order, one linear scan produces deduplicated matches in exact document order.
