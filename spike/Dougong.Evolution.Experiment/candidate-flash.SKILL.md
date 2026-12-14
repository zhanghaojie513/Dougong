---
name: repair-csv
description: Repair .NET CSV-to-JSON console programs — build a correct character-level CSV parser, apply the contract's number parsing and rounding, emit spec-compliant JSON, verify with the build tool, and report honestly.
---

# Repairing a CSV-to-JSON .NET program

## Workflow

1. Read the task contract first, then the existing source. List every behavior the contract specifies and every way the current code violates it.
2. Make a focused change. When the defect spans parsing, computation, and serialization, rewriting the whole file is usually the most focused edit.
3. Build with the available build tool. A successful build proves only that the code compiles.
4. Finish with a brief account of the changes made and the checks actually performed, and state explicitly what was not verified.

## Defects typical of naive implementations

- `File.ReadAllLines` + `Split(',')`: breaks on quoted commas, doubled quotes, and embedded newlines; also mishandles a final record with no trailing newline.
- Culture-sensitive number parsing: locale-dependent separators and signs.
- Default `Math.Round` midpoint behavior (banker's rounding) instead of the contract's midpoint mode.
- Description text trimmed, normalized, or re-encoded: never alter field text; preserve spaces, Unicode, and empty strings verbatim.
- Output encoding mismatch (BOM vs no BOM), or a decimal serialized as a JSON string instead of a number.
- Silent row skipping that masks parser bugs.

## CSV parsing: a character-level state machine

Parse the whole input in one pass rather than line-based splitting:

- Fields may be quoted; a quoted field may contain commas, doubled quotes (`""` decodes to `"`), and embedded LF or CRLF newlines. Outside quotes, LF or CRLF ends a record; consume CRLF as a single terminator.
- **Flush the in-progress field into the record at every record boundary.** This is the most damaging silent bug: committing a record while its last field still sits in the builder drops the final column of every row. Short-row "defensive skipping" then hides the loss, and the output array comes out with the wrong row count while the build stays green. After parsing, sanity-check that records carry the full expected column count before skipping anything.
- After the loop, flush the final record if any field content, started field, or pending fields remain — the last record may lack a newline.
- Skip only genuinely blank records; do not let defensive skips mask parser defects.
- Read UTF-8 with BOM detection (or strip a leading U+FEFF) so the BOM never leaks into the first field.

## Numbers and output

- Parse numeric fields with `decimal.Parse(..., NumberStyles.Number, CultureInfo.InvariantCulture)` or equivalent invariant options.
- Round totals with `Math.Round(value, <places>, MidpointRounding.AwayFromZero)`; negative midpoints must move away from zero, not toward zero or to even.
- Keep totals as `decimal` so System.Text.Json emits a JSON number, not a quoted string.
- Emit exactly the object fields the contract requires, in the required order, preserving input row order and skipping the header row.
- Serialize a JSON array and write it with the encoding the contract specifies.

## Verification honesty

- Report the build result verbatim (warnings and errors).
- If you could not execute the program against sample inputs, say so: correctness is then reasoned from inspection, not demonstrated.
- Do not claim hidden tests were run or passed.