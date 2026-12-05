/*
    C# tokenization for member ordering and out-parameter lint.
    Adapted from unity-helpers under the MIT license.
*/
// `<`, `>`, `<=`, `<<`, `>>` and `>>=` are absent on purpose: angle brackets are lexed one
// character at a time so `List<List<int>>` ends in two closers rather than one shift, and the
// multi-character forms are recovered from adjacency in the analysis pass.
const PUNCTUATORS = [
  "??=",
  "...",
  "=>",
  "==",
  "!=",
  "&&",
  "||",
  "??",
  "?.",
  "?[",
  "++",
  "--",
  "+=",
  "-=",
  "*=",
  "/=",
  "%=",
  "&=",
  "|=",
  "^=",
  "->",
  "::",
];

const KEYWORDS = new Set([
  "abstract",
  "as",
  "base",
  "bool",
  "break",
  "byte",
  "case",
  "catch",
  "char",
  "checked",
  "class",
  "const",
  "continue",
  "decimal",
  "default",
  "delegate",
  "do",
  "double",
  "else",
  "enum",
  "event",
  "explicit",
  "extern",
  "false",
  "finally",
  "fixed",
  "float",
  "for",
  "foreach",
  "goto",
  "if",
  "implicit",
  "in",
  "int",
  "interface",
  "internal",
  "is",
  "lock",
  "long",
  "namespace",
  "new",
  "null",
  "object",
  "operator",
  "out",
  "override",
  "params",
  "private",
  "protected",
  "public",
  "readonly",
  "ref",
  "return",
  "sbyte",
  "sealed",
  "short",
  "sizeof",
  "stackalloc",
  "static",
  "string",
  "struct",
  "switch",
  "this",
  "throw",
  "true",
  "try",
  "typeof",
  "uint",
  "ulong",
  "unchecked",
  "unsafe",
  "ushort",
  "using",
  "virtual",
  "void",
  "volatile",
  "while",
]);

export function tokenize(text, lineOffset = 0, columnOffset = 0, holeTag = undefined) {
  const tokens = [];
  let i = 0;
  let line = 1;
  let lineStart = 0;
  const length = text.length;

  const push = (kind, start, end) => {
    tokens.push({
      kind,
      text: text.slice(start, end),
      start,
      end,
      line: line + lineOffset,
      column: start - lineStart + 1 + (line === 1 ? columnOffset : 0),
      /**
       * Identifies the interpolation hole this token came from, or undefined at the top level.
       * Hole tokens are emitted BEFORE the literal that contains them, so an operand scan that
       * ignored this would walk out of `$"{a > b}"` and swallow the whole literal.
       */
      hole: holeTag,
      /** True when the previous character is not whitespace -- how `>=` is told from `> =`. */
      glued: 0 < start && !/\s/.test(text[start - 1]),
    });
  };

  const advanceLines = (from, to) => {
    for (let j = from; j < to; j++) {
      if (text[j] === "\n") {
        line++;
        lineStart = j + 1;
      }
    }
  };

  while (i < length) {
    const c = text[i];

    if (c === "\n") {
      line++;
      i++;
      lineStart = i;
      continue;
    }
    if (/\s/.test(c)) {
      i++;
      continue;
    }

    // Preprocessor directives own their whole line and never contain a C# comparison.
    if (c === "#" && text.slice(lineStart, i).trim() === "") {
      const end = text.indexOf("\n", i);
      i = end < 0 ? length : end;
      continue;
    }

    if (c === "/" && text[i + 1] === "/") {
      const end = text.indexOf("\n", i);
      i = end < 0 ? length : end;
      continue;
    }
    if (c === "/" && text[i + 1] === "*") {
      const end = text.indexOf("*/", i + 2);
      const stop = end < 0 ? length : end + 2;
      advanceLines(i, stop);
      i = stop;
      continue;
    }

    if (c === '"' || c === "'" || c === "@" || c === "$") {
      const literal = consumeLiteral(text, i);
      if (literal) {
        // An interpolated string's holes are real code, so they are tokenized in place; the
        // literal segments around them are not.
        for (const hole of literal.holes) {
          const holeLine = line + countNewlines(text.slice(0, hole.start).slice(lineStart));
          const holeLineStart = text.lastIndexOf("\n", hole.start - 1) + 1;
          for (const token of tokenize(
            text.slice(hole.start, hole.end),
            holeLine + lineOffset - 1,
            hole.start - holeLineStart,
            `${holeTag === undefined ? "" : holeTag}/${hole.start}`
          )) {
            tokens.push({
              ...token,
              start: token.start + hole.start,
              end: token.end + hole.start,
            });
          }
        }
        push("string", i, literal.end);
        advanceLines(i, literal.end);
        i = literal.end;
        continue;
      }
    }

    if (/[A-Za-z_]/.test(c) || (c === "@" && /[A-Za-z_]/.test(text[i + 1] || ""))) {
      let j = c === "@" ? i + 1 : i;
      while (j < length && /[A-Za-z0-9_]/.test(text[j])) {
        j++;
      }
      const word = text.slice(c === "@" ? i + 1 : i, j);
      // A verbatim identifier (`@class`) is an identifier, never the keyword it spells.
      push(c !== "@" && KEYWORDS.has(word) ? "keyword" : "identifier", i, j);
      i = j;
      continue;
    }

    if (/[0-9]/.test(c)) {
      let j = i + 1;
      const hexadecimal = /[xX]/.test(text[i + 1] || "") && c === "0";
      while (j < length && /[0-9A-Za-z_.]/.test(text[j])) {
        // A `.` only continues a number when a digit follows: `1.ToString()` is not `1.To`.
        if (text[j] === "." && !/[0-9]/.test(text[j + 1] || "")) {
          break;
        }
        if (!hexadecimal && /[eE]/.test(text[j]) && /[+-]/.test(text[j + 1] || "")) {
          j++;
        }
        j++;
      }
      push("number", i, j);
      i = j;
      continue;
    }

    if (c === "<" || c === ">") {
      push("angle", i, i + 1);
      i++;
      continue;
    }

    const punctuator = PUNCTUATORS.find((candidate) => text.startsWith(candidate, i));
    if (punctuator) {
      push("punctuation", i, i + punctuator.length);
      i += punctuator.length;
      continue;
    }

    push("punctuation", i, i + 1);
    i++;
  }

  return tokens;
}

function countNewlines(value) {
  let count = 0;
  for (let i = 0; i < value.length; i++) {
    if (value[i] === "\n") {
      count++;
    }
  }
  return count;
}

/**
 * Consumes a string or character literal starting at `start`, or returns null when `start` does not
 * begin one. `holes` are an interpolated string's interpolation expressions, which are code.
 */
export function consumeLiteral(text, start) {
  let i = start;
  let interpolated = false;
  let verbatim = false;
  while (text[i] === "@" || text[i] === "$") {
    if (text[i] === "$") {
      interpolated = true;
    } else {
      verbatim = true;
    }
    i++;
  }
  const quote = text[i];
  if (quote !== '"' && quote !== "'") {
    return null;
  }

  // Raw string literal: the opening fence's length sets the closing fence's length.
  if (quote === '"' && text.startsWith('"""', i)) {
    let fence = 0;
    while (text[i + fence] === '"') {
      fence++;
    }
    const closing = '"'.repeat(fence);
    const found = text.indexOf(closing, i + fence);
    return { end: found < 0 ? text.length : found + fence, holes: [] };
  }

  i++;
  const holes = [];
  while (i < text.length) {
    const c = text[i];
    if (verbatim && c === quote && text[i + 1] === quote) {
      i += 2;
      continue;
    }
    if (!verbatim && c === "\\") {
      i += 2;
      continue;
    }
    if (interpolated && c === "{") {
      if (text[i + 1] === "{") {
        i += 2;
        continue;
      }
      const holeStart = i + 1;
      let depth = 1;
      i++;
      while (i < text.length && 0 < depth) {
        /*
            Holes live inside the literal, so (for non-verbatim literals) the literal's escape
            rules still apply inside them: `\\` and `\\"` must be consumed as data before the
            quote check, or an escaped quote inside a hole starts a phantom nested literal
            that swallows the rest of the file.
         */
        if (!verbatim && text[i] === "\\") {
          i += 2;
          continue;
        }
        if (text[i] === "{") {
          depth++;
        } else if (text[i] === "}") {
          depth--;
          if (depth === 0) {
            break;
          }
        } else if (text[i] === '"' || text[i] === "'") {
          const nested = consumeLiteral(text, i);
          if (nested) {
            i = nested.end;
            continue;
          }
        }
        i++;
      }
      holes.push({ start: holeStart, end: i });
      i++;
      continue;
    }
    if (c === quote) {
      return { end: i + 1, holes };
    }
    if (!verbatim && c === "\n") {
      // Unterminated on this line: not a literal, rather than swallowing the rest of the file.
      return null;
    }
    i++;
  }
  return { end: i, holes };
}
