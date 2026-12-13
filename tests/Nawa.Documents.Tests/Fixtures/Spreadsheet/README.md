# Native spreadsheet conversion fixtures

`binary.xls` is Nawa's authored BIFF workbook, copied from the original repository's `test-files/spreadsheet-chat/binary.xls`. It contains Unicode text, a leading-zero identifier, formula-looking literal text and saved SUM results. Its source SHA-256 is `552b6ef6842579f3a8bec544e8fea66cf651b8c5cfc02cac3a159747af0938a2`.

`basic.ods` and `formulas.ods` are Nawa's authored OpenDocument fixture. They contain local/cross-sheet formulas, dates, Boolean/text cells, quoted formula strings and an unsupported formula with a cached result.

`any_sheets.xlsb` and `date_1904.xlsb` are the genuine Calamine fixture files already shipped in Nawa's original spreadsheet tests. `LICENSE.calamine` and `provenance.json` retain their upstream license, immutable source URLs and hashes.

These are test inputs only. Runtime conversion uses native managed C# code. Tests load fixtures relative to their source file so the standalone source distribution carries all required inputs without original-repository paths.
