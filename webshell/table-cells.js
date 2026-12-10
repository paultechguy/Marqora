/*
  Where the cells of a pipe table are, for the source pane's table keys.

  The editor's own reading of tables is MarkdownTable in PaulTechGuy.MQ.Markdown, and every
  edit that changes a table's text is computed there. The keys cannot wait for a round trip to
  know where the next cell is, though, so this is the same reading done here: the same rules for
  where a row splits, what a divider is, and where a table starts and stops. The two are held to
  each other by build/Test-TableCells.ps1, which runs this file under node against a fixture the
  C# tests check the model against. A disagreement costs a caret in the wrong cell, never a wrong
  edit: what this file writes is a fixed empty row or a <br>, and the lining up is the host's.

  What it leaves out on purpose: HTML and math blocks, which the model keeps out of and this
  does not look for. A table-shaped block inside one is rare, and the cost is Tab moving between
  "cells" there rather than inserting a tab.

  Plain functions over a line reader, so node can run them without a browser or Monaco.
*/
(function (root) {
  'use strict';

  var DIVIDER_CELL = /^:?-+:?$/;
  var QUOTE_MARKERS = /^(?:[ ]{0,3}>[ ]?)*/;
  var LIST_MARKER = /^(?:[-*+]|\d{1,9}[.)])(?:[ \t]|$)/;
  var BLOCK_START = /^(?:#{1,6}(?:[ \t]|$)|```|~~~|>|(?:[-*_])(?:[ \t]*(?:[-*_])){2,}[ \t]*$|[-*+][ \t]+\S|1[.)][ \t]+\S)/;

  function prefixOf(text) {
    var quotes = QUOTE_MARKERS.exec(text)[0];
    var end = quotes.length;

    while (end < text.length && (text.charAt(end) === ' ' || text.charAt(end) === '\t')) {
      end++;
    }

    return { prefix: text.slice(0, end), quotes: quotes, depth: (quotes.match(/>/g) || []).length };
  }

  function runLength(text, at) {
    var run = 0;

    while (at + run < text.length && text.charAt(at + run) === '`') { run++; }

    return run;
  }

  function closingRun(text, from, length) {
    for (var i = from; i < text.length; i++) {
      if (text.charAt(i) !== '`') { continue; }

      var run = runLength(text, i);

      if (run === length) { return i; }

      i += run - 1;
    }

    return -1;
  }

  // A backslash escapes the next character; a code span keeps its pipes; an unclosed run of
  // backticks is literal.
  function pipesIn(text, from) {
    var pipes = [];

    for (var i = from; i < text.length; i++) {
      var ch = text.charAt(i);

      if (ch === '\\') { i++; continue; }

      if (ch === '`') {
        var run = runLength(text, i);
        var close = closingRun(text, i + run, run);

        i = (close >= 0 ? close + run : i + run) - 1;
        continue;
      }

      if (ch === '|') { pipes.push(i); }
    }

    return pipes;
  }

  function isSpace(ch) { return /\s/.test(ch); }

  /*
    One line as a row: its prefix, its pipes and its cells, each with the stretch between its
    pipes (start, end) and its trimmed text (textStart, textEnd), zero-based and end exclusive.
    Null for a line with no pipe that splits it.
  */
  function readRow(text) {
    var head = prefixOf(text);
    var pipes = pipesIn(text, head.prefix.length);

    if (pipes.length === 0) { return null; }

    var contentStart = head.prefix.length;
    var contentEnd = text.length;

    while (contentEnd > contentStart && isSpace(text.charAt(contentEnd - 1))) { contentEnd--; }

    var leading = pipes[0] === contentStart;
    var trailing = pipes[pipes.length - 1] === contentEnd - 1 && !(leading && pipes.length === 1);

    var bounds = [leading ? pipes[0] : contentStart - 1];
    var inner = pipes.slice(leading ? 1 : 0, pipes.length - (trailing ? 1 : 0));
    bounds = bounds.concat(inner);
    bounds.push(trailing ? pipes[pipes.length - 1] : contentEnd);

    var cells = [];

    for (var b = 0; b + 1 < bounds.length; b++) {
      var start = bounds[b] + 1;
      var end = bounds[b + 1];
      var textStart = start;
      var textEnd = end;

      while (textStart < textEnd && isSpace(text.charAt(textStart))) { textStart++; }
      while (textEnd > textStart && isSpace(text.charAt(textEnd - 1))) { textEnd--; }

      cells.push({ start: start, end: end, textStart: textStart, textEnd: textEnd, text: text.slice(textStart, textEnd) });
    }

    return {
      prefix: head.prefix,
      quotes: head.quotes,
      depth: head.depth,
      pipes: pipes,
      cells: cells,
      leading: leading,
      trailing: trailing,
    };
  }

  function isDivider(row) {
    return !!row && row.cells.length > 0 && row.cells.every(function (c) { return DIVIDER_CELL.test(c.text); });
  }

  function fenceRun(content) {
    var match = /^(`{3,}|~{3,})/.exec(content);

    if (!match) { return null; }

    if (match[1].charAt(0) === '`' && content.slice(match[1].length).indexOf('`') >= 0) { return null; }

    return match[1];
  }

  function indentWidth(text) {
    var width = 0;

    for (var i = 0; i < text.length; i++) {
      var ch = text.charAt(i);

      if (ch === ' ') { width++; } else if (ch === '\t') { width += 4; } else { return width; }
    }

    return -1;
  }

  /*
    The lines no table is read from: front matter at the top, fenced code (quoted fences too,
    which close with their quote), and indented code after a blank line.
  */
  function keepOut(getLine, count) {
    var mask = new Array(count);
    var fence = null;
    var fenceDepth = 0;
    var frontMatter = false;
    var inIndented = false;
    var previousBlank = true;

    for (var i = 0; i < count; i++) {
      var text = getLine(i);
      var head = prefixOf(text);
      var blank = text.trim().length === 0;

      mask[i] = false;

      if (i === 0 && text.trim() === '---') {
        frontMatter = true;
        mask[i] = true;
        previousBlank = false;
        continue;
      }

      if (frontMatter) {
        mask[i] = true;
        frontMatter = !(text.trim() === '---' || text.trim() === '...');
        previousBlank = false;
        continue;
      }

      if (fence !== null) {
        if (head.depth < fenceDepth) {
          fence = null;
        } else {
          mask[i] = true;

          var closer = fenceRun(text.slice(head.quotes.length).trimStart());

          if (closer && closer.charAt(0) === fence.charAt(0) && closer.length >= fence.length
            && text.slice(head.quotes.length).trim().length === closer.length) {
            fence = null;
          }

          previousBlank = false;
          continue;
        }
      }

      var opened = fenceRun(text.slice(head.quotes.length).trimStart());

      if (opened) {
        fence = opened;
        fenceDepth = head.depth;
        mask[i] = true;
        inIndented = false;
        previousBlank = false;
        continue;
      }

      if (head.depth === 0) {
        var width = indentWidth(text);

        if (inIndented) {
          if (blank || width >= 4) { mask[i] = true; } else { inIndented = false; }
        } else if (width >= 4 && previousBlank) {
          inIndented = true;
          mask[i] = true;
        }
      }

      previousBlank = blank;
    }

    return mask;
  }

  function endsCleanly(getLine, count, next, depth) {
    if (next >= count) { return true; }

    var text = getLine(next);
    var head = prefixOf(text);
    var content = text.slice(head.prefix.length);

    if (content.trim().length === 0) { return true; }

    if (head.depth !== depth) { return head.depth > depth; }

    return head.prefix.length - head.quotes.length < 4 && BLOCK_START.test(content);
  }

  /*
    The table holding line `index`, zero-based: { header, divider, last, depth, rows }, each row
    a readRow result with its .line. Null when the line is not in one.
  */
  function tableAt(getLine, count, index) {
    if (index < 0 || index >= count || pipesIn(getLine(index), 0).length === 0) { return null; }

    var mask = keepOut(getLine, count);
    var i = 0;

    while (i + 1 < count) {
      var read = tryRead(getLine, count, mask, i);

      if (!read) { i++; continue; }

      if (read.table && read.table.header <= index && index <= read.table.last) { return read.table; }

      if (read.end >= index) { return null; }

      i = read.end + 1;
    }

    return null;
  }

  function tryRead(getLine, count, mask, header) {
    if (mask[header] || mask[header + 1]) { return null; }

    var headerText = getLine(header);
    var head = readRow(headerText);
    var divider = readRow(getLine(header + 1));

    if (!head || !isDivider(divider) || divider.depth !== head.depth) { return null; }
    if (LIST_MARKER.test(headerText.slice(head.prefix.length))) { return null; }
    if (head.depth > 0 && indentWidth(head.prefix.slice(head.quotes.length) + 'x') >= 4) { return null; }

    head.line = header;
    divider.line = header + 1;

    var rows = [head, divider];
    var end = header + 1;

    while (end + 1 < count && !mask[end + 1]) {
      var row = readRow(getLine(end + 1));

      if (!row || row.depth !== head.depth) { break; }

      row.line = end + 1;
      rows.push(row);
      end++;
    }

    if (!endsCleanly(getLine, count, end + 1, head.depth)) {
      return { table: null, end: end };
    }

    return { table: { header: header, divider: header + 1, last: end, depth: head.depth, rows: rows }, end: end };
  }

  // The cell a column falls in: the one whose stretch holds it, the first before them, the last after.
  function cellAt(row, column) {
    for (var c = 0; c < row.cells.length; c++) {
      if (column <= row.cells[c].end) { return c; }
    }

    return Math.max(0, row.cells.length - 1);
  }

  // The most cells any row other than the divider has, or the divider's if that is more.
  function columnCount(table) {
    var columns = 0;

    table.rows.forEach(function (row) { columns = Math.max(columns, row.cells.length); });

    return columns;
  }

  var api = {
    readRow: readRow,
    isDivider: isDivider,
    tableAt: tableAt,
    cellAt: cellAt,
    columnCount: columnCount,
  };

  root.mqTableCells = api;
})(typeof window !== 'undefined' ? window : globalThis);
