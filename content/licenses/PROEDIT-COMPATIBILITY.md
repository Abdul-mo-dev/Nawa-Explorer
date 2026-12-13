# Retained native Word editing, layout and rendering source

The Nawa.ProEdit.Layout, Nawa.ProEdit.Editing and Nawa.ProEdit.Rendering.Skia projects retain source from ProEdit 0.1.0, commit 3cc576fe8f33eb60866a341f4f10cf8cd754332e. Copyright (c) 2026 Wiesław Šoltés. The upstream MIT license is retained verbatim alongside each source project and in ProEdit-MIT.txt. Each project's upstream-source.json records original and local file hashes; Nawa's notice generator independently verifies every retained C# source file.

The local assemblies keep the original ProEdit assembly identity to remain compatible with the pinned native editor/model packages. Local changes fix mixed Arabic/Latin run placement, RTL selection/caret/hit testing and editing, outline-checked font fallback, and native rendering. They do not rasterize document text or reverse the stored logical text. The equation dialog and palette retain two separately attributed ProEdit source files with Nawa theme, translation and undo integration; their receipt is in src/Nawa.Desktop/Controls/Equation.

Native tests exercise real caret navigation, mouse placement, selection-only AI replacement and Undo. Generated Office documents pass independent OpenXML validation; PDF checks inspect selectable Unicode glyphs and independently rasterize the PDF.

The retained source remains MIT. No ProEdit browser renderer or JavaScript dependency is part of the standalone application.
