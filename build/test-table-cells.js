/*
  Runs webshell/table-cells.js against the fixture the C# table model is checked against, and
  reports every case where the two read a document differently. Called by Test-TableCells.ps1.

  Usage: node build/test-table-cells.js <table-cells.js> <fixture.json>
*/
'use strict';

const fs = require('fs');
const path = require('path');

require(path.resolve(process.argv[2]));

const cells = globalThis.mqTableCells;
const cases = JSON.parse(fs.readFileSync(process.argv[3], 'utf8'));
const failures = [];

for (const item of cases) {
  const lines = item.lines;
  const getLine = (i) => lines[i];

  // Every table the model found, asked for from each of its lines.
  for (const expected of item.tables) {
    for (let line = expected.header; line <= expected.last; line++) {
      const table = cells.tableAt(getLine, lines.length, line);

      if (!table) {
        failures.push(`${item.name}: line ${line + 1} is in the model's table, and not in the script's`);
        continue;
      }

      if (table.header !== expected.header || table.last !== expected.last) {
        failures.push(`${item.name}: line ${line + 1} gives lines ${table.header + 1}-${table.last + 1}, the model ${expected.header + 1}-${expected.last + 1}`);
        continue;
      }

      if (cells.columnCount(table) !== expected.columns) {
        failures.push(`${item.name}: ${cells.columnCount(table)} columns, the model ${expected.columns}`);
      }

      expected.rows.forEach((row, r) => {
        const got = table.rows[r].cells.map((c) => [c.start, c.end, c.textStart, c.textEnd]);

        if (JSON.stringify(got) !== JSON.stringify(row.cells)) {
          failures.push(`${item.name}: row ${row.line + 1} cells ${JSON.stringify(got)}, the model ${JSON.stringify(row.cells)}`);
        }
      });
    }
  }

  // And no line outside them is in a table.
  for (let line = 0; line < lines.length; line++) {
    const inModel = item.tables.some((t) => t.header <= line && line <= t.last);

    if (!inModel && cells.tableAt(getLine, lines.length, line)) {
      failures.push(`${item.name}: line ${line + 1} is in a table for the script, not for the model`);
    }
  }
}

for (const failure of failures) {
  console.log(failure);
}

console.log(`${cases.length} cases, ${failures.length} disagreement(s).`);
process.exit(failures.length === 0 ? 0 : 1);
